﻿using UnityGameFramework.Runtime;
using UnityEngine.UI;
using UnityEngine;
using TMPro;
using System;
using System.Collections.Generic;
using System.IO;
using GameMain;
using Crosstales.FB;
using Mirror;
using GameFramework.Event;

namespace GameLogic
{
    /// <summary>
    /// 管理主界面
    /// </summary>
    public partial class ManagerMainForm : UIFormLogic
    {
        #region 界面通用

        [Header("Common")]
        [Tooltip("返回按钮")]
        [SerializeField]
        private Button m_ReturnLastButton;

        [Tooltip("用户名")]
        [SerializeField]
        private TextMeshProUGUI m_UserName;

#if MANAGER_SERVER
        private ManagerMocapAlignmentControlPanel m_MocapAlignmentControlPanel;
        private ManagerEyeMotionCalibrationPanel m_EyeMotionCalibrationPanel;
        private ManagerEyeTrackingValidationPanel m_EyeTrackingValidationPanel;
        private ManagerVisionSimulationPanel m_VisionSimulationPanel;
        private ManagerQuestSystemEyeCalibrationPanel m_QuestSystemEyeCalibrationPanel;
#endif

        private void OnReturnLastInSS()
        {
            // 停止试验
            GameEvent.EventMgr.GetInterface<IActorLogicEvent>().OnStopTrial();
        }

        private void OnStopTrial()
        {
            if (TryGetComponent<UIForm>(out var uiForm))
            {
                // 关闭自身
                GameModule.UI.CloseUIForm(uiForm);
            }
        }

        #endregion

        #region 采集

        [Header("Collection")]

        [Tooltip("界面根对象")]
        [SerializeField]
        private GameObject m_CollectUIRoot;

        [Tooltip("采集按钮")]
        [SerializeField]
        private Button m_CollectButton;

        private void OnEnterCollectMode()
        {
            // 输出日志
            Log.Warning("采集开发中");
        }

        #region 选择保存路径

        [Header("Save Path")]
        [Tooltip("选择保存路径按钮")]
        [SerializeField]
        private Button m_SelectSavePathButton;

        /// <summary>
        /// 保存路径的PlayerPrefs键
        /// </summary>
        private const string SAVED_PATH_KEY = "LastSavedPath";

        /// <summary>
        /// Placeholder shown until the user selects a save folder.
        /// </summary>
        private const string SAVE_PATH_PLACEHOLDER = "Select a save folder";

        /// <summary>
        /// 当前方案文件夹路径（由SchemeSys创建时广播）
        /// </summary>
        private string m_CurrentSchemeFolderPath = string.Empty;

        /// <summary>
        /// 选择保存路径
        /// </summary>
        private void OnSelectSavePath()
        {
            if ((m_RecordToggle != null && m_RecordToggle.isOn) ||
                (EyeMotionCalibrationManager.Instance != null && EyeMotionCalibrationManager.Instance.IsRunning) ||
                (EyeTrackingValidationManager.Instance != null && EyeTrackingValidationManager.Instance.IsRunning))
            {
                Log.Warning("Finish Recording and calibration before changing the save folder. Active files keep their original folder.");
                return;
            }
            string initialPath = HasConfiguredSavePath()
                ? m_SavedPathText.text
                : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string path = FileBrowser.Instance.OpenSingleFolder("Select Save Folder", initialPath);
            // 输出日志
            Log.Info("选择保存路径：" + path);

            if (!string.IsNullOrEmpty(path))
            {
#if MANAGER_SERVER
                try
                {
                    // Changing roots abandons only the pending association, not
                    // its files. Switching A -> B -> A cannot reuse stale A data.
                    SchemeSys.Instance.SelectRecordingSaveRoot(path);
                }
                catch (Exception exception)
                {
                    Log.Error($"Invalid recording folder '{path}': {exception.Message}");
                    return;
                }
#endif
                m_SavedPathText.text = path;
                // 保存路径到PlayerPrefs
                PlayerPrefs.SetString(SAVED_PATH_KEY, path);
                PlayerPrefs.Save();
                // Keep the performance option visible at all times, and only
                // unlock the recording control after a valid path is selected.
                m_RecordFunRoot.SetActive(true);
                m_RecordToggle.interactable = true;
            }
        }

        #endregion

        #region 录制

        [Header("Record")]
        [Tooltip("录制区根对象")]
        [SerializeField]
        private GameObject m_RecordFunRoot;

        [Tooltip("录制按钮")]
        [SerializeField]
        private Toggle m_RecordToggle;

        [Tooltip("开始录制按钮文本")]
        [SerializeField]
        private GameObject m_StartRecordText;

        [Tooltip("停止录制按钮文本")]
        [SerializeField]
        private GameObject m_StopRecordText;

        [Tooltip("保存路径")]
        [SerializeField]
        private TextMeshProUGUI m_SavedPathText;

        [Tooltip("录制时间")]
        [SerializeField]
        private TextMeshProUGUI m_RecordTime;

        [Header("Performance Monitor")]
        [Tooltip("性能监控Toggle")]
        [SerializeField]
        private Toggle m_PerformanceMonitorToggle;

        [Tooltip("勾选后，Performance 开启的实验会额外写入 NetworkPerformance CSV。")]
        [SerializeField]
        private bool m_WriteNetworkPerformanceCsv;

        [Tooltip("性能监控器实例")]
        private NetworkPerformanceMonitor m_PerformanceMonitor;

        private bool m_PerformanceRecordingPending;
        private string m_PendingPerformanceFolderPath = string.Empty;
        private bool m_PerformanceMonitorRequested;
        private bool ShouldRecordPerformanceCsv => m_PerformanceMonitorRequested && m_WriteNetworkPerformanceCsv;
        private float m_NextPerformanceRecordingRetry;
        private TextMeshProUGUI m_RecordingStatus;
        private string m_PerformanceRecordingWarning;
        private bool m_FormalRecordingActive;

        /// <summary>
        /// 当前实验结束时是否需要归档 Unity 日志。
        /// </summary>
        private bool m_UnityLogArchivePending;

        /// <summary>
        /// 当前实验开始时间，用于生成唯一的日志文件名。
        /// </summary>
        private DateTime m_UnityLogRecordingStartedAt;

        /// <summary>
        /// Unity 日志在本次实验开始时的实际文件路径。
        /// </summary>
        private string m_UnityLogSourcePath = string.Empty;

        /// <summary>
        /// Unity 日志在本次实验开始时的字节长度。结束时仅归档该位置之后的内容。
        /// </summary>
        private long m_UnityLogStartOffset;

        [Tooltip("是否已初始化性能监控")]
        private bool m_PerformanceMonitorInitialized = false;
        
        [Tooltip("商品运动数据录制器实例")]
        private ProductMovementRecorder m_ProductMovementRecorder;

        [Tooltip("是否已初始化商品运动数据录制器")]
        private bool m_ProductMovementRecorderInitialized = false;

        [Tooltip("Quest 头显位姿录制器")]
        private QuestPoseRecorder m_QuestPoseRecorder;

        [Header("Quest Palm/Wrist Recording")]
        [Tooltip("记录 Quest 左手 Palm/Wrist。没有安装动捕 marker 时可在 Inspector 关闭以减少一次原生查询。")]
        [SerializeField]
        private bool m_RecordLeftHandPalmWrist = true;

        [Tooltip("记录 Quest 右手 Palm/Wrist。没有安装动捕 marker 时可在 Inspector 关闭以减少一次原生查询。")]
        [SerializeField]
        private bool m_RecordRightHandPalmWrist = true;

        private HandRigidPoseCsvWriter m_HandRigidPoseWriter;
        private readonly HashSet<int> m_HandStartAcknowledgements =
            new HashSet<int>();
        private readonly HashSet<int> m_HandStopAcknowledgements =
            new HashSet<int>();
        private uint m_HandRigidPoseSessionId;
        private int m_ExpectedHandStartAcknowledgements;
        private int m_ExpectedHandStopAcknowledgements;
        private bool m_HandStopPending;
        private bool m_HandStartWarningLogged;
        private float m_NextHandStartRetryTime;
        private float m_HandStopFinalizeTime;

        private void OnStartStopRecord(bool isOn)
        {
            Log.Info($"[ExperimentRecording] Record clicked: {isOn}; Performance={m_PerformanceMonitorToggle != null && m_PerformanceMonitorToggle.isOn}.");
            try
            {
                OnStartStopRecordCore(isOn);
            }
            catch (Exception exception)
            {
                // Optional diagnostics or a failing writer must not leave a live
                // toggle/timer claiming that a session was successfully opened.
                Log.Error("[ExperimentRecording] " + (isOn ? "Start" : "Stop") + " failed: " + exception);
                RunRecordingCleanup("performance", StopPerformanceMonitorAndExport);
                RunRecordingCleanup("products", StopProductMovementRecorderAndExport);
                RunRecordingCleanup("Quest pose", StopQuestPoseRecorderAndExport);
                RunRecordingCleanup("hand pose", RequestStopHandRigidPoseRecording);
#if MANAGER_SERVER
                RunRecordingCleanup("eye hit mapping", EyeHitColliderTransport.RequestStop);
#endif
                if (!string.IsNullOrEmpty(m_CurrentSchemeFolderPath))
                    RunRecordingCleanup("scheme/eyes", () => GameEvent.EventMgr.GetInterface<IActorLogicEvent_Scheme>()
                        .SaveComplete(m_SavedPathText.text));
                RunRecordingCleanup("log archive", ArchiveUnityLog);
                m_FormalRecordingActive = false;
                m_RecordToggle.SetIsOnWithoutNotify(false);
                m_StartRecordText.SetActive(true);
                m_StopRecordText.SetActive(false);
                if (m_PerformanceMonitorToggle != null) m_PerformanceMonitorToggle.interactable = true;
                ShowRecordingStatus("Recording failed: " + exception.Message, true);
            }
        }

        private static void RunRecordingCleanup(string name, Action cleanup)
        {
            try { cleanup(); }
            catch (Exception exception) { Log.Error("[ExperimentRecording] Cleanup " + name + " failed: " + exception); }
        }

        private void ShowRecordingStatus(string message, bool problem = false)
        {
            if (m_RecordingStatus == null && m_RecordTime != null)
            {
                var go = new GameObject("RecordingStatus", typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI));
                go.transform.SetParent(m_RecordTime.transform.parent, false);
                go.layer = m_RecordTime.gameObject.layer;
                m_RecordingStatus = go.GetComponent<TextMeshProUGUI>();
                m_RecordingStatus.font = m_RecordTime.font;
                m_RecordingStatus.fontSize = 14;
                m_RecordingStatus.raycastTarget = false;
                m_RecordingStatus.enableWordWrapping = true;
                m_RecordingStatus.overflowMode = TextOverflowModes.Ellipsis;
                m_RecordingStatus.alignment = TextAlignmentOptions.TopLeft;
                var rect = (RectTransform)go.transform;
                rect.anchorMin = new Vector2(0, 0);
                rect.anchorMax = new Vector2(1, 0);
                rect.pivot = new Vector2(0.5f, 1);
                rect.anchoredPosition = new Vector2(-80, -3);
                rect.sizeDelta = new Vector2(160, 38);
            }
            if (m_RecordingStatus == null) return;
            m_RecordingStatus.text = message ?? string.Empty;
            m_RecordingStatus.color = problem ? new Color(1f, 0.78f, 0.35f) : new Color(0.65f, 0.9f, 0.92f);
        }

        private void OnStartStopRecordCore(bool isOn)
        {
            string savePath = string.Empty;
            EyeMotionCalibrationManager calibration = EyeMotionCalibrationManager.Instance;
            EyeTrackingValidationManager validation = EyeTrackingValidationManager.Instance;
            bool calibrationRunning = calibration != null && calibration.IsRunning;
            bool validationRunning = validation != null && validation.IsRunning;
            bool shortTaskRunning = calibrationRunning || validationRunning;

            // 开始录制
            if (isOn)
            {
#if MANAGER_SERVER
                if (!MainLogicSystem.ProductLayoutRecordingAllowed)
                {
                    Log.Warning("Recording blocked: " + MainLogicSystem.ProductLayoutStatus);
                    ShowRecordingStatus("Recording blocked: " + MainLogicSystem.ProductLayoutStatus, true);
                    m_RecordToggle.SetIsOnWithoutNotify(false);
                    return;
                }
                if (QuestSystemEyeCalibrationGate.IsBusy)
                {
                    var systemCalibration = QuestSystemEyeCalibrationManager.Instance;
                    systemCalibration?.RefreshHeadsetState();
                    string detail = systemCalibration != null ? systemCalibration.DisplayMessage : "系统眼动校准正在进行。";
                    Log.Warning("[ExperimentRecording] Recording blocked by Quest system eye calibration: " + detail);
                    ShowRecordingStatus("请在系统眼动校准面板确认已返回实验，再点击录制。", true);
                    m_RecordToggle.SetIsOnWithoutNotify(false);
                    m_QuestSystemEyeCalibrationPanel?.ShowBlocked();
                    return;
                }
                if (EyeHitColliderTransport.Closing)
                {
                    ShowRecordingStatus("Waiting for the previous Quest collider snapshot to close.", true);
                    m_RecordToggle.SetIsOnWithoutNotify(false);
                    return;
                }
                if (m_HandStopPending || (m_HandRigidPoseWriter != null && m_HandRigidPoseWriter.IsRecording))
                {
                    const string reason = "Previous Palm/Wrist recording is still closing. Wait before starting the next Recording.";
                    Log.Warning(reason);
                    ShowRecordingStatus(reason, true);
                    m_RecordToggle.SetIsOnWithoutNotify(false);
                    m_EyeMotionCalibrationPanel?.ShowRecordingBlocked(reason);
                    m_EyeTrackingValidationPanel?.ShowRecordingBlocked(reason);
                    return;
                }
#endif
                // Resolve a writable path. The old implementation disabled this
                // toggle while the placeholder was visible, so clicks were silently
                // ignored and no recording callback was ever invoked.
                if (!TryResolveSavePath(out savePath))
                {
                    m_RecordToggle.SetIsOnWithoutNotify(false);
                    return;
                }

#if MANAGER_SERVER
                // Calibration-first can consume its pending folder while still
                // running. A calibration already attached to a stopped Record
                // must finish before another Record can create a different trial.
                if (!SchemeSys.Instance.CanBeginRecording(savePath,
                        calibrationRunning ? calibration.RecordingDirectory :
                            validationRunning ? validation.RecordingDirectory : null, out string directoryProblem))
                {
                    Log.Warning(directoryProblem);
                    ShowRecordingStatus(directoryProblem, true);
                    m_RecordToggle.SetIsOnWithoutNotify(false);
                    m_EyeMotionCalibrationPanel?.ShowRecordingBlocked(directoryProblem);
                    m_EyeTrackingValidationPanel?.ShowRecordingBlocked(directoryProblem);
                    return;
                }
#endif

                m_CurrentSchemeFolderPath = string.Empty;
                m_PerformanceRecordingPending = false;
                m_PendingPerformanceFolderPath = string.Empty;
                m_PerformanceRecordingWarning = null;
                // 重置时间
                ResetRecordData();

                // 尽可能靠近 Record 点击时刻保存日志起点，确保后续启动各录制器、
                // 时钟同步和方案创建产生的日志都属于本次实验。
                PrepareUnityLogArchive();

                m_PerformanceMonitorRequested =
                    m_PerformanceMonitorToggle != null && m_PerformanceMonitorToggle.isOn;

                // Quest HMD, eyes and Palm/Wrist all use this same time mapping,
                // so a fresh burst must not depend on the performance Toggle.
                // Recording starts immediately, but mapped PC columns stay empty
                // until the four-timestamp estimate reports Ready.
                UDPClockSync.RequestImmediateSyncBurst(resetEstimate: !shortTaskRunning);
                Log.Info(shortTaskRunning
                    ? "Clock synchronization refreshed without resetting the active eye task's time mapping."
                    : "Clock synchronization started; Quest-to-PC timestamps remain invalid until sync state is Ready.");

                // 启动商品运动数据录制
                StartProductMovementRecorder();
                // 初始化 Quest 位姿录制器；实际文件在方案文件夹创建后打开。
                InitializeQuestPoseRecorder();
            }
            else
            {
                m_FormalRecordingActive = false;
                calibration?.AnnotateFormalRecording("RecordStopped", m_CurrentSchemeFolderPath);
                validation?.AnnotateFormalRecording("RecordStopped", m_CurrentSchemeFolderPath);
                RunRecordingCleanup("performance", StopPerformanceMonitorAndExport);
                // 停止商品运动数据录制
                StopProductMovementRecorderAndExport();
                // 停止 Quest 头显位姿录制
                StopQuestPoseRecorderAndExport();
                // Quest 先停止采样并返回最终计数；PC writer 在收到确认
                // （或安全超时）后排空队列并关闭，避免截断尾样本。
                RequestStopHandRigidPoseRecording();
#if MANAGER_SERVER
                EyeHitColliderTransport.RequestStop();
#endif
            }

            //
            m_StartRecordText.SetActive(!isOn);
            m_StopRecordText.SetActive(isOn);
            if (m_PerformanceMonitorToggle != null) m_PerformanceMonitorToggle.interactable = !isOn;

            // 发送事件
            var schemeEvent = GameEvent.EventMgr.GetInterface<IActorLogicEvent_Scheme>();
            if (isOn)
            {
                schemeEvent.SaveStart(m_SavedPathText.text);
                if (string.IsNullOrEmpty(m_CurrentSchemeFolderPath) || !Directory.Exists(m_CurrentSchemeFolderPath))
                    throw new IOException($"No experiment session folder was opened under {savePath}.");
                if (m_ProductMovementRecorder == null || !m_ProductMovementRecorder.IsRecording ||
                    Directory.GetFiles(m_CurrentSchemeFolderPath, "ProductMovement_*.csv").Length != 1)
                    throw new IOException($"ProductMovement writer did not start in {m_CurrentSchemeFolderPath}.");
                if (!File.Exists(m_ProductMovementRecorder.LayoutEventFilePath))
                    throw new IOException($"ProductLayoutEvents file is missing in {m_CurrentSchemeFolderPath}.");
                if (!File.Exists(m_ProductMovementRecorder.StudyTaskEventFilePath))
                    throw new IOException($"StudyTaskEvents file is missing in {m_CurrentSchemeFolderPath}.");
                if (m_QuestPoseRecorder == null || !m_QuestPoseRecorder.IsRecording)
                    throw new IOException($"QuestPose writer did not start in {m_CurrentSchemeFolderPath}.");
                if (m_HandRigidPoseWriter == null || !m_HandRigidPoseWriter.IsRecording)
                    throw new IOException($"HandPalmWrist writer did not start in {m_CurrentSchemeFolderPath}.");

                int manifestCount = Directory.GetFiles(m_CurrentSchemeFolderPath, "*.vbsoedtd").Length;
                if (manifestCount != 1)
                    throw new IOException($"Expected one .vbsoedtd manifest in {m_CurrentSchemeFolderPath}, found {manifestCount}.");
                var gazeWriters = UnityEngine.Object.FindObjectsOfType(typeof(GazeDataSaver));
                var gazeWriter = gazeWriters.Length == 1 ? (GazeDataSaver)gazeWriters[0] : null;
                int eyeFileCount = Directory.GetFiles(m_CurrentSchemeFolderPath, "EyesTracking_*.csv").Length;
                if (gazeWriter == null || !gazeWriter.IsRecording || eyeFileCount != 1)
                {
                    string fileName = string.Format(GameMain.Constant.File.EyesTrackingFile, Path.GetFileName(m_CurrentSchemeFolderPath));
                    string reason = gazeWriter?.LastRecordingError;
                    throw new IOException($"The eye-data writer did not start for {Path.Combine(m_CurrentSchemeFolderPath, fileName)}. " +
                        $"Scene writers: {gazeWriters.Length}, active: {gazeWriter?.IsRecording == true}, eye CSV files: {eyeFileCount}." +
                        (string.IsNullOrEmpty(reason) ? string.Empty : " " + reason));
                }
                calibration?.AnnotateFormalRecording("RecordStarted", m_CurrentSchemeFolderPath);
                validation?.AnnotateFormalRecording("RecordStarted", m_CurrentSchemeFolderPath);

                m_FormalRecordingActive = true;
                if (m_PerformanceMonitorRequested)
                    StartSessionPerformanceMonitor();
                ShowRecordingStatus(m_PerformanceRecordingWarning ?? "Recording to: " + m_CurrentSchemeFolderPath,
                    !string.IsNullOrEmpty(m_PerformanceRecordingWarning));
                Log.Info("[ExperimentRecording] Recording active: " + m_CurrentSchemeFolderPath);
            }
            else
            {
                schemeEvent.SaveComplete(m_SavedPathText.text);
                ArchiveUnityLog();
                ShowRecordingStatus("Saved: " + m_CurrentSchemeFolderPath);
            }
        }

        /// <summary>
        /// 为本次实验准备 Unity 日志区间归档，并记录原日志当前的字节位置。
        /// </summary>
        private void PrepareUnityLogArchive()
        {
            m_UnityLogRecordingStartedAt = DateTime.Now;
            m_UnityLogArchivePending = false;
            m_UnityLogSourcePath = ResolveUnityLogPath();
            m_UnityLogStartOffset = 0L;

            if (string.IsNullOrEmpty(m_UnityLogSourcePath) || !File.Exists(m_UnityLogSourcePath))
            {
                Log.Warning($"Unity log capture could not start: source log was not found at " +
                            $"'{m_UnityLogSourcePath}'.");
                return;
            }

            try
            {
                using (var sourceStream = new FileStream(
                           m_UnityLogSourcePath,
                           FileMode.Open,
                           FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                {
                    m_UnityLogStartOffset = sourceStream.Length;
                }

                m_UnityLogArchivePending = true;
                Log.Info($"[ExperimentRecording] Unity log capture started at " +
                         $"{m_UnityLogRecordingStartedAt:yyyy-MM-dd HH:mm:ss.fff}; " +
                         $"source offset={m_UnityLogStartOffset} bytes.");
            }
            catch (Exception exception)
            {
                m_UnityLogSourcePath = string.Empty;
                m_UnityLogStartOffset = 0L;
                Log.Error($"Unable to mark Unity log capture start: {exception.Message}");
            }
        }

        private void CancelUnityLogArchive()
        {
            m_UnityLogArchivePending = false;
            m_UnityLogSourcePath = string.Empty;
            m_UnityLogStartOffset = 0L;
        }

        /// <summary>
        /// 将本次 Record 开始位置之后的 Unity Editor/Player 日志复制到实验文件夹。
        /// 日志文件在 Unity 运行时会被占用，因此使用共享读方式复制。
        /// </summary>
        private void ArchiveUnityLog()
        {
            if (!m_UnityLogArchivePending)
            {
                return;
            }

            m_UnityLogArchivePending = false;
            Log.Info($"[ExperimentRecording] Recording stopped at " +
                     $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}; archiving Unity log.");

            string sourcePath = m_UnityLogSourcePath;
            long startOffset = m_UnityLogStartOffset;
            m_UnityLogSourcePath = string.Empty;
            m_UnityLogStartOffset = 0L;
            if (string.IsNullOrEmpty(sourcePath) || !File.Exists(sourcePath))
            {
                Log.Warning($"Unity log archive skipped: source log was not found at '{sourcePath}'.");
                return;
            }

            string folderPath = string.IsNullOrEmpty(m_CurrentSchemeFolderPath)
                ? m_SavedPathText.text.Trim()
                : m_CurrentSchemeFolderPath;

            try
            {
                Directory.CreateDirectory(folderPath);
                string destinationPath = Path.Combine(
                    folderPath,
                    $"UnityLog_{m_UnityLogRecordingStartedAt:yyyyMMdd_HHmmss_fff}.log");

                using (var sourceStream = new FileStream(
                           sourcePath,
                           FileMode.Open,
                           FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                using (var destinationStream = new FileStream(
                           destinationPath,
                           FileMode.Create,
                           FileAccess.Write,
                           FileShare.Read))
                {
                    if (sourceStream.Length < startOffset)
                    {
                        // Unity/操作系统可能在实验期间轮转或截断日志。新文件不包含
                        // 实验前的历史内容，因此从文件开头归档是最安全的退化行为。
                        Log.Warning($"Unity log was truncated or rotated during recording; " +
                                    $"capturing the current file from byte 0 instead of {startOffset}.");
                        startOffset = 0L;
                    }

                    sourceStream.Seek(startOffset, SeekOrigin.Begin);
                    sourceStream.CopyTo(destinationStream);
                    destinationStream.Flush();
                }

                Log.Info($"Unity log segment archived to: {destinationPath} " +
                         $"(started at source byte {startOffset}).");
            }
            catch (Exception exception)
            {
                Log.Error($"Unable to archive Unity log '{sourcePath}': {exception.Message}");
            }
        }

        private static string ResolveUnityLogPath()
        {
            string logPath = Application.consoleLogPath;
            if (!string.IsNullOrEmpty(logPath) && File.Exists(logPath))
            {
                return logPath;
            }

#if UNITY_EDITOR_WIN
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(localAppData))
            {
                return Path.Combine(localAppData, "Unity", "Editor", "Editor.log");
            }
#endif

            return logPath;
        }

        /// <summary>
        /// 初始化性能监控
        /// </summary>
        private bool InitializePerformanceMonitor()
        {
            if (m_PerformanceMonitorInitialized && m_PerformanceMonitor != null)
            {
                return true;
            }

            m_PerformanceMonitor = NetworkPerformanceMonitor.Instance;
            if (m_PerformanceMonitor != null)
            {
                m_PerformanceMonitorInitialized = true;
                return true;
            }

            // 获取NetworkManager实例
            NetworkManager networkManager = NetworkManager.singleton;
            if (networkManager == null)
            {
                Log.Error("NetworkManager not found; performance monitor initialization failed.");
                return false;
            }

            // 使用集成助手设置性能监控
#if UNITY_EDITOR
            m_PerformanceMonitor = NetworkPerformanceIntegration.SetupNetworkPerformanceMonitor(networkManager);
#else
            m_PerformanceMonitor = NetworkPerformanceIntegration.SetupNetworkPerformanceMonitor(networkManager, false);
#endif
            m_PerformanceMonitorInitialized = m_PerformanceMonitor != null;
            if (m_PerformanceMonitorInitialized)
            {
                Log.Info("Performance monitor initialized.");
            }

            return m_PerformanceMonitorInitialized;
        }

        /// <summary>
        /// 启动性能监控
        /// </summary>
        private bool StartPerformanceMonitor()
        {
            // 确保性能监控已初始化
            if (!InitializePerformanceMonitor())
            {
                return false;
            }

            // 启用性能监控
            if (m_PerformanceMonitor != null)
            {
                m_PerformanceMonitor.IsEnabled = true;
                m_PerformanceMonitor.ResetStatistics();

                // The monitor may be created after Mirror's OnStartServer callback,
                // so synchronize the PC/VR link state when recording begins.
                // Packet-driven eye/mocap links reactivate themselves.
                if (NetworkServer.active || NetworkClient.active)
                {
                    m_PerformanceMonitor.UpdateLinkActivity("PC<->VR 状态同步");
                }

                Log.Info("Performance monitor started.");
                return true;
            }

            return false;
        }
        
        // Optional diagnostics may use a separate CSV. Start them only once the
        // experiment writers own the accepted session directory.
        private void StartSessionPerformanceMonitor()
        {
            try
            {
                if (!StartPerformanceMonitor())
                    throw new InvalidOperationException("Network performance monitor is unavailable.");
                if (ShouldRecordPerformanceCsv)
                    SchedulePerformanceRecording(m_CurrentSchemeFolderPath, "recording started");
            }
            catch (Exception exception)
            {
                RunRecordingCleanup("partial performance initialization", StopPerformanceMonitorAndExport);
                m_PerformanceRecordingWarning = "Performance unavailable; experiment data still recording.";
                Log.Warning("[ExperimentRecording] Optional performance unavailable: " + exception);
            }
        }

        /// <summary>
        /// 初始化商品运动数据录制器
        /// </summary>
        private void InitializeProductMovementRecorder()
        {
            if (m_ProductMovementRecorderInitialized) return;
            
            // 检查是否已存在
            m_ProductMovementRecorder = ProductMovementRecorder.Instance;
            m_ProductMovementRecorderInitialized = true;
            Log.Info("Product movement recorder initialized.");
        }

        /// <summary>
        /// 启动商品运动数据录制
        /// </summary>
        private void StartProductMovementRecorder()
        {
            // 确保已初始化
            if (!m_ProductMovementRecorderInitialized)
            {
                InitializeProductMovementRecorder();
            }
        }

        private void InitializeQuestPoseRecorder()
        {
            if (m_QuestPoseRecorder == null)
            {
                m_QuestPoseRecorder = new QuestPoseRecorder();
                Log.Info("Quest pose recorder initialized.");
            }
        }

        private void OnUpdateQuestPose(object sender, GameEventArgs eventArgs)
        {
            if (m_QuestPoseRecorder == null || !m_QuestPoseRecorder.IsRecording)
            {
                return;
            }

            var hmdInfo = eventArgs as UpdateHMDInfoEventArgs;
            if (hmdInfo != null)
            {
                m_QuestPoseRecorder.Record(hmdInfo);
            }
        }

        /// <summary>
        /// 停止性能监控并结束录制
        /// </summary>
        private void StopPerformanceMonitorAndExport()
        {
            bool wasPending = m_PerformanceRecordingPending;
            m_PerformanceRecordingPending = false;
            m_PendingPerformanceFolderPath = string.Empty;
            bool requested = m_PerformanceMonitorRequested;
            m_PerformanceMonitorRequested = false;
            if (m_PerformanceMonitor == null || (!requested && !m_PerformanceMonitor.IsRecording)) return;

            // 禁用性能监控
            m_PerformanceMonitor.IsEnabled = false;
            
            // 停止实时录制
            if (m_PerformanceMonitor.IsRecording)
            {
                string filePath = m_PerformanceMonitor.StopRecording();
                Log.Info($"Performance monitor stopped, recording saved to: {filePath}");
            }
            else if (wasPending)
            {
                // Do not substitute a history dump containing pre-session rows.
                Log.Warning("Performance recording could not open its session CSV. Other experiment files were recorded separately.");
            }
        }
        
        /// <summary>
        /// 停止商品运动数据录制并导出
        /// </summary>
        private void StopProductMovementRecorderAndExport()
        {
            if (m_ProductMovementRecorder == null) return;
            
            // 停止实时录制
            if (m_ProductMovementRecorder.IsRecording)
            {
                string filePath = m_ProductMovementRecorder.StopRecording();
                Log.Info($"Product movement recorder stopped, recording saved to: {filePath}");
            }
            else
            {
                // 如果没有正在录制，也需要处理
                Log.Info("Product movement recorder was not recording.");
            }
        }

        private void StopQuestPoseRecorderAndExport()
        {
            if (m_QuestPoseRecorder == null || !m_QuestPoseRecorder.IsRecording)
            {
                return;
            }

            string filePath = m_QuestPoseRecorder.StopRecording();
            Log.Info($"Quest pose recorder stopped, recording saved to: {filePath}");
        }

        private void StartHandRigidPoseRecording(string folderPath)
        {
            FinalizeHandRigidPoseRecording(false);

            m_HandRigidPoseWriter ??= new HandRigidPoseCsvWriter();
            if (m_HandRigidPoseWriter.IsRecording)
            {
                Log.Error(
                    "ManagerMainForm: previous Palm/Wrist writer is still " +
                    "stopping; new recording was not started.");
                return;
            }

            m_HandRigidPoseSessionId = CreateHandRigidPoseSessionId();
            string csvPath = Path.Combine(
                folderPath,
                $"HandPalmWrist_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
            if (!m_HandRigidPoseWriter.StartRecording(
                    csvPath,
                    m_HandRigidPoseSessionId))
            {
                Log.Error($"ManagerMainForm: Palm/Wrist 录制启动失败: {csvPath}");
                return;
            }

            m_HandStartAcknowledgements.Clear();
            m_HandStopAcknowledgements.Clear();
            m_ExpectedHandStartAcknowledgements = 0;
            m_ExpectedHandStopAcknowledgements = 0;
            m_HandStopPending = false;
            m_HandStartWarningLogged = false;
            m_NextHandStartRetryTime = 0f;
            HandRigidPoseMirrorTransport.BeginServerReception(
                OnHandRigidPoseBatch,
                OnHandRigidPoseStatus);
            SendHandRigidPoseStartControl();
            Log.Info($"ManagerMainForm: 开始 Quest Palm/Wrist 录制: {csvPath}");
        }

        private void SendHandRigidPoseStartControl()
        {
            if (m_HandRigidPoseWriter == null ||
                !m_HandRigidPoseWriter.IsRecording ||
                m_HandStopPending)
            {
                return;
            }

            bool sent = HandRigidPoseMirrorTransport.TrySendControl(
                m_HandRigidPoseSessionId,
                true,
                m_RecordLeftHandPalmWrist,
                m_RecordRightHandPalmWrist,
                out int recipientCount,
                out string failureReason);
            m_ExpectedHandStartAcknowledgements = Math.Max(
                m_ExpectedHandStartAcknowledgements,
                recipientCount);
            m_NextHandStartRetryTime = Time.realtimeSinceStartup + 1f;
            if (sent)
            {
                m_HandStartWarningLogged = false;
            }
            else if (!m_HandStartWarningLogged)
            {
                Log.Warning(
                    "Quest Palm/Wrist start command is waiting: " +
                    failureReason);
                m_HandStartWarningLogged = true;
            }
        }

        private void RequestStopHandRigidPoseRecording()
        {
            if (m_HandRigidPoseWriter == null ||
                !m_HandRigidPoseWriter.IsRecording ||
                m_HandStopPending)
            {
                return;
            }

            m_HandStopPending = true;
            m_HandStopAcknowledgements.Clear();
            bool sent = HandRigidPoseMirrorTransport.TrySendControl(
                m_HandRigidPoseSessionId,
                false,
                m_RecordLeftHandPalmWrist,
                m_RecordRightHandPalmWrist,
                out int recipientCount,
                out string failureReason);
            m_ExpectedHandStopAcknowledgements = Math.Max(
                Math.Max(
                    recipientCount,
                    m_ExpectedHandStartAcknowledgements),
                m_HandStartAcknowledgements.Count);
            m_HandStopFinalizeTime = Time.realtimeSinceStartup + 1f;
            if (!sent)
            {
                Log.Warning(
                    "Quest Palm/Wrist stop acknowledgement unavailable: " +
                    failureReason);
                FinalizeHandRigidPoseRecording(false);
            }
        }

        private void OnHandRigidPoseBatch(
            int connectionId,
            HandRigidPoseBatchMessage message)
        {
            if (m_HandRigidPoseWriter == null ||
                !m_HandRigidPoseWriter.IsRecording ||
                message.SessionId != m_HandRigidPoseSessionId)
            {
                return;
            }

            int count = Math.Min(message.Count, (byte)4);
            if (count > 0)
            {
                // A valid sample is also proof that this connection accepted
                // the start command, even if its reliable StartAck was lost.
                m_HandStartAcknowledgements.Add(connectionId);
                m_HandRigidPoseWriter.TryEnqueue(
                    connectionId,
                    message.Sample0);
            }
            if (count > 1)
            {
                m_HandRigidPoseWriter.TryEnqueue(
                    connectionId,
                    message.Sample1);
            }
            if (count > 2)
            {
                m_HandRigidPoseWriter.TryEnqueue(
                    connectionId,
                    message.Sample2);
            }
            if (count > 3)
            {
                m_HandRigidPoseWriter.TryEnqueue(
                    connectionId,
                    message.Sample3);
            }
        }

        private void OnHandRigidPoseStatus(
            int connectionId,
            HandRigidPoseStatusMessage status)
        {
            if (m_HandRigidPoseWriter == null ||
                !m_HandRigidPoseWriter.IsRecording ||
                status.SessionId != m_HandRigidPoseSessionId)
            {
                return;
            }

            m_HandRigidPoseWriter.ReportQuestStatus(connectionId, status);
            bool isStartAcknowledgement = status.Available &&
                status.Recording &&
                (status.Kind == HandRigidPoseStatusKind.Started ||
                 status.Kind == HandRigidPoseStatusKind.Active ||
                 status.Kind == HandRigidPoseStatusKind.Resumed);
            if (isStartAcknowledgement && !m_HandStopPending)
            {
                if (status.Kind == HandRigidPoseStatusKind.Resumed)
                {
                    // One Quest is used for an experiment. A Mirror reconnect
                    // may assign it a new connection id; replace the stale id.
                    m_HandStartAcknowledgements.Clear();
                }
                m_HandStartAcknowledgements.Add(connectionId);
                m_HandStartWarningLogged = false;
                // Periodic idempotent health command also recovers a Quest that
                // reconnects with a new Mirror connection id mid-session.
                m_NextHandStartRetryTime = Time.realtimeSinceStartup + 5f;
                return;
            }

            if (!status.Available ||
                status.Kind == HandRigidPoseStatusKind.Unavailable ||
                status.Kind == HandRigidPoseStatusKind.Rejected)
            {
                Log.Error("Quest Palm/Wrist recorder unavailable: " + status.Reason);
                m_NextHandStartRetryTime = Time.realtimeSinceStartup + 2f;
                return;
            }

            if (!m_HandStopPending &&
                (status.Kind == HandRigidPoseStatusKind.Interrupted ||
                 status.Kind == HandRigidPoseStatusKind.StoppedByManager ||
                 !status.Recording))
            {
                m_HandStartAcknowledgements.Remove(connectionId);
                m_NextHandStartRetryTime = 0f;
                Log.Warning(
                    "Quest Palm/Wrist capture stopped while PC recording is " +
                    "still active; start will be retried. Reason: " +
                    status.Reason);
                return;
            }

            if (m_HandStopPending &&
                status.Kind == HandRigidPoseStatusKind.StoppedByManager &&
                !status.Recording)
            {
                m_HandStopAcknowledgements.Add(connectionId);
                if (m_ExpectedHandStopAcknowledgements <= 0 ||
                    m_HandStopAcknowledgements.Count >=
                    m_ExpectedHandStopAcknowledgements)
                {
                    // Reliable final batch precedes this status. Keep a short
                    // grace period for earlier unreliable batches already in
                    // the transport receive queue.
                    m_HandStopFinalizeTime = Math.Min(
                        m_HandStopFinalizeTime,
                        Time.realtimeSinceStartup + 0.2f);
                }
            }
        }

        private void UpdateHandRigidPoseRecording()
        {
            if (m_HandRigidPoseWriter == null ||
                !m_HandRigidPoseWriter.IsRecording)
            {
                return;
            }

            if (m_HandRigidPoseWriter.TryConsumeFault(out Exception fault))
            {
                Log.Error("Palm/Wrist CSV writer failed: " + fault.Message);
                HandRigidPoseMirrorTransport.TrySendControl(
                    m_HandRigidPoseSessionId,
                    false,
                    m_RecordLeftHandPalmWrist,
                    m_RecordRightHandPalmWrist,
                    out _,
                    out _);
                FinalizeHandRigidPoseRecording(false);
                return;
            }

            if (m_HandStopPending)
            {
                if (Time.realtimeSinceStartup >= m_HandStopFinalizeTime)
                {
                    bool acknowledged =
                        m_ExpectedHandStopAcknowledgements > 0 &&
                        m_HandStopAcknowledgements.Count >=
                            m_ExpectedHandStopAcknowledgements &&
                        m_HandStartAcknowledgements.IsSubsetOf(
                            m_HandStopAcknowledgements);
                    FinalizeHandRigidPoseRecording(acknowledged);
                }
                return;
            }

            if (Time.realtimeSinceStartup >= m_NextHandStartRetryTime)
            {
                SendHandRigidPoseStartControl();
            }
        }

        private void FinalizeHandRigidPoseRecording(bool normalStop)
        {
            if (m_HandRigidPoseWriter == null ||
                !m_HandRigidPoseWriter.IsRecording)
            {
                HandRigidPoseMirrorTransport.EndServerReception();
                m_HandStopPending = false;
                return;
            }

            HandRigidPoseRecordingResult result =
                m_HandRigidPoseWriter.StopRecording(normalStop);
            if (m_HandRigidPoseWriter.IsRecording)
            {
                // Join timed out: the worker still owns the stream. Keep the
                // stop state and retry later instead of disposing underneath
                // the writer or accidentally starting another session.
                m_HandStopPending = true;
                m_HandStopFinalizeTime = Time.realtimeSinceStartup + 1f;
                Log.Warning(
                    "Palm/Wrist CSV writer is still draining; finalization " +
                    "will be retried.");
                return;
            }
            HandRigidPoseMirrorTransport.EndServerReception();
            m_HandStopPending = false;
            string artifactFolder = !string.IsNullOrEmpty(result.CsvPath)
                ? Path.GetDirectoryName(result.CsvPath)
                : string.Empty;
            if (!string.IsNullOrEmpty(artifactFolder))
            {
                // The summary is created only after the asynchronous writer has
                // drained. Refresh now so the scheme never points at a summary
                // that does not exist yet.
                SchemeSys.Instance.RefreshSchemeDataFiles(artifactFolder);
            }
            if (result.Complete)
            {
                Log.Info(
                    $"Quest Palm/Wrist recording saved: {result.CsvPath}; " +
                    $"summary: {result.SummaryPath}; rows={result.Written}.");
            }
            else
            {
                Log.Warning(
                    $"Quest Palm/Wrist recording is incomplete or contains " +
                    $"drops: {result.CsvPath}; summary: {result.SummaryPath}; " +
                    $"written={result.Written}, queuedDrops={result.QueueDropped}.");
            }
        }

        private static uint CreateHandRigidPoseSessionId()
        {
            unchecked
            {
                uint sessionId = (uint)DateTime.UtcNow.Ticks ^
                    (uint)Environment.TickCount;
                return sessionId == 0 ? 1u : sessionId;
            }
        }

        /// <summary>
        /// 处理方案文件夹创建事件
        /// </summary>
        /// <param name="folderPath">方案文件夹完整路径</param>
        private void OnSchemeFolderCreated(string folderPath)
        {
            m_CurrentSchemeFolderPath = folderPath;
            Log.Info($"ManagerMainForm: 方案文件夹已创建: {folderPath}");
            
            // 商品运动数据录制开始录制到方案文件夹
            // 确保已初始化
            if (!m_ProductMovementRecorderInitialized)
            {
                InitializeProductMovementRecorder();
            }
            
            if (m_ProductMovementRecorder != null)
            {
                string csvPath = System.IO.Path.Combine(folderPath,
                    $"ProductMovement_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
                if (m_ProductMovementRecorder.StartRecording(csvPath))
                    Log.Info($"ManagerMainForm: 开始商品运动数据录制: {csvPath}");
                else
                    Log.Error($"ManagerMainForm: 商品运动数据录制启动失败: {csvPath}");
            }

            InitializeQuestPoseRecorder();
            if (m_QuestPoseRecorder != null && !m_QuestPoseRecorder.IsRecording)
            {
                string questPoseCsvPath = Path.Combine(
                    folderPath,
                    $"QuestPose_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
                if (m_QuestPoseRecorder.StartRecording(questPoseCsvPath))
                {
                    Log.Info($"ManagerMainForm: 开始 Quest 位姿录制: {questPoseCsvPath}");
                }
                else
                {
                    Log.Error($"ManagerMainForm: Quest 位姿录制启动失败: {questPoseCsvPath}");
                }
            }

            StartHandRigidPoseRecording(folderPath);
#if MANAGER_SERVER
            EyeHitColliderTransport.BeginServer(folderPath, path => SchemeSys.Instance.RefreshSchemeDataFiles(path));
#endif
        }

        private void ResetRecordData()
        {
            m_RecordTime.text = "00:00:00";
            m_RecordedTimeSec = 0f;
        }

        /// <summary>
        /// 加载上一次保存的路径
        /// </summary>
        private void LoadLastSavedPath()
        {
            if (PlayerPrefs.HasKey(SAVED_PATH_KEY))
            {
                string lastPath = PlayerPrefs.GetString(SAVED_PATH_KEY);
                m_SavedPathText.text = lastPath;
                Log.Info("加载上次保存路径：" + lastPath);
            }
            else
            {
                m_SavedPathText.text = SAVE_PATH_PLACEHOLDER;
            }
        }

        private bool HasConfiguredSavePath()
        {
            return m_SavedPathText != null &&
                   !string.IsNullOrWhiteSpace(m_SavedPathText.text) &&
                   !m_SavedPathText.text.Trim().Equals(
                       SAVE_PATH_PLACEHOLDER,
                       StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Resolves a writable recording root. If the operator has not selected a
        /// folder, use a visible folder under Documents instead of leaving the
        /// Start Recording control disabled without feedback.
        /// </summary>
        private bool TryResolveSavePath(out string savePath)
        {
            savePath = HasConfiguredSavePath() ? m_SavedPathText.text.Trim() : string.Empty;
            if (string.IsNullOrEmpty(savePath))
            {
                string documentsPath = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (string.IsNullOrEmpty(documentsPath))
                {
                    documentsPath = Application.persistentDataPath;
                }

                savePath = Path.Combine(documentsPath, "VBSOED", "Recordings");
            }

            try
            {
                Directory.CreateDirectory(savePath);
                m_SavedPathText.text = savePath;
#if MANAGER_SERVER && UNITY_STANDALONE_WIN && !UNITY_EDITOR
                if (s_RecordingPlayerSelfTest) return true;
#endif
                PlayerPrefs.SetString(SAVED_PATH_KEY, savePath);
                PlayerPrefs.Save();
                return true;
            }
            catch (Exception exception)
            {
                Log.Error($"Unable to use recording folder '{savePath}': {exception.Message}");
                ShowRecordingStatus("Cannot use recording folder: " + exception.Message, true);
                savePath = string.Empty;
                return false;
            }
        }

#if MANAGER_SERVER
        private string ResolveCalibrationRecordingDirectory()
        {
            if (m_RecordToggle != null && m_RecordToggle.isOn)
            {
                // Use the actual folder opened by SchemeSys, never a future
                // reservation or the Browse root while Record is active.
                if (!string.IsNullOrEmpty(m_CurrentSchemeFolderPath) && Directory.Exists(m_CurrentSchemeFolderPath))
                    return m_CurrentSchemeFolderPath;
                Log.Error("Current Recording folder is unavailable; calibration was not started.");
                return null;
            }
            if (!TryResolveSavePath(out string saveRoot)) return null;
            try
            {
                // Prepare only a folder. Formal eye/pose/performance writers and
                // .vbsoedtd creation still start exclusively through SaveStart.
                return SchemeSys.Instance.PrepareCalibrationRecordingDirectory(saveRoot);
            }
            catch (Exception exception)
            {
                Log.Error($"Unable to prepare calibration recording folder: {exception.Message}");
                return null;
            }
        }
#endif

        private bool TryStartPerformanceRecording(string folderPath, string source)
        {
            if (m_PerformanceMonitor == null)
            {
                Log.Error($"Performance recording failed ({source}): monitor is unavailable.");
                return false;
            }

            if (m_PerformanceMonitor.IsRecording)
            {
                return true;
            }

            try
            {
                Directory.CreateDirectory(folderPath);
                string csvPath = Path.Combine(
                    folderPath,
                    $"NetworkPerformance_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
                bool started = m_PerformanceMonitor.StartRecording(csvPath);
                if (!started || !m_PerformanceMonitor.IsRecording)
                {
                    Log.Error($"Performance recording failed ({source}): {csvPath}");
                    return false;
                }

                Log.Info($"Performance recording started ({source}): {csvPath}");
                return true;
            }
            catch (Exception exception)
            {
                Log.Error($"Performance recording failed ({source}): {exception.Message}");
                return false;
            }
        }

        private void SchedulePerformanceRecording(string folderPath, string source)
        {
            m_PendingPerformanceFolderPath = folderPath;
            m_PerformanceRecordingPending = true;
            m_NextPerformanceRecordingRetry = 0;
            TryStartPendingPerformanceRecording(source);
        }

        private void TryStartPendingPerformanceRecording(string source)
        {
            if (!m_PerformanceRecordingPending ||
                string.IsNullOrEmpty(m_PendingPerformanceFolderPath) ||
                Time.unscaledTime < m_NextPerformanceRecordingRetry)
            {
                return;
            }
            m_NextPerformanceRecordingRetry = Time.unscaledTime + 2f;
            if (TryStartPerformanceRecording(m_PendingPerformanceFolderPath, source))
            {
                m_PerformanceRecordingPending = false;
                m_PerformanceRecordingWarning = null;
                Log.Info("Performance CSV opened immediately; cross-device delay rows remain invalid until clock synchronization is Ready.");
                if (m_FormalRecordingActive) ShowRecordingStatus("Recording to: " + m_CurrentSchemeFolderPath);
            }
            else
            {
                m_PerformanceRecordingWarning = "Experiment recording; Performance file unavailable (retrying).";
                ShowRecordingStatus(m_PerformanceRecordingWarning, true);
            }
        }

        private void ResetRecordUI()
        {
            ResetRecordData();
            CancelUnityLogArchive();
            // Keep recording available. TryResolveSavePath chooses a safe default
            // when the user starts without first browsing for a folder.
            m_RecordFunRoot.SetActive(true);
            m_RecordToggle.interactable = true;
            m_RecordToggle.SetIsOnWithoutNotify(false);
            m_FormalRecordingActive = false;
            if (m_PerformanceMonitorToggle != null) m_PerformanceMonitorToggle.interactable = true;
            ShowRecordingStatus(string.Empty);
        }

        /// <summary>
        /// 录制时间
        /// </summary>
        private float m_RecordedTimeSec = 0f;

        /// <summary>
        /// 录制时间开始计时
        /// </summary>
        private void OnRecordTimingUpdate(float realElapseSeconds)
        {
            // Formal recording follows real elapsed time, including paused/slowed simulation.
            m_RecordedTimeSec += Mathf.Max(0f, realElapseSeconds);
            // 格式化时间
            m_RecordTime.text = TimeSpan.FromSeconds(m_RecordedTimeSec).ToString(@"hh\:mm\:ss");
        }

        #endregion

        #endregion

        #region 生命周期

#if MANAGER_SERVER
        private string GetSystemEyeCalibrationBlockingReason()
        {
            if ((m_RecordToggle != null && m_RecordToggle.isOn) || m_HandStopPending ||
                (m_HandRigidPoseWriter != null && m_HandRigidPoseWriter.IsRecording) ||
                (m_QuestPoseRecorder != null && m_QuestPoseRecorder.IsRecording))
                return "请先停止正式录制并等待文件保存，再进行系统眼动校准。";
            if (EyeMotionCalibrationManager.Instance != null && EyeMotionCalibrationManager.Instance.IsRunning)
                return "头动标定正在进行，请先完成或取消该任务。";
            if (EyeTrackingValidationManager.Instance != null && EyeTrackingValidationManager.Instance.IsRunning)
                return "13点眼动评估正在进行，请先完成或取消该任务。";
            if (VisionSimulationManager.Instance != null &&
                (VisionSimulationManager.Instance.IsActive || VisionSimulationManager.Instance.IsPending))
                return "视觉模拟正在运行或等待确认，请先停止视觉模拟。";
            return null;
        }
#endif

        protected override void OnOpen(object userData)
        {
            base.OnOpen(userData);
            // Recording must remain wired even if an optional operator panel
            // cannot initialize on a different PC/runtime.
            m_CollectButton.onClick.AddListener(OnEnterCollectMode);
            m_ReturnLastButton.onClick.AddListener(OnReturnLastInSS);
            m_RecordToggle.onValueChanged.AddListener(OnStartStopRecord);
            m_SelectSavePathButton.onClick.AddListener(OnSelectSavePath);
            GameEvent.AddEventListener(IActorLogicEvent_Event.OnStopTrial, OnStopTrial);
            GameEvent.AddEventListener<string>(IActorLogicEvent_Scheme_Event.OnSchemeFolderCreated, OnSchemeFolderCreated);
            GameModule.Event.Subscribe(UpdateHMDInfoEventArgs.EventId, OnUpdateQuestPose);
            LoadLastSavedPath();
            ResetRecordUI();
            Log.Info("[ExperimentRecording] Manager recording controls are initialized.");
#if MANAGER_SERVER
            // 设置用户名
            m_UserName.text = AppData.UserName;
            InitializeOperatorPanel("motion capture", () =>
            {
                if (m_MocapAlignmentControlPanel == null)
                {
                    m_MocapAlignmentControlPanel =
                        GetComponent<ManagerMocapAlignmentControlPanel>();
                    if (m_MocapAlignmentControlPanel == null)
                    {
                        m_MocapAlignmentControlPanel = gameObject.AddComponent<
                            ManagerMocapAlignmentControlPanel>();
                    }
                }
                m_MocapAlignmentControlPanel.Open(
                    m_RecordTime != null ? m_RecordTime.font : m_UserName.font);
            });
            InitializeOperatorPanel("eye / motion calibration", () =>
            {
                if (m_EyeMotionCalibrationPanel == null)
                {
                    m_EyeMotionCalibrationPanel = GetComponent<ManagerEyeMotionCalibrationPanel>();
                    if (m_EyeMotionCalibrationPanel == null)
                        m_EyeMotionCalibrationPanel = gameObject.AddComponent<ManagerEyeMotionCalibrationPanel>();
                }
                m_EyeMotionCalibrationPanel.Open(
                    m_RecordTime != null ? m_RecordTime.font : m_UserName.font,
                    ResolveCalibrationRecordingDirectory,
                    () => m_RecordToggle != null && m_RecordToggle.isOn);
            });
            InitializeOperatorPanel("13-point eye validation", () =>
            {
                if (m_EyeTrackingValidationPanel == null)
                {
                    m_EyeTrackingValidationPanel = GetComponent<ManagerEyeTrackingValidationPanel>();
                    if (m_EyeTrackingValidationPanel == null)
                        m_EyeTrackingValidationPanel = gameObject.AddComponent<ManagerEyeTrackingValidationPanel>();
                }
                m_EyeTrackingValidationPanel.Open(
                    m_RecordTime != null ? m_RecordTime.font : m_UserName.font,
                    ResolveCalibrationRecordingDirectory,
                    () => m_RecordToggle != null && m_RecordToggle.isOn,
                    m_EyeMotionCalibrationPanel);
            });
            InitializeOperatorPanel("visual simulation", () =>
            {
                if (m_VisionSimulationPanel == null)
                {
                    m_VisionSimulationPanel = GetComponent<ManagerVisionSimulationPanel>();
                    if (m_VisionSimulationPanel == null)
                        m_VisionSimulationPanel = gameObject.AddComponent<ManagerVisionSimulationPanel>();
                }
                m_VisionSimulationPanel.Open(
                    m_RecordTime != null ? m_RecordTime.font : m_UserName.font,
                    ResolveCalibrationRecordingDirectory);
            });
            InitializeOperatorPanel("Quest system eye calibration", () =>
            {
                if (m_QuestSystemEyeCalibrationPanel == null)
                {
                    m_QuestSystemEyeCalibrationPanel = GetComponent<ManagerQuestSystemEyeCalibrationPanel>();
                    if (m_QuestSystemEyeCalibrationPanel == null)
                        m_QuestSystemEyeCalibrationPanel = gameObject.AddComponent<ManagerQuestSystemEyeCalibrationPanel>();
                }
                m_QuestSystemEyeCalibrationPanel.Open(
                    m_RecordTime != null ? m_RecordTime.font : m_UserName.font,
                    GetSystemEyeCalibrationBlockingReason, m_EyeMotionCalibrationPanel,
                    m_EyeTrackingValidationPanel, m_VisionSimulationPanel);
            });
#endif
        }

        private void InitializeOperatorPanel(string name, Action initialize)
        {
            try { initialize(); }
            catch (Exception exception)
            {
                Log.Error("[ManagerUI] " + name + " panel could not initialize: " + exception);
                ShowRecordingStatus(name + " panel unavailable; recording controls remain available. See Player.log.", true);
            }
        }

        public override void OnClose(bool isShutdown, object userData)
        {
            if (m_FormalRecordingActive)
            {
                m_RecordToggle.SetIsOnWithoutNotify(false);
                OnStartStopRecord(false);
            }
            base.OnClose(isShutdown, userData);
#if MANAGER_SERVER
            m_MocapAlignmentControlPanel?.Close();
            m_EyeMotionCalibrationPanel?.Close();
            m_EyeTrackingValidationPanel?.Close();
            m_VisionSimulationPanel?.Close();
            m_QuestSystemEyeCalibrationPanel?.Close();
            // Leaving this trial must not attach its unconsumed calibration to
            // a different participant/trial. Files already captured stay intact.
            SchemeSys.Instance.ClearPendingCalibrationDirectory();
#endif
            // 移除监听
            m_CollectButton.onClick.RemoveListener(OnEnterCollectMode);
            m_ReturnLastButton.onClick.RemoveListener(OnReturnLastInSS);
            m_RecordToggle.onValueChanged.RemoveListener(OnStartStopRecord);
            m_SelectSavePathButton.onClick.RemoveListener(OnSelectSavePath);
            GameEvent.RemoveEventListener(IActorLogicEvent_Event.OnStopTrial, OnStopTrial);
            GameEvent.RemoveEventListener<string>(IActorLogicEvent_Scheme_Event.OnSchemeFolderCreated, OnSchemeFolderCreated);
            GameModule.Event.Unsubscribe(UpdateHMDInfoEventArgs.EventId, OnUpdateQuestPose);
            StopQuestPoseRecorderAndExport();
            if (m_HandRigidPoseWriter != null &&
                m_HandRigidPoseWriter.IsRecording)
            {
                HandRigidPoseMirrorTransport.TrySendControl(
                    m_HandRigidPoseSessionId,
                    false,
                    m_RecordLeftHandPalmWrist,
                    m_RecordRightHandPalmWrist,
                    out _,
                    out _);
            }
            FinalizeHandRigidPoseRecording(false);
#if MANAGER_SERVER
            EyeHitColliderTransport.ShutdownServerRecording();
#endif
        }

        public override void OnUpdate(float elapseSeconds, float realElapseSeconds)
        {
            UpdateHandRigidPoseRecording();
#if MANAGER_SERVER
            EyeHitColliderTransport.TickServer();
#endif
            if (m_SelectSavePathButton != null)
                m_SelectSavePathButton.interactable = !m_RecordToggle.isOn &&
                    !(EyeMotionCalibrationManager.Instance != null && EyeMotionCalibrationManager.Instance.IsRunning) &&
                    !(EyeTrackingValidationManager.Instance != null && EyeTrackingValidationManager.Instance.IsRunning);

            if (m_PerformanceRecordingPending && m_RecordToggle.isOn)
            {
                TryStartPendingPerformanceRecording("retry opening session CSV");
            }

            if (m_FormalRecordingActive)
            {
                OnRecordTimingUpdate(realElapseSeconds);
            }
        }

        #endregion
    }
}
