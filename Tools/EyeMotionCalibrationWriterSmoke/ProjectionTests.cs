using System;
using GameLogic;
using GameMain;
using UnityEngine;

internal static class ProjectionTests
{
    internal static void HeadTrackingTransform()
    {
        var sample = MakeSample();
        float half = (float)Math.Sqrt(0.5d);
        sample.TrackingWorldPosition = new Vector3(10f, -4f, 2f);
        sample.TrackingWorldRotation = new Quaternion(0f, half, 0f, half); // Y +90 degrees.
        sample.TrackingWorldScale = new Vector3(2f, 3f, 4f);
        sample.HeadRender = new RigidPoseValue { Valid = true, Px = 1f, Py = 2f, Pz = 3f, Qx = half, Qw = half };
        Check(EyeMotionCalibrationProjection.TryGetHeadWorldPose(sample, out var position, out var rotation), "valid TRS");
        Near(22d, position.x); Near(2d, position.y); Near(0d, position.z);
        Near(0.5d, rotation.x); Near(0.5d, rotation.y); Near(-0.5d, rotation.z); Near(0.5d, rotation.w);

        sample.TrackingWorldRotation = new Quaternion(0f, 0f, 0f, 1f);
        sample.TrackingWorldScale = new Vector3(-2f, 3f, 4f);
        Check(EyeMotionCalibrationProjection.TryGetHeadWorldPose(sample, out position, out _), "finite nonzero signed scale");
        Near(8d, position.x); Near(2d, position.y); Near(14d, position.z);
    }

    internal static void RenderPoseOnly()
    {
        var sample = MakeSample();
        sample.HeadRaw = new RigidPoseValue { Valid = false, Px = float.NaN, Qw = float.NaN };
        Check(EyeMotionCalibrationProjection.TryGetHeadWorldPose(sample, out _, out _), "invalid raw does not suppress valid render");
        sample.HeadRaw = new RigidPoseValue { Valid = true, Qw = 1f };
        sample.HeadRender.Valid = false;
        Check(!EyeMotionCalibrationProjection.TryGetHeadWorldPose(sample, out _, out _), "no raw fallback");
    }

    internal static void InvalidHeadValues()
    {
        var changes = new Func<EyeMotionCalibrationSample, EyeMotionCalibrationSample>[]
        {
            s => { s.HeadRender.Px = float.NaN; return s; },
            s => { s.HeadRender.Py = float.PositiveInfinity; return s; },
            s => { s.HeadRender.Qz = float.NaN; return s; },
            s => { s.HeadRender.Qw = 0f; return s; },
            s => { s.HeadRender.Qw = 2f; return s; },
            s => { s.TrackingWorldPosition.z = float.NegativeInfinity; return s; },
            s => { s.TrackingWorldRotation.x = float.PositiveInfinity; return s; },
            s => { s.TrackingWorldRotation = new Quaternion(0f, 0f, 0f, 0f); return s; },
            s => { s.TrackingWorldRotation.w = 2f; return s; },
            s => { s.TrackingWorldScale.x = 0f; return s; },
            s => { s.TrackingWorldScale.y = float.NaN; return s; },
            s => { s.TrackingWorldScale.z = float.PositiveInfinity; return s; },
            s => { s.TrackingWorldScale.x = float.MaxValue; s.HeadRender.Px = float.MaxValue; return s; }
        };
        foreach (var change in changes)
        {
            Check(!EyeMotionCalibrationProjection.TryGetHeadWorldPose(change(MakeSample()), out var p, out var q), "invalid head rejected");
            Near(0d, p.x); Near(0d, p.y); Near(0d, p.z);
            Near(0d, q.x); Near(0d, q.y); Near(0d, q.z); Near(0d, q.w);
        }
    }

    internal static void KnownTargetAngles()
    {
        var sample = MakeSample();
        Check(EyeMotionCalibrationProjection.TryGetTargetErrorDegrees(sample, out float degrees), "zero degree valid");
        Near(0d, degrees);
        double angle = 10d * Math.PI / 180d;
        sample.Eye.CombinedDirection = new Vector3((float)Math.Sin(angle), 0f, (float)Math.Cos(angle));
        Check(EyeMotionCalibrationProjection.TryGetTargetErrorDegrees(sample, out degrees), "ten degree valid");
        Near(10d, degrees);
        // Translation cannot change angular separation, and threshold equality is accepted.
        sample.Eye.CombinedOrigin = new Vector3(4f, -3f, 6f);
        sample.TargetPosition = new Vector3(4f, -3f, 8f);
        sample.Eye.LeftConfidence = sample.Eye.RightConfidence = sample.Eye.MinimumHitConfidence;
        Check(EyeMotionCalibrationProjection.TryGetTargetErrorDegrees(sample, out degrees), "translated ray and inclusive confidence threshold");
        Near(10d, degrees);
    }

    internal static void InvalidTargetValues()
    {
        var changes = new Func<EyeMotionCalibrationSample, EyeMotionCalibrationSample>[]
        {
            s => { s.Eye.Flags &= ~EyeGeometryFlags.SdkRead; return s; },
            s => { s.Eye.Flags &= ~EyeGeometryFlags.WorldTransform; return s; },
            s => { s.Eye.Flags &= ~EyeGeometryFlags.LeftSdkValid; return s; },
            s => { s.Eye.Flags &= ~EyeGeometryFlags.RightSdkValid; return s; },
            s => { s.Eye.Flags &= ~EyeGeometryFlags.LeftRay; return s; },
            s => { s.Eye.Flags &= ~EyeGeometryFlags.RightRay; return s; },
            s => { s.Eye.Flags &= ~EyeGeometryFlags.CombinedRay; return s; },
            s => { s.Eye.LeftConfidence = 0.49f; return s; },
            s => { s.Eye.RightConfidence = float.NaN; return s; },
            s => { s.Eye.RightConfidence = 1.01f; return s; },
            s => { s.Eye.MinimumHitConfidence = -0.1f; return s; },
            s => { s.Eye.MinimumHitConfidence = float.PositiveInfinity; return s; },
            s => { s.Eye.CombinedOrigin.x = float.NaN; return s; },
            s => { s.Eye.CombinedDirection.z = float.NegativeInfinity; return s; },
            s => { s.Eye.CombinedDirection = new Vector3(0f, 0f, 0f); return s; },
            s => { s.Eye.CombinedDirection = new Vector3(0f, 0f, 2f); return s; },
            s => { s.TargetPosition.z = float.NaN; return s; },
            s => { s.TargetPosition = s.Eye.CombinedOrigin; return s; },
            s => { s.TargetPosition = new Vector3(0f, 0f, -2f); return s; },
            s => { s.TargetPosition = new Vector3(2f, 0f, 0f); return s; }
        };
        foreach (var change in changes)
        {
            Check(!EyeMotionCalibrationProjection.TryGetTargetErrorDegrees(change(MakeSample()), out float degrees), "invalid target or ray rejected");
            Near(0d, degrees);
        }
    }

    internal static void IndependentScientificRay()
    {
        var sample = MakeSample();
        // Neither a supermarket collider behind the black task nor invalid
        // raw/head data is an input to the scientific ray/target angle.
        sample.Eye.Flags |= EyeGeometryFlags.Hit;
        sample.Eye.HitPoint = new Vector3(float.NaN, -9000f, 9000f);
        sample.HeadRender.Valid = false;
        sample.HeadRaw.Px = float.NaN;
        sample.TrackingWorldPosition.x = float.NaN;
        Check(EyeMotionCalibrationProjection.TryGetTargetErrorDegrees(sample, out float degrees), "only scientific ray and target consulted");
        Near(0d, degrees);
    }

    private static EyeMotionCalibrationSample MakeSample() => new EyeMotionCalibrationSample
    {
        TrackingWorldRotation = new Quaternion(0f, 0f, 0f, 1f),
        TrackingWorldScale = new Vector3(1f, 1f, 1f),
        HeadRender = new RigidPoseValue { Valid = true, Qw = 1f },
        TargetPosition = new Vector3(0f, 0f, 2f),
        Eye = new EyeGeometrySample
        {
            Flags = EyeGeometryFlags.SdkRead | EyeGeometryFlags.WorldTransform | EyeGeometryFlags.LeftSdkValid
                | EyeGeometryFlags.RightSdkValid | EyeGeometryFlags.LeftRay | EyeGeometryFlags.RightRay | EyeGeometryFlags.CombinedRay,
            LeftConfidence = 0.8f, RightConfidence = 0.9f, MinimumHitConfidence = 0.5f,
            CombinedDirection = new Vector3(0f, 0f, 1f)
        }
    };

    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }

    private static void Near(double expected, double actual)
    {
        if (double.IsNaN(actual) || double.IsInfinity(actual) || Math.Abs(expected - actual) > 0.0001d)
            throw new InvalidOperationException("Expected " + expected + ", actual " + actual);
    }
}
