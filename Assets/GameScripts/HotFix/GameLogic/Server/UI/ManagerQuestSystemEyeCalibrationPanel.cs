using System;
using GameMain;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace GameLogic
{
    /// <summary>Separate PC system-calibration entrance, above the existing three operator entrances.</summary>
    public sealed class ManagerQuestSystemEyeCalibrationPanel : MonoBehaviour
    {
#if MANAGER_SERVER
        private GameObject m_Root, m_Details, m_Launcher;
        private RectTransform m_Rect;
        private TMP_FontAsset m_Font;
        private TextMeshProUGUI m_Label, m_Status, m_CheckLabel, m_ToggleLabel;
        private Button m_Start, m_StartCalibration, m_Check, m_Toggle;
        private TextMeshProUGUI m_StartCalibrationLabel;
        private Func<string> m_BlockingReason;
        private ManagerEyeMotionCalibrationPanel m_Head;
        private ManagerEyeTrackingValidationPanel m_Validation;
        private ManagerVisionSimulationPanel m_Vision;
        private IQuestSystemEyeCalibrationAdb m_BackendOverride;
        private bool m_Open, m_ShowDetails;
        private float m_NextRefresh;
        private string m_LocalMessage = "";
#endif

        public void Open(TMP_FontAsset font, Func<string> blockingReason,
            ManagerEyeMotionCalibrationPanel head, ManagerEyeTrackingValidationPanel validation,
            ManagerVisionSimulationPanel vision, IQuestSystemEyeCalibrationAdb backend = null)
        {
#if MANAGER_SERVER
            m_Font = font;
            m_BlockingReason = blockingReason;
            m_Head = head;
            m_Validation = validation;
            m_Vision = vision;
            m_BackendOverride = backend;
            if (m_Root == null) Build();
            m_Open = true;
            m_Root.transform.SetAsLastSibling();
            m_ShowDetails = QuestSystemEyeCalibrationGate.IsBusy;
            Refresh();
#endif
        }

        public void Close()
        {
#if MANAGER_SERVER
            m_Open = false;
            m_BlockingReason = null;
            m_BackendOverride = null;
            if (m_Root != null) m_Root.SetActive(false);
            if (m_Launcher != null) m_Launcher.SetActive(false);
            // Closing this UI must not cancel Android calibration or unlock another session.
#endif
        }

        public void Collapse()
        {
#if MANAGER_SERVER
            m_ShowDetails = false;
            if (m_Root != null) Refresh();
#endif
        }

        public void ShowBlocked()
        {
#if MANAGER_SERVER
            m_Head?.Collapse();
            m_Validation?.Collapse();
            m_Vision?.Collapse();
            m_ShowDetails = true;
            // The persistent manager owns the wait/return message. Do not leave a
            // local blocked message that would hide its eventual completion.
            m_LocalMessage = "";
            Refresh();
            ManagerOperatorPanelFocus.BringToFront(m_Root);
#endif
        }

#if MANAGER_SERVER
        private void OnDisable() { Close(); }
        private void OnDestroy() { Close(); }

        private void Update()
        {
            if (!m_Open || Time.unscaledTime < m_NextRefresh) return;
            m_NextRefresh = Time.unscaledTime + 0.2f;
            Refresh();
        }

        private void StartCalibration()
        {
            if (QuestSystemEyeCalibrationGate.IsBusy) { ShowBlocked(); return; }
            ManagerOperatorPanelLayout.CollapseOthers(this);
            m_ShowDetails = true;
            m_LocalMessage = "";
            string reason = m_BlockingReason != null ? m_BlockingReason() : null;
            if (!string.IsNullOrEmpty(reason)) m_LocalMessage = reason;
            else if (m_BackendOverride != null)
                QuestSystemEyeCalibrationManager.EnsureInstance().Begin(m_BackendOverride, m_BlockingReason);
            else QuestSystemEyeCalibrationManager.EnsureInstance().Begin(m_BlockingReason);
            Refresh();
            ManagerOperatorPanelFocus.BringToFront(m_Root);
        }

        private void StartQuestCalibration()
        {
            QuestSystemEyeCalibrationManager manager = QuestSystemEyeCalibrationManager.Instance;
            if (manager == null || !manager.IsWaitingForStart) return;
            manager.StartCalibration();
            Refresh();
        }

        private void ToggleDetails()
        {
            m_ShowDetails = !m_ShowDetails;
            if (m_ShowDetails) ManagerOperatorPanelLayout.CollapseOthers(this);
            Refresh();
            if (m_ShowDetails) ManagerOperatorPanelFocus.BringToFront(m_Root);
        }

        private void Refresh()
        {
            if (!m_Open || m_Root == null) return;
            m_Launcher.SetActive(true);
            m_Root.SetActive(m_ShowDetails);
            QuestSystemEyeCalibrationManager manager = QuestSystemEyeCalibrationManager.Instance;
            bool busy = QuestSystemEyeCalibrationGate.IsBusy;
            if (busy) m_LocalMessage = "";
            string reason = m_BlockingReason != null ? m_BlockingReason() : null;
            m_Start.interactable = !busy && string.IsNullOrEmpty(reason);
            m_Label.text = manager != null && manager.IsReturning ? "系统眼动校准 · 返回实验中"
                : manager != null && manager.ReturnFailed ? "系统眼动校准 · 等待返回"
                : manager != null && manager.IsWaitingForStart ? "系统眼动校准 · 等待 PC Start"
                : busy ? "系统眼动校准 · 进行中" : "系统眼动校准";
            // Background status updates must respect the operator's collapse choice.
            bool details = m_ShowDetails;
            m_Details.SetActive(details);
            m_ToggleLabel.text = details ? "收起" : "展开";
            m_Status.text = !string.IsNullOrEmpty(reason) && !busy ? reason :
                !string.IsNullOrEmpty(m_LocalMessage) && !busy ? m_LocalMessage :
                manager != null ? manager.DisplayMessage : "连接 Quest Pro 并允许 USB 调试；保持佩戴后点击开始。";
            bool waitingForStart = manager != null && manager.IsWaitingForStart;
            bool startingCalibration = manager != null && manager.IsStartingCalibration;
            m_StartCalibration.gameObject.SetActive(waitingForStart || startingCalibration);
            m_StartCalibration.interactable = waitingForStart && !startingCalibration;
            m_StartCalibrationLabel.text = startingCalibration ? "正在发送 Start…" : "Start 校准";
            m_Check.gameObject.SetActive(manager != null && (waitingForStart || manager.IsWaitingForExit || manager.ReturnFailed));
            m_Check.interactable = !startingCalibration;
            m_CheckLabel.text = manager != null && manager.ReturnFailed ? "重试返回" : "检查状态";
            ManagerOperatorPanelLayout.FitLauncher((RectTransform)m_Launcher.transform, 0);
            ManagerOperatorPanelLayout.FitPopup(m_Rect, new Vector2(420f, 142f), 0);
        }

        private void Build()
        {
            m_Root = new GameObject("QuestSystemEyeCalibrationOperatorPanel", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            m_Root.layer = gameObject.layer;
            m_Root.transform.SetParent(transform, false);
            m_Rect = (RectTransform)m_Root.transform;
            m_Rect.anchorMin = m_Rect.anchorMax = m_Rect.pivot = new Vector2(1f, 0f);
            m_Rect.anchoredPosition = new Vector2(-34f, 268f);
            m_Root.GetComponent<Image>().color = new Color(0.025f, 0.065f, 0.11f, 0.98f);
            m_Launcher = new GameObject("QuestSystemEyeCalibrationLauncher", typeof(RectTransform));
            m_Launcher.layer = gameObject.layer;
            m_Launcher.transform.SetParent(transform, false);
            m_Start = MakeButton(m_Launcher.transform, "StartSystemEyeCalibration", "系统眼动校准", Vector2.zero,
                new Vector2(336f, 48f), StartCalibration);
            m_Label = m_Start.GetComponentInChildren<TextMeshProUGUI>();
            m_Label.enableAutoSizing = true;
            m_Label.fontSizeMin = 16f;
            m_Label.fontSizeMax = 21f;
            m_Toggle = MakeButton(m_Launcher.transform, "ToggleSystemEyeCalibrationDetails", "展开", new Vector2(336f, 0f),
                new Vector2(84f, 48f), ToggleDetails);
            m_ToggleLabel = m_Toggle.GetComponentInChildren<TextMeshProUGUI>();
            m_Details = new GameObject("Details", typeof(RectTransform));
            m_Details.layer = gameObject.layer;
            m_Details.transform.SetParent(m_Root.transform, false);
            SetRect((RectTransform)m_Details.transform, Vector2.zero, new Vector2(420f, 142f));
            m_Status = MakeText(m_Details.transform, "Status", "", new Vector2(14f, 40f), new Vector2(392f, 96f), 18f);
            m_Status.enableAutoSizing = true;
            m_Status.fontSizeMin = 16f;
            m_Status.fontSizeMax = 18f;
            m_Status.overflowMode = TextOverflowModes.Ellipsis;
            m_StartCalibration = MakeButton(m_Details.transform, "StartQuestEyeCalibration", "Start 校准", new Vector2(14f, 6f),
                new Vector2(170f, 30f), StartQuestCalibration);
            m_StartCalibrationLabel = m_StartCalibration.GetComponentInChildren<TextMeshProUGUI>();
            m_Check = MakeButton(m_Details.transform, "CheckStatus", "检查状态", new Vector2(258f, 6f),
                new Vector2(148f, 30f), () => QuestSystemEyeCalibrationManager.Instance?.CheckAgain());
            m_CheckLabel = m_Check.GetComponentInChildren<TextMeshProUGUI>();
            ManagerOperatorPanelFocus.Bind(m_Root);
            ManagerOperatorPanelFocus.Bind(m_Launcher);
        }

        private Button MakeButton(Transform parent, string name, string text, Vector2 position, Vector2 size, Action action)
        {
            var child = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Button));
            child.layer = gameObject.layer;
            child.transform.SetParent(parent, false);
            SetRect((RectTransform)child.transform, position, size);
            child.GetComponent<Image>().color = new Color(0.10f, 0.31f, 0.40f);
            Button button = child.GetComponent<Button>();
            button.targetGraphic = child.GetComponent<Image>();
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.onClick.AddListener(() => action());
            var label = MakeText(child.transform, "Text", text, new Vector2(5f, 2f), size - new Vector2(10f, 4f), 21f);
            label.alignment = TextAlignmentOptions.Center;
            return button;
        }

        private TextMeshProUGUI MakeText(Transform parent, string name, string text, Vector2 position, Vector2 size, float fontSize)
        {
            var child = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI));
            child.layer = gameObject.layer;
            child.transform.SetParent(parent, false);
            SetRect((RectTransform)child.transform, position, size);
            var label = child.GetComponent<TextMeshProUGUI>();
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
#endif
    }
}
