using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace GameMain
{
    /// <summary>
    /// Covers the actual XR viewport, independent of each eye's asymmetric
    /// projection and near-plane geometry. It performs one XR-aware source copy
    /// and one fullscreen multiply, with no per-object lighting work.
    /// </summary>
    [DisallowMultipleRendererFeature]
    public sealed class SceneBrightnessFadeRendererFeature : ScriptableRendererFeature
    {
        private FadePass m_Pass;

        public override void Create()
        {
            m_Pass?.Dispose();
            m_Pass = new FadePass();
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            ref CameraData data = ref renderingData.cameraData;
            if (!data.xr.enabled || data.cameraType != CameraType.Game
                || data.renderType != CameraRenderType.Base || data.camera.targetTexture != null
                || !SceneBrightnessFade.TryGetQuestBrightness(out _)) return;

            renderer.EnqueuePass(m_Pass);
        }

        protected override void Dispose(bool disposing)
        {
            m_Pass?.Dispose();
            m_Pass = null;
        }

        private sealed class FadePass : ScriptableRenderPass
        {
            private Material m_Material;
            private RTHandle m_Source;
            private bool m_ShaderErrorLogged;
            private readonly ProfilingSampler m_Profiling = new ProfilingSampler("MOSAIC Scene Brightness");
            private static readonly int Brightness = Shader.PropertyToID("_SceneBrightness");

            public FadePass()
            {
                // URP 14 uses this exact event to decide whether post-processing
                // can resolve directly to the final target. The fade is applied
                // after any vision simulation pass at the same event ordering.
                renderPassEvent = RenderPassEvent.AfterRenderingPostProcessing;
            }

            public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
            {
                if (!SceneBrightnessFade.TryGetQuestBrightness(out float brightness)) return;
                if (m_Material == null)
                {
                    Shader shader = Resources.Load<Shader>("MosaicSceneBrightnessFade");
                    if (shader == null || !shader.isSupported)
                    {
                        if (!m_ShaderErrorLogged)
                        {
                            Debug.LogError("[SceneBrightnessFade] Full-screen shader missing or unsupported.");
                            m_ShaderErrorLogged = true;
                        }
                        return;
                    }
                    m_Material = CoreUtils.CreateEngineMaterial(shader);
                }

                ref CameraData cameraData = ref renderingData.cameraData;
                RenderTextureDescriptor descriptor = cameraData.cameraTargetDescriptor;
                descriptor.depthBufferBits = 0;
                descriptor.msaaSamples = 1;
                descriptor.bindMS = false;
                descriptor.useMipMap = false;
                descriptor.autoGenerateMips = false;
                descriptor.enableRandomWrite = false;
                descriptor.memoryless = RenderTextureMemoryless.None;
                descriptor.useDynamicScale = false;
                RenderingUtils.ReAllocateIfNeeded(
                    ref m_Source,
                    descriptor,
                    FilterMode.Bilinear,
                    TextureWrapMode.Clamp,
                    name: "_MosaicSceneBrightnessSource");

                m_Material.SetFloat(Brightness, brightness);
                var cmd = CommandBufferPool.Get();
                using (new ProfilingScope(cmd, m_Profiling))
                {
                    // Use URP's XR-aware Blitter instead of drawing directly to
                    // the camera target. The direct DrawFullScreen path could
                    // address the wrong multiview slice on Quest Vulkan and was
                    // correlated with right-eye corruption/GPU page faults.
                    RTHandle cameraColor = cameraData.renderer.cameraColorTargetHandle;
                    Blitter.BlitCameraTexture(cmd, cameraColor, m_Source);
                    Blitter.BlitCameraTexture(cmd, m_Source, cameraColor, m_Material, 0);
                }
                context.ExecuteCommandBuffer(cmd);
                CommandBufferPool.Release(cmd);
            }

            public void Dispose()
            {
                m_Source?.Release();
                m_Source = null;
                CoreUtils.Destroy(m_Material);
                m_Material = null;
            }
        }
    }
}
