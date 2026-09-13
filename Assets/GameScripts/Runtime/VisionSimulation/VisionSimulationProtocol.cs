using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Mirror;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace GameMain
{
    public enum VisionSimulationRegion { FullField, Central, Peripheral }
    public enum VisionSimulationQuality { Economy, Balanced }
    public enum VisionSimulationCommand : byte { Query, Apply, Stop, Heartbeat }
    public enum VisionSimulationPreset { Normal, DiffuseBlur, CentralLoss, PeripheralLoss, Distortion }

    [Serializable]
    public sealed class VisionSimulationEye
    {
        public bool Enabled = true;
        public VisionSimulationRegion Region = VisionSimulationRegion.FullField;
        public float RadiusDegrees = 10f;
        public float FeatherDegrees = 3f;
        public float CenterYawDegrees, CenterPitchDegrees;
        public float BlurDegrees;
        public float LowFrequencyLoss, MidFrequencyLoss, HighFrequencyLoss;
        public float FillStrength, WarpDegrees;
        public bool HasEffect => Enabled && (BlurDegrees > 0 || LowFrequencyLoss > 0 ||
            MidFrequencyLoss > 0 || HighFrequencyLoss > 0 || FillStrength > 0 || WarpDegrees != 0);
    }

    [Serializable]
    public sealed class VisionSimulationProfile
    {
        public int Version = VisionSimulationProtocol.Version;
        public string PerformancePolicy = VisionSimulationProtocol.PerformancePolicy;
        public string Name = "正常视野";
        public bool Enabled;
        public bool FollowGaze = true;
        public float MaxGazeAgeMs = 100f;
        public VisionSimulationQuality Quality = VisionSimulationQuality.Economy;
        public VisionSimulationEye Left = new VisionSimulationEye();
        public VisionSimulationEye Right = new VisionSimulationEye();
        public bool HasEffect => Enabled && ((Left != null && Left.HasEffect) || (Right != null && Right.HasEffect));
    }

    public struct VisionSimulationControl : NetworkMessage
    {
        public int Version;
        public uint Session, Revision;
        public VisionSimulationCommand Command;
        public string ProfileJson;
    }

    public struct VisionSimulationStatus : NetworkMessage
    {
        public int Version;
        public uint Session, Revision;
        public bool Accepted, Enabled, Rendering, Suspended, BudgetSuspended;
        public bool LeftRendering, RightRendering;
        public VisionSimulationQuality EffectiveQuality;
        public string Reason, ProfileHash;
        public string LeftReason, RightReason;
        public float Fps, CpuFrameMs, GpuFrameMs;
        public int RenderPassCount, RenderWidth, RenderHeight, LastRenderedFrame;
        public double QuestUnixMs, SdkTime;
        public uint GazeSequence;
    }

    /// <summary>Explicit mobile simulation settings; none of these presets is a clinical diagnosis or a fitted patient model.</summary>
    public static class VisionSimulationProtocol
    {
        // v2 replaces performance veto/downgrade with manual continuous overlay.
        // Keep the wire message layout unchanged so v1 peers can reject this version safely.
        public const int Version = 2;
        public const string PerformancePolicy = "ManualContinuous";
        public const string MethodId = "MOSAIC-VARID-inspired-mobile-angular-v1";
        public const int MaximumJsonLength = 8192;
        public const double HeartbeatTimeoutSeconds = 5;
        public const double StatusIntervalSeconds = 0.5;

        public static VisionSimulationProfile Clone(VisionSimulationProfile profile)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            return JsonUtility.FromJson<VisionSimulationProfile>(JsonUtility.ToJson(profile));
        }

        public static string Hash(VisionSimulationProfile profile)
        {
            byte[] data = Encoding.UTF8.GetBytes(JsonUtility.ToJson(profile));
            using (var sha = SHA256.Create())
            {
                byte[] digest = sha.ComputeHash(data);
                var result = new StringBuilder(64);
                foreach (byte value in digest) result.Append(value.ToString("x2"));
                return result.ToString();
            }
        }

        public static bool TryParse(string json, out VisionSimulationProfile profile, out string reason)
        {
            profile = null;
            if (string.IsNullOrWhiteSpace(json) || json.Length > MaximumJsonLength)
            { reason = "视觉配置为空或过大。"; return false; }
            try
            {
                // Unity JsonUtility synthesizes missing nested objects. Inspect actual JSON tokens first.
                // Newtonsoft is already a runtime dependency of this project; no CLR type deserialization is used.
                JObject envelope;
                using (var reader = new JsonTextReader(new StringReader(json)) { MaxDepth = 8, DateParseHandling = DateParseHandling.None })
                {
                    envelope = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                    if (reader.Read()) { reason = "配置只能包含一个JSON对象。"; return false; }
                }
                if (envelope["Version"]?.Type != JTokenType.Integer || (int)envelope["Version"] != Version ||
                    envelope["PerformancePolicy"]?.Type != JTokenType.String ||
                    (string)envelope["PerformancePolicy"] != PerformancePolicy ||
                    envelope["Left"]?.Type != JTokenType.Object || envelope["Right"]?.Type != JTokenType.Object)
                { reason = "配置须显式包含Version=2、PerformancePolicy=ManualContinuous及Left、Right双眼参数；旧配置请确认新策略后重新导出。"; return false; }
                profile = JsonUtility.FromJson<VisionSimulationProfile>(json);
                if (!TryValidate(profile, out reason)) { profile = null; return false; }
                return true;
            }
            catch (Exception e)
            { reason = "无法解析视觉配置：" + e.Message; return false; }
        }

        public static bool TryValidate(VisionSimulationProfile profile, out string reason)
        {
            reason = null;
            if (profile == null || profile.Version != Version)
                reason = "视觉配置版本不兼容。";
            else if (!string.Equals(profile.PerformancePolicy, PerformancePolicy, StringComparison.Ordinal))
                reason = "视觉模拟仅支持手动持续叠加策略（ManualContinuous）。";
            else if (string.IsNullOrWhiteSpace(profile.Name) || profile.Name.Length > 80)
                reason = "配置名称应为1至80个字符。";
            else if (!Enum.IsDefined(typeof(VisionSimulationQuality), profile.Quality))
                reason = "未知视觉模拟质量档位。";
            else if (!Range(profile.MaxGazeAgeMs, 50, 200))
                reason = "眼动过期阈值必须为50至200毫秒。";
            else if (!ValidateEye(profile.Left) || !ValidateEye(profile.Right))
                reason = "左右眼参数缺失或越界：半径2–45°、过渡0.5–20°、偏心±30°、模糊0–3°、损失0–1、扭曲±3°；全视野不能回填或扭曲。";
            return reason == null;
        }

        private static bool ValidateEye(VisionSimulationEye eye)
        {
            return eye != null && Enum.IsDefined(typeof(VisionSimulationRegion), eye.Region)
                && Range(eye.RadiusDegrees, 2, 45) && Range(eye.FeatherDegrees, .5f, 20)
                && Range(eye.CenterYawDegrees, -30, 30) && Range(eye.CenterPitchDegrees, -30, 30)
                && Range(eye.BlurDegrees, 0, 3) && Range(eye.LowFrequencyLoss, 0, 1)
                && Range(eye.MidFrequencyLoss, 0, 1) && Range(eye.HighFrequencyLoss, 0, 1)
                && Range(eye.FillStrength, 0, 1) && Range(eye.WarpDegrees, -3, 3)
                // Full-field fill has no seeds; a constant full-field mask has no gradient for boundary warp.
                && !(eye.Region == VisionSimulationRegion.FullField && (eye.FillStrength > 0 || eye.WarpDegrees != 0));
        }

        private static bool Range(float value, float minimum, float maximum)
        { return !float.IsNaN(value) && !float.IsInfinity(value) && value >= minimum && value <= maximum; }

        public static VisionSimulationProfile CreatePreset(VisionSimulationPreset preset)
        {
            var profile = new VisionSimulationProfile { Enabled = preset != VisionSimulationPreset.Normal };
            var eye = profile.Left;
            switch (preset)
            {
                case VisionSimulationPreset.Normal: break;
                case VisionSimulationPreset.DiffuseBlur:
                    profile.Name = "弥漫模糊（示意）"; eye.BlurDegrees = .7f;
                    eye.HighFrequencyLoss = .35f; eye.MidFrequencyLoss = .15f; break;
                case VisionSimulationPreset.CentralLoss:
                    profile.Name = "中心视野缺损（示意）"; eye.Region = VisionSimulationRegion.Central;
                    eye.RadiusDegrees = 7; eye.FeatherDegrees = 2; eye.FillStrength = 1; break;
                case VisionSimulationPreset.PeripheralLoss:
                    profile.Name = "周边视野缺损（示意）"; eye.Region = VisionSimulationRegion.Peripheral;
                    eye.RadiusDegrees = 20; eye.FeatherDegrees = 5; eye.BlurDegrees = 2;
                    eye.LowFrequencyLoss = .8f; eye.MidFrequencyLoss = 1; eye.HighFrequencyLoss = 1; break;
                case VisionSimulationPreset.Distortion:
                    profile.Name = "中心形变（示意）"; eye.Region = VisionSimulationRegion.Central;
                    eye.RadiusDegrees = 10; eye.FeatherDegrees = 4; eye.WarpDegrees = 1; break;
                default: throw new ArgumentOutOfRangeException(nameof(preset));
            }
            profile.Right = JsonUtility.FromJson<VisionSimulationEye>(JsonUtility.ToJson(eye));
            return profile;
        }
    }
}
