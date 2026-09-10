using System;
using System.Collections.Generic;
using UnityEngine;

namespace VBSOED
{
    /// <summary>
    /// Operator/participant protocol that estimates the fixed transform from the
    /// headset-mounted Nokov rigid body to the avatar eye midpoint. The protocol is
    /// deliberately separate from the runtime alignment controller and requires an
    /// explicit operator start, participant-ready confirmation, and result acceptance.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class MocapQuestPreCalibrationProtocol : MonoBehaviour
    {
        public enum ProtocolState
        {
            Idle,
            WaitingForReferences,
            WaitingForParticipantReady,
            Stabilizing,
            Collecting,
            WaitingForOperatorAcceptance,
            Completed,
            Failed,
            Cancelled
        }

        [Header("Protocol Dependencies")]
        [SerializeField] private MocapQuestSpatialAlignment m_Alignment;
        [Tooltip("Optional explicit reference. If empty, avatar_001 eye bones are used.")]
        [SerializeField] private Transform m_ReferenceEyeTarget;
        [SerializeField] private Transform m_AvatarRoot;

        [Header("Participant Stability")]
        [Min(0.1f)]
        [SerializeField] private float m_RequiredStableDuration = 1.5f;
        [Min(0.001f)]
        [SerializeField] private float m_MaxStablePositionSpeed = 0.03f;
        [Min(0.1f)]
        [SerializeField] private float m_MaxStableAngularSpeed = 5f;

        [Header("Collection")]
        [Min(0.5f)]
        [SerializeField] private float m_CollectionDuration = 3f;
        [Range(10, 600)]
        [SerializeField] private int m_MinimumSamples = 60;
        [Range(10f, 120f)]
        [SerializeField] private float m_MaximumSampleRate = 60f;

        [Header("Quality Gates")]
        [Min(0.001f)]
        [SerializeField] private float m_MaxPositionRms = 0.015f;
        [Min(0.1f)]
        [SerializeField] private float m_MaxRotationRms = 2f;
        [SerializeField] private bool m_EnableMonitorModeAfterAcceptance = true;

        [Header("Protocol State (Read Only)")]
        [SerializeField] private ProtocolState m_State = ProtocolState.Idle;
        [TextArea(2, 5)]
        [SerializeField] private string m_CurrentInstruction =
            "实验人员点击 Begin Protocol 开始预校正。";
        [SerializeField] private int m_CollectedSamples;
        [SerializeField] private float m_CandidatePositionRms;
        [SerializeField] private float m_CandidateRotationRms;
        [SerializeField] private string m_LastFailureReason = string.Empty;

        private readonly List<Pose> m_ExtrinsicSamples = new List<Pose>(256);
        private MocapQuestAlignmentCalibrationData m_CandidateCalibration;
        private Pose m_PreviousRigidBodyPose;
        private Pose m_PreviousReferenceEyePose;
        private bool m_HasPreviousPose;
        private bool m_ParticipantConfirmed;
        private float m_PreviousPoseTime;
        private float m_StableSinceTime;
        private float m_CollectionStartedAt;
        private float m_NextSampleTime;
        private int m_LastCollectedFrame = -1;

        public ProtocolState State => m_State;
        public string CurrentInstruction => m_CurrentInstruction;
        public string LastFailureReason => m_LastFailureReason;
        public int CollectedSamples => m_CollectedSamples;
        public float CandidatePositionRms => m_CandidatePositionRms;
        public float CandidateRotationRms => m_CandidateRotationRms;
        public MocapQuestAlignmentCalibrationData CandidateCalibration =>
            m_CandidateCalibration;

        public event Action<ProtocolState, string> StateChanged;

        private void Awake()
        {
            ResolveAlignment();
        }

        private void OnValidate()
        {
            m_RequiredStableDuration = Mathf.Max(0.1f, m_RequiredStableDuration);
            m_MaxStablePositionSpeed = Mathf.Max(0.001f, m_MaxStablePositionSpeed);
            m_MaxStableAngularSpeed = Mathf.Max(0.1f, m_MaxStableAngularSpeed);
            m_CollectionDuration = Mathf.Max(0.5f, m_CollectionDuration);
            m_MinimumSamples = Mathf.Clamp(m_MinimumSamples, 10, 600);
            m_MaximumSampleRate = Mathf.Clamp(m_MaximumSampleRate, 10f, 120f);
            m_MaxPositionRms = Mathf.Max(0.001f, m_MaxPositionRms);
            m_MaxRotationRms = Mathf.Max(0.1f, m_MaxRotationRms);
        }

        [ContextMenu("Pre-Calibration/1 Begin Protocol")]
        public void BeginProtocol()
        {
            // Changing the alignment while either eye task owns its fixed world
            // reference would invalidate the recorded target/eye relationship.
            if (GameMain.QuestEyeTrackingValidation.IsRunning || GameMain.QuestEyeMotionCalibration.IsRunning)
            {
                Debug.LogWarning("[MocapQuestCalibrationProtocol] Finish/cancel the active eye task before spatial pre-calibration.", this);
                return;
            }
            if (!ResolveAlignment())
            {
                Fail("MocapQuestSpatialAlignment is unavailable.");
                return;
            }

            m_Alignment.DisableAlignment();
            ResetSessionData();
            ChangeState(
                ProtocolState.WaitingForReferences,
                "实验人员：确认 Nokov 数据正常、头显刚体 ID 正确，等待数字人眼位和刚体均可用。");
        }

        [ContextMenu("Pre-Calibration/2 Confirm Participant Ready")]
        public void ConfirmParticipantReady()
        {
            if (m_State != ProtocolState.WaitingForParticipantReady)
            {
                Debug.LogWarning(
                    $"[MocapQuestCalibrationProtocol] Participant-ready confirmation "
                    + $"ignored in state {m_State}.",
                    this);
                return;
            }

            m_ParticipantConfirmed = true;
            m_HasPreviousPose = false;
            m_StableSinceTime = 0f;
            ChangeState(
                ProtocolState.Stabilizing,
                "受试者：站在标定点，保持自然直立、目视正前方、头部静止；系统正在等待稳定。");
        }

        [ContextMenu("Pre-Calibration/3 Accept Candidate")]
        public void AcceptCandidate()
        {
            if (m_State != ProtocolState.WaitingForOperatorAcceptance
                || m_CandidateCalibration == null)
            {
                Debug.LogWarning(
                    "[MocapQuestCalibrationProtocol] No reviewed candidate is available.",
                    this);
                return;
            }

            if (!m_Alignment.SetCalibration(m_CandidateCalibration, true))
            {
                Fail("Calibration candidate could not be saved by the alignment module.");
                return;
            }

            if (m_EnableMonitorModeAfterAcceptance)
            {
                m_Alignment.SetMode(MocapQuestSpatialAlignment.AlignmentMode.MonitorOnly);
                m_Alignment.EnableAlignment();
            }

            ChangeState(
                ProtocolState.Completed,
                "预校正已保存。实验人员：先在 MonitorOnly 模式检查残差，再决定单次或持续校正。");
        }

        [ContextMenu("Pre-Calibration/Reject Candidate")]
        public void RejectCandidate()
        {
            if (m_State != ProtocolState.WaitingForOperatorAcceptance)
            {
                return;
            }

            m_CandidateCalibration = null;
            ChangeState(
                ProtocolState.Cancelled,
                "实验人员已拒绝本次候选标定；未覆盖已有标定文件。");
        }

        [ContextMenu("Pre-Calibration/Cancel")]
        public void CancelProtocol()
        {
            if (m_State == ProtocolState.Idle
                || m_State == ProtocolState.Completed
                || m_State == ProtocolState.Cancelled)
            {
                return;
            }

            ChangeState(ProtocolState.Cancelled, "预校正已取消，未保存候选结果。");
        }

        private void Update()
        {
            switch (m_State)
            {
                case ProtocolState.WaitingForReferences:
                    ProcessWaitingForReferences();
                    break;

                case ProtocolState.Stabilizing:
                    ProcessStabilizing();
                    break;

                case ProtocolState.Collecting:
                    ProcessCollecting();
                    break;
            }
        }

        private void ProcessWaitingForReferences()
        {
            if (!TryGetProtocolPosePair(
                    out Pose rigidBodyWorld,
                    out Pose referenceEyeWorld,
                    out _,
                    out string failureReason))
            {
                m_LastFailureReason = failureReason;
                return;
            }

            CachePreviousPoses(rigidBodyWorld, referenceEyeWorld);
            if (m_ParticipantConfirmed)
            {
                ChangeState(
                    ProtocolState.Stabilizing,
                    "数据已恢复。受试者继续保持自然直立并目视正前方。" );
            }
            else
            {
                ChangeState(
                    ProtocolState.WaitingForParticipantReady,
                    "实验人员：让受试者站上标定点并目视正前方，然后点击 Confirm Participant Ready。" );
            }
        }

        private void ProcessStabilizing()
        {
            if (!TryGetProtocolPosePair(
                    out Pose rigidBodyWorld,
                    out Pose referenceEyeWorld,
                    out _,
                    out string failureReason))
            {
                PauseForMissingReferences(failureReason);
                return;
            }

            bool stable = IsPosePairStable(rigidBodyWorld, referenceEyeWorld);
            if (!stable)
            {
                m_StableSinceTime = 0f;
                m_CurrentInstruction =
                    "受试者头部仍在移动；请保持自然直立并目视正前方。";
                return;
            }

            if (m_StableSinceTime <= 0f)
            {
                m_StableSinceTime = Time.unscaledTime;
            }

            if (Time.unscaledTime - m_StableSinceTime < m_RequiredStableDuration)
            {
                return;
            }

            m_ExtrinsicSamples.Clear();
            m_CollectedSamples = 0;
            m_LastCollectedFrame = -1;
            m_CollectionStartedAt = Time.unscaledTime;
            m_NextSampleTime = Time.unscaledTime;
            ChangeState(
                ProtocolState.Collecting,
                $"受试者继续保持静止，正在采集 {m_CollectionDuration:F1} 秒预校正数据。" );
        }

        private void ProcessCollecting()
        {
            if (!TryGetProtocolPosePair(
                    out Pose rigidBodyWorld,
                    out Pose referenceEyeWorld,
                    out int frameNumber,
                    out string failureReason))
            {
                RestartStabilityCheck(failureReason);
                return;
            }

            if (!IsPosePairStable(rigidBodyWorld, referenceEyeWorld))
            {
                RestartStabilityCheck("采集期间检测到头部或动捕眼位移动，已丢弃本轮样本。");
                return;
            }

            if (Time.unscaledTime >= m_NextSampleTime
                && frameNumber != m_LastCollectedFrame)
            {
                Pose rigidBodyToEye = MocapQuestAlignmentMath.Multiply(
                    MocapQuestAlignmentMath.Inverse(rigidBodyWorld),
                    referenceEyeWorld);
                m_ExtrinsicSamples.Add(rigidBodyToEye);
                m_CollectedSamples = m_ExtrinsicSamples.Count;
                m_LastCollectedFrame = frameNumber;
                m_NextSampleTime = Time.unscaledTime + 1f / m_MaximumSampleRate;
            }

            if (Time.unscaledTime - m_CollectionStartedAt < m_CollectionDuration)
            {
                return;
            }

            if (m_ExtrinsicSamples.Count < m_MinimumSamples)
            {
                RestartStabilityCheck(
                    $"有效样本不足：{m_ExtrinsicSamples.Count}/{m_MinimumSamples}。" );
                return;
            }

            if (!TryBuildCandidate(out string qualityFailure))
            {
                Fail(qualityFailure);
                return;
            }

            ChangeState(
                ProtocolState.WaitingForOperatorAcceptance,
                $"实验人员审核：位置 RMS={m_CandidatePositionRms:F4}m，"
                + $"旋转 RMS={m_CandidateRotationRms:F2}°。确认无误后点击 Accept Candidate。" );
        }

        private bool TryGetProtocolPosePair(
            out Pose rigidBodyWorld,
            out Pose referenceEyeWorld,
            out int frameNumber,
            out string failureReason)
        {
            rigidBodyWorld = new Pose(Vector3.zero, Quaternion.identity);
            referenceEyeWorld = new Pose(Vector3.zero, Quaternion.identity);
            frameNumber = 0;

            if (!ResolveAlignment())
            {
                failureReason = "MocapQuestSpatialAlignment is unavailable.";
                return false;
            }

            if (!m_Alignment.TryGetMocapRigidBodyPose(
                    out rigidBodyWorld,
                    out frameNumber,
                    out failureReason))
            {
                return false;
            }

            if (!TryGetReferenceEyePose(out referenceEyeWorld, out failureReason))
            {
                return false;
            }

            return true;
        }

        private bool TryGetReferenceEyePose(out Pose eyeWorld, out string failureReason)
        {
            eyeWorld = new Pose(Vector3.zero, Quaternion.identity);
            failureReason = string.Empty;

            if (m_ReferenceEyeTarget != null)
            {
                eyeWorld = new Pose(
                    m_ReferenceEyeTarget.position,
                    MocapQuestAlignmentMath.HorizontalRotation(m_ReferenceEyeTarget.rotation));
                return MocapQuestAlignmentMath.IsFinite(eyeWorld.position)
                    && MocapQuestAlignmentMath.IsValidRotation(eyeWorld.rotation);
            }

            if (m_AvatarRoot == null)
            {
                GameObject motionCaptureRoot = GameObject.Find("MotionCapAvatar");
                m_AvatarRoot = motionCaptureRoot != null
                    ? motionCaptureRoot.transform.Find("avatar_001")
                    : null;
            }

            if (m_AvatarRoot == null || !m_AvatarRoot.gameObject.activeInHierarchy)
            {
                failureReason = "Active MotionCapAvatar/avatar_001 was not found.";
                return false;
            }

            Animator animator = m_AvatarRoot.GetComponent<Animator>();
            if (animator == null || !animator.isHuman)
            {
                failureReason = "The motion-capture avatar has no valid humanoid Animator.";
                return false;
            }

            Transform leftEye = animator.GetBoneTransform(HumanBodyBones.LeftEye);
            Transform rightEye = animator.GetBoneTransform(HumanBodyBones.RightEye);
            if (leftEye == null || rightEye == null)
            {
                failureReason = "The motion-capture avatar eye bones are unavailable.";
                return false;
            }

            Vector3 forward = Vector3.ProjectOnPlane(m_AvatarRoot.forward, Vector3.up);
            if (forward.sqrMagnitude < 0.0001f)
            {
                failureReason = "The motion-capture avatar has an invalid forward direction.";
                return false;
            }

            eyeWorld = new Pose(
                (leftEye.position + rightEye.position) * 0.5f,
                Quaternion.LookRotation(forward.normalized, Vector3.up));
            return MocapQuestAlignmentMath.IsFinite(eyeWorld.position)
                && MocapQuestAlignmentMath.IsValidRotation(eyeWorld.rotation);
        }

        private bool IsPosePairStable(Pose rigidBodyWorld, Pose referenceEyeWorld)
        {
            float now = Time.unscaledTime;
            if (!m_HasPreviousPose)
            {
                CachePreviousPoses(rigidBodyWorld, referenceEyeWorld);
                return false;
            }

            float duration = Mathf.Max(0.001f, now - m_PreviousPoseTime);
            float rigidPositionSpeed = Vector3.Distance(
                rigidBodyWorld.position,
                m_PreviousRigidBodyPose.position) / duration;
            float eyePositionSpeed = Vector3.Distance(
                referenceEyeWorld.position,
                m_PreviousReferenceEyePose.position) / duration;
            float rigidAngularSpeed = Quaternion.Angle(
                rigidBodyWorld.rotation,
                m_PreviousRigidBodyPose.rotation) / duration;
            float eyeAngularSpeed = Quaternion.Angle(
                referenceEyeWorld.rotation,
                m_PreviousReferenceEyePose.rotation) / duration;

            CachePreviousPoses(rigidBodyWorld, referenceEyeWorld);
            return rigidPositionSpeed <= m_MaxStablePositionSpeed
                && eyePositionSpeed <= m_MaxStablePositionSpeed
                && rigidAngularSpeed <= m_MaxStableAngularSpeed
                && eyeAngularSpeed <= m_MaxStableAngularSpeed;
        }

        private void CachePreviousPoses(Pose rigidBodyWorld, Pose referenceEyeWorld)
        {
            m_PreviousRigidBodyPose = rigidBodyWorld;
            m_PreviousReferenceEyePose = referenceEyeWorld;
            m_PreviousPoseTime = Time.unscaledTime;
            m_HasPreviousPose = true;
        }

        private bool TryBuildCandidate(out string failureReason)
        {
            failureReason = string.Empty;
            Pose average = AveragePoses(m_ExtrinsicSamples);
            float positionSumSquares = 0f;
            float rotationSumSquares = 0f;
            for (int i = 0; i < m_ExtrinsicSamples.Count; i++)
            {
                float positionError = Vector3.Distance(
                    m_ExtrinsicSamples[i].position,
                    average.position);
                float rotationError = Quaternion.Angle(
                    m_ExtrinsicSamples[i].rotation,
                    average.rotation);
                positionSumSquares += positionError * positionError;
                rotationSumSquares += rotationError * rotationError;
            }

            m_CandidatePositionRms = Mathf.Sqrt(
                positionSumSquares / m_ExtrinsicSamples.Count);
            m_CandidateRotationRms = Mathf.Sqrt(
                rotationSumSquares / m_ExtrinsicSamples.Count);

            if (m_CandidatePositionRms > m_MaxPositionRms
                || m_CandidateRotationRms > m_MaxRotationRms)
            {
                failureReason =
                    $"预校正质量不合格：位置 RMS={m_CandidatePositionRms:F4}m "
                    + $"(阈值 {m_MaxPositionRms:F4}m)，旋转 RMS="
                    + $"{m_CandidateRotationRms:F2}° (阈值 {m_MaxRotationRms:F2}°)。";
                return false;
            }

            m_CandidateCalibration = new MocapQuestAlignmentCalibrationData
            {
                version = MocapQuestAlignmentCalibrationData.CurrentVersion,
                rigidBodyId = m_Alignment.RigidBodyId,
                rigidBodyToEyePosition = average.position,
                rigidBodyToEyeRotation = average.rotation,
                sampleCount = m_ExtrinsicSamples.Count,
                positionRmsMeters = m_CandidatePositionRms,
                rotationRmsDegrees = m_CandidateRotationRms,
                calibratedAtUtc = DateTime.UtcNow.ToString("O"),
                method = "AvatarEyeNeutralPoseProtocol/v1"
            };
            return true;
        }

        private static Pose AveragePoses(List<Pose> samples)
        {
            Vector3 positionSum = Vector3.zero;
            Quaternion reference = samples[0].rotation;
            Vector4 quaternionSum = Vector4.zero;
            for (int i = 0; i < samples.Count; i++)
            {
                positionSum += samples[i].position;
                Quaternion rotation = samples[i].rotation;
                if (Quaternion.Dot(reference, rotation) < 0f)
                {
                    rotation = new Quaternion(
                        -rotation.x,
                        -rotation.y,
                        -rotation.z,
                        -rotation.w);
                }
                quaternionSum += new Vector4(
                    rotation.x,
                    rotation.y,
                    rotation.z,
                    rotation.w);
            }

            quaternionSum /= samples.Count;
            float magnitude = quaternionSum.magnitude;
            Quaternion averageRotation = magnitude > 0.000001f
                ? new Quaternion(
                    quaternionSum.x / magnitude,
                    quaternionSum.y / magnitude,
                    quaternionSum.z / magnitude,
                    quaternionSum.w / magnitude)
                : Quaternion.identity;
            return new Pose(positionSum / samples.Count, averageRotation);
        }

        private bool ResolveAlignment()
        {
            if (m_Alignment == null)
            {
                m_Alignment = MocapQuestSpatialAlignment.Instance;
            }
            if (m_Alignment == null)
            {
                m_Alignment = FindObjectOfType<MocapQuestSpatialAlignment>(true);
            }
            return m_Alignment != null;
        }

        private void PauseForMissingReferences(string failureReason)
        {
            m_LastFailureReason = failureReason;
            m_HasPreviousPose = false;
            ChangeState(
                ProtocolState.WaitingForReferences,
                $"数据暂不可用，协议已暂停：{failureReason}" );
        }

        private void RestartStabilityCheck(string reason)
        {
            m_ExtrinsicSamples.Clear();
            m_CollectedSamples = 0;
            m_HasPreviousPose = false;
            m_StableSinceTime = 0f;
            ChangeState(
                ProtocolState.Stabilizing,
                $"{reason} 受试者重新保持静止后将自动再次采集。" );
        }

        private void Fail(string reason)
        {
            m_LastFailureReason = reason;
            ChangeState(ProtocolState.Failed, $"预校正失败：{reason}" );
        }

        private void ResetSessionData()
        {
            m_ExtrinsicSamples.Clear();
            m_CandidateCalibration = null;
            m_HasPreviousPose = false;
            m_ParticipantConfirmed = false;
            m_StableSinceTime = 0f;
            m_CollectionStartedAt = 0f;
            m_NextSampleTime = 0f;
            m_LastCollectedFrame = -1;
            m_CollectedSamples = 0;
            m_CandidatePositionRms = 0f;
            m_CandidateRotationRms = 0f;
            m_LastFailureReason = string.Empty;
        }

        private void ChangeState(ProtocolState state, string instruction)
        {
            m_State = state;
            m_CurrentInstruction = instruction ?? string.Empty;
            Debug.Log(
                $"[MocapQuestCalibrationProtocol] state={state}; {m_CurrentInstruction}",
                this);
            StateChanged?.Invoke(state, m_CurrentInstruction);
        }
    }
}
