using System;
using GameFramework.Event;
using GameMain;
using Mirror;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityGameFramework.Runtime;

namespace GameLogic
{
    /// <summary>
    /// Runtime-created operator panel for spatial alignment and independent PC/Quest
    /// avatar visibility. Keeping it code-driven avoids coupling the controls to one
    /// prefab revision and makes them available in the current experiment UI.
    /// </summary>
    public sealed class ManagerMocapAlignmentControlPanel : MonoBehaviour
    {
        private const string PanelName = "MocapAlignmentRemotePanel";
        private const float StatusTimeout = 3f;
        private const float StatusRequestInterval = 1.5f;
        private const float HoverCollapseDelay = 0.15f;

        private static readonly Vector2 CollapsedPanelSize =
            new Vector2(300f, 52f);
        private static readonly Vector2 ExpandedPanelSize =
            new Vector2(980f, 230f);

        private static readonly Color PanelColor =
            new Color(0.015f, 0.055f, 0.12f, 0.94f);
        private static readonly Color StartColor =
            new Color(0.02f, 0.48f, 0.55f, 1f);
        private static readonly Color PauseColor =
            new Color(0.55f, 0.19f, 0.12f, 1f);
        private static readonly Color ActionColor =
            new Color(0.10f, 0.30f, 0.56f, 1f);
        private static readonly Color ModeColor =
            new Color(0.15f, 0.20f, 0.30f, 1f);

        private TMP_FontAsset m_Font;
        private GameObject m_PanelRoot;
        private GameObject m_ExpandedContentRoot;
        private RectTransform m_PanelRect;
        private TextMeshProUGUI m_TitleText;
        private TextMeshProUGUI m_StatusText;
        private TextMeshProUGUI m_ModeButtonText;
        private TextMeshProUGUI m_PcAvatarButtonText;
        private TextMeshProUGUI m_QuestAvatarButtonText;
        private TextMeshProUGUI m_AvatarStatusText;
        private Button m_StartButton;
        private Button m_PauseButton;
        private Button m_ApplyOnceButton;
        private Button m_ModeButton;
        private Button m_PcAvatarButton;
        private Button m_QuestAvatarButton;
        private MocapQuestAlignmentRemoteMode m_SelectedMode =
            MocapQuestAlignmentRemoteMode.MonitorOnly;
        private bool m_Initialized;
        private bool m_IsOpen;
        private bool m_EventSubscribed;
        private bool m_HasFreshStatus;
        private bool m_HasFreshAvatarStatus;
        private bool m_PcAvatarVisible = true;
        private bool m_QuestAvatarVisible = true;
        private bool m_PcAvatarEffectiveVisible;
        private bool m_QuestAvatarEffectiveVisible;
        private bool m_IsExpanded;
        private bool m_IsPointerOverPanel;
        private float m_LastStatusReceivedAt;
        private float m_LastAvatarStatusReceivedAt;
        private float m_NextStatusRequestAt;
        private float m_NextAvatarStatusRequestAt;
        private float m_CollapseAt = -1f;
        private int m_CommandSequence;
        private int m_AvatarCommandSequence;

        public void Open(TMP_FontAsset font)
        {
#if MANAGER_SERVER
            m_Font = font;
            if (!m_Initialized)
            {
                CreatePanel();
                m_Initialized = true;
            }

            m_IsOpen = true;
            m_PanelRoot.SetActive(true);
            m_PanelRoot.transform.SetAsLastSibling();
            m_IsPointerOverPanel = false;
            SetExpanded(false);
            SubscribeEvents();
            SetWaitingStatus("Quest: requesting alignment status...");
            RefreshPcAvatarStatus();
            SetAvatarWaitingStatus("Quest avatar: requesting status...");
            RequestStatus();
            RequestAvatarStatus();
#endif
        }

        public void Close()
        {
#if MANAGER_SERVER
            m_IsOpen = false;
            m_IsPointerOverPanel = false;
            m_CollapseAt = -1f;
            UnsubscribeEvents();
            if (m_PanelRoot != null)
            {
                m_PanelRoot.SetActive(false);
            }
#endif
        }

        private void OnEnable()
        {
#if MANAGER_SERVER
            if (m_Initialized && m_IsOpen)
            {
                SubscribeEvents();
            }
#endif
        }

        private void OnDisable()
        {
            UnsubscribeEvents();
        }

        private void OnDestroy()
        {
            UnsubscribeEvents();
        }

        private void Update()
        {
#if MANAGER_SERVER
            if (!m_Initialized || !m_IsOpen)
            {
                return;
            }

            float now = Time.unscaledTime;
            if (m_IsExpanded
                && !m_IsPointerOverPanel
                && m_CollapseAt >= 0f
                && now >= m_CollapseAt)
            {
                SetExpanded(false);
            }

            if (m_HasFreshStatus
                && now - m_LastStatusReceivedAt > StatusTimeout)
            {
                m_HasFreshStatus = false;
                SetWaitingStatus("Quest: alignment status timed out");
            }

            if (m_HasFreshAvatarStatus
                && now - m_LastAvatarStatusReceivedAt > StatusTimeout)
            {
                m_HasFreshAvatarStatus = false;
                SetAvatarWaitingStatus("Quest avatar: status timed out");
            }

            if (!m_HasFreshStatus && now >= m_NextStatusRequestAt)
            {
                RequestStatus();
            }

            if (!m_HasFreshAvatarStatus
                && now >= m_NextAvatarStatusRequestAt)
            {
                RequestAvatarStatus();
            }
#endif
        }

        private void SubscribeEvents()
        {
#if MANAGER_SERVER
            if (m_EventSubscribed)
            {
                return;
            }

            GameModule.Event.Subscribe(
                NetSyncStateChangedEventArgs.EventId,
                OnNetSyncStateChanged);
            m_EventSubscribed = true;
#endif
        }

        private void UnsubscribeEvents()
        {
#if MANAGER_SERVER
            if (!m_EventSubscribed)
            {
                return;
            }

            GameModule.Event.Unsubscribe(
                NetSyncStateChangedEventArgs.EventId,
                OnNetSyncStateChanged);
            m_EventSubscribed = false;
#endif
        }

        private void OnNetSyncStateChanged(object sender, GameEventArgs eventArgs)
        {
#if MANAGER_SERVER
            var changed = eventArgs as NetSyncStateChangedEventArgs;
            if (changed == null)
            {
                return;
            }

            if (changed.StateName
                == MocapQuestAlignmentRemoteProtocol.StatusStateName)
            {
                ProcessAlignmentStatus(changed.State);
                return;
            }

            if (changed.StateName
                == MocapAvatarVisibilityRemoteProtocol.StatusStateName)
            {
                ProcessAvatarStatus(changed.State);
            }
#endif
        }

        private void ProcessAlignmentStatus(string json)
        {
#if MANAGER_SERVER
            MocapQuestAlignmentRemoteStatus status;
            try
            {
                status = JsonUtility.FromJson<MocapQuestAlignmentRemoteStatus>(
                    json);
            }
            catch (Exception exception)
            {
                Log.Warning(
                    "Unable to parse Quest alignment status: "
                    + exception.Message);
                return;
            }

            if (status == null || !status.IsSupported || !status.available)
            {
                SetWaitingStatus("Quest: alignment module unavailable");
                return;
            }

            m_HasFreshStatus = true;
            m_LastStatusReceivedAt = Time.unscaledTime;
            m_SelectedMode = IsValidMode(status.mode)
                ? (MocapQuestAlignmentRemoteMode)status.mode
                : MocapQuestAlignmentRemoteMode.MonitorOnly;
            UpdateModeButtonLabel();
            UpdateButtons(status.alignmentEnabled);
            UpdateStatusText(status);
#endif
        }

        private void ProcessAvatarStatus(string json)
        {
#if MANAGER_SERVER
            MocapAvatarVisibilityStatus status;
            try
            {
                status = JsonUtility.FromJson<MocapAvatarVisibilityStatus>(json);
            }
            catch (Exception exception)
            {
                Log.Warning(
                    "Unable to parse Quest avatar visibility status: "
                    + exception.Message);
                return;
            }

            if (status == null || !status.IsSupported || !status.available)
            {
                SetAvatarWaitingStatus(
                    status != null && !string.IsNullOrEmpty(status.reason)
                        ? "Quest avatar: " + status.reason
                        : "Quest avatar: unavailable");
                return;
            }

            m_HasFreshAvatarStatus = true;
            m_LastAvatarStatusReceivedAt = Time.unscaledTime;
            m_QuestAvatarVisible = status.requestedVisible;
            m_QuestAvatarEffectiveVisible = status.effectiveVisible;
            UpdateAvatarButtonLabels();
            UpdateAvatarStatusText(status);
#endif
        }

        private void OnStartAlignment()
        {
            SendCommand(MocapQuestAlignmentRemoteCommandType.Enable);
        }

        private void OnPauseAlignment()
        {
            SendCommand(MocapQuestAlignmentRemoteCommandType.Disable);
        }

        private void OnApplySingleCorrection()
        {
            SendCommand(
                MocapQuestAlignmentRemoteCommandType.ApplySingleCorrection);
        }

        private void OnCycleMode()
        {
            m_SelectedMode = (MocapQuestAlignmentRemoteMode)(
                ((int)m_SelectedMode + 1) % 3);
            UpdateModeButtonLabel();
            SendCommand(MocapQuestAlignmentRemoteCommandType.SetMode);
        }

        private void OnTogglePcAvatar()
        {
#if MANAGER_SERVER
            bool requestedVisible = m_PcAvatarVisible
                && !m_PcAvatarEffectiveVisible
                ? true
                : !m_PcAvatarVisible;
            if (!MocapAvatarVisualController.TrySetVisible(
                    requestedVisible,
                    out MocapAvatarVisibilityStatus status))
            {
                SetAvatarWaitingStatus(
                    "PC avatar: " + (status.reason ?? "unavailable"));
                return;
            }

            m_PcAvatarVisible = status.requestedVisible;
            m_PcAvatarEffectiveVisible = status.effectiveVisible;
            UpdateAvatarButtonLabels();
            UpdateAvatarStatusText(null);
#endif
        }

        private void OnToggleQuestAvatar()
        {
            bool requestedVisible = m_QuestAvatarVisible
                && !m_QuestAvatarEffectiveVisible
                ? true
                : !m_QuestAvatarVisible;
            SendAvatarCommand(requestedVisible, false);
        }

        private void RequestStatus()
        {
            m_NextStatusRequestAt =
                Time.unscaledTime + StatusRequestInterval;
            SendCommand(MocapQuestAlignmentRemoteCommandType.RequestStatus);
        }

        private void RequestAvatarStatus()
        {
            m_NextAvatarStatusRequestAt =
                Time.unscaledTime + StatusRequestInterval;
            SendAvatarCommand(m_QuestAvatarVisible, true);
        }

        private void SendCommand(MocapQuestAlignmentRemoteCommandType commandType)
        {
#if MANAGER_SERVER
            if (!NetworkServer.active)
            {
                SetWaitingStatus("Quest: Mirror server is not active");
                return;
            }

            var command = new MocapQuestAlignmentRemoteCommand
            {
                version = MocapQuestAlignmentRemoteProtocol.CurrentVersion,
                sequence = ++m_CommandSequence,
                command = (int)commandType,
                mode = (int)m_SelectedMode
            };

            GameModule.Event.Fire(
                NetSyncStateWillChangeEventArgs.EventId,
                NetSyncStateWillChangeEventArgs.Create(
                    MocapQuestAlignmentRemoteProtocol.CommandStateName,
                    JsonUtility.ToJson(command),
                    ECallState.CLIENT_RPC,
                    true));

            if (commandType != MocapQuestAlignmentRemoteCommandType.RequestStatus)
            {
                SetWaitingStatus(
                    $"Quest: command sent ({GetCommandLabel(commandType)})...");
            }
#endif
        }

        private void SendAvatarCommand(bool visible, bool requestStatusOnly)
        {
#if MANAGER_SERVER
            if (!NetworkServer.active)
            {
                SetAvatarWaitingStatus("Quest avatar: Mirror server is not active");
                return;
            }

            var command = new MocapAvatarVisibilityRemoteCommand
            {
                version = MocapAvatarVisibilityRemoteProtocol.CurrentVersion,
                sequence = ++m_AvatarCommandSequence,
                visible = visible,
                requestStatusOnly = requestStatusOnly
            };
            GameModule.Event.Fire(
                NetSyncStateWillChangeEventArgs.EventId,
                NetSyncStateWillChangeEventArgs.Create(
                    MocapAvatarVisibilityRemoteProtocol.CommandStateName,
                    JsonUtility.ToJson(command),
                    ECallState.CLIENT_RPC,
                    true));

            if (!requestStatusOnly)
            {
                SetAvatarWaitingStatus(
                    "Quest avatar: command sent ("
                    + (visible ? "ON" : "OFF") + ")...");
            }
#endif
        }

        private void OnPanelHoverChanged(bool isPointerOver)
        {
#if MANAGER_SERVER
            if (!m_IsOpen)
            {
                return;
            }

            m_IsPointerOverPanel = isPointerOver;
            if (isPointerOver)
            {
                m_CollapseAt = -1f;
                SetExpanded(true);
            }
            else
            {
                m_CollapseAt = Time.unscaledTime + HoverCollapseDelay;
            }
#endif
        }

        private void SetExpanded(bool expanded)
        {
#if MANAGER_SERVER
            if (m_PanelRect == null || m_ExpandedContentRoot == null)
            {
                return;
            }

            m_IsExpanded = expanded;
            m_PanelRect.sizeDelta = expanded
                ? ExpandedPanelSize
                : CollapsedPanelSize;
            m_ExpandedContentRoot.SetActive(expanded);
            if (m_TitleText != null)
            {
                m_TitleText.text = expanded
                    ? "Mocap Controls  ▼"
                    : "Mocap Controls  ▲";
            }
#endif
        }

        private void CreatePanel()
        {
            int uiLayer = gameObject.layer;
            m_PanelRoot = new GameObject(
                PanelName,
                typeof(RectTransform),
                typeof(CanvasRenderer),
                typeof(Image));
            m_PanelRoot.layer = uiLayer;
            m_PanelRoot.transform.SetParent(transform, false);

            m_PanelRect = (RectTransform)m_PanelRoot.transform;
            m_PanelRect.anchorMin = Vector2.zero;
            m_PanelRect.anchorMax = Vector2.zero;
            m_PanelRect.pivot = Vector2.zero;
            m_PanelRect.anchoredPosition = new Vector2(34f, 28f);
            m_PanelRect.sizeDelta = CollapsedPanelSize;

            var panelImage = m_PanelRoot.GetComponent<Image>();
            panelImage.color = PanelColor;
            panelImage.raycastTarget = true;

            var hoverArea = m_PanelRoot.AddComponent<MocapControlsHoverArea>();
            hoverArea.Initialize(OnPanelHoverChanged);

            m_TitleText = CreateLabel(
                m_PanelRoot.transform,
                "Title",
                "Mocap Controls  ▲",
                new Vector2(16f, 9f),
                new Vector2(270f, 34f),
                22f,
                FontStyles.Bold,
                TextAlignmentOptions.MidlineLeft);

            m_ExpandedContentRoot = new GameObject(
                "ExpandedContent",
                typeof(RectTransform));
            m_ExpandedContentRoot.layer = uiLayer;
            m_ExpandedContentRoot.transform.SetParent(
                m_PanelRoot.transform,
                false);
            var contentRect =
                (RectTransform)m_ExpandedContentRoot.transform;
            contentRect.anchorMin = Vector2.zero;
            contentRect.anchorMax = Vector2.one;
            contentRect.offsetMin = Vector2.zero;
            contentRect.offsetMax = Vector2.zero;

            m_StatusText = CreateLabel(
                m_ExpandedContentRoot.transform,
                "Status",
                "Quest: waiting for alignment status...",
                new Vector2(16f, 180f),
                new Vector2(944f, 42f),
                18f,
                FontStyles.Normal,
                TextAlignmentOptions.MidlineLeft);
            m_StatusText.enableWordWrapping = false;
            m_StatusText.overflowMode = TextOverflowModes.Ellipsis;

            m_StartButton = CreateButton(
                m_ExpandedContentRoot.transform,
                "StartAlignment",
                "Start Alignment",
                new Vector2(16f, 124f),
                new Vector2(180f, 46f),
                StartColor,
                OnStartAlignment);
            m_PauseButton = CreateButton(
                m_ExpandedContentRoot.transform,
                "PauseAlignment",
                "Pause",
                new Vector2(208f, 124f),
                new Vector2(135f, 46f),
                PauseColor,
                OnPauseAlignment);
            m_ApplyOnceButton = CreateButton(
                m_ExpandedContentRoot.transform,
                "ApplySingleCorrection",
                "Align Once",
                new Vector2(355f, 124f),
                new Vector2(165f, 46f),
                ActionColor,
                OnApplySingleCorrection);
            m_ModeButton = CreateButton(
                m_ExpandedContentRoot.transform,
                "AlignmentMode",
                string.Empty,
                new Vector2(532f, 124f),
                new Vector2(428f, 46f),
                ModeColor,
                OnCycleMode,
                out m_ModeButtonText);

            m_PcAvatarButton = CreateButton(
                m_ExpandedContentRoot.transform,
                "PcAvatarVisibility",
                string.Empty,
                new Vector2(16f, 66f),
                new Vector2(218f, 46f),
                ModeColor,
                OnTogglePcAvatar,
                out m_PcAvatarButtonText);
            m_QuestAvatarButton = CreateButton(
                m_ExpandedContentRoot.transform,
                "QuestAvatarVisibility",
                string.Empty,
                new Vector2(246f, 66f),
                new Vector2(230f, 46f),
                ModeColor,
                OnToggleQuestAvatar,
                out m_QuestAvatarButtonText);
            m_AvatarStatusText = CreateLabel(
                m_ExpandedContentRoot.transform,
                "AvatarVisibilityStatus",
                "Avatar visibility: waiting for status...",
                new Vector2(492f, 66f),
                new Vector2(468f, 46f),
                17f,
                FontStyles.Normal,
                TextAlignmentOptions.MidlineLeft);
            m_AvatarStatusText.enableWordWrapping = false;
            m_AvatarStatusText.overflowMode = TextOverflowModes.Ellipsis;
            UpdateModeButtonLabel();
            UpdateAvatarButtonLabels();
            UpdateButtons(false);
            SetExpanded(false);
        }

        private TextMeshProUGUI CreateLabel(
            Transform parent,
            string objectName,
            string text,
            Vector2 anchoredPosition,
            Vector2 size,
            float fontSize,
            FontStyles fontStyle,
            TextAlignmentOptions alignment)
        {
            var labelObject = new GameObject(
                objectName,
                typeof(RectTransform),
                typeof(CanvasRenderer),
                typeof(TextMeshProUGUI));
            labelObject.layer = gameObject.layer;
            labelObject.transform.SetParent(parent, false);

            var rect = (RectTransform)labelObject.transform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.zero;
            rect.pivot = Vector2.zero;
            rect.anchoredPosition = anchoredPosition;
            rect.sizeDelta = size;

            var label = labelObject.GetComponent<TextMeshProUGUI>();
            label.text = text;
            if (m_Font != null)
            {
                label.font = m_Font;
            }
            label.fontSize = fontSize;
            label.fontStyle = fontStyle;
            label.color = Color.white;
            label.alignment = alignment;
            label.raycastTarget = false;
            return label;
        }

        private Button CreateButton(
            Transform parent,
            string objectName,
            string labelText,
            Vector2 anchoredPosition,
            Vector2 size,
            Color color,
            Action callback)
        {
            return CreateButton(
                parent,
                objectName,
                labelText,
                anchoredPosition,
                size,
                color,
                callback,
                out _);
        }

        private Button CreateButton(
            Transform parent,
            string objectName,
            string labelText,
            Vector2 anchoredPosition,
            Vector2 size,
            Color color,
            Action callback,
            out TextMeshProUGUI label)
        {
            var buttonObject = new GameObject(
                objectName,
                typeof(RectTransform),
                typeof(CanvasRenderer),
                typeof(Image),
                typeof(Button));
            buttonObject.layer = gameObject.layer;
            buttonObject.transform.SetParent(parent, false);

            var rect = (RectTransform)buttonObject.transform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.zero;
            rect.pivot = Vector2.zero;
            rect.anchoredPosition = anchoredPosition;
            rect.sizeDelta = size;

            var image = buttonObject.GetComponent<Image>();
            image.color = color;

            var button = buttonObject.GetComponent<Button>();
            button.targetGraphic = image;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            ColorBlock colors = button.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = new Color(0.80f, 0.95f, 1f, 1f);
            colors.pressedColor = new Color(0.62f, 0.82f, 0.90f, 1f);
            colors.disabledColor = new Color(0.45f, 0.45f, 0.45f, 0.55f);
            button.colors = colors;
            button.onClick.AddListener(() => callback());

            label = CreateLabel(
                buttonObject.transform,
                "Text",
                labelText,
                Vector2.zero,
                size,
                20f,
                FontStyles.Bold,
                TextAlignmentOptions.Center);
            return button;
        }

        private void UpdateModeButtonLabel()
        {
            if (m_ModeButtonText != null)
            {
                m_ModeButtonText.text = "Mode: " + GetModeLabel(m_SelectedMode)
                    + "  (click to change)";
            }
        }

        private void RefreshPcAvatarStatus()
        {
#if MANAGER_SERVER
            MocapAvatarVisibilityStatus status =
                MocapAvatarVisualController.GetStatus();
            if (!status.available)
            {
                SetAvatarWaitingStatus(
                    "PC avatar: " + (status.reason ?? "unavailable"));
                return;
            }

            m_PcAvatarVisible = status.requestedVisible;
            m_PcAvatarEffectiveVisible = status.effectiveVisible;
            UpdateAvatarButtonLabels();
            UpdateAvatarStatusText(null);
#endif
        }

        private void UpdateAvatarButtonLabels()
        {
            if (m_PcAvatarButtonText != null)
            {
                m_PcAvatarButtonText.text =
                    "PC Avatar: " + (m_PcAvatarVisible
                        ? m_PcAvatarEffectiveVisible ? "ON" : "ON / RETRY"
                        : "OFF");
            }
            if (m_QuestAvatarButtonText != null)
            {
                m_QuestAvatarButtonText.text =
                    "Quest Avatar: " + (m_QuestAvatarVisible
                        ? m_QuestAvatarEffectiveVisible ? "ON" : "ON / RETRY"
                        : "OFF");
            }

            SetVisibilityButtonColor(m_PcAvatarButton, m_PcAvatarVisible);
            SetVisibilityButtonColor(
                m_QuestAvatarButton,
                m_QuestAvatarVisible);
        }

        private static void SetVisibilityButtonColor(Button button, bool visible)
        {
            if (button != null && button.targetGraphic is Image image)
            {
                image.color = visible ? StartColor : PauseColor;
            }
        }

        private void UpdateButtons(bool enabled)
        {
            if (m_StartButton != null)
            {
                m_StartButton.interactable = !enabled;
            }
            if (m_PauseButton != null)
            {
                m_PauseButton.interactable = enabled;
            }
            if (m_ApplyOnceButton != null)
            {
                m_ApplyOnceButton.interactable = true;
            }
            if (m_ModeButton != null)
            {
                m_ModeButton.interactable = true;
            }
        }

        private void UpdateStatusText(MocapQuestAlignmentRemoteStatus status)
        {
            string enabledLabel = status.alignmentEnabled ? "Enabled" : "Paused";
            string runtimeStatus = GetRuntimeStatusLabel(status.status);
            string calibration = status.hasValidCalibration
                ? string.Empty
                : " | NO CALIBRATION";
            m_StatusText.color = status.hasValidCalibration
                ? Color.white
                : new Color(1f, 0.73f, 0.30f, 1f);
            m_StatusText.text =
                $"Quest: {enabledLabel} | {runtimeStatus} | "
                + $"dP {status.positionResidualMeters:F3}m | "
                + $"dYaw {status.yawResidualDegrees:F1}deg"
                + calibration;
        }

        private void SetWaitingStatus(string message)
        {
            if (m_StatusText == null)
            {
                return;
            }
            m_StatusText.color = new Color(0.75f, 0.86f, 1f, 1f);
            m_StatusText.text = message;
        }

        private void UpdateAvatarStatusText(
            MocapAvatarVisibilityStatus questStatus)
        {
            if (m_AvatarStatusText == null)
            {
                return;
            }

            string questLabel;
            if (questStatus != null)
            {
                questLabel = questStatus.requestedVisible
                    ? questStatus.effectiveVisible
                        ? "ON"
                        : "ON (inactive)"
                    : "OFF";
            }
            else
            {
                questLabel = m_HasFreshAvatarStatus
                    ? m_QuestAvatarVisible
                        ? m_QuestAvatarEffectiveVisible
                            ? "ON"
                            : "ON (inactive)"
                        : "OFF"
                    : "waiting";
            }

            m_AvatarStatusText.color = Color.white;
            m_AvatarStatusText.text =
                "Display only | PC "
                + (m_PcAvatarVisible
                    ? m_PcAvatarEffectiveVisible
                        ? "ON"
                        : "ON (inactive)"
                    : "OFF")
                + " | Quest " + questLabel;
        }

        private void SetAvatarWaitingStatus(string message)
        {
            if (m_AvatarStatusText == null)
            {
                return;
            }

            m_AvatarStatusText.color =
                new Color(0.75f, 0.86f, 1f, 1f);
            m_AvatarStatusText.text = message;
        }

        private static bool IsValidMode(int mode)
        {
            return mode >= (int)MocapQuestAlignmentRemoteMode.MonitorOnly
                && mode <= (int)MocapQuestAlignmentRemoteMode.Continuous;
        }

        private static string GetModeLabel(MocapQuestAlignmentRemoteMode mode)
        {
            switch (mode)
            {
                case MocapQuestAlignmentRemoteMode.SnapOnceOnEnable:
                    return "Snap Once";
                case MocapQuestAlignmentRemoteMode.Continuous:
                    return "Continuous";
                default:
                    return "Monitor Only";
            }
        }

        private static string GetRuntimeStatusLabel(int status)
        {
            if (!Enum.IsDefined(
                    typeof(MocapQuestAlignmentRemoteRuntimeStatus),
                    status))
            {
                return "Unknown";
            }

            switch ((MocapQuestAlignmentRemoteRuntimeStatus)status)
            {
                case MocapQuestAlignmentRemoteRuntimeStatus.ResolvingReferences:
                    return "Resolving References";
                case MocapQuestAlignmentRemoteRuntimeStatus.WaitingForCalibration:
                    return "Waiting For Calibration";
                case MocapQuestAlignmentRemoteRuntimeStatus.WaitingForRigidBody:
                    return "Waiting For Rigid Body";
                case MocapQuestAlignmentRemoteRuntimeStatus.Monitoring:
                    return "Monitoring";
                case MocapQuestAlignmentRemoteRuntimeStatus.Applying:
                    return "Applying";
                case MocapQuestAlignmentRemoteRuntimeStatus.LargeCorrectionBlocked:
                    return "Large Correction Blocked";
                case MocapQuestAlignmentRemoteRuntimeStatus.InvalidPose:
                    return "Invalid Pose";
                default:
                    return "Disabled";
            }
        }

        private static string GetCommandLabel(
            MocapQuestAlignmentRemoteCommandType commandType)
        {
            switch (commandType)
            {
                case MocapQuestAlignmentRemoteCommandType.Enable:
                    return "start";
                case MocapQuestAlignmentRemoteCommandType.Disable:
                    return "pause";
                case MocapQuestAlignmentRemoteCommandType.ApplySingleCorrection:
                    return "align once";
                case MocapQuestAlignmentRemoteCommandType.SetMode:
                    return "set mode";
                default:
                    return "status";
            }
        }
    }

    internal sealed class MocapControlsHoverArea : MonoBehaviour,
        IPointerEnterHandler,
        IPointerExitHandler
    {
        private Action<bool> m_HoverChanged;

        public void Initialize(Action<bool> hoverChanged)
        {
            m_HoverChanged = hoverChanged;
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            m_HoverChanged?.Invoke(true);
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            m_HoverChanged?.Invoke(false);
        }

        private void OnDisable()
        {
            m_HoverChanged?.Invoke(false);
        }
    }
}
