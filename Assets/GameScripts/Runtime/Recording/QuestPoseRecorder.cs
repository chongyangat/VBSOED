using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace GameMain
{
    /// <summary>
    /// Writes Quest HMD poses observed by the manager to a session CSV. Source
    /// samples are de-duplicated by the sequence generated on Quest, while a
    /// sequence of zero remains a world-pose fallback for older/uninitialized clients.
    /// </summary>
    public sealed class QuestPoseRecorder : IDisposable
    {
        private const int FlushSampleInterval = 60;

        private const string CsvHeader =
            "序号,PC采集时间,PC时间戳(ms),录制相对时间(ms),Unity帧,网络对象ID," +
            "Quest位姿序号,Quest采样时间戳(ms),Quest采样时间戳-PC时钟域(ms)," +
            "Quest至PC观测延迟(ms),TrackingSpace位置X,TrackingSpace位置Y," +
            "TrackingSpace位置Z,TrackingSpace旋转X,TrackingSpace旋转Y," +
            "TrackingSpace旋转Z,Unity世界位置X,Unity世界位置Y,Unity世界位置Z," +
            "Unity世界旋转X,Unity世界旋转Y,Unity世界旋转Z,时钟同步有效," +
            "时钟同步状态,时钟偏移(ms),同步RTT(ms),同步年龄(ms)," +
            "偏移不确定度上界(ms),同步样本数," +
            "TrackingSpace四元数X,TrackingSpace四元数Y,TrackingSpace四元数Z," +
            "TrackingSpace四元数W,Unity世界四元数X,Unity世界四元数Y," +
            "Unity世界四元数Z,Unity世界四元数W";

        private readonly Dictionary<uint, uint> m_LastSequenceBySource =
            new Dictionary<uint, uint>();
        private readonly StringBuilder m_LineBuilder = new StringBuilder(512);

        private StreamWriter m_Writer;
        private string m_RecordingFilePath = string.Empty;
        private double m_RecordingStartedAtMs;
        private int m_RecordingIndex;
        private int m_SamplesSinceFlush;

        public bool IsRecording => m_Writer != null;

        public string RecordingFilePath => m_RecordingFilePath;

        public static string GetCsvHeader()
        {
            return CsvHeader;
        }

        public bool StartRecording(string filePath)
        {
            if (IsRecording)
            {
                Debug.LogWarning("[QuestPoseRecorder] A recording is already active.");
                return false;
            }

            if (string.IsNullOrWhiteSpace(filePath))
            {
                Debug.LogError("[QuestPoseRecorder] Recording path is empty.");
                return false;
            }

            try
            {
                string directoryPath = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(directoryPath))
                {
                    Directory.CreateDirectory(directoryPath);
                }

                m_Writer = new StreamWriter(filePath, false, Encoding.UTF8)
                {
                    AutoFlush = false
                };
                m_Writer.WriteLine(CsvHeader);

                m_RecordingFilePath = filePath;
                m_RecordingStartedAtMs = UDPClockSync.GetLocalUnixTimeMsD();
                m_RecordingIndex = 0;
                m_SamplesSinceFlush = 0;
                m_LastSequenceBySource.Clear();

                Debug.Log($"[QuestPoseRecorder] Recording started: {filePath}");
                return true;
            }
            catch (Exception exception)
            {
                CloseWriterAfterFailure();
                Debug.LogError(
                    $"[QuestPoseRecorder] Unable to start recording '{filePath}': " +
                    exception.Message);
                return false;
            }
        }

        public bool Record(UpdateHMDInfoEventArgs eventArgs)
        {
            if (eventArgs == null)
            {
                return false;
            }

            return RecordPose(
                eventArgs.SourceNetId,
                eventArgs.SampleSequence,
                eventArgs.QuestTimestampMs,
                eventArgs.TrackingSpacePosition,
                eventArgs.TrackingSpaceRotation,
                eventArgs.Position,
                eventArgs.Rotation,
                eventArgs.TrackingSpaceQuaternion,
                eventArgs.WorldQuaternion);
        }

        public bool RecordPose(
            uint sourceNetId,
            uint sampleSequence,
            double questTimestampMs,
            Vector3 trackingSpacePosition,
            Vector3 trackingSpaceRotation,
            Vector3 worldPosition,
            Vector3 worldRotation,
            Quaternion trackingSpaceQuaternion = default,
            Quaternion worldQuaternion = default)
        {
            if (!IsRecording)
            {
                return false;
            }

            if (!IsFinite(worldPosition)
                || !IsFinite(worldRotation)
                || !IsFinite(trackingSpacePosition)
                || !IsFinite(trackingSpaceRotation))
            {
                Debug.LogWarning("[QuestPoseRecorder] An invalid Quest pose was ignored.");
                return false;
            }

            // A non-zero sequence is generated on Quest and advances once per XR
            // sample. The manager event runs every frame, so suppress repeated views
            // of the same network sample. Zero remains a compatibility fallback.
            if (sampleSequence != 0)
            {
                if (m_LastSequenceBySource.TryGetValue(sourceNetId, out uint lastSequence)
                    && lastSequence == sampleSequence)
                {
                    return false;
                }
                m_LastSequenceBySource[sourceNetId] = sampleSequence;
            }

            try
            {
                double pcTimestampMs = UDPClockSync.GetLocalUnixTimeMsD();
                UDPClockSync.ClockSyncSnapshot sync = UDPClockSync.GetSnapshot();
                bool hasQuestTimestamp = IsFinite(questTimestampMs)
                    && questTimestampMs > 0d;
                bool canCompareClocks = hasQuestTimestamp && sync.IsReady;
                double questTimestampInPcClockMs = canCompareClocks
                    ? questTimestampMs - sync.ClockDiff
                    : double.NaN;
                double observedDelayMs = canCompareClocks
                    ? pcTimestampMs - questTimestampInPcClockMs
                    : double.NaN;

                m_RecordingIndex++;
                BuildCsvLine(
                    m_RecordingIndex,
                    DateTime.Now,
                    pcTimestampMs,
                    sourceNetId,
                    sampleSequence,
                    questTimestampMs,
                    questTimestampInPcClockMs,
                    observedDelayMs,
                    trackingSpacePosition,
                    trackingSpaceRotation,
                    worldPosition,
                    worldRotation,
                    trackingSpaceQuaternion,
                    worldQuaternion,
                    sync);
                m_Writer.WriteLine(m_LineBuilder.ToString());

                m_SamplesSinceFlush++;
                if (m_SamplesSinceFlush >= FlushSampleInterval)
                {
                    m_Writer.Flush();
                    m_SamplesSinceFlush = 0;
                }
                return true;
            }
            catch (Exception exception)
            {
                Debug.LogError(
                    "[QuestPoseRecorder] Unable to write Quest pose: " +
                    exception.Message);
                return false;
            }
        }

        public string StopRecording()
        {
            string filePath = m_RecordingFilePath;
            if (!IsRecording)
            {
                return filePath;
            }

            try
            {
                m_Writer.Flush();
                m_Writer.Close();
                m_Writer.Dispose();
                Debug.Log($"[QuestPoseRecorder] Recording stopped: {filePath}");
            }
            catch (Exception exception)
            {
                Debug.LogError(
                    $"[QuestPoseRecorder] Unable to close recording '{filePath}': " +
                    exception.Message);
            }
            finally
            {
                m_Writer = null;
                m_RecordingFilePath = string.Empty;
                m_LastSequenceBySource.Clear();
            }

            return filePath;
        }

        public void Dispose()
        {
            StopRecording();
        }

        private void BuildCsvLine(
            int index,
            DateTime pcCollectionTime,
            double pcTimestampMs,
            uint sourceNetId,
            uint sampleSequence,
            double questTimestampMs,
            double questTimestampInPcClockMs,
            double observedDelayMs,
            Vector3 trackingSpacePosition,
            Vector3 trackingSpaceRotation,
            Vector3 worldPosition,
            Vector3 worldRotation,
            Quaternion trackingSpaceQuaternion,
            Quaternion worldQuaternion,
            UDPClockSync.ClockSyncSnapshot sync)
        {
            m_LineBuilder.Clear();
            m_LineBuilder.Append(index).Append(',');
            m_LineBuilder.Append(pcCollectionTime.ToString(
                "yyyy-MM-dd HH:mm:ss.fff",
                CultureInfo.InvariantCulture)).Append(',');
            AppendDouble(m_LineBuilder, pcTimestampMs, "F3").Append(',');
            AppendDouble(
                m_LineBuilder,
                Math.Max(0d, pcTimestampMs - m_RecordingStartedAtMs),
                "F3").Append(',');
            m_LineBuilder.Append(Time.frameCount).Append(',');
            m_LineBuilder.Append(sourceNetId).Append(',');
            m_LineBuilder.Append(sampleSequence).Append(',');
            AppendPositiveDouble(m_LineBuilder, questTimestampMs, "F3").Append(',');
            AppendPositiveDouble(
                m_LineBuilder,
                questTimestampInPcClockMs,
                "F3").Append(',');
            AppendFiniteDouble(m_LineBuilder, observedDelayMs, "F3").Append(',');

            AppendVector3(m_LineBuilder, trackingSpacePosition);
            m_LineBuilder.Append(',');
            AppendVector3(m_LineBuilder, trackingSpaceRotation);
            m_LineBuilder.Append(',');
            AppendVector3(m_LineBuilder, worldPosition);
            m_LineBuilder.Append(',');
            AppendVector3(m_LineBuilder, worldRotation);
            m_LineBuilder.Append(',');

            m_LineBuilder.Append(sync.IsReady ? "true" : "false").Append(',');
            m_LineBuilder.Append(sync.State ?? string.Empty).Append(',');
            AppendDouble(m_LineBuilder, sync.ClockDiff, "F3").Append(',');
            AppendNonNegativeDouble(m_LineBuilder, sync.RoundTripTimeMs, "F3").Append(',');
            AppendNonNegativeDouble(m_LineBuilder, sync.AgeMs, "F1").Append(',');
            AppendNonNegativeDouble(
                m_LineBuilder,
                sync.OffsetUncertaintyMs,
                "F3").Append(',');
            m_LineBuilder.Append(sync.SampleCount).Append(',');

            AppendQuaternion(m_LineBuilder, trackingSpaceQuaternion);
            m_LineBuilder.Append(',');
            AppendQuaternion(m_LineBuilder, worldQuaternion);
        }

        private static StringBuilder AppendVector3(StringBuilder builder, Vector3 value)
        {
            AppendDouble(builder, value.x, "F6").Append(',');
            AppendDouble(builder, value.y, "F6").Append(',');
            return AppendDouble(builder, value.z, "F6");
        }

        private static StringBuilder AppendQuaternion(
            StringBuilder builder,
            Quaternion value)
        {
            if (!IsValidQuaternion(value))
            {
                // Preserve all four CSV columns while clearly marking a sample from
                // an older client that did not supply raw quaternion components.
                return builder.Append(",,,");
            }

            AppendFloat(builder, value.x).Append(',');
            AppendFloat(builder, value.y).Append(',');
            AppendFloat(builder, value.z).Append(',');
            return AppendFloat(builder, value.w);
        }

        private static StringBuilder AppendFloat(StringBuilder builder, float value)
        {
            return builder.Append(value.ToString("R", CultureInfo.InvariantCulture));
        }

        private static StringBuilder AppendDouble(
            StringBuilder builder,
            double value,
            string format)
        {
            return builder.Append(value.ToString(format, CultureInfo.InvariantCulture));
        }

        private static StringBuilder AppendFiniteDouble(
            StringBuilder builder,
            double value,
            string format)
        {
            if (!IsFinite(value))
            {
                return builder;
            }
            return AppendDouble(builder, value, format);
        }

        private static StringBuilder AppendPositiveDouble(
            StringBuilder builder,
            double value,
            string format)
        {
            return value > 0d
                ? AppendFiniteDouble(builder, value, format)
                : builder;
        }

        private static StringBuilder AppendNonNegativeDouble(
            StringBuilder builder,
            double value,
            string format)
        {
            return value >= 0d
                ? AppendFiniteDouble(builder, value, format)
                : builder;
        }

        private static bool IsFinite(Vector3 value)
        {
            return IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z);
        }

        private static bool IsFinite(Quaternion value)
        {
            return IsFinite(value.x)
                && IsFinite(value.y)
                && IsFinite(value.z)
                && IsFinite(value.w);
        }

        private static bool IsValidQuaternion(Quaternion value)
        {
            if (!IsFinite(value))
            {
                return false;
            }

            float sqrMagnitude = value.x * value.x
                + value.y * value.y
                + value.z * value.z
                + value.w * value.w;
            return IsFinite(sqrMagnitude) && sqrMagnitude > 0.000001f;
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private void CloseWriterAfterFailure()
        {
            try
            {
                m_Writer?.Dispose();
            }
            catch
            {
                // Preserve the original start-recording exception.
            }
            m_Writer = null;
            m_RecordingFilePath = string.Empty;
        }
    }
}
