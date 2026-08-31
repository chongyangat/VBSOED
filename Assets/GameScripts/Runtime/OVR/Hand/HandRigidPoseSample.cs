using Mirror;

namespace GameMain
{
    public static class HandRigidPoseProtocol
    {
        public const int CurrentVersion = 2;
        public const byte LateUpdatePhase = 1;
    }

    public enum RecordedHand : byte
    {
        Left = 0,
        Right = 1
    }

    public enum HandPoseTimestampSource : byte
    {
        Invalid = 0,
        RequestedTime = 1,
        ReadTimeFallback = 2
    }

    public enum HandRigidPoseStatusKind : byte
    {
        Unavailable = 0,
        Started = 1,
        Active = 2,
        Resumed = 3,
        StoppedByManager = 4,
        Interrupted = 5,
        Rejected = 6
    }

    /// <summary>
    /// A pose expressed in Quest TrackingSpace after conversion to Unity's
    /// left-handed coordinates. Position is in metres and quaternion order is
    /// x, y, z, w.
    /// </summary>
    public struct RigidPoseValue
    {
        public bool Valid;
        public float Px;
        public float Py;
        public float Pz;
        public float Qx;
        public float Qy;
        public float Qz;
        public float Qw;
    }

    /// <summary>
    /// Pure-value snapshot. It deliberately contains no Transform, SDK array,
    /// or other Unity object reference, so it is safe to serialize and enqueue.
    /// Palm and Wrist always originate from the same Meta HandState query.
    /// </summary>
    public struct HandRigidPoseSample
    {
        public uint SessionId;
        public ulong Sequence;
        public ulong ApiAttemptIndex;
        public RecordedHand Hand;
        public int UnityFrame;
        public byte SamplePhase;
        public uint TrackingEpoch;
        public uint TimestampEpoch;

        public bool ApiSuccess;
        public bool IsTracked;
        // Normalized for compact transport: 0 = Low, 1 = High. Meta's native
        // enum value for High is not byte-sized and must not be truncated.
        public byte HandConfidence;
        public float HandScale;

        public double RequestedTimeOvrS;
        public double SourceSampleTimeOvrS;
        public double ReadTimeOvrS;
        public double ReadTimeQuestUnixMs;
        public bool ReadTimeValid;
        public bool RequestedTimeValid;
        public double RequestedTimeQuestUnixMs;
        public double RequestedTimePcMs;
        public bool RequestedPcTimeValid;
        public bool SourceSampleTimeValid;
        public double SourceSampleTimeQuestUnixMs;
        public double SourceSampleTimePcMs;
        public bool SourceSamplePcTimeValid;
        public double PoseTimeOvrS;
        public double PoseTimeQuestUnixMs;
        public double PoseTimePcMs;
        public bool PoseTimeValid;
        public bool PosePcTimeValid;
        public float RequestedMinusSampleMs;
        public float ReadMinusSampleMs;
        public float BridgeSpanMs;
        public bool SourceSampleRepeated;
        public bool TimestampDiscontinuity;
        public HandPoseTimestampSource TimestampSource;

        public RigidPoseValue Palm;
        public RigidPoseValue Wrist;

        public bool SyncValid;
        public double ClockDiffVrMinusPcMs;
        public double SyncRttMs;
        public double SyncAgeMs;
        public double OffsetUncertaintyMs;
        public int SyncSampleCount;

        // Assigned by the PC writer immediately before enqueueing.
        public long QueueDroppedBeforeRow;
    }

    public struct HandRigidPoseControlMessage : NetworkMessage
    {
        public int ProtocolVersion;
        public uint SessionId;
        public bool Recording;
        public bool RecordLeftHand;
        public bool RecordRightHand;
    }

    /// <summary>
    /// Fixed-size, allocation-free batch. Four rows remain below the transport
    /// MTU with the current schema while halving packet count for two-hand data.
    /// </summary>
    public struct HandRigidPoseBatchMessage : NetworkMessage
    {
        public int ProtocolVersion;
        public uint SessionId;
        public byte Count;
        public HandRigidPoseSample Sample0;
        public HandRigidPoseSample Sample1;
        public HandRigidPoseSample Sample2;
        public HandRigidPoseSample Sample3;
    }

    public struct HandRigidPoseStatusMessage : NetworkMessage
    {
        public int ProtocolVersion;
        public uint SessionId;
        public HandRigidPoseStatusKind Kind;
        public bool Available;
        public bool Recording;
        public ulong LeftApiAttempts;
        public ulong RightApiAttempts;
        public ulong LeftRowCandidates;
        public ulong RightRowCandidates;
        public ulong LeftSamplesSent;
        public ulong RightSamplesSent;
        public ulong SendFailures;
        public ulong TransportDroppedSamples;
        public string Reason;
    }

    public static class HandRigidPoseTime
    {
        public static bool TryMapQuestToPc(
            double questUnixMs,
            double clockDiffVrMinusPcMs,
            bool syncValid,
            out double pcUnixMs)
        {
            if (!syncValid ||
                !IsFinite(questUnixMs) ||
                !IsFinite(clockDiffVrMinusPcMs))
            {
                pcUnixMs = 0d;
                return false;
            }

            // UDPClockSync defines ClockDiff as Quest(VR) - PC.
            pcUnixMs = questUnixMs - clockDiffVrMinusPcMs;
            return IsFinite(pcUnixMs);
        }

        public static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }
}
