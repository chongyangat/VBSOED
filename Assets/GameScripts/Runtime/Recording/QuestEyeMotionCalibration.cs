using System;
using GameLogic;
using Mirror;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace GameMain
{
    /// <summary>Opt-in short Quest task; never modifies the four-timestamp clock algorithm.</summary>
    public sealed class QuestEyeMotionCalibration : MonoBehaviour
    {
        private static QuestEyeMotionCalibration s_Instance;
        public static bool IsRunning => s_Instance != null && s_Instance.m_Running;
        // Assembly-CSharp adapters may freeze mocap alignment without Runtime
        // taking a reverse dependency on the vendor/scene assembly.
        public static Func<string> PreflightCheck;
        public static event Action<bool> RunningChanged;
        private NetworkConnectionToServer m_RegisteredConnection;
        private GazeDataSender m_Source;
        private OVRCameraRig m_Rig;
        private OVRDisplay m_Display;
        private EyeMotionCalibrationView m_View;
        private EyeMotionCalibrationVisualIsolation m_VisualIsolation;
        private EyeMotionCalibrationStatus m_Status;
        private EyeMotionCalibrationBatch m_Batch;
        private Vector3 m_TrackingPosition, m_TrackingScale;
        private Quaternion m_TrackingRotation;
        private double m_StartTime, m_LastEyeAt, m_LastStatusAt, m_BatchAt;
        private double m_LastEyePoseTime;
        private bool m_Running;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
#if !MANAGER_SERVER
            if (s_Instance != null) return;
            var host = new GameObject("[Quest] Eye Motion Calibration");
            DontDestroyOnLoad(host);
            host.AddComponent<QuestEyeMotionCalibration>();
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
#endif
        }

        private void Update()
        {
#if !MANAGER_SERVER
            var connection = NetworkClient.connection;
            if (!ReferenceEquals(connection, m_RegisteredConnection))
            {
                if (m_Running) End(EyeMotionCalibrationStage.Failed, "Quest connection changed.");
                m_RegisteredConnection = connection;
                if (connection != null) NetworkClient.ReplaceHandler<EyeMotionCalibrationControl>(OnControl);
            }
            if (!m_Running) return;
            double now = Time.realtimeSinceStartupAsDouble;
            if (!NetworkClient.active || !NetworkClient.ready || connection == null)
            { End(EyeMotionCalibrationStage.Failed, "Quest connection is not ready."); return; }
            if (m_Rig == null || m_Source == null || !m_Source.isActiveAndEnabled || !m_Rig.isActiveAndEnabled)
            { End(EyeMotionCalibrationStage.Failed, "Quest eye source or camera rig became unavailable."); return; }
            if (!TrackingSpaceUnchanged())
            { End(EyeMotionCalibrationStage.Failed, "Tracking origin changed. Re-run calibration after resetting."); return; }
            try { m_VisualIsolation?.Maintain(); }
            catch (Exception e)
            { End(EyeMotionCalibrationStage.Failed, "Calibration display became unavailable: " + e.Message); return; }
            if (now - m_LastEyeAt > 2)
            { End(EyeMotionCalibrationStage.Failed, "No application eye samples for two seconds."); return; }
            if (OVRInput.GetDown(OVRInput.Button.Two))
            { End(EyeMotionCalibrationStage.Cancelled, "Cancelled with Quest B/Y button."); return; }
            UpdateStage(now);
            if (!m_Running) return;
            if (m_Batch.Count > 0 && now - m_BatchAt >= 0.025 && !SendBatch())
            { End(EyeMotionCalibrationStage.Failed, "Mirror sample send failed."); return; }
            if (now - m_LastStatusAt >= 0.2) PublishStatus();
#endif
        }

        private void OnControl(EyeMotionCalibrationControl control)
        {
            if (control.Version != EyeMotionCalibrationProtocol.Version || control.Session == 0) return;
            if (!control.Start)
            {
                if (m_Running && control.Session == m_Status.Session)
                    End(EyeMotionCalibrationStage.Cancelled, "Stopped by PC operator.");
                return;
            }
            if (m_Running)
            {
                if (control.Session == m_Status.Session) PublishStatus();
                else SendRejection(control.Session, "Another calibration is already active.");
                return;
            }
            if (control.Session == m_Status.Session) { PublishStatus(); return; }
            if (QuestEyeTrackingValidation.IsRunning)
            { SendRejection(control.Session, "Finish/cancel the 13-point eye tracking validation first."); return; }
            if (!NetworkClient.ready) { SendRejection(control.Session, "Quest is not ready."); return; }
            var sources = FindObjectsOfType<GazeDataSender>();
            m_Source = null;
            foreach (var source in sources)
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
                m_Status = new EyeMotionCalibrationStatus { Version = EyeMotionCalibrationProtocol.Version,
                    Session = control.Session, Stage = EyeMotionCalibrationStage.Preparing,
                    Reason = control.RigidBodyId < 0 ? "Eyes/head only; NO NOKOV selected." : "Acquiring; timing correction is NOT applied." };
                m_Running = true;
                RunningChanged?.Invoke(true);
                var tracking = m_Rig.trackingSpace;
                m_TrackingPosition = tracking.position; m_TrackingRotation = tracking.rotation; m_TrackingScale = tracking.lossyScale;
                var head = m_Rig.centerEyeAnchor;
                Vector3 forward = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
                if (forward.sqrMagnitude < 0.5f) throw new InvalidOperationException("Look approximately forward before starting.");
                m_Status.TargetPosition = head.position + forward * 1.5f;
                m_Status.TargetRotation = Quaternion.LookRotation(forward, Vector3.up);
                m_LastEyePoseTime = 0; m_Batch = default;
                m_View = EyeMotionCalibrationView.Create(transform, true);
                m_View.SetTargetPose(m_Status.TargetPosition, m_Status.TargetRotation);
                m_VisualIsolation = EyeMotionCalibrationVisualIsolation.Begin(m_Rig, m_View.gameObject);
                m_Display = OVRManager.display;
                if (m_Display != null) m_Display.RecenteredPose += OnRecentered;
                // Asset/UI setup must not consume the participant's first ten
                // seconds or the no-sample watchdog's startup grace period.
                m_StartTime = m_LastEyeAt = Time.realtimeSinceStartupAsDouble;
                PublishStatus();
            }
            catch (Exception e)
            {
                if (m_Running) End(EyeMotionCalibrationStage.Failed, "Start failed: " + e.Message);
                else SendRejection(control.Session, "Start preflight failed: " + e.Message);
            }
        }

        private void OnEyeSample(GazeDataSender source, EyeGeometrySample eye, OVRCameraRig rig)
        {
            if (!m_Running || source != m_Source || rig != m_Rig) return;
            try
            {
                // A before-render failure restores the scene immediately. Never
                // admit a later eye sample (or complete the task) before Update
                // notices that the black-field presentation has stopped.
                if (m_VisualIsolation == null || !m_VisualIsolation.IsActive)
                { End(EyeMotionCalibrationStage.Failed, "Calibration display isolation stopped."); return; }
                double now = Time.realtimeSinceStartupAsDouble;
                m_LastEyeAt = now;
                UpdateStage(now);
                if (!m_Running) return;
                if (!TrackingSpaceUnchanged())
                { End(EyeMotionCalibrationStage.Failed, "Tracking transform changed during eye capture."); return; }
                var sync = UDPClockSync.GetSnapshot();
                // Read head immediately after this exact eye application read.
                // Keep BOTH API read boundaries and SDK pose times; no assertion
                // that head and eye sensor exposures happened simultaneously.
                OVRPlugin.PoseStatef raw = OVRPlugin.GetNodePoseStateImmediate(OVRPlugin.Node.EyeCenter);
                OVRPlugin.PoseStatef render = OVRPlugin.GetNodePoseStateRaw(OVRPlugin.Node.EyeCenter, OVRPlugin.Step.Render);
                double headReadOvr = OVRPlugin.GetTimeInSeconds();
                double headReadQuest = UDPClockSync.GetLocalUnixTimeMsD();
                bool tracked = OVRPlugin.GetNodePositionValid(OVRPlugin.Node.EyeCenter) &&
                    OVRPlugin.GetNodeOrientationValid(OVRPlugin.Node.EyeCenter);
                var sample = new EyeMotionCalibrationSample { Session = m_Status.Session,
                    Sequence = ++m_Status.SampleCount, Stage = m_Status.Stage,
                    Elapsed = m_Status.Elapsed, StageElapsed = m_Status.StageElapsed, Eye = eye,
                    EyeSourceRepeated = eye.Has(EyeGeometryFlags.Timing) && Math.Abs(eye.PoseOvrSeconds - m_LastEyePoseTime) < 1e-9,
                    TrackingWorldPosition = m_TrackingPosition, TrackingWorldRotation = m_TrackingRotation,
                    TrackingWorldScale = m_TrackingScale, TargetPosition = m_Status.TargetPosition, TargetRotation = m_Status.TargetRotation,
                    HeadReadOvrSeconds = headReadOvr, HeadReadQuestMs = headReadQuest,
                    HeadRawTimeOvrSeconds = raw.Time, HeadRenderTimeOvrSeconds = render.Time,
                    HeadRaw = CopyPose(raw, tracked), HeadRender = CopyPose(render, tracked),
                    SyncValid = sync.IsReady, ClockDiff = sync.ClockDiff, SyncRttMs = sync.RoundTripTimeMs,
                    SyncAgeMs = sync.AgeMs, SyncUncertaintyMs = sync.OffsetUncertaintyMs, SyncSampleCount = sync.SampleCount };
                if (eye.Has(EyeGeometryFlags.Timing)) m_LastEyePoseTime = eye.PoseOvrSeconds;
                if (EyeMotionCalibrationProtocol.IsMeasurement(m_Status.Stage) &&
                    eye.Has(EyeGeometryFlags.CombinedRay) && eye.LeftConfidence >= eye.MinimumHitConfidence &&
                    eye.RightConfidence >= eye.MinimumHitConfidence && !sample.EyeSourceRepeated) m_Status.ValidEyeCount++;
                if (m_Batch.Count == 0)
                {
                    m_BatchAt = now; m_Batch.Version = EyeMotionCalibrationProtocol.Version;
                    m_Batch.Session = m_Status.Session; m_Batch.Sample0 = sample; m_Batch.Count = 1;
                }
                else { m_Batch.Sample1 = sample; m_Batch.Count = 2; }
                m_View?.ShowSample(sample);
                if (m_Batch.Count == 2 && !SendBatch()) End(EyeMotionCalibrationStage.Failed, "Mirror sample send failed.");
            }
            catch (Exception e)
            {
                // Optional calibration must not break the original eye sender.
                End(EyeMotionCalibrationStage.Failed, "Calibration eye capture failed: " + e.Message);
            }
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

        private void UpdateStage(double now)
        {
            m_Status.Elapsed = now - m_StartTime;
            var stage = EyeMotionCalibrationProtocol.StageAt(m_Status.Elapsed, out double elapsed);
            m_Status.StageElapsed = elapsed;
            if (stage == EyeMotionCalibrationStage.Failed)
            { End(stage, "Invalid protocol elapsed time."); return; }
            if (stage == EyeMotionCalibrationStage.Completed)
            {
                End(m_Status.ValidEyeCount > 0 ? stage : EyeMotionCalibrationStage.Failed,
                    m_Status.ValidEyeCount > 0 ? "Collection complete; offline validation required." : "No valid unique binocular eye samples during action stages. Check eye tracking permission/calibration.");
                return;
            }
            if (m_Status.Stage != stage) { m_Status.Stage = stage; PublishStatus(); }
        }

        private bool SendBatch()
        {
            if (m_Batch.Count == 0) return true;
            try
            {
                if (!NetworkClient.active || !NetworkClient.ready || NetworkClient.connection == null) return false;
                NetworkClient.Send(m_Batch, Channels.Reliable);
                m_Batch = default;
                return true;
            }
            catch (Exception e) { Debug.LogWarning("[EyeMotionCalibration] " + e.Message); return false; }
        }

        private void PublishStatus()
        {
            m_LastStatusAt = Time.realtimeSinceStartupAsDouble;
            try
            {
                m_View?.ShowStatus(m_Status);
            }
            catch (Exception e) { Debug.LogWarning("[EyeMotionCalibration] Status view failed: " + e.Message); }
            try { if (NetworkClient.active && NetworkClient.connection != null) NetworkClient.Send(m_Status, Channels.Reliable); }
            catch (Exception e) { Debug.LogWarning("[EyeMotionCalibration] Status send failed: " + e.Message); }
        }

        private void SendRejection(uint session, string reason)
        {
            var status = new EyeMotionCalibrationStatus { Version = EyeMotionCalibrationProtocol.Version,
                Session = session, Stage = EyeMotionCalibrationStage.Failed, Reason = reason };
            if (NetworkClient.active && NetworkClient.connection != null) NetworkClient.Send(status, Channels.Reliable);
        }

        private void End(EyeMotionCalibrationStage stage, string reason)
        {
            if (!m_Running) return;
            m_Running = false;
            if (!SendBatch()) { stage = EyeMotionCalibrationStage.Failed; reason += " Unsent sample batch."; }
            m_Status.Stage = stage; m_Status.Reason = reason;
            PublishStatus(); // same reliable channel, AFTER the final samples
            if (m_Display != null) m_Display.RecenteredPose -= OnRecentered;
            m_Display = null;
            try { m_VisualIsolation?.Dispose(); }
            catch (Exception e) { Debug.LogError("[EyeMotionCalibration] Display restore failed: " + e.Message); }
            finally { m_VisualIsolation = null; }
            try { RunningChanged?.Invoke(false); }
            catch (Exception e) { Debug.LogError("[EyeMotionCalibration] Restore failed: " + e.Message); }
            try { if (m_View != null) m_View.Close(); }
            catch (Exception e) { Debug.LogError("[EyeMotionCalibration] View cleanup failed: " + e.Message); }
            finally { m_View = null; m_Batch = default; }
        }

        private void OnRecentered() => End(EyeMotionCalibrationStage.Failed, "Headset recentered; old and new tracking origins must not be mixed.");
        private void OnSceneChanged(Scene previous, Scene current) => End(EyeMotionCalibrationStage.Failed, "Active scene changed.");
        private void OnApplicationPause(bool paused) { if (paused) End(EyeMotionCalibrationStage.Failed, "Quest application paused."); }
        private void OnApplicationFocus(bool focused) { if (!focused) End(EyeMotionCalibrationStage.Failed, "Quest application lost focus."); }
        private void OnDisable()
        {
            End(EyeMotionCalibrationStage.Cancelled, "Quest calibration module disabled.");
            GazeDataSender.ScientificSampleCaptured -= OnEyeSample;
            SceneManager.activeSceneChanged -= OnSceneChanged;
            if (m_RegisteredConnection != null && NetworkClient.active) NetworkClient.UnregisterHandler<EyeMotionCalibrationControl>();
            m_RegisteredConnection = null;
        }
        private void OnDestroy() { if (s_Instance == this) s_Instance = null; }
    }
}
