using System;

namespace GameMain
{
    /// <summary>
    /// Shared message contract for manager-to-Quest mocap alignment controls.
    /// Payloads are carried by the existing NetSyncState Mirror channel.
    /// </summary>
    public static class MocapQuestAlignmentRemoteProtocol
    {
        public const int CurrentVersion = 1;
        public const string CommandStateName = "MocapQuestAlignmentCommand";
        public const string StatusStateName = "MocapQuestAlignmentStatus";
    }

    public enum MocapQuestAlignmentRemoteCommandType
    {
        RequestStatus = 0,
        Enable = 1,
        Disable = 2,
        ApplySingleCorrection = 3,
        SetMode = 4
    }

    public enum MocapQuestAlignmentRemoteMode
    {
        MonitorOnly = 0,
        SnapOnceOnEnable = 1,
        Continuous = 2
    }

    public enum MocapQuestAlignmentRemoteRuntimeStatus
    {
        Disabled = 0,
        ResolvingReferences = 1,
        WaitingForCalibration = 2,
        WaitingForRigidBody = 3,
        Monitoring = 4,
        Applying = 5,
        LargeCorrectionBlocked = 6,
        InvalidPose = 7
    }

    [Serializable]
    public sealed class MocapQuestAlignmentRemoteCommand
    {
        public int version = MocapQuestAlignmentRemoteProtocol.CurrentVersion;
        public int sequence;
        public int command;
        public int mode;

        public bool IsSupported =>
            version == MocapQuestAlignmentRemoteProtocol.CurrentVersion
            && Enum.IsDefined(
                typeof(MocapQuestAlignmentRemoteCommandType),
                command)
            && Enum.IsDefined(typeof(MocapQuestAlignmentRemoteMode), mode);
    }

    [Serializable]
    public sealed class MocapQuestAlignmentRemoteStatus
    {
        public int version = MocapQuestAlignmentRemoteProtocol.CurrentVersion;
        public int acknowledgedSequence;
        public bool available;
        public bool alignmentEnabled;
        public int mode;
        public int status;
        public bool hasValidCalibration;
        public int rigidBodyId;
        public int lastRigidBodyFrame;
        public float positionResidualMeters;
        public float yawResidualDegrees;
        public string reason = string.Empty;

        public bool IsSupported =>
            version == MocapQuestAlignmentRemoteProtocol.CurrentVersion;
    }
}
