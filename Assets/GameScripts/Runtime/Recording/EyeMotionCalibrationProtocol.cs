using System;
using GameLogic;
using Mirror;
using UnityEngine;

namespace GameMain
{
    public enum EyeMotionCalibrationStage : byte
    {
        // Keep v1 numeric values stable for recorded CSVs and Mirror messages.
        Idle, Preparing, Baseline, Yaw, Pitch, Validation, Completed, Cancelled, Failed,
        YawInstruction, PitchInstruction, ValidationInstruction
    }

    /// <summary>Acquisition protocol, not an automatic timing correction or accuracy certification.</summary>
    public static class EyeMotionCalibrationProtocol
    {
        public const int Version = 2;
        public const string FileName = "EyeMotionCalibration.csv";
        public const double InstructionSeconds = 10;
        public const double PreparationSeconds = InstructionSeconds;
        public const double BaselineSeconds = 5;
        public const double MovementSeconds = 12;
        public const double TotalSeconds = 4 * InstructionSeconds + BaselineSeconds + 3 * MovementSeconds;

        public static bool IsActive(EyeMotionCalibrationStage stage) =>
            IsInstruction(stage) || IsMeasurement(stage);

        public static bool IsInstruction(EyeMotionCalibrationStage stage) =>
            stage == EyeMotionCalibrationStage.Preparing || stage == EyeMotionCalibrationStage.YawInstruction ||
            stage == EyeMotionCalibrationStage.PitchInstruction || stage == EyeMotionCalibrationStage.ValidationInstruction;

        public static bool IsMeasurement(EyeMotionCalibrationStage stage) =>
            stage == EyeMotionCalibrationStage.Baseline || stage == EyeMotionCalibrationStage.Yaw ||
            stage == EyeMotionCalibrationStage.Pitch || stage == EyeMotionCalibrationStage.Validation;

        public static double StageDuration(EyeMotionCalibrationStage stage) => IsInstruction(stage)
            ? InstructionSeconds : stage == EyeMotionCalibrationStage.Baseline
                ? BaselineSeconds : IsMeasurement(stage) ? MovementSeconds : 0;

        public static EyeMotionCalibrationStage StageAt(double elapsed, out double stageElapsed)
        {
            if (double.IsNaN(elapsed) || double.IsInfinity(elapsed))
            { stageElapsed = 0; return EyeMotionCalibrationStage.Failed; }
            elapsed = Math.Max(0, elapsed);
            if (elapsed < PreparationSeconds) { stageElapsed = elapsed; return EyeMotionCalibrationStage.Preparing; }
            elapsed -= PreparationSeconds;
            if (elapsed < BaselineSeconds) { stageElapsed = elapsed; return EyeMotionCalibrationStage.Baseline; }
            elapsed -= BaselineSeconds;
            if (elapsed < InstructionSeconds) { stageElapsed = elapsed; return EyeMotionCalibrationStage.YawInstruction; }
            elapsed -= InstructionSeconds;
            if (elapsed < MovementSeconds) { stageElapsed = elapsed; return EyeMotionCalibrationStage.Yaw; }
            elapsed -= MovementSeconds;
            if (elapsed < InstructionSeconds) { stageElapsed = elapsed; return EyeMotionCalibrationStage.PitchInstruction; }
            elapsed -= InstructionSeconds;
            if (elapsed < MovementSeconds) { stageElapsed = elapsed; return EyeMotionCalibrationStage.Pitch; }
            elapsed -= MovementSeconds;
            if (elapsed < InstructionSeconds) { stageElapsed = elapsed; return EyeMotionCalibrationStage.ValidationInstruction; }
            elapsed -= InstructionSeconds;
            if (elapsed < MovementSeconds) { stageElapsed = elapsed; return EyeMotionCalibrationStage.Validation; }
            stageElapsed = 0; return EyeMotionCalibrationStage.Completed;
        }

        public static string Instruction(EyeMotionCalibrationStage stage)
        {
            switch (stage)
            {
                case EyeMotionCalibrationStage.Preparing: return "NEXT: KEEP STILL\n\nRead now. When the white cross appears,\nkeep your head still and look at the cross.\nStay in place. Stop if uncomfortable.";
                case EyeMotionCalibrationStage.YawInstruction: return "NEXT: TURN LEFT / RIGHT\n\nWhen the white cross appears, gently turn\nyour head left and right. Keep your EYES\non the cross. Pause and change pace.";
                case EyeMotionCalibrationStage.PitchInstruction: return "NEXT: NOD UP / DOWN\n\nWhen the white cross appears, gently nod\nyour head up and down. Keep your EYES\non the cross. Pause and change pace.";
                case EyeMotionCalibrationStage.ValidationInstruction: return "NEXT: REPEAT AT A DIFFERENT PACE\n\nWhen the cross appears, repeat gentle\nturns and nods. Keep looking at the cross.\nChange pace and include pauses.";
                case EyeMotionCalibrationStage.Baseline: return "Keep your head still. Keep looking at the target.";
                case EyeMotionCalibrationStage.Yaw: return "Look at the target. Gently turn your head LEFT / RIGHT. Pause and change pace.";
                case EyeMotionCalibrationStage.Pitch: return "Look at the target. Gently nod UP / DOWN. Pause and change pace.";
                case EyeMotionCalibrationStage.Validation: return "CHECK: repeat gentle turns and nods at a different pace. Keep looking at the target.";
                case EyeMotionCalibrationStage.Completed: return "Recording complete. Timing accuracy still requires offline validation.";
                case EyeMotionCalibrationStage.Cancelled: return "Calibration cancelled. Partial data retained.";
                case EyeMotionCalibrationStage.Failed: return "Calibration interrupted. Please check the PC status.";
                default: return "Start calibration before the experiment. Stop immediately if uncomfortable.";
            }
        }
    }

    public struct EyeMotionCalibrationControl : NetworkMessage
    {
        public int Version;
        public uint Session;
        public bool Start;
        public int RigidBodyId;
    }

    public struct EyeMotionCalibrationStatus : NetworkMessage
    {
        public int Version;
        public uint Session;
        public EyeMotionCalibrationStage Stage;
        public double Elapsed;
        public double StageElapsed;
        public ulong SampleCount;
        public ulong ValidEyeCount;
        public string Reason;
        public Vector3 TargetPosition;
        public Quaternion TargetRotation;
    }

    /// <summary>
    /// Value-only copy at the existing eye read callback. Head is queried immediately
    /// afterwards, not asserted to have the same capture time as the eye. No Unity
    /// objects or SDK arrays are retained by transport or the CSV worker.
    /// </summary>
    public struct EyeMotionCalibrationSample
    {
        public uint Session;
        public ulong Sequence;
        public EyeMotionCalibrationStage Stage;
        public double Elapsed;
        public double StageElapsed;
        public EyeGeometrySample Eye;
        public bool EyeSourceRepeated;
        public Vector3 TrackingWorldPosition;
        public Quaternion TrackingWorldRotation;
        public Vector3 TrackingWorldScale;
        public Vector3 TargetPosition;
        public Quaternion TargetRotation;
        public double HeadReadQuestMs;
        public double HeadReadOvrSeconds;
        public double HeadRawTimeOvrSeconds;
        public double HeadRenderTimeOvrSeconds;
        public RigidPoseValue HeadRaw;
        public RigidPoseValue HeadRender;
        public bool SyncValid;
        public double ClockDiff;
        public double SyncRttMs;
        public double SyncAgeMs;
        public double SyncUncertaintyMs;
        public int SyncSampleCount;
    }

    // Two fixed value samples per reliable batch. Unlike the ordinary gaze UDP
    // latest-value channel, every application eye read is forwarded during this
    // short task. Eye SDK exposure frames between application reads are unknown.
    public struct EyeMotionCalibrationBatch : NetworkMessage
    {
        public int Version;
        public uint Session;
        public byte Count;
        public EyeMotionCalibrationSample Sample0;
        public EyeMotionCalibrationSample Sample1;
    }

    public struct EyeMotionCalibrationNokovSample
    {
        public int RigidBodyId;
        public int Frame;
        public bool Tracked;
        public double SdkTimestamp;
        public double SdkLatency;
        public double PcCallbackUnixMs;
        public Vector3 SdkPosition;
        public Quaternion SdkRotation;
        public bool ConvertedValid;
        public byte UpAxis;
        public byte LengthUnit;
        public Vector3 UnityPosition;
        public Quaternion UnityRotation;
    }

    /// <summary>Native callback bridge. Subscribers must only copy/enqueue values.</summary>
    public static class EyeMotionCalibrationNokovCapture
    {
        public static event Action<EyeMotionCalibrationNokovSample> SampleReceived;
        public static bool HasSubscribers => SampleReceived != null;
        // Snapshot once at native callback entry, BEFORE marshaling. A frame
        // already in flight cannot be delivered to a newly started session.
        public static Action<EyeMotionCalibrationNokovSample> SnapshotSubscribers() => SampleReceived;
    }
}
