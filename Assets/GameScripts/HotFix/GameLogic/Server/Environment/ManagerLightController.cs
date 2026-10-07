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

        private void OnEnable()
        {
            m_ScenePath = gameObject.scene.path;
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
            if (lights == null) return;
            for (int i = 0; i < lights.Length; i++)
            {
                if (lights[i] != null)
                {
                    lights[i].intensity = intensity;
                }
            }
        }
    }
}
