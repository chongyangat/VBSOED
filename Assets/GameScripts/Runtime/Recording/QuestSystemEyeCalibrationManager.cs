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
        public bool IsWaitingForStart { get; private set; }
        public bool IsStartingCalibration { get; private set; }
        public bool IsWaitingForExit { get; private set; }
        public bool IsReturning { get; private set; }
        public bool ReturnFailed { get; private set; }
        public bool HasAttempt { get; private set; }
        public string Serial { get; private set; } = "";
        public string ReturnComponent { get; private set; } = "";
        private string m_DisplayMessage = "用 USB 连接 Quest Pro，并在头显中允许调试。";
        private string m_AttemptId;
        private bool m_SawSystemFailure;
        public string DisplayMessage
        {
            get => m_DisplayMessage;
            private set
            {
                if (m_DisplayMessage == value) return;
                m_DisplayMessage = value;
                if (m_Owner != null) LogCalibrationStatus(value);
            }
        }

        private void LogCalibrationStatus(string detail)
        {
            string phase = IsStarting ? "launch" : IsStartingCalibration ? "send-start" :
                IsWaitingForStart ? "await-start" : IsReturning ? "return" :
                ReturnFailed ? "verify-return" : IsWaitingForExit ? "observe" : "idle";
            Debug.Log($"[QuestSystemEyeCalibration] utc={DateTime.UtcNow:O} attempt={m_AttemptId} " +
                $"phase={phase} failureObserved={m_SawSystemFailure} doneConfirmed={m_ConfirmationConfirmed} {detail}");
        }

        private IQuestSystemEyeCalibrationAdb m_Backend;
        private CancellationTokenSource m_Cancellation;
        private object m_Owner;
        private float m_NextQuery;
        private bool m_QueryPending, m_LaunchAccepted;
        private const int MaxConfirmationAttempts = 3;
        private bool m_StartRequestPending, m_CalibrationStarted, m_ConfirmationConfirmed;
        private int m_StartRequestVersion;
        private string m_WaitForStartMessage;
        private int m_ConfirmationAttempts;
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
            m_AttemptId = Guid.NewGuid().ToString("N");
            m_SawSystemFailure = false;
            m_Backend = backend;
            m_Cancellation = new CancellationTokenSource();
            m_AbsentChecks = 0;
            m_LaunchAccepted = false;
            m_StartRequestPending = m_CalibrationStarted = m_ConfirmationConfirmed = false;
            m_ConfirmationAttempts = 0;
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
                // Opening the private Quest page and pressing its Start button are
                // intentionally separate operator actions. This prevents a newly
                // opened page from advancing before the PC operator is ready.
                QuestSystemEyeCalibrationResult result = await m_Backend.StartAsync(token);
                if (this == null || !ReferenceEquals(owner, m_Owner)) return;
                IsStarting = false;
                Serial = result.Serial ?? "";
                ReturnComponent = result.ReturnComponent ?? "";
                m_LaunchAccepted = result.Success;
                if (!result.Success)
                    DisplayMessage = result.Message;
                else
                {
                    var remote = m_Backend as IQuestSystemEyeCalibrationRemoteInputAdb;
                    if (remote != null && result.CalibrationAlreadyOpen && !result.CalibrationStartVisible)
                    {
                        IsWaitingForExit = true;
                        m_CalibrationStarted = true;
                        m_AutoStartNotice = "已接续头显中正在显示的校准流程。";
                        DisplayMessage = m_AutoStartNotice + " 完成后 PC 将自动点击 Done 并返回实验应用。";
                    }
                    else if (remote != null)
                    {
                        IsWaitingForStart = true;
                        m_WaitForStartMessage = (result.CalibrationAlreadyOpen ? "已接续当前系统眼动校准页" : "已打开系统眼动校准") +
                            "，请在 PC 界面点击“Start 校准”后才开始。";
                        DisplayMessage = m_WaitForStartMessage;
                    }
                    else
                    {
                        IsWaitingForExit = true;
                        DisplayMessage = "已打开系统眼动校准。请按头显提示完成并退出，随后将自动返回刚才的实验应用。";
                    }
                }
                // A timed-out launch can still have reached Android. Keep the guard
                // until the selected device confirms that the activity is absent.
                if (Serial.Length == 0 || (!result.Success && ReturnComponent.Length == 0))
                {
                    Release(owner);
                    return;
                }
                if (!IsWaitingForStart)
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

        public void StartCalibration()
        {
#if MANAGER_SERVER
            if (!IsWaitingForStart || IsStartingCalibration || m_StartRequestPending || m_Owner == null)
                return;
            var remote = m_Backend as IQuestSystemEyeCalibrationRemoteInputAdb;
            if (remote == null)
            {
                IsWaitingForStart = false;
                IsWaitingForExit = true;
                DisplayMessage = "当前校准后端不支持 PC 远程 Start，请按头显提示操作。";
                m_NextQuery = Time.unscaledTime + 2f;
                return;
            }
            IsStartingCalibration = m_StartRequestPending = true;
            m_StartRequestVersion++;
            m_AbsentChecks = 0;
            DisplayMessage = "正在向 Quest 校准页发送 Start…";
            StartCalibrationAsync(remote, m_Owner, m_Cancellation.Token);
#endif
        }

        private async void StartCalibrationAsync(IQuestSystemEyeCalibrationRemoteInputAdb remote,
            object owner, CancellationToken token)
        {
            try
            {
                QuestSystemEyeCalibrationResult result = await remote.SendStartAsync(Serial, token);
                if (this == null || !ReferenceEquals(owner, m_Owner)) return;
                IsStartingCalibration = false;
                m_StartRequestPending = false;
                if (!result.Success)
                {
                    m_WaitForStartMessage = string.IsNullOrEmpty(result.AutoStartMessage) ? result.Message : result.AutoStartMessage;
                    DisplayMessage = m_WaitForStartMessage;
                    return;
                }
                IsWaitingForStart = false;
                IsWaitingForExit = true;
                m_CalibrationStarted = true;
                m_AutoStartNotice = result.AutoStartConfirmed
                    ? "已向校准页的 VR 显示屏发送 Start，并观察到 Start 卡片已前进。"
                    : "已向校准页发送 Start。";
                DisplayMessage = m_AutoStartNotice + " 请按头显提示完成校准，完成后 PC 将自动确认并返回实验应用。";
                m_NextQuery = Time.unscaledTime + 2f;
            }
            catch (OperationCanceledException) { }
            catch (Exception exception)
            {
                if (this != null && ReferenceEquals(owner, m_Owner))
                {
                    IsStartingCalibration = false;
                    m_StartRequestPending = false;
                    m_WaitForStartMessage = "发送校准 Start 失败：" + exception.Message;
                    DisplayMessage = m_WaitForStartMessage;
                }
            }
        }

        private void Update()
        {
#if MANAGER_SERVER
            if (m_QueryPending || m_StartRequestPending || Time.unscaledTime < m_NextQuery) return;
            if (ReturnFailed && m_Backend is IQuestSystemEyeCalibrationReturnProbe probe)
            {
                ObserveManualReturnAsync(probe, m_Owner, m_Cancellation.Token);
                return;
            }
            if (!IsWaitingForStart && !IsWaitingForExit) return;
            m_NextQuery = Time.unscaledTime + 2f;
            QueryAsync(m_Owner, m_Cancellation.Token);
#endif
        }

        public void CheckAgain()
        {
            if (ReturnFailed && m_Owner != null)
            {
                // Recheck calibration visibility before every explicit retry.
                ReturnFailed = false;
                IsWaitingForExit = true;
                m_AbsentChecks = 0;
                DisplayMessage = "正在重新检查头显，准备返回实验应用…";
            }
            RefreshHeadsetState();
        }

        // Starting Record can request a fresh observation, but is never
        // permission to send Start, retry an Android launch, or start recording later.
        public void RefreshHeadsetState()
        {
            // Leave the interval between two negative readings intact.
            if (ReturnFailed || m_AbsentChecks == 0) m_NextQuery = 0f;
        }

        private async void ObserveManualReturnAsync(IQuestSystemEyeCalibrationReturnProbe probe,
            object owner, CancellationToken token)
        {
            m_QueryPending = true;
            try
            {
                var result = await probe.ProbeExperimentReturnAsync(Serial, ReturnComponent, token);
                if (this == null || !ReferenceEquals(owner, m_Owner) || !ReturnFailed) return;
                if (result.Success) CompleteReturn(owner, result);
                else DisplayMessage = "尚未返回实验应用：" + result.Message + " 可点击“重试返回”。";
            }
            catch (OperationCanceledException) { }
            catch (Exception exception)
            {
                if (this != null && ReferenceEquals(owner, m_Owner) && ReturnFailed)
                    DisplayMessage = "校准返回状态待确认：" + exception.Message;
            }
            finally
            {
                if (this != null && ReferenceEquals(owner, m_Owner))
                {
                    m_QueryPending = false;
                    if (ReturnFailed) m_NextQuery = Time.unscaledTime + 5f;
                }
            }
        }

        private async void QueryAsync(object owner, CancellationToken token)
        {
            m_QueryPending = true;
            int startVersion = m_StartRequestVersion;
            try
            {
                QuestSystemEyeCalibrationVisibilityResult result = await m_Backend.QueryVisibilityAsync(Serial, token);
                if (this == null || !ReferenceEquals(owner, m_Owner) || startVersion != m_StartRequestVersion) return;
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
                    if (IsWaitingForStart)
                    {
                        DisplayMessage = m_WaitForStartMessage;
                        return;
                    }
                    var remote = m_Backend as IQuestSystemEyeCalibrationRemoteInputAdb;
                    if (m_CalibrationStarted && !m_ConfirmationConfirmed &&
                        m_ConfirmationAttempts < MaxConfirmationAttempts && remote != null)
                    {
                        QuestSystemEyeCalibrationResult confirmation = await remote.TryConfirmAsync(Serial, token);
                        if (this == null || !ReferenceEquals(owner, m_Owner)) return;
                        if (confirmation.CalibrationFailureDetected)
                        {
                            m_SawSystemFailure = true;
                            DisplayMessage = confirmation.ConfirmationMessage;
                            return;
                        }
                        if (confirmation.ConfirmationUiDetected)
                        {
                            // A transient ADB/UIAutomator failure should not leave
                            // the participant stuck with a Done button forever.
                            // Retry the same uniquely identified control a few times,
                            // while still bounding input injection on the Quest page.
                            m_ConfirmationAttempts++;
                            if (confirmation.ConfirmationConfirmed)
                            {
                                m_ConfirmationConfirmed = true;
                                m_AutoStartNotice = "已自动点击校准完成确认，正在等待 Quest 返回实验应用。";
                                DisplayMessage = m_AutoStartNotice;
                            }
                            else
                            {
                                DisplayMessage = "已识别校准完成确认按钮，但自动点击未确认成功（" +
                                    m_ConfirmationAttempts + "/" + MaxConfirmationAttempts + "）：" +
                                    (string.IsNullOrEmpty(confirmation.ConfirmationMessage) ? "请保持头显连接。" : confirmation.ConfirmationMessage);
                                m_NextQuery = Time.unscaledTime + 2f;
                            }
                            return;
                        }
                    }
                    if (m_ConfirmationConfirmed)
                    {
                        DisplayMessage = "已确认校准完成，正在等待 Quest 返回实验应用。";
                        return;
                    }
                    if (m_SawSystemFailure)
                    {
                        DisplayMessage = "本次已观察到系统校准失败，等待在头显中重试或退出。";
                        return;
                    }
                    DisplayMessage = (string.IsNullOrEmpty(m_AutoStartNotice) ? "" : m_AutoStartNotice + " ") +
                        "请在头显内完成系统校准；完成确认后将自动返回实验应用。校准结果以头显提示为准。";
                    return;
                }
                // Require two separate observations; a transitional frame must not
                // unlock Recording before the calibration panel appears.
                if (++m_AbsentChecks < 2)
                {
                    m_NextQuery = Time.unscaledTime + 2f;
                    return;
                }
                if (ReturnComponent.Length == 0)
                {
                    DisplayMessage = "校准界面已退出，但未记录返回目标。请手动回到 Quest 实验应用。";
                    Release(owner);
                    return;
                }
                bool leftBeforeStart = IsWaitingForStart;
                IsWaitingForStart = IsWaitingForExit = false;
                IsReturning = true;
                DisplayMessage = "系统校准界面已退出，正在返回原实验应用…";
                QuestSystemEyeCalibrationResult restored;
                if (leftBeforeStart)
                {
                    // The operator did not send Start. A manual exit must not
                    // pull another foreground app away. Verify or offer an explicit retry.
                    var probe = m_Backend as IQuestSystemEyeCalibrationReturnProbe;
                    if (probe == null)
                    {
                        IsReturning = false;
                        ReturnFailed = true;
                        DisplayMessage = "校准页面已退出。请点击“重试返回”以确认实验应用已恢复。";
                        return;
                    }
                    restored = await probe.ProbeExperimentReturnAsync(Serial, ReturnComponent, token);
                }
                else restored = await m_Backend.RestoreExperimentAsync(Serial, ReturnComponent, token);
                if (this == null || !ReferenceEquals(owner, m_Owner)) return;
                IsReturning = false;
                if (!restored.Success)
                {
                    ReturnFailed = true;
                    m_NextQuery = Time.unscaledTime + 5f;
                    DisplayMessage = "尚未返回实验应用：" + restored.Message + " 处理后点击“重试返回”。";
                    return;
                }
                CompleteReturn(owner, restored);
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

        private void CompleteReturn(object owner, QuestSystemEyeCalibrationResult restored)
        {
            string message = string.IsNullOrEmpty(restored.Message) ? "已返回校准前的实验应用。" : restored.Message;
            DisplayMessage = message + (m_SawSystemFailure && !m_ConfirmationConfirmed
                ? " 本次已观察到 Quest 报告校准失败，尚未确认后续校准成功。"
                : m_LaunchAccepted
                ? " 待采集连接恢复后继续实验；校准结果以头显提示为准。"
                : " 本轮校准启动未确认成功，请检查头显后重试。");
            Release(owner);
        }

        private void Release(object owner)
        {
            if (!ReferenceEquals(owner, m_Owner)) return;
            LogCalibrationStatus("release");
            QuestSystemEyeCalibrationGate.Release(owner);
            m_Owner = null;
            IsStarting = IsWaitingForStart = IsStartingCalibration = IsWaitingForExit = IsReturning = ReturnFailed = false;
            m_QueryPending = false;
            m_StartRequestPending = m_CalibrationStarted = m_ConfirmationConfirmed = false;
            m_ConfirmationAttempts = 0;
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
