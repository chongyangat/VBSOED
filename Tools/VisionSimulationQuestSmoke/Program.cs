using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GameLogic;
using GameMain;
using Mirror;
using UnityEngine;
using UnityEngine.SceneManagement;

internal static class Program
{
    private static readonly List<object> Results = new List<object>();
    private static int failures;
    private static void Require(bool value, string reason) { if (!value) throw new InvalidOperationException(reason); }
    private static object Invoke(object target, string name, params object[] args)
        => target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(target, args);

    private sealed class Fixture : IDisposable
    {
        public readonly QuestVisionSimulation Controller;
        public readonly GazeDataSender Source;
        public readonly OVRDisplay Display;
        public int OtherGaze, OtherScenes, OtherValidation, OtherRecenter, OtherMessages;
        public Fixture(bool firstUpdate = true)
        {
            NetworkClient.Reset(); UnityEngine.Object.Instances.Clear();
            UnityEngine.XR.XRSettings.stereoRenderingMode = UnityEngine.XR.XRSettings.StereoRenderingMode.MultiPass;
            Time.realtimeSinceStartupAsDouble = 0; Time.frameCount = 100;
            FrameTimingManager.Available = true; FrameTimingManager.CpuMs = 8; FrameTimingManager.GpuMs = 6;
            QuestEyeTrackingValidation.IsRunning = QuestEyeMotionCalibration.IsRunning = false;
            VisionSimulationRenderState.Reset();
            Source = new GazeDataSender { ScientificRig = new OVRCameraRig() };
            UnityEngine.Object.Instances.Add(Source);
            Display = OVRManager.display = new OVRDisplay();
            GazeDataSender.ScientificSampleCaptured += OnOtherGaze;
            SceneManager.activeSceneChanged += OnOtherScene;
            QuestEyeTrackingValidation.RunningChanged += OnOtherValidation;
            Display.RecenteredPose += OnOtherRecenter;
            NetworkClient.ReplaceHandler<int>(_ => OtherMessages++);
            Controller = new QuestVisionSimulation();
            Invoke(Controller, "Awake"); Invoke(Controller, "OnEnable");
            if (firstUpdate) Tick(0);
        }
        private void OnOtherGaze(GazeDataSender source, EyeGeometrySample sample, OVRCameraRig rig) => OtherGaze++;
        private void OnOtherScene(Scene before, Scene after) => OtherScenes++;
        private void OnOtherValidation(bool running) => OtherValidation++;
        private void OnOtherRecenter() => OtherRecenter++;
        public void Tick(double time) { Time.realtimeSinceStartupAsDouble = time; Time.frameCount++; Invoke(Controller, "Update"); }
        public void Frames(int count, double fps = 72)
        {
            for (int i = 0; i < count; i++)
            {
                double next = Time.realtimeSinceStartupAsDouble + 1d / fps;
                if (i % 30 == 0) Send(VisionSimulationCommand.Heartbeat);
                Tick(next);
            }
        }
        public void Send(VisionSimulationCommand command, uint session = 17, uint revision = 3, string json = null)
        {
            NetworkClient.Receive(new VisionSimulationControl { Version = VisionSimulationProtocol.Version,
                Session = session, Revision = revision, Command = command, ProfileJson = json });
        }
        public void Apply(uint session = 17, uint revision = 3, VisionSimulationQuality quality = VisionSimulationQuality.Economy)
        {
            var profile = VisionSimulationProtocol.CreatePreset(VisionSimulationPreset.DiffuseBlur); profile.Quality = quality;
            Send(VisionSimulationCommand.Apply, session, revision, JsonUtility.ToJson(profile));
        }
        public VisionSimulationStatus Status => (VisionSimulationStatus)Invoke(Controller, "Status");
        public VisionSimulationStatus Last => (VisionSimulationStatus)NetworkClient.Sent.Last();
        public void Dispose()
        {
            Invoke(Controller, "OnDisable"); Invoke(Controller, "OnDestroy");
            Require(!NetworkClient.Handlers.ContainsKey(typeof(VisionSimulationControl)), "own handler leaked");
            Require(NetworkClient.Handlers.ContainsKey(typeof(int)), "unrelated network handler removed");
            Require(GazeDataSender.SubscriberCount == 1 && SceneManager.SubscriberCount == 1
                && QuestEyeTrackingValidation.SubscriberCount == 1 && Display.SubscriberCount == 1, "event isolation failed");
            GazeDataSender.Raise(Source, new EyeGeometrySample(), Source.ScientificRig);
            SceneManager.Raise(); QuestEyeTrackingValidation.SetRunning(false); Display.Raise(); NetworkClient.Receive(1);
            Require(OtherGaze > 0 && OtherScenes > 0 && OtherValidation > 0 && OtherRecenter > 0 && OtherMessages > 0,
                "other module stopped receiving events");
            GazeDataSender.ScientificSampleCaptured -= OnOtherGaze;
            SceneManager.activeSceneChanged -= OnOtherScene;
            QuestEyeTrackingValidation.RunningChanged -= OnOtherValidation;
            Display.RecenteredPose -= OnOtherRecenter;
            Require(QuestVisionSimulation.Instance == null, "singleton leaked");
        }
    }

    private static void Case(string name, Action<Fixture> test, bool firstUpdate = true)
    {
        try
        {
            using (var f = new Fixture(firstUpdate)) test(f);
            Results.Add(new { name, passed = true });
        }
        catch (Exception error)
        { failures++; Results.Add(new { name, passed = false, error = error.GetBaseException().Message }); }
    }

    private static void Main()
    {
        Case("startup is disabled; own handler installed without touching another handler", f =>
        {
            Require(!QuestVisionSimulation.IsEnabled && VisionSimulationRenderState.Profile == null, "default enabled");
            Require(VisionSimulationRenderState.ApplyCount == 0, "startup applied profile");
            Require(NetworkClient.Handlers.Count == 2, "handler registration mismatch");
            Require(NetworkClient.SendAttempts == 0, "optional module sent status before any command");
        });
        Case("initial scene transitions do not send unsolicited status before Apply", f =>
        {
            SceneManager.Raise(); SceneManager.Raise();
            Require(NetworkClient.SendAttempts == 0 && NetworkClient.Sent.Count == 0,
                "initial room transition sent unknown optional status to the PC");
            Require(f.OtherScenes == 2 && f.Status.Session == 0 && f.Status.Revision == 0,
                "startup scene transition altered authority or another subscriber");
        });
        Case("connecting is active but not connected; scene status and rejection never attempt Send", f =>
        {
            NetworkClient.isConnected = false;
            SceneManager.Raise();
            f.Send(VisionSimulationCommand.Apply, json: "invalid JSON");
            f.Send(VisionSimulationCommand.Query);
            Require(NetworkClient.SendAttempts == 0, "active connecting client attempted a status, rejection or query send");
            Require(!f.Status.Enabled, "connecting client enabled optional rendering");
        });
        Case("an explicit Query before Apply replies with request identifiers but creates no authority", f =>
        {
            f.Send(VisionSimulationCommand.Query, session: 29, revision: 8);
            Require(NetworkClient.Sent.Count == 1 && f.Last.Accepted && !f.Last.Enabled
                && f.Last.Session == 29 && f.Last.Revision == 8, "valid explicit query did not receive correlated Off status");
            Require(f.Status.Session == 0 && f.Status.Revision == 0 && VisionSimulationRenderState.ApplyCount == 0,
                "Query established an applied session");
            SceneManager.Raise();
            Require(NetworkClient.Sent.Count == 1, "Query caused later unsolicited sessionless scene status");
        });
        Case("invalid first Apply still receives a rejection without requiring an accepted session", f =>
        {
            f.Send(VisionSimulationCommand.Apply, session: 29, revision: 8, json: "invalid JSON");
            Require(NetworkClient.Sent.Count == 1 && !f.Last.Accepted && f.Last.Session == 29 && f.Last.Revision == 8,
                "first invalid configuration was silently dropped instead of rejected");
            Require(f.Status.Session == 0 && f.Status.Revision == 0 && !f.Status.Enabled,
                "rejection established authority");
        });
        Case("active-session scene transition sends confirmed Off with its session identifiers", f =>
        {
            f.Apply(); int sent = NetworkClient.Sent.Count;
            SceneManager.Raise();
            Require(NetworkClient.Sent.Count == sent + 1 && f.Last.Accepted && !f.Last.Enabled
                && f.Last.Session == 17 && f.Last.Revision == 3 && !f.Status.Enabled,
                "scene transition lost the active session's explicit Off confirmation");
        });
        Case("disconnected scene transition never attempts to send old session status", f =>
        {
            f.Apply(); int attempted = NetworkClient.SendAttempts;
            // Mirror remains active while transitioning out of a connection.
            NetworkClient.isConnected = false;
            SceneManager.Raise(); f.Tick(.1);
            Require(NetworkClient.SendAttempts == attempted && !f.Status.Enabled,
                "disconnected callback attempted stale status despite a retained connection object");
        });
        Case("replacement connection cannot receive stale session status before controller Update", f =>
        {
            f.Apply(); int sent = NetworkClient.Sent.Count;
            NetworkClient.connection = new NetworkConnectionToServer();
            SceneManager.Raise();
            Require(NetworkClient.Sent.Count == sent && !f.Status.Enabled,
                "old scene callback sent previous session status on a new connection");
            f.Tick(.1); SceneManager.Raise();
            Require(NetworkClient.Sent.Count == sent && f.Status.Session == 0 && f.Status.Revision == 0,
                "connection refresh emitted status without a new explicit session");
        });
        Case("first Apply can arrive before the first Unity Update", f =>
        {
            Require(NetworkClient.Handlers.ContainsKey(typeof(VisionSimulationControl)), "handler absent before Update");
            f.Apply(); Require(f.Last.Accepted && f.Last.Enabled && f.Last.Session == 17, "first message was lost or epoch unavailable");
            f.Tick(.01); Require(f.Status.Enabled && VisionSimulationRenderState.ApplyCount == 1, "first Update erased already applied command");
        }, firstUpdate: false);
        Case("Apply acknowledges immediate eligibility without claiming a rendered frame", f =>
        {
            FrameTimingManager.GpuMs = 25;
            f.Apply(); Require(f.Last.Accepted && f.Last.Enabled && !f.Last.Suspended && !f.Last.BudgetSuspended && !f.Last.Rendering, "incorrect immediate acknowledgement");
            Require(!VisionSimulationRenderState.Suspended, "Apply waits for a performance baseline");
            Require(VisionSimulationRenderState.ApplyCount == 1 && VisionSimulationRenderState.Rig == f.Source.ScientificRig, "render bridge missing");
            Require(f.Display.SubscriberCount == 2, "recenter not attached once");
        });
        Case("unsupported stereo mode rejects effects explicitly while still allowing Normal", f =>
        {
            UnityEngine.XR.XRSettings.stereoRenderingMode = UnityEngine.XR.XRSettings.StereoRenderingMode.SinglePassInstanced;
            f.Apply();
            Require(!f.Last.Accepted && !f.Last.Enabled && !f.Status.Enabled, "unsupported stereo mode was reported applied");
            Require(f.Last.Reason.Contains("MultiPass") && f.Last.Reason.Contains("APK"), "rejection lacks an actionable build reason");
            Require(VisionSimulationRenderState.ApplyCount == 0 && VisionSimulationRenderState.Profile == null,
                "unsupported stereo mode changed render state");
            f.Send(VisionSimulationCommand.Apply, json: JsonUtility.ToJson(VisionSimulationProtocol.CreatePreset(VisionSimulationPreset.Normal)));
            Require(f.Last.Accepted && !f.Last.Enabled, "incompatible rendering blocked the safe Normal profile");
            UnityEngine.XR.XRSettings.stereoRenderingMode = UnityEngine.XR.XRSettings.StereoRenderingMode.MultiPass;
            f.Apply(revision: 4);
            Require(f.Last.Accepted && f.Status.Enabled, "stereo rejection prevented a later valid Apply");
        });
        Case("duplicate Apply is idempotent even with a changed payload", f =>
        {
            f.Apply(); int clear = VisionSimulationRenderState.ClearCount;
            f.Send(VisionSimulationCommand.Apply, json: "malformed duplicate payload");
            Require(f.Last.Accepted && VisionSimulationRenderState.ApplyCount == 1 && VisionSimulationRenderState.ClearCount == clear,
                "duplicate reset scene/render state");
            Require(f.Display.SubscriberCount == 2, "duplicate display subscription");
        });
        Case("old revision and foreign active session cannot replace an applied profile", f =>
        {
            f.Apply(); f.Apply(revision: 2);
            Require(!f.Last.Accepted && f.Status.Revision == 3, "old revision accepted");
            f.Apply(session: 18, revision: 4);
            Require(!f.Last.Accepted && f.Status.Session == 17 && VisionSimulationRenderState.ApplyCount == 1, "foreign session replaced active profile");
        });
        Case("Stop requires current session and nonstale revision; cannot replay stopped Apply", f =>
        {
            f.Apply(); f.Send(VisionSimulationCommand.Stop, session: 18);
            Require(!f.Last.Accepted && f.Status.Enabled, "foreign Stop accepted");
            f.Send(VisionSimulationCommand.Stop, revision: 2);
            Require(!f.Last.Accepted && f.Status.Enabled, "stale Stop accepted");
            f.Send(VisionSimulationCommand.Stop);
            Require(!f.Status.Enabled && VisionSimulationRenderState.Profile == null && f.Display.SubscriberCount == 1, "Stop left effect active");
            f.Apply(); Require(!f.Status.Enabled && VisionSimulationRenderState.ApplyCount == 1, "old Apply resurrected stopped effect");
            f.Apply(revision: 4); Require(f.Status.Enabled && f.Status.Revision == 4, "new revision could not restart");
        });
        Case("zero session/revision, wrong version, unknown command and malformed JSON leave profile intact", f =>
        {
            f.Apply(); f.Apply(session: 0); f.Apply(revision: 0);
            NetworkClient.Receive(new VisionSimulationControl { Session = 17, Revision = 4, Version = 999, Command = VisionSimulationCommand.Stop });
            Require(!f.Last.Accepted && f.Status.Enabled, "bad version changed state");
            f.Send((VisionSimulationCommand)255, revision: 4); Require(!f.Last.Accepted, "unknown command accepted");
            f.Send(VisionSimulationCommand.Apply, revision: 4, json: "{");
            Require(!f.Last.Accepted && f.Status.Revision == 3 && VisionSimulationRenderState.ApplyCount == 1, "bad payload changed state");
        });
        Case("version 1 controls and legacy profiles cannot silently enable the new manual policy", f =>
        {
            var profile = VisionSimulationProtocol.CreatePreset(VisionSimulationPreset.DiffuseBlur);
            NetworkClient.Receive(new VisionSimulationControl { Version = 1, Session = 17, Revision = 3,
                Command = VisionSimulationCommand.Apply, ProfileJson = JsonUtility.ToJson(profile) });
            Require(!f.Last.Accepted && !f.Status.Enabled && VisionSimulationRenderState.ApplyCount == 0, "legacy command enabled manual overlay");
            string current = JsonUtility.ToJson(profile);
            foreach (string json in new[] {
                current.Replace("\"Version\":2", "\"Version\":1"),
                current.Replace("\"PerformancePolicy\":\"ManualContinuous\",", "") })
            {
                Require(json != current, "test mutation did not create a legacy profile");
                f.Send(VisionSimulationCommand.Apply, json: json);
                Require(!f.Last.Accepted && !f.Status.Enabled && VisionSimulationRenderState.ApplyCount == 0, "legacy profile accepted new policy implicitly");
            }
            f.Apply(); Require(f.Last.Accepted && f.Status.Enabled && !f.Status.Suspended, "rejected legacy attempt blocked valid current Apply");
        });
        Case("missing, ambiguous and unready eye source reject Apply", f =>
        {
            UnityEngine.Object.Instances.Clear(); f.Apply(); Require(!f.Last.Accepted && !f.Status.Enabled, "missing source accepted");
            UnityEngine.Object.Instances.Add(f.Source);
            UnityEngine.Object.Instances.Add(new GazeDataSender { ScientificRig = new OVRCameraRig() });
            f.Apply(); Require(!f.Last.Accepted && !f.Status.Enabled, "ambiguous source accepted");
            UnityEngine.Object.Instances.RemoveAt(1); NetworkClient.ready = false;
            f.Apply(); Require(!f.Last.Accepted && !f.Status.Enabled, "unready client accepted");
        });
        Case("normal profile applies without a scientific source", f =>
        {
            UnityEngine.Object.Instances.Clear();
            f.Send(VisionSimulationCommand.Apply, json: JsonUtility.ToJson(VisionSimulationProtocol.CreatePreset(VisionSimulationPreset.Normal)));
            Require(f.Last.Accepted && !f.Last.Enabled && VisionSimulationRenderState.Profile == null, "normal profile rejected or enabled renderer");
        });
        Case("matching heartbeat extends authority; mismatched heartbeat cannot", f =>
        {
            f.Apply(); Time.realtimeSinceStartupAsDouble = 4; f.Send(VisionSimulationCommand.Heartbeat);
            f.Tick(8); Require(f.Status.Enabled, "matching heartbeat did not extend authority");
            f.Send(VisionSimulationCommand.Heartbeat, session: 18);
            f.Send(VisionSimulationCommand.Heartbeat, revision: 2);
            f.Tick(9.001); Require(!f.Status.Enabled && VisionSimulationRenderState.Profile == null, "mismatched heartbeat extended authority");
        });
        Case("heartbeat timeout restores normal scene", f =>
        {
            f.Apply(); f.Tick(5.001);
            Require(!f.Status.Enabled && f.Status.Reason.Contains("超时") && f.Display.SubscriberCount == 1, "timeout did not disable");
        });
        Case("connection replacement disables and starts a new revision epoch", f =>
        {
            f.Apply(); NetworkClient.connection = new NetworkConnectionToServer(); f.Tick(.1);
            Require(!f.Status.Enabled && f.Status.Session == 0 && f.Status.Revision == 0, "new connection retained old authority");
            f.Apply(session: 17, revision: 1);
            Require(f.Status.Enabled && f.Status.Revision == 1 && f.Display.SubscriberCount == 2, "new connection could not start new epoch");
        });
        Case("a replacement connection may send its Apply before the next Unity Update", f =>
        {
            f.Apply(); NetworkClient.connection = new NetworkConnectionToServer();
            f.Apply(session: 18, revision: 1);
            Require(f.Last.Accepted && f.Status.Enabled && f.Status.Session == 18 && f.Status.Revision == 1,
                "new connection's first command used old authority epoch");
            f.Tick(.1); Require(f.Status.Enabled && f.Status.Session == 18, "Update erased new connection command");
        });
        Case("Mirror Shutdown clears handlers; client-start hook reinstalls control before first Apply", f =>
        {
            f.Apply(); var otherHandler = NetworkClient.Handlers[typeof(int)];
            // Mirror NetworkClient.Shutdown clears every handler and its connection.
            // The persistent MonoBehaviour stays enabled; OnEnable is not repeated.
            NetworkClient.Handlers.Clear(); NetworkClient.connection = null;
            NetworkClient.active = NetworkClient.ready = NetworkClient.isConnected = false;
            f.Tick(.1); Require(!f.Status.Enabled, "shutdown retained active effect");
            NetworkClient.connection = new NetworkConnectionToServer(); NetworkClient.active = NetworkClient.ready = NetworkClient.isConnected = true;
            NetworkClient.Handlers[typeof(int)] = otherHandler;
            QuestVisionSimulation.RegisterNetworkHandler(); // ASUNetworkRoomManager.OnStartClient entry point
            Require(NetworkClient.Handlers.Count == 2 && ReferenceEquals(NetworkClient.Handlers[typeof(int)], otherHandler),
                "reinstallation removed or replaced unrelated handler");
            f.Apply(session: 18, revision: 1);
            Require(f.Last.Accepted && f.Status.Enabled && f.Status.Session == 18 && f.Status.Revision == 1,
                "first Apply after Shutdown was lost");
            f.Tick(.2); Require(f.Status.Enabled && f.Display.SubscriberCount == 2, "post-reconnect Update reset or duplicated control");
        });
        Case("Shutdown and restart within one frame do not require a controller Update or OnEnable", f =>
        {
            f.Apply(); var otherHandler = NetworkClient.Handlers[typeof(int)];
            NetworkClient.Handlers.Clear(); NetworkClient.connection = null;
            NetworkClient.active = NetworkClient.ready = NetworkClient.isConnected = false;
            // No Update between old and new transport connections.
            NetworkClient.connection = new NetworkConnectionToServer(); NetworkClient.active = NetworkClient.ready = NetworkClient.isConnected = true;
            NetworkClient.Handlers[typeof(int)] = otherHandler;
            QuestVisionSimulation.RegisterNetworkHandler();
            Require(!f.Status.Enabled && f.Status.Session == 0 && f.Status.Revision == 0, "start hook retained old authority");
            f.Apply(session: 18, revision: 1);
            Require(f.Last.Accepted && f.Status.Enabled && f.Status.Session == 18, "same-frame restart did not reinstall handler");
            QuestVisionSimulation.RegisterNetworkHandler();
            Require(f.Status.Enabled && VisionSimulationRenderState.ApplyCount == 2 && f.Display.SubscriberCount == 2,
                "repeated startup registration reset active configuration");
            Require(ReferenceEquals(NetworkClient.Handlers[typeof(int)], otherHandler), "same-frame restart replaced unrelated handler");
        });
        Case("disconnect and not-ready state disable without affecting another message handler", f =>
        {
            f.Apply(); NetworkClient.ready = false; f.Tick(.1);
            Require(!f.Status.Enabled, "not-ready did not disable");
            NetworkClient.ready = true; f.Apply(revision: 4);
            NetworkClient.active = NetworkClient.isConnected = false; f.Tick(.2);
            Require(!f.Status.Enabled && NetworkClient.Handlers.ContainsKey(typeof(int)), "disconnect damaged handler isolation");
            NetworkClient.active = NetworkClient.isConnected = true;
        });
        Case("only chosen source and rig forward raw eye samples; unrelated observer receives all", f =>
        {
            f.Apply(); var sample = new EyeGeometrySample { Sequence = 77, PoseOvrSeconds = 123.45 };
            GazeDataSender.Raise(new GazeDataSender(), sample, f.Source.ScientificRig);
            GazeDataSender.Raise(f.Source, sample, new OVRCameraRig());
            Require(VisionSimulationRenderState.GazeCount == 0, "foreign gaze forwarded");
            GazeDataSender.Raise(f.Source, sample, f.Source.ScientificRig);
            Require(VisionSimulationRenderState.GazeCount == 1 && VisionSimulationRenderState.AppliedGazeSequence == 77
                && VisionSimulationRenderState.AppliedSdkTime == 123.45 && sample.Sequence == 77 && f.OtherGaze == 3, "raw eye identity/isolation failed");
            f.Send(VisionSimulationCommand.Stop);
            GazeDataSender.Raise(f.Source, sample, f.Source.ScientificRig);
            Require(VisionSimulationRenderState.GazeCount == 1 && f.OtherGaze == 4, "stopped effect still consumed gaze or blocked other observer");
        });
        Case("immediate acceptance and sustained rendering eligibility do not claim unrendered output", f =>
        {
            f.Apply();
            Require(f.Status.Enabled && !f.Status.Suspended && !VisionSimulationRenderState.Suspended, "manual effect was not immediately eligible");
            f.Frames(120);
            Require(!f.Status.Suspended && !f.Status.BudgetSuspended, "healthy observation changed manual activation");
            Require(!f.Status.Rendering, "acknowledgement falsely claimed render");
            VisionSimulationRenderState.LastRenderedFrame = Time.frameCount;
            Require(f.Status.Rendering, "real render marker was not accepted");
        });
        foreach (VisionSimulationQuality quality in Enum.GetValues(typeof(VisionSimulationQuality)))
            foreach (var load in new[] { (fps:36d,gpu:25d), (fps:72d,gpu:25d), (fps:66d,gpu:14d) })
                Case("manual fixed " + quality + " survives startup and sustained " + load.fps + " FPS / " + load.gpu + " ms GPU", f =>
                {
                    FrameTimingManager.GpuMs = load.gpu;
                    f.Apply(quality: quality);
                    Require(!f.Last.Suspended && !f.Last.BudgetSuspended && !VisionSimulationRenderState.Suspended, "startup load delayed activation");
                    string initial = f.Status.Reason;
                    f.Frames(18, load.fps);
                    Require(f.Status.Enabled && !f.Status.Suspended && !f.Status.BudgetSuspended && !VisionSimulationRenderState.Suspended,
                        "first observation or warmup disabled manual effect");
                    f.Frames(360, load.fps);
                    Require(f.Status.Enabled && !f.Status.Suspended && !f.Status.BudgetSuspended && !VisionSimulationRenderState.Suspended,
                        "sustained load disabled manual effect");
                    Require(f.Status.EffectiveQuality == quality && VisionSimulationRenderState.EffectiveQuality == quality,
                        "performance observation changed the selected fixed quality");
                    Require(f.Status.Reason != initial && f.Status.Fps > 0 && f.Status.GpuFrameMs == load.gpu,
                        "performance warning/telemetry unavailable while effect continues");
                    Require(f.Source.isActiveAndEnabled && f.Source.ScientificRig.isActiveAndEnabled, "monitor disabled unrelated source/rig");
                    GazeDataSender.Raise(f.Source, new EyeGeometrySample { Sequence = 88, PoseOvrSeconds = 9 }, f.Source.ScientificRig);
                    Require(f.OtherGaze == 1 && VisionSimulationRenderState.AppliedGazeSequence == 88 && VisionSimulationRenderState.AppliedSdkTime == 9,
                        "performance warning changed raw eye distribution");
                    FrameTimingManager.GpuMs = 6; f.Frames(120);
                    Require(f.Status.Enabled && !f.Status.Suspended && f.Status.EffectiveQuality == quality && f.Status.Fps > 70,
                        "healthy recovery changed manual activation/quality");
                    f.Send(VisionSimulationCommand.Stop);
                    Require(!f.Status.Enabled && VisionSimulationRenderState.Profile == null, "operator Stop could not remove loaded effect");
                });
        Case("left and right rendering reports remain independent", f =>
        {
            f.Apply(); f.Frames(120);
            VisionSimulationRenderState.LastRenderedFrame = VisionSimulationRenderState.LeftLastRenderedFrame = Time.frameCount;
            VisionSimulationRenderState.RightLastRenderedFrame = -1;
            VisionSimulationRenderState.LeftDiagnostic = "left rendered";
            VisionSimulationRenderState.RightDiagnostic = "right gaze stale";
            var status = f.Status;
            Require(status.LeftRendering && !status.RightRendering && status.LeftReason == "left rendered"
                && status.RightReason == "right gaze stale", "one eye masked the other eye's bypass");
        });
        Case("missing GPU timing is unavailable and does not invent a measured GPU cost", f =>
        {
            FrameTimingManager.Available = false; f.Apply(); f.Frames(120);
            Require(!f.Status.Suspended && f.Status.GpuFrameMs == 0 && f.Status.CpuFrameMs == 0, "missing timing changed policy or fabricated cost");
        });
        Case("13-point event pauses immediately and resumes without baseline despite severe load", f =>
        {
            FrameTimingManager.GpuMs = 25; f.Apply(quality: VisionSimulationQuality.Balanced); f.Frames(30,36);
            QuestEyeTrackingValidation.SetRunning(true);
            Require(VisionSimulationRenderState.Suspended && f.Status.Suspended, "13-point start was not immediate");
            f.Frames(30); QuestEyeTrackingValidation.SetRunning(false); f.Tick(Time.realtimeSinceStartupAsDouble + .01);
            Require(!VisionSimulationRenderState.Suspended && !f.Status.Suspended && !f.Status.BudgetSuspended,
                "validation exit unnecessarily waited for performance baseline");
            Require(f.Status.Fps == 0 && f.Status.GpuFrameMs == 0 && f.Status.CpuFrameMs == 0,
                "validation resume reused stale pre-calibration timing");
            f.Frames(120,36); Require(!f.Status.Suspended && f.Status.Enabled && f.Status.EffectiveQuality == VisionSimulationQuality.Balanced, "post-validation severe load changed fixed policy");
        });
        Case("motion calibration suspends and immediately resumes fixed quality under severe load", f =>
        {
            FrameTimingManager.GpuMs = 25; f.Apply(quality: VisionSimulationQuality.Balanced); f.Frames(30,36);
            QuestEyeMotionCalibration.IsRunning = true; f.Tick(Time.realtimeSinceStartupAsDouble + .01);
            Require(f.Status.Suspended && VisionSimulationRenderState.Suspended, "motion calibration not gated");
            QuestEyeMotionCalibration.IsRunning = false; f.Tick(Time.realtimeSinceStartupAsDouble + .01);
            Require(!f.Status.Suspended && !VisionSimulationRenderState.Suspended && f.Source.isActiveAndEnabled,
                "calibration exit changed unrelated source or waited for baseline");
            Require(f.Status.Fps == 0 && f.Status.GpuFrameMs == 0 && f.Status.CpuFrameMs == 0,
                "motion calibration resume reused stale pre-calibration timing");
            f.Frames(120,36); Require(!f.Status.Suspended && f.Status.EffectiveQuality == VisionSimulationQuality.Balanced, "motion calibration resume changed fixed policy");
        });
        Case("focus loss pauses; focus return immediately resumes; application pause still disables", f =>
        {
            FrameTimingManager.GpuMs = 25; f.Apply(quality: VisionSimulationQuality.Balanced); f.Frames(30,36);
            Invoke(f.Controller, "OnApplicationFocus", false);
            Require(VisionSimulationRenderState.Suspended && f.Status.Suspended, "focus loss not gated");
            Invoke(f.Controller, "OnApplicationFocus", true);
            Require(!f.Status.Suspended && !VisionSimulationRenderState.Suspended, "focus return waited for baseline");
            Require(f.Status.Fps == 0 && f.Status.GpuFrameMs == 0 && f.Status.CpuFrameMs == 0,
                "focus return reused stale background timing"); f.Frames(120,36);
            Require(!f.Status.Suspended && f.Status.EffectiveQuality == VisionSimulationQuality.Balanced, "focus recovery changed fixed policy"); Invoke(f.Controller, "OnApplicationPause", true);
            Require(!f.Status.Enabled && VisionSimulationRenderState.Profile == null, "pause left simulation active");
        });
        Case("recenter and scene transition stop effects and preserve unrelated subscriptions", f =>
        {
            f.Apply(); f.Display.Raise(); Require(!f.Status.Enabled && f.OtherRecenter == 1 && f.Display.SubscriberCount == 1, "recenter did not isolate disable");
            f.Apply(revision: 4); SceneManager.Raise();
            Require(!f.Status.Enabled && f.OtherScenes == 1 && f.Display.SubscriberCount == 1, "scene transition damaged lifecycle");
        });
        Case("deactivating source or rig stops effect", f =>
        {
            f.Apply(); f.Source.isActiveAndEnabled = false; f.Tick(.1);
            Require(!f.Status.Enabled, "inactive source ignored"); f.Source.isActiveAndEnabled = true;
            f.Apply(revision: 4); f.Source.ScientificRig.isActiveAndEnabled = false; f.Tick(.2);
            Require(!f.Status.Enabled, "inactive rig ignored");
        });
        Case("component disable and re-enable register exactly once and start a fresh epoch", f =>
        {
            f.Apply(); Invoke(f.Controller, "OnDisable");
            Require(!f.Status.Enabled && !NetworkClient.Handlers.ContainsKey(typeof(VisionSimulationControl)), "disable left controller active");
            Require(GazeDataSender.SubscriberCount == 1 && SceneManager.SubscriberCount == 1
                && QuestEyeTrackingValidation.SubscriberCount == 1 && f.Display.SubscriberCount == 1, "disable left subscriptions");
            Invoke(f.Controller, "OnEnable");
            Require(GazeDataSender.SubscriberCount == 2 && SceneManager.SubscriberCount == 2
                && QuestEyeTrackingValidation.SubscriberCount == 2, "re-enable subscriptions incorrect");
            f.Apply(revision: 1);
            Require(f.Status.Enabled && f.Status.Revision == 1 && f.Display.SubscriberCount == 2, "re-enable did not accept fresh epoch before Update");
        });
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
        { suite = "QuestVisionSimulation production lifecycle / deterministic host adapters", tests = Results.Count,
            passed = Results.Count - failures, failed = failures,
            nativeUnityXrNetworkGpuValidated = false, checks = Results }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        Environment.ExitCode = failures == 0 ? 0 : 1;
    }
}
