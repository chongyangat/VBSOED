using System;
using GameLogic;
using UnityEngine;

namespace GameMain
{
    /// <summary>
    /// Value-only geometry for the PC calibration monitor. No SDK reads, scene
    /// objects, physics hits or legacy display points are used. One sample owns
    /// both the render-head pose and scientific eye rays; their sensor exposure
    /// times are still different and this reconstruction is not Quest video.
    /// </summary>
    public static class EyeMotionCalibrationProjection
    {
        /// <summary>
        /// Compose the recorded tracking TRS with HeadRender, never HeadRaw or a
        /// separately networked player Transform. Scale affects position only,
        /// as with Unity Transform.position/rotation. The snapshot does not
        /// describe a sheared tracking hierarchy or the headset projection.
        /// </summary>
        public static bool TryGetHeadWorldPose(EyeMotionCalibrationSample sample,
            out Vector3 position, out Quaternion rotation)
        {
            position = default;
            rotation = default;
            RigidPoseValue head = sample.HeadRender;
            Vector3 scale = sample.TrackingWorldScale;
            if (!head.Valid || !Finite(head.Px) || !Finite(head.Py) || !Finite(head.Pz)
                || !Finite(sample.TrackingWorldPosition) || !Finite(scale)
                || scale.x == 0f || scale.y == 0f || scale.z == 0f
                || !TryUnitQuaternion(sample.TrackingWorldRotation, out double tx, out double ty,
                    out double tz, out double tw)
                || !TryUnitQuaternion(new Quaternion(head.Qx, head.Qy, head.Qz, head.Qw),
                    out double hx, out double hy, out double hz, out double hw)) return false;

            double vx = (double)scale.x * head.Px;
            double vy = (double)scale.y * head.Py;
            double vz = (double)scale.z * head.Pz;
            // Rotate a vector by a unit quaternion: v + 2w(q x v) + 2q x (q x v).
            double cx = ty * vz - tz * vy;
            double cy = tz * vx - tx * vz;
            double cz = tx * vy - ty * vx;
            var world = new Vector3(
                (float)(sample.TrackingWorldPosition.x + vx + 2d * (tw * cx + ty * cz - tz * cy)),
                (float)(sample.TrackingWorldPosition.y + vy + 2d * (tw * cy + tz * cx - tx * cz)),
                (float)(sample.TrackingWorldPosition.z + vz + 2d * (tw * cz + tx * cy - ty * cx)));
            var composed = new Quaternion(
                (float)(tw * hx + tx * hw + ty * hz - tz * hy),
                (float)(tw * hy - tx * hz + ty * hw + tz * hx),
                (float)(tw * hz + tx * hy - ty * hx + tz * hw),
                (float)(tw * hw - tx * hx - ty * hy - tz * hz));
            if (!Finite(world) || !TryUnitQuaternion(composed, out _, out _, out _, out _)) return false;
            position = world;
            rotation = composed;
            return true;
        }

        /// <summary>
        /// Instantaneous combined-ray angular separation from the fixed target,
        /// in degrees. This is operator feedback, NOT a fixation classifier or a
        /// validated eye-tracking accuracy result. A target behind the eye ray
        /// is unavailable rather than clamped to an apparent on-screen point.
        /// </summary>
        public static bool TryGetTargetErrorDegrees(EyeMotionCalibrationSample sample, out float degrees)
        {
            degrees = default;
            EyeGeometrySample eye = sample.Eye;
            const EyeGeometryFlags required = EyeGeometryFlags.SdkRead | EyeGeometryFlags.WorldTransform
                | EyeGeometryFlags.LeftSdkValid | EyeGeometryFlags.RightSdkValid
                | EyeGeometryFlags.LeftRay | EyeGeometryFlags.RightRay | EyeGeometryFlags.CombinedRay;
            if ((eye.Flags & required) != required
                || !Confidence(eye.MinimumHitConfidence) || !Confidence(eye.LeftConfidence)
                || !Confidence(eye.RightConfidence) || eye.LeftConfidence < eye.MinimumHitConfidence
                || eye.RightConfidence < eye.MinimumHitConfidence
                || !Finite(eye.CombinedOrigin) || !Finite(eye.CombinedDirection)
                || !Finite(sample.TargetPosition)) return false;

            Vector3 ray = eye.CombinedDirection;
            double rayNorm = (double)ray.x * ray.x + (double)ray.y * ray.y + (double)ray.z * ray.z;
            if (Math.Abs(rayNorm - 1d) >= 0.001d) return false;
            double dx = (double)sample.TargetPosition.x - eye.CombinedOrigin.x;
            double dy = (double)sample.TargetPosition.y - eye.CombinedOrigin.y;
            double dz = (double)sample.TargetPosition.z - eye.CombinedOrigin.z;
            double distanceSquared = dx * dx + dy * dy + dz * dz;
            if (distanceSquared <= 0d) return false;
            double dot = ray.x * dx + ray.y * dy + ray.z * dz;
            if (dot <= 0d) return false;
            double cosine = dot / Math.Sqrt(rayNorm * distanceSquared);
            cosine = Math.Max(-1d, Math.Min(1d, cosine));
            degrees = (float)(Math.Acos(cosine) * (180d / Math.PI));
            return Finite(degrees);
        }

        private static bool TryUnitQuaternion(Quaternion q,
            out double x, out double y, out double z, out double w)
        {
            x = y = z = w = 0d;
            if (!Finite(q.x) || !Finite(q.y) || !Finite(q.z) || !Finite(q.w)) return false;
            double norm = (double)q.x * q.x + (double)q.y * q.y + (double)q.z * q.z + (double)q.w * q.w;
            if (Math.Abs(norm - 1d) >= 0.01d) return false;
            double inverseLength = 1d / Math.Sqrt(norm);
            x = q.x * inverseLength; y = q.y * inverseLength;
            z = q.z * inverseLength; w = q.w * inverseLength;
            return true;
        }

        private static bool Confidence(float value) => Finite(value) && value >= 0f && value <= 1f;
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);
    }
}
