using UnityEngine;
using System.IO;
using System.Collections.Generic;
using GameMain;
using GameFramework.Event;
using System.Text;
using MetaQuestProEyeGazePointDraw;
using MetaQuestProEyeGazeUDP;
using System.Threading;
using System;
using System.Globalization;
using System.Diagnostics;

namespace GameLogic
{
    /// <summary>
    /// Records the legacy 36-column prefix plus versioned scientific geometry. The receive callback
    /// snapshots values; one session-local worker formats and writes them.
    /// </summary>
    public class GazeDataSaver : MonoBehaviour
    {
        private const int MaximumQueuedRows = 8192;
        private const int FlushIntervalMs = 250;
        private const int FileBufferSize = 64 * 1024;
        private const string HeaderLine =
            "编号,日期,时间,额中x,y,z,左眼x,y,z,右眼x,y,z,头显位置x,y,z,头显朝向x,y,z," +
            "眼动API读取时刻-Quest本地Unix(ms),眼动API读取时刻-PC时钟域(ms)," +
            "眼动API读取时刻-OVR单调时钟(s),眼动姿态表达时刻-OVR单调时钟(s)," +
            "眼动姿态表达时刻-Quest本地估算(ms),眼动姿态表达时刻-PC时钟域估算(ms)," +
            "眼动姿态表达相对API读取(ms),QuestUnity帧,眼动时间有效," +
            "UDP发送时刻-Quest本地Unix(ms),UDP发送时刻-PC时钟域(ms)," +
            "时钟同步有效,时钟同步状态,时钟偏移VR减PC(ms),同步RTT(ms)," +
            "同步年龄(ms),偏移不确定度上界(ms),同步样本数," + EyeGeometryCodec.CsvHeader + ",sceneLoadEpoch";

        // Lifecycle calls normally run on the Unity thread. Never join a worker
        // while holding m_QueueLock; callback admission and HMD use that one lock.
        private readonly object m_LifecycleLock = new object();
        private readonly object m_QueueLock = new object();
        private RecordingSession m_Session;
        private bool m_Destroyed;
        private PointDraw m_PointDraw;
        private Vector3? m_HMDPos;
        private Vector3? m_HMDRotation;

        private sealed class RecordingSession
        {
            public readonly string Path;
            public readonly Queue<PendingRow> Rows = new Queue<PendingRow>(256);
            public readonly AutoResetEvent Available = new AutoResetEvent(false);
            public StreamWriter Writer;
            public Thread Worker;
            public bool Accepting;
            public bool StopRequested;
            public bool Stopped;
            public long Accepted;
            public long Written;
            public long Flushed;
            public long Rejected;
            public string Error;
            public bool HasGeometrySequence;
            public long LastGeometrySession;
            public uint LastGeometrySequence;

            public RecordingSession(string path) { Path = path; }
        }

        // Do not retain the mutable GazeNetData reference. Times and clock sync
        // describe receipt, never the later write time; HMD is a paired snapshot.
        private struct PendingRow
        {
            public long Index;
            public DateTime ReceivedLocalTime;
            public Vector3? Left;
            public Vector3? Right;
            public Vector3? Combined;
            public Vector3? HmdPosition;
            public Vector3? HmdRotation;
            public double ReadTimeQuestUnixMs;
            public double ReadTimeOvrSeconds;
            public double PoseTimeOvrSeconds;
            public double PoseTimeQuestUnixMs;
            public double PoseTimeOffsetFromReadMs;
            public int UnityFrame;
            public bool TimingValid;
            public long SendTimeQuestUnixMs;
            public UDPClockSync.ClockSyncSnapshot Sync;
            public uint PacketSequence;
            public EyeGeometrySample Geometry;
            public EyeGeometryDecodeStatus GeometryStatus;
            public string GeometrySampleStatus;
        }

        public bool IsRecording
        {
            get { lock (m_QueueLock) return m_Session != null && m_Session.Accepting; }
        }
        public long AcceptedRowCount
        {
            get { lock (m_QueueLock) return m_Session != null ? m_Session.Accepted : 0L; }
        }
        /// <summary>Rows handed to the buffered writer; see FlushedRowCount.</summary>
        public long WrittenRowCount
        {
            get { lock (m_QueueLock) return m_Session != null ? m_Session.Written : 0L; }
        }
        /// <summary>Rows covered by StreamWriter.Flush; not an fsync guarantee.</summary>
        public long FlushedRowCount
        {
            get { lock (m_QueueLock) return m_Session != null ? m_Session.Flushed : 0L; }
        }
        public long RejectedRowCount
        {
            get { lock (m_QueueLock) return m_Session != null ? m_Session.Rejected : 0L; }
        }
        public string LastRecordingError
        {
            get { lock (m_QueueLock) return m_Session != null ? m_Session.Error : null; }
        }

        private void OnConfigured(object sender, GameEventArgs e)
        {
            var args = e as GazeSavedEventArgs;
            if (args == null) return;
            lock (m_LifecycleLock)
            {
                // Stop events contain the experiment directory, NOT the CSV.
                // Keep the old path immutable while draining, including when a
                // repeated Start immediately replaces the current session.
                StopSaveThread();
                if (args.IsEnabled && !m_Destroyed)
                {
                    StartSaveThread(args.SavePath);
                    if (IsRecording && m_PointDraw != null)
                        m_PointDraw.ResetPointsCount();
                }
            }
        }

        private void StartSaveThread(string path)
        {
            var session = new RecordingSession(path);
            lock (m_QueueLock)
            {
                Volatile.Write(ref m_Session, session);
                m_HMDPos = null;
                m_HMDRotation = null;
            }
            try
            {
                // Create and flush even an empty session before Start returns,
                // so the manifest can discover it. Input remains closed until
                // the path, header and worker have all been initialized.
                var stream = OpenMatchingSchema(path);
                try
                {
                    session.Writer = new StreamWriter(stream, new UTF8Encoding(false), FileBufferSize);
                }
                catch
                {
                    stream.Dispose();
                    throw;
                }
                if (stream.Length == 0L) session.Writer.WriteLine(HeaderLine);
                session.Writer.Flush();
                session.Worker = new Thread(() => SaveThreadLoop(session))
                {
                    IsBackground = true,
                    Name = "GazeDataSaveThread"
                };
                session.Worker.Start();
                lock (m_QueueLock) session.Accepting = !session.StopRequested;
            }
            catch (Exception ex)
            {
                lock (m_QueueLock)
                {
                    session.Accepting = false;
                    session.StopRequested = true;
                    session.Error = "无法开始 EyesTracking 录制: " + ex.Message;
                    session.Worker = null;
                }
                try { session.Writer?.Dispose(); }
                catch (Exception closeException)
                {
                    lock (m_QueueLock) session.Error += "; 关闭文件失败: " + closeException.Message;
                }
                session.Writer = null;
                StopSaveThread();
                return;
            }
            UnityEngine.Debug.Log($"GazeDataSaver: 录制已开始, {session.Path}");
        }

        private void StopSaveThread()
        {
            lock (m_LifecycleLock)
            {
                RecordingSession session;
                lock (m_QueueLock)
                {
                    session = m_Session;
                    if (session == null || session.Stopped) return;
                    session.Accepting = false;
                    session.StopRequested = true;
                    // Signal inside the admission lock: callbacks cannot signal
                    // a disposed event after Stop has closed the session.
                    session.Available.Set();
                }
                // Keep the synchronous Stop contract. Slow disks can delay Stop;
                // never claim completion after an arbitrary join timeout.
                if (session.Worker != null && session.Worker.IsAlive)
                    session.Worker.Join();
                lock (m_QueueLock)
                {
                    session.Stopped = true;
                    m_HMDPos = null;
                    m_HMDRotation = null;
                }
                session.Available.Dispose();
                if (session.Error == null && session.Accepted == session.Written &&
                    session.Written == session.Flushed)
                {
                    UnityEngine.Debug.Log($"GazeDataSaver: 录制已保存, rows={session.Flushed}, {session.Path}");
                }
                else
                {
                    UnityEngine.Debug.LogError(
                        $"GazeDataSaver: 录制不完整, accepted={session.Accepted}, " +
                        $"written={session.Written}, flushed={session.Flushed}, " +
                        $"rejected={session.Rejected}, {session.Path}; {session.Error}");
                }
            }
        }

        private void SaveThreadLoop(RecordingSession session)
        {
            var message = new StringBuilder(2048);
            var lineBuffer = new CsvLineBuffer(session.Writer);
            var flushWatch = Stopwatch.StartNew();
            try
            {
                while (true)
                {
                    PendingRow row = default;
                    bool hasRow;
                    bool shouldStop;
                    lock (m_QueueLock)
                    {
                        hasRow = session.Rows.Count > 0;
                        if (hasRow) row = session.Rows.Dequeue();
                        shouldStop = !hasRow && session.StopRequested;
                    }
                    if (shouldStop) break;
                    if (hasRow)
                    {
                        FormatRow(message, row);
                        lineBuffer.WriteLine(message);
                        lock (m_QueueLock) session.Written++;
                    }
                    if (flushWatch.ElapsedMilliseconds >= FlushIntervalMs)
                    {
                        FlushSession(session);
                        flushWatch.Restart();
                    }
                    if (!hasRow) session.Available.WaitOne(FlushIntervalMs);
                }
                FlushSession(session);
            }
            catch (Exception ex)
            {
                ReportWriteFailure(session, ex);
            }
            finally
            {
                try { session.Writer?.Dispose(); }
                catch (Exception ex) { ReportWriteFailure(session, ex); }
                session.Writer = null;
            }
        }

        private void FlushSession(RecordingSession session)
        {
            session.Writer.Flush();
            lock (m_QueueLock) session.Flushed = session.Written;
        }

        private void ReportWriteFailure(RecordingSession session, Exception exception)
        {
            bool firstError;
            lock (m_QueueLock)
            {
                firstError = session.Error == null;
                if (firstError) session.Error = "EyesTracking 写入失败: " + exception.Message;
                session.Accepting = false;
                session.StopRequested = true;
                // Failure is observable via Error and the accepted/written/
                // flushed discrepancy; do not silently pretend this tail saved.
                session.Rows.Clear();
            }
            if (firstError)
                UnityEngine.Debug.LogError($"GazeDataSaver: {session.Error}; 录制已停止接收新数据。");
        }

        public void OnRecieved(GazeNetData gazePoint, Vector3? leftEyeGazePos,
            Vector3? rightEyeGazePos, Vector3? doubleEyesGazePos)
        {
            // A callback which entered during the old session cannot append to a
            // newer session after waiting for the lock across Stop/Start.
            RecordingSession session = Volatile.Read(ref m_Session);
            if (session == null || gazePoint == null) return;
            bool overflowed = false;
            lock (m_QueueLock)
            {
                if (!ReferenceEquals(session, m_Session) || !session.Accepting) return;
                if (session.Rows.Count >= MaximumQueuedRows)
                {
                    // Bound memory without blocking the shared UDP processor.
                    // Stop explicitly rather than silently decimating samples;
                    // rows already accepted are still drained by the worker.
                    session.Rejected++;
                    session.Accepting = false;
                    session.StopRequested = true;
                    session.Error = "EyesTracking 写入队列已满，录制已停止接收新数据。";
                    overflowed = true;
                }
                else
                {
                    EyeGeometryDecodeStatus geometryStatus = EyeGeometryCodec.Decode(
                        gazePoint.eyeGeometryV1, out EyeGeometrySample geometry);
                    geometry.SceneLoadEpoch = gazePoint.sceneLoadEpoch;
                    string sampleStatus = GeometrySampleStatus(session, geometry, geometryStatus);
                    session.Rows.Enqueue(new PendingRow
                    {
                        Index = session.Accepted,
                        ReceivedLocalTime = DateTime.Now,
                        Left = leftEyeGazePos,
                        Right = rightEyeGazePos,
                        Combined = doubleEyesGazePos,
                        HmdPosition = m_HMDPos,
                        HmdRotation = m_HMDRotation,
                        ReadTimeQuestUnixMs = gazePoint.eyePoseReadTimeQuestUnixMs,
                        ReadTimeOvrSeconds = gazePoint.eyePoseReadTimeOvrSeconds,
                        PoseTimeOvrSeconds = gazePoint.eyePoseTimeOvrSeconds,
                        PoseTimeQuestUnixMs = gazePoint.eyePoseTimeQuestUnixMs,
                        PoseTimeOffsetFromReadMs = gazePoint.eyePoseTimeOffsetFromReadMs,
                        UnityFrame = gazePoint.eyePoseUnityFrame,
                        TimingValid = gazePoint.eyePoseTimingValid,
                        SendTimeQuestUnixMs = gazePoint.timeStamp,
                        Sync = UDPClockSync.GetSnapshot(),
                        PacketSequence = gazePoint.sequence,
                        Geometry = geometry,
                        GeometryStatus = geometryStatus,
                        GeometrySampleStatus = sampleStatus
                    });
                    session.Accepted++;
                }
                session.Available.Set();
            }
            if (overflowed) UnityEngine.Debug.LogError($"GazeDataSaver: {session.Error}");
        }

        private static void FormatRow(StringBuilder message, PendingRow row)
        {
            message.Clear();
            CsvFormatting.Append(message, row.Index, provider: CultureInfo.InvariantCulture);
            CsvFormatting.Append(message.Append(','), row.ReceivedLocalTime, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            CsvFormatting.Append(message.Append(",'"), row.ReceivedLocalTime, "HH:mm:ss.fff", CultureInfo.InvariantCulture);
            AppendVector(message, row.Combined);
            AppendVector(message, row.Left);
            AppendVector(message, row.Right);
            AppendVector(message, row.HmdPosition);
            AppendVector(message, row.HmdRotation);

            // Same legacy mapping math and formatting precision. Use the sync
            // state captured at receipt, not the state at later disk-write time.
            UDPClockSync.ClockSyncSnapshot sync = row.Sync;
            bool readTimeValid = row.TimingValid && IsPositiveFinite(row.ReadTimeQuestUnixMs);
            double readTimePcUnixMs = readTimeValid && sync.IsReady
                ? row.ReadTimeQuestUnixMs - sync.ClockDiff : double.NaN;
            bool poseTimeValid = row.TimingValid && IsPositiveFinite(row.PoseTimeQuestUnixMs);
            double poseTimePcUnixMs = poseTimeValid && sync.IsReady
                ? row.PoseTimeQuestUnixMs - sync.ClockDiff : double.NaN;
            bool sendTimeValid = row.SendTimeQuestUnixMs > 0;
            double sendTimePcUnixMs = sendTimeValid && sync.IsReady
                ? row.SendTimeQuestUnixMs - sync.ClockDiff : double.NaN;

            AppendOptionalColumn(message, row.ReadTimeQuestUnixMs, readTimeValid, "F3");
            AppendOptionalColumn(message, readTimePcUnixMs, readTimeValid && sync.IsReady, "F3");
            AppendOptionalColumn(message, row.ReadTimeOvrSeconds, row.TimingValid, "F9");
            AppendOptionalColumn(message, row.PoseTimeOvrSeconds, row.TimingValid, "F9");
            AppendOptionalColumn(message, row.PoseTimeQuestUnixMs, poseTimeValid, "F3");
            AppendOptionalColumn(message, poseTimePcUnixMs, poseTimeValid && sync.IsReady, "F3");
            AppendOptionalColumn(message, row.PoseTimeOffsetFromReadMs, row.TimingValid, "F3");
            CsvFormatting.Append(message.Append(','), row.UnityFrame);
            message.Append(',').Append(row.TimingValid ? "true" : "false");
            AppendOptionalColumn(message, row.SendTimeQuestUnixMs, sendTimeValid, "F3");
            AppendOptionalColumn(message, sendTimePcUnixMs, sendTimeValid && sync.IsReady, "F3");
            message.Append(',').Append(sync.IsReady ? "true" : "false");
            message.Append(',').Append(sync.State ?? string.Empty);
            AppendOptionalColumn(message, sync.ClockDiff, IsFinite(sync.ClockDiff), "F3");
            AppendOptionalColumn(message, sync.RoundTripTimeMs, sync.RoundTripTimeMs >= 0d, "F3");
            AppendOptionalColumn(message, sync.AgeMs, sync.AgeMs >= 0d, "F1");
            AppendOptionalColumn(message, sync.OffsetUncertaintyMs, sync.OffsetUncertaintyMs >= 0d, "F3");
            CsvFormatting.Append(message.Append(','), sync.SampleCount);
            EyeGeometryCodec.AppendCsv(message, row.Geometry, row.GeometryStatus,
                row.PacketSequence, row.GeometrySampleStatus, sync.IsReady, sync.ClockDiff);
            message.Append(',');
            if (row.GeometryStatus == EyeGeometryDecodeStatus.Valid && row.Geometry.SceneLoadEpoch != 0)
                CsvFormatting.Append(message, Math.Max(0, row.Geometry.SceneLoadEpoch));
        }

        private static string GeometrySampleStatus(RecordingSession session,
            EyeGeometrySample sample, EyeGeometryDecodeStatus status)
        {
            if (status != EyeGeometryDecodeStatus.Valid) return string.Empty;
            if (session.HasGeometrySequence && session.LastGeometrySession == sample.Session)
            {
                if (sample.Sequence == session.LastGeometrySequence) return "Repeat";
                // Modular comparison also handles uint sequence rollover. This is
                // an application sample ID, never a sensor exposure/frame ID.
                if (unchecked((int)(sample.Sequence - session.LastGeometrySequence)) < 0)
                    return "OutOfOrder";
            }
            session.HasGeometrySequence = true;
            session.LastGeometrySession = sample.Session;
            session.LastGeometrySequence = sample.Sequence;
            return "New";
        }

        private static FileStream OpenMatchingSchema(string path)
        {
            // Hold the exclusive writer access while checking AND appending.
            // Never append 92 columns below an old 36-column header or rewrite
            // an existing experiment to make its schema appear compatible.
            var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                FileShare.Read, FileBufferSize);
            try
            {
                if (stream.Length > 0)
                {
                    using (var reader = new StreamReader(stream, Encoding.UTF8, true, 1024, true))
                    {
                        if (!string.Equals(reader.ReadLine(), HeaderLine, StringComparison.Ordinal))
                            throw new InvalidDataException("目标文件表头与当前 EyesTracking 格式不同，请使用新的录制文件路径；旧文件未修改。");
                    }
                    stream.Position = stream.Length - 1;
                    int last = stream.ReadByte();
                    if (last != '\n' && last != '\r')
                        throw new InvalidDataException("目标 EyesTracking 文件末行不完整，请使用新的录制文件路径；旧文件未修改。");
                }
                stream.Position = stream.Length;
                return stream;
            }
            catch { stream.Dispose(); throw; }
        }

        private static void AppendVector(StringBuilder message, Vector3? value)
        {
            message.Append(',');
            if (!value.HasValue)
            {
                message.Append("--,--,--");
                return;
            }
            // Keep the same geometry/precision, avoiding malformed columns on a
            // PC with a decimal-comma locale.
            CsvFormatting.Append(message, value.Value.x, provider: CultureInfo.InvariantCulture).Append(',');
            CsvFormatting.Append(message, value.Value.y, provider: CultureInfo.InvariantCulture).Append(',');
            CsvFormatting.Append(message, value.Value.z, provider: CultureInfo.InvariantCulture);
        }

        private static void AppendOptionalColumn(StringBuilder builder, double value,
            bool isValid, string format)
        {
            builder.Append(',');
            if (isValid && IsFinite(value))
                CsvFormatting.Append(builder, value, format, CultureInfo.InvariantCulture);
        }
        private static bool IsPositiveFinite(double value)
        {
            return value > 0d && IsFinite(value);
        }
        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private void UpdateHMD(Vector3 pos, Vector3 rotation)
        {
            lock (m_QueueLock)
            {
                if (m_Session == null || !m_Session.Accepting) return;
                m_HMDPos = pos;
                m_HMDRotation = rotation;
            }
        }
        private void OnUpdateHMDInfo(object sender, GameEventArgs e)
        {
            var args = e as UpdateHMDInfoEventArgs;
            if (args != null) UpdateHMD(args.Position, args.Rotation);
        }
        private void ResetHMD()
        {
            lock (m_QueueLock)
            {
                m_HMDPos = null;
                m_HMDRotation = null;
            }
        }
        private void Awake() { m_PointDraw = FindObjectOfType<PointDraw>(); }
        private void OnEnable()
        {
            GameModule.Event.Subscribe(GazeSavedEventArgs.EventId, OnConfigured);
            GameModule.Event.Subscribe(UpdateHMDInfoEventArgs.EventId, OnUpdateHMDInfo);
        }
        private void OnDisable()
        {
            GameModule.Event.Unsubscribe(GazeSavedEventArgs.EventId, OnConfigured);
            GameModule.Event.Unsubscribe(UpdateHMDInfoEventArgs.EventId, OnUpdateHMDInfo);
            StopSaveThread();
        }
        private void OnDestroy()
        {
            lock (m_LifecycleLock)
            {
                m_Destroyed = true;
                StopSaveThread();
            }
        }

        /// <summary>
        /// Legacy helper retained for callers/tests. Runtime recording uses one
        /// buffered writer instead of reopening the file for every row.
        /// </summary>
        public static void WriteLastLine(string filePath, string content)
        {
            using (var stream = OpenMatchingSchema(filePath))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false), FileBufferSize))
            {
                if (stream.Length == 0) writer.WriteLine(HeaderLine);
                writer.WriteLine(content);
            }
        }
    }
}
