using System;

namespace GameMain
{
    public enum VisionSimulationPerformanceWarning { None, High, Severe }

    /// <summary>
    /// Warning-only monitor for manual continuous overlay. The legacy type name is retained;
    /// neither startup nor runtime measurements veto rendering or change the selected quality.
    /// </summary>
    public sealed class VisionSimulationBudgetGuard
    {
        public bool Baselining => false;
        public bool Suspended { get; private set; }
        public VisionSimulationQuality EffectiveQuality { get; private set; }
        public VisionSimulationPerformanceWarning Warning { get; private set; }
        public string Reason { get; private set; } = "视觉模拟已关闭。";
        private bool m_Running;

        public void Begin(VisionSimulationQuality quality)
        {
            EffectiveQuality = quality; Suspended = false; m_Running = true;
            Warning = VisionSimulationPerformanceWarning.None;
            Reason = "手动持续叠加：不等待性能基线，按所选档位施加效果；等待性能采样。";
        }

        public void Observe(double seconds, int frames, double gpuMs, bool eligible)
        {
            if (!m_Running || !eligible || !Finite(seconds) || seconds <= 0 || frames < 1) return;
            double fps = frames / seconds;
            if (!Finite(fps) || fps <= 0) return;
            Warning = ClassifyWarning(fps, gpuMs);
            switch (Warning)
            {
                case VisionSimulationPerformanceWarning.Severe:
                    Reason = "性能告警：负载过高，效果仍按所选档位叠加；请按需手动关闭视觉模拟。";
                    break;
                case VisionSimulationPerformanceWarning.High:
                    Reason = "性能告警：72Hz余量较低，未自动降档或暂停；请观察帧率并按需手动关闭。";
                    break;
                default:
                    Reason = "手动持续叠加：按所选档位施加效果，性能监测仅告警，不自动降档或暂停。";
                    break;
            }
        }

        public static VisionSimulationPerformanceWarning ClassifyWarning(double fps, double gpuMs)
        {
            bool hasFps = Finite(fps) && fps > 0;
            bool hasGpu = Finite(gpuMs) && gpuMs > 0;
            if ((hasFps && fps < 60) || (hasGpu && gpuMs >= 16))
                return VisionSimulationPerformanceWarning.Severe;
            if ((hasFps && fps < 70) || (hasGpu && gpuMs >= 13.3))
                return VisionSimulationPerformanceWarning.High;
            return VisionSimulationPerformanceWarning.None;
        }

        public void Stop(string reason)
        { m_Running = false; Suspended = true; Warning = VisionSimulationPerformanceWarning.None; Reason = reason; }

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
