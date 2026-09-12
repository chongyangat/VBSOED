using System;

namespace GameMain
{
    /// <summary>Only changes the optional effect, never the scene resolution, target frame rate, or other modules.</summary>
    public sealed class VisionSimulationBudgetGuard
    {
        public bool Baselining { get; private set; }
        public bool Suspended { get; private set; }
        public VisionSimulationQuality EffectiveQuality { get; private set; }
        public double BaselineFps { get; private set; }
        public double BaselineGpuMs { get; private set; }
        public string Reason { get; private set; } = "视觉模拟已关闭。";
        private double m_BaselineSeconds, m_BaselineFrames, m_BaselineGpuSum, m_BadSeconds, m_SettlingSeconds;
        private int m_BaselineGpuCount;

        public void Begin(VisionSimulationQuality quality)
        {
            EffectiveQuality = quality; Baselining = true; Suspended = false;
            BaselineFps = BaselineGpuMs = 0;
            m_BaselineSeconds = m_BaselineFrames = m_BaselineGpuSum = m_BadSeconds = m_SettlingSeconds = 0;
            m_BaselineGpuCount = 0;
            Reason = "正在采样未施加效果的帧率基线。";
        }

        public void Observe(double seconds, int frames, double gpuMs, bool eligible)
        {
            if (Suspended || !eligible || !Finite(seconds) || seconds <= 0 || frames < 1) return;
            double fps = frames / seconds;
            bool hasGpu = Finite(gpuMs) && gpuMs > 0;
            if (Baselining)
            {
                m_BaselineSeconds += seconds; m_BaselineFrames += frames;
                if (hasGpu) { m_BaselineGpuSum += gpuMs; m_BaselineGpuCount++; }
                if (m_BaselineSeconds < 1.0) return;
                BaselineFps = m_BaselineFrames / m_BaselineSeconds;
                BaselineGpuMs = m_BaselineGpuCount > 0 ? m_BaselineGpuSum / m_BaselineGpuCount : 0;
                Baselining = false;
                if (BaselineFps < 70 || BaselineGpuMs >= 13.3)
                {
                    Suspended = true;
                    Reason = "性能保护：场景基线没有足够的72Hz余量，视觉模拟已暂停。";
                }
                else { m_SettlingSeconds = .5; Reason = "视觉模拟已启用，保持原场景设置。"; }
                return;
            }
            // Severe pressure must not wait through warm-up + two quality tiers:
            // the existing scene adapter degrades global quality after 1.5 seconds below 60 FPS.
            if (fps < 60 || (hasGpu && gpuMs >= 16))
            {
                Suspended = true;
                Reason = "性能保护：本采样窗负载过高，立即暂停视觉模拟。";
                return;
            }
            // Allow initial shader/RT warm-up to settle, then evaluate sustained pressure.
            if (m_SettlingSeconds > 0) { m_SettlingSeconds -= seconds; return; }
            double fpsFloor = Math.Max(70, Math.Min(72, BaselineFps) - 1.5);
            bool pressure = fps < fpsFloor || (hasGpu && (gpuMs >= 13.5 ||
                (BaselineGpuMs > 0 && gpuMs - BaselineGpuMs > 2)));
            m_BadSeconds = pressure ? m_BadSeconds + seconds : 0;
            if (m_BadSeconds < .9) return;
            m_BadSeconds = 0;
            if (EffectiveQuality == VisionSimulationQuality.Balanced)
            {
                EffectiveQuality = VisionSimulationQuality.Economy;
                m_SettlingSeconds = .5;
                Reason = "性能保护：仅将视觉模拟降至节能档，原场景设置未改。";
            }
            else
            {
                Suspended = true;
                Reason = "性能保护：视觉模拟已暂停；调整参数后点击应用可重新测量。";
            }
        }

        public void Stop(string reason)
        { Baselining = false; Suspended = true; Reason = reason; }

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
