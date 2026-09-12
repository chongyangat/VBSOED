// VARID-inspired mobile implementation. See THIRD-PARTY-NOTICES in this module.
// This Source Code Form is subject to the Mozilla Public License, v. 2.0.
// If a copy was not distributed, obtain it at https://mozilla.org/MPL/2.0/.
using GameLogic;
using UnityEngine;

namespace GameMain
{
    /// <summary>Main-thread bridge only. Raw scientific eye samples are never modified.</summary>
    public static class VisionSimulationRenderState
    {
        private static VisionSimulationProfile s_Profile;
        private static Camera s_CenterCamera, s_LeftCamera, s_RightCamera;
        private static EyeGeometrySample s_Gaze;
        private static double s_GazeReceivedRealtime;
        private static bool s_HasGaze;
        public static bool Suspended { get; set; }
        public static VisionSimulationQuality EffectiveQuality { get; set; }
        public static uint AppliedRevision { get; private set; }
        public static int LastRenderedFrame { get; private set; } = -1;
        public static int LeftLastRenderedFrame { get; private set; } = -1;
        public static int RightLastRenderedFrame { get; private set; } = -1;
        // EstimatedPassCount is the most recently rendered eye's own draw count.
        // FramePassCount sums this feature's draws for all eyes in LastRenderedFrame.
        public static int EstimatedPassCount { get; private set; }
        public static int FramePassCount { get; private set; }
        public static int ViewportWidth { get; private set; }
        public static int ViewportHeight { get; private set; }
        public static string Diagnostic { get; internal set; } = "视觉模拟关闭。";
        public static string LeftDiagnostic { get; internal set; } = "尚未渲染。";
        public static string RightDiagnostic { get; internal set; } = "尚未渲染。";
        public static double AppliedSdkTime { get; private set; }
        public static uint AppliedGazeSequence { get; private set; }
        public static bool IsActive => s_Profile != null && s_Profile.HasEffect && !Suspended
            && !QuestEyeTrackingValidation.IsRunning && !QuestEyeMotionCalibration.IsRunning;
        internal static VisionSimulationProfile Profile => s_Profile;

        public static void Apply(VisionSimulationProfile profile, uint revision)
        {
            if (!VisionSimulationProtocol.TryValidate(profile, out string reason))
                throw new System.ArgumentException(reason, nameof(profile));
            s_Profile = VisionSimulationProtocol.Clone(profile);
            AppliedRevision = revision;
            EffectiveQuality = profile.Quality;
            LastRenderedFrame = -1;
            LeftLastRenderedFrame = RightLastRenderedFrame = -1;
            EstimatedPassCount = FramePassCount = 0;
            ViewportWidth = ViewportHeight = 0;
            AppliedSdkTime = 0;
            AppliedGazeSequence = 0;
            LeftDiagnostic = profile.Left.HasEffect ? "等待左眼渲染。" : "左眼效果关闭。";
            RightDiagnostic = profile.Right.HasEffect ? "等待右眼渲染。" : "右眼效果关闭。";
            Diagnostic = profile.HasEffect ? "等待 Quest 眼相机渲染。" : "视觉模拟关闭。";
        }

        public static void SetRig(OVRCameraRig rig)
        {
            s_CenterCamera = rig != null && rig.centerEyeAnchor != null ? rig.centerEyeAnchor.GetComponent<Camera>() : null;
            s_LeftCamera = rig != null && rig.leftEyeAnchor != null ? rig.leftEyeAnchor.GetComponent<Camera>() : null;
            s_RightCamera = rig != null && rig.rightEyeAnchor != null ? rig.rightEyeAnchor.GetComponent<Camera>() : null;
        }

        public static void SetGaze(EyeGeometrySample sample)
        {
            s_Gaze = sample;
            s_GazeReceivedRealtime = Time.realtimeSinceStartupAsDouble;
            s_HasGaze = true;
        }

        public static void Clear()
        {
            s_Profile = null;
            s_HasGaze = false;
            s_CenterCamera = s_LeftCamera = s_RightCamera = null;
            Suspended = false;
            LastRenderedFrame = -1;
            LeftLastRenderedFrame = RightLastRenderedFrame = -1;
            EstimatedPassCount = FramePassCount = 0;
            ViewportWidth = ViewportHeight = 0;
            AppliedRevision = 0;
            AppliedSdkTime = 0;
            AppliedGazeSequence = 0;
            Diagnostic = "视觉模拟关闭。";
            LeftDiagnostic = "左眼效果关闭。";
            RightDiagnostic = "右眼效果关闭。";
        }

        internal static bool IsTargetCamera(Camera camera) => camera != null
            && (camera == s_CenterCamera || camera == s_LeftCamera || camera == s_RightCamera);

        internal static bool TryGetEye(int eyeIndex, Matrix4x4 view, out VisionSimulationEye eye, out Vector3 centerView)
        {
            eye = null;
            centerView = Vector3.back;
            if (!IsActive) return false;
            eye = eyeIndex == 0 ? s_Profile.Left : s_Profile.Right;
            if (eye == null || !eye.HasEffect) return false;
            if (eye.Region == VisionSimulationRegion.FullField && eye.BlurDegrees == 0
                && eye.LowFrequencyLoss == 0 && eye.MidFrequencyLoss == 0 && eye.HighFrequencyLoss == 0 && eye.FillStrength == 0)
            { SetEyeDiagnostic(eyeIndex, "均匀全视野没有形变梯度：本眼无有效效果。" ); return false; }
            Vector3 forward = Vector3.forward;
            if (s_Profile.FollowGaze)
            {
                double ageMs = (Time.realtimeSinceStartupAsDouble - s_GazeReceivedRealtime) * 1000d
                    + System.Math.Max(0d, (s_Gaze.ReadOvrSeconds - s_Gaze.PoseOvrSeconds) * 1000d);
                bool valid = s_HasGaze && s_Gaze.Has(EyeGeometryFlags.Timing)
                    && s_Gaze.Has(EyeGeometryFlags.SdkRead) && s_Gaze.Has(EyeGeometryFlags.WorldTransform)
                    && s_Gaze.Has(eyeIndex == 0 ? EyeGeometryFlags.LeftRay : EyeGeometryFlags.RightRay)
                    && EyeGeometryCodec.Finite(ageMs) && ageMs >= 0 && ageMs <= s_Profile.MaxGazeAgeMs
                    && (eyeIndex == 0 ? s_Gaze.LeftConfidence : s_Gaze.RightConfidence) >= Mathf.Max(.5f, s_Gaze.MinimumHitConfidence);
                Vector3 direction = eyeIndex == 0 ? s_Gaze.LeftDirection : s_Gaze.RightDirection;
                if (!valid || !EyeGeometryCodec.Finite(direction) || direction.sqrMagnitude < .9f)
                { SetEyeDiagnostic(eyeIndex, "眼动无效或过期：本眼效果旁路。" ); return false; }
                Vector3 local = view.MultiplyVector(direction).normalized;
                if (local.z >= -.01f)
                { SetEyeDiagnostic(eyeIndex, "眼动方向不在相机前方：本眼效果旁路。" ); return false; }
                forward = new Vector3(local.x, local.y, -local.z);
            }
            Vector3 shifted = Quaternion.Euler(-eye.CenterPitchDegrees, eye.CenterYawDegrees, 0) * forward;
            centerView = new Vector3(shifted.x, shifted.y, -shifted.z).normalized;
            return true;
        }

        internal static void SetEyeDiagnostic(int eyeIndex, string reason)
        {
            if (eyeIndex == 0) LeftDiagnostic = reason; else RightDiagnostic = reason;
            Diagnostic = reason;
        }

        internal static void MarkRendered(int eyeIndex, int count, int width, int height, bool fill)
        {
            if (LastRenderedFrame != Time.frameCount) FramePassCount = 0;
            LastRenderedFrame = Time.frameCount;
            if (eyeIndex == 0) LeftLastRenderedFrame = Time.frameCount;
            else RightLastRenderedFrame = Time.frameCount;
            EstimatedPassCount = count;
            FramePassCount += count;
            ViewportWidth = width;
            ViewportHeight = height;
            AppliedSdkTime = s_Profile.FollowGaze ? s_Gaze.PoseOvrSeconds : 0;
            AppliedGazeSequence = s_Profile.FollowGaze ? s_Gaze.Sequence : 0;
            SetEyeDiagnostic(eyeIndex, fill
                ? "已渲染；有界邻域填补，未覆盖区域为中性灰。"
                : "已渲染；移动版三频带算法。" );
        }
    }
}
