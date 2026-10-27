using System;
using GameLogic;
using Mirror;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.XR;

namespace GameMain
{
    /// <summary>Quest-local rendering controlled by an acknowledged PC session. Raw eye data remains read-only.</summary>
    public sealed class QuestVisionSimulation : MonoBehaviour
    {
        public static QuestVisionSimulation Instance { get; private set; }
        public static bool IsEnabled => Instance != null && Instance.m_Enabled;
        private NetworkConnectionToServer m_Connection;
        private VisionSimulationProfile m_Profile;
        private readonly VisionSimulationBudgetGuard m_Budget = new VisionSimulationBudgetGuard();
        private readonly FrameTiming[] m_Timings = new FrameTiming[1];
        private OVRCameraRig m_Rig;
        private GazeDataSender m_Source;
        private OVRDisplay m_Display;
        private uint m_Session, m_Revision;
        private bool m_Enabled, m_Focused = true, m_CalibrationSuspended;
        private string m_Hash = "", m_Reason = "视觉模拟已关闭。";
        private double m_LastHeartbeat, m_LastStatus, m_WindowAt, m_EnabledAt;
        private int m_WindowFrames;
        private float m_Fps, m_CpuMs, m_GpuMs;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
#if !MANAGER_SERVER
            if (Instance != null) return;
            var host = new GameObject("[Quest] Vision Simulation");
            DontDestroyOnLoad(host); host.AddComponent<QuestVisionSimulation>();
#endif
        }

        private void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
        }

        public static void RegisterNetworkHandler()
        {
#if !MANAGER_SERVER
            Bootstrap();
            if (Instance == null || !Instance.isActiveAndEnabled) return;
            Instance.RefreshConnection();
            NetworkClient.ReplaceHandler<VisionSimulationControl>(Instance.OnControl);
#endif
        }

        private void OnEnable()
        {
#if !MANAGER_SERVER
            if (Instance != this) return;
            NetworkClient.ReplaceHandler<VisionSimulationControl>(OnControl);
            GazeDataSender.ScientificSampleCaptured += OnEyeSample;
            SceneManager.activeSceneChanged += OnSceneChanged;
            QuestEyeTrackingValidation.RunningChanged += OnValidationChanged;
#endif
        }

        private void Update()
        {
#if !MANAGER_SERVER
            RefreshConnection();
            var connection = m_Connection;
            if (!m_Enabled) return;
            double now = Time.realtimeSinceStartupAsDouble;
            if (!NetworkClient.isConnected || !NetworkClient.ready || connection == null)
            { Disable("Quest连接未就绪，视觉模拟已关闭。", false); return; }
            if (now - m_LastHeartbeat > VisionSimulationProtocol.HeartbeatTimeoutSeconds)
            { Disable("PC控制心跳超时，视觉模拟已关闭。", true); return; }
            if (m_Rig == null || m_Source == null || !m_Source.isActiveAndEnabled || !m_Rig.isActiveAndEnabled)
            { Disable("眼动源或Quest相机已改变，请重新应用视觉配置。", true); return; }
            bool calibration = QuestEyeTrackingValidation.IsRunning || QuestEyeMotionCalibration.IsRunning;
            if (calibration != m_CalibrationSuspended)
            {
                m_CalibrationSuspended = calibration;
                // Discard calibration timing; resume the fixed effect immediately, with no baseline veto.
                if (!calibration) RestartPerformanceMonitoring(now);
                m_LastStatus = -1;
            }
            VisionSimulationRenderState.Suspended = calibration || !m_Focused;
            if (m_Focused && !calibration)
            {
                m_WindowFrames++;
                if (now - m_WindowAt >= .5)
                {
                    double duration = now - m_WindowAt;
                    m_Fps = (float)(m_WindowFrames / duration);
                    ReadFrameTiming();
                    m_Budget.Observe(duration, m_WindowFrames, m_GpuMs, true);
                    VisionSimulationRenderState.EffectiveQuality = m_Budget.EffectiveQuality;
                    ResetWindow(now);
                }
            }
            else ResetWindow(now);
            if (now - m_LastStatus >= VisionSimulationProtocol.StatusIntervalSeconds) PublishStatus();
#endif
        }

        private void RefreshConnection()
        {
            var connection = NetworkClient.connection;
            if (ReferenceEquals(connection, m_Connection)) return;
            Disable("Quest连接已改变，视觉模拟已关闭。", false);
            m_Connection = connection;
            // A new network connection starts a fresh authority epoch.
            m_Session = m_Revision = 0;
#if !MANAGER_SERVER
            // Mirror Shutdown clears all handlers while this controller survives in DontDestroyOnLoad.
            NetworkClient.ReplaceHandler<VisionSimulationControl>(OnControl);
#endif
        }

        private void OnControl(VisionSimulationControl control)
        {
            // Mirror may deliver the first Apply before this MonoBehaviour's first Update.
            RefreshConnection();
            if (control.Session == 0 || control.Revision == 0) return;
            if (control.Version != VisionSimulationProtocol.Version)
            { Reject(control, "视觉模拟协议版本不同，请更新PC与Quest程序。"); return; }
            if (!Enum.IsDefined(typeof(VisionSimulationCommand), control.Command))
            { Reject(control, "未知视觉控制命令。"); return; }
            if (control.Command == VisionSimulationCommand.Query) { ReplyToQuery(control); return; }
            if (control.Command == VisionSimulationCommand.Heartbeat)
            {
                if (control.Session == m_Session && control.Revision == m_Revision)
                    m_LastHeartbeat = Time.realtimeSinceStartupAsDouble;
                return;
            }
            if (control.Command == VisionSimulationCommand.Stop)
            {
                if (control.Session != m_Session || control.Revision < m_Revision)
                { Reject(control, "忽略不属于当前视觉会话的停止请求。"); return; }
                m_Revision = control.Revision;
                Disable("PC已关闭视觉模拟。", true); return;
            }
            if (m_Enabled && control.Session != m_Session)
            { Reject(control, "另一个视觉模拟会话仍在运行。"); return; }
            if (control.Session == m_Session && control.Revision <= m_Revision)
            {
                if (control.Revision == m_Revision) PublishStatus();
                else Reject(control, "忽略过期的视觉配置版本。");
                return;
            }
            if (!VisionSimulationProtocol.TryParse(control.ProfileJson, out var profile, out string reason))
            { Reject(control, reason); return; }
            if (!NetworkClient.ready) { Reject(control, "Quest尚未就绪。"); return; }
            if (profile.HasEffect && XRSettings.stereoRenderingMode != XRSettings.StereoRenderingMode.MultiPass)
            {
                Reject(control, "当前 Quest 程序使用 " + XRSettings.stereoRenderingMode
                    + "，视觉模拟需要 MultiPass；请安装已修复的 Quest APK。当前未启用效果。");
                return;
            }
            GazeDataSender source = null;
            OVRCameraRig rig = null;
            if (profile.HasEffect && !TryFindSource(out source, out rig, out reason))
            { Reject(control, reason); return; }
            try
            {
                DetachDisplay();
                m_Profile = VisionSimulationProtocol.Clone(profile);
                m_Session = control.Session; m_Revision = control.Revision;
                m_Hash = VisionSimulationProtocol.Hash(m_Profile);
                m_Enabled = profile.HasEffect;
                m_Source = source; m_Rig = rig;
                m_LastHeartbeat = m_EnabledAt = Time.realtimeSinceStartupAsDouble;
                ResetWindow(m_EnabledAt); m_Fps = m_CpuMs = m_GpuMs = 0;
                VisionSimulationRenderState.Clear();
                if (m_Enabled)
                {
                    m_Budget.Begin(profile.Quality);
                    m_CalibrationSuspended = QuestEyeTrackingValidation.IsRunning || QuestEyeMotionCalibration.IsRunning;
                    VisionSimulationRenderState.Apply(m_Profile, m_Revision);
                    VisionSimulationRenderState.SetRig(m_Rig);
                    VisionSimulationRenderState.EffectiveQuality = profile.Quality;
                    VisionSimulationRenderState.Suspended = m_CalibrationSuspended || !m_Focused;
                    m_Display = OVRManager.display;
                    if (m_Display != null) m_Display.RecenteredPose += OnRecentered;
                    m_Reason = "Quest已接受手动持续叠加配置；不等待性能基线，性能不足仅告警。";
                }
                else m_Reason = "正常视野：视觉模拟已关闭。";
                PublishStatus();
            }
            catch (Exception e) { Disable("视觉配置应用失败：" + e.Message, false); Reject(control, m_Reason); }
        }

        private static bool TryFindSource(out GazeDataSender source, out OVRCameraRig rig, out string reason)
        {
            source = null; rig = null; reason = null;
            foreach (var candidate in FindObjectsOfType<GazeDataSender>())
            {
                if (!candidate.isActiveAndEnabled || candidate.ScientificRig == null || !candidate.ScientificRig.isActiveAndEnabled) continue;
                if (source != null) { reason = "场景中有多个科学眼动源，未启动视觉模拟。"; return false; }
                source = candidate; rig = candidate.ScientificRig;
            }
            if (source == null) { reason = "请先进入实验场景，当前没有Quest科学眼动源。"; return false; }
            return true;
        }

        private void OnEyeSample(GazeDataSender source, EyeGeometrySample sample, OVRCameraRig rig)
        {
            if (!m_Enabled || source != m_Source || rig != m_Rig) return;
            VisionSimulationRenderState.SetGaze(sample);
        }

        private void ReadFrameTiming()
        {
            // Missing GPU timings stay unavailable (0); the UI must not display them as measured zero cost.
            m_CpuMs = m_GpuMs = 0;
            try
            {
                FrameTimingManager.CaptureFrameTimings();
                if (FrameTimingManager.GetLatestTimings(1, m_Timings) > 0)
                {
                    double cpu = m_Timings[0].cpuFrameTime, gpu = m_Timings[0].gpuFrameTime;
                    if (cpu > 0 && cpu < 1000) m_CpuMs = (float)cpu;
                    if (gpu > 0 && gpu < 1000) m_GpuMs = (float)gpu;
                }
            }
            catch (Exception) { /* Some runtimes lack frame timing. FPS monitoring still reports warnings. */ }
        }

        private VisionSimulationStatus Status()
        {
            bool recent = VisionSimulationRenderState.LastRenderedFrame >= Time.frameCount - 2;
            bool suspended = m_Enabled && (m_CalibrationSuspended || !m_Focused);
            string reason = m_Reason;
            if (m_Enabled)
            {
                if (m_CalibrationSuspended) reason = "校准/13点评估期间暂停视觉模拟；结束后恢复手动持续叠加，不等待性能基线。";
                else if (!m_Focused) reason = "Quest失焦，视觉模拟暂挂。";
                else if (!recent && Time.realtimeSinceStartupAsDouble - m_EnabledAt > 2)
                    reason = m_Budget.Reason + " 效果未渲染：" + VisionSimulationRenderState.Diagnostic;
                else reason = m_Budget.Reason + " " + VisionSimulationRenderState.Diagnostic;
            }
            return new VisionSimulationStatus { Version = VisionSimulationProtocol.Version,
                Session = m_Session, Revision = m_Revision, Accepted = true,
                Enabled = m_Enabled, Rendering = m_Enabled && !suspended && recent,
                LeftRendering = m_Enabled && !suspended && VisionSimulationRenderState.LeftLastRenderedFrame >= Time.frameCount - 2,
                RightRendering = m_Enabled && !suspended && VisionSimulationRenderState.RightLastRenderedFrame >= Time.frameCount - 2,
                LeftReason = VisionSimulationRenderState.LeftDiagnostic,
                RightReason = VisionSimulationRenderState.RightDiagnostic,
                // Retained for wire compatibility. v2 never suspends for performance.
                Suspended = suspended, BudgetSuspended = false,
                EffectiveQuality = m_Budget.EffectiveQuality, Reason = reason, ProfileHash = m_Hash,
                Fps = m_Fps, CpuFrameMs = m_CpuMs, GpuFrameMs = m_GpuMs,
                RenderPassCount = VisionSimulationRenderState.EstimatedPassCount,
                RenderWidth = VisionSimulationRenderState.ViewportWidth, RenderHeight = VisionSimulationRenderState.ViewportHeight,
                LastRenderedFrame = VisionSimulationRenderState.LastRenderedFrame,
                QuestUnixMs = UDPClockSync.GetLocalUnixTimeMsD(), SdkTime = VisionSimulationRenderState.AppliedSdkTime,
                GazeSequence = VisionSimulationRenderState.AppliedGazeSequence };
        }

        private void PublishStatus()
        {
            m_LastStatus = Time.realtimeSinceStartupAsDouble;
            // Initial room loading is not a visual-simulation session. Do not send unsolicited
            // status before the PC has ever applied a configuration (including explicit Normal).
            if (m_Session == 0 || m_Revision == 0 || !CanSendStatus()) return;
            try { NetworkClient.Send(Status(), Channels.Reliable); }
            catch (Exception e) { Debug.LogWarning("[VisionSimulation] Status failed: " + e.Message); }
        }

        private bool CanSendStatus()
        {
            return NetworkClient.isConnected && m_Connection != null &&
                ReferenceEquals(m_Connection, NetworkClient.connection);
        }

        private void ReplyToQuery(VisionSimulationControl control)
        {
            if (!CanSendStatus()) return;
            // An explicit query may inspect Off before Apply without creating an authority epoch.
            var status = Status(); status.Session = control.Session; status.Revision = control.Revision;
            try { NetworkClient.Send(status, Channels.Reliable); }
            catch (Exception e) { Debug.LogWarning("[VisionSimulation] Query failed: " + e.Message); }
        }

        private void Reject(VisionSimulationControl control, string reason)
        {
            if (!CanSendStatus()) return;
            var status = Status(); status.Session = control.Session; status.Revision = control.Revision;
            status.Accepted = false; status.Reason = reason;
            try { NetworkClient.Send(status, Channels.Reliable); }
            catch (Exception e) { Debug.LogWarning("[VisionSimulation] Rejection failed: " + e.Message); }
        }

        private void Disable(string reason, bool notify)
        {
            m_Enabled = false; m_Reason = reason; m_Source = null; m_Rig = null;
            m_Budget.Stop(reason); DetachDisplay(); VisionSimulationRenderState.Clear();
            if (notify) PublishStatus();
        }

        private void ResetWindow(double now) { m_WindowAt = now; m_WindowFrames = 0; }
        private void RestartPerformanceMonitoring(double now)
        {
            m_Budget.Begin(m_Profile.Quality);
            m_Fps = m_CpuMs = m_GpuMs = 0;
            ResetWindow(now);
        }
        private void DetachDisplay()
        { if (m_Display != null) m_Display.RecenteredPose -= OnRecentered; m_Display = null; }
        private void OnRecentered() => Disable("Quest原点已重置，请重新应用视觉配置。", true);
        private void OnSceneChanged(Scene oldScene, Scene newScene) => Disable("场景已切换，视觉模拟已关闭。", true);
        private void OnValidationChanged(bool running)
        { if (running && m_Enabled) { m_CalibrationSuspended = true; VisionSimulationRenderState.Suspended = true; } }
        private void OnApplicationFocus(bool focus)
        {
            m_Focused = focus;
            if (!m_Enabled) return;
            VisionSimulationRenderState.Suspended = !focus || m_CalibrationSuspended;
            if (focus) RestartPerformanceMonitoring(Time.realtimeSinceStartupAsDouble);
        }
        private void OnApplicationPause(bool paused)
        { if (paused && m_Enabled) Disable("Quest应用已暂停，视觉模拟已关闭。", true); }
        private void OnDisable()
        {
            if (Instance != this) return;
            Disable("视觉模块已停用。", true);
#if !MANAGER_SERVER
            NetworkClient.UnregisterHandler<VisionSimulationControl>();
            m_Connection = null;
#endif
            GazeDataSender.ScientificSampleCaptured -= OnEyeSample;
            SceneManager.activeSceneChanged -= OnSceneChanged;
            QuestEyeTrackingValidation.RunningChanged -= OnValidationChanged;
        }
        private void OnDestroy() { if (Instance == this) Instance = null; }
    }
}
