using System;
using Mirror;
using UnityEngine;

namespace GameMain
{
    /// <summary>
    /// Quest-side Palm/Wrist capture. Meta and Unity APIs are read only on the
    /// main thread; CSV formatting and disk IO remain on the PC.
    /// </summary>
    public sealed class QuestHandRigidPoseCapture : MonoBehaviour
    {
        private const string ObjectName = "[Quest] Palm Wrist Capture";
        private const int XrHandJointCount = 26;
        private const int FingerCount = 5;
        private const int PalmIndex = (int)OVRPlugin.BoneId.XRHand_Palm;
        private const int WristIndex = (int)OVRPlugin.BoneId.XRHand_Wrist;
        private const byte MaximumBatchSamples = 4;
        private const double MaximumBatchAgeSeconds = 0.025d;
        private const double InvalidHeartbeatSeconds = 0.100d;
        private const double TimestampBackstepToleranceSeconds = 0.001d;
        private const double TimestampEqualityToleranceSeconds = 1e-9d;
        private const double RecenterDebounceSeconds = 1.25d;

        private struct HandStreamState
        {
            public ulong ApiAttemptCount;
            public ulong NextRowSequence;
            public ulong RowCandidateCount;
            public ulong SamplesSent;
            public double LastRequestedTimeOvrS;
            public double LastSourceSampleTimeOvrS;
            public double LastObservedRequestedTimeOvrS;
            public double LastObservedSourceSampleTimeOvrS;
            public double LastInvalidRowReadTimeOvrS;
            public uint TimestampEpoch;
        }

        private static QuestHandRigidPoseCapture s_Instance;

        private OVRPlugin.HandState m_LeftState;
        private OVRPlugin.HandState m_RightState;
        private HandStreamState m_LeftStream;
        private HandStreamState m_RightStream;
        private HandRigidPoseBatchMessage m_PendingBatch;
        private NetworkConnectionToServer m_RegisteredConnection;
        private OVRDisplay m_SubscribedDisplay;
        private uint m_SessionId;
        private uint m_TrackingEpoch;
        private bool m_Recording;
        private bool m_RecordLeftHand;
        private bool m_RecordRightHand;
        private double m_BatchStartedOvrS;
        private double m_LastAcceptedRecenterTime = double.NegativeInfinity;
        private ulong m_SendFailures;
        private ulong m_TransportDroppedSamples;
        private HandRigidPoseStatusKind m_LastStopKind =
            HandRigidPoseStatusKind.Rejected;
        private bool m_NetworkGapDetected;
        private bool m_SessionHasStartedSuccessfully;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void BootstrapOnQuest()
        {
#if !MANAGER_SERVER
            if (s_Instance != null)
            {
                return;
            }

            var host = new GameObject(ObjectName);
            DontDestroyOnLoad(host);
            host.AddComponent<QuestHandRigidPoseCapture>();
#endif
        }

        private void Awake()
        {
            if (s_Instance != null && s_Instance != this)
            {
                Destroy(gameObject);
                return;
            }

            s_Instance = this;
            // Meta otherwise allocates these arrays on the first successful
            // GetHandState call. Preallocation keeps the recording hot path at
            // zero managed allocations after Mirror serialization warm-up.
            m_LeftState = CreatePreallocatedHandState();
            m_RightState = CreatePreallocatedHandState();
        }

        private void OnEnable()
        {
#if !MANAGER_SERVER
            EnsureNetworkHandler();
            EnsureRecenterSubscription();
            if (m_Recording &&
                (!NetworkClient.active ||
                 !NetworkClient.ready ||
                 NetworkClient.connection == null))
            {
                MarkNetworkGap();
            }
#endif
        }

        private void Update()
        {
#if !MANAGER_SERVER
            EnsureNetworkHandler();
            EnsureRecenterSubscription();
            if (m_Recording &&
                (!NetworkClient.active ||
                 !NetworkClient.ready ||
                 NetworkClient.connection == null))
            {
                MarkNetworkGap();
            }
#endif
        }

        private void LateUpdate()
        {
#if !MANAGER_SERVER
            if (!m_Recording ||
                m_NetworkGapDetected ||
                !NetworkClient.active ||
                !NetworkClient.ready ||
                NetworkClient.connection == null)
            {
                return;
            }

            int unityFrame = Time.frameCount;
            UDPClockSync.ClockSyncSnapshot sync = UDPClockSync.GetSnapshot();

            if (m_RecordLeftHand && TryCaptureHand(
                    OVRPlugin.Hand.HandLeft,
                    RecordedHand.Left,
                    unityFrame,
                    sync,
                    ref m_LeftState,
                    ref m_LeftStream,
                    out HandRigidPoseSample leftSample))
            {
                QueueForTransport(leftSample);
            }

            if (m_RecordRightHand && TryCaptureHand(
                    OVRPlugin.Hand.HandRight,
                    RecordedHand.Right,
                    unityFrame,
                    sync,
                    ref m_RightState,
                    ref m_RightStream,
                    out HandRigidPoseSample rightSample))
            {
                QueueForTransport(rightSample);
            }

            if (m_PendingBatch.Count > 0 &&
                OVRPlugin.GetTimeInSeconds() - m_BatchStartedOvrS >=
                MaximumBatchAgeSeconds)
            {
                SendPendingBatch(Channels.Unreliable);
            }
#endif
        }

        private void OnApplicationPause(bool pauseStatus)
        {
#if !MANAGER_SERVER
            if (pauseStatus && m_Recording)
            {
                StopCapture(
                    "Quest application paused.",
                    true,
                    HandRigidPoseStatusKind.Interrupted);
            }
#endif
        }

        private void OnApplicationQuit()
        {
#if !MANAGER_SERVER
            StopCapture(
                "Quest application quitting.",
                false,
                HandRigidPoseStatusKind.Interrupted);
#endif
        }

        private void OnDisable()
        {
#if !MANAGER_SERVER
            StopCapture(
                "Quest hand capture disabled.",
                true,
                HandRigidPoseStatusKind.Interrupted);
            UnregisterNetworkHandler();
            UnsubscribeRecenter();
#endif
        }

        private void OnDestroy()
        {
#if !MANAGER_SERVER
            StopCapture(
                "Quest hand capture destroyed.",
                true,
                HandRigidPoseStatusKind.Interrupted);
            UnregisterNetworkHandler();
            UnsubscribeRecenter();
#endif
            if (s_Instance == this)
            {
                s_Instance = null;
            }
        }

        private static OVRPlugin.HandState CreatePreallocatedHandState()
        {
            return new OVRPlugin.HandState
            {
                BoneRotations = new OVRPlugin.Quatf[XrHandJointCount],
                BonePositions = new OVRPlugin.Vector3f[XrHandJointCount],
                PinchStrength = new float[FingerCount],
                FingerConfidences =
                    new OVRPlugin.TrackingConfidence[FingerCount]
            };
        }

        private void EnsureNetworkHandler()
        {
#if !MANAGER_SERVER
            NetworkConnectionToServer connection = NetworkClient.connection;
            if (!NetworkClient.active || connection == null)
            {
                if (m_Recording)
                {
                    MarkNetworkGap();
                }
                m_RegisteredConnection = null;
                return;
            }

            if (ReferenceEquals(m_RegisteredConnection, connection))
            {
                PublishResumeAfterNetworkGapIfReady();
                return;
            }

            if (m_Recording && m_RegisteredConnection != null)
            {
                MarkNetworkGap();
            }
            NetworkClient.ReplaceHandler<HandRigidPoseControlMessage>(
                OnControlMessage);
            m_RegisteredConnection = connection;
            PublishResumeAfterNetworkGapIfReady();
#endif
        }

        private void PublishResumeAfterNetworkGapIfReady()
        {
#if !MANAGER_SERVER
            if (m_Recording && m_NetworkGapDetected && NetworkClient.ready)
            {
                // Announce the connection-id change before regular sampling
                // resumes. The manager can then replace its stale StartAck id.
                if (PublishStatus(
                    m_SessionId,
                    "Recording resumed after a network gap.",
                    true,
                    HandRigidPoseStatusKind.Resumed))
                {
                    m_NetworkGapDetected = false;
                }
            }
#endif
        }

        private void MarkNetworkGap()
        {
            if (m_NetworkGapDetected)
            {
                return;
            }

            m_NetworkGapDetected = true;
            m_TrackingEpoch++;
            if (m_PendingBatch.Count > 0)
            {
                m_TransportDroppedSamples += m_PendingBatch.Count;
                ResetPendingBatch();
            }
        }

        private void UnregisterNetworkHandler()
        {
#if !MANAGER_SERVER
            if (m_RegisteredConnection != null && NetworkClient.active)
            {
                NetworkClient.UnregisterHandler<HandRigidPoseControlMessage>();
            }
            m_RegisteredConnection = null;
#endif
        }

        private void EnsureRecenterSubscription()
        {
#if !MANAGER_SERVER
            OVRDisplay display = OVRManager.display;
            if (display == null || ReferenceEquals(display, m_SubscribedDisplay))
            {
                return;
            }

            UnsubscribeRecenter();
            display.RecenteredPose += OnRecenteredPose;
            m_SubscribedDisplay = display;
#endif
        }

        private void UnsubscribeRecenter()
        {
#if !MANAGER_SERVER
            if (m_SubscribedDisplay != null)
            {
                m_SubscribedDisplay.RecenteredPose -= OnRecenteredPose;
            }
            m_SubscribedDisplay = null;
#endif
        }

        private void OnRecenteredPose()
        {
#if !MANAGER_SERVER
            if (!m_Recording)
            {
                return;
            }

            double now = Time.realtimeSinceStartupAsDouble;
            if (now - m_LastAcceptedRecenterTime < RecenterDebounceSeconds)
            {
                return;
            }

            m_LastAcceptedRecenterTime = now;
            m_TrackingEpoch++;
#endif
        }

        private void OnControlMessage(HandRigidPoseControlMessage message)
        {
#if !MANAGER_SERVER
            if (message.ProtocolVersion != HandRigidPoseProtocol.CurrentVersion)
            {
                return;
            }

            if (!message.Recording)
            {
                if (m_Recording && message.SessionId == m_SessionId)
                {
                    StopCapture(
                        "Stopped by manager.",
                        true,
                        HandRigidPoseStatusKind.StoppedByManager);
                }
                else
                {
                    HandRigidPoseStatusKind kind =
                        message.SessionId == m_SessionId
                            ? m_LastStopKind
                            : HandRigidPoseStatusKind.Rejected;
                    PublishStatus(
                        message.SessionId,
                        "No matching active session.",
                        OVRPlugin.HandSkeletonVersion ==
                            OVRHandSkeletonVersion.OpenXR,
                        kind);
                }
                return;
            }

            if (OVRPlugin.HandSkeletonVersion != OVRHandSkeletonVersion.OpenXR)
            {
                m_SessionId = message.SessionId;
                m_Recording = false;
                m_SessionHasStartedSuccessfully = false;
                m_LastStopKind = HandRigidPoseStatusKind.Unavailable;
                PublishStatus(
                    message.SessionId,
                    "Palm/Wrist capture requires the OpenXR hand skeleton.",
                    false,
                    HandRigidPoseStatusKind.Unavailable);
                return;
            }

            if (!message.RecordLeftHand && !message.RecordRightHand)
            {
                m_SessionId = message.SessionId;
                m_Recording = false;
                m_SessionHasStartedSuccessfully = false;
                m_LastStopKind = HandRigidPoseStatusKind.Rejected;
                PublishStatus(
                    message.SessionId,
                    "No hand was enabled for recording.",
                    false,
                    HandRigidPoseStatusKind.Rejected);
                return;
            }

            if (m_Recording && message.SessionId == m_SessionId)
            {
                // Idempotent retry after a lost acknowledgement.
                m_RecordLeftHand = message.RecordLeftHand;
                m_RecordRightHand = message.RecordRightHand;
                HandRigidPoseStatusKind acknowledgementKind =
                    m_NetworkGapDetected
                        ? HandRigidPoseStatusKind.Resumed
                        : HandRigidPoseStatusKind.Active;
                bool acknowledged = PublishStatus(
                    message.SessionId,
                    acknowledgementKind == HandRigidPoseStatusKind.Resumed
                        ? "Recording resumed after a network gap."
                        : "Recording active.",
                    true,
                    acknowledgementKind);
                if (acknowledged)
                {
                    m_NetworkGapDetected = false;
                }
                return;
            }

            if (!m_Recording &&
                m_SessionId != 0 &&
                message.SessionId == m_SessionId &&
                m_SessionHasStartedSuccessfully &&
                m_LastStopKind == HandRigidPoseStatusKind.Interrupted)
            {
                // Resume the same PC recording session after a Quest pause or
                // transient Mirror reconnect. Preserve per-hand sequences and
                // counters so the CSV remains continuous, but begin a new
                // spatial segment because TrackingSpace may have changed while
                // the application was suspended.
                m_RecordLeftHand = message.RecordLeftHand;
                m_RecordRightHand = message.RecordRightHand;
                m_TrackingEpoch++;
                m_LastAcceptedRecenterTime =
                    Time.realtimeSinceStartupAsDouble;
                ResetPendingBatch();
                m_NetworkGapDetected = false;
                m_Recording = true;
                PublishStatus(
                    message.SessionId,
                    "Recording resumed.",
                    true,
                    HandRigidPoseStatusKind.Resumed);
                return;
            }

            if (m_Recording)
            {
                StopCapture(
                    "Superseded by a new session.",
                    true,
                    HandRigidPoseStatusKind.Interrupted);
            }

            StartCapture(message);
#endif
        }

        private void StartCapture(HandRigidPoseControlMessage message)
        {
            m_SessionId = message.SessionId;
            m_RecordLeftHand = message.RecordLeftHand;
            m_RecordRightHand = message.RecordRightHand;
            m_LeftStream = default;
            m_RightStream = default;
            m_TrackingEpoch = 0;
            m_LastAcceptedRecenterTime = double.NegativeInfinity;
            m_SendFailures = 0;
            m_TransportDroppedSamples = 0;
            m_LastStopKind = HandRigidPoseStatusKind.Rejected;
            m_NetworkGapDetected = false;
            m_SessionHasStartedSuccessfully = true;
            ResetPendingBatch();
            m_Recording = true;
            PublishStatus(
                m_SessionId,
                "Recording started.",
                true,
                HandRigidPoseStatusKind.Started);
        }

        private void StopCapture(
            string reason,
            bool flushPending,
            HandRigidPoseStatusKind statusKind)
        {
            if (!m_Recording)
            {
                return;
            }

            m_Recording = false;
            m_LastStopKind = statusKind;
            if (statusKind == HandRigidPoseStatusKind.StoppedByManager)
            {
                m_SessionHasStartedSuccessfully = false;
            }
            if (flushPending && m_PendingBatch.Count > 0)
            {
                // The final partial batch and Stop status share the reliable,
                // ordered channel, preventing the last captured rows from being
                // overtaken by the acknowledgement.
                if (!SendPendingBatch(Channels.Reliable))
                {
                    m_TransportDroppedSamples += m_PendingBatch.Count;
                    ResetPendingBatch();
                }
            }
            else if (m_PendingBatch.Count > 0)
            {
                m_TransportDroppedSamples += m_PendingBatch.Count;
                ResetPendingBatch();
            }

            PublishStatus(m_SessionId, reason, true, statusKind);
        }

        private bool TryCaptureHand(
            OVRPlugin.Hand sdkHand,
            RecordedHand recordedHand,
            int unityFrame,
            UDPClockSync.ClockSyncSnapshot sync,
            ref OVRPlugin.HandState state,
            ref HandStreamState stream,
            out HandRigidPoseSample sample)
        {
            stream.ApiAttemptCount++;
            bool apiSuccess = OVRPlugin.GetHandState(
                OVRPlugin.Step.Render,
                sdkHand,
                ref state);

            // ReadTime is the program's API-read vicinity, not the source sample
            // or the requested/predicted display time.
            double ovrBefore = OVRPlugin.GetTimeInSeconds();
            double questUnixMs = UDPClockSync.GetLocalUnixTimeMsD();
            double ovrAfter = OVRPlugin.GetTimeInSeconds();
            double readOvrS = 0.5d * (ovrBefore + ovrAfter);
            float bridgeSpanMs = (float)((ovrAfter - ovrBefore) * 1000d);

            return TryBuildSample(
                apiSuccess,
                state,
                recordedHand,
                unityFrame,
                sync,
                readOvrS,
                questUnixMs,
                bridgeSpanMs,
                ref stream,
                out sample);
        }

        private bool TryBuildSample(
            bool apiSuccess,
            OVRPlugin.HandState state,
            RecordedHand hand,
            int unityFrame,
            UDPClockSync.ClockSyncSnapshot sync,
            double readOvrS,
            double readQuestUnixMs,
            float bridgeSpanMs,
            ref HandStreamState stream,
            out HandRigidPoseSample sample)
        {
            sample = default;
            bool isTracked = apiSuccess &&
                (state.Status & OVRPlugin.HandStatus.HandTracked) != 0;
            bool arraysValid = isTracked &&
                state.BonePositions != null &&
                state.BoneRotations != null &&
                state.BonePositions.Length > WristIndex &&
                state.BoneRotations.Length > WristIndex;

            RigidPoseValue palm = arraysValid
                ? ConvertPose(state, PalmIndex)
                : default;
            RigidPoseValue wrist = arraysValid
                ? ConvertPose(state, WristIndex)
                : default;
            bool posesUsable = palm.Valid && wrist.Valid;

            double requestedOvrS = apiSuccess ? state.RequestedTimeStamp : 0d;
            double sourceSampleOvrS = apiSuccess ? state.SampleTimeStamp : 0d;
            bool requestedValid = IsFinitePositive(requestedOvrS);
            bool sourceSampleValid = IsFinitePositive(sourceSampleOvrS);
            bool readValid = apiSuccess &&
                IsFinitePositive(readOvrS) &&
                IsFinitePositive(readQuestUnixMs) &&
                IsFiniteNonNegative(bridgeSpanMs);

            bool timestampDiscontinuity = false;
            if ((requestedValid && IsFinitePositive(
                     stream.LastObservedRequestedTimeOvrS) &&
                 requestedOvrS < stream.LastObservedRequestedTimeOvrS -
                     TimestampBackstepToleranceSeconds) ||
                (sourceSampleValid && IsFinitePositive(
                     stream.LastObservedSourceSampleTimeOvrS) &&
                 sourceSampleOvrS < stream.LastObservedSourceSampleTimeOvrS -
                     TimestampBackstepToleranceSeconds))
            {
                stream.TimestampEpoch++;
                timestampDiscontinuity = true;
            }

            if (requestedValid)
            {
                stream.LastObservedRequestedTimeOvrS = requestedOvrS;
            }
            if (sourceSampleValid)
            {
                stream.LastObservedSourceSampleTimeOvrS = sourceSampleOvrS;
            }

            if (!timestampDiscontinuity &&
                posesUsable && requestedValid &&
                IsFinitePositive(stream.LastRequestedTimeOvrS) &&
                Math.Abs(requestedOvrS - stream.LastRequestedTimeOvrS) <=
                    TimestampEqualityToleranceSeconds)
            {
                return false;
            }

            if (!posesUsable)
            {
                if (!timestampDiscontinuity &&
                    IsFinitePositive(stream.LastInvalidRowReadTimeOvrS) &&
                    readOvrS - stream.LastInvalidRowReadTimeOvrS <
                    InvalidHeartbeatSeconds)
                {
                    return false;
                }
                stream.LastInvalidRowReadTimeOvrS = readOvrS;
            }

            bool sourceRepeated = sourceSampleValid &&
                IsFinitePositive(stream.LastSourceSampleTimeOvrS) &&
                Math.Abs(sourceSampleOvrS - stream.LastSourceSampleTimeOvrS) <=
                    TimestampEqualityToleranceSeconds;

            double requestedQuestMs = requestedValid && readValid
                ? readQuestUnixMs + (requestedOvrS - readOvrS) * 1000d
                : 0d;
            double sourceQuestMs = sourceSampleValid && readValid
                ? readQuestUnixMs + (sourceSampleOvrS - readOvrS) * 1000d
                : 0d;
            double requestedPcMs = 0d;
            double sourcePcMs = 0d;
            bool requestedPcValid = !timestampDiscontinuity &&
                HandRigidPoseTime.TryMapQuestToPc(
                    requestedQuestMs,
                    sync.ClockDiff,
                    sync.IsReady && requestedValid && readValid,
                    out requestedPcMs);
            bool sourcePcValid = !timestampDiscontinuity &&
                HandRigidPoseTime.TryMapQuestToPc(
                    sourceQuestMs,
                    sync.ClockDiff,
                    sync.IsReady && sourceSampleValid && readValid,
                    out sourcePcMs);

            HandPoseTimestampSource timestampSource;
            double poseOvrS;
            double poseQuestMs;
            double posePcMs = 0d;
            bool poseValid;
            bool posePcValid;
            if (requestedValid && readValid)
            {
                timestampSource = HandPoseTimestampSource.RequestedTime;
                poseOvrS = requestedOvrS;
                poseQuestMs = requestedQuestMs;
                posePcMs = requestedPcMs;
                poseValid = true;
                posePcValid = requestedPcValid;
            }
            else if (readValid)
            {
                timestampSource = HandPoseTimestampSource.ReadTimeFallback;
                poseOvrS = readOvrS;
                poseQuestMs = readQuestUnixMs;
                posePcValid = !timestampDiscontinuity &&
                    HandRigidPoseTime.TryMapQuestToPc(
                        poseQuestMs,
                        sync.ClockDiff,
                        sync.IsReady,
                        out posePcMs);
                poseValid = true;
            }
            else
            {
                timestampSource = HandPoseTimestampSource.Invalid;
                poseOvrS = 0d;
                poseQuestMs = 0d;
                posePcMs = 0d;
                poseValid = false;
                posePcValid = false;
            }

            stream.NextRowSequence++;
            stream.RowCandidateCount++;
            sample = new HandRigidPoseSample
            {
                SessionId = m_SessionId,
                Sequence = stream.NextRowSequence,
                ApiAttemptIndex = stream.ApiAttemptCount,
                Hand = hand,
                UnityFrame = unityFrame,
                SamplePhase = HandRigidPoseProtocol.LateUpdatePhase,
                TrackingEpoch = m_TrackingEpoch,
                TimestampEpoch = stream.TimestampEpoch,
                ApiSuccess = apiSuccess,
                IsTracked = isTracked,
                HandConfidence = apiSuccess && state.HandConfidence ==
                    OVRPlugin.TrackingConfidence.High ? (byte)1 : (byte)0,
                HandScale = apiSuccess && IsFinite(state.HandScale)
                    ? state.HandScale
                    : 0f,
                RequestedTimeOvrS = requestedOvrS,
                SourceSampleTimeOvrS = sourceSampleOvrS,
                ReadTimeOvrS = readOvrS,
                ReadTimeQuestUnixMs = readQuestUnixMs,
                ReadTimeValid = readValid,
                RequestedTimeValid = requestedValid && readValid,
                RequestedTimeQuestUnixMs = requestedQuestMs,
                RequestedTimePcMs = requestedPcMs,
                RequestedPcTimeValid = requestedPcValid,
                SourceSampleTimeValid = sourceSampleValid && readValid,
                SourceSampleTimeQuestUnixMs = sourceQuestMs,
                SourceSampleTimePcMs = sourcePcMs,
                SourceSamplePcTimeValid = sourcePcValid,
                PoseTimeOvrS = poseOvrS,
                PoseTimeQuestUnixMs = poseQuestMs,
                PoseTimePcMs = posePcMs,
                PoseTimeValid = poseValid,
                PosePcTimeValid = posePcValid,
                RequestedMinusSampleMs = requestedValid && sourceSampleValid
                    ? (float)((requestedOvrS - sourceSampleOvrS) * 1000d)
                    : 0f,
                ReadMinusSampleMs = readValid && sourceSampleValid
                    ? (float)((readOvrS - sourceSampleOvrS) * 1000d)
                    : 0f,
                BridgeSpanMs = bridgeSpanMs,
                SourceSampleRepeated = sourceRepeated,
                TimestampDiscontinuity = timestampDiscontinuity,
                TimestampSource = timestampSource,
                Palm = palm,
                Wrist = wrist,
                SyncValid = sync.IsReady,
                ClockDiffVrMinusPcMs = sync.ClockDiff,
                SyncRttMs = sync.RoundTripTimeMs,
                SyncAgeMs = sync.AgeMs,
                OffsetUncertaintyMs = sync.OffsetUncertaintyMs,
                SyncSampleCount = sync.SampleCount
            };

            if (requestedValid)
            {
                stream.LastRequestedTimeOvrS = requestedOvrS;
            }
            if (sourceSampleValid)
            {
                stream.LastSourceSampleTimeOvrS = sourceSampleOvrS;
            }
            return true;
        }

        private static RigidPoseValue ConvertPose(
            OVRPlugin.HandState state,
            int index)
        {
            Vector3 position =
                state.BonePositions[index].FromFlippedZVector3f();
            Quaternion rotation =
                state.BoneRotations[index].FromFlippedZQuatf();
            float magnitudeSquared = rotation.x * rotation.x +
                rotation.y * rotation.y +
                rotation.z * rotation.z +
                rotation.w * rotation.w;
            if (!IsFinite(position.x) ||
                !IsFinite(position.y) ||
                !IsFinite(position.z) ||
                !IsFinite(rotation.x) ||
                !IsFinite(rotation.y) ||
                !IsFinite(rotation.z) ||
                !IsFinite(rotation.w) ||
                !IsFinite(magnitudeSquared) ||
                magnitudeSquared <= 1e-6f)
            {
                return default;
            }

            float inverseMagnitude = 1f / Mathf.Sqrt(magnitudeSquared);
            return new RigidPoseValue
            {
                Valid = true,
                Px = position.x,
                Py = position.y,
                Pz = position.z,
                Qx = rotation.x * inverseMagnitude,
                Qy = rotation.y * inverseMagnitude,
                Qz = rotation.z * inverseMagnitude,
                Qw = rotation.w * inverseMagnitude
            };
        }

        private void QueueForTransport(HandRigidPoseSample sample)
        {
            if (m_PendingBatch.Count >= MaximumBatchSamples &&
                !SendPendingBatch(Channels.Unreliable))
            {
                m_TransportDroppedSamples++;
                return;
            }

            if (m_PendingBatch.Count == 0)
            {
                m_PendingBatch.ProtocolVersion =
                    HandRigidPoseProtocol.CurrentVersion;
                m_PendingBatch.SessionId = m_SessionId;
                m_BatchStartedOvrS = OVRPlugin.GetTimeInSeconds();
            }

            switch (m_PendingBatch.Count)
            {
                case 0:
                    m_PendingBatch.Sample0 = sample;
                    break;
                case 1:
                    m_PendingBatch.Sample1 = sample;
                    break;
                case 2:
                    m_PendingBatch.Sample2 = sample;
                    break;
                case 3:
                    m_PendingBatch.Sample3 = sample;
                    break;
                default:
                    m_TransportDroppedSamples++;
                    return;
            }

            m_PendingBatch.Count++;
            if (m_PendingBatch.Count >= MaximumBatchSamples)
            {
                SendPendingBatch(Channels.Unreliable);
            }
        }

        private bool SendPendingBatch(int channelId)
        {
            if (m_PendingBatch.Count == 0)
            {
                return true;
            }
            if (!NetworkClient.active ||
                !NetworkClient.ready ||
                NetworkClient.connection == null)
            {
                m_SendFailures++;
                return false;
            }

            try
            {
                NetworkClient.Send(m_PendingBatch, channelId);
                CountSentSample(m_PendingBatch.Sample0, 0);
                CountSentSample(m_PendingBatch.Sample1, 1);
                CountSentSample(m_PendingBatch.Sample2, 2);
                CountSentSample(m_PendingBatch.Sample3, 3);
                ResetPendingBatch();
                return true;
            }
            catch (Exception)
            {
                // Do not format/log on the sampling path. The final status and
                // summary expose this failure count to the operator.
                m_SendFailures++;
                return false;
            }
        }

        private void CountSentSample(HandRigidPoseSample sample, byte index)
        {
            if (index >= m_PendingBatch.Count)
            {
                return;
            }

            if (sample.Hand == RecordedHand.Left)
            {
                m_LeftStream.SamplesSent++;
            }
            else
            {
                m_RightStream.SamplesSent++;
            }
        }

        private void ResetPendingBatch()
        {
            m_PendingBatch = default;
            m_BatchStartedOvrS = 0d;
        }

        private bool PublishStatus(
            uint sessionId,
            string reason,
            bool available,
            HandRigidPoseStatusKind kind)
        {
            if (!NetworkClient.active ||
                !NetworkClient.ready ||
                NetworkClient.connection == null)
            {
                return false;
            }

            try
            {
                NetworkClient.Send(new HandRigidPoseStatusMessage
                {
                    ProtocolVersion = HandRigidPoseProtocol.CurrentVersion,
                    SessionId = sessionId,
                    Kind = kind,
                    Available = available,
                    Recording = m_Recording,
                    LeftApiAttempts = m_LeftStream.ApiAttemptCount,
                    RightApiAttempts = m_RightStream.ApiAttemptCount,
                    LeftRowCandidates = m_LeftStream.RowCandidateCount,
                    RightRowCandidates = m_RightStream.RowCandidateCount,
                    LeftSamplesSent = m_LeftStream.SamplesSent,
                    RightSamplesSent = m_RightStream.SamplesSent,
                    SendFailures = m_SendFailures,
                    TransportDroppedSamples = m_TransportDroppedSamples,
                    Reason = reason ?? string.Empty
                });
                return true;
            }
            catch (Exception)
            {
                m_SendFailures++;
                return false;
            }
        }

        private static bool IsFinitePositive(double value)
        {
            return HandRigidPoseTime.IsFinite(value) && value > 0d;
        }

        private static bool IsFiniteNonNegative(double value)
        {
            return HandRigidPoseTime.IsFinite(value) && value >= 0d;
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }
    }
}
