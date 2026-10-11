using System;
using System.IO;
using System.Threading;
using UnityEngine;

namespace GameMain
{
    /// <summary>Owns only the PC ADB request and its wait state. Never controls experiment data or Quest tracking.</summary>
    public sealed class QuestSystemEyeCalibrationManager : MonoBehaviour
    {
        public static QuestSystemEyeCalibrationManager Instance { get; private set; }
        public bool IsStarting { get; private set; }
        public bool IsWaitingForExit { get; private set; }
        public bool IsReturning { get; private set; }
        public bool ReturnFailed { get; private set; }
        public bool HasAttempt { get; private set; }
        public string Serial { get; private set; } = "";
        public string ReturnComponent { get; private set; } = "";
        public string DisplayMessage { get; private set; } = "用 USB 连接 Quest Pro，并在头显中允许调试。";

        private IQuestSystemEyeCalibrationAdb m_Backend;
        private CancellationTokenSource m_Cancellation;
        private object m_Owner;
        private float m_NextQuery;
        private bool m_QueryPending, m_LaunchAccepted;
        private int m_AbsentChecks;
        private string m_AutoStartNotice;

        public static QuestSystemEyeCalibrationManager EnsureInstance()
        {
            if (Instance == null)
            {
                var host = new GameObject("[PC] System Eye Calibration");
                DontDestroyOnLoad(host);
                host.AddComponent<QuestSystemEyeCalibrationManager>();
            }
            return Instance;
        }

        private void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
        }

        public bool Begin(Func<string> getBlockingReason)
        {
#if MANAGER_SERVER && (UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN)
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            var backend = new QuestSystemEyeCalibrationAdb(new[] { root, Application.dataPath,
                Application.streamingAssetsPath }, Environment.GetEnvironmentVariable("MOSAIC_ADB_PATH"));
            return Begin(backend, getBlockingReason);
#else
            DisplayMessage = "系统眼动校准入口仅在 Windows PC 采集端可用。";
            return false;
#endif
        }

        // Injection permits native UI/lifecycle verification without operating a participant's headset.
        public bool Begin(IQuestSystemEyeCalibrationAdb backend, Func<string> getBlockingReason)
        {
#if MANAGER_SERVER
            if (IsStarting || IsWaitingForExit || QuestSystemEyeCalibrationGate.IsBusy) return false;
            string reason = getBlockingReason != null ? getBlockingReason() : null;
            HasAttempt = true;
            if (!string.IsNullOrEmpty(reason)) { DisplayMessage = reason; return false; }
            if (backend == null) { DisplayMessage = "校准启动服务不可用。"; return false; }
            object owner = new object();
            if (!QuestSystemEyeCalibrationGate.TryAcquire(owner)) return false;
            m_Owner = owner;
            m_Backend = backend;
            m_Cancellation = new CancellationTokenSource();
            m_AbsentChecks = 0;
            m_LaunchAccepted = false;
            m_AutoStartNotice = null;
            Serial = "";
            ReturnComponent = "";
            IsReturning = ReturnFailed = false;
            IsStarting = true;
            DisplayMessage = "正在记录 Quest 实验应用并打开系统眼动校准…";
            LaunchAsync(owner, m_Cancellation.Token);
            return true;
#else
            return false;
#endif
        }

        private async void LaunchAsync(object owner, CancellationToken token)
        {
            try
            {
                // PC users may not be comfortable operating the headset. Ask the new
                // ADB bridge to send one guarded Start keyevent after the page opens.
                // Older injected backends keep the legacy manual flow.
                var autoStartBackend = m_Backend as IQuestSystemEyeCalibrationAutoStartAdb;
                QuestSystemEyeCalibrationResult result = autoStartBackend != null
                    ? await autoStartBackend.StartAsync(token, true)
                    : await m_Backend.StartAsync(token);
                if (this == null || !ReferenceEquals(owner, m_Owner)) return;
                IsStarting = false;
                Serial = result.Serial ?? "";
                ReturnComponent = result.ReturnComponent ?? "";
                m_LaunchAccepted = result.Success;
                if (!result.Success)
                    DisplayMessage = result.Message;
                else if (!result.AutoStartRequested)
                    DisplayMessage = "已打开系统眼动校准。请按头显提示完成并退出，随后将自动返回刚才的实验应用。";
                else if (result.AutoStartCommandSucceeded)
                {
                    m_AutoStartNotice = result.AutoStartConfirmed
                        ? "已向校准页的 VR 显示屏发送 Start 操作，并观察到 Start 卡片已前进。"
                        : "已向校准页的 VR 显示屏发送一次 Start 操作（尚未确认页面已接受）。";
                    DisplayMessage = m_AutoStartNotice + " 请按头显提示完成并退出，随后将自动返回刚才的实验应用。";
                }
                else
                {
                    m_AutoStartNotice = "自动 Start 未成功：" +
                        (string.IsNullOrEmpty(result.AutoStartMessage) ? result.Message : result.AutoStartMessage) +
                        " 请在头显中手动点击 Start。";
                    DisplayMessage = "已打开系统眼动校准。" + m_AutoStartNotice;
                }
                // A timed-out launch can still have reached Android. Keep the guard
                // until the selected device confirms that the activity is absent.
                if (Serial.Length == 0 || (!result.Success && ReturnComponent.Length == 0))
                {
                    Release(owner);
                    return;
                }
                IsWaitingForExit = true;
                m_NextQuery = Time.unscaledTime + 2f;
            }
            catch (OperationCanceledException)
            {
                if (this != null && ReferenceEquals(owner, m_Owner)) Release(owner);
            }
            catch (Exception exception)
            {
                if (this == null || !ReferenceEquals(owner, m_Owner)) return;
                DisplayMessage = "无法启动系统校准：" + exception.Message;
                Release(owner);
            }
        }

        private void Update()
        {
#if MANAGER_SERVER
            if (!IsWaitingForExit || m_QueryPending || Time.unscaledTime < m_NextQuery) return;
            m_NextQuery = Time.unscaledTime + 2f;
            QueryAsync(m_Owner, m_Cancellation.Token);
#endif
        }

        public void CheckAgain()
        {
            if (ReturnFailed && !m_QueryPending && m_Owner != null)
            {
                // Recheck calibration visibility before every explicit retry.
                ReturnFailed = false;
                IsWaitingForExit = true;
                m_AbsentChecks = 0;
                DisplayMessage = "正在重新检查头显，准备返回实验应用…";
            }
            m_NextQuery = 0f;
        }

        private async void QueryAsync(object owner, CancellationToken token)
        {
            m_QueryPending = true;
            try
            {
                QuestSystemEyeCalibrationVisibilityResult result = await m_Backend.QueryVisibilityAsync(Serial, token);
                if (this == null || !ReferenceEquals(owner, m_Owner)) return;
                if (!result.Success)
                {
                    m_AbsentChecks = 0;
                    DisplayMessage = "校准状态待确认：" + result.Message + " 请保持头显连接，结束后退出校准界面。";
                    m_NextQuery = Time.unscaledTime + 5f;
                    return;
                }
                if (result.IsVisible)
                {
                    m_AbsentChecks = 0;
                    DisplayMessage = (string.IsNullOrEmpty(m_AutoStartNotice) ? "" : m_AutoStartNotice + " ") +
                        "请在头显内完成并退出系统校准，随后自动返回实验应用；校准结果以头显提示为准。";
                    return;
                }
                // Require two separate observations; a transitional frame must not
                // unlock Recording before the calibration panel appears.
                if (++m_AbsentChecks < 2) return;
                if (ReturnComponent.Length == 0)
                {
                    DisplayMessage = "校准界面已退出，但未记录返回目标。请手动回到 Quest 实验应用。";
                    Release(owner);
                    return;
                }
                IsWaitingForExit = false;
                IsReturning = true;
                DisplayMessage = "系统校准界面已退出，正在返回原实验应用…";
                QuestSystemEyeCalibrationResult restored = await m_Backend.RestoreExperimentAsync(Serial, ReturnComponent, token);
                if (this == null || !ReferenceEquals(owner, m_Owner)) return;
                IsReturning = false;
                if (!restored.Success)
                {
                    ReturnFailed = true;
                    DisplayMessage = "尚未返回实验应用：" + restored.Message + " 处理后点击“重试返回”。";
                    return;
                }
                DisplayMessage = string.IsNullOrEmpty(restored.Message)
                    ? "已返回校准前的实验应用。" : restored.Message;
                DisplayMessage += m_LaunchAccepted
                    ? " 待采集连接恢复后继续实验；校准结果以头显提示为准。"
                    : " 本轮校准启动未确认成功，请检查头显后重试。";
                Release(owner);
            }
            catch (OperationCanceledException) { }
            catch (Exception exception)
            {
                if (this != null && ReferenceEquals(owner, m_Owner))
                {
                    m_AbsentChecks = 0;
                    if (IsReturning)
                    {
                        IsReturning = false;
                        ReturnFailed = true;
                        DisplayMessage = "返回实验应用失败：" + exception.Message + " 请点击“重试返回”。";
                    }
                    else DisplayMessage = "校准状态待确认：" + exception.Message;
                    m_NextQuery = Time.unscaledTime + 5f;
                }
            }
            finally
            {
                if (this != null && (ReferenceEquals(owner, m_Owner) || m_Owner == null)) m_QueryPending = false;
            }
        }

        private void Release(object owner)
        {
            if (!ReferenceEquals(owner, m_Owner)) return;
            QuestSystemEyeCalibrationGate.Release(owner);
            m_Owner = null;
            IsStarting = IsWaitingForExit = IsReturning = ReturnFailed = false;
            m_Cancellation?.Dispose();
            m_Cancellation = null;
        }

        private void Shutdown()
        {
            m_Cancellation?.Cancel();
            if (m_Owner != null) Release(m_Owner);
        }

        private void OnApplicationQuit() { Shutdown(); }
        private void OnDestroy()
        {
            Shutdown();
            if (Instance == this) Instance = null;
        }
    }
}
