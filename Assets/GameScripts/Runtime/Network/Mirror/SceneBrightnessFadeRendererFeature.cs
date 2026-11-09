using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace GameMain
{
    /// <summary>
    /// Covers the actual XR viewport, independent of each eye's asymmetric
    /// projection and near-plane geometry. It is one constant-color draw with
    /// no texture copy, temporary render target, or per-object lighting work.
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
            private bool m_ShaderErrorLogged;
            private readonly MaterialPropertyBlock m_Properties = new MaterialPropertyBlock();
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

                m_Properties.SetFloat(Brightness, brightness);
                var cmd = CommandBufferPool.Get();
                using (new ProfilingScope(cmd, m_Profiling))
                {
                    // URP binds the current camera color target and XR viewport
                    // for the pass. No Blit or temporary RT is allocated.
                    CoreUtils.DrawFullScreen(cmd, m_Material, m_Properties);
                }
                context.ExecuteCommandBuffer(cmd);
                if (brightness <= 0f)
                    QuestStudyPalmMenu.MarkBlackedOut(renderingData.cameraData.camera);
                CommandBufferPool.Release(cmd);
            }

            public void Dispose()
            {
                CoreUtils.Destroy(m_Material);
                m_Material = null;
            }
        }
    }
}
