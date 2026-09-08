using GameLogic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace GameMain
{
    /// <summary>
    /// Lightweight task feedback, not a video mirror or a timing measurement.
    /// The fixed target is the panel origin. Panel +Z points away from the viewer.
    /// All sample methods are main-thread only; no SDK reads or physics queries.
    /// </summary>
    public sealed class EyeMotionCalibrationView : MonoBehaviour
    {
        private const float Width = 1000f;
        private const float Height = 600f;
        private const float WorldUnitsPerCanvasUnit = 0.001f;
        private const float FreshnessSeconds = 0.25f;
        private TextMeshProUGUI m_StageText;
        private TextMeshProUGUI m_InstructionText;
        private TextMeshProUGUI m_QualityText;
        private Image m_Progress;
        private RectTransform m_LeftMarker;
        private RectTransform m_RightMarker;
        private RectTransform m_CombinedMarker;
        private bool m_HasSample;
        private bool m_IsWorldSpace;
        private bool m_TargetPoseSet;
        private uint m_Session;
        private ulong m_Sequence;
        private float m_LastFreshSampleAt = float.NegativeInfinity;
        private float m_NextQualityTextAt;

        public static EyeMotionCalibrationView Create(
            Transform parent, bool worldSpace, TMP_FontAsset font = null)
        {
            var root = new GameObject("Eye Motion Calibration View", typeof(RectTransform));
            root.layer = parent != null ? parent.gameObject.layer : 0;
            root.transform.SetParent(parent, false);
            var view = root.AddComponent<EyeMotionCalibrationView>();
            view.m_IsWorldSpace = worldSpace;
            view.Build(font);
            return view;
        }

        /// <summary>Quest placement is fixed for the lifetime of this view, never head-locked.</summary>
        public void SetTargetPose(Vector3 position, Quaternion rotation)
        {
            if (!m_IsWorldSpace || m_TargetPoseSet) return;
            if (!Finite(position) || !Finite(rotation)) return;
            transform.SetPositionAndRotation(position, rotation);
            m_TargetPoseSet = true;
        }

        public void ShowStatus(EyeMotionCalibrationStatus status)
        {
            string title = status.Stage + "  |  "
                + Mathf.Clamp((float)status.Elapsed, 0f, (float)EyeMotionCalibrationProtocol.TotalSeconds).ToString("F1")
                + " / " + EyeMotionCalibrationProtocol.TotalSeconds.ToString("F0") + " s";
            SetText(m_StageText, title);
            SetText(m_InstructionText, EyeMotionCalibrationProtocol.Instruction(status.Stage));
            float progress = Mathf.Clamp01((float)(status.Elapsed / EyeMotionCalibrationProtocol.TotalSeconds));
            // No sprite asset is required. A sprite-less Image does not implement Filled geometry.
            m_Progress.rectTransform.sizeDelta = new Vector2(910f * progress, 8f);
            m_Progress.rectTransform.anchoredPosition = new Vector2(-455f + 455f * progress, 173f);
            m_Progress.gameObject.SetActive(progress > 0f);
            if (!EyeMotionCalibrationProtocol.IsActive(status.Stage)) HideMarkers();
        }

        public void ShowSample(EyeMotionCalibrationSample sample)
        {
            // The PC polls at 10 Hz. Polling the same sample must not refresh its age.
            if (m_HasSample && sample.Session == m_Session && sample.Sequence == m_Sequence) return;
            bool changedSession = !m_HasSample || sample.Session != m_Session;
            m_HasSample = true;
            m_Session = sample.Session;
            m_Sequence = sample.Sequence;
            if (changedSession) m_LastFreshSampleAt = float.NegativeInfinity;
            if (!EyeMotionCalibrationProtocol.IsActive(sample.Stage)) { HideMarkers(); return; }

            EyeGeometrySample eye = sample.Eye;
            float threshold = eye.MinimumHitConfidence;
            if (!Finite(threshold) || threshold < 0f || threshold > 1f) threshold = 0.5f;
            bool left = eye.Has(EyeGeometryFlags.LeftRay) && eye.Has(EyeGeometryFlags.LeftSdkValid)
                && Finite(eye.LeftConfidence) && eye.LeftConfidence >= threshold;
            bool right = eye.Has(EyeGeometryFlags.RightRay) && eye.Has(EyeGeometryFlags.RightSdkValid)
                && Finite(eye.RightConfidence) && eye.RightConfidence >= threshold;
            bool combined = left && right && eye.Has(EyeGeometryFlags.CombinedRay);
            bool sourceValid = eye.Has(EyeGeometryFlags.SdkRead) && eye.Has(EyeGeometryFlags.WorldTransform);
            if (sourceValid && (left || right) && !sample.EyeSourceRepeated)
                m_LastFreshSampleAt = Time.unscaledTime;
            bool fresh = Time.unscaledTime - m_LastFreshSampleAt <= FreshnessSeconds;

            // Participant feedback stays FIXED: moving gaze dots could encourage
            // chasing one's own feedback and contaminate the head-motion task.
            // Only the PC task preview overlays the scientific gaze projections.
            PositionMarker(m_LeftMarker, !m_IsWorldSpace && sourceValid && left && fresh,
                eye.LeftOrigin, eye.LeftDirection, sample.TargetPosition, sample.TargetRotation);
            PositionMarker(m_RightMarker, !m_IsWorldSpace && sourceValid && right && fresh,
                eye.RightOrigin, eye.RightDirection, sample.TargetPosition, sample.TargetRotation);
            PositionMarker(m_CombinedMarker, !m_IsWorldSpace && sourceValid && combined && fresh,
                eye.CombinedOrigin, eye.CombinedDirection, sample.TargetPosition, sample.TargetRotation);
            // Markers are updated for every sample without text allocations.
            // Formatting confidence on every Quest eye-read would add avoidable GC.
            if (Time.unscaledTime < m_NextQualityTextAt) return;
            m_NextQualityTextAt = Time.unscaledTime + 0.2f;
            string quality = !sourceValid || (!left && !right) ? "Eye tracking invalid / low confidence - marker hidden"
                : !fresh ? "No fresh eye source - marker hidden"
                : m_IsWorldSpace ? "Tracking ready. Look at the WHITE target. Stop if uncomfortable."
                : "BLUE: left   ORANGE: right   GREEN: both   |   confidence "
                    + eye.LeftConfidence.ToString("F2") + " / " + eye.RightConfidence.ToString("F2");
            SetText(m_QualityText, quality);
        }

        public void Close()
        {
            gameObject.SetActive(false);
            Destroy(gameObject);
        }

        private void Update()
        {
            if (m_HasSample && Time.unscaledTime - m_LastFreshSampleAt > FreshnessSeconds)
            {
                HideMarkers();
                SetText(m_QualityText, "No fresh valid eye source - marker hidden");
            }
        }

        private void Build(TMP_FontAsset font)
        {
            var rect = (RectTransform)transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(Width, Height);
            if (m_IsWorldSpace)
            {
                var canvas = gameObject.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.WorldSpace;
                canvas.sortingOrder = 100;
                transform.localScale = Vector3.one * WorldUnitsPerCanvasUnit;
            }
            else
            {
                RectTransform parentRect = transform.parent as RectTransform;
                float scale = parentRect != null
                    ? Mathf.Min(parentRect.rect.width / Width, parentRect.rect.height / Height) : 1f;
                transform.localScale = Vector3.one * Mathf.Max(0.01f, scale);
            }

            MakeImage("Background", new Vector2(0f, 0f), new Vector2(Width, Height),
                new Color(0.015f, 0.035f, 0.055f, 0.97f));
            MakeText("Title", m_IsWorldSpace ? "EYE / HEAD MOTION CHECK" : "TASK PREVIEW - NOT QUEST VIDEO",
                new Vector2(0f, 258f), new Vector2(950f, 42f), 30f, font);
            m_StageText = MakeText("Stage", "Waiting for calibration",
                new Vector2(0f, 208f), new Vector2(950f, 44f), 30f, font);
            MakeImage("ProgressBackground", new Vector2(0f, 173f), new Vector2(910f, 8f), new Color(0.12f, 0.21f, 0.25f));
            m_Progress = MakeImage("Progress", new Vector2(0f, 173f), new Vector2(910f, 8f), new Color(0f, 0.8f, 0.9f));
            m_Progress.gameObject.SetActive(false);
            MakeImage("TargetHorizontal", Vector2.zero, new Vector2(44f, 4f), Color.white);
            MakeImage("TargetVertical", Vector2.zero, new Vector2(4f, 44f), Color.white);
            MakeText("TargetLabel", "FIXED TARGET", new Vector2(0f, -54f), new Vector2(400f, 34f), 23f, font);
            m_LeftMarker = MakeImage("LeftEye", Vector2.zero, new Vector2(13f, 13f), new Color(0.1f, 0.65f, 1f)).rectTransform;
            m_RightMarker = MakeImage("RightEye", Vector2.zero, new Vector2(13f, 13f), new Color(1f, 0.5f, 0.1f)).rectTransform;
            m_CombinedMarker = MakeImage("CombinedEyes", Vector2.zero, new Vector2(17f, 17f), new Color(0.45f, 1f, 0.2f)).rectTransform;
            m_CombinedMarker.localRotation = Quaternion.Euler(0f, 0f, 45f);
            m_InstructionText = MakeText("Instruction", EyeMotionCalibrationProtocol.Instruction(EyeMotionCalibrationStage.Idle),
                new Vector2(0f, -151f), new Vector2(930f, 108f), 30f, font);
            m_QualityText = MakeText("Quality", "Waiting for fresh eye tracking",
                new Vector2(0f, -238f), new Vector2(950f, 50f), 22f, font);
            HideMarkers();
        }

        private void PositionMarker(RectTransform marker, bool valid, Vector3 origin,
            Vector3 direction, Vector3 planePosition, Quaternion planeRotation)
        {
            Vector2 point = default;
            bool visible = valid && TryProjectToTarget(origin, direction, planePosition, planeRotation, out point);
            marker.gameObject.SetActive(visible);
            if (visible) marker.anchoredPosition = point / WorldUnitsPerCanvasUnit;
        }

        /// <summary>Pure ray/plane geometry in Unity world units; does not use legacy hit points.</summary>
        public static bool TryProjectToTarget(Vector3 origin, Vector3 direction,
            Vector3 planePosition, Quaternion planeRotation, out Vector2 point)
        {
            point = default;
            if (!Finite(origin) || !Finite(direction) || !Finite(planePosition) || !Finite(planeRotation)) return false;
            Vector3 normal = planeRotation * Vector3.forward;
            float denominator = Vector3.Dot(direction, normal);
            if (Mathf.Abs(denominator) < 0.000001f) return false;
            float distance = Vector3.Dot(planePosition - origin, normal) / denominator;
            if (!Finite(distance) || distance <= 0f) return false;
            Vector3 local = Quaternion.Inverse(planeRotation) * (origin + direction * distance - planePosition);
            if (!Finite(local) || Mathf.Abs(local.x) > Width * WorldUnitsPerCanvasUnit * 0.5f
                || Mathf.Abs(local.y) > Height * WorldUnitsPerCanvasUnit * 0.5f) return false;
            point = new Vector2(local.x, local.y);
            return true;
        }

        private Image MakeImage(string name, Vector2 position, Vector2 size, Color color)
        {
            var child = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            child.layer = gameObject.layer;
            child.transform.SetParent(transform, false);
            var rect = (RectTransform)child.transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
            var image = child.GetComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
            return image;
        }

        private TextMeshProUGUI MakeText(string name, string text, Vector2 position,
            Vector2 size, float fontSize, TMP_FontAsset font)
        {
            var child = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI));
            child.layer = gameObject.layer;
            child.transform.SetParent(transform, false);
            var rect = (RectTransform)child.transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
            var label = child.GetComponent<TextMeshProUGUI>();
            if (font != null) label.font = font;
            label.text = text;
            label.fontSize = fontSize;
            label.color = Color.white;
            label.alignment = TextAlignmentOptions.Center;
            label.enableWordWrapping = true;
            label.raycastTarget = false;
            return label;
        }

        private void HideMarkers()
        {
            if (m_LeftMarker != null) m_LeftMarker.gameObject.SetActive(false);
            if (m_RightMarker != null) m_RightMarker.gameObject.SetActive(false);
            if (m_CombinedMarker != null) m_CombinedMarker.gameObject.SetActive(false);
        }

        private static void SetText(TMP_Text label, string text) { if (label.text != text) label.text = text; }
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);
        private static bool Finite(Quaternion value)
        {
            float lengthSquared = value.x * value.x + value.y * value.y + value.z * value.z + value.w * value.w;
            return Finite(value.x) && Finite(value.y) && Finite(value.z) && Finite(value.w)
                && Finite(lengthSquared) && Mathf.Abs(lengthSquared - 1f) < 0.01f;
        }
    }
}
