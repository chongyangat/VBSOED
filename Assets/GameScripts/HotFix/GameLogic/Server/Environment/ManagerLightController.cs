using GameMain;
using Mirror;
using UnityEngine;

namespace GameLogic
{
    public class ManagerLightController : NetworkBehaviour
    {
        [Header("受控Light列表")]
        public Light[] lights;

        // Keep the serialized field and NetworkBehaviour for existing scene assets.
        // GameModule-loaded experiment scenes are not Mirror-spawned scene objects;
        // their intensity is replicated by explicit per-scene state messages instead.
        public float globalIntensity = 1f;

        private string m_ScenePath;
        private float m_ReferenceIntensity = 1f;
        private float m_BaseAmbientIntensity;
        private float m_BaseReflectionIntensity;
        private bool m_RenderSettingsCaptured;

        private void OnEnable()
        {
            // AssetBundle/YooAsset scenes normally expose the full asset path, but
            // some runtime loaders only populate Scene.name. Use the same fallback
            // on both peers so a missing path cannot prevent Quest subscription.
            m_ScenePath = string.IsNullOrEmpty(gameObject.scene.path)
                ? gameObject.scene.name
                : gameObject.scene.path;
            if (!m_RenderSettingsCaptured)
            {
                float absoluteIntensity = Mathf.Abs(globalIntensity);
                m_ReferenceIntensity = absoluteIntensity > 0.0001f ? absoluteIntensity : 1f;
                m_BaseAmbientIntensity = RenderSettings.ambientIntensity;
                m_BaseReflectionIntensity = RenderSettings.reflectionIntensity;
                m_RenderSettingsCaptured = true;
            }
            SceneLightIntensitySync.Bind(m_ScenePath, globalIntensity, ApplyIntensity);
        }

        private void OnDisable() => SceneLightIntensitySync.Unbind(m_ScenePath, ApplyIntensity);

        public void SetIntensity(float intensity)
        {
            SceneLightIntensitySync.TrySetIntensity(m_ScenePath, intensity);
        }

        void ApplyIntensity(float intensity)
        {
            globalIntensity = intensity;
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

            // Static geometry in the Supermarket is primarily lit by baked
            // lightmaps. Scale the runtime ambient/reflection contribution as
            // well, so Quest receives a visible scene-wide brightness change.
            float scale = intensity / m_ReferenceIntensity;
            RenderSettings.ambientIntensity = Mathf.Max(0f, m_BaseAmbientIntensity * scale);
            RenderSettings.reflectionIntensity = Mathf.Max(0f, m_BaseReflectionIntensity * scale);
        }
    }
}
