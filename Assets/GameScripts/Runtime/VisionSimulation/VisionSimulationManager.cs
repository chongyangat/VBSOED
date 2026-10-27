using System;
using System.IO;
using System.Text;
using Mirror;
using UnityEngine;

namespace GameMain
{
    /// <summary>PC-only, explicit-apply control. Owns its log and never starts/stops formal Record.</summary>
    public sealed class VisionSimulationManager : MonoBehaviour
    {
        public static VisionSimulationManager Instance { get; private set; }
        public bool IsActive { get; private set; }
        public bool IsPending { get; private set; }
        public bool HasStatus { get; private set; }
        public VisionSimulationStatus Status { get; private set; }
        public string DisplayMessage { get; private set; } = "视觉模拟已关闭；修改参数后点击应用。";
        public string OutputPath { get; private set; } = "";
        public string RecordingDirectory { get; private set; } = "";
        public double LastStatusPcUnixMs { get; private set; }
        private NetworkConnectionToClient m_Connection;
        private uint m_Session, m_Revision;
        private string m_ExpectedHash = "";
        private bool m_Stopping, m_RequestedEnabled;
        private double m_LastContact, m_NextHeartbeat, m_RequestedAt;
        private StreamWriter m_Log;

        [Serializable] private sealed class LogEntry
        {
            public int Version = VisionSimulationProtocol.Version;
            public string Method = VisionSimulationProtocol.MethodId;
            public string PerformancePolicy = VisionSimulationProtocol.PerformancePolicy;
            public string Event, Reason, ProfileHash;
            public uint Session, Revision;
            public double PcReceiveUnixMs;
            public VisionSimulationStatus QuestStatus;
        }

        public static VisionSimulationManager EnsureInstance()
        {
            if (Instance == null)
            {
                var host = new GameObject("[PC] Vision Simulation");
                DontDestroyOnLoad(host);
                host.AddComponent<VisionSimulationManager>();
            }
            return Instance;
        }

        private void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
        }

        public static void RegisterNetworkHandler()
        {
#if MANAGER_SERVER
            // Message lifetime belongs to the server, not the optional UI/controller.
            // Even an unsolicited Off status must be consumed: Mirror disconnects on unknown IDs.
            NetworkServer.ReplaceHandler<VisionSimulationStatus>(ReceiveStatus);
#endif
        }

#if MANAGER_SERVER
        private static void ReceiveStatus(NetworkConnectionToClient connection, VisionSimulationStatus status)
        {
            var manager = Instance;
            if (manager != null && manager.isActiveAndEnabled)
                manager.OnStatus(connection, status);
        }
#endif

        public bool Apply(VisionSimulationProfile profile, string recordingDirectory)
        {
#if MANAGER_SERVER
            if (QuestSystemEyeCalibrationGate.IsBusy)
                return Refuse("请先完成 Quest 系统眼动校准并返回实验，再应用视觉模拟。");
            if (IsPending) return Refuse("正在等待上一条指令确认，请稍候或立即关闭。 ");
            if (!VisionSimulationProtocol.TryValidate(profile, out string reason)) return Refuse(reason);
            if ((EyeMotionCalibrationManager.Instance != null && EyeMotionCalibrationManager.Instance.IsRunning) ||
                (EyeTrackingValidationManager.Instance != null && EyeTrackingValidationManager.Instance.IsRunning))
                return Refuse("标定/13点评估期间不允许启用视觉模拟。 ");
            if (!EyeMotionCalibrationManager.TryGetReadyQuest(out var quest, out reason)) return Refuse(reason);
            if (IsActive && !ReferenceEquals(quest, m_Connection))
            { Fail("Quest连接已改变，旧配置停止；请再次明确应用。", true); return false; }
            if (string.IsNullOrWhiteSpace(recordingDirectory)) return Refuse("请先选择采集保存目录。 ");
            try
            {
                string directory = Path.GetFullPath(recordingDirectory);
                if (IsActive && !string.Equals(directory, RecordingDirectory, StringComparison.OrdinalIgnoreCase))
                    return Refuse("当前视觉模拟仍属于原记录目录，请先关闭再切换目录。 ");
                // Freeze the reviewed configuration before serialization and transmission.
                VisionSimulationProfile frozen = VisionSimulationProtocol.Clone(profile);
                if (m_Log == null)
                {
                    RecordingDirectory = directory;
                    m_Session = unchecked((uint)DateTime.UtcNow.Ticks ^ (uint)Environment.TickCount);
                    if (m_Session == 0) m_Session = 1;
                    m_Revision = 0;
                    OutputPath = Path.Combine(directory, "VisionSimulation_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff")
                        + "_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                    Directory.CreateDirectory(OutputPath);
                    m_Log = new StreamWriter(new FileStream(Path.Combine(OutputPath, "events.jsonl"),
                        FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(false)) { AutoFlush = true };
                }
                if (m_Revision == uint.MaxValue) return Refuse("指令序号已用尽，请关闭后重新开始。 ");
                ++m_Revision;
                string json = JsonUtility.ToJson(frozen);
                m_ExpectedHash = VisionSimulationProtocol.Hash(frozen);
                using (var writer = new StreamWriter(new FileStream(Path.Combine(OutputPath,
                    "profile_" + m_Revision.ToString("D6") + ".json"), FileMode.CreateNew, FileAccess.Write), new UTF8Encoding(false)))
                    writer.Write(JsonUtility.ToJson(frozen, true));
                m_Connection = quest;
                m_RequestedEnabled = frozen.HasEffect;
                m_Stopping = false;
                IsPending = true; HasStatus = false;
                m_RequestedAt = m_LastContact = Time.realtimeSinceStartupAsDouble;
                m_NextHeartbeat = m_LastContact + 1;
                RegisterNetworkHandler();
                DisplayMessage = "已发送配置，等待Quest确认；PC编辑值尚不代表实际显示。";
                Append("ApplyRequested", DisplayMessage);
                quest.Send(new VisionSimulationControl { Version = VisionSimulationProtocol.Version,
                    Session = m_Session, Revision = m_Revision, Command = VisionSimulationCommand.Apply, ProfileJson = json });
                Debug.Log("[VisionSimulation] Apply sent: session=" + m_Session + ", revision=" + m_Revision
                    + ", profile=" + frozen.Name + ", hash=" + m_ExpectedHash + ", log=" + OutputPath);
                return true;
            }
            catch (Exception e) { Fail("应用视觉配置失败：" + e.Message, true); return false; }
#else
            return Refuse("请通过PC采集端配置视觉模拟。 ");
#endif
        }

        public void Stop(string reason = "操作者立即关闭视觉模拟。")
        {
#if MANAGER_SERVER
            if ((!IsActive && !IsPending) || m_Stopping) return;
            m_Stopping = true; IsActive = false; IsPending = true;
            if (m_Revision < uint.MaxValue) ++m_Revision;
            m_RequestedAt = m_LastContact = Time.realtimeSinceStartupAsDouble;
            DisplayMessage = "已请求关闭，等待Quest确认。 " + reason;
            try
            {
                Append("StopRequested", reason);
                if (Connected()) m_Connection.Send(new VisionSimulationControl { Version = VisionSimulationProtocol.Version,
                    Session = m_Session, Revision = m_Revision, Command = VisionSimulationCommand.Stop });
                else Fail("连接已断开，无法确认关闭；Quest心跳保护将停用效果。", false);
            }
            catch (Exception e) { Fail("无法确认关闭：" + e.Message + "；Quest心跳保护将停用效果。", false); }
#endif
        }

        private bool Refuse(string reason)
        {
            DisplayMessage = reason;
            Debug.LogWarning("[VisionSimulation] Apply refused: " + reason);
            return false;
        }

#if MANAGER_SERVER
        private void Update()
        {
            if (!IsActive && !IsPending) return;
            double now = Time.realtimeSinceStartupAsDouble;
            if (!Connected()) { Fail("Quest连接或场景改变，控制已结束；需重新明确应用。", false); return; }
            if (now - m_LastContact > VisionSimulationProtocol.HeartbeatTimeoutSeconds ||
                (IsPending && now - m_RequestedAt > VisionSimulationProtocol.HeartbeatTimeoutSeconds))
            { Fail("Quest未及时确认或状态超时；不再发送启用配置。", true); return; }
            if (!m_Stopping && now >= m_NextHeartbeat)
            {
                m_NextHeartbeat = now + 1;
                try { m_Connection.Send(new VisionSimulationControl { Version = VisionSimulationProtocol.Version,
                    Session = m_Session, Revision = m_Revision, Command = VisionSimulationCommand.Heartbeat }); }
                catch (Exception e) { Fail("视觉控制心跳失败：" + e.Message, false); }
            }
        }

        private bool Connected()
        {
            if (!NetworkServer.active || m_Connection == null || !m_Connection.isReady ||
                !NetworkServer.connections.TryGetValue(m_Connection.connectionId, out var active) ||
                !ReferenceEquals(active, m_Connection)) return false;
            int remoteCount = 0;
            foreach (var connection in NetworkServer.connections.Values)
                if (connection != null && !(connection is LocalConnectionToClient)) ++remoteCount;
            return remoteCount == 1;
        }

        private void OnStatus(NetworkConnectionToClient connection, VisionSimulationStatus status)
        {
            if ((!IsActive && !IsPending) || !ReferenceEquals(connection, m_Connection) || status.Session != m_Session) return;
            // Status telemetry legitimately repeats the current control revision; old acknowledgments cannot activate it.
            if (status.Revision < m_Revision) return;
            if (status.Version != VisionSimulationProtocol.Version || status.Revision != m_Revision)
            { Fail("Quest视觉协议或指令序号不匹配，已停止。", true); return; }
            if (!status.Accepted)
            {
                Status = status; HasStatus = true;
                LastStatusPcUnixMs = UDPClockSync.GetLocalUnixTimeMsD();
                Fail("Quest拒绝配置：" + status.Reason, true); return;
            }
            if (!m_Stopping && !string.Equals(status.ProfileHash, m_ExpectedHash, StringComparison.Ordinal))
            { Fail("Quest确认的配置摘要与发送内容不一致，已停止。", true); return; }
            if (m_Stopping && (status.Enabled || status.Rendering))
            { Fail("Quest未确认效果关闭，继续由失联保护停用。", true); return; }
            // Log acknowledgements and rendering transitions, not the periodic FPS telemetry.
            // The UI may be hidden when troubleshooting a packaged manager on another computer.
            bool stateChanged = IsPending || !HasStatus || Status.Enabled != status.Enabled ||
                Status.Rendering != status.Rendering || Status.Suspended != status.Suspended ||
                Status.LeftRendering != status.LeftRendering || Status.RightRendering != status.RightRendering;
            m_LastContact = Time.realtimeSinceStartupAsDouble;
            LastStatusPcUnixMs = UDPClockSync.GetLocalUnixTimeMsD();
            Status = status; HasStatus = true; IsPending = false;
            IsActive = !m_Stopping && m_RequestedEnabled && status.Enabled;
            DisplayMessage = m_Stopping ? "Quest已确认视觉模拟关闭。" :
                status.Enabled && !status.Rendering ? "Quest已接收配置，但尚未显示视觉效果。" + status.Reason : status.Reason;
            if (stateChanged)
                Debug.Log("[VisionSimulation] Quest status: session=" + m_Session + ", revision=" + m_Revision
                    + ", enabled=" + status.Enabled + ", rendering=" + status.Rendering + ", suspended=" + status.Suspended
                    + ", left=" + status.LeftRendering + ", right=" + status.RightRendering + ", reason=" + DisplayMessage);
            try { Append("QuestStatus", DisplayMessage); }
            catch (Exception e) { Fail("视觉模拟状态无法写盘：" + e.Message, true); return; }
            // Disabled or rejected by a safety gate never silently re-arms when conditions recover.
            if (!IsActive) CloseLog();
        }
#endif

        private void Append(string eventName, string reason)
        {
            if (m_Log == null) return;
            m_Log.WriteLine(JsonUtility.ToJson(new LogEntry { Event = eventName, Reason = reason,
                Session = m_Session, Revision = m_Revision, ProfileHash = m_ExpectedHash,
                PcReceiveUnixMs = eventName == "QuestStatus" ? LastStatusPcUnixMs : UDPClockSync.GetLocalUnixTimeMsD(), QuestStatus = Status }));
        }

        private void Fail(string reason, bool notifyQuest)
        {
#if MANAGER_SERVER
            if (notifyQuest && Connected())
            {
                if (m_Revision < uint.MaxValue) ++m_Revision;
                try { m_Connection.Send(new VisionSimulationControl { Version = VisionSimulationProtocol.Version,
                    Session = m_Session, Revision = m_Revision, Command = VisionSimulationCommand.Stop }); }
                catch (Exception e) { reason += " Stop: " + e.Message; }
            }
#endif
            IsActive = IsPending = false; m_Stopping = true;
            DisplayMessage = reason;
            Debug.LogWarning("[VisionSimulation] Control ended: " + reason);
            try { Append("ControlEnded", reason); } catch (Exception e) { Debug.LogWarning("Vision log: " + e.Message); }
            CloseLog();
        }

        private void CloseLog()
        {
            try { m_Log?.Dispose(); } catch (Exception e) { Debug.LogWarning("Vision log close: " + e.Message); }
            m_Log = null;
        }

        private void OnDisable()
        {
            if (Instance != this) return;
            // A disabled component cannot run the acknowledgement timeout. End local control now,
            // send Stop once, and record that its confirmation may be unavailable during shutdown.
            if (IsActive || IsPending) Fail("PC视觉管理组件已禁用，已请求停止；关闭确认不可用。", true);
            else CloseLog();
            // Keep the static receiver until Mirror shuts down. Late acknowledgements or
            // scene-change status packets must not disconnect the underlying experiment.
        }
        private void OnDestroy()
        {
            if (Instance != this) return;
            OnDisable(); Instance = null;
        }
    }
}
