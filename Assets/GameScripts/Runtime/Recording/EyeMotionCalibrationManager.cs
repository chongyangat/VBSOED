using System;
using System.IO;
using System.Threading;
using Mirror;
using UnityEngine;

namespace GameMain
{
    /// <summary>PC-owned lifecycle; reliable Mirror messages reuse the existing connection.</summary>
    public sealed class EyeMotionCalibrationManager : MonoBehaviour
    {
        public static EyeMotionCalibrationManager Instance { get; private set; }
        public bool IsRunning { get; private set; }
        public EyeMotionCalibrationStatus Status { get; private set; }
        public EyeMotionCalibrationSample LatestSample { get; private set; }
        public bool HasSample { get; private set; }
        public double LastSampleReceivedRealtime { get; private set; } = double.NegativeInfinity;
        public double LastUniqueEyeReceivedRealtime { get; private set; } = double.NegativeInfinity;
        public string OutputPath { get; private set; } = "";
        public string DisplayMessage { get; private set; } = "Ready. Calibration is separate from Start Recording.";
        public long NokovSampleCount => Interlocked.Read(ref m_Native.Count);
        public ulong ReceivedEyeCount { get; private set; }
        private EyeMotionCalibrationWriter m_Writer;
        private NetworkConnectionToClient m_Connection;
        private Action<EyeMotionCalibrationNokovSample> m_NokovHandler;
        private double m_StartedAt, m_LastContactAt;
        private sealed class NativeCounters { public long Count, Tracked, LastReceiveTicks; }
        private NativeCounters m_Native = new NativeCounters();
        private int m_RigidBodyId;
        private bool m_HasAcknowledgement;
        private ulong m_LastSequence;

        public static EyeMotionCalibrationManager EnsureInstance()
        {
            if (Instance == null)
            {
                var host = new GameObject("[PC] Eye Motion Calibration");
                DontDestroyOnLoad(host);
                host.AddComponent<EyeMotionCalibrationManager>();
            }
            return Instance;
        }

        private void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
        }

        public static bool TryGetReadyQuest(out NetworkConnectionToClient selected, out string reason)
        {
            selected = null;
            reason = "";
            if (!NetworkServer.active) { reason = "PC Mirror server is not running. Start the PC experiment first."; return false; }
            int remoteCount = 0;
            foreach (var connection in NetworkServer.connections.Values)
            {
                if (connection == null || connection is LocalConnectionToClient) continue;
                remoteCount++;
                if (connection.isReady) selected = connection;
            }
            if (remoteCount == 0) { reason = "Quest is not connected. Open the Quest app, check the same LAN / PC address, then enter the experiment."; return false; }
            if (remoteCount != 1) { selected = null; reason = "Multiple remote clients connected. Keep only one Quest for calibration."; return false; }
            if (selected == null) { reason = "Quest is connected but not ready. Finish Quest Start / scene loading first."; return false; }
            if (!UDPClockSync.GetSnapshot().IsReady) { reason = "Quest connected; waiting for Quest-PC clock sync READY."; return false; }
            return true;
        }

        public bool Begin(string recordingRoot, int rigidBodyId)
        {
#if MANAGER_SERVER
            if (IsRunning) return false;
            if (!TryGetReadyQuest(out var selected, out string readinessProblem)) return Refuse(readinessProblem);
            if (rigidBodyId < -1) return Refuse("Rigid-body ID must be >= 0; -1 explicitly records eyes/head only.");
            if (string.IsNullOrWhiteSpace(recordingRoot)) return Refuse("Select a recording folder first.");
            uint session = unchecked((uint)DateTime.UtcNow.Ticks ^ (uint)Environment.TickCount);
            if (session == 0) session = 1;
            try
            {
                string folder = Path.Combine(Path.GetFullPath(recordingRoot), "Calibration_" +
                    DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + "_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                OutputPath = Path.Combine(folder, EyeMotionCalibrationProtocol.FileName);
                Directory.CreateDirectory(folder);
                m_Writer = new EyeMotionCalibrationWriter(OutputPath, session);
                m_Connection = selected;
                m_RigidBodyId = rigidBodyId;
                m_Native = new NativeCounters();
                ReceivedEyeCount = 0; m_LastSequence = 0; HasSample = false;
                LastSampleReceivedRealtime = double.NegativeInfinity;
                LastUniqueEyeReceivedRealtime = double.NegativeInfinity;
                m_HasAcknowledgement = false;
                m_StartedAt = m_LastContactAt = Time.realtimeSinceStartupAsDouble;
                Status = new EyeMotionCalibrationStatus { Version = EyeMotionCalibrationProtocol.Version,
                    Session = session, Stage = EyeMotionCalibrationStage.Idle,
                    Reason = "Waiting for Quest acknowledgement; rigidBodyId=" + rigidBodyId };
                m_Writer.EnqueueStatus(Status, UDPClockSync.GetLocalUnixTimeMsD());
                // Each delegate captures its OWN session writer. An already-running
                // native callback can never leak old samples into the next session.
                var sessionWriter = m_Writer;
                var sessionNative = m_Native;
                if (rigidBodyId >= 0)
                {
                    m_NokovHandler = sample =>
                    {
                        if (sample.RigidBodyId == rigidBodyId && sessionWriter.EnqueueNokov(sample))
                        {
                            Interlocked.Increment(ref sessionNative.Count);
                            if (sample.Tracked) Interlocked.Increment(ref sessionNative.Tracked);
                            Interlocked.Exchange(ref sessionNative.LastReceiveTicks, System.Diagnostics.Stopwatch.GetTimestamp());
                        }
                    };
                    EyeMotionCalibrationNokovCapture.SampleReceived += m_NokovHandler;
                }
                NetworkServer.ReplaceHandler<EyeMotionCalibrationStatus>(OnStatus);
                NetworkServer.ReplaceHandler<EyeMotionCalibrationBatch>(OnBatch);
                IsRunning = true;
                DisplayMessage = "Waiting for Quest acknowledgement...";
                selected.Send(new EyeMotionCalibrationControl { Version = EyeMotionCalibrationProtocol.Version,
                    Session = session, Start = true, RigidBodyId = rigidBodyId });
                return true;
            }
            catch (Exception e)
            {
                Finish(EyeMotionCalibrationStage.Failed, "Unable to start: " + e.Message, true);
                return false;
            }
#else
            return Refuse("Start calibration from the PC operator panel.");
#endif
        }

        private bool Refuse(string reason) { DisplayMessage = reason; return false; }

        private void Update()
        {
#if MANAGER_SERVER
            if (!IsRunning) return;
            double now = Time.realtimeSinceStartupAsDouble;
            if (!NetworkServer.active || m_Connection == null || !m_Connection.isReady ||
                !NetworkServer.connections.TryGetValue(m_Connection.connectionId, out var active) ||
                !ReferenceEquals(active, m_Connection))
                Finish(EyeMotionCalibrationStage.Failed, "Quest disconnected or changed scene. Partial data retained.", false);
            else if (m_Writer != null && (!string.IsNullOrEmpty(m_Writer.Error) || m_Writer.DroppedCount > 0))
                Finish(EyeMotionCalibrationStage.Failed, "CSV writer failed or its bounded queue overflowed.", true);
            else if (now - m_LastContactAt > 8)
                Finish(EyeMotionCalibrationStage.Failed, m_HasAcknowledgement
                    ? "Quest status timed out." : "Quest did not acknowledge. It may need the updated APK.", true);
            else if (m_RigidBodyId >= 0 && now - m_StartedAt > 8 && Interlocked.Read(ref m_Native.Tracked) == 0)
                Finish(EyeMotionCalibrationStage.Failed, "No tracked NOKOV data for headset rigid-body ID " + m_RigidBodyId
                    + " within 8 s. This is NOT caused by looking away. Select the tracked HEADSET rigid body, or explicitly choose Eyes/HMD only (-1).", true);
            else if (m_RigidBodyId >= 0 && Interlocked.Read(ref m_Native.LastReceiveTicks) > 0 &&
                (System.Diagnostics.Stopwatch.GetTimestamp() - Interlocked.Read(ref m_Native.LastReceiveTicks)) /
                (double)System.Diagnostics.Stopwatch.Frequency > 3)
                Finish(EyeMotionCalibrationStage.Failed, "NOKOV frame stream stopped for three seconds.", true);
            else if (now - m_StartedAt > EyeMotionCalibrationProtocol.TotalSeconds + 20)
                Finish(EyeMotionCalibrationStage.Failed, "Calibration exceeded its time limit.", true);
#endif
        }

        private void OnStatus(NetworkConnectionToClient connection, EyeMotionCalibrationStatus status)
        {
            if (!IsRunning || !ReferenceEquals(connection, m_Connection) ||
                status.Version != EyeMotionCalibrationProtocol.Version || status.Session != Status.Session) return;
            if (!Enum.IsDefined(typeof(EyeMotionCalibrationStage), status.Stage)) return;
            m_LastContactAt = Time.realtimeSinceStartupAsDouble;
            m_HasAcknowledgement = true;
            Status = status;
            m_Writer.EnqueueStatus(status, UDPClockSync.GetLocalUnixTimeMsD());
            DisplayMessage = status.Reason;
            if (status.Stage == EyeMotionCalibrationStage.Completed)
            {
                bool allReceived = ReceivedEyeCount == status.SampleCount && ReceivedEyeCount > 0;
                Finish(allReceived ? status.Stage : EyeMotionCalibrationStage.Failed,
                    allReceived ? "Collection complete; offline timing validation is still required." :
                    "Quest/PC sample counts differ or no eye samples were received.", false);
            }
            else if (status.Stage == EyeMotionCalibrationStage.Cancelled || status.Stage == EyeMotionCalibrationStage.Failed)
                Finish(status.Stage, status.Reason, false);
        }

        private void OnBatch(NetworkConnectionToClient connection, EyeMotionCalibrationBatch batch)
        {
            if (!IsRunning || !ReferenceEquals(connection, m_Connection) ||
                batch.Version != EyeMotionCalibrationProtocol.Version || batch.Session != Status.Session ||
                batch.Count == 0 || batch.Count > 2) return;
            double received = UDPClockSync.GetLocalUnixTimeMsD();
            AcceptSample(batch.Sample0, received);
            if (batch.Count == 2) AcceptSample(batch.Sample1, received);
        }

        private void AcceptSample(EyeMotionCalibrationSample sample, double received)
        {
            if (!IsRunning || sample.Session != Status.Session) return;
            // Reliable in-order channel: a gap is an acquisition failure, not a
            // reason to silently fill missing values by interpolation.
            if (sample.Sequence != m_LastSequence + 1)
            { Finish(EyeMotionCalibrationStage.Failed, "Calibration sample sequence discontinuity.", true); return; }
            m_LastSequence = sample.Sequence;
            if (!m_Writer.EnqueueEye(m_Connection.connectionId, sample, received))
            { Finish(EyeMotionCalibrationStage.Failed, "Calibration sample could not be queued.", true); return; }
            ReceivedEyeCount++;
            LatestSample = sample; HasSample = true;
            LastSampleReceivedRealtime = Time.realtimeSinceStartupAsDouble;
            // Update at the full receive cadence, not the 10 Hz UI poll. The
            // latest polled sample may repeat an eye source first seen between polls.
            if (!sample.EyeSourceRepeated && sample.Eye.Has(GameLogic.EyeGeometryFlags.SdkRead))
                LastUniqueEyeReceivedRealtime = LastSampleReceivedRealtime;
            m_LastContactAt = Time.realtimeSinceStartupAsDouble;
        }

        public void Cancel() { if (IsRunning) Finish(EyeMotionCalibrationStage.Cancelled, "Cancelled by PC operator.", true); }

        private void Finish(EyeMotionCalibrationStage stage, string reason, bool notifyQuest)
        {
            if (m_Writer == null && !IsRunning) { DisplayMessage = reason; return; }
            uint session = Status.Session;
            IsRunning = false;
            if (m_NokovHandler != null)
            { EyeMotionCalibrationNokovCapture.SampleReceived -= m_NokovHandler; m_NokovHandler = null; }
            if (notifyQuest && NetworkServer.active && m_Connection != null)
            {
                try { m_Connection.Send(new EyeMotionCalibrationControl { Version = EyeMotionCalibrationProtocol.Version,
                    Session = session, Start = false }); }
                catch (Exception e) { Debug.LogWarning("[EyeMotionCalibration] Stop delivery failed: " + e.Message); }
            }
            var status = Status; status.Stage = stage; status.Reason = reason; Status = status;
            if (m_Writer != null)
            {
                m_Writer.EnqueueStatus(status, UDPClockSync.GetLocalUnixTimeMsD());
                bool flushed = m_Writer.Stop(reason);
                if (!flushed || m_Writer.DroppedCount != 0 || !string.IsNullOrEmpty(m_Writer.Error))
                {
                    status.Stage = EyeMotionCalibrationStage.Failed;
                    status.Reason = reason + " CSV incomplete: " + m_Writer.Error;
                    Status = status;
                }
                m_Writer.Dispose(); m_Writer = null;
            }
            DisplayMessage = Status.Reason;
            m_Connection = null;
            Debug.Log("[EyeMotionCalibration] " + DisplayMessage + "\n" + OutputPath);
        }

        private void OnDisable() { if (IsRunning) Finish(EyeMotionCalibrationStage.Cancelled, "PC calibration module disabled.", true); }
        private void OnApplicationQuit() { if (IsRunning) Finish(EyeMotionCalibrationStage.Cancelled, "PC application quitting.", true); }
        private void OnDestroy() { if (Instance == this) Instance = null; }
    }
}
