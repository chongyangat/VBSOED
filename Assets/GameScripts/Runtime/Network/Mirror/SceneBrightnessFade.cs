using UnityEngine;
#if UNITY_5_3_OR_NEWER
using UnityEngine.UI;
using UnityEngine.XR;
#endif

namespace GameMain
{
    /// <summary>
    /// Low-cost scene brightness transition used for baked-light scenes.
    /// The fade is a single XR camera-space unlit UI image, so it avoids
    /// changing every baked-light receiver or enabling extra realtime lights.
    /// </summary>
    public sealed class SceneBrightnessFade : MonoBehaviour
    {
#if UNITY_5_3_OR_NEWER
        private const float MaxIntensity = 5f;
        private const float SmoothTimeSeconds = 0.22f;
        private const float VisualGamma = 1.35f;
        private const float ActiveAlphaEpsilon = 0.0005f;
        private const float CameraRetrySeconds = 0.5f;
        private const float CameraFadePlaneOffset = 0.001f;
        private const int FadeCanvasSortingOrder = 32767;
        private const int DesktopFadeCanvasSortingOrder = -32768;

        private static SceneBrightnessFade s_Instance;

        private Canvas m_Canvas;
        private Image m_Image;
        private Camera m_Camera;
        private string m_ActiveScenePath;
        private float m_CurrentBrightness = 1f;
        private float m_TargetBrightness = 1f;
        private float m_SmoothVelocity;
        private float m_NextCameraSearchAt;
        private bool m_HasTarget;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Bootstrap()
        {
            EnsureInstance();
        }

        private static SceneBrightnessFade EnsureInstance()
        {
            if (s_Instance != null) return s_Instance;
            var host = new GameObject("[Network] Scene Brightness Fade");
            DontDestroyOnLoad(host);
            s_Instance = host.AddComponent<SceneBrightnessFade>();
            return s_Instance;
        }

        /// <summary>
        /// Starts a new scene binding. The initial brightness is applied without
        /// animating so scene entry does not flash from the previous scene.
        /// </summary>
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
            s_Instance.m_HasTarget = false;
            s_Instance.SetTargetIntensityInternal(MaxIntensity, true);
        }

        /// <summary>
        /// Updates the target only. The visual value is interpolated locally on
        /// every client, so Slider changes remain smooth between network packets.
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

            if (m_Camera == null || !m_Camera.isActiveAndEnabled || Time.unscaledTime >= m_NextCameraSearchAt)
            {
                TryBindCamera();
            }

            float previous = m_CurrentBrightness;
            m_CurrentBrightness = Mathf.SmoothDamp(
                m_CurrentBrightness,
                m_TargetBrightness,
                ref m_SmoothVelocity,
                SmoothTimeSeconds,
                Mathf.Infinity,
                Time.unscaledDeltaTime);

            if (Mathf.Abs(m_CurrentBrightness - m_TargetBrightness) < ActiveAlphaEpsilon)
            {
                m_CurrentBrightness = m_TargetBrightness;
                m_SmoothVelocity = 0f;
            }

            if (m_Image != null && (previous != m_CurrentBrightness || m_Image.enabled))
            {
                ApplyImageState();
            }
        }

        private void SetTargetIntensityInternal(float intensity, bool immediate)
        {
            float normalized = Mathf.Clamp01(intensity / MaxIntensity);
            float brightness = Mathf.Pow(normalized, VisualGamma);
            m_TargetBrightness = brightness;

            if (!m_HasTarget || immediate)
            {
                m_CurrentBrightness = brightness;
                m_SmoothVelocity = 0f;
            }
            m_HasTarget = true;
            EnsureCanvas();
            ApplyImageState();
        }

        private void EnsureCanvas()
        {
            if (m_Canvas == null)
            {
                var canvasObject = new GameObject("Brightness Fade Canvas", typeof(RectTransform), typeof(Canvas));
                canvasObject.transform.SetParent(transform, false);
                m_Canvas = canvasObject.GetComponent<Canvas>();
                m_Canvas.overrideSorting = true;
                ConfigureCanvasMode();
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

            TryBindCamera();
        }

        private void ConfigureCanvasMode()
        {
            if (m_Canvas == null) return;

            if (IsQuestRuntime())
            {
                m_Canvas.renderMode = RenderMode.ScreenSpaceCamera;
                // The fade must be after scene transparents (glass, bottles and
                // emissive materials), otherwise those renderers can draw over it.
                m_Canvas.sortingOrder = FadeCanvasSortingOrder;
            }
            else
            {
                // A camera-space canvas is depth-tested against nearby geometry.
                // In the PC view that left a bright shelf/floor strip in front of
                // the fade. Overlay mode is one inexpensive full-screen quad and
                // is composited after the URP camera color, while the negative
                // order keeps the normal desktop UI canvases visible above it.
                m_Canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                m_Canvas.sortingOrder = DesktopFadeCanvasSortingOrder;
                m_Canvas.worldCamera = null;
            }
        }

        private static bool IsQuestRuntime()
        {
            return XRSettings.isDeviceActive && Application.platform == RuntimePlatform.Android;
        }

        private void TryBindCamera()
        {
            m_NextCameraSearchAt = Time.unscaledTime + CameraRetrySeconds;
            // The manager is often debugged in the Unity editor while an OVR
            // rig is still present in the scene. Only the Android Quest build
            // should bind the fade to CenterEyeAnchor; editor/Windows builds
            // must use the rendered PC manager camera.
            bool xrActive = IsQuestRuntime();
            ConfigureCanvasMode();
            if (!xrActive)
            {
                m_Camera = null;
                m_Canvas.enabled = true;
                return;
            }
            GameObject centerEye = xrActive ? FindCenterEyeAnchor() : null;
            Camera camera = xrActive ? FindActiveCamera(centerEye) : FindDesktopCamera();
            // A Quest rig can exist for a short time before OVR enables its
            // child camera. Do not bind the PC camera during that interval.
            if (camera == null && xrActive && centerEye != null)
            {
                if (m_Canvas != null) m_Canvas.enabled = false;
                m_Camera = null;
                return;
            }
            if (camera == null) camera = FindDesktopCamera();
            if (camera == null) camera = Camera.main;
            if (camera == null || !camera.isActiveAndEnabled)
            {
                if (m_Canvas != null) m_Canvas.enabled = false;
                m_Camera = null;
                return;
            }

            if (m_Camera == camera && m_Canvas != null && m_Canvas.enabled) return;
            m_Camera = camera;
            m_Canvas.worldCamera = camera;
            // Keep the camera-space quad just beyond the near plane.  A larger
            // offset allows very close shelf geometry to depth-test in front of
            // the fade and is the source of the thin bright strip seen at the
            // bottom of the Quest view.
            m_Canvas.planeDistance = Mathf.Max(camera.nearClipPlane + CameraFadePlaneOffset, 0.05f);
            m_Canvas.enabled = true;
        }

        private static GameObject FindCenterEyeAnchor()
        {
            GameObject centerEye = GameObject.Find(
                "UserClient/[BuildingBlock] Camera Rig/TrackingSpace/CenterEyeAnchor");
            if (centerEye == null) centerEye = GameObject.Find("CenterEyeAnchor");
            return centerEye;
        }

        private static Camera FindActiveCamera(GameObject centerEye)
        {
            if (centerEye == null) return null;
            Camera[] cameras = centerEye.GetComponentsInChildren<Camera>(true);
            for (int i = 0; i < cameras.Length; i++)
            {
                if (cameras[i] != null && cameras[i].isActiveAndEnabled) return cameras[i];
            }
            return null;
        }

        private static Camera FindDesktopCamera()
        {
            Camera namedFallback = null;
            Camera[] cameras = Camera.allCameras;
            for (int i = 0; i < cameras.Length; i++)
            {
                Camera camera = cameras[i];
                if (camera == null || !camera.isActiveAndEnabled || camera.cameraType != CameraType.Game
                    || camera.targetTexture != null)
                {
                    continue;
                }

                // The manager camera is the only desktop camera with the
                // third-person controller. Avoid the duplicate Quest MainCamera
                // tag while running the PC build in the editor.
                if (camera.GetComponent("CameraController") != null)
                {
                    return camera;
                }
                if (camera.GetComponent("FreeCamera") != null)
                {
                    namedFallback = camera;
                }
                else if (namedFallback == null && camera.gameObject.name == "Main Camera")
                {
                    namedFallback = camera;
                }
            }
            return namedFallback;
        }

        private void ApplyImageState()
        {
            if (m_Image == null) return;
            float alpha = 1f - m_CurrentBrightness;
            m_Image.color = new Color(0f, 0f, 0f, alpha);
            m_Image.enabled = alpha > ActiveAlphaEpsilon;
        }
#else
        // Host-only smoke tests compile production files without Unity UI. Keep
        // the API available while making the rendering helper a no-op there.
        public static void BindScene(string scenePath, float initialIntensity) { }
        public static void UnbindScene(string scenePath) { }
        public static void SetTargetIntensity(string scenePath, float intensity) { }
#endif
    }
}
