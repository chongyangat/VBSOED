using GameMain;
using Mirror;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameLogic
{
    public class ManagerLightController : NetworkBehaviour
    {
        [Header("受控Light列表")]
        public Light[] lights;

        // The supermarket ceiling fixtures are nested prefab lights and are not part
        // of the original serialized list. They are discovered once when the scene
        // is enabled so the existing PC -> Quest intensity message also reaches them.
        private readonly List<DiscoveredLight> m_DiscoveredLights = new List<DiscoveredLight>();
        // A scene main light is rendered independently of URP additional-light
        // limits, so it provides a stable environment-brightness control on Quest.
        private readonly List<DiscoveredLight> m_EnvironmentLights = new List<DiscoveredLight>();
        private readonly Dictionary<Light, float> m_DiscoveredLightBaselines = new Dictionary<Light, float>();
        private readonly List<EmissionTarget> m_EmissionTargets = new List<EmissionTarget>();
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");

        private sealed class EmissionTarget
        {
            public Renderer renderer;
            public int materialIndex;
            public Color baseColor;
            public MaterialPropertyBlock block;
        }

        private sealed class DiscoveredLight
        {
            public Light light;
            public float baseIntensity;
        }

        // Keep the serialized field and NetworkBehaviour for existing scene assets.
        // GameModule-loaded experiment scenes are not Mirror-spawned scene objects;
        // their intensity is replicated by explicit per-scene state messages instead.
        public float globalIntensity = 1f;

        private string m_ScenePath;
        private bool m_HasLoggedSetFailure;
        private float m_PendingEmissionIntensity;
        private bool m_EmissionDirty;

        private void OnEnable()
        {
            // Keep the original scene path on the wire for older Quest builds.
            // SceneLightIntensitySync normalizes it for matching, so AssetBundle
            // and scene-name-only peers remain compatible.
            m_ScenePath = string.IsNullOrEmpty(gameObject.scene.path)
                ? gameObject.scene.name
                : gameObject.scene.path;
            CacheFixtureTargets();
            SceneBrightnessFade.BindScene(m_ScenePath, globalIntensity);
            SceneLightIntensitySync.Bind(m_ScenePath, globalIntensity, ApplyIntensity);
            Debug.LogWarning($"[SceneLightIntensity] Controller scene='{m_ScenePath}' " +
                $"serializedLights={(lights == null ? 0 : lights.Length)} " +
                $"fixtureLights={m_DiscoveredLights.Count} environmentLights={m_EnvironmentLights.Count} " +
                $"emissiveRenderers={m_EmissionTargets.Count}");
        }

        private void OnDisable()
        {
            SceneLightIntensitySync.Unbind(m_ScenePath, ApplyIntensity);
            SceneBrightnessFade.UnbindScene(m_ScenePath);
        }

        private void LateUpdate()
        {
            // UI drag callbacks can arrive more than once in a frame.  Coalesce
            // emission writes so rendering sees at most one batch per frame.
            if (!m_EmissionDirty) return;
            m_EmissionDirty = false;
            ApplyEmission(m_PendingEmissionIntensity);
        }

        public void SetIntensity(float intensity)
        {
            if (!SceneLightIntensitySync.TrySetIntensity(m_ScenePath, intensity) && !m_HasLoggedSetFailure)
            {
                m_HasLoggedSetFailure = true;
                Debug.LogWarning($"[SceneLightIntensity] SetIntensity rejected scene='{m_ScenePath}' value={intensity:F3}");
            }
        }

        void ApplyIntensity(float intensity)
        {
            globalIntensity = intensity;
            SceneBrightnessFade.SetTargetIntensity(m_ScenePath, intensity);
            if (lights != null)
            {
                for (int i = 0; i < lights.Length; i++)
                {
                    if (lights[i] != null)
                    {
                        lights[i].intensity = intensity;
                    }
                }
            }

            for (int i = 0; i < m_DiscoveredLights.Count; i++)
            {
                DiscoveredLight target = m_DiscoveredLights[i];
                if (target.light != null) target.light.intensity = target.baseIntensity * intensity;
            }

            // Drive the main directional light as well.  Most supermarket meshes
            // use baked lightmaps and therefore do not react strongly to point
            // lights; the main light is the stable cross-platform environment cue.
            for (int i = 0; i < m_EnvironmentLights.Count; i++)
            {
                DiscoveredLight target = m_EnvironmentLights[i];
                if (target.light != null) target.light.intensity = target.baseIntensity * intensity;
            }

            m_PendingEmissionIntensity = intensity;
            m_EmissionDirty = true;
        }

        private void ApplyEmission(float intensity)
        {
            // Quest's performant URP preset disables HDR.  The source emission
            // values are HDR (roughly 13-24), so direct multiplication saturates
            // almost the entire 0-5 slider range to white.  Normalize each
            // material to its own authored peak, then apply the slider as a
            // 0-5 brightness control in SDR space.
            float emissionScale = Mathf.Clamp01(intensity / 5f);
            for (int i = 0; i < m_EmissionTargets.Count; i++)
            {
                EmissionTarget target = m_EmissionTargets[i];
                if (target.renderer == null) continue;
                float peak = Mathf.Max(1f, Mathf.Max(target.baseColor.r,
                    Mathf.Max(target.baseColor.g, target.baseColor.b)));
                target.block.SetColor(EmissionColorId, target.baseColor * (emissionScale / peak));
                target.renderer.SetPropertyBlock(target.block, target.materialIndex);
            }
        }

        private void CacheFixtureTargets()
        {
            m_DiscoveredLights.Clear();
            m_EnvironmentLights.Clear();
            m_EmissionTargets.Clear();

            // Keep one scene-local directional light under explicit control.  This
            // scan runs only on scene activation and never while the slider moves.
            Light[] allSceneLights = UnityEngine.Object.FindObjectsOfType<Light>(true);
            for (int i = 0; i < allSceneLights.Length; i++)
            {
                Light light = allSceneLights[i];
                if (light == null || light.type != LightType.Directional
                    || light.gameObject == null || light.gameObject.scene != gameObject.scene
                    || ContainsLight(light)) continue;

                if (!m_DiscoveredLightBaselines.TryGetValue(light, out float baseIntensity))
                {
                    baseIntensity = light.intensity;
                    m_DiscoveredLightBaselines.Add(light, baseIntensity);
                }
                m_EnvironmentLights.Add(new DiscoveredLight
                {
                    light = light,
                    baseIntensity = baseIntensity
                });
            }

            // This runs only on scene activation, never while the slider is dragged.
            // The supermarket fixtures are all under the Ceiling root, so avoid a
            // project-wide FindObjectsOfType scan (important for PC stability).
            GameObject fixtureRoot = GameObject.Find("Ceiling");
            if (fixtureRoot == null) return;

            Light[] sceneLights = fixtureRoot.GetComponentsInChildren<Light>(true);
            for (int i = 0; i < sceneLights.Length; i++)
            {
                Light light = sceneLights[i];
                if (light == null || !IsFixtureTransform(light.transform)) continue;
                if (ContainsLight(light)) continue;
                if (!m_DiscoveredLightBaselines.TryGetValue(light, out float baseIntensity))
                {
                    baseIntensity = light.intensity;
                    m_DiscoveredLightBaselines.Add(light, baseIntensity);
                }
                // These are runtime-controlled fill lights. Their realtime shadows
                // are both expensive and unstable when intensity is changed while
                // the PC camera looks at the ceiling fixtures.
                light.shadows = LightShadows.None;
                m_DiscoveredLights.Add(new DiscoveredLight { light = light, baseIntensity = baseIntensity });
            }

            if (lights != null)
            {
                for (int i = 0; i < lights.Length; i++)
                {
                    if (lights[i] != null) lights[i].shadows = LightShadows.None;
                }
            }

            Renderer[] sceneRenderers = fixtureRoot.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < sceneRenderers.Length; i++)
            {
                Renderer renderer = sceneRenderers[i];
                if (renderer == null) continue;

                Material[] materials = renderer.sharedMaterials;
                for (int materialIndex = 0; materialIndex < materials.Length; materialIndex++)
                {
                    Material material = materials[materialIndex];
                    // URP Lit exposes _EmissionColor on every material, even when
                    // emission is disabled.  Updating those property blocks has no
                    // visible effect but causes a large render-state churn while a
                    // slider is dragged.  Keep only real emission variants.
                    if (material == null || !material.HasProperty(EmissionColorId)
                        || !material.IsKeywordEnabled("_EMISSION")
                        || (!IsFixtureTransform(renderer.transform) && !IsFixtureMaterial(material))) continue;

                    var block = new MaterialPropertyBlock();
                    renderer.GetPropertyBlock(block, materialIndex);
                    m_EmissionTargets.Add(new EmissionTarget
                    {
                        renderer = renderer,
                        materialIndex = materialIndex,
                        baseColor = material.GetColor(EmissionColorId),
                        block = block
                    });
                }
            }
        }

        private bool ContainsLight(Light candidate)
        {
            if (lights != null)
                for (int i = 0; i < lights.Length; i++)
                    if (lights[i] == candidate) return true;
            for (int i = 0; i < m_DiscoveredLights.Count; i++)
                if (m_DiscoveredLights[i].light == candidate) return true;
            return false;
        }

        private static bool IsFixtureTransform(Transform transform)
        {
            for (Transform current = transform; current != null; current = current.parent)
            {
                string name = current.gameObject.name;
                if (name.StartsWith("Neon_dwd6wi", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("Rooflight_9ecem1", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static bool IsFixtureMaterial(Material material)
        {
            string name = material.name;
            return name.IndexOf("Neon_dwd6wi", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Rooflight_9ecem1", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
