#if MANAGER_SERVER
using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace GameMain
{
    /// <summary>
    /// PC-only head-centre reconstruction, NOT Quest compositor video. Uses the
    /// head and scientific rays from one calibration sample, never F8's smoothed
    /// Mirror transform or legacy gaze hit. No SDK/physics/network/CSV changes.
    /// </summary>
    public sealed class EyeMotionCalibrationFirstPersonPreview : MonoBehaviour
    {
        private const float ReferenceVerticalFov = 85f;
        private const double FreshnessSeconds = 0.25;
        private const double SizeCheckSeconds = 1d;
        private const string ViewLabel = "QUEST HMD VIEW | reconstruction, not video | reference vertical FOV 85 deg";
        private readonly Dictionary<Camera, bool> m_OtherCameraLayerBits = new Dictionary<Camera, bool>();
        private readonly List<RawImage> m_Surfaces = new List<RawImage>(2);
        private readonly List<TMP_Text> m_Labels = new List<TMP_Text>(2);
        private readonly Vector3[] m_SurfaceCorners = new Vector3[4];
        private TMP_FontAsset m_Font;
        private GameObject m_MainSurface;
        private Camera m_Camera;
        private EyeMotionCalibrationView m_TaskView;
        private RenderTexture m_Texture;
        private double m_NextSizeCheck;
        private int m_TextureWidthLimit = EyeMotionCalibrationPreviewResolution.MaximumWidth;
        private int m_Layer = -1;
        private uint m_Session;
        private ulong m_Sequence;
        private bool m_HasSequence, m_RenderRequested, m_Visible;
        private double m_LastReceiveAt = double.NegativeInfinity;
        private bool m_Failed;
        private string m_FailureReason;

        public static EyeMotionCalibrationFirstPersonPreview Create(
            Transform form, RectTransform thumbnailHost, TMP_FontAsset font)
        {
            var host = new GameObject("[PC] Calibration First-Person Reconstruction");
            host.transform.SetParent(form, false);
            var preview = host.AddComponent<EyeMotionCalibrationFirstPersonPreview>();
            preview.m_Font = font;
            preview.MakeSurface(thumbnailHost, false);
            // Resolve only in this form, once. No per-frame scene/UI searches.
            RectTransform frame = null;
            foreach (var candidate in form.GetComponentsInChildren<RectTransform>(true))
                if (candidate.name == "Frame" && (frame == null || candidate.rect.width * candidate.rect.height > frame.rect.width * frame.rect.height))
                    frame = candidate;
            if (frame != null) preview.m_MainSurface = preview.MakeSurface(frame, true);
            else Debug.LogWarning("[EyeMotionCalibration] Main Frame not found; first-person preview remains in the calibration panel.");
            preview.SetMessage("Waiting for calibration. BLUE left | ORANGE right | GREEN combined.");
            return preview;
        }

        /// <summary>Called by the operator panel at 10 Hz, even when it is collapsed.</summary>
        public void Refresh(EyeMotionCalibrationManager manager)
        {
            if (manager == null || !manager.IsRunning)
            {
                StopPreview();
                SetMessage(manager == null ? "Waiting for calibration." : manager.Status.Stage + " | no live calibration view");
                return;
            }
            if (m_Session != manager.Status.Session)
            {
                StopPreview();
                m_Session = manager.Status.Session;
                m_Failed = false;
                m_FailureReason = null;
            }
            if (m_MainSurface != null)
            {
                m_MainSurface.SetActive(true);
                m_MainSurface.transform.SetAsLastSibling();
            }
            if (m_Failed) { SetMessage("Preview unavailable: " + m_FailureReason); return; }
            bool hasVisibleSurface = false;
            foreach (RawImage surface in m_Surfaces)
                if (surface != null && surface.isActiveAndEnabled) { hasVisibleSurface = true; break; }
            if (!hasVisibleSurface) { HideLive("Calibration monitor hidden"); return; }
            double now = Time.realtimeSinceStartupAsDouble;
            if (!manager.HasSample || manager.LatestSample.Session != m_Session ||
                now - manager.LastSampleReceivedRealtime > FreshnessSeconds)
            { HideLive("Waiting for fresh Quest calibration samples - live view hidden"); return; }

            EyeMotionCalibrationSample sample = manager.LatestSample;
            if (!EyeMotionCalibrationProtocol.IsActive(sample.Stage) ||
                !EyeMotionCalibrationProjection.TryGetHeadWorldPose(sample, out Vector3 position, out Quaternion rotation))
            { HideLive("Invalid render HMD pose - live view hidden (no raw/PC pose fallback)"); return; }
            try
            {
                if (m_Camera == null) BuildRenderer();
                UpdateTextureSize(now);
                m_LastReceiveAt = manager.LastSampleReceivedRealtime;
                if (m_HasSequence && m_Sequence == sample.Sequence) return;
                m_HasSequence = true;
                m_Sequence = sample.Sequence;
                // Apply the head and the fixed target from this one sample.
                // No smoothing that would put the camera on a different time slice.
                m_Camera.transform.SetPositionAndRotation(position, rotation);
                m_TaskView.SetTargetPose(sample.TargetPosition, sample.TargetRotation);
                m_TaskView.ShowStatus(new EyeMotionCalibrationStatus {
                    Session = sample.Session, Stage = sample.Stage,
                    Elapsed = sample.Elapsed, StageElapsed = sample.StageElapsed });
                m_TaskView.ShowOperatorSample(sample, manager.LastUniqueEyeReceivedRealtime);
                bool eyeValid = EyeMotionCalibrationProjection.TryGetTargetErrorDegrees(sample, out float error);
                // This receive timestamp is tracked on EVERY accepted sample,
                // so 10 Hz UI polling cannot miss a unique source between polls.
                bool freshEye = now - manager.LastUniqueEyeReceivedRealtime <= FreshnessSeconds;
                string quality = !eyeValid ? "Eyes invalid / low confidence or target behind gaze"
                    : !freshEye ? "No fresh eye source"
                    : "Combined target angular error " + error.ToString("F1") + " deg (monitor only, not fixation classification)";
                if (EyeMotionCalibrationProtocol.IsInstruction(sample.Stage))
                    quality = "Read instructions now; gaze markers are shown during action stages only";
                SetMessage(sample.Stage + " | " + quality + "\nBLUE left | ORANGE right | GREEN combined | received age "
                    + Mathf.Max(0f, (float)((now - m_LastReceiveAt) * 1000)).ToString("F0") + " ms (not physical latency)");
                SetVisible(true);
                m_RenderRequested = true;
            }
            catch (Exception e)
            {
                ReleaseRenderer();
                m_Failed = true;
                m_FailureReason = e.Message;
                HideLive("Preview unavailable: " + e.Message);
                Debug.LogWarning("[EyeMotionCalibration] PC reconstruction failed; acquisition continues: " + e.Message);
            }
        }

        private void LateUpdate()
        {
            if (m_Camera == null) return;
            if (Time.realtimeSinceStartupAsDouble - m_LastReceiveAt > FreshnessSeconds)
                HideLive("Calibration samples stale - live view hidden");
            // At most one bounded, display-sized render per 10 Hz preview update.
            // Unchanged frames are reused by both UI surfaces, not re-rendered.
            m_Camera.enabled = m_RenderRequested && m_Visible;
            m_RenderRequested = false;
        }

        public void StopPreview()
        {
            if (m_MainSurface != null) m_MainSurface.SetActive(false);
            SetVisible(false);
            ReleaseRenderer();
            m_HasSequence = false;
            m_LastReceiveAt = double.NegativeInfinity;
        }

        private void BuildRenderer()
        {
            // Reuse the exact participant task UI, with gaze enabled ONLY on this
            // PC clone. Reserve an unused unnamed layer without editing assets.
            uint occupied = 0;
            foreach (Transform item in Object.FindObjectsOfType<Transform>(true)) occupied |= 1u << item.gameObject.layer;
            for (int layer = 31; layer >= 8; layer--)
                if ((occupied & (1u << layer)) == 0 && string.IsNullOrEmpty(LayerMask.LayerToName(layer)))
                { m_Layer = layer; break; }
            if (m_Layer < 0) throw new InvalidOperationException("No unused preview layer available.");

            // These must be ROOT objects: a nested world-space canvas beneath
            // the PC overlay canvas would inherit its render mode and UI scale.
            m_TaskView = EyeMotionCalibrationView.CreateOperatorReconstruction(null, m_Font);
            foreach (Transform item in m_TaskView.GetComponentsInChildren<Transform>(true)) item.gameObject.layer = m_Layer;
            var cameraHost = new GameObject("Calibration Reconstruction Camera");
            m_Camera = cameraHost.AddComponent<Camera>();
            m_Camera.enabled = false;
            m_Camera.stereoTargetEye = StereoTargetEyeMask.None;
            m_Camera.clearFlags = CameraClearFlags.SolidColor;
            m_Camera.backgroundColor = Color.black;
            m_Camera.cullingMask = 1 << m_Layer;
            m_Camera.nearClipPlane = 0.01f;
            m_Camera.farClipPlane = 50f;
            m_Camera.fieldOfView = ReferenceVerticalFov;
            m_Camera.aspect = 16f / 9f;
            m_Camera.allowHDR = false;
            m_Camera.useOcclusionCulling = false;
            var urp = cameraHost.AddComponent<UniversalAdditionalCameraData>();
            urp.allowXRRendering = false;
            urp.renderPostProcessing = false;
            urp.renderShadows = false;
            urp.volumeLayerMask = 0;
            urp.requiresDepthOption = CameraOverrideOption.Off;
            urp.requiresColorOption = CameraOverrideOption.Off;
            m_TaskView.GetComponent<Canvas>().worldCamera = m_Camera;
            UpdateTextureSize(Time.realtimeSinceStartupAsDouble);
            Camera.onPreCull += OnCameraPreCull;
            RenderPipelineManager.beginCameraRendering += OnBeginCamera;
            foreach (Camera camera in Object.FindObjectsOfType<Camera>(true)) SuppressPreviewLayer(camera);
        }

        private void UpdateTextureSize(double now)
        {
            if (m_Texture != null && now < m_NextSizeCheck) return;
            m_NextSizeCheck = now + SizeCheckSeconds;
            int limit = Math.Min(SystemInfo.maxTextureSize, m_TextureWidthLimit);
            int width = EyeMotionCalibrationPreviewResolution.SelectWidth(0d, 0d, limit);
            foreach (RawImage surface in m_Surfaces)
            {
                if (surface == null || !surface.isActiveAndEnabled) continue;
                // Measure the stable container; AspectRatioFitter may not have laid out a newly
                // activated RawImage yet. Screen corners include CanvasScaler and parent scales.
                var container = surface.transform.parent as RectTransform;
                Canvas canvas = surface.canvas != null ? surface.canvas.rootCanvas : null;
                if (container == null || canvas == null) continue;
                Camera uiCamera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
                container.GetWorldCorners(m_SurfaceCorners);
                Vector2 origin = RectTransformUtility.WorldToScreenPoint(uiCamera, m_SurfaceCorners[0]);
                double w = Vector2.Distance(origin, RectTransformUtility.WorldToScreenPoint(uiCamera, m_SurfaceCorners[3]));
                double h = Vector2.Distance(origin, RectTransformUtility.WorldToScreenPoint(uiCamera, m_SurfaceCorners[1]));
                width = Math.Max(width, EyeMotionCalibrationPreviewResolution.SelectWidth(
                    Math.Min(w, Screen.width), Math.Min(h, Screen.height), limit));
            }
            if (m_Texture != null && !EyeMotionCalibrationPreviewResolution.ShouldResize(m_Texture.width, width)) return;

            RenderTexture next = TryCreateTexture(width, true);
            if (next == null && m_Texture == null)
                next = TryCreateTexture(EyeMotionCalibrationPreviewResolution.SelectWidth(0d, 0d, limit), false);
            if (next == null)
            {
                if (m_Texture == null) throw new InvalidOperationException("Could not create preview render texture.");
                // Keep the working monitor after an allocation failure; do not retry a costly
                // expansion on every refresh. A new calibration session can try again.
                m_TextureWidthLimit = m_Texture.width;
                m_NextSizeCheck = double.PositiveInfinity;
                Debug.LogWarning("[EyeMotionCalibration] Preview resize failed; keeping the existing resolution.");
                return;
            }
            if (next.width < width) m_TextureWidthLimit = next.width;
            RenderTexture previous = m_Texture;
            m_Texture = next;
            m_Camera.allowMSAA = next.antiAliasing > 1;
            m_Camera.targetTexture = next;
            foreach (RawImage surface in m_Surfaces)
                if (surface != null) surface.texture = m_Visible ? next : null;
            // Repaint a fresh texture even if the latest network sequence has not changed.
            m_HasSequence = false;
            if (previous != null) { previous.Release(); Destroy(previous); }
        }

        private RenderTexture TryCreateTexture(int width, bool tryAntialiasing)
        {
            RenderTexture texture = null;
            try
            {
                var descriptor = new RenderTextureDescriptor(width, width / 16 * 9, RenderTextureFormat.ARGB32, 24) {
                    msaaSamples = 1, useMipMap = false, autoGenerateMips = false };
                var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                var data = m_Camera.GetComponent<UniversalAdditionalCameraData>();
                if (tryAntialiasing && pipeline != null && pipeline.msaaSampleCount > 1 &&
                    data.scriptableRenderer != null && data.scriptableRenderer.supportedRenderingFeatures.msaa &&
                    SystemInfo.supportsStoreAndResolveAction)
                {
                    descriptor.msaaSamples = 2;
                    descriptor.msaaSamples = Math.Min(2, Math.Max(1, SystemInfo.GetRenderTextureSupportedMSAASampleCount(descriptor)));
                }
                texture = new RenderTexture(descriptor) {
                    name = "Calibration PC Preview", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
                if (texture.Create()) return texture;
            }
            catch (Exception e) { Debug.LogWarning("[EyeMotionCalibration] Preview texture allocation failed: " + e.Message); }
            if (texture != null) { texture.Release(); Destroy(texture); }
            return null;
        }

        private void OnCameraPreCull(Camera camera) => SuppressPreviewLayer(camera);
        private void OnBeginCamera(ScriptableRenderContext context, Camera camera) => SuppressPreviewLayer(camera);
        private void SuppressPreviewLayer(Camera camera)
        {
            if (m_Layer < 0 || camera == null || camera == m_Camera) return;
            int bit = 1 << m_Layer;
            if (!m_OtherCameraLayerBits.ContainsKey(camera))
                m_OtherCameraLayerBits.Add(camera, (camera.cullingMask & bit) != 0);
            camera.cullingMask &= ~bit;
        }

        private void ReleaseRenderer()
        {
            Camera.onPreCull -= OnCameraPreCull;
            RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
            if (m_TaskView != null) { m_TaskView.Close(); m_TaskView = null; }
            if (m_Layer >= 0)
                foreach (var pair in m_OtherCameraLayerBits)
                    if (pair.Key != null)
                    {
                        int bit = 1 << m_Layer;
                        // Restore only the bit we own; preserve unrelated camera
                        // mask changes made by a view switch during calibration.
                        pair.Key.cullingMask = (pair.Key.cullingMask & ~bit) | (pair.Value ? bit : 0);
                    }
            m_OtherCameraLayerBits.Clear();
            m_Layer = -1;
            if (m_Camera != null)
            {
                m_Camera.enabled = false;
                m_Camera.targetTexture = null;
                Destroy(m_Camera.gameObject);
                m_Camera = null;
            }
            foreach (var surface in m_Surfaces) if (surface != null) surface.texture = null;
            if (m_Texture != null) { m_Texture.Release(); Destroy(m_Texture); m_Texture = null; }
            m_NextSizeCheck = 0d;
            m_TextureWidthLimit = EyeMotionCalibrationPreviewResolution.MaximumWidth;
            m_RenderRequested = false;
        }

        private void SetVisible(bool visible)
        {
            m_Visible = visible;
            foreach (var surface in m_Surfaces)
                if (surface != null) { surface.texture = visible ? m_Texture : null; surface.color = visible ? Color.white : Color.black; }
        }

        private void HideLive(string reason)
        {
            SetVisible(false);
            if (m_Camera != null) m_Camera.enabled = false;
            m_RenderRequested = false;
            SetMessage(reason);
        }

        private void SetMessage(string message)
        {
            foreach (var label in m_Labels) if (label != null && label.text != message) label.text = message;
        }

        private GameObject MakeSurface(RectTransform parent, bool main)
        {
            var root = new GameObject(main ? "Calibration First-Person Surface" : "Calibration Preview Surface", typeof(RectTransform), typeof(Image));
            root.layer = parent.gameObject.layer;
            root.transform.SetParent(parent, false);
            Stretch((RectTransform)root.transform);
            var background = root.GetComponent<Image>();
            background.color = Color.black;
            background.raycastTarget = false;
            var imageHost = new GameObject("HMD Reconstruction", typeof(RectTransform), typeof(RawImage), typeof(AspectRatioFitter));
            imageHost.layer = root.layer;
            imageHost.transform.SetParent(root.transform, false);
            var image = imageHost.GetComponent<RawImage>();
            image.color = Color.black;
            image.raycastTarget = false;
            var fit = imageHost.GetComponent<AspectRatioFitter>();
            fit.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
            fit.aspectRatio = 16f / 9f;
            m_Surfaces.Add(image);
            MakeLabel(root.transform, "View kind", ViewLabel, true, main ? 18f : 15f);
            m_Labels.Add(MakeLabel(root.transform, "Live status", "", false, main ? 20f : 16f));
            if (main) root.SetActive(false);
            return root;
        }

        private TMP_Text MakeLabel(Transform parent, string name, string text, bool top, float size)
        {
            var host = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
            host.layer = parent.gameObject.layer;
            host.transform.SetParent(parent, false);
            var rect = (RectTransform)host.transform;
            rect.anchorMin = new Vector2(0f, top ? 1f : 0f);
            rect.anchorMax = new Vector2(1f, top ? 1f : 0f);
            rect.pivot = new Vector2(0.5f, top ? 1f : 0f);
            rect.anchoredPosition = new Vector2(0f, top ? -6f : 6f);
            rect.sizeDelta = new Vector2(-16f, top ? 40f : 64f);
            var label = host.GetComponent<TextMeshProUGUI>();
            if (m_Font != null) label.font = m_Font;
            label.fontSize = size;
            label.text = text;
            label.color = Color.white;
            label.alignment = TextAlignmentOptions.Center;
            label.raycastTarget = false;
            return label;
        }

        private static void Stretch(RectTransform rect)
        { rect.anchorMin = Vector2.zero; rect.anchorMax = Vector2.one; rect.offsetMin = rect.offsetMax = Vector2.zero; }
        private void OnDisable() => StopPreview();
        private void OnDestroy()
        {
            StopPreview();
            // Surfaces are attached to external UI containers, not this host.
            foreach (var surface in m_Surfaces)
                if (surface != null) Destroy(surface.transform.parent.gameObject);
            m_Surfaces.Clear();
        }
    }
}
#endif
