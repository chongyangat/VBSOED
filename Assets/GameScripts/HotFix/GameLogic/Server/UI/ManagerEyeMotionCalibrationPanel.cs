using System;
using System.Globalization;
using GameMain;
using Mirror;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace GameLogic
{
    /// <summary>Independent operator controls. Never starts or resets a formal trial.</summary>
    public sealed class ManagerEyeMotionCalibrationPanel : MonoBehaviour
    {
#if MANAGER_SERVER
        private GameObject m_Root;
        private GameObject m_Content;
        private RectTransform m_RootRect;
        private ScrollRect m_Scroll;
        private TMP_FontAsset m_Font;
        private TMP_InputField m_RigidBodyInput;
        private TextMeshProUGUI m_Title;
        private TextMeshProUGUI m_Status;
        private TextMeshProUGUI m_Warning;
        private TextMeshProUGUI m_Output;
        private TextMeshProUGUI m_ScrollHint;
        private Button m_Start;
        private Button m_Cancel;
        private Button m_EyesOnly;
        private EyeMotionCalibrationFirstPersonPreview m_Preview;
        private Func<string> m_ResolveRoot;
        private Func<bool> m_IsRecording;
        private bool m_Open;
        private bool m_Expanded;
        private float m_NextRefresh;
        private string m_LocalMessage = string.Empty;
#endif

        public void Open(TMP_FontAsset font, Func<string> resolveRoot, Func<bool> isRecording)
        {
#if MANAGER_SERVER
            m_Font = font;
            m_ResolveRoot = resolveRoot;
            m_IsRecording = isRecording;
            if (m_Root == null) Build();
            m_Open = true;
            m_Root.SetActive(true);
            m_Root.transform.SetAsLastSibling();
            SetExpanded(false);
            m_NextRefresh = 0f;
#endif
        }

        public void Close()
        {
#if MANAGER_SERVER
            // Leaving the experiment UI ends the short task; the manager retains partial files.
            if (m_Open && EyeMotionCalibrationManager.Instance != null && EyeMotionCalibrationManager.Instance.IsRunning)
                EyeMotionCalibrationManager.Instance.Cancel();
            m_Open = false;
            m_ResolveRoot = null;
            m_IsRecording = null;
            if (m_Root != null) m_Root.SetActive(false);
            if (m_Preview != null) m_Preview.StopPreview();
#endif
        }

        public void ShowRecordingBlocked()
        {
#if MANAGER_SERVER
            m_LocalMessage = "Formal recording blocked: finish or cancel Eye / Motion Calibration first.";
            if (m_Root != null) SetExpanded(true);
            m_NextRefresh = 0f;
#endif
        }

#if MANAGER_SERVER
        private void OnDisable() { Close(); }
        private void OnDestroy() { Close(); }

        private void Update()
        {
            if (!m_Open || Time.unscaledTime < m_NextRefresh) return;
            m_NextRefresh = Time.unscaledTime + 0.1f;
            Refresh();
        }

        private void Refresh()
        {
            FitToAvailableSpace();
            EyeMotionCalibrationManager manager = EyeMotionCalibrationManager.Instance;
            bool running = manager != null && manager.IsRunning;
            // The large first-person monitor remains live when this control
            // panel is collapsed. Rendering/SDK work is not driven by UI visibility.
            if (m_Preview != null) m_Preview.Refresh(manager);
            // The optional collapsed panel should not keep formatting status,
            // paths and counters throughout every unrelated formal experiment.
            SetText(m_Title, running
                ? (m_Expanded ? "Eye / Motion Calibration  [RUNNING]  -" : "Eye / Motion Calibration  [RUNNING]  +")
                : (m_Expanded ? "Eye / Motion Calibration  -" : "Eye / Motion Calibration  +"));
            if (!m_Expanded) return;
            bool recording = m_IsRecording != null && m_IsRecording();
            bool questReady = EyeMotionCalibrationManager.TryGetReadyQuest(out _, out string readinessProblem);
            m_Start.interactable = !running && !recording && questReady && TryGetRigidBodyId(out _);
            m_Cancel.interactable = running;
            m_EyesOnly.interactable = !running;
            m_RigidBodyInput.interactable = !running;
            string warning = recording ? "Stop formal Recording before starting calibration."
                : !questReady ? readinessProblem
                : TryGetRigidBodyId(out int rigidBodyId) ? (rigidBodyId == -1
                    ? "WARNING: ID -1 records eyes / Quest head ONLY. No NOKOV comparison."
                    : "NOKOV rigid body " + rigidBodyId + " must be tracked. No data for 8 s will stop the task.")
                : "Enter a non-negative NOKOV rigid body ID, or -1 for eyes / head only.";
            SetText(m_Warning, warning);
            if (manager == null)
            {
                SetText(m_Status, string.IsNullOrEmpty(m_LocalMessage)
                    ? "Not started. Expanding this panel does not start Quest. Click Start after connecting. Each instruction lasts 10 s, then the action begins."
                    : m_LocalMessage);
                return;
            }

            EyeMotionCalibrationStatus status = manager.Status;
            string statusText = status.Stage + "  |  samples " + status.SampleCount
                + "  |  valid eyes " + status.ValidEyeCount + "  |  NOKOV " + manager.NokovSampleCount;
            if (manager.HasSample)
                statusText += "\nLatest raw head: " + (manager.LatestSample.HeadRaw.Valid ? "VALID" : "UNAVAILABLE")
                    + "  |  PC clock mapping: " + (manager.LatestSample.SyncValid ? "READY" : "NOT READY");
            if (!string.IsNullOrEmpty(manager.DisplayMessage)) statusText += "\n" + manager.DisplayMessage;
            if (!string.IsNullOrEmpty(m_LocalMessage)) statusText += "\n" + m_LocalMessage;
            bool failed = status.Stage == EyeMotionCalibrationStage.Failed || status.Stage == EyeMotionCalibrationStage.Cancelled;
            if (!running && failed)
            {
                // A retained termination reason must not be replaced by the next
                // idle connection/ID hint when the participant asks why it ended.
                statusText = status.Stage + ": " + manager.DisplayMessage + "\n" + statusText;
                SetText(m_Warning, manager.DisplayMessage);
            }
            m_Status.color = failed ? new Color(1f, 0.65f, 0.55f) : Color.white;
            SetText(m_Status, statusText);
            SetText(m_Output, string.IsNullOrEmpty(manager.OutputPath)
                ? "Output: a new Calibration_date_time subfolder under the selected save folder."
                : "Output: " + manager.OutputPath);
        }

        private void StartCalibration()
        {
            if (m_IsRecording != null && m_IsRecording())
            {
                m_LocalMessage = "Stop formal Recording first. Calibration was not started.";
                return;
            }
            if (!TryGetRigidBodyId(out int rigidBodyId))
            {
                m_LocalMessage = "Invalid rigid body ID. Use 0 or greater, or explicitly choose -1 (no NOKOV).";
                return;
            }
            string root = m_ResolveRoot != null ? m_ResolveRoot() : null;
            if (string.IsNullOrEmpty(root))
            {
                m_LocalMessage = "The save folder is unavailable. Select a writable folder and retry.";
                return;
            }
            m_LocalMessage = string.Empty;
            EyeMotionCalibrationManager manager = EyeMotionCalibrationManager.EnsureInstance();
            if (!manager.Begin(root, rigidBodyId)) m_LocalMessage = manager.DisplayMessage;
            SetExpanded(true);
            m_NextRefresh = 0f;
        }

        private void CancelCalibration()
        {
            m_LocalMessage = string.Empty;
            EyeMotionCalibrationManager.Instance?.Cancel();
            m_NextRefresh = 0f;
        }

        private bool TryGetRigidBodyId(out int id) => int.TryParse(m_RigidBodyInput.text,
            NumberStyles.Integer, CultureInfo.InvariantCulture, out id) && id >= -1;

        private void SelectEyesOnly()
        {
            // Explicit operator choice only: never silently downgrade a requested
            // three-source experiment when its NOKOV data is missing.
            m_RigidBodyInput.text = "-1";
            m_LocalMessage = "Eyes/HMD-only selected. NO NOKOV comparison will be available. Click Start when ready.";
            m_NextRefresh = 0f;
        }

        private void SetExpanded(bool expanded)
        {
            m_Expanded = expanded;
            m_Scroll.gameObject.SetActive(expanded);
            m_ScrollHint.gameObject.SetActive(expanded);
            FitToAvailableSpace();
            if (expanded) m_Scroll.verticalNormalizedPosition = 1f;
            m_NextRefresh = 0f;
        }

        private void FitToAvailableSpace()
        {
            RectTransform parent = transform as RectTransform;
            float parentWidth = parent != null && parent.rect.width > 0f ? parent.rect.width : 1920f;
            float parentHeight = parent != null && parent.rect.height > 0f ? parent.rect.height : 1080f;
            float width = m_Expanded ? 760f : 420f;
            float scale = Mathf.Min(1f, Mathf.Max(0.1f, (parentWidth - 68f) / width));
            // Keep the upper third (including the existing Record controls) clear.
            // On short views, scroll the content rather than shrinking text vertically.
            float height = m_Expanded
                ? Mathf.Min(690f, Mathf.Max(160f, parentHeight * 0.68f - 28f) / scale) : 48f;
            m_RootRect.localScale = Vector3.one * scale;
            m_RootRect.sizeDelta = new Vector2(width, height);
        }

        private void Build()
        {
            m_Root = new GameObject("EyeMotionCalibrationOperatorPanel", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            m_Root.layer = gameObject.layer;
            m_Root.transform.SetParent(transform, false);
            m_RootRect = (RectTransform)m_Root.transform;
            m_RootRect.anchorMin = m_RootRect.anchorMax = m_RootRect.pivot = new Vector2(1f, 0f);
            m_RootRect.anchoredPosition = new Vector2(-34f, 28f);
            m_Root.GetComponent<Image>().color = new Color(0.015f, 0.045f, 0.085f, 0.98f);
            Button toggle = MakeButton(m_Root.transform, "Expand", "Eye / Motion Calibration  +",
                new Vector2(0f, 0f), new Vector2(420f, 48f), new Color(0.06f, 0.25f, 0.34f), () => SetExpanded(!m_Expanded));
            var toggleRect = (RectTransform)toggle.transform;
            toggleRect.anchorMin = toggleRect.anchorMax = new Vector2(1f, 0f);
            toggleRect.pivot = new Vector2(1f, 0f);
            m_Title = toggle.GetComponentInChildren<TextMeshProUGUI>();
            m_Title.fontSize = 20f;
            m_ScrollHint = MakeText(m_Root.transform, "ScrollHint", "Scroll for preview / output",
                new Vector2(18f, 8f), new Vector2(310f, 32f), 18f);
            var viewport = new GameObject("ScrollableViewport", typeof(RectTransform), typeof(CanvasRenderer),
                typeof(Image), typeof(RectMask2D), typeof(ScrollRect));
            viewport.layer = gameObject.layer;
            viewport.transform.SetParent(m_Root.transform, false);
            RectTransform viewportRect = (RectTransform)viewport.transform;
            viewportRect.anchorMin = Vector2.zero;
            viewportRect.anchorMax = Vector2.one;
            viewportRect.offsetMin = new Vector2(0f, 48f);
            viewportRect.offsetMax = Vector2.zero;
            viewport.GetComponent<Image>().color = Color.clear;
            m_Scroll = viewport.GetComponent<ScrollRect>();
            m_Scroll.viewport = viewportRect;
            m_Scroll.horizontal = false;
            m_Scroll.vertical = true;
            m_Scroll.inertia = false;
            m_Scroll.movementType = ScrollRect.MovementType.Clamped;
            m_Scroll.scrollSensitivity = 35f;
            m_Content = new GameObject("Content", typeof(RectTransform));
            m_Content.layer = gameObject.layer;
            m_Content.transform.SetParent(viewport.transform, false);
            RectTransform contentRect = (RectTransform)m_Content.transform;
            contentRect.anchorMin = contentRect.anchorMax = contentRect.pivot = new Vector2(0f, 1f);
            contentRect.sizeDelta = new Vector2(760f, 690f);
            m_Scroll.content = contentRect;
            m_Status = MakeText(m_Content.transform, "Status", "Waiting for a ready Quest.",
                new Vector2(18f, 572f), new Vector2(724f, 98f), 21f);
            m_Status.enableAutoSizing = true;
            m_Status.fontSizeMin = 16f;
            m_Status.fontSizeMax = 21f;
            m_Status.overflowMode = TextOverflowModes.Ellipsis;
            MakeText(m_Content.transform, "RigidBodyLabel", "NOKOV rigid body ID", new Vector2(18f, 527f), new Vector2(235f, 36f), 22f);
            m_RigidBodyInput = MakeInput(m_Content.transform, new Vector2(258f, 525f), new Vector2(105f, 38f));
            m_RigidBodyInput.text = PlayerPrefs.GetInt("MocapQuestAlignment.RigidBodyId", 0).ToString(CultureInfo.InvariantCulture);
            m_Start = MakeButton(m_Content.transform, "Start", "Start (" + EyeMotionCalibrationProtocol.TotalSeconds.ToString("F0") + " s)", new Vector2(380f, 525f), new Vector2(175f, 38f),
                new Color(0.02f, 0.45f, 0.5f), StartCalibration);
            m_Cancel = MakeButton(m_Content.transform, "Cancel", "Cancel", new Vector2(571f, 525f), new Vector2(170f, 38f),
                new Color(0.5f, 0.15f, 0.1f), CancelCalibration);
            m_EyesOnly = MakeButton(m_Content.transform, "EyesOnly", "No NOKOV: Eyes/HMD only (-1)",
                new Vector2(18f, 480f), new Vector2(390f, 36f), new Color(0.2f, 0.28f, 0.38f), SelectEyesOnly);
            m_Warning = MakeText(m_Content.transform, "Warning", "", new Vector2(18f, 398f), new Vector2(724f, 76f), 20f);
            m_Warning.color = new Color(1f, 0.82f, 0.4f);
            var previewHost = new GameObject("Preview", typeof(RectTransform));
            previewHost.layer = gameObject.layer;
            previewHost.transform.SetParent(m_Content.transform, false);
            RectTransform previewRect = (RectTransform)previewHost.transform;
            previewRect.anchorMin = previewRect.anchorMax = previewRect.pivot = Vector2.zero;
            previewRect.anchoredPosition = new Vector2(18f, 106f);
            previewRect.sizeDelta = new Vector2(724f, 286f);
            m_Preview = EyeMotionCalibrationFirstPersonPreview.Create(transform, previewRect, m_Font);
            m_Output = MakeText(m_Content.transform, "Output", "A new folder is created for every calibration.",
                new Vector2(18f, 55f), new Vector2(724f, 46f), 18f);
            m_Output.overflowMode = TextOverflowModes.Ellipsis;
        }

        private TMP_InputField MakeInput(Transform parent, Vector2 position, Vector2 size)
        {
            var inputObject = new GameObject("RigidBodyId", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(TMP_InputField));
            inputObject.layer = gameObject.layer;
            inputObject.transform.SetParent(parent, false);
            SetRect((RectTransform)inputObject.transform, position, size);
            inputObject.GetComponent<Image>().color = new Color(0.16f, 0.22f, 0.3f);
            TextMeshProUGUI text = MakeText(inputObject.transform, "Text", "", new Vector2(8f, 2f), size - new Vector2(16f, 4f), 24f);
            text.enableWordWrapping = false;
            TMP_InputField field = inputObject.GetComponent<TMP_InputField>();
            field.textViewport = (RectTransform)inputObject.transform;
            field.textComponent = text;
            field.contentType = TMP_InputField.ContentType.IntegerNumber;
            field.characterLimit = 10;
            field.navigation = new Navigation { mode = Navigation.Mode.None };
            return field;
        }

        private Button MakeButton(Transform parent, string name, string label, Vector2 position,
            Vector2 size, Color color, Action action)
        {
            var child = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Button));
            child.layer = gameObject.layer;
            child.transform.SetParent(parent, false);
            SetRect((RectTransform)child.transform, position, size);
            Image image = child.GetComponent<Image>();
            image.color = color;
            Button button = child.GetComponent<Button>();
            button.targetGraphic = image;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.onClick.AddListener(() => action());
            TextMeshProUGUI text = MakeText(child.transform, "Text", label, Vector2.zero, size, 22f);
            text.alignment = TextAlignmentOptions.Center;
            return button;
        }

        private TextMeshProUGUI MakeText(Transform parent, string name, string text,
            Vector2 position, Vector2 size, float fontSize)
        {
            var child = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI));
            child.layer = gameObject.layer;
            child.transform.SetParent(parent, false);
            SetRect((RectTransform)child.transform, position, size);
            TextMeshProUGUI label = child.GetComponent<TextMeshProUGUI>();
            if (m_Font != null) label.font = m_Font;
            label.fontSize = fontSize;
            label.text = text;
            label.color = Color.white;
            label.alignment = TextAlignmentOptions.MidlineLeft;
            label.enableWordWrapping = true;
            label.raycastTarget = false;
            return label;
        }

        private static void SetRect(RectTransform rect, Vector2 position, Vector2 size)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.zero;
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
        }

        private static void SetText(TMP_Text label, string text) { if (label.text != text) label.text = text; }
#endif
    }
}
