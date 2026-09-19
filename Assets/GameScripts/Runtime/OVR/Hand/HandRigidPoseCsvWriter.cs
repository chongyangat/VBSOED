using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace GameMain
{
    public readonly struct HandRigidPoseRecordingResult
    {
        public HandRigidPoseRecordingResult(
            string csvPath,
            string summaryPath,
            long enqueued,
            long written,
            long queueDropped,
            bool complete)
        {
            CsvPath = csvPath;
            SummaryPath = summaryPath;
            Enqueued = enqueued;
            Written = written;
            QueueDropped = queueDropped;
            Complete = complete;
        }

        public string CsvPath { get; }
        public string SummaryPath { get; }
        public long Enqueued { get; }
        public long Written { get; }
        public long QueueDropped { get; }
        public bool Complete { get; }
    }

    /// <summary>
    /// PC-side bounded asynchronous writer. The Unity/Mirror main thread only
    /// copies a value struct into a pre-sized queue and never formats CSV.
    /// </summary>
    public sealed class HandRigidPoseCsvWriter : IDisposable
    {
        private const int DefaultQueueCapacity = 2048;
        private const int FlushRowInterval = 90;
        private const int FlushTimeIntervalMs = 750;
        private const int JoinTimeoutMs = 5000;

        public const int CsvColumnCount = 60;

        public const string CsvHeader =
            "questConnectionId,sessionId,sequence,apiAttemptIndex,hand," +
            "unityFrame,samplePhase,trackingEpoch,timestampEpoch," +
            "apiSuccess,isTracked,handConfidence,handScale," +
            "requestedTimeOvrS,sourceSampleTimeOvrS,readTimeOvrS," +
            "readTimeQuestUnixMs,readTimeValid,requestedTimeValid," +
            "requestedTimeQuestUnixMs,requestedTimePcMs," +
            "requestedPcTimeValid,sourceSampleTimeValid," +
            "sourceSampleTimeQuestUnixMs,sourceSampleTimePcMs," +
            "sourceSamplePcTimeValid,poseTimeOvrS,poseTimeQuestUnixMs," +
            "poseTimePcMs,poseTimeValid,posePcTimeValid," +
            "requestedMinusSampleMs,readMinusSampleMs,bridgeSpanMs," +
            "sourceSampleRepeated,timestampDiscontinuity,timestampSource," +
            "palmValid,palmPosX_m,palmPosY_m,palmPosZ_m," +
            "palmQuatX,palmQuatY,palmQuatZ,palmQuatW," +
            "wristValid,wristPosX_m,wristPosY_m,wristPosZ_m," +
            "wristQuatX,wristQuatY,wristQuatZ,wristQuatW," +
            "syncValid,clockDiffVrMinusPcMs,syncRttMs,syncAgeMs," +
            "offsetUncertaintyMs,syncSampleCount,queueDroppedBeforeRow";

        private readonly object m_QueueLock = new object();
        private readonly Dictionary<int, HandRigidPoseStatusMessage>
            m_QuestStatuses =
                new Dictionary<int, HandRigidPoseStatusMessage>();
        private readonly HashSet<int> m_StartedConnections =
            new HashSet<int>();

        private Queue<QueuedSample> m_Queue;
        private AutoResetEvent m_DataAvailable;
        private StreamWriter m_StreamWriter;
        private Thread m_WriteThread;
        private string m_CsvPath = string.Empty;
        private string m_SummaryPath = string.Empty;
        private uint m_SessionId;
        private int m_MaxQueuedSamples;
        private bool m_AcceptingSamples;
        private bool m_ThreadRunning;
        private bool m_IsRecording;
        private Exception m_WorkerFault;
        private bool m_FaultReported;
        private long m_NetworkReceivedCount;
        private long m_EnqueuedCount;
        private long m_WrittenCount;
        private long m_QueueDroppedCount;
        private long m_InterruptionCount;
        private bool m_InterruptionOpen;

        private struct QueuedSample
        {
            public int ConnectionId;
            public HandRigidPoseSample Sample;
        }

        public bool IsRecording
        {
            get
            {
                lock (m_QueueLock)
                {
                    return m_IsRecording;
                }
            }
        }

        public bool AcceptingSamples
        {
            get
            {
                lock (m_QueueLock)
                {
                    return m_AcceptingSamples;
                }
            }
        }

        public uint SessionId => m_SessionId;

        public bool StartRecording(
            string csvPath,
            uint sessionId,
            int maxQueuedSamples = DefaultQueueCapacity)
        {
            if (string.IsNullOrWhiteSpace(csvPath) ||
                maxQueuedSamples <= 0)
            {
                return false;
            }

            lock (m_QueueLock)
            {
                if (m_IsRecording)
                {
                    return false;
                }
            }

            FileStream fileStream = null;
            StreamWriter writer = null;
            try
            {
                string directory = Path.GetDirectoryName(csvPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                fileStream = new FileStream(
                    csvPath,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.Read,
                    65536,
                    FileOptions.SequentialScan);
                writer = new StreamWriter(
                    fileStream,
                    new UTF8Encoding(false),
                    65536)
                {
                    AutoFlush = false
                };
                fileStream = null; // ownership transferred to StreamWriter
                writer.WriteLine(CsvHeader);
                writer.Flush();

                lock (m_QueueLock)
                {
                    m_CsvPath = csvPath;
                    m_SummaryPath = Path.ChangeExtension(
                        csvPath,
                        ".summary.json");
                    m_SessionId = sessionId;
                    m_MaxQueuedSamples = maxQueuedSamples;
                    m_Queue = new Queue<QueuedSample>(maxQueuedSamples);
                    m_QuestStatuses.Clear();
                    m_StartedConnections.Clear();
                    m_DataAvailable = new AutoResetEvent(false);
                    m_StreamWriter = writer;
                    m_WorkerFault = null;
                    m_FaultReported = false;
                    m_NetworkReceivedCount = 0;
                    m_EnqueuedCount = 0;
                    m_WrittenCount = 0;
                    m_QueueDroppedCount = 0;
                    m_InterruptionCount = 0;
                    m_InterruptionOpen = false;
                    m_ThreadRunning = true;
                    m_AcceptingSamples = true;
                    m_IsRecording = true;
                    m_WriteThread = new Thread(WriteLoop)
                    {
                        IsBackground = true,
                        Name = "Hand Palm Wrist CSV Writer"
                    };
                    m_WriteThread.Start();
                }
                return true;
            }
            catch
            {
                writer?.Dispose();
                fileStream?.Dispose();
                lock (m_QueueLock)
                {
                    m_AcceptingSamples = false;
                    m_ThreadRunning = false;
                    m_IsRecording = false;
                    m_StreamWriter?.Dispose();
                    m_StreamWriter = null;
                    m_DataAvailable?.Dispose();
                    m_DataAvailable = null;
                }
                return false;
            }
        }

        public bool TryEnqueue(
            int connectionId,
            HandRigidPoseSample sample)
        {
            bool shouldSignal;
            lock (m_QueueLock)
            {
                if (!m_AcceptingSamples ||
                    !m_IsRecording ||
                    sample.SessionId != m_SessionId)
                {
                    return false;
                }

                m_NetworkReceivedCount++;
                m_StartedConnections.Add(connectionId);
                if (m_Queue.Count >= m_MaxQueuedSamples)
                {
                    m_QueueDroppedCount++;
                    return false;
                }

                sample.QueueDroppedBeforeRow = m_QueueDroppedCount;
                shouldSignal = m_Queue.Count == 0;
                m_Queue.Enqueue(new QueuedSample
                {
                    ConnectionId = connectionId,
                    Sample = sample
                });
                m_EnqueuedCount++;
            }

            if (shouldSignal)
            {
                m_DataAvailable.Set();
            }
            return true;
        }

        public void ReportQuestStatus(
            int connectionId,
            HandRigidPoseStatusMessage status)
        {
            lock (m_QueueLock)
            {
                if (!m_IsRecording || status.SessionId != m_SessionId)
                {
                    return;
                }
                if (status.Kind == HandRigidPoseStatusKind.Started ||
                    status.Kind == HandRigidPoseStatusKind.Active)
                {
                    m_StartedConnections.Add(connectionId);
                    m_InterruptionOpen = false;
                }
                else if (status.Kind == HandRigidPoseStatusKind.Resumed)
                {
                    m_StartedConnections.Add(connectionId);
                    if (!m_InterruptionOpen)
                    {
                        m_InterruptionCount++;
                    }
                    m_InterruptionOpen = false;
                }
                else if (status.Kind == HandRigidPoseStatusKind.Interrupted)
                {
                    if (!m_InterruptionOpen)
                    {
                        m_InterruptionCount++;
                    }
                    m_InterruptionOpen = true;
                }
                else if (status.Kind ==
                    HandRigidPoseStatusKind.StoppedByManager)
                {
                    m_QuestStatuses[connectionId] = status;
                }
            }
        }

        public bool TryConsumeFault(out Exception fault)
        {
            lock (m_QueueLock)
            {
                if (m_WorkerFault == null || m_FaultReported)
                {
                    fault = null;
                    return false;
                }

                m_FaultReported = true;
                fault = m_WorkerFault;
                return true;
            }
        }

        public HandRigidPoseRecordingResult StopRecording(
            bool normalStop = true)
        {
            Thread thread;
            AutoResetEvent dataAvailable;
            lock (m_QueueLock)
            {
                if (!m_IsRecording)
                {
                    return BuildResult(false);
                }

                m_AcceptingSamples = false;
                m_ThreadRunning = false;
                thread = m_WriteThread;
                dataAvailable = m_DataAvailable;
            }

            dataAvailable?.Set();
            bool joined = thread == null || thread.Join(JoinTimeoutMs);
            if (!joined)
            {
                // The worker still owns the StreamWriter. Deliberately keep all
                // resources alive rather than disposing them underneath it.
                return BuildResult(false);
            }

            Exception writerFault;
            lock (m_QueueLock)
            {
                writerFault = m_WorkerFault;
            }

            try
            {
                m_StreamWriter?.Flush();
                m_StreamWriter?.Dispose();
            }
            catch (Exception exception)
            {
                writerFault ??= exception;
                lock (m_QueueLock)
                {
                    m_WorkerFault ??= exception;
                }
            }
            finally
            {
                m_StreamWriter = null;
            }

            bool completedNormally = normalStop && writerFault == null;
            bool summaryComplete = WriteSummary(
                completedNormally,
                writerFault);

            lock (m_QueueLock)
            {
                m_IsRecording = false;
                m_WriteThread = null;
                m_DataAvailable?.Dispose();
                m_DataAvailable = null;
                m_Queue?.Clear();
            }
            return BuildResult(summaryComplete);
        }

        public void Dispose()
        {
            StopRecording(false);
        }

        private void WriteLoop()
        {
            var lineBuilder = new StringBuilder(1024);
            var lineBuffer = new CsvLineBuffer(m_StreamWriter);
            var flushTimer = Stopwatch.StartNew();
            int rowsSinceFlush = 0;
            try
            {
                while (true)
                {
                    if (!TryDequeue(out QueuedSample queuedSample))
                    {
                        lock (m_QueueLock)
                        {
                            if (!m_ThreadRunning && m_Queue.Count == 0)
                            {
                                break;
                            }
                        }
                        m_DataAvailable.WaitOne(250);
                        continue;
                    }

                    FormatCsvLine(
                        lineBuilder,
                        queuedSample.ConnectionId,
                        queuedSample.Sample);
                    lineBuffer.WriteLine(lineBuilder);
                    Interlocked.Increment(ref m_WrittenCount);
                    rowsSinceFlush++;

                    if (rowsSinceFlush >= FlushRowInterval ||
                        flushTimer.ElapsedMilliseconds >= FlushTimeIntervalMs)
                    {
                        m_StreamWriter.Flush();
                        rowsSinceFlush = 0;
                        flushTimer.Restart();
                    }
                }

                m_StreamWriter.Flush();
            }
            catch (Exception exception)
            {
                lock (m_QueueLock)
                {
                    m_WorkerFault = exception;
                    m_AcceptingSamples = false;
                    m_ThreadRunning = false;
                }
            }
        }

        private bool TryDequeue(out QueuedSample sample)
        {
            lock (m_QueueLock)
            {
                if (m_Queue != null && m_Queue.Count > 0)
                {
                    sample = m_Queue.Dequeue();
                    return true;
                }
            }

            sample = default;
            return false;
        }

        private static void FormatCsvLine(
            StringBuilder builder,
            int connectionId,
            HandRigidPoseSample sample)
        {
            builder.Clear();
            Append(builder, connectionId);
            Append(builder, sample.SessionId);
            Append(builder, sample.Sequence);
            Append(builder, sample.ApiAttemptIndex);
            Append(builder, sample.Hand == RecordedHand.Left ? "Left" : "Right");
            Append(builder, sample.UnityFrame);
            if (sample.SamplePhase == HandRigidPoseProtocol.LateUpdatePhase)
            {
                Append(builder, "LateUpdate");
            }
            else
            {
                AppendSeparator(builder);
                CsvFormatting.Append(builder, (int)sample.SamplePhase,
                    provider: CultureInfo.InvariantCulture);
            }
            Append(builder, sample.TrackingEpoch);
            Append(builder, sample.TimestampEpoch);
            Append(builder, sample.ApiSuccess);
            Append(builder, sample.IsTracked);
            Append(builder, sample.HandConfidence);
            AppendOptional(builder, sample.ApiSuccess, sample.HandScale, "F6");
            AppendOptional(builder, sample.RequestedTimeValid,
                sample.RequestedTimeOvrS, "F9");
            AppendOptional(builder, sample.SourceSampleTimeValid,
                sample.SourceSampleTimeOvrS, "F9");
            AppendOptional(builder, sample.ReadTimeValid,
                sample.ReadTimeOvrS, "F9");
            AppendOptional(builder, sample.ReadTimeValid,
                sample.ReadTimeQuestUnixMs, "F6");
            Append(builder, sample.ReadTimeValid);
            Append(builder, sample.RequestedTimeValid);
            AppendOptional(builder, sample.RequestedTimeValid,
                sample.RequestedTimeQuestUnixMs, "F6");
            AppendOptional(builder, sample.RequestedPcTimeValid,
                sample.RequestedTimePcMs, "F6");
            Append(builder, sample.RequestedPcTimeValid);
            Append(builder, sample.SourceSampleTimeValid);
            AppendOptional(builder, sample.SourceSampleTimeValid,
                sample.SourceSampleTimeQuestUnixMs, "F6");
            AppendOptional(builder, sample.SourceSamplePcTimeValid,
                sample.SourceSampleTimePcMs, "F6");
            Append(builder, sample.SourceSamplePcTimeValid);
            AppendOptional(builder, sample.PoseTimeValid,
                sample.PoseTimeOvrS, "F9");
            AppendOptional(builder, sample.PoseTimeValid,
                sample.PoseTimeQuestUnixMs, "F6");
            AppendOptional(builder, sample.PosePcTimeValid,
                sample.PoseTimePcMs, "F6");
            Append(builder, sample.PoseTimeValid);
            Append(builder, sample.PosePcTimeValid);
            AppendOptional(builder,
                sample.RequestedTimeValid && sample.SourceSampleTimeValid,
                sample.RequestedMinusSampleMs,
                "F3");
            AppendOptional(builder,
                sample.ReadTimeValid && sample.SourceSampleTimeValid,
                sample.ReadMinusSampleMs,
                "F3");
            AppendOptional(builder, sample.ReadTimeValid,
                sample.BridgeSpanMs, "F3");
            Append(builder, sample.SourceSampleRepeated);
            Append(builder, sample.TimestampDiscontinuity);
            Append(builder, TimestampSourceName(sample.TimestampSource));
            AppendPose(builder, sample.Palm);
            AppendPose(builder, sample.Wrist);
            Append(builder, sample.SyncValid);
            AppendOptional(builder,
                HandRigidPoseTime.IsFinite(sample.ClockDiffVrMinusPcMs),
                sample.ClockDiffVrMinusPcMs,
                "F6");
            AppendOptional(builder,
                HandRigidPoseTime.IsFinite(sample.SyncRttMs),
                sample.SyncRttMs,
                "F3");
            AppendOptional(builder,
                HandRigidPoseTime.IsFinite(sample.SyncAgeMs),
                sample.SyncAgeMs,
                "F3");
            AppendOptional(builder,
                HandRigidPoseTime.IsFinite(sample.OffsetUncertaintyMs),
                sample.OffsetUncertaintyMs,
                "F3");
            Append(builder, sample.SyncSampleCount);
            Append(builder, sample.QueueDroppedBeforeRow);
        }

        private static void AppendPose(
            StringBuilder builder,
            RigidPoseValue pose)
        {
            Append(builder, pose.Valid);
            AppendOptional(builder, pose.Valid, pose.Px, "F6");
            AppendOptional(builder, pose.Valid, pose.Py, "F6");
            AppendOptional(builder, pose.Valid, pose.Pz, "F6");
            AppendOptional(builder, pose.Valid, pose.Qx, "F9");
            AppendOptional(builder, pose.Valid, pose.Qy, "F9");
            AppendOptional(builder, pose.Valid, pose.Qz, "F9");
            AppendOptional(builder, pose.Valid, pose.Qw, "F9");
        }

        private static string TimestampSourceName(
            HandPoseTimestampSource source)
        {
            switch (source)
            {
                case HandPoseTimestampSource.RequestedTime:
                    return "RequestedTime";
                case HandPoseTimestampSource.ReadTimeFallback:
                    return "ReadTimeFallback";
                default:
                    return "Invalid";
            }
        }

        private static void AppendOptional(
            StringBuilder builder,
            bool valid,
            double value,
            string format)
        {
            AppendSeparator(builder);
            if (valid && HandRigidPoseTime.IsFinite(value))
            {
                CsvFormatting.Append(builder, value, format, CultureInfo.InvariantCulture);
            }
        }

        private static void AppendOptional(
            StringBuilder builder,
            bool valid,
            float value,
            string format)
        {
            AppendSeparator(builder);
            if (valid && !float.IsNaN(value) && !float.IsInfinity(value))
            {
                CsvFormatting.Append(builder, value, format, CultureInfo.InvariantCulture);
            }
        }

        private static void Append(StringBuilder builder, string value)
        {
            AppendSeparator(builder);
            builder.Append(value);
        }

        private static void Append(StringBuilder builder, bool value)
        {
            Append(builder, value ? "true" : "false");
        }

        private static void Append(StringBuilder builder, byte value)
        {
            AppendSeparator(builder);
            CsvFormatting.Append(builder, (int)value);
        }

        private static void Append(StringBuilder builder, int value)
        {
            AppendSeparator(builder);
            CsvFormatting.Append(builder, value);
        }

        private static void Append(StringBuilder builder, uint value)
        {
            AppendSeparator(builder);
            CsvFormatting.Append(builder, value);
        }

        private static void Append(StringBuilder builder, long value)
        {
            AppendSeparator(builder);
            CsvFormatting.Append(builder, value);
        }

        private static void Append(StringBuilder builder, ulong value)
        {
            AppendSeparator(builder);
            CsvFormatting.Append(builder, value);
        }

        private static void AppendSeparator(StringBuilder builder)
        {
            if (builder.Length > 0)
            {
                builder.Append(',');
            }
        }

        private bool WriteSummary(bool normalStop, Exception fault)
        {
            ulong questApiAttempts = 0;
            ulong questRowCandidates = 0;
            ulong questSamplesSent = 0;
            ulong questSendFailures = 0;
            ulong questTransportDropped = 0;
            int stopAcknowledgedConnections = 0;
            int reportedConnections;
            int startAcknowledgedConnections;
            long interruptionCount;
            lock (m_QueueLock)
            {
                reportedConnections = m_QuestStatuses.Count;
                startAcknowledgedConnections = m_StartedConnections.Count;
                interruptionCount = m_InterruptionCount;
                foreach (HandRigidPoseStatusMessage status
                         in m_QuestStatuses.Values)
                {
                    questApiAttempts += status.LeftApiAttempts +
                        status.RightApiAttempts;
                    questRowCandidates += status.LeftRowCandidates +
                        status.RightRowCandidates;
                    questSamplesSent += status.LeftSamplesSent +
                        status.RightSamplesSent;
                    questSendFailures += status.SendFailures;
                    questTransportDropped += status.TransportDroppedSamples;
                    if (!status.Recording)
                    {
                        stopAcknowledgedConnections++;
                    }
                }
            }

            long networkReceived = Interlocked.Read(
                ref m_NetworkReceivedCount);
            ulong networkMissing = questSamplesSent > (ulong)Math.Max(
                    networkReceived,
                    0L)
                ? questSamplesSent - (ulong)networkReceived
                : 0UL;
            long enqueued = Interlocked.Read(ref m_EnqueuedCount);
            long written = Interlocked.Read(ref m_WrittenCount);
            long queueDropped = Interlocked.Read(ref m_QueueDroppedCount);
            bool complete = normalStop &&
                fault == null &&
                startAcknowledgedConnections > 0 &&
                reportedConnections > 0 &&
                stopAcknowledgedConnections == reportedConnections &&
                interruptionCount == 0 &&
                questTransportDropped == 0 &&
                networkMissing == 0 &&
                queueDropped == 0 &&
                written == enqueued;

            try
            {
                using var summaryWriter = new StreamWriter(
                    m_SummaryPath,
                    false,
                    new UTF8Encoding(false));
                summaryWriter.WriteLine("{");
                WriteJsonNumber(summaryWriter, "protocolVersion",
                    HandRigidPoseProtocol.CurrentVersion, true);
                WriteJsonNumber(summaryWriter, "sessionId", m_SessionId, true);
                WriteJsonNumber(summaryWriter, "questApiAttempts",
                    questApiAttempts, true);
                WriteJsonNumber(summaryWriter, "questRowCandidates",
                    questRowCandidates, true);
                WriteJsonNumber(summaryWriter, "questSamplesSent",
                    questSamplesSent, true);
                WriteJsonNumber(summaryWriter, "networkSamplesReceived",
                    networkReceived, true);
                WriteJsonNumber(summaryWriter, "networkSamplesMissing",
                    networkMissing, true);
                WriteJsonNumber(summaryWriter, "questSendFailures",
                    questSendFailures, true);
                WriteJsonNumber(summaryWriter, "questTransportDropped",
                    questTransportDropped, true);
                WriteJsonNumber(summaryWriter, "pcEnqueued", enqueued, true);
                WriteJsonNumber(summaryWriter, "pcWritten", written, true);
                WriteJsonNumber(summaryWriter, "pcQueueDropped",
                    queueDropped, true);
                WriteJsonNumber(summaryWriter, "reportedConnections",
                    reportedConnections, true);
                WriteJsonNumber(summaryWriter, "startAcknowledgedConnections",
                    startAcknowledgedConnections, true);
                WriteJsonNumber(summaryWriter, "stopAcknowledgedConnections",
                    stopAcknowledgedConnections, true);
                WriteJsonNumber(summaryWriter, "interruptionCount",
                    interruptionCount, true);
                WriteJsonBoolean(summaryWriter, "normalStop", normalStop, true);
                WriteJsonBoolean(summaryWriter, "complete", complete, true);
                WriteJsonString(summaryWriter, "writerFault",
                    fault?.Message, true);
                WriteJsonString(summaryWriter, "coordinateSpace",
                    "QuestTrackingSpace", true);
                WriteJsonString(summaryWriter, "handedness",
                    "UnityLeftHanded", true);
                WriteJsonString(summaryWriter, "positionUnit", "metre", true);
                WriteJsonString(summaryWriter, "quaternionOrder", "xyzw", true);
                WriteJsonString(summaryWriter, "poseTimeMeaning",
                    "RequestedTime or ReadTimeFallback per timestampSource", true);
                WriteJsonString(summaryWriter, "clockDiffMeaning",
                    "Quest(VR) - PC", true);
                WriteJsonString(summaryWriter, "jointValidityMeaning",
                    "whole-hand tracked plus finite joint pose; not per-joint confidence",
                    true);
                WriteJsonString(summaryWriter, "sdkVersion",
                    "Meta XR 72.0.0", false);
                summaryWriter.WriteLine("}");
                return complete;
            }
            catch (Exception exception)
            {
                lock (m_QueueLock)
                {
                    m_WorkerFault ??= exception;
                }
                return false;
            }
        }

        private static void WriteJsonNumber(
            TextWriter writer,
            string name,
            object value,
            bool comma)
        {
            writer.Write("  \"");
            writer.Write(name);
            writer.Write("\": ");
            writer.Write(Convert.ToString(value, CultureInfo.InvariantCulture));
            writer.WriteLine(comma ? "," : string.Empty);
        }

        private static void WriteJsonBoolean(
            TextWriter writer,
            string name,
            bool value,
            bool comma)
        {
            writer.Write("  \"");
            writer.Write(name);
            writer.Write("\": ");
            writer.Write(value ? "true" : "false");
            writer.WriteLine(comma ? "," : string.Empty);
        }

        private static void WriteJsonString(
            TextWriter writer,
            string name,
            string value,
            bool comma)
        {
            writer.Write("  \"");
            writer.Write(name);
            writer.Write("\": ");
            if (value == null)
            {
                writer.Write("null");
            }
            else
            {
                writer.Write('"');
                writer.Write(EscapeJson(value));
                writer.Write('"');
            }
            writer.WriteLine(comma ? "," : string.Empty);
        }

        private static string EscapeJson(string value)
        {
            return value.Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\r", "\\r")
                .Replace("\n", "\\n");
        }

        private HandRigidPoseRecordingResult BuildResult(bool complete)
        {
            return new HandRigidPoseRecordingResult(
                m_CsvPath,
                m_SummaryPath,
                Interlocked.Read(ref m_EnqueuedCount),
                Interlocked.Read(ref m_WrittenCount),
                Interlocked.Read(ref m_QueueDroppedCount),
                complete);
        }
    }
}
