using System;
using Mirror;
using UnityEngine;

namespace GameMain
{
    public enum EyeTrackingValidationStage : byte
    {
        Idle, Preparing, Settling, Measuring, Completed, Cancelled, Failed
    }

    /// <summary>
    /// Independent validation, not a replacement for Meta's system calibration.
    /// This project's 13-point layout is a 3x3 outer grid plus four inner corners.
    /// Angles are azimuth/elevation relative to the initial head reference frame.
    /// Protocol times are nominal; runtime dwell starts at each applied render boundary.
    /// </summary>
    public static class EyeTrackingValidationProtocol
    {
        // Same wire layout, new stimulus/analysis semantics. Reject v1 clients so
        // a PC cannot label an old 0.7-degree stimulus as the v2 high-visibility one.
        public const int Version = 2;
        public const string FileName = "EyeTrackingValidation.csv";
        public const int TargetCount = 13;
        public const int DefaultSeed = 13013;
        public const int DefaultRepetitions = 3;
        public const int MaximumRepetitions = 10;
        public const float DefaultDistanceMeters = 1f;
        public const float TargetDiameterDegrees = 1.5f;
        public const float TargetStrokeDegrees = 0.18f;
        public const float TargetRingDiameterDegrees = 1.0f;
        public const float TargetRingStrokeDegrees = 0.12f;
        public const float TargetCenterDiameterDegrees = 0.20f;
        public const float TargetCenterGapDiameterDegrees = 0.40f;
        public const string TargetShapeId = "cross-ring-dot-v2";
        public const double PreparationSeconds = 10d;
        public const double SettlingSeconds = 1d;
        public const double MeasurementSeconds = 4d;
        public const double TrialSeconds = SettlingSeconds + MeasurementSeconds;
        public const string LayoutId = "MOSAIC-13-azimuth-elevation-outer15-inner5-v1";

        /// <summary>Size of a front-facing planar feature at the initial reference eye.
        /// This is rendered geometry, not the headset's physical optical focal plane.</summary>
        public static float AngularSizeMeters(float degrees, float distanceMeters) =>
            (float)(2d * distanceMeters * Math.Tan(degrees * Math.PI / 360d));

        public static bool IsActive(EyeTrackingValidationStage stage) =>
            stage == EyeTrackingValidationStage.Preparing || stage == EyeTrackingValidationStage.Settling ||
            stage == EyeTrackingValidationStage.Measuring;

        public static bool IsTargetVisible(EyeTrackingValidationStage stage) =>
            stage == EyeTrackingValidationStage.Settling || stage == EyeTrackingValidationStage.Measuring;

        public static int ResolveRepetitions(int repetitions) => repetitions == 0 ? DefaultRepetitions : repetitions;

        public static bool IsSupportedDistance(float distance) =>
            !float.IsNaN(distance) && !float.IsInfinity(distance) && distance >= 0.5f && distance <= 4f;

        public static double TotalSeconds(int repetitions = DefaultRepetitions)
        {
            repetitions = ResolveRepetitions(repetitions);
            ValidateRepetitions(repetitions);
            return PreparationSeconds + TargetCount * repetitions * TrialSeconds;
        }

        public static Vector2 TargetAnglesDegrees(int index)
        {
            if (index < 0 || index >= TargetCount) throw new ArgumentOutOfRangeException(nameof(index));
            if (index < 9) return new Vector2((index % 3 - 1) * 15f, (index / 3 - 1) * 15f);
            int inner = index - 9;
            return new Vector2(inner % 2 == 0 ? -5f : 5f, inner / 2 == 0 ? -5f : 5f);
        }

        public static Vector3 TargetDirection(int index)
        {
            Vector2 angles = TargetAnglesDegrees(index);
            double azimuth = angles.x * Math.PI / 180d, elevation = angles.y * Math.PI / 180d;
            double c = Math.Cos(elevation);
            return new Vector3((float)(Math.Sin(azimuth) * c), (float)Math.Sin(elevation),
                (float)(Math.Cos(azimuth) * c));
        }

        /// <summary>Stable xorshift32 + unbiased Fisher-Yates, independent of the runtime's Random implementation.</summary>
        public static int[] BuildTrialOrder(int seed, int repetitions = DefaultRepetitions)
        {
            repetitions = ResolveRepetitions(repetitions);
            ValidateRepetitions(repetitions);
            var order = new int[TargetCount * repetitions];
            uint state = unchecked((uint)seed);
            if (state == 0) state = 0x6d2b79f5u;
            for (int repetition = 0; repetition < repetitions; repetition++)
            {
                int offset = repetition * TargetCount;
                for (int i = 0; i < TargetCount; i++) order[offset + i] = i;
                for (int i = TargetCount - 1; i > 0; i--)
                {
                    uint bound = (uint)(i + 1), threshold = unchecked(0u - bound) % bound, value;
                    do { state ^= state << 13; state ^= state >> 17; state ^= state << 5; value = state; }
                    while (value < threshold);
                    int j = (int)(value % bound);
                    int swap = order[offset + i]; order[offset + i] = order[offset + j]; order[offset + j] = swap;
                }
            }
            return order;
        }

        /// <summary>Ideal schedule only. Recorded render-boundary onset is authoritative for actual trials.</summary>
        public static EyeTrackingValidationStage StageAt(double elapsed, int repetitions,
            out double trialElapsed, out int trialIndex)
        {
            trialElapsed = 0; trialIndex = -1;
            repetitions = ResolveRepetitions(repetitions);
            if (double.IsNaN(elapsed) || double.IsInfinity(elapsed) || repetitions < 1 || repetitions > MaximumRepetitions)
                return EyeTrackingValidationStage.Failed;
            elapsed = Math.Max(0, elapsed);
            if (elapsed < PreparationSeconds) return EyeTrackingValidationStage.Preparing;
            double action = elapsed - PreparationSeconds;
            if (action >= TargetCount * repetitions * TrialSeconds) return EyeTrackingValidationStage.Completed;
            trialIndex = (int)(action / TrialSeconds);
            trialElapsed = action - trialIndex * TrialSeconds;
            return trialElapsed < SettlingSeconds ? EyeTrackingValidationStage.Settling : EyeTrackingValidationStage.Measuring;
        }

        private static void ValidateRepetitions(int repetitions)
        {
            if (repetitions < 1 || repetitions > MaximumRepetitions)
                throw new ArgumentOutOfRangeException(nameof(repetitions));
        }
    }

    public struct EyeTrackingValidationControl : NetworkMessage
    {
        public int Version;
        public uint Session;
        public bool Start;
        public int Seed;
        public int Repetitions;
        public float DistanceMeters;
    }

    public struct EyeTrackingValidationStatus : NetworkMessage
    {
        public int Version;
        public uint Session;
        public EyeTrackingValidationStage Stage;
        public double Elapsed;
        public double TrialElapsed;
        public int TrialIndex;
        public int TargetIndex;
        public int Repetition;
        public ulong SampleCount;
        public string Reason;
        public Vector3 TargetPosition;
        public Quaternion TargetRotation;
        public string DeviceModel;
        public string OperatingSystem;
        public string ApplicationVersion;
        public string RuntimeVersion;
    }

    public struct EyeTrackingValidationSample
    {
        public uint Session;
        public ulong Sequence;
        public EyeTrackingValidationStage Stage;
        public double Elapsed;
        public double TrialElapsed;
        public int TrialIndex;
        public int TargetIndex;
        public int Repetition;
        // Application onBeforeRender target-update boundary, NOT display exposure or sensor exposure.
        public double TargetOnsetOvrSeconds;
        public int TargetUnityFrame;
        // Reuse the value-only scientific geometry/pose/clock payload; outer Stage is authoritative.
        public EyeMotionCalibrationSample Capture;
    }

    public struct EyeTrackingValidationBatch : NetworkMessage
    {
        public int Version;
        public uint Session;
        public byte Count;
        public EyeTrackingValidationSample Sample0;
        public EyeTrackingValidationSample Sample1;
    }
}
