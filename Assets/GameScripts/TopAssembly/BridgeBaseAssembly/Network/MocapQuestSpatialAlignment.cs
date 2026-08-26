using System;
using System.IO;
using GameMain;
using Mirror;
using UnityEngine;

namespace VBSOED
{
    [Serializable]
    public sealed class MocapQuestAlignmentCalibrationData
    {
        public const int CurrentVersion = 1;

        public int version = CurrentVersion;
        public int rigidBodyId;
        public Vector3 rigidBodyToEyePosition;
        public Quaternion rigidBodyToEyeRotation = Quaternion.identity;
        public int sampleCount;
        public float positionRmsMeters;
        public float rotationRmsDegrees;
        public string calibratedAtUtc = string.Empty;
        public string method = string.Empty;

        public bool IsValidFor(int expectedRigidBodyId)
        {
            return version == CurrentVersion
                && rigidBodyId == expectedRigidBodyId
                && sampleCount > 0
                && MocapQuestAlignmentMath.IsFinite(rigidBodyToEyePosition)
                && MocapQuestAlignmentMath.IsValidRotation(rigidBodyToEyeRotation);
        }

        public Pose GetRigidBodyToEyePose()
        {
            return new Pose(rigidBodyToEyePosition, rigidBodyToEyeRotation);
        }
    }

    public static class MocapQuestAlignmentMath
    {
        public static Pose Multiply(Pose parentFromChild, Pose childFromTarget)
        {
            return new Pose(
                parentFromChild.position
                    + parentFromChild.rotation * childFromTarget.position,
                parentFromChild.rotation * childFromTarget.rotation);
        }

        public static Pose Inverse(Pose pose)
        {
            Quaternion inverseRotation = Quaternion.Inverse(pose.rotation);
            return new Pose(inverseRotation * -pose.position, inverseRotation);
        }

        public static Pose RelativeTo(Transform root, Transform target)
        {
            return new Pose(
                root.InverseTransformPoint(target.position),
                Quaternion.Inverse(root.rotation) * target.rotation);
        }

        public static Quaternion HorizontalRotation(Quaternion rotation)
        {
            if (!IsValidRotation(rotation))
            {
                return Quaternion.identity;
            }

            Vector3 forward = Vector3.ProjectOnPlane(rotation * Vector3.forward, Vector3.up);
            if (forward.sqrMagnitude < 0.0001f)
            {
                Vector3 right = Vector3.ProjectOnPlane(rotation * Vector3.right, Vector3.up);
                if (right.sqrMagnitude < 0.0001f)
                {
                    return Quaternion.identity;
                }
                forward = Vector3.Cross(right.normalized, Vector3.up);
            }

            return Quaternion.LookRotation(forward.normalized, Vector3.up);
        }

        public static bool TryCalculateAlignmentRootPose(
            Pose mocapEyeWorld,
            Pose questEyeInAlignmentSpace,
            bool applyVerticalPosition,
            float currentRootHeight,
            out Pose desiredRootWorld)
        {
            desiredRootWorld = new Pose(Vector3.zero, Quaternion.identity);
            if (!IsFinite(mocapEyeWorld.position)
                || !IsValidRotation(mocapEyeWorld.rotation)
                || !IsFinite(questEyeInAlignmentSpace.position)
                || !IsValidRotation(questEyeInAlignmentSpace.rotation))
            {
                return false;
            }

            Quaternion desiredRotation = HorizontalRotation(mocapEyeWorld.rotation)
                * Quaternion.Inverse(HorizontalRotation(questEyeInAlignmentSpace.rotation));
            Vector3 desiredPosition = mocapEyeWorld.position
                - desiredRotation * questEyeInAlignmentSpace.position;
            if (!applyVerticalPosition)
            {
                desiredPosition.y = currentRootHeight;
            }

            desiredRootWorld = new Pose(desiredPosition, desiredRotation);
            return IsFinite(desiredPosition) && IsValidRotation(desiredRotation);
        }

        public static bool IsFinite(Vector3 value)
        {
            return !float.IsNaN(value.x) && !float.IsInfinity(value.x)
                && !float.IsNaN(value.y) && !float.IsInfinity(value.y)
                && !float.IsNaN(value.z) && !float.IsInfinity(value.z);
        }

        public static bool IsValidRotation(Quaternion value)
        {
            if (float.IsNaN(value.x) || float.IsInfinity(value.x)
                || float.IsNaN(value.y) || float.IsInfinity(value.y)
                || float.IsNaN(value.z) || float.IsInfinity(value.z)
                || float.IsNaN(value.w) || float.IsInfinity(value.w))
            {
                return false;
            }

            float sqrMagnitude = value.x * value.x + value.y * value.y
                + value.z * value.z + value.w * value.w;
            return sqrMagnitude > 0.000001f
                && !float.IsNaN(sqrMagnitude)
                && !float.IsInfinity(sqrMagnitude);
        }
    }

    /// <summary>
    /// Registers the Quest SLAM tracking space to the Nokov motion-capture world.
    /// The component is bootstrapped on Quest but starts with alignment disabled.
    /// It owns a parent above the camera rig and never writes TrackingSpace directly.
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(1000)]
    public sealed class MocapQuestSpatialAlignment : MonoBehaviour
    {
        public enum AlignmentMode
        {
            MonitorOnly,
            SnapOnceOnEnable,
            Continuous
        }

        public enum AlignmentStatus
        {
            Disabled,
            ResolvingReferences,
            WaitingForCalibration,
            WaitingForRigidBody,
            Monitoring,
            Applying,
            LargeCorrectionBlocked,
            InvalidPose
        }

        private const string BootstrapObjectName = "[MocapQuest] Spatial Alignment";
        private const string AlignmentRootName = "[MocapQuest] QuestAlignmentRoot";
        private const string CalibrationDirectoryName = "MocapQuestAlignment";
        private const string CalibrationFileName = "calibration.json";
        private const string RigidBodyIdPreference = "MocapQuestAlignment.RigidBodyId";
        private const float RemoteStatusPublishInterval = 0.5f;

        public static MocapQuestSpatialAlignment Instance { get; private set; }

        [Header("Independent Control")]
        [Tooltip("Master switch. It is intentionally false by default for A/B testing.")]
        [SerializeField] private bool m_AlignmentEnabled;
        [SerializeField] private AlignmentMode m_Mode = AlignmentMode.MonitorOnly;
        [SerializeField] private bool m_RestoreOriginalRootPoseWhenDisabled;

        [Header("Pose Sources")]
        [SerializeField] private StreamingClient m_StreamingClient;
        [SerializeField] private int m_RigidBodyId;
        [SerializeField] private Transform m_CenterEyeAnchor;
        [Tooltip("The complete Quest rig that will be parented below QuestAlignmentRoot.")]
        [SerializeField] private Transform m_QuestRigRoot;
        [SerializeField] private Transform m_AlignmentRoot;
        [SerializeField] private OVRTrackingResetKeeper m_TrackingResetKeeper;

        [Header("Sample Validation")]
        [Min(0.01f)]
        [SerializeField] private float m_MaxRigidBodySampleAge = 0.15f;

        [Header("Correction")]
        [SerializeField] private bool m_ApplyVerticalPosition = true;
        [Min(0f)]
        [SerializeField] private float m_PositionDeadband = 0.01f;
        [Min(0f)]
        [SerializeField] private float m_YawDeadband = 0.5f;
        [Min(0.01f)]
        [SerializeField] private float m_SmoothingTime = 1f;
        [Min(0.01f)]
        [SerializeField] private float m_MaxPositionCorrectionSpeed = 0.08f;
        [Min(0.1f)]
        [SerializeField] private float m_MaxYawCorrectionSpeed = 8f;
        [SerializeField] private bool m_BlockLargeContinuousCorrection = true;
        [Min(0.01f)]
        [SerializeField] private float m_LargePositionCorrection = 0.25f;
        [Min(1f)]
        [SerializeField] private float m_LargeYawCorrection = 15f;

        [Header("Diagnostics (Read Only)")]
        [SerializeField] private AlignmentStatus m_Status = AlignmentStatus.Disabled;
        [SerializeField] private float m_LastPositionResidual;
        [SerializeField] private float m_LastYawResidual;
        [SerializeField] private int m_LastRigidBodyFrame;
        [SerializeField] private string m_LastStatusReason = string.Empty;

        private MocapQuestAlignmentCalibrationData m_Calibration;
        private Pose m_OriginalAlignmentRootPose;
        private bool m_HasOriginalAlignmentRootPose;
        private bool m_SnapPending;
        private bool m_ForceSingleCorrection;
        private float m_NextReferenceResolveTime;
        private float m_NextWarningTime;
        private float m_NextRemoteStatusPublishTime;
        private bool m_RemoteEventSubscribed;

        public bool AlignmentEnabled => m_AlignmentEnabled;
        public AlignmentMode Mode => m_Mode;
        public AlignmentStatus Status => m_Status;
        public float LastPositionResidual => m_LastPositionResidual;
        public float LastYawResidual => m_LastYawResidual;
        public string LastStatusReason => m_LastStatusReason;
        public int RigidBodyId => m_RigidBodyId;
        public bool HasValidCalibration => m_Calibration != null
            && m_Calibration.IsValidFor(m_RigidBodyId);
        public MocapQuestAlignmentCalibrationData Calibration => m_Calibration;

        public static string CalibrationFilePath => Path.Combine(
            Application.persistentDataPath,
            CalibrationDirectoryName,
            CalibrationFileName);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void BootstrapOnQuest()
        {
#if ENABLED_MOTION_CAP_AVATAR && !MANAGER_SERVER
            MocapQuestSpatialAlignment existing = FindObjectOfType<MocapQuestSpatialAlignment>(true);
            if (existing != null)
            {
                if (FindObjectOfType<MocapQuestPreCalibrationProtocol>(true) == null)
                {
                    existing.gameObject.AddComponent<MocapQuestPreCalibrationProtocol>();
                }
                return;
            }

            GameObject host = new GameObject(BootstrapObjectName);
            DontDestroyOnLoad(host);
            host.AddComponent<MocapQuestSpatialAlignment>();
            host.AddComponent<MocapQuestPreCalibrationProtocol>();
#endif
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(this);
                return;
            }

            Instance = this;
            if (PlayerPrefs.HasKey(RigidBodyIdPreference))
            {
                m_RigidBodyId = PlayerPrefs.GetInt(RigidBodyIdPreference);
            }
            LoadCalibration();
        }

        private void OnEnable()
        {
            SubscribeRemoteControl();
        }

        private void OnDisable()
        {
            UnsubscribeRemoteControl();
        }

        private void OnDestroy()
        {
            UnsubscribeRemoteControl();
            if (Instance == this)
            {
                Instance = null;
            }
        }

        private void OnValidate()
        {
            m_MaxRigidBodySampleAge = Mathf.Max(0.01f, m_MaxRigidBodySampleAge);
            m_PositionDeadband = Mathf.Max(0f, m_PositionDeadband);
            m_YawDeadband = Mathf.Max(0f, m_YawDeadband);
            m_SmoothingTime = Mathf.Max(0.01f, m_SmoothingTime);
            m_MaxPositionCorrectionSpeed = Mathf.Max(0.01f, m_MaxPositionCorrectionSpeed);
            m_MaxYawCorrectionSpeed = Mathf.Max(0.1f, m_MaxYawCorrectionSpeed);
            m_LargePositionCorrection = Mathf.Max(0.01f, m_LargePositionCorrection);
            m_LargeYawCorrection = Mathf.Max(1f, m_LargeYawCorrection);
        }

        private void Update()
        {
            PublishRemoteStatus(false, 0);
        }

        public void SetMode(AlignmentMode mode)
        {
            m_Mode = mode;
            m_SnapPending = m_AlignmentEnabled && mode == AlignmentMode.SnapOnceOnEnable;
        }

        public void SetRigidBodyId(int rigidBodyId)
        {
            if (m_RigidBodyId == rigidBodyId)
            {
                return;
            }

            m_RigidBodyId = rigidBodyId;
            PlayerPrefs.SetInt(RigidBodyIdPreference, rigidBodyId);
            PlayerPrefs.Save();
            UpdateStatus(AlignmentStatus.WaitingForCalibration,
                $"Rigid-body ID changed to {rigidBodyId}; matching calibration is required.");
        }

        [ContextMenu("Alignment/Enable")]
        public void EnableAlignment()
        {
            SetAlignmentEnabled(true);
        }

        [ContextMenu("Alignment/Disable")]
        public void DisableAlignment()
        {
            SetAlignmentEnabled(false);
        }

        public void SetAlignmentEnabled(bool enabled)
        {
            if (m_AlignmentEnabled == enabled)
            {
                return;
            }

            m_AlignmentEnabled = enabled;
            m_ForceSingleCorrection = false;
            m_SnapPending = enabled && m_Mode == AlignmentMode.SnapOnceOnEnable;

            if (!enabled)
            {
                if (m_RestoreOriginalRootPoseWhenDisabled
                    && m_HasOriginalAlignmentRootPose
                    && m_AlignmentRoot != null)
                {
                    m_AlignmentRoot.SetPositionAndRotation(
                        m_OriginalAlignmentRootPose.position,
                        m_OriginalAlignmentRootPose.rotation);
                    NotifyTrackingKeeper();
                }
                UpdateStatus(AlignmentStatus.Disabled, "Alignment disabled by operator.");
            }
        }

        [ContextMenu("Alignment/Apply One Correction")]
        public void ApplySingleCorrection()
        {
            m_AlignmentEnabled = true;
            m_ForceSingleCorrection = true;
        }

        public bool SetCalibration(
            MocapQuestAlignmentCalibrationData calibration,
            bool saveToDisk)
        {
            if (calibration == null || !calibration.IsValidFor(m_RigidBodyId))
            {
                Debug.LogError(
                    "[MocapQuestAlignment] Rejected invalid or mismatched calibration.",
                    this);
                return false;
            }

            m_Calibration = calibration;
            if (saveToDisk && !SaveCalibration())
            {
                return false;
            }

            UpdateStatus(AlignmentStatus.Monitoring,
                $"Calibration loaded ({calibration.sampleCount} samples, "
                + $"position RMS={calibration.positionRmsMeters:F4}m, "
                + $"rotation RMS={calibration.rotationRmsDegrees:F2}deg).");
            return true;
        }

        public bool TryGetMocapRigidBodyPose(
            out Pose rigidBodyWorld,
            out int frameNumber,
            out string failureReason)
        {
            rigidBodyWorld = new Pose(Vector3.zero, Quaternion.identity);
            frameNumber = 0;
            failureReason = string.Empty;

            if (!TryResolveStreamingClient())
            {
                failureReason = "Nokov StreamingClient is unavailable.";
                return false;
            }

            if (!m_StreamingClient.TryGetLatestRigidBodyPose(
                    m_RigidBodyId,
                    out NokovPose pose,
                    out NokovHiResTimer.Timestamp timestamp,
                    out bool isTracked,
                    out frameNumber))
            {
                failureReason = "The configured rigid body has not produced a sample.";
                return false;
            }

            if (!isTracked)
            {
                failureReason = "The configured rigid body is not currently tracked.";
                return false;
            }

            float sampleAge = timestamp.AgeSeconds;
            if (sampleAge < 0f || sampleAge > m_MaxRigidBodySampleAge)
            {
                failureReason = "The configured rigid-body sample is stale.";
                return false;
            }

            if (pose == null
                || !MocapQuestAlignmentMath.IsFinite(pose.Position)
                || !MocapQuestAlignmentMath.IsValidRotation(pose.Orientation))
            {
                failureReason = "Rigid body sample contains an invalid pose.";
                return false;
            }

            rigidBodyWorld = new Pose(pose.Position, pose.Orientation);
            return true;
        }

        public bool TryGetCurrentEyeWorldPose(out Pose eyeWorld, out string failureReason)
        {
            eyeWorld = new Pose(Vector3.zero, Quaternion.identity);
            failureReason = string.Empty;
            if (!EnsureQuestReferences())
            {
                failureReason = "Quest rig or CenterEyeAnchor is unavailable.";
                return false;
            }

            if (!MocapQuestAlignmentMath.IsFinite(m_CenterEyeAnchor.position)
                || !MocapQuestAlignmentMath.IsValidRotation(m_CenterEyeAnchor.rotation))
            {
                failureReason = "CenterEyeAnchor contains an invalid pose.";
                return false;
            }

            eyeWorld = new Pose(m_CenterEyeAnchor.position, m_CenterEyeAnchor.rotation);
            return true;
        }

        private void LateUpdate()
        {
            if (!m_AlignmentEnabled)
            {
                if (m_Status != AlignmentStatus.Disabled)
                {
                    UpdateStatus(AlignmentStatus.Disabled, "Alignment is off.");
                }
                return;
            }

            if (!EnsureQuestReferences())
            {
                UpdateStatus(AlignmentStatus.ResolvingReferences,
                    "Waiting for Quest rig and CenterEyeAnchor.");
                return;
            }

            if (!HasValidCalibration)
            {
                UpdateStatus(AlignmentStatus.WaitingForCalibration,
                    "No valid calibration exists for the configured rigid body.");
                return;
            }

            if (!TryGetMocapRigidBodyPose(
                    out Pose rigidBodyWorld,
                    out int frameNumber,
                    out string failureReason))
            {
                UpdateStatus(AlignmentStatus.WaitingForRigidBody, failureReason);
                WarnRateLimited(failureReason);
                return;
            }

            m_LastRigidBodyFrame = frameNumber;
            Pose mocapEyeWorld = MocapQuestAlignmentMath.Multiply(
                rigidBodyWorld,
                m_Calibration.GetRigidBodyToEyePose());
            Pose questEyeLocal = MocapQuestAlignmentMath.RelativeTo(
                m_AlignmentRoot,
                m_CenterEyeAnchor);
            if (!MocapQuestAlignmentMath.TryCalculateAlignmentRootPose(
                    mocapEyeWorld,
                    questEyeLocal,
                    m_ApplyVerticalPosition,
                    m_AlignmentRoot.position.y,
                    out Pose desiredRootWorld))
            {
                UpdateStatus(AlignmentStatus.InvalidPose,
                    "Unable to calculate a finite alignment-root pose.");
                return;
            }

            Vector3 positionDelta = mocapEyeWorld.position - m_CenterEyeAnchor.position;
            if (!m_ApplyVerticalPosition)
            {
                positionDelta.y = 0f;
            }
            m_LastPositionResidual = positionDelta.magnitude;
            m_LastYawResidual = Quaternion.Angle(
                MocapQuestAlignmentMath.HorizontalRotation(m_CenterEyeAnchor.rotation),
                MocapQuestAlignmentMath.HorizontalRotation(mocapEyeWorld.rotation));

            bool explicitSnap = m_ForceSingleCorrection || m_SnapPending;
            bool shouldApplyContinuously = m_Mode == AlignmentMode.Continuous;
            if (!explicitSnap && !shouldApplyContinuously)
            {
                UpdateStatus(AlignmentStatus.Monitoring,
                    "Monitor-only mode; inspect the numeric residual fields.");
                return;
            }

            if (!explicitSnap
                && m_BlockLargeContinuousCorrection
                && (m_LastPositionResidual >= m_LargePositionCorrection
                    || m_LastYawResidual >= m_LargeYawCorrection))
            {
                UpdateStatus(AlignmentStatus.LargeCorrectionBlocked,
                    "Large correction blocked; operator must request a single correction.");
                return;
            }

            if (!explicitSnap
                && m_LastPositionResidual <= m_PositionDeadband
                && m_LastYawResidual <= m_YawDeadband)
            {
                UpdateStatus(AlignmentStatus.Monitoring,
                    "Residual is inside the configured deadband.");
                return;
            }

            Pose nextRootWorld = explicitSnap
                ? desiredRootWorld
                : CalculateSmoothedRootPose(desiredRootWorld, Time.unscaledDeltaTime);
            m_AlignmentRoot.SetPositionAndRotation(
                nextRootWorld.position,
                nextRootWorld.rotation);
            NotifyTrackingKeeper();

            m_ForceSingleCorrection = false;
            m_SnapPending = false;
            UpdateStatus(AlignmentStatus.Applying,
                explicitSnap
                    ? "Operator-requested alignment correction applied."
                    : "Continuous correction applied.");
        }

        private Pose CalculateSmoothedRootPose(Pose desiredRootWorld, float deltaTime)
        {
            float safeDeltaTime = Mathf.Max(0f, deltaTime);
            float blend = 1f - Mathf.Exp(-safeDeltaTime / m_SmoothingTime);

            Vector3 blendedPosition = Vector3.Lerp(
                m_AlignmentRoot.position,
                desiredRootWorld.position,
                blend);
            Vector3 nextPosition = Vector3.MoveTowards(
                m_AlignmentRoot.position,
                blendedPosition,
                m_MaxPositionCorrectionSpeed * safeDeltaTime);

            Quaternion blendedRotation = Quaternion.Slerp(
                m_AlignmentRoot.rotation,
                desiredRootWorld.rotation,
                blend);
            Quaternion nextRotation = Quaternion.RotateTowards(
                m_AlignmentRoot.rotation,
                blendedRotation,
                m_MaxYawCorrectionSpeed * safeDeltaTime);
            return new Pose(nextPosition, nextRotation);
        }

        private bool EnsureQuestReferences()
        {
            if (m_CenterEyeAnchor != null
                && m_QuestRigRoot != null
                && m_AlignmentRoot != null)
            {
                return true;
            }

            if (Time.unscaledTime < m_NextReferenceResolveTime)
            {
                return false;
            }
            m_NextReferenceResolveTime = Time.unscaledTime + 1f;

            if (m_CenterEyeAnchor == null)
            {
                GameObject eyeObject = GameObject.Find(
                    "UserClient/[BuildingBlock] Camera Rig/TrackingSpace/CenterEyeAnchor");
                m_CenterEyeAnchor = eyeObject != null
                    ? eyeObject.transform
                    : FindSceneTransformByName("CenterEyeAnchor");
            }

            if (m_QuestRigRoot == null && m_CenterEyeAnchor != null)
            {
                GameObject rigObject = GameObject.Find("UserClient/[BuildingBlock] Camera Rig");
                m_QuestRigRoot = rigObject != null
                    ? rigObject.transform
                    : FindDirectChildUnderNamedAncestor(m_CenterEyeAnchor, "UserClient");
            }

            if (m_TrackingResetKeeper == null)
            {
                m_TrackingResetKeeper = FindObjectOfType<OVRTrackingResetKeeper>(true);
            }

            if (m_AlignmentRoot == null && m_QuestRigRoot != null)
            {
                CreateAlignmentRoot();
            }

            return m_CenterEyeAnchor != null
                && m_QuestRigRoot != null
                && m_AlignmentRoot != null;
        }

        private bool TryResolveStreamingClient()
        {
            if (m_StreamingClient != null)
            {
                return true;
            }
            m_StreamingClient = FindObjectOfType<StreamingClient>(true);
            return m_StreamingClient != null;
        }

        private void CreateAlignmentRoot()
        {
            Transform originalParent = m_QuestRigRoot.parent;
            GameObject rootObject = new GameObject(AlignmentRootName);
            m_AlignmentRoot = rootObject.transform;
            m_AlignmentRoot.SetParent(originalParent, false);
            m_AlignmentRoot.SetPositionAndRotation(
                m_QuestRigRoot.position,
                m_QuestRigRoot.rotation);
            m_QuestRigRoot.SetParent(m_AlignmentRoot, true);

            m_OriginalAlignmentRootPose = new Pose(
                m_AlignmentRoot.position,
                m_AlignmentRoot.rotation);
            m_HasOriginalAlignmentRootPose = true;
            Debug.Log(
                $"[MocapQuestAlignment] Created {AlignmentRootName} above "
                + $"'{m_QuestRigRoot.name}'. Alignment remains disabled until requested.",
                this);
        }

        private void NotifyTrackingKeeper()
        {
            if (m_TrackingResetKeeper == null)
            {
                m_TrackingResetKeeper = FindObjectOfType<OVRTrackingResetKeeper>(true);
            }
            m_TrackingResetKeeper?.NotifyExternalAlignmentApplied();
        }

        private bool SaveCalibration()
        {
            try
            {
                string directory = Path.GetDirectoryName(CalibrationFilePath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }
                File.WriteAllText(CalibrationFilePath, JsonUtility.ToJson(m_Calibration, true));
                Debug.Log(
                    $"[MocapQuestAlignment] Calibration saved to '{CalibrationFilePath}'.",
                    this);
                return true;
            }
            catch (Exception exception)
            {
                Debug.LogError(
                    $"[MocapQuestAlignment] Unable to save calibration: {exception.Message}",
                    this);
                return false;
            }
        }

        private bool LoadCalibration()
        {
            if (!File.Exists(CalibrationFilePath))
            {
                return false;
            }

            try
            {
                MocapQuestAlignmentCalibrationData data = JsonUtility.FromJson<
                    MocapQuestAlignmentCalibrationData>(File.ReadAllText(CalibrationFilePath));
                if (data == null || !data.IsValidFor(m_RigidBodyId))
                {
                    Debug.LogWarning(
                        $"[MocapQuestAlignment] Calibration file does not match rigid body "
                        + $"{m_RigidBodyId}; pre-calibration is required.",
                        this);
                    return false;
                }

                m_Calibration = data;
                Debug.Log(
                    $"[MocapQuestAlignment] Loaded calibration from '{CalibrationFilePath}'.",
                    this);
                return true;
            }
            catch (Exception exception)
            {
                Debug.LogError(
                    $"[MocapQuestAlignment] Unable to load calibration: {exception.Message}",
                    this);
                return false;
            }
        }

        private void UpdateStatus(AlignmentStatus status, string reason)
        {
            m_Status = status;
            m_LastStatusReason = reason ?? string.Empty;
        }

        private void SubscribeRemoteControl()
        {
#if ENABLED_MOTION_CAP_AVATAR && !MANAGER_SERVER
            if (m_RemoteEventSubscribed || Instance != this)
            {
                return;
            }

            GameModule.Event.Subscribe(
                NetSyncStateChangedEventArgs.EventId,
                OnRemoteControlCommand);
            m_RemoteEventSubscribed = true;
#endif
        }

        private void UnsubscribeRemoteControl()
        {
#if ENABLED_MOTION_CAP_AVATAR && !MANAGER_SERVER
            if (!m_RemoteEventSubscribed)
            {
                return;
            }

            GameModule.Event.Unsubscribe(
                NetSyncStateChangedEventArgs.EventId,
                OnRemoteControlCommand);
            m_RemoteEventSubscribed = false;
#endif
        }

        private void OnRemoteControlCommand(
            object sender,
            GameFramework.Event.GameEventArgs eventArgs)
        {
#if ENABLED_MOTION_CAP_AVATAR && !MANAGER_SERVER
            var changed = eventArgs as NetSyncStateChangedEventArgs;
            if (changed == null
                || changed.StateName
                    != MocapQuestAlignmentRemoteProtocol.CommandStateName)
            {
                return;
            }

            MocapQuestAlignmentRemoteCommand command;
            try
            {
                command = JsonUtility.FromJson<MocapQuestAlignmentRemoteCommand>(
                    changed.State);
            }
            catch (Exception exception)
            {
                Debug.LogWarning(
                    $"[MocapQuestAlignment] Invalid remote command JSON: "
                    + exception.Message,
                    this);
                return;
            }

            if (command == null || !command.IsSupported)
            {
                Debug.LogWarning(
                    "[MocapQuestAlignment] Unsupported remote command ignored.",
                    this);
                return;
            }

            AlignmentMode requestedMode = ToLocalMode(
                (MocapQuestAlignmentRemoteMode)command.mode);
            switch ((MocapQuestAlignmentRemoteCommandType)command.command)
            {
                case MocapQuestAlignmentRemoteCommandType.RequestStatus:
                    break;

                case MocapQuestAlignmentRemoteCommandType.Enable:
                    SetMode(requestedMode);
                    EnableAlignment();
                    break;

                case MocapQuestAlignmentRemoteCommandType.Disable:
                    DisableAlignment();
                    break;

                case MocapQuestAlignmentRemoteCommandType.ApplySingleCorrection:
                    SetMode(requestedMode);
                    ApplySingleCorrection();
                    break;

                case MocapQuestAlignmentRemoteCommandType.SetMode:
                    SetMode(requestedMode);
                    break;
            }

            Debug.Log(
                $"[MocapQuestAlignment] Remote command received: "
                + $"{(MocapQuestAlignmentRemoteCommandType)command.command}, "
                + $"mode={requestedMode}, sequence={command.sequence}.",
                this);
            PublishRemoteStatus(true, command.sequence);
#endif
        }

        private void PublishRemoteStatus(bool force, int acknowledgedSequence)
        {
#if ENABLED_MOTION_CAP_AVATAR && !MANAGER_SERVER
            if (!force && Time.unscaledTime < m_NextRemoteStatusPublishTime)
            {
                return;
            }

            m_NextRemoteStatusPublishTime =
                Time.unscaledTime + RemoteStatusPublishInterval;
            if (!NetworkClient.active
                || !NetworkClient.ready
                || NetworkClient.localPlayer == null)
            {
                return;
            }

            var snapshot = new MocapQuestAlignmentRemoteStatus
            {
                version = MocapQuestAlignmentRemoteProtocol.CurrentVersion,
                acknowledgedSequence = acknowledgedSequence,
                available = true,
                alignmentEnabled = m_AlignmentEnabled,
                mode = (int)ToRemoteMode(m_Mode),
                status = (int)m_Status,
                hasValidCalibration = HasValidCalibration,
                rigidBodyId = m_RigidBodyId,
                lastRigidBodyFrame = m_LastRigidBodyFrame,
                positionResidualMeters = m_LastPositionResidual,
                yawResidualDegrees = m_LastYawResidual,
                reason = m_LastStatusReason
            };

            GameModule.Event.Fire(
                NetSyncStateWillChangeEventArgs.EventId,
                NetSyncStateWillChangeEventArgs.Create(
                    MocapQuestAlignmentRemoteProtocol.StatusStateName,
                    JsonUtility.ToJson(snapshot),
                    ECallState.CMD,
                    true));
#endif
        }

        private static AlignmentMode ToLocalMode(
            MocapQuestAlignmentRemoteMode remoteMode)
        {
            switch (remoteMode)
            {
                case MocapQuestAlignmentRemoteMode.SnapOnceOnEnable:
                    return AlignmentMode.SnapOnceOnEnable;
                case MocapQuestAlignmentRemoteMode.Continuous:
                    return AlignmentMode.Continuous;
                default:
                    return AlignmentMode.MonitorOnly;
            }
        }

        private static MocapQuestAlignmentRemoteMode ToRemoteMode(
            AlignmentMode localMode)
        {
            switch (localMode)
            {
                case AlignmentMode.SnapOnceOnEnable:
                    return MocapQuestAlignmentRemoteMode.SnapOnceOnEnable;
                case AlignmentMode.Continuous:
                    return MocapQuestAlignmentRemoteMode.Continuous;
                default:
                    return MocapQuestAlignmentRemoteMode.MonitorOnly;
            }
        }

        private void WarnRateLimited(string warning)
        {
            if (Time.unscaledTime < m_NextWarningTime)
            {
                return;
            }
            m_NextWarningTime = Time.unscaledTime + 5f;
            Debug.LogWarning($"[MocapQuestAlignment] {warning}", this);
        }

        private static Transform FindSceneTransformByName(string objectName)
        {
            Transform[] transforms = FindObjectsOfType<Transform>(true);
            for (int i = 0; i < transforms.Length; i++)
            {
                Transform candidate = transforms[i];
                if (candidate.name == objectName && candidate.gameObject.scene.IsValid())
                {
                    return candidate;
                }
            }
            return null;
        }

        private static Transform FindDirectChildUnderNamedAncestor(
            Transform descendant,
            string ancestorName)
        {
            Transform current = descendant;
            while (current != null && current.parent != null)
            {
                if (current.parent.name == ancestorName)
                {
                    return current;
                }
                current = current.parent;
            }
            return null;
        }
    }
}
