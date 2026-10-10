using UnityEngine;
#if UNITY_5_3_OR_NEWER
using UnityEngine.UI;
using UnityEngine.XR;
#endif

namespace GameMain
{
    /// <summary>
    /// Smooth brightness for baked-light scenes. Quest uses a URP full-screen
    /// draw; desktop uses an overlay below the operator UI. Neither path changes
    /// baked-light receivers or enables extra realtime lights.
    /// </summary>
    public sealed class SceneBrightnessFade : MonoBehaviour
    {
#if UNITY_5_3_OR_NEWER
        private const float MaxIntensity = 5f;
        private const float SmoothTimeSeconds = 0.22f;
        private const float VisualGamma = 1.35f;
        private const float ActiveAlphaEpsilon = 0.0005f;
        private const int DesktopFadeCanvasSortingOrder = -32768;

        private static SceneBrightnessFade s_Instance;

        private Image m_Image;
        private string m_ActiveScenePath;
        private float m_CurrentBrightness = 1f;
        private float m_TargetBrightness = 1f;
        private float m_SmoothVelocity;
        private bool m_HasTarget;

        /// <summary>Returns the local smoothed value used by the Quest render pass.</summary>
        internal static bool TryGetQuestBrightness(out float brightness)
        {
            brightness = 1f;
            if (s_Instance == null || Application.platform != RuntimePlatform.Android
                || !XRSettings.isDeviceActive || !s_Instance.m_HasTarget)
                return false;

            brightness = Mathf.Clamp01(s_Instance.m_CurrentBrightness);
            return brightness < 1f - ActiveAlphaEpsilon;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Bootstrap() => EnsureInstance();

        private static SceneBrightnessFade EnsureInstance()
        {
            if (s_Instance != null) return s_Instance;
            var host = new GameObject("[Network] Scene Brightness Fade");
            DontDestroyOnLoad(host);
            s_Instance = host.AddComponent<SceneBrightnessFade>();
            return s_Instance;
        }

        /// <summary>Apply the initial brightness immediately to avoid entry flashes.</summary>
        public static void BindScene(string scenePath, float initialIntensity)
        {
            var instance = EnsureInstance();
            instance.m_ActiveScenePath = scenePath ?? string.Empty;
            instance.m_HasTarget = false;
            instance.SetTargetIntensityInternal(initialIntensity, true);
        }

        public static void UnbindScene(string scenePath)
        {
            if (s_Instance == null || s_Instance.m_ActiveScenePath != (scenePath ?? string.Empty)) return;
            s_Instance.m_ActiveScenePath = string.Empty;
            s_Instance.SetTargetIntensityInternal(MaxIntensity, true);
            s_Instance.m_HasTarget = false;
        }

        /// <summary>
        /// Interpolate locally on every client so slider changes remain smooth
        /// between network packets.
        /// </summary>
        public static void SetTargetIntensity(string scenePath, float intensity)
        {
            if (s_Instance == null || s_Instance.m_ActiveScenePath != (scenePath ?? string.Empty)) return;
            s_Instance.SetTargetIntensityInternal(intensity, false);
        }

        private void Awake()
        {
            if (s_Instance != null && s_Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            s_Instance = this;
        }

        private void OnDestroy()
        {
            if (s_Instance == this) s_Instance = null;
        }

        private void LateUpdate()
        {
            if (!m_HasTarget) return;
            float previous = m_CurrentBrightness;
            m_CurrentBrightness = Mathf.SmoothDamp(
                m_CurrentBrightness, m_TargetBrightness, ref m_SmoothVelocity,
                SmoothTimeSeconds, Mathf.Infinity, Time.unscaledDeltaTime);

            if (Mathf.Abs(m_CurrentBrightness - m_TargetBrightness) < ActiveAlphaEpsilon)
            {
                m_CurrentBrightness = m_TargetBrightness;
                m_SmoothVelocity = 0f;
            }

            if (previous != m_CurrentBrightness) ApplyImageState();
        }

        private void SetTargetIntensityInternal(float intensity, bool immediate)
        {
            float normalized = Mathf.Clamp01(intensity / MaxIntensity);
            m_TargetBrightness = Mathf.Pow(normalized, VisualGamma);
            if (!m_HasTarget || immediate)
            {
                m_CurrentBrightness = m_TargetBrightness;
                m_SmoothVelocity = 0f;
            }
            m_HasTarget = true;
            EnsureDesktopCanvas();
            ApplyImageState();
        }

        private void EnsureDesktopCanvas()
        {
            if (Application.platform == RuntimePlatform.Android || m_Image != null) return;
            var canvasObject = new GameObject("Brightness Fade Canvas", typeof(RectTransform), typeof(Canvas));
            canvasObject.transform.SetParent(transform, false);
            var canvas = canvasObject.GetComponent<Canvas>();
            canvas.overrideSorting = true;
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            // Preserve the manager controls above the fade, including Lighting.
            canvas.sortingOrder = DesktopFadeCanvasSortingOrder;
            int uiLayer = LayerMask.NameToLayer("UI");
            if (uiLayer >= 0) canvasObject.layer = uiLayer;

            var imageObject = new GameObject("Brightness Fade", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            imageObject.transform.SetParent(canvasObject.transform, false);
            if (uiLayer >= 0) imageObject.layer = uiLayer;
            var rect = imageObject.GetComponent<RectTransform>();
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            m_Image = imageObject.GetComponent<Image>();
            m_Image.color = Color.black;
            m_Image.raycastTarget = false;
        }

        private void ApplyImageState()
        {
            if (m_Image == null) return;
            float alpha = 1f - m_CurrentBrightness;
            m_Image.color = new Color(0f, 0f, 0f, alpha);
            m_Image.enabled = alpha > ActiveAlphaEpsilon;
        }
#else
        // Host-only smoke tests compile production files without Unity UI.
        public static void BindScene(string scenePath, float initialIntensity) { }
        public static void UnbindScene(string scenePath) { }
        public static void SetTargetIntensity(string scenePath, float intensity) { }
#endif
    }
}
