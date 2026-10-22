using System;
using GameMain;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace GameLogic
{
    /// <summary>PC operator controls for the independent 13-point task; never toggles formal Recording.</summary>
    public sealed class ManagerEyeTrackingValidationPanel : MonoBehaviour
    {
#if MANAGER_SERVER
        private GameObject m_Root;
        private GameObject m_Details;
        private RectTransform m_RootRect;
        private TMP_FontAsset m_Font;
        private TextMeshProUGUI m_ToggleLabel, m_Status, m_Warning, m_Output, m_StartLabel;
        private Button m_Start;
        private Func<string> m_ResolveDirectory;
        private Func<bool> m_IsRecording;
        private ManagerEyeMotionCalibrationPanel m_HeadMotionPanel;
        private bool m_Open, m_Expanded;
        private float m_NextRefresh;
        private string m_LocalMessage = string.Empty;
#endif

        public void Open(TMP_FontAsset font, Func<string> resolveDirectory, Func<bool> isRecording,
            ManagerEyeMotionCalibrationPanel headMotionPanel)
        {
#if MANAGER_SERVER
            m_Font = font;
            m_ResolveDirectory = resolveDirectory;
            m_IsRecording = isRecording;
            m_HeadMotionPanel = headMotionPanel;
            if (m_Root == null) Build();
            m_Open = true;
            m_Root.SetActive(true);
            m_Root.transform.SetAsLastSibling();
            SetExpanded(false);
            Refresh();
#endif
        }

        public void Close()
        {
#if MANAGER_SERVER
            if (m_Open && EyeTrackingValidationManager.Instance != null && EyeTrackingValidationManager.Instance.IsRunning)
                EyeTrackingValidationManager.Instance.Cancel();
            m_Open = false;
            m_ResolveDirectory = null;
            m_IsRecording = null;
            m_HeadMotionPanel = null;
            if (m_Root != null) m_Root.SetActive(false);
#endif
        }

        public void ShowRecordingBlocked(string reason)
        {
#if MANAGER_SERVER
            m_LocalMessage = reason;
            if (m_Root != null) SetExpanded(true);
            m_NextRefresh = 0f;
#endif
        }

        public bool IsExpanded
        {
            get
            {
#if MANAGER_SERVER
                return m_Open && m_Expanded;
#else
                return false;
#endif
            }
        }

        public void Collapse()
        {
#if MANAGER_SERVER
            if (m_Root != null) SetExpanded(false);
#endif
        }

#if MANAGER_SERVER
        private void OnDisable() { Close(); }
        private void OnDestroy() { Close(); }

        private void Update()
        {
            if (!m_Open) return;
            // F9 belongs to QuestCompleteViewMirror. Text entry must never start/cancel a task.
            if (Input.GetKeyDown(KeyCode.F10) && !IsTextInputFocused()) ToggleTask();
            if (Time.unscaledTime < m_NextRefresh) return;
            m_NextRefresh = Time.unscaledTime + 0.1f;
            Refresh();
        }

        private static bool IsTextInputFocused()
        {
            GameObject selected = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
            if (selected == null) return false;
            TMP_InputField tmp = selected.GetComponentInParent<TMP_InputField>();
            InputField input = selected.GetComponentInParent<InputField>();
            return (tmp != null && tmp.isFocused) || (input != null && input.isFocused);
        }

        private void ToggleTask()
        {
            SetExpanded(true);
            m_LocalMessage = string.Empty;
            EyeTrackingValidationManager manager = EyeTrackingValidationManager.Instance;
            if (manager != null && manager.IsRunning)
            {
                manager.Cancel();
                Refresh();
                return;
            }
            if (QuestSystemEyeCalibrationGate.IsBusy)
            {
                m_LocalMessage = "请先完成并退出系统眼动校准。";
                Refresh();
                return;
            }
            if (EyeMotionCalibrationManager.Instance != null && EyeMotionCalibrationManager.Instance.IsRunning)
            {
                m_LocalMessage = "头动标定任务正在进行，请先完成或取消该任务。";
                Refresh();
                return;
            }
            if (!EyeMotionCalibrationManager.TryGetReadyQuest(out _, out string reason))
            {
                m_LocalMessage = "Quest 尚未就绪：" + reason;
                Refresh();
                return;
            }
            string directory = m_ResolveDirectory != null ? m_ResolveDirectory() : null;
            if (string.IsNullOrEmpty(directory))
            {
                m_LocalMessage = "无法准备录制目录，请检查采集端保存路径。";
                Refresh();
                return;
            }
            manager = EyeTrackingValidationManager.EnsureInstance();
            if (!manager.Begin(directory)) m_LocalMessage = manager.DisplayMessage;
            else if (m_IsRecording != null && m_IsRecording())
                manager.AnnotateFormalRecording("RecordAlreadyActive", directory);
            Refresh();
        }

        private void Refresh()
        {
            // The old task's expanded panel owns this corner; F10 can still switch to this panel.
            bool covered = m_HeadMotionPanel != null && m_HeadMotionPanel.IsExpanded;
            m_Root.SetActive(!covered);
            if (covered) return;
            FitToAvailableSpace();
            EyeTrackingValidationManager manager = EyeTrackingValidationManager.Instance;
            bool running = manager != null && manager.IsRunning;
            SetText(m_ToggleLabel, "13点眼动评估 [F10]" + (running ? " · 进行中" : "") + (m_Expanded ? "  −" : "  +"));
            if (!m_Expanded) return;
            bool headTaskRunning = EyeMotionCalibrationManager.Instance != null && EyeMotionCalibrationManager.Instance.IsRunning;
            bool questReady = EyeMotionCalibrationManager.TryGetReadyQuest(out _, out string readinessProblem);
            m_Start.interactable = running || (!QuestSystemEyeCalibrationGate.IsBusy && !headTaskRunning && questReady);
            SetText(m_StartLabel, running ? "取消评估 [F10]" : "开始评估 [F10]");
            SetText(m_Warning, QuestSystemEyeCalibrationGate.IsBusy ? "请先完成并退出系统眼动校准。"
                : headTaskRunning ? "与头动标定互斥，请先完成或取消头动任务。"
                : !questReady ? "Quest 未就绪：" + readinessProblem
                : m_IsRecording != null && m_IsRecording()
                    ? "正式 Record 继续记录；评估起止及重叠区间会另行标注。"
                    : "与当前或下一次 Record 共用实验目录；本按钮仅控制评估任务。");
            string statusText = "1 m · 13点 × 3轮 · 约205秒\n高对比十字 1.5° / 中心点 0.2°；请先系统校准，保持头稳并注视中心小点。";
            if (manager != null)
            {
                EyeTrackingValidationStatus status = manager.Status;
                statusText = "阶段：" + StageLabel(status.Stage) + " · 已收样本：" + manager.ReceivedSampleCount;
                if (running)
                {
                    double remaining = Math.Max(0d, EyeTrackingValidationProtocol.TotalSeconds() - status.Elapsed);
                    statusText += " · 剩余约 " + remaining.ToString("F0") + " 秒";
                    if (status.TrialIndex >= 0 && status.Elapsed >= EyeTrackingValidationProtocol.PreparationSeconds)
                        statusText += "\n第 " + (status.Repetition + 1) + "/3 轮 · 本轮第 "
                            + (status.TrialIndex % EyeTrackingValidationProtocol.TargetCount + 1) + "/13 点"
                            + " · 目标ID " + status.TargetIndex + " · 本点剩余 "
                            + Math.Max(0d, EyeTrackingValidationProtocol.TrialSeconds - status.TrialElapsed).ToString("F1") + " 秒";
                }
                if (!string.IsNullOrEmpty(manager.DisplayMessage)) statusText += "\n" + manager.DisplayMessage;
            }
            if (!string.IsNullOrEmpty(m_LocalMessage)) statusText += "\n" + m_LocalMessage;
            SetText(m_Status, statusText);
            SetText(m_Output, manager == null || string.IsNullOrEmpty(manager.OutputPath)
                ? "输出：实验目录 / EyeTrackingValidation_日期时间（样本、事件、指标报告）"
                : "输出：" + manager.OutputPath);
        }

        private void SetExpanded(bool expanded)
        {
            m_Expanded = expanded;
            if (expanded) m_HeadMotionPanel?.Collapse();
            m_Details.SetActive(expanded);
            m_Root.SetActive(true);
            if (expanded) ManagerOperatorPanelFocus.BringToFront(m_Root);
            m_NextRefresh = 0f;
            FitToAvailableSpace();
        }

        private void FitToAvailableSpace()
        {
            RectTransform parent = transform as RectTransform;
            float availableWidth = parent != null && parent.rect.width > 0f ? parent.rect.width : 1920f;
            float availableHeight = parent != null && parent.rect.height > 0f ? parent.rect.height : 1080f;
            float width = m_Expanded ? 760f : 420f;
            float scale = Mathf.Min(1f, Mathf.Max(0.1f, (availableWidth - 68f) / width),
                Mathf.Max(0.1f, (availableHeight * 0.68f - 86f) / (m_Expanded ? 354f : 48f)));
            m_RootRect.localScale = Vector3.one * scale;
            m_RootRect.sizeDelta = new Vector2(width, m_Expanded ? 354f : 48f);
        }

        private void Build()
        {
            m_Root = new GameObject("EyeTrackingValidationOperatorPanel", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            m_Root.layer = gameObject.layer;
            m_Root.transform.SetParent(transform, false);
            m_RootRect = (RectTransform)m_Root.transform;
            m_RootRect.anchorMin = m_RootRect.anchorMax = m_RootRect.pivot = new Vector2(1f, 0f);
            m_RootRect.anchoredPosition = new Vector2(-34f, 86f);
            m_Root.GetComponent<Image>().color = new Color(0.015f, 0.045f, 0.085f, 0.98f);
            Button toggle = MakeButton(m_Root.transform, "Expand", "13点眼动评估 [F10]  +", Vector2.zero,
                new Vector2(420f, 48f), new Color(0.09f, 0.26f, 0.38f), () => SetExpanded(!m_Expanded));
            RectTransform toggleRect = (RectTransform)toggle.transform;
            toggleRect.anchorMin = toggleRect.anchorMax = toggleRect.pivot = new Vector2(1f, 0f);
            m_ToggleLabel = toggle.GetComponentInChildren<TextMeshProUGUI>();
            m_Details = new GameObject("Details", typeof(RectTransform));
            m_Details.layer = gameObject.layer;
            m_Details.transform.SetParent(m_Root.transform, false);
            RectTransform detailsRect = (RectTransform)m_Details.transform;
            SetRect(detailsRect, new Vector2(0f, 48f), new Vector2(760f, 306f));
            MakeText(m_Details.transform, "Title", "13点眼动追踪评估 · 1 m · 3轮 · 205秒",
                new Vector2(18f, 258f), new Vector2(724f, 34f), 24f);
            m_Status = MakeText(m_Details.transform, "Status", "", new Vector2(18f, 134f), new Vector2(724f, 118f), 20f);
            m_Status.enableAutoSizing = true;
            m_Status.fontSizeMin = 16f;
            m_Status.fontSizeMax = 20f;
            m_Status.overflowMode = TextOverflowModes.Ellipsis;
            m_Warning = MakeText(m_Details.transform, "Warning", "", new Vector2(18f, 81f), new Vector2(474f, 48f), 18f);
            m_Warning.color = new Color(1f, 0.82f, 0.4f);
            m_Warning.overflowMode = TextOverflowModes.Ellipsis;
            m_Start = MakeButton(m_Details.transform, "StartCancel", "开始评估 [F10]",
                new Vector2(508f, 84f), new Vector2(234f, 42f), new Color(0.02f, 0.42f, 0.49f), ToggleTask);
            m_StartLabel = m_Start.GetComponentInChildren<TextMeshProUGUI>();
            m_Output = MakeText(m_Details.transform, "Output", "", new Vector2(18f, 12f), new Vector2(724f, 64f), 17f);
            m_Output.overflowMode = TextOverflowModes.Ellipsis;
            ManagerOperatorPanelFocus.Bind(m_Root);
        }

        private Button MakeButton(Transform parent, string name, string text, Vector2 position, Vector2 size, Color color, Action action)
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
            TextMeshProUGUI label = MakeText(child.transform, "Text", text, new Vector2(5f, 2f), size - new Vector2(10f, 4f), 21f);
            label.alignment = TextAlignmentOptions.Center;
            return button;
        }

        private TextMeshProUGUI MakeText(Transform parent, string name, string text, Vector2 position, Vector2 size, float fontSize)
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

        private static string StageLabel(EyeTrackingValidationStage stage)
        {
            switch (stage)
            {
                case EyeTrackingValidationStage.Idle: return "等待开始";
                case EyeTrackingValidationStage.Preparing: return "准备";
                case EyeTrackingValidationStage.Settling: return "视线稳定期";
                case EyeTrackingValidationStage.Measuring: return "测量期";
                case EyeTrackingValidationStage.Completed: return "已完成";
                case EyeTrackingValidationStage.Cancelled: return "已取消";
                case EyeTrackingValidationStage.Failed: return "失败";
                default: return stage.ToString();
            }
        }
#endif
    }
}
