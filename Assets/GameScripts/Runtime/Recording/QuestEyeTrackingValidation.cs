using System;
using GameLogic;
using Mirror;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace GameMain
{
    /// <summary>Independent 13-point validation over the existing application eye-read stream.</summary>
    public sealed class QuestEyeTrackingValidation : MonoBehaviour
    {
        private static QuestEyeTrackingValidation s_Instance;
        public static bool IsRunning => s_Instance != null && s_Instance.m_Running;
        public static Func<string> PreflightCheck;
        public static event Action<bool> RunningChanged;
        private NetworkConnectionToServer m_RegisteredConnection;
        private GazeDataSender m_Source;
        private OVRCameraRig m_Rig;
        private OVRDisplay m_Display;
        private EyeTrackingValidationView m_View;
        private EyeMotionCalibrationVisualIsolation m_VisualIsolation;
        private EyeTrackingValidationRenderQualityScope m_RenderQuality;
        private EyeTrackingValidationStatus m_Status;
        private EyeTrackingValidationBatch m_Batch;
        private Vector3 m_TrackingPosition, m_TrackingScale, m_ReferencePosition;
        private Quaternion m_TrackingRotation, m_ReferenceRotation;
        private int[] m_Order;
        private float m_Distance;
        private double m_StartTime, m_LastEyeAt, m_LastStatusAt, m_BatchAt, m_LastPresentationAt;
        private double m_LastEyePoseTime;
        private int m_LastRenderedFrame = -1;
        private ulong m_ValidMeasurementSamples;
        private bool m_Running;
        private Presentation m_Presentation, m_PreviousPresentation;

        private struct Presentation
        {
            public EyeTrackingValidationStage Stage;
            public int TrialIndex, TargetIndex, Repetition;
            public double TargetAt, OnsetOvrSeconds;
            public int OnsetUnityFrame;
            public Vector3 Position;
            public Quaternion Rotation;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
#if !MANAGER_SERVER
            if (s_Instance != null) return;
            var host = new GameObject("[Quest] 13 Point Eye Tracking Validation");
            DontDestroyOnLoad(host);
            host.AddComponent<QuestEyeTrackingValidation>();
#endif
        }

        private void Awake()
        {
            if (s_Instance != null && s_Instance != this) { Destroy(gameObject); return; }
            s_Instance = this;
        }

        private void OnEnable()
        {
#if !MANAGER_SERVER
            GazeDataSender.ScientificSampleCaptured += OnEyeSample;
            SceneManager.activeSceneChanged += OnSceneChanged;
            Application.onBeforeRender += OnBeforeRender;
#endif
        }

        private void Update()
        {
#if !MANAGER_SERVER
            var connection = NetworkClient.connection;
            if (!ReferenceEquals(connection, m_RegisteredConnection))
            {
                if (m_Running) End(EyeTrackingValidationStage.Failed, "Quest connection changed.");
                m_RegisteredConnection = connection;
                if (connection != null) NetworkClient.ReplaceHandler<EyeTrackingValidationControl>(OnControl);
            }
            if (!m_Running) return;
            double now = Time.realtimeSinceStartupAsDouble;
            if (!NetworkClient.active || !NetworkClient.ready || connection == null)
            { End(EyeTrackingValidationStage.Failed, "Quest connection is not ready."); return; }
            if (m_Rig == null || m_Source == null || !m_Source.isActiveAndEnabled || !m_Rig.isActiveAndEnabled)
            { End(EyeTrackingValidationStage.Failed, "Quest eye source or camera rig became unavailable."); return; }
            if (!TrackingSpaceUnchanged())
            { End(EyeTrackingValidationStage.Failed, "Tracking origin changed. Re-run validation after resetting."); return; }
            try { m_VisualIsolation?.Maintain(); }
            catch (Exception e)
            { End(EyeTrackingValidationStage.Failed, "Validation display became unavailable: " + e.Message); return; }
            if (now - m_LastEyeAt > 2 || now - m_LastPresentationAt > 2)
            { End(EyeTrackingValidationStage.Failed, "Application eye samples or render callbacks stopped for two seconds."); return; }
            if (OVRInput.GetDown(OVRInput.Button.Two))
            { End(EyeTrackingValidationStage.Cancelled, "Cancelled with Quest B/Y button."); return; }
            if (m_Batch.Count > 0 && now - m_BatchAt >= 0.025 && !SendBatch())
            { End(EyeTrackingValidationStage.Failed, "Mirror sample send failed."); return; }
            RefreshStatus(now);
            if (now - m_LastStatusAt >= 0.2) PublishStatus();
#endif
        }

        private void OnControl(EyeTrackingValidationControl control)
        {
            if (control.Session == 0) return;
            if (control.Version != EyeTrackingValidationProtocol.Version)
            { SendRejection(control.Session, "13-point validation protocol version mismatch; update both applications."); return; }
            if (!control.Start)
            {
                if (m_Running && control.Session == m_Status.Session)
                    End(EyeTrackingValidationStage.Cancelled, "Stopped by PC operator.");
                return;
            }
            if (m_Running)
            {
                if (control.Session == m_Status.Session) PublishStatus();
                else SendRejection(control.Session, "Another eye tracking validation is already active.");
                return;
            }
            if (control.Session == m_Status.Session) { PublishStatus(); return; }
            if (QuestEyeMotionCalibration.IsRunning)
            { SendRejection(control.Session, "Finish/cancel the eye/head motion task first."); return; }
            if (!NetworkClient.ready) { SendRejection(control.Session, "Quest is not ready."); return; }
            int repetitions = EyeTrackingValidationProtocol.ResolveRepetitions(control.Repetitions);
            float distance = control.DistanceMeters == 0 ? EyeTrackingValidationProtocol.DefaultDistanceMeters : control.DistanceMeters;
            if (repetitions < 1 || repetitions > EyeTrackingValidationProtocol.MaximumRepetitions ||
                !EyeTrackingValidationProtocol.IsSupportedDistance(distance))
            { SendRejection(control.Session, "Unsupported repetitions or target distance."); return; }
            m_Source = null;
            foreach (var source in FindObjectsOfType<GazeDataSender>())
            {
                if (!source.isActiveAndEnabled || source.ScientificRig == null || !source.ScientificRig.isActiveAndEnabled) continue;
                if (m_Source != null) { SendRejection(control.Session, "Multiple active scientific eye sources."); return; }
                m_Source = source;
            }
            if (m_Source == null) { SendRejection(control.Session, "Enter the experiment scene: no active scientific eye source/rig."); return; }
            m_Rig = m_Source.ScientificRig;
            if (m_Rig.centerEyeAnchor == null || m_Rig.trackingSpace == null)
            { SendRejection(control.Session, "Quest rig anchors are unavailable."); return; }
            if (!UDPClockSync.GetSnapshot().IsReady)
            { SendRejection(control.Session, "Quest-PC clock synchronization is not ready."); return; }
            try
            {
                var checks = PreflightCheck;
                if (checks != null)
                    foreach (Func<string> check in checks.GetInvocationList())
                    {
                        string problem = check();
                        if (!string.IsNullOrEmpty(problem)) { SendRejection(control.Session, problem); return; }
                    }
                m_Status = new EyeTrackingValidationStatus { Version = EyeTrackingValidationProtocol.Version,
                    Session = control.Session, Stage = EyeTrackingValidationStage.Preparing,
                    TrialIndex = -1, TargetIndex = -1, Repetition = -1,
                    DeviceModel = SystemInfo.deviceModel, OperatingSystem = SystemInfo.operatingSystem,
                    ApplicationVersion = Application.version, RuntimeVersion = OVRPlugin.version.ToString(),
                    Reason = "13-point validation; complete headset system eye calibration before starting. No correction is fitted." };
                m_Running = true;
                RunningChanged?.Invoke(true);
                var tracking = m_Rig.trackingSpace;
                m_TrackingPosition = tracking.position; m_TrackingRotation = tracking.rotation; m_TrackingScale = tracking.lossyScale;
                if (!EyeGeometryCodec.Finite(m_TrackingScale) || Vector3.Distance(m_TrackingScale, Vector3.one) > 0.001f)
                    throw new InvalidOperationException("13-point assessment requires unit tracking scale (1 Unity unit = 1 metre).");
                var head = m_Rig.centerEyeAnchor;
                if (!EyeGeometryCodec.Finite(head.position) || !EyeGeometryCodec.Finite(head.forward) ||
                    Mathf.Abs(Vector3.Dot(head.forward.normalized, Vector3.up)) > 0.9f)
                    throw new InvalidOperationException("Look approximately forward before starting.");
                m_ReferencePosition = head.position;
                // Fixed initial eye-centre reference. Never follows subsequent head motion.
                // Preserve initial forward elevation; world up fixes the horizontal axis.
                m_ReferenceRotation = Quaternion.LookRotation(head.forward, Vector3.up);
                m_Distance = distance;
                m_Order = EyeTrackingValidationProtocol.BuildTrialOrder(control.Seed, repetitions);
                m_Presentation = new Presentation { Stage = EyeTrackingValidationStage.Preparing,
                    TrialIndex = -1, TargetIndex = -1, Repetition = -1, OnsetUnityFrame = -1, Rotation = m_ReferenceRotation };
                m_PreviousPresentation = m_Presentation;
                m_LastRenderedFrame = -1;
                m_LastEyePoseTime = double.NaN; m_Batch = default; m_ValidMeasurementSamples = 0;
                m_View = EyeTrackingValidationView.Create(transform, m_ReferencePosition, m_ReferenceRotation, distance);
                m_VisualIsolation = EyeMotionCalibrationVisualIsolation.Begin(m_Rig, m_View.gameObject);
                m_RenderQuality = EyeTrackingValidationRenderQualityScope.Begin();
                m_Display = OVRManager.display;
                if (m_Display != null) m_Display.RecenteredPose += OnRecentered;
                m_StartTime = m_LastEyeAt = m_LastPresentationAt = Time.realtimeSinceStartupAsDouble;
                PublishStatus();
            }
            catch (Exception e)
            {
                if (m_Running) End(EyeTrackingValidationStage.Failed, "Start failed: " + e.Message);
                else SendRejection(control.Session, "Start preflight failed: " + e.Message);
            }
        }

        // Commit a visible target only at the application's render boundary.
        // This is observable application timing, not headset photon/exposure timing.
        private void OnBeforeRender()
        {
            if (!m_Running || m_LastRenderedFrame == Time.frameCount) return;
            try
            {
                if (m_VisualIsolation == null || !m_VisualIsolation.IsActive || m_View == null)
                { End(EyeTrackingValidationStage.Failed, "Validation display isolation stopped."); return; }
                if (!TrackingSpaceUnchanged())
                { End(EyeTrackingValidationStage.Failed, "Tracking transform changed before rendering."); return; }
                m_VisualIsolation.Maintain();
                double now = Time.realtimeSinceStartupAsDouble;
                m_LastPresentationAt = now;
                m_PreviousPresentation = m_Presentation;
                m_LastRenderedFrame = Time.frameCount;
                bool next = m_Presentation.Stage == EyeTrackingValidationStage.Preparing
                    ? now - m_StartTime >= EyeTrackingValidationProtocol.PreparationSeconds
                    : now - m_Presentation.TargetAt >= EyeTrackingValidationProtocol.TrialSeconds;
                if (next)
                {
                    int trial = m_Presentation.TrialIndex + 1;
                    if (trial >= m_Order.Length)
                    {
                        End(m_ValidMeasurementSamples > 0 ? EyeTrackingValidationStage.Completed : EyeTrackingValidationStage.Failed,
                            m_ValidMeasurementSamples > 0 ? "Collection complete. Review per-target accuracy, precision and data validity."
                            : "No valid eye rays during measurement stages. Check eye tracking permission/system calibration.");
                        return;
                    }
                    int target = m_Order[trial];
                    Vector3 direction = m_ReferenceRotation * EyeTrackingValidationProtocol.TargetDirection(target);
                    m_Presentation = new Presentation { Stage = EyeTrackingValidationStage.Settling,
                        TrialIndex = trial, TargetIndex = target, Repetition = trial / EyeTrackingValidationProtocol.TargetCount,
                        Position = m_ReferencePosition + direction * m_Distance,
                        Rotation = Quaternion.LookRotation(direction, m_ReferenceRotation * Vector3.up),
                        TargetAt = now, OnsetUnityFrame = Time.frameCount };
                }
                else if (m_Presentation.Stage == EyeTrackingValidationStage.Settling &&
                    now - m_Presentation.TargetAt >= EyeTrackingValidationProtocol.SettlingSeconds)
                    m_Presentation.Stage = EyeTrackingValidationStage.Measuring;
                m_View.ShowPresentation(m_Presentation.Stage, m_Presentation.Position, m_Presentation.Rotation,
                    EyeTrackingValidationProtocol.PreparationSeconds - (now - m_StartTime));
                if (next)
                {
                    m_Presentation.OnsetOvrSeconds = OVRPlugin.GetTimeInSeconds();
                    // Start the dwell AFTER applying the visual target so setup
                    // work cannot shorten its five-second presentation window.
                    m_Presentation.TargetAt = Time.realtimeSinceStartupAsDouble;
                }
                RefreshStatus(Time.realtimeSinceStartupAsDouble);
                if (m_PreviousPresentation.Stage != m_Presentation.Stage || m_PreviousPresentation.TrialIndex != m_Presentation.TrialIndex)
                    PublishStatus();
            }
            catch (Exception e) { End(EyeTrackingValidationStage.Failed, "Validation presentation failed: " + e.Message); }
        }

        private void OnEyeSample(GazeDataSender source, EyeGeometrySample eye, OVRCameraRig rig)
        {
            if (!m_Running || source != m_Source || rig != m_Rig) return;
            try
            {
                if (m_VisualIsolation == null || !m_VisualIsolation.IsActive)
                { End(EyeTrackingValidationStage.Failed, "Validation display isolation stopped."); return; }
                if (!TrackingSpaceUnchanged())
                { End(EyeTrackingValidationStage.Failed, "Tracking transform changed during eye capture."); return; }
                double now = Time.realtimeSinceStartupAsDouble;
                m_LastEyeAt = now;
                // Normally scientific reads precede onBeforeRender (Update/LateUpdate).
                // If a subscriber reads later in the same frame, its new target has
                // not yet completed a render: retain the preceding presentation.
                Presentation presented = eye.Frame <= m_LastRenderedFrame ? m_PreviousPresentation : m_Presentation;
                var sync = UDPClockSync.GetSnapshot();
                OVRPlugin.PoseStatef raw = OVRPlugin.GetNodePoseStateImmediate(OVRPlugin.Node.EyeCenter);
                OVRPlugin.PoseStatef render = OVRPlugin.GetNodePoseStateRaw(OVRPlugin.Node.EyeCenter, OVRPlugin.Step.Render);
                double headReadOvr = OVRPlugin.GetTimeInSeconds(), headReadQuest = UDPClockSync.GetLocalUnixTimeMsD();
                bool tracked = OVRPlugin.GetNodePositionValid(OVRPlugin.Node.EyeCenter) &&
                    OVRPlugin.GetNodeOrientationValid(OVRPlugin.Node.EyeCenter);
                ulong sequence = ++m_Status.SampleCount;
                double elapsed = now - m_StartTime;
                double trialElapsed = presented.TrialIndex >= 0 ? Math.Max(0, now - presented.TargetAt) : 0;
                var capture = new EyeMotionCalibrationSample { Session = m_Status.Session, Sequence = sequence,
                    Stage = presented.Stage == EyeTrackingValidationStage.Measuring ? EyeMotionCalibrationStage.Validation : EyeMotionCalibrationStage.Preparing,
                    Elapsed = elapsed, StageElapsed = trialElapsed, Eye = eye,
                    EyeSourceRepeated = eye.Has(EyeGeometryFlags.Timing) && Math.Abs(eye.PoseOvrSeconds - m_LastEyePoseTime) < 1e-9,
                    TrackingWorldPosition = m_TrackingPosition, TrackingWorldRotation = m_TrackingRotation,
                    TrackingWorldScale = m_TrackingScale, TargetPosition = presented.Position, TargetRotation = presented.Rotation,
                    HeadReadOvrSeconds = headReadOvr, HeadReadQuestMs = headReadQuest,
                    HeadRawTimeOvrSeconds = raw.Time, HeadRenderTimeOvrSeconds = render.Time,
                    HeadRaw = CopyPose(raw, tracked), HeadRender = CopyPose(render, tracked),
                    SyncValid = sync.IsReady, ClockDiff = sync.ClockDiff, SyncRttMs = sync.RoundTripTimeMs,
                    SyncAgeMs = sync.AgeMs, SyncUncertaintyMs = sync.OffsetUncertaintyMs, SyncSampleCount = sync.SampleCount };
                // SDK pose time is an API expression timestamp. Repetition is a
                // diagnostic only: it is not claimed to identify sensor exposures.
                if (eye.Has(EyeGeometryFlags.Timing)) m_LastEyePoseTime = eye.PoseOvrSeconds;
                if (presented.Stage == EyeTrackingValidationStage.Measuring && eye.Has(EyeGeometryFlags.SdkRead) &&
                    eye.Has(EyeGeometryFlags.WorldTransform) &&
                    ((eye.Has(EyeGeometryFlags.LeftSdkValid) && eye.Has(EyeGeometryFlags.LeftRay)) ||
                    (eye.Has(EyeGeometryFlags.RightSdkValid) && eye.Has(EyeGeometryFlags.RightRay)))) m_ValidMeasurementSamples++;
                var sample = new EyeTrackingValidationSample { Session = m_Status.Session, Sequence = sequence,
                    Stage = presented.Stage, Elapsed = elapsed, TrialElapsed = trialElapsed,
                    TrialIndex = presented.TrialIndex, TargetIndex = presented.TargetIndex, Repetition = presented.Repetition,
                    TargetOnsetOvrSeconds = presented.OnsetOvrSeconds, TargetUnityFrame = presented.OnsetUnityFrame, Capture = capture };
                if (m_Batch.Count == 0)
                {
                    m_BatchAt = now; m_Batch.Version = EyeTrackingValidationProtocol.Version;
                    m_Batch.Session = m_Status.Session; m_Batch.Sample0 = sample; m_Batch.Count = 1;
                }
                else { m_Batch.Sample1 = sample; m_Batch.Count = 2; }
                if (m_Batch.Count == 2 && !SendBatch()) End(EyeTrackingValidationStage.Failed, "Mirror sample send failed.");
            }
            catch (Exception e) { End(EyeTrackingValidationStage.Failed, "Validation eye capture failed: " + e.Message); }
        }

        private static RigidPoseValue CopyPose(OVRPlugin.PoseStatef state, bool tracked)
        {
            OVRPose p = state.Pose.ToOVRPose();
            Quaternion q = p.orientation;
            float norm = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
            bool valid = tracked && EyeGeometryCodec.Finite(state.Time) && state.Time > 0 &&
                EyeGeometryCodec.Finite(p.position) && EyeGeometryCodec.Finite(norm) && Math.Abs(norm - 1) < 0.01f;
            return new RigidPoseValue { Valid = valid, Px = p.position.x, Py = p.position.y, Pz = p.position.z,
                Qx = q.x, Qy = q.y, Qz = q.z, Qw = q.w };
        }

        private bool TrackingSpaceUnchanged()
        {
            if (m_Rig == null || m_Rig.trackingSpace == null) return false;
            Transform t = m_Rig.trackingSpace;
            return EyeGeometryCodec.Finite(t.position) && EyeGeometryCodec.Finite(t.lossyScale) &&
                Vector3.Distance(t.position, m_TrackingPosition) < 0.001f &&
                Quaternion.Angle(t.rotation, m_TrackingRotation) < 0.05f &&
                Vector3.Distance(t.lossyScale, m_TrackingScale) < 0.0001f;
        }

        private void RefreshStatus(double now)
        {
            m_Status.Elapsed = Math.Max(0, now - m_StartTime);
            m_Status.Stage = m_Presentation.Stage;
            m_Status.TrialElapsed = m_Presentation.TrialIndex >= 0 ? Math.Max(0, now - m_Presentation.TargetAt) : 0;
            m_Status.TrialIndex = m_Presentation.TrialIndex; m_Status.TargetIndex = m_Presentation.TargetIndex;
            m_Status.Repetition = m_Presentation.Repetition;
            m_Status.TargetPosition = m_Presentation.Position; m_Status.TargetRotation = m_Presentation.Rotation;
        }

        private bool SendBatch()
        {
            if (m_Batch.Count == 0) return true;
            try
            {
                if (!NetworkClient.active || !NetworkClient.ready || NetworkClient.connection == null) return false;
                NetworkClient.Send(m_Batch, Channels.Reliable); m_Batch = default; return true;
            }
            catch (Exception e) { Debug.LogWarning("[EyeTrackingValidation] " + e.Message); return false; }
        }

        private void PublishStatus()
        {
            m_LastStatusAt = Time.realtimeSinceStartupAsDouble;
            try { if (NetworkClient.active && NetworkClient.connection != null) NetworkClient.Send(m_Status, Channels.Reliable); }
            catch (Exception e) { Debug.LogWarning("[EyeTrackingValidation] Status send failed: " + e.Message); }
        }

        private void SendRejection(uint session, string reason)
        {
            var status = new EyeTrackingValidationStatus { Version = EyeTrackingValidationProtocol.Version,
                Session = session, Stage = EyeTrackingValidationStage.Failed,
                TrialIndex = -1, TargetIndex = -1, Repetition = -1, Reason = reason };
            try { if (NetworkClient.active && NetworkClient.connection != null) NetworkClient.Send(status, Channels.Reliable); }
            catch (Exception e) { Debug.LogWarning("[EyeTrackingValidation] Rejection send failed: " + e.Message); }
        }

        private void End(EyeTrackingValidationStage stage, string reason)
        {
            if (!m_Running) { RestoreRenderQuality(); return; }
            m_Running = false;
            try
            {
                if (!SendBatch()) { stage = EyeTrackingValidationStage.Failed; reason += " Unsent sample batch."; }
                RefreshStatus(Time.realtimeSinceStartupAsDouble);
                m_Status.Stage = stage; m_Status.Reason = reason;
                PublishStatus(); // Same reliable channel AFTER the final samples.
            }
            finally
            {
                RestoreRenderQuality();
                if (m_Display != null) m_Display.RecenteredPose -= OnRecentered;
                m_Display = null;
                try { m_VisualIsolation?.Dispose(); }
                catch (Exception e) { Debug.LogError("[EyeTrackingValidation] Display restore failed: " + e.Message); }
                finally { m_VisualIsolation = null; }
                try { RunningChanged?.Invoke(false); }
                catch (Exception e) { Debug.LogError("[EyeTrackingValidation] Alignment restore failed: " + e.Message); }
                try { if (m_View != null) m_View.Close(); }
                catch (Exception e) { Debug.LogError("[EyeTrackingValidation] View cleanup failed: " + e.Message); }
                finally { m_View = null; m_Batch = default; }
            }
        }

        private void RestoreRenderQuality()
        {
            try { m_RenderQuality?.Dispose(); }
            catch (Exception e) { Debug.LogError("[EyeTrackingValidation] Render quality restore failed: " + e.Message); }
            finally { m_RenderQuality = null; }
        }

        private void OnRecentered() => End(EyeTrackingValidationStage.Failed, "Headset recentered; do not mix tracking origins.");
        private void OnSceneChanged(Scene previous, Scene current) => End(EyeTrackingValidationStage.Failed, "Active scene changed.");
        private void OnApplicationPause(bool paused) { if (paused) End(EyeTrackingValidationStage.Failed, "Quest application paused."); }
        private void OnApplicationFocus(bool focused) { if (!focused) End(EyeTrackingValidationStage.Failed, "Quest application lost focus."); }
        private void OnApplicationQuit() => End(EyeTrackingValidationStage.Cancelled, "Quest application is quitting.");
        private void OnDisable()
        {
            End(EyeTrackingValidationStage.Cancelled, "Quest validation module disabled.");
            GazeDataSender.ScientificSampleCaptured -= OnEyeSample;
            SceneManager.activeSceneChanged -= OnSceneChanged;
            Application.onBeforeRender -= OnBeforeRender;
            if (m_RegisteredConnection != null && NetworkClient.active) NetworkClient.UnregisterHandler<EyeTrackingValidationControl>();
            m_RegisteredConnection = null;
        }
        private void OnDestroy()
        {
            End(EyeTrackingValidationStage.Cancelled, "Quest validation module destroyed.");
            if (s_Instance == this) s_Instance = null;
        }
    }
}
