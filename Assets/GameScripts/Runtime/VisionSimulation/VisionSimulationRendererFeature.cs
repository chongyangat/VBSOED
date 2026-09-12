// VARID-inspired mobile implementation (upstream 9791949d). Original URP integration.
// This Source Code Form is subject to the Mozilla Public License, v. 2.0.
// If a copy was not distributed, obtain it at https://mozilla.org/MPL/2.0/.
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace GameMain
{
    /// <summary>
    /// Opt-in, rig-camera-only Multipass effect. Disabled mode enqueues no pass and
    /// requests no color input. No compute shaders or render-scale/FPS changes.
    /// </summary>
    public sealed class VisionSimulationRendererFeature : ScriptableRendererFeature
    {
        private SimulationPass m_Pass;
        public override void Create() { m_Pass?.Dispose(); m_Pass = new SimulationPass(); }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (!VisionSimulationRenderState.IsActive)
            { m_Pass?.ReleaseTargets(); return; }
            ref CameraData data = ref renderingData.cameraData;
            if (data.cameraType != CameraType.Game || data.renderType != CameraRenderType.Base
                || !VisionSimulationRenderState.IsTargetCamera(data.camera)) return;
            // Never silently draw the same eye's settings into both array slices.
            if (!data.xr.enabled || data.xr.singlePassEnabled
                || data.cameraTargetDescriptor.dimension != TextureDimension.Tex2D
                || data.cameraTargetDescriptor.volumeDepth > 1)
            {
                VisionSimulationRenderState.Diagnostic = "视觉模拟当前仅支持 XR Multipass 2D 单眼目标；本相机旁路。";
                return;
            }
            int eyeIndex = data.xr.multipassId;
            if (eyeIndex < 0 || eyeIndex > 1) return;
            if (!VisionSimulationRenderState.TryGetEye(eyeIndex, data.GetViewMatrix(), out _, out _)) return;
            m_Pass.ConfigureInput(ScriptableRenderPassInput.Color);
            renderer.EnqueuePass(m_Pass);
        }

        protected override void Dispose(bool disposing) { m_Pass?.Dispose(); m_Pass = null; }

        private sealed class SimulationPass : ScriptableRenderPass
        {
            private Material m_Material;
            private RTHandle m_Source, m_Filled, m_Gaussian1, m_Gaussian2, m_SeedA, m_SeedB;
            private Texture2D m_LeftField, m_RightField;
            private uint m_FieldRevision;
            private VisionSimulationProfile m_FieldProfile;
            private readonly ProfilingSampler m_Profiling = new ProfilingSampler("MOSAIC Visual Simulation");
            private static readonly int Field = Shader.PropertyToID("_VisionField");
            private static readonly int FieldMode = Shader.PropertyToID("_VisionFieldMode");
            private static readonly int Center = Shader.PropertyToID("_VisionCenter");
            private static readonly int InverseProjection = Shader.PropertyToID("_VisionInverseProjection");
            private static readonly int Projection = Shader.PropertyToID("_VisionProjection");
            private static readonly int GaussianStep = Shader.PropertyToID("_VisionGaussianStep");
            private static readonly int Gaussian1 = Shader.PropertyToID("_VisionGaussian1");
            private static readonly int Gaussian2 = Shader.PropertyToID("_VisionGaussian2");
            private static readonly int FillTex = Shader.PropertyToID("_VisionFillTex");
            private static readonly int SourceSize = Shader.PropertyToID("_VisionSourceSize");
            private static readonly int FillSize = Shader.PropertyToID("_VisionFillSize");
            private static readonly int SeedStep = Shader.PropertyToID("_VisionSeedStep");
            private static readonly int Effects = Shader.PropertyToID("_VisionEffects");
            private static readonly int Losses = Shader.PropertyToID("_VisionLosses");

            public SimulationPass()
            {
                // Scene color after its post-processing and before URP final blit/UI overlay.
                renderPassEvent = RenderPassEvent.AfterRenderingPostProcessing;
            }

            public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
            {
                // Direct gates are intentional: calibration may start after AddRenderPasses.
                if (!VisionSimulationRenderState.IsActive) return;
                ref CameraData data = ref renderingData.cameraData;
                int eyeIndex = data.xr.multipassId;
                if (!VisionSimulationRenderState.TryGetEye(eyeIndex, data.GetViewMatrix(), out var eye, out var center)) return;
                if (m_Material == null)
                {
                    Shader shader = Resources.Load<Shader>("MosaicVisionSimulation");
                    if (shader == null || !shader.isSupported)
                    { VisionSimulationRenderState.Diagnostic = "视觉模拟 Shader 不可用：已旁路。"; return; }
                    m_Material = CoreUtils.CreateEngineMaterial(shader);
                }
                EnsureFields();
                bool pyramid = eye.BlurDegrees > 0 || eye.LowFrequencyLoss > 0 || eye.MidFrequencyLoss > 0 || eye.HighFrequencyLoss > 0;
                bool fill = eye.FillStrength > 0;
                bool economy = VisionSimulationRenderState.EffectiveQuality == VisionSimulationQuality.Economy;
                RenderTextureDescriptor desc = data.cameraTargetDescriptor;
                desc.depthBufferBits = 0;
                desc.msaaSamples = 1;
                desc.bindMS = false;
                desc.useMipMap = false;
                desc.autoGenerateMips = false;
                desc.enableRandomWrite = false;
                desc.memoryless = RenderTextureMemoryless.None;
                desc.useDynamicScale = false;
                Allocate(ref m_Source, desc, "_MosaicVisionSource");
                // Keep an eye's intermediates for the other eye and the next frame.
                // Freeing them on a warp-only left eye would otherwise reallocate
                // every frame when the right eye uses blur/fill.
                if (fill) Allocate(ref m_Filled, desc, "_MosaicVisionFilled");
                if (pyramid)
                {
                    var level = desc;
                    int divisor = economy ? 4 : 2;
                    level.width = Mathf.Max(1, desc.width / divisor);
                    level.height = Mathf.Max(1, desc.height / divisor);
                    Allocate(ref m_Gaussian1, level, "_MosaicVisionGaussian1");
                    level.width = Mathf.Max(1, level.width / 2);
                    level.height = Mathf.Max(1, level.height / 2);
                    Allocate(ref m_Gaussian2, level, "_MosaicVisionGaussian2");
                }
                int seedSize = economy ? 128 : 256;
                int iterations = economy ? 7 : 8;
                if (fill)
                {
                    var low = desc;
                    float scale = Mathf.Min(1f, seedSize / (float)Mathf.Max(desc.width, desc.height));
                    low.width = Mathf.Max(1, Mathf.RoundToInt(desc.width * scale));
                    low.height = Mathf.Max(1, Mathf.RoundToInt(desc.height * scale));
                    low.graphicsFormat = UnityEngine.Experimental.Rendering.GraphicsFormat.R16G16B16A16_SFloat;
                    Allocate(ref m_SeedA, low, "_MosaicVisionSeedA", FilterMode.Point);
                    Allocate(ref m_SeedB, low, "_MosaicVisionSeedB", FilterMode.Point);
                }

                Matrix4x4 projection = data.GetGPUProjectionMatrix();
                m_Material.SetTexture(Field, eyeIndex == 0 ? m_LeftField : m_RightField);
                m_Material.SetFloat(FieldMode, eye.Region == VisionSimulationRegion.FullField ? 1 : 0);
                m_Material.SetVector(Center, new Vector4(center.x, center.y, center.z, 0));
                m_Material.SetMatrix(InverseProjection, projection.inverse);
                m_Material.SetMatrix(Projection, projection);
                float maxSigma = Mathf.Max(eye.BlurDegrees, pyramid ? .8f : .001f);
                m_Material.SetVector(Effects, new Vector4(eye.BlurDegrees / maxSigma, eye.WarpDegrees * Mathf.Deg2Rad,
                    eye.FillStrength, pyramid ? 1 : 0));
                m_Material.SetVector(Losses, new Vector4(eye.LowFrequencyLoss, eye.MidFrequencyLoss, eye.HighFrequencyLoss, 0));
                m_Material.SetVector(SourceSize, new Vector4(desc.width, desc.height, 1f / desc.width, 1f / desc.height));
                if (fill) m_Material.SetVector(FillSize, new Vector4(m_SeedA.rt.width, m_SeedA.rt.height,
                    1f / m_SeedA.rt.width, 1f / m_SeedA.rt.height));

                var cmd = CommandBufferPool.Get();
                int count = 2;
                using (new ProfilingScope(cmd, m_Profiling))
                {
                    RTHandle cameraColor = data.renderer.cameraColorTargetHandle;
                    Blitter.BlitCameraTexture(cmd, cameraColor, m_Source);
                    RTHandle working = m_Source;
                    if (fill)
                    {
                        Blitter.BlitCameraTexture(cmd, m_Source, m_SeedA, m_Material, 1);
                        RTHandle read = m_SeedA, write = m_SeedB;
                        for (int step = 1 << (iterations - 1); step >= 1; step >>= 1)
                        {
                            cmd.SetGlobalVector(SeedStep, new Vector4(step / (float)m_SeedA.rt.width,
                                step / (float)m_SeedA.rt.height, 0, 0));
                            Blitter.BlitCameraTexture(cmd, read, write, m_Material, 2);
                            var swap = read; read = write; write = swap;
                        }
                        cmd.SetGlobalTexture(FillTex, read.nameID);
                        Blitter.BlitCameraTexture(cmd, m_Source, m_Filled, m_Material, 3);
                        working = m_Filled;
                        count += iterations + 2;
                    }
                    if (pyramid)
                    {
                        // Angular sigma maps through this eye's actual asymmetric projection.
                        // Two Gaussian levels form three Laplacian bands, unlike VARID's ten.
                        float sigma1 = maxSigma * .35f * Mathf.Deg2Rad;
                        float sigma2 = maxSigma * .93675f * Mathf.Deg2Rad;
                        Vector2 scale = new Vector2(Mathf.Abs(projection.m00), Mathf.Abs(projection.m11)) * .70710678f;
                        cmd.SetGlobalVector(GaussianStep, new Vector4(scale.x * sigma1, scale.y * sigma1, 0, 0));
                        Blitter.BlitCameraTexture(cmd, working, m_Gaussian1, m_Material, 0);
                        cmd.SetGlobalVector(GaussianStep, new Vector4(scale.x * sigma2, scale.y * sigma2, 0, 0));
                        Blitter.BlitCameraTexture(cmd, m_Gaussian1, m_Gaussian2, m_Material, 0);
                        cmd.SetGlobalTexture(Gaussian1, m_Gaussian1.nameID);
                        cmd.SetGlobalTexture(Gaussian2, m_Gaussian2.nameID);
                        count += 2;
                    }
                    Blitter.BlitCameraTexture(cmd, working, cameraColor, m_Material, 4);
                }
                context.ExecuteCommandBuffer(cmd);
                CommandBufferPool.Release(cmd);
                VisionSimulationRenderState.MarkRendered(eyeIndex, count, desc.width, desc.height, fill);
            }

            private void EnsureFields()
            {
                var profile = VisionSimulationRenderState.Profile;
                if (m_LeftField != null && m_RightField != null && m_FieldRevision == VisionSimulationRenderState.AppliedRevision
                    && ReferenceEquals(profile, m_FieldProfile)) return;
                ReleaseTargets();
                m_LeftField = BuildField(profile.Left, "Mosaic Left Angular Field");
                m_RightField = BuildField(profile.Right, "Mosaic Right Angular Field");
                m_FieldRevision = VisionSimulationRenderState.AppliedRevision;
                m_FieldProfile = profile;
            }

            // One-dimensional radial field and normalized radial derivative. It changes
            // only with the profile; gaze motion changes the center, never this texture.
            internal static Texture2D BuildField(VisionSimulationEye eye, string name)
            {
                const int width = 1024;
                var texture = new Texture2D(width, 1, TextureFormat.RGHalf, false, true)
                { name = name, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.HideAndDontSave };
                var colors = new Color[width];
                for (int i = 0; i < width; i++)
                {
                    float angle = 180f * i / (width - 1);
                    float t = Mathf.Clamp01((angle - eye.RadiusDegrees) / eye.FeatherDegrees);
                    float smooth = t * t * (3 - 2 * t);
                    float derivative = 4 * t * (1 - t);
                    float value;
                    if (eye.Region == VisionSimulationRegion.FullField) { value = 1; derivative = 0; }
                    else if (eye.Region == VisionSimulationRegion.Central) { value = 1 - smooth; derivative = -derivative; }
                    else value = smooth;
                    colors[i] = new Color(value, derivative, 0, 0);
                }
                texture.SetPixels(colors);
                texture.Apply(false, true);
                return texture;
            }

            private static void Allocate(ref RTHandle target, RenderTextureDescriptor desc, string name, FilterMode filter = FilterMode.Bilinear)
                => RenderingUtils.ReAllocateIfNeeded(ref target, desc, filter, TextureWrapMode.Clamp, name: name);
            private static void Release(ref RTHandle target) { target?.Release(); target = null; }
            public void ReleaseTargets()
            {
                Release(ref m_Source); Release(ref m_Filled); Release(ref m_Gaussian1); Release(ref m_Gaussian2);
                Release(ref m_SeedA); Release(ref m_SeedB);
                CoreUtils.Destroy(m_LeftField); CoreUtils.Destroy(m_RightField);
                m_LeftField = m_RightField = null;
                m_FieldProfile = null;
            }
            public void Dispose() { ReleaseTargets(); CoreUtils.Destroy(m_Material); m_Material = null; }
        }
    }
}
