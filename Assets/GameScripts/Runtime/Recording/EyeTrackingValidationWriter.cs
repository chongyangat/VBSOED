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
    /// <summary>Session-owned bounded writer. All application reads, including invalid ones,
    /// remain in CSV; only the independent metrics module chooses its analysis window.</summary>
    public sealed class EyeTrackingValidationWriter : IDisposable
    {
        public const string Header = "schemaVersion,sessionId,sampleSequence,stage,elapsedSeconds,trialElapsedSeconds," +
            "trialIndex,targetIndex,repetition,targetOnsetOvrSeconds,targetUnityFrame,pcReceiveUnixMs,connectionId," +
            EyeGeometryCodec.CsvHeader + ",EyeSourceRepeated," +
            "TrackingWorldPositionX,TrackingWorldPositionY,TrackingWorldPositionZ," +
            "TrackingWorldRotationX,TrackingWorldRotationY,TrackingWorldRotationZ,TrackingWorldRotationW," +
            "TrackingWorldScaleX,TrackingWorldScaleY,TrackingWorldScaleZ," +
            "TargetPositionX,TargetPositionY,TargetPositionZ,TargetRotationX,TargetRotationY,TargetRotationZ,TargetRotationW," +
            "HeadReadQuestUnixMs,HeadReadOvrSeconds,HeadRawTimeOvrSeconds,HeadRenderTimeOvrSeconds," +
            "HeadRawValid,HeadRawX,HeadRawY,HeadRawZ,HeadRawQx,HeadRawQy,HeadRawQz,HeadRawQw," +
            "HeadRenderValid,HeadRenderX,HeadRenderY,HeadRenderZ,HeadRenderQx,HeadRenderQy,HeadRenderQz,HeadRenderQw," +
            "ClockSyncValid,ClockDiffVrMinusPcMs,SyncRttMs,SyncAgeMs,SyncUncertaintyMs,SyncSampleCount";
        private struct Row
        {
            public bool IsEvent;
            public string Event, Reason;
            public double PcTime;
            public int Connection;
            public ulong Sequence;
            public EyeTrackingValidationSample Sample;
        }
        private readonly object m_Gate = new object();
        private readonly Queue<Row> m_Queue = new Queue<Row>(256);
        private readonly AutoResetEvent m_Available = new AutoResetEvent(false);
        private readonly EyeTrackingValidationMetrics m_Metrics = new EyeTrackingValidationMetrics();
        private readonly uint m_Session;
        private readonly int m_ExpectedTrials;
        private readonly Thread m_Worker;
        private StreamWriter m_Data, m_Events;
        private bool m_Accepting = true, m_Stopping, m_Finished, m_Complete;
        private string m_Reason, m_Error;
        private long m_Dropped, m_Written;
        public string Error { get { lock (m_Gate) return m_Error; } }
        public long DroppedCount => Interlocked.Read(ref m_Dropped);
        public long WrittenSampleCount => Interlocked.Read(ref m_Written);
        public EyeTrackingValidationReport Report { get; private set; }

        public EyeTrackingValidationWriter(string folder, uint session, int expectedTrials)
        {
            if (session == 0 || expectedTrials < 1) throw new ArgumentOutOfRangeException(nameof(session));
            m_Session = session; m_ExpectedTrials = expectedTrials;
            try
            {
                m_Data = Create(Path.Combine(folder, EyeTrackingValidationProtocol.FileName));
                m_Events = Create(Path.Combine(folder, "events.csv"));
                m_Data.WriteLine(Header);
                m_Events.WriteLine("schemaVersion,sessionId,pcObservationUnixMs,lastReceivedSequence,event,reason");
                m_Data.Flush(); m_Events.Flush();
                m_Worker = new Thread(WriteLoop) { IsBackground = true, Name = "EyeTrackingValidationCsv" };
                m_Worker.Start();
            }
            catch
            {
                // Preserve the initiating error while independently releasing both
                // files; one failing Flush/Dispose must not strand the other handle.
                CloseFile(ref m_Data); CloseFile(ref m_Events);
                m_Available.Dispose(); throw;
            }
        }
        private static StreamWriter Create(string path) => new StreamWriter(
            new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 65536), new UTF8Encoding(false), 65536);
        public bool Enqueue(EyeTrackingValidationSample sample, int connection, double pcTime)
        {
            if (sample.Session != m_Session) return false;
            return EnqueueRow(new Row { Sample = sample, Connection = connection, PcTime = pcTime });
        }
        public bool EnqueueEvent(string name, string reason, double pcTime, ulong sequence) =>
            EnqueueRow(new Row { IsEvent = true, Event = name, Reason = reason, PcTime = pcTime, Sequence = sequence });
        private bool EnqueueRow(Row row)
        {
            lock (m_Gate)
            {
                if (!m_Accepting) return false;
                if (m_Queue.Count >= 8192)
                {
                    m_Dropped++; m_Error = "Validation writer queue overflow; file is incomplete.";
                    m_Accepting = false; m_Stopping = true; m_Complete = false;
                    m_Available.Set(); return false;
                }
                m_Queue.Enqueue(row); m_Available.Set(); return true;
            }
        }
        public bool Stop(string reason, bool completed)
        {
            lock (m_Gate)
            {
                m_Accepting = false;
                if (!m_Stopping) { m_Reason = reason; m_Complete = completed; }
                m_Stopping = true;
                if (!m_Finished) m_Available.Set();
            }
            if (!m_Worker.Join(5000))
            {
                lock (m_Gate) { m_Error = "Validation writer stop timed out; worker retains file ownership."; m_Complete = false; }
                return false;
            }
            return Error == null && DroppedCount == 0 && Report != null;
        }
        public void Dispose() => Stop("Disposed", false);
        private void WriteLoop()
        {
            var line = new StringBuilder(4096);
            var flush = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                while (true)
                {
                    Row row = default; bool hasRow, finish;
                    lock (m_Gate)
                    {
                        hasRow = m_Queue.Count > 0;
                        if (hasRow) row = m_Queue.Dequeue();
                        finish = m_Stopping && !hasRow;
                    }
                    if (finish) break;
                    if (!hasRow) { m_Available.WaitOne(100); continue; }
                    if (row.IsEvent) WriteEvent(row);
                    else
                    {
                        FormatSample(line, row.Sample, row.Connection, row.PcTime);
                        m_Data.WriteLine(line); Interlocked.Increment(ref m_Written);
                        m_Metrics.Observe(row.Sample);
                    }
                    if (flush.ElapsedMilliseconds >= 250) { m_Data.Flush(); m_Events.Flush(); flush.Restart(); }
                }
                WriteEvent(new Row { IsEvent = true, Event = "End", Reason = (m_Reason ?? "Stopped") +
                    "; written=" + WrittenSampleCount + "; dropped=" + DroppedCount + "; error=" + Error });
                m_Data.Flush(); m_Events.Flush(); m_Data.Dispose(); m_Events.Dispose();
                m_Data = m_Events = null;
                bool complete; lock (m_Gate) complete = m_Complete && m_Error == null && m_Dropped == 0;
                Report = m_Metrics.BuildReport(m_ExpectedTrials, complete);
            }
            catch (Exception e) { lock (m_Gate) { m_Error = e.Message; m_Complete = false; } }
            finally
            {
                CloseFile(ref m_Data); CloseFile(ref m_Events);
                lock (m_Gate) { m_Accepting = false; m_Finished = true; }
                m_Available.Dispose();
            }
        }
        private void CloseFile(ref StreamWriter file)
        {
            StreamWriter owned = file; file = null;
            try { owned?.Dispose(); }
            catch (Exception e) { lock (m_Gate) m_Error = (m_Error ?? "") + " Close: " + e.Message; }
        }
        private void WriteEvent(Row row) => m_Events.WriteLine(EyeTrackingValidationProtocol.Version + "," +
            m_Session + "," + (row.PcTime > 0 ? row.PcTime.ToString("R", CultureInfo.InvariantCulture) : "") + "," +
            row.Sequence + "," + Quote(row.Event) + "," + Quote(row.Reason));
        private static string Quote(string value) => "\"" + (value ?? "").Replace("\"", "\"\"") + "\"";
        public static void FormatSample(StringBuilder b, EyeTrackingValidationSample s, int connection, double pcTime)
        {
            var c = s.Capture;
            b.Clear(); b.Append(EyeTrackingValidationProtocol.Version);
            N(b, s.Session); b.Append(',').Append(s.Sequence.ToString(CultureInfo.InvariantCulture));
            b.Append(',').Append(s.Stage); N(b, s.Elapsed); N(b, s.TrialElapsed);
            N(b, s.TrialIndex); N(b, s.TargetIndex); N(b, s.Repetition);
            N(b, s.TargetOnsetOvrSeconds); N(b, s.TargetUnityFrame); N(b, pcTime); N(b, connection);
            EyeGeometryCodec.AppendCsv(b, c.Eye, EyeGeometryDecodeStatus.Valid, 0,
                "NewApplicationRead", c.SyncValid, c.ClockDiff);
            B(b, c.EyeSourceRepeated); V(b, c.TrackingWorldPosition); Q(b, c.TrackingWorldRotation);
            V(b, c.TrackingWorldScale); V(b, c.TargetPosition); Q(b, c.TargetRotation);
            N(b, c.HeadReadQuestMs); N(b, c.HeadReadOvrSeconds); N(b, c.HeadRawTimeOvrSeconds); N(b, c.HeadRenderTimeOvrSeconds);
            P(b, c.HeadRaw); P(b, c.HeadRender); B(b, c.SyncValid);
            N(b, c.ClockDiff); N(b, c.SyncRttMs); N(b, c.SyncAgeMs); N(b, c.SyncUncertaintyMs); N(b, c.SyncSampleCount);
        }
        private static void P(StringBuilder b, RigidPoseValue p)
        { B(b, p.Valid); N(b,p.Px,p.Valid); N(b,p.Py,p.Valid); N(b,p.Pz,p.Valid); N(b,p.Qx,p.Valid); N(b,p.Qy,p.Valid); N(b,p.Qz,p.Valid); N(b,p.Qw,p.Valid); }
        private static void V(StringBuilder b, Vector3 v) { N(b,v.x); N(b,v.y); N(b,v.z); }
        private static void Q(StringBuilder b, Quaternion q) { N(b,q.x); N(b,q.y); N(b,q.z); N(b,q.w); }
        private static void B(StringBuilder b, bool v) => b.Append(v ? ",true" : ",false");
        private static void N(StringBuilder b, double v, bool valid = true)
        { b.Append(','); if (valid && !double.IsNaN(v) && !double.IsInfinity(v)) b.Append(v.ToString("R", CultureInfo.InvariantCulture)); }
    }
}
