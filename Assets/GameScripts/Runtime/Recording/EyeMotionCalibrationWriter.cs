using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using GameLogic;
using UnityEngine;

namespace GameMain
{
    /// <summary>
    /// One bounded, session-owned writer. Callbacks copy value samples only; the
    /// worker does formatting and I/O without accessing Unity objects or APIs.
    /// A successful Stop closes the file; success never means physical disk fsync.
    /// </summary>
    public sealed class EyeMotionCalibrationWriter : IDisposable
    {
        private const int QueueCapacity = 8192;
        private const int BufferSize = 64 * 1024;
        private const int FlushIntervalMs = 250;
        private const int StopTimeoutMs = 5000;
        private const string CommonHeader =
            "schemaVersion,rowType,sessionId,stage,elapsedSeconds,stageElapsedSeconds," +
            "pcReceiveUnixMs,connectionId,sampleSequence,reason,acceptedCount," +
            "writtenBeforeRow,droppedCount,statusSampleCount,statusValidEyeCount";
        private const string WorldHeader =
            "EyeSourceRepeated,TrackingWorldPositionX,TrackingWorldPositionY,TrackingWorldPositionZ," +
            "TrackingWorldRotationX,TrackingWorldRotationY,TrackingWorldRotationZ,TrackingWorldRotationW," +
            "TrackingWorldScaleX,TrackingWorldScaleY,TrackingWorldScaleZ," +
            "TargetPositionX,TargetPositionY,TargetPositionZ,TargetRotationX,TargetRotationY,TargetRotationZ,TargetRotationW";
        private const string HeadHeader =
            "HeadReadQuestUnixMs,HeadReadPcUnixMs,HeadReadOvrSeconds," +
            "HeadRawSampleTimeOvrSeconds,HeadRawSampleTimeQuestUnixEstimateMs,HeadRawSampleTimePcUnixEstimateMs," +
            "HeadRenderExpressedTimeOvrSeconds,HeadRenderExpressedTimeQuestUnixEstimateMs,HeadRenderExpressedTimePcUnixEstimateMs," +
            "HeadRawSampleAgeMs,HeadRenderMinusReadMs,HeadReadMinusEyeReadMs," +
            "HeadRawValid,HeadRawTrackingX_m,HeadRawTrackingY_m,HeadRawTrackingZ_m,HeadRawQuatX,HeadRawQuatY,HeadRawQuatZ,HeadRawQuatW," +
            "HeadRenderValid,HeadRenderTrackingX_m,HeadRenderTrackingY_m,HeadRenderTrackingZ_m,HeadRenderQuatX,HeadRenderQuatY,HeadRenderQuatZ,HeadRenderQuatW";
        private const string ClockHeader =
            "ClockSyncValid,ClockDiffVrMinusPcMs,SyncRttMs,SyncAgeMs,SyncUncertaintyMs,SyncSampleCount";
        private const string NokovHeader =
            "NokovRigidBodyId,NokovFrame,NokovTracked,NokovSdkFrameGroupUnixMs,NokovSdkCaptureToSendLatencyRaw,NokovPcCallbackUnixMs," +
            "NokovSdkPositionX,NokovSdkPositionY,NokovSdkPositionZ,NokovSdkQuatX,NokovSdkQuatY,NokovSdkQuatZ,NokovSdkQuatW," +
            "NokovConvertedValid,NokovUpAxis,NokovLengthUnit,NokovUnityPositionX,NokovUnityPositionY,NokovUnityPositionZ," +
            "NokovUnityQuatX,NokovUnityQuatY,NokovUnityQuatZ,NokovUnityQuatW";

        public const string CsvHeader = CommonHeader + "," + EyeGeometryCodec.CsvHeader + "," +
            WorldHeader + "," + HeadHeader + "," + ClockHeader + "," + NokovHeader;
        public static readonly int CsvColumnCount = CsvHeader.Split(',').Length;

        private enum RowType { Session, Status, Eye, Nokov, End }
        private struct Row
        {
            public RowType Type;
            public int ConnectionId;
            public double PcTimeMs;
            public EyeMotionCalibrationSample Eye;
            public EyeMotionCalibrationNokovSample Nokov;
            public EyeMotionCalibrationStatus Status;
        }

        private readonly object m_Gate = new object();
        private readonly object m_StopGate = new object();
        private readonly uint m_Session;
        private readonly Queue<Row> m_Rows = new Queue<Row>(256);
        private readonly AutoResetEvent m_Available = new AutoResetEvent(false);
        private readonly Thread m_Worker;
        private StreamWriter m_Writer;
        private bool m_Accepting;
        private bool m_StopRequested;
        private bool m_Stopped;
        private bool m_WorkerFinished;
        private string m_StopReason = "Stopped";
        private string m_Error;
        private long m_Accepted;
        private long m_Written;
        private long m_Dropped;

        /// <summary>All rows successfully passed to the writer, including Session/End.</summary>
        public long WrittenCount => Interlocked.Read(ref m_Written);
        public long DroppedCount => Interlocked.Read(ref m_Dropped);
        public string Error { get { lock (m_Gate) return m_Error; } }

        public EyeMotionCalibrationWriter(string csvPath, uint session)
        {
            if (string.IsNullOrWhiteSpace(csvPath)) throw new ArgumentException("CSV path is required.", nameof(csvPath));
            if (session == 0) throw new ArgumentOutOfRangeException(nameof(session));
            m_Session = session;
            try
            {
                // Never overwrite either a previous calibration or an experiment.
                var stream = new FileStream(csvPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read, BufferSize);
                try { m_Writer = new StreamWriter(stream, new UTF8Encoding(false), BufferSize); }
                catch { stream.Dispose(); throw; }
                m_Writer.WriteLine(CsvHeader);
                var builder = new StringBuilder(4096);
                FormatRow(builder, new Row { Type = RowType.Session });
                WriteRow(builder);
                m_Writer.Flush();
                m_Worker = new Thread(WriteLoop) { IsBackground = true, Name = "EyeMotionCalibrationCsv" };
                m_Accepting = true;
                m_Worker.Start();
            }
            catch
            {
                m_Accepting = false;
                try { m_Writer?.Dispose(); } finally { m_Available.Dispose(); }
                throw;
            }
        }

        public bool EnqueueEye(int connectionId, EyeMotionCalibrationSample sample, double pcReceiveMs)
        {
            if (sample.Session != m_Session) return false;
            return Enqueue(new Row { Type = RowType.Eye, ConnectionId = connectionId, Eye = sample, PcTimeMs = pcReceiveMs });
        }

        public bool EnqueueNokov(EyeMotionCalibrationNokovSample sample) =>
            Enqueue(new Row { Type = RowType.Nokov, Nokov = sample, PcTimeMs = sample.PcCallbackUnixMs });

        public bool EnqueueStatus(EyeMotionCalibrationStatus status, double pcTimeMs)
        {
            if (status.Session != m_Session) return false;
            return Enqueue(new Row { Type = RowType.Status, Status = status, PcTimeMs = pcTimeMs });
        }

        private bool Enqueue(Row row)
        {
            lock (m_Gate)
            {
                // Do not touch the disposed event after Stop, even when an old
                // native callback finishes after the next session has started.
                if (!m_Accepting) return false;
                if (m_Rows.Count >= QueueCapacity)
                {
                    Interlocked.Increment(ref m_Dropped);
                    m_Error = "Calibration CSV queue is full; admission stopped. Accepted rows are being drained.";
                    m_Accepting = false;
                    m_StopRequested = true;
                    m_StopReason = "QueueOverflow";
                    m_Available.Set();
                    return false;
                }
                m_Rows.Enqueue(row);
                m_Accepted++;
                m_Available.Set();
                return true;
            }
        }

        /// <summary>
        /// Closes admission and waits up to five seconds for drain/close. On a
        /// timeout returns false; the worker retains ownership and finishes later.
        /// </summary>
        public bool Stop(string reason)
        {
            lock (m_StopGate)
            {
                lock (m_Gate)
                {
                    if (m_Stopped) return m_Error == null && m_Dropped == 0;
                    m_Accepting = false;
                    m_StopRequested = true;
                    if (m_Error == null) m_StopReason = reason ?? "Stopped";
                    if (!m_WorkerFinished) m_Available.Set();
                }
                // Never join under the producer lock or block the Unity thread
                // indefinitely on a stuck disk. A timeout is an explicit failure,
                // not permission to close a writer still owned by another thread.
                bool finished = m_Worker.Join(StopTimeoutMs);
                lock (m_Gate)
                {
                    m_Stopped = true;
                    if (!finished)
                        m_Error = (m_Error == null ? string.Empty : m_Error + " ") +
                            "Calibration CSV stop timed out; worker still owns the file and is draining. Do not treat the file as complete.";
                    return m_Error == null && m_Dropped == 0;
                }
            }
        }

        public void Dispose() => Stop("Disposed");

        private void WriteLoop()
        {
            var builder = new StringBuilder(4096);
            var flushTimer = System.Diagnostics.Stopwatch.StartNew();
            bool writingRow = false;
            try
            {
                while (true)
                {
                    Row row = default(Row);
                    bool hasRow;
                    bool end;
                    lock (m_Gate)
                    {
                        hasRow = m_Rows.Count > 0;
                        if (hasRow) row = m_Rows.Dequeue();
                        end = !hasRow && m_StopRequested;
                    }
                    if (end) break;
                    if (hasRow)
                    {
                        writingRow = true;
                        FormatRow(builder, row);
                        WriteRow(builder);
                        writingRow = false;
                    }
                    else m_Available.WaitOne(FlushIntervalMs);
                    if (flushTimer.ElapsedMilliseconds >= FlushIntervalMs)
                    {
                        m_Writer.Flush();
                        flushTimer.Restart();
                    }
                }
                FormatRow(builder, new Row { Type = RowType.End });
                WriteRow(builder);
                m_Writer.Flush();
            }
            catch (Exception exception)
            {
                lock (m_Gate)
                {
                    if (m_Error == null) m_Error = "Calibration CSV write/flush failed: " + exception.Message;
                    else m_Error += " Write/flush failed: " + exception.Message;
                    m_Accepting = false;
                    m_StopRequested = true;
                    Interlocked.Add(ref m_Dropped, m_Rows.Count + (writingRow ? 1 : 0));
                    m_Rows.Clear();
                }
            }
            finally
            {
                try { m_Writer.Dispose(); }
                catch (Exception exception)
                {
                    lock (m_Gate)
                        m_Error = (m_Error == null ? string.Empty : m_Error + " ") + "Calibration CSV close failed: " + exception.Message;
                }
                m_Writer = null;
                lock (m_Gate)
                {
                    // Admission is closed before the worker can exit. Stop checks
                    // this flag under the same lock before signalling the event.
                    m_Accepting = false;
                    m_WorkerFinished = true;
                    m_Available.Dispose();
                }
            }
        }

        private void WriteRow(StringBuilder builder)
        {
            m_Writer.WriteLine(builder.ToString());
            Interlocked.Increment(ref m_Written);
        }

        private void FormatRow(StringBuilder b, Row row)
        {
            b.Clear();
            b.Append(EyeMotionCalibrationProtocol.Version.ToString(CultureInfo.InvariantCulture));
            Text(b, row.Type.ToString()); Number(b, m_Session);
            bool eye = row.Type == RowType.Eye;
            bool status = row.Type == RowType.Status;
            bool end = row.Type == RowType.End;
            Text(b, eye ? row.Eye.Stage.ToString() : status ? row.Status.Stage.ToString() : string.Empty);
            Number(b, eye ? row.Eye.Elapsed : row.Status.Elapsed, eye || status);
            Number(b, eye ? row.Eye.StageElapsed : row.Status.StageElapsed, eye || status);
            Number(b, row.PcTimeMs, (eye || status || row.Type == RowType.Nokov) && Positive(row.PcTimeMs));
            Number(b, row.ConnectionId, eye);
            Text(b, eye ? row.Eye.Sequence.ToString(CultureInfo.InvariantCulture) : string.Empty);
            string reason = status ? row.Status.Reason : string.Empty;
            long accepted = 0;
            if (end) lock (m_Gate) { reason = m_StopReason + (m_Error == null ? string.Empty : ": " + m_Error); accepted = m_Accepted; }
            Text(b, reason);
            Number(b, accepted, end); Number(b, WrittenCount, end); Number(b, DroppedCount, end);
            Text(b, status ? row.Status.SampleCount.ToString(CultureInfo.InvariantCulture) : string.Empty);
            Text(b, status ? row.Status.ValidEyeCount.ToString(CultureInfo.InvariantCulture) : string.Empty);

            if (eye)
            {
                // A reliable calibration batch has no legacy UDP packet sequence;
                // 0 is an explicit not-applicable sentinel. Application sample IDs
                // and SDK pose-expression times are retained separately.
                EyeGeometryCodec.AppendCsv(b, row.Eye.Eye, EyeGeometryDecodeStatus.Valid,
                    0, "NewApplicationRead", row.Eye.SyncValid, row.Eye.ClockDiff);
                Flag(b, row.Eye.EyeSourceRepeated);
                Vector(b, row.Eye.TrackingWorldPosition); Quaternion(b, row.Eye.TrackingWorldRotation);
                Vector(b, row.Eye.TrackingWorldScale);
                Vector(b, row.Eye.TargetPosition); Quaternion(b, row.Eye.TargetRotation);
                Head(b, row.Eye);
                Flag(b, row.Eye.SyncValid);
                Number(b, row.Eye.ClockDiff); Number(b, row.Eye.SyncRttMs);
                Number(b, row.Eye.SyncAgeMs); Number(b, row.Eye.SyncUncertaintyMs);
                Number(b, row.Eye.SyncSampleCount);
            }
            else
            {
                Empty(b, EyeGeometryCodec.AddedColumnCount);
                Empty(b, 11);
                if (status) { Vector(b, row.Status.TargetPosition); Quaternion(b, row.Status.TargetRotation); }
                else Empty(b, 7);
                Empty(b, 28 + 6);
            }
            if (row.Type == RowType.Nokov)
            {
                EyeMotionCalibrationNokovSample n = row.Nokov;
                Number(b, n.RigidBodyId); Number(b, n.Frame); Flag(b, n.Tracked);
                Number(b, n.SdkTimestamp); Number(b, n.SdkLatency); Number(b, n.PcCallbackUnixMs);
                Vector(b, n.SdkPosition); Quaternion(b, n.SdkRotation);
                Flag(b, n.ConvertedValid); Number(b, n.UpAxis, n.ConvertedValid); Number(b, n.LengthUnit, n.ConvertedValid);
                Vector(b, n.UnityPosition, n.ConvertedValid); Quaternion(b, n.UnityRotation, n.ConvertedValid);
            }
            else Empty(b, 23);
        }

        private static void Head(StringBuilder b, EyeMotionCalibrationSample s)
        {
            bool read = Positive(s.HeadReadQuestMs) && Positive(s.HeadReadOvrSeconds);
            bool rawTime = read && s.HeadRaw.Valid && Positive(s.HeadRawTimeOvrSeconds);
            bool renderTime = read && s.HeadRender.Valid && Positive(s.HeadRenderTimeOvrSeconds);
            double rawQuest = s.HeadReadQuestMs + (s.HeadRawTimeOvrSeconds - s.HeadReadOvrSeconds) * 1000d;
            double renderQuest = s.HeadReadQuestMs + (s.HeadRenderTimeOvrSeconds - s.HeadReadOvrSeconds) * 1000d;
            Number(b, s.HeadReadQuestMs, read); Number(b, s.HeadReadQuestMs - s.ClockDiff, read && s.SyncValid);
            Number(b, s.HeadReadOvrSeconds, read); Number(b, s.HeadRawTimeOvrSeconds, rawTime);
            Number(b, rawQuest, rawTime); Number(b, rawQuest - s.ClockDiff, rawTime && s.SyncValid);
            Number(b, s.HeadRenderTimeOvrSeconds, renderTime); Number(b, renderQuest, renderTime);
            Number(b, renderQuest - s.ClockDiff, renderTime && s.SyncValid);
            Number(b, (s.HeadReadOvrSeconds - s.HeadRawTimeOvrSeconds) * 1000d, rawTime);
            Number(b, (s.HeadRenderTimeOvrSeconds - s.HeadReadOvrSeconds) * 1000d, renderTime);
            Number(b, s.HeadReadQuestMs - s.Eye.ReadQuestMs, read && Positive(s.Eye.ReadQuestMs));
            Pose(b, s.HeadRaw); Pose(b, s.HeadRender);
        }

        private static void Pose(StringBuilder b, RigidPoseValue p)
        {
            Flag(b, p.Valid);
            Number(b, p.Px, p.Valid); Number(b, p.Py, p.Valid); Number(b, p.Pz, p.Valid);
            Number(b, p.Qx, p.Valid); Number(b, p.Qy, p.Valid); Number(b, p.Qz, p.Valid); Number(b, p.Qw, p.Valid);
        }
        private static void Vector(StringBuilder b, Vector3 v, bool valid = true)
        { Number(b, v.x, valid); Number(b, v.y, valid); Number(b, v.z, valid); }
        private static void Quaternion(StringBuilder b, Quaternion q, bool valid = true)
        { Number(b, q.x, valid); Number(b, q.y, valid); Number(b, q.z, valid); Number(b, q.w, valid); }
        private static void Flag(StringBuilder b, bool value) => Text(b, value ? "true" : "false");
        private static void Empty(StringBuilder b, int count) => b.Append(',', count);
        private static bool Positive(double value) => value > 0 && EyeGeometryCodec.Finite(value);
        private static void Number(StringBuilder b, double value, bool valid = true)
        {
            b.Append(',');
            if (valid && EyeGeometryCodec.Finite(value)) b.Append(value.ToString("R", CultureInfo.InvariantCulture));
        }
        private static void Text(StringBuilder b, string value)
        {
            b.Append(',');
            if (string.IsNullOrEmpty(value)) return;
            value = value.Replace("\r", "\\r").Replace("\n", "\\n");
            if (value.IndexOf(',') >= 0 || value.IndexOf('"') >= 0)
                b.Append('"').Append(value.Replace("\"", "\"\"")).Append('"');
            else b.Append(value);
        }
    }
}
