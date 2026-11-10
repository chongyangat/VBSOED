using System;
using GameMain;
using UnityEngine;

namespace GameLogic
{
    public partial class GazeDataSender
    {
        // Main-thread, once per application eye read. Optional calibration
        // subscribers copy values before the ordinary latest-value UDP buffer.
        public static event Action<GazeDataSender, EyeGeometrySample, OVRCameraRig> ScientificSampleCaptured;
        public OVRCameraRig ScientificRig => m_ScientificRig;
        [Header("Scientific eye geometry (append-only recording)")]
        [Tooltip("Explicit Quest rig binding. Never substitute the PC observer Camera.main.")]
        [SerializeField] private OVRCameraRig m_ScientificRig;
        [SerializeField] private LayerMask m_ScientificHitMask = 20177;
        [SerializeField] private float m_ScientificMaxDistance = 1000f;
        [SerializeField] private float m_ScientificMinimumHitConfidence = 0.5f;
        private static long s_LastGeometrySession;
        private long m_GeometrySession;
        private uint m_GeometrySequence;
        private int m_GeometryCaptureFrame = -1;
        private EyeGeometrySample m_LastConstructedGeometry;

        private void ResetScientificCapture()
        {
            // Two enables can occur on one wall-clock tick. The ID is a capture
            // identity, never a sensor timestamp. OnEnable runs on the main thread.
            m_GeometrySession = s_LastGeometrySession = Math.Max(DateTime.UtcNow.Ticks, s_LastGeometrySession + 1);
            m_GeometrySequence = 0;
            EyeHitColliderRegistry.BeginEyeSession(m_GeometrySession, m_ScientificHitMask);
            m_GeometryCaptureFrame = -1;
            lock (m_LockObj) m_HasGeometrySample = false;
            if (m_ScientificRig == null)
                UnityEngine.Debug.LogWarning("EyeGeometry: no Quest rig assigned; world rays will be explicitly invalid.");
        }

        private void LateUpdate()
        {
            // Old GetGazePoint only calls UpdateGazePosition when a collider is
            // hit. Still capture no-hit/invalid frames, without changing its old
            // display or DLL inputs. Normal frames reuse the existing SDK query.
            if (m_GeometryCaptureFrame == Time.frameCount) return;
            bool read = OVRPlugin.GetEyeGazesState(OVRPlugin.Step.Render, -1, ref m_EyeGazesState);
            double readOvr = OVRPlugin.GetTimeInSeconds();
            double readQuest = UDPClockSync.GetLocalUnixTimeMsD();
            EyeGeometrySample sample = CaptureScientificGeometry(read, readQuest, readOvr,
                read ? m_EyeGazesState.Time : 0d, 1);
            lock (m_LockObj)
            {
                m_GeometrySample = sample;
                m_HasGeometrySample = true;
            }
        }

        private EyeGeometrySample CaptureScientificGeometry(bool read, double readQuest,
            double readOvr, double poseOvr, byte phase)
        {
            if (m_GeometryCaptureFrame == Time.frameCount) return m_LastConstructedGeometry;
            m_GeometryCaptureFrame = Time.frameCount;
            var sample = new EyeGeometrySample
            {
                Session = m_GeometrySession,
                SceneLoadEpoch = EyeHitColliderRegistry.EpochForSample(m_GeometrySession, m_ScientificHitMask),
                Sequence = ++m_GeometrySequence,
                Frame = Time.frameCount,
                Phase = phase,
                ReadQuestMs = readQuest,
                ReadOvrSeconds = EyeGeometryCodec.Finite(readOvr) ? readOvr : 0d,
                PoseOvrSeconds = EyeGeometryCodec.Finite(poseOvr) ? poseOvr : 0d,
                LayerMask = m_ScientificHitMask,
                MaxDistance = EyeGeometryCodec.Finite(m_ScientificMaxDistance) && m_ScientificMaxDistance > 0
                    ? m_ScientificMaxDistance : 1000f,
                MinimumHitConfidence = EyeGeometryCodec.Finite(m_ScientificMinimumHitConfidence)
                    ? Mathf.Clamp01(m_ScientificMinimumHitConfidence) : 0.5f
            };
            Transform trackingSpace = m_ScientificRig != null ? m_ScientificRig.trackingSpace : null;
            bool worldValid = trackingSpace != null && EyeGeometryCodec.Finite(trackingSpace.position)
                && Finite(trackingSpace.rotation) && EyeGeometryCodec.Finite(trackingSpace.lossyScale)
                && trackingSpace.lossyScale.x > 0 && trackingSpace.lossyScale.y > 0 && trackingSpace.lossyScale.z > 0;
            if (worldValid)
            {
                sample.Flags |= EyeGeometryFlags.WorldTransform;
                sample.WorldScale = trackingSpace.lossyScale;
            }
            if (read && m_EyeGazesState.EyeGazes != null && m_EyeGazesState.EyeGazes.Length >= 2)
            {
                sample.Flags |= EyeGeometryFlags.SdkRead;
                if (IsPositiveFinite(readQuest) && IsPositiveFinite(readOvr) && IsPositiveFinite(poseOvr))
                    sample.Flags |= EyeGeometryFlags.Timing;
                OVRPlugin.EyeGazeState left = m_EyeGazesState.EyeGazes[(int)OVRPlugin.Eye.Left];
                OVRPlugin.EyeGazeState right = m_EyeGazesState.EyeGazes[(int)OVRPlugin.Eye.Right];
                sample.LeftConfidence = SafeConfidence(left.Confidence);
                sample.RightConfidence = SafeConfidence(right.Confidence);
                if (left.IsValid) sample.Flags |= EyeGeometryFlags.LeftSdkValid;
                if (right.IsValid) sample.Flags |= EyeGeometryFlags.RightSdkValid;
                if (worldValid)
                {
                    if (TryWorldRay(left, trackingSpace, out sample.LeftOrigin, out sample.LeftDirection))
                        sample.Flags |= EyeGeometryFlags.LeftRay;
                    if (TryWorldRay(right, trackingSpace, out sample.RightOrigin, out sample.RightDirection))
                        sample.Flags |= EyeGeometryFlags.RightRay;
                }
                if (sample.Has(EyeGeometryFlags.LeftRay) && sample.Has(EyeGeometryFlags.RightRay))
                {
                    Vector3 sum = sample.LeftDirection + sample.RightDirection;
                    if (sum.sqrMagnitude > 0.000001f)
                    {
                        sample.CombinedOrigin = (sample.LeftOrigin + sample.RightOrigin) * 0.5f;
                        sample.CombinedDirection = sum.normalized;
                        sample.Flags |= EyeGeometryFlags.CombinedRay;
                        if (sample.LeftConfidence >= sample.MinimumHitConfidence
                            && sample.RightConfidence >= sample.MinimumHitConfidence)
                        {
                            sample.Flags |= EyeGeometryFlags.RaycastAttempted;
                            // One extra cast, not three. Left/right SDK rays remain
                            // available for offline work; no per-eye hit is claimed.
                            if (Physics.Raycast(sample.CombinedOrigin, sample.CombinedDirection,
                                out RaycastHit hit, sample.MaxDistance, sample.LayerMask, QueryTriggerInteraction.Ignore)
                                && EyeGeometryCodec.Finite(hit.point) && EyeGeometryCodec.Finite(hit.distance)
                                && hit.distance >= 0 && hit.distance <= sample.MaxDistance)
                            {
                                sample.Flags |= EyeGeometryFlags.Hit;
                                sample.HitPoint = hit.point; // NO display offset
                                sample.HitDistance = hit.distance;
                                var collider = hit.collider;
                                sample.ColliderInstanceId = collider != null ? collider.GetInstanceID() : 0;
                                EyeHitColliderRegistry.ObserveHit(collider, sample.Session, sample.Frame);
                            }
                        }
                    }
                }
            }
            EyeHitColliderRegistry.FinishSample(sample.Session, sample.Frame);
            m_LastConstructedGeometry = sample;
            ScientificSampleCaptured?.Invoke(this, sample, m_ScientificRig);
            return sample;
        }

        private static bool TryWorldRay(OVRPlugin.EyeGazeState eye, Transform trackingSpace,
            out Vector3 origin, out Vector3 direction)
        {
            origin = direction = Vector3.zero;
            if (!eye.IsValid || !EyeGeometryCodec.Finite(eye.Confidence) || eye.Confidence < 0 || eye.Confidence > 1) return false;
            // ToOVRPose performs handedness conversion, not a world transform.
            OVRPose pose = eye.Pose.ToOVRPose();
            if (!EyeGeometryCodec.Finite(pose.position) || !Finite(pose.orientation)) return false;
            float norm = pose.orientation.x * pose.orientation.x + pose.orientation.y * pose.orientation.y
                + pose.orientation.z * pose.orientation.z + pose.orientation.w * pose.orientation.w;
            if (Math.Abs(norm - 1f) > 0.01f) return false;
            Vector3 worldOrigin = trackingSpace.TransformPoint(pose.position);
            Vector3 worldDirection = trackingSpace.TransformVector(pose.orientation * Vector3.forward);
            if (!EyeGeometryCodec.Finite(worldOrigin) || !EyeGeometryCodec.Finite(worldDirection)
                || worldDirection.sqrMagnitude < 0.000001f) return false;
            origin = worldOrigin;
            direction = worldDirection.normalized;
            return true;
        }

        private static float SafeConfidence(float value) => EyeGeometryCodec.Finite(value)
            ? Mathf.Clamp01(value) : 0f;
        private static bool Finite(Quaternion q) => EyeGeometryCodec.Finite(q.x)
            && EyeGeometryCodec.Finite(q.y) && EyeGeometryCodec.Finite(q.z) && EyeGeometryCodec.Finite(q.w);
    }
}
