using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using GameLogic;
using GameMain;
using Mirror;
using UnityEngine;

internal static class Program
{
    private static readonly string ArtifactRoot = Path.Combine(AppContext.BaseDirectory, "smoke-artifacts",
        DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N"));
    private static int Main()
    {
        Directory.CreateDirectory(ArtifactRoot);
        var results = new List<object>();
        var tests = new (string Name, Action Test)[] {
            ("system calibration rejects new validation without disabling cancellation", SystemCalibrationExclusion),
            ("both tasks exclude each other using production managers", MutualExclusion),
            ("server, one ready Quest, clock and directory remain required", Readiness),
            ("full 39-trial sequence flushes samples and stores reproducible metadata", CompleteTask),
            ("foreign sessions/connections and incompatible sample batches cannot append", ForeignMessages),
            ("same-session old Quest stimulus protocol fails explicitly", IncompatibleQuest),
            ("sequence gap fails without inventing samples", () => BadSample(s => { s.Sequence += 1; s.Capture.Sequence += 1; return s; })),
            ("nested capture sequence mismatch fails", () => BadSample(s => { s.Capture.Sequence += 1; return s; })),
            ("wrong target identity fails", () => BadSample(s => { s.TargetIndex = (s.TargetIndex + 1) % 13; return s; })),
            ("wrong repetition identity fails", () => BadSample(s => { s.Repetition += 1; return s; })),
            ("nonfinite global elapsed fails", () => BadSample(s => { s.Elapsed = double.NaN; return s; })),
            ("nonfinite trial elapsed fails", () => BadSample(s => { s.TrialElapsed = double.NaN; return s; })),
            ("negative trial elapsed fails", () => BadSample(s => { s.TrialElapsed = -0.1; return s; })),
            ("nonfinite target onset fails", () => BadSample(s => { s.TargetOnsetOvrSeconds = double.PositiveInfinity; return s; })),
            ("visible target requires an applied Unity frame", () => BadSample(s => { s.TargetUnityFrame = -1; return s; })),
            ("preparation cannot claim a target identity", InvalidPreparingIdentity),
            ("decreasing global elapsed fails", DecreasingElapsed),
            ("duplicate sample sequence fails", DuplicateSequence),
            ("terminal sample count mismatch preserves partial incomplete result", CountMismatch),
            ("Record annotations preserve task and do not move output files", RecordAnnotations),
            ("Record annotations cannot refresh lost-Quest watchdog", RecordWatchdog),
            ("cancel saves Completed=false and flushes received samples", CancelTask),
            ("disconnect keeps partial data and stops task", Disconnect),
            ("writer failure does not produce completed validation", WriterFailure),
            ("missing acknowledgement produces bounded failure", NoAcknowledgement)
        };
        int passed = 0;
        foreach (var test in tests)
        {
            try { test.Test(); Console.WriteLine("PASS " + test.Name); results.Add(new { test.Name, Passed = true }); passed++; }
            catch (Exception e) { Console.Error.WriteLine("FAIL " + test.Name + "\n" + e); results.Add(new { test.Name, Passed = false, Error = e.ToString() }); }
        }
        string projectRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../.."));
        var sources = XDocument.Load(Path.Combine(projectRoot,"EyeTrackingValidationManagerSmoke.csproj"))
            .Descendants("Compile").Select(node => Path.GetFullPath(Path.Combine(projectRoot,node.Attribute("Include").Value)))
            .Concat(Directory.GetFiles(projectRoot,"*.cs")).Select(path => new { Path=path,Sha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) }).ToArray();
        File.WriteAllText(Path.Combine(ArtifactRoot, "results.json"), JsonSerializer.Serialize(new { Passed = passed, Total = tests.Length, Tests = results, Sources=sources }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"{passed}/{tests.Length} passed; artifacts: {ArtifactRoot}");
        return passed == tests.Length ? 0 : 1;
    }

    private static void SystemCalibrationExclusion()
    {
        using var h = new Harness();
        object owner = new object();
        try
        {
            Check(QuestSystemEyeCalibrationGate.TryAcquire(owner), "system calibration acquires gate");
            Check(!h.Manager.Begin(h.Root), "new 13-point validation refused");
            Check(!Directory.Exists(h.Root) && h.Quest.Sent.Count == 0 && !h.Manager.IsRunning,
                "refusal creates no directory, sends no start and leaves validation idle");
            Check(h.Manager.DisplayMessage.Contains("系统眼动校准"), "refusal identifies the blocking task");
            QuestSystemEyeCalibrationGate.Release(owner);
            h.Start(); h.Deliver(h.Sample(1, -1));
            string output = h.Manager.OutputPath;
            int sent = h.Quest.Sent.Count;
            Check(QuestSystemEyeCalibrationGate.TryAcquire(owner), "simulate a gate acquired while validation exists");
            Check(!h.Manager.Begin(Path.Combine(h.Root, "not-created")) && h.Manager.IsRunning &&
                h.Manager.OutputPath == output && h.Quest.Sent.Count == sent,
                "rejected new start does not cancel or move an existing validation");
            h.Manager.Cancel();
            Check(!h.Manager.IsRunning && !h.Quest.Sent.OfType<EyeTrackingValidationControl>().Last().Start,
                "cancel remains usable while the system gate is occupied");
            Check(File.ReadAllLines(output).Length == 2, "cancellation retains the pre-existing sample");
        }
        finally { QuestSystemEyeCalibrationGate.Release(owner); }
    }

    private static void MutualExclusion()
    {
        using var h = new Harness();
        Check(h.Motion.Begin(h.Root), "old task starts");
        Check(!h.Manager.Begin(h.Root) && h.Motion.IsRunning, "old active task blocks validation without cancelling old task");
        h.Motion.Cancel(); h.Start();
        Check(!h.Motion.Begin(h.Root) && h.Manager.IsRunning, "validation blocks old task without being cancelled");
        Check(h.Quest.Sent.OfType<EyeTrackingValidationControl>().Count(c => c.Start) == 1, "only one validation start");
    }

    private static void Readiness()
    {
        using var h = new Harness();
        NetworkServer.active = false; Check(!h.Manager.Begin(h.Root), "inactive server");
        NetworkServer.active = true; NetworkServer.connections.Clear(); Check(!h.Manager.Begin(h.Root), "no Quest");
        NetworkServer.connections[1] = h.Quest; h.Quest.isReady = false; Check(!h.Manager.Begin(h.Root), "Quest not ready");
        h.Quest.isReady = true; UDPClockSync.Ready = false; Check(!h.Manager.Begin(h.Root), "clock not ready");
        UDPClockSync.Ready = true;
        NetworkServer.connections[2] = new NetworkConnectionToClient { connectionId = 2, isReady = true };
        Check(!h.Manager.Begin(h.Root), "ambiguous Quest"); NetworkServer.connections.Remove(2);
        Check(!h.Manager.Begin(" "), "empty output path");
        Check(h.Quest.Sent.Count == 0 && !Directory.Exists(h.Root), "guards do not send or create files");
    }

    private static void CompleteTask()
    {
        using var h = new Harness(); h.Start(); h.Status();
        var start = h.Control;
        Check(start.Version == EyeTrackingValidationProtocol.Version && start.Repetitions == 3 && start.DistanceMeters == 1f, "protocol defaults delivered");
        Check(Path.GetDirectoryName(h.Folder) == h.Root, "session-owned subfolder");
        using (var metadata = JsonDocument.Parse(File.ReadAllText(Path.Combine(h.Folder, "session.json"))))
        {
            var order = metadata.RootElement.GetProperty("TrialOrder").EnumerateArray().Select(v => v.GetInt32()).ToArray();
            Check(order.SequenceEqual(h.Order), "saved seed/order equals transmitted protocol order");
            for (int r = 0; r < 3; r++) Check(order.Skip(r * 13).Take(13).OrderBy(v => v).SequenceEqual(Enumerable.Range(0,13)), "complete random coverage");
            var m = metadata.RootElement;
            Check(m.GetProperty("SchemaVersion").GetInt32() == 2 && m.GetProperty("ProtocolVersion").GetInt32() == 2, "v2 metadata cannot silently describe the old stimulus");
            Check(m.GetProperty("TargetShapeId").GetString() == EyeTrackingValidationProtocol.TargetShapeId &&
                m.GetProperty("LayoutId").GetString() == EyeTrackingValidationProtocol.LayoutId, "shape and layout independently traceable");
            Check(m.GetProperty("MetricMethodId").GetString() == EyeTrackingValidationMetrics.MethodId, "analysis method recorded");
            Check(m.GetProperty("TargetDiameterDegrees").GetDouble() == 1.5 &&
                Math.Abs(m.GetProperty("TargetStrokeDegrees").GetDouble() - 0.18) < 1e-6 &&
                Math.Abs(m.GetProperty("TargetCenterDiameterDegrees").GetDouble() - 0.2) < 1e-6, "explicit total, stroke and central angular sizes");
            double expected = 2 * Math.Tan(1.5 * Math.PI / 360);
            Check(Math.Abs(m.GetProperty("TargetDiameterMeters").GetDouble() - expected) < 1e-7, "metric size matches 1m angular geometry");
            Check(m.GetProperty("TargetRgba").EnumerateArray().All(v => v.GetDouble() == 1) &&
                m.GetProperty("BackgroundRgba").EnumerateArray().Take(3).All(v => v.GetDouble() == 0), "digital contrast endpoints saved");
            Check(m.GetProperty("Contrast").GetString().Contains("not measured") &&
                m.GetProperty("TargetPlane").GetString().Contains("no shared flat screen"), "photometric and geometric limits explicit");
        }
        h.Deliver(h.Sample(1, -1));
        ulong sequence = 2;
        for (int trial = 0; trial < 39; trial++)
        {
            Time.realtimeSinceStartupAsDouble = 12 + trial * 5;
            h.Deliver(h.Sample(sequence++, trial), h.Sample(sequence++, trial));
            h.Tick(); Check(h.Manager.IsRunning, "retains running trial " + trial);
        }
        h.Status(EyeTrackingValidationStage.Completed, sequence - 1);
        Check(!h.Manager.IsRunning && h.Manager.Status.Stage == EyeTrackingValidationStage.Completed, "Quest completion closes task");
        Check(h.Manager.ReceivedSampleCount == 79, "all two-sample batches counted exactly");
        Check(File.ReadAllLines(h.Manager.OutputPath).Length == 80, "header plus all application samples flushed");
        Check(File.ReadAllLines(h.Manager.OutputPath)[0] == EyeTrackingValidationWriter.Header, "production CSV header");
        using var completion = JsonDocument.Parse(File.ReadAllText(Path.Combine(h.Folder, "completion.json")));
        Check(completion.RootElement.GetProperty("FilesComplete").GetBoolean(), "files completely saved");
        Check(completion.RootElement.GetProperty("DeviceModel").GetString() == "host Quest Pro", "Quest metadata preserved");
        Check(h.Manager.Report.Completed && h.Manager.Report.ObservedTrials == 39 && !h.Manager.Report.QualitySufficient,
            "all target identities observed; sparse synthetic data correctly insufficient");
        Check(File.Exists(Path.Combine(h.Folder,"results.json")) && File.Exists(Path.Combine(h.Folder,"metrics.csv")), "result files saved");
    }

    private static void ForeignMessages()
    {
        using var h = new Harness(); h.Start();
        var other = new NetworkConnectionToClient { connectionId = 1, isReady = true };
        var status = h.Manager.Status; status.Stage = EyeTrackingValidationStage.Failed;
        NetworkServer.Deliver(other, status);
        status.Session++; NetworkServer.Deliver(h.Quest, status);
        status.Version++; NetworkServer.Deliver(h.Quest, status); // still a foreign session
        var batch = h.Batch(h.Sample(1, -1));
        NetworkServer.Deliver(other, batch);
        batch.Session++; NetworkServer.Deliver(h.Quest, batch);
        batch.Session = h.Manager.Status.Session; batch.Version++; NetworkServer.Deliver(h.Quest, batch);
        Check(h.Manager.IsRunning && h.Manager.ReceivedSampleCount == 0, "foreign traffic ignored");
        h.Deliver(h.Sample(1,-1)); Check(h.Manager.ReceivedSampleCount == 1, "legitimate traffic still accepted");
    }

    private static void IncompatibleQuest()
    {
        using var h = new Harness(); h.Start();
        var status = h.Manager.Status; status.Version = 1;
        status.Stage = EyeTrackingValidationStage.Failed;
        NetworkServer.Deliver(h.Quest, status);
        CheckFailed(h, "old APK cannot run unnoticed with the old 0.7 degree stimulus");
        Check(h.Manager.DisplayMessage.Contains("协议不同") && h.Manager.DisplayMessage.Contains("APK"), "actionable update message without waiting for timeout");
        Check(h.Manager.ReceivedSampleCount == 0 && File.ReadAllLines(h.Manager.OutputPath).Length == 1, "no old-condition samples admitted");
    }

    private static void BadSample(Func<EyeTrackingValidationSample, EyeTrackingValidationSample> mutate)
    {
        using var h = new Harness(); h.Start(); h.Status(); h.Deliver(mutate(h.Sample(1,0)));
        CheckFailed(h, "malformed sample rejected");
        Check(h.Manager.ReceivedSampleCount == 0, "no invented replacement sample");
        Check(File.ReadAllLines(h.Manager.OutputPath).Length == 1, "bad row not appended");
    }

    private static void DecreasingElapsed()
    {
        using var h = new Harness(); h.Start(); h.Deliver(h.Sample(1,0));
        var sample = h.Sample(2,0); sample.Elapsed = 1; h.Deliver(sample);
        CheckFailed(h, "backwards global time rejected"); Check(h.Manager.ReceivedSampleCount == 1, "earlier good row retained");
    }
    private static void InvalidPreparingIdentity()
    {
        using var h = new Harness(); h.Start(); var sample=h.Sample(1,-1); sample.TargetIndex=4; h.Deliver(sample);
        CheckFailed(h,"preparation identities must be unavailable");
    }
    private static void DuplicateSequence()
    {
        using var h = new Harness(); h.Start(); var sample = h.Sample(1,0); h.Deliver(sample); h.Deliver(sample);
        CheckFailed(h, "duplicate sequence rejected"); Check(h.Manager.ReceivedSampleCount == 1, "duplicate not appended");
    }
    private static void CountMismatch()
    {
        using var h = new Harness(); h.Start(); h.Deliver(h.Sample(1,0)); h.Status(EyeTrackingValidationStage.Completed,2);
        CheckFailed(h, "incomplete transport cannot be completed");
        Check(h.Manager.Report != null && !h.Manager.Report.Completed, "partial results explicitly incomplete");
    }

    private static void RecordAnnotations()
    {
        using var h = new Harness(); h.Start(); h.Status();
        var before = h.Manager.Status; string path = h.Manager.OutputPath;
        string[] events = { "RecordAlreadyActive", "RecordStarted", "RecordStopped" };
        for (int i=0;i<events.Length;i++)
        { Time.realtimeSinceStartupAsDouble = i + 0.25; h.Manager.AnnotateFormalRecording(events[i], h.Root + Path.DirectorySeparatorChar); }
        h.Manager.AnnotateFormalRecording("RecordStarted",Path.Combine(h.Root,"wrong"));
        h.Manager.AnnotateFormalRecording("Unknown",h.Root);
        Check(h.Manager.IsRunning && h.Manager.Status.Equals(before) && h.Manager.OutputPath == path, "Record independent of validation status/file ownership");
        h.Deliver(h.Sample(1,-1)); h.Manager.Cancel();
        string csv = File.ReadAllText(Path.Combine(h.Folder,"events.csv"));
        foreach (string e in events) Check(csv.Contains("\""+e+"\""), "event preserved "+e);
        Check(csv.Split(new[]{"\"RecordStarted\""},StringSplitOptions.None).Length == 2 && !csv.Contains("Unknown"), "only matching supported events");
        Check(csv.Contains("not a sensor/frame onset"), "timestamp semantics recorded");
        string saved = File.ReadAllText(path); h.Manager.AnnotateFormalRecording("RecordStarted",h.Root);
        Check(saved == File.ReadAllText(path), "no append after cancellation");
    }
    private static void RecordWatchdog()
    {
        using var h = new Harness(); h.Start(); h.Status(); Time.realtimeSinceStartupAsDouble = 8.01;
        h.Manager.AnnotateFormalRecording("RecordStarted",h.Root); h.Tick(); CheckFailed(h,"Record must not conceal lost Quest");
    }
    private static void CancelTask()
    {
        using var h = new Harness(); h.Start(); h.Deliver(h.Sample(1,-1)); h.Deliver(h.Sample(2,0)); h.Manager.Cancel();
        Check(!h.Manager.IsRunning && h.Manager.Status.Stage == EyeTrackingValidationStage.Cancelled, "cancel state retained");
        Check(h.Manager.Report != null && !h.Manager.Report.Completed, "cancelled report incomplete");
        using var report = JsonDocument.Parse(File.ReadAllText(Path.Combine(h.Folder,"results.json")));
        Check(!report.RootElement.GetProperty("Completed").GetBoolean(), "disk report not completed");
        Check(File.ReadAllLines(h.Manager.OutputPath).Length == 3, "received samples flushed");
        var stop = h.Quest.Sent.OfType<EyeTrackingValidationControl>().Last();
        Check(!stop.Start && stop.Session == h.Manager.Status.Session, "matching reliable stop requested");
    }
    private static void Disconnect()
    { using var h = new Harness(); h.Start(); h.Deliver(h.Sample(1,-1)); h.Quest.isReady=false; h.Tick(); CheckFailed(h,"disconnect"); }
    private static void WriterFailure()
    {
        using var h = new Harness(); h.Start();
        var writer=(EyeTrackingValidationWriter)typeof(EyeTrackingValidationManager).GetField("m_Writer",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(h.Manager);
        typeof(EyeTrackingValidationWriter).GetField("m_Error",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(writer,"host-injected IO failure");
        h.Tick(); CheckFailed(h,"writer failure");
        using var completion=JsonDocument.Parse(File.ReadAllText(Path.Combine(h.Folder,"completion.json")));
        Check(!completion.RootElement.GetProperty("FilesComplete").GetBoolean(),"writer failure not marked complete");
    }
    private static void NoAcknowledgement()
    { using var h = new Harness(); h.Start(); Time.realtimeSinceStartupAsDouble=8.01; h.Tick(); CheckFailed(h,"acknowledgement timeout"); }
    private static void CheckFailed(Harness h,string message)
    {
        Check(!h.Manager.IsRunning && h.Manager.Status.Stage==EyeTrackingValidationStage.Failed,message);
        Check(File.Exists(h.Manager.OutputPath),"partial file retained");
        Check(h.Manager.Report==null || !h.Manager.Report.Completed,"failure cannot be a completed report");
    }
    private static void Check(bool condition,string message)
    { if(!condition) throw new InvalidOperationException(message); }
    private static void Invoke(object target,string method) => target.GetType().GetMethod(method,BindingFlags.Instance|BindingFlags.NonPublic).Invoke(target,null);

    private sealed class Harness : IDisposable
    {
        internal readonly EyeTrackingValidationManager Manager = new EyeTrackingValidationManager();
        internal readonly EyeMotionCalibrationManager Motion = new EyeMotionCalibrationManager();
        internal readonly NetworkConnectionToClient Quest = new NetworkConnectionToClient { connectionId=1,isReady=true };
        internal readonly string Root = Path.Combine(ArtifactRoot,Guid.NewGuid().ToString("N"));
        internal string Folder => Path.GetDirectoryName(Manager.OutputPath);
        internal EyeTrackingValidationControl Control => Quest.Sent.OfType<EyeTrackingValidationControl>().First(c=>c.Start);
        internal int[] Order => EyeTrackingValidationProtocol.BuildTrialOrder(Control.Seed,Control.Repetitions);
        internal Harness()
        {
            NetworkServer.Reset(); NetworkServer.connections[1]=Quest; UDPClockSync.Ready=true; Time.realtimeSinceStartupAsDouble=0;
            Invoke(Manager,"Awake"); Invoke(Motion,"Awake");
        }
        internal void Start() => Check(Manager.Begin(Root),"validation starts: "+Manager.DisplayMessage);
        internal void Tick() => Invoke(Manager,"Update");
        internal void Status(EyeTrackingValidationStage stage=EyeTrackingValidationStage.Preparing,ulong count=0)
        {
            var status=Manager.Status; status.Stage=stage; status.SampleCount=count; status.Reason="host Quest status";
            status.DeviceModel="host Quest Pro"; status.OperatingSystem="host Android"; status.ApplicationVersion="host Quest APK"; status.RuntimeVersion="host OVR";
            NetworkServer.Deliver(Quest,status);
        }
        internal EyeTrackingValidationBatch Batch(EyeTrackingValidationSample first,EyeTrackingValidationSample? second=null) =>
            new EyeTrackingValidationBatch { Version=EyeTrackingValidationProtocol.Version,Session=Manager.Status.Session,
                Count=(byte)(second.HasValue?2:1),Sample0=first,Sample1=second??default };
        internal void Deliver(EyeTrackingValidationSample first,EyeTrackingValidationSample? second=null) => NetworkServer.Deliver(Quest,Batch(first,second));
        internal EyeTrackingValidationSample Sample(ulong sequence,int trial)
        {
            int target=trial<0?-1:Order[trial];
            double elapsed=trial<0?sequence*.01:10+trial*5+1.5+sequence*.0001;
            Vector3 direction=trial<0?new Vector3(0,0,1):EyeTrackingValidationProtocol.TargetDirection(target);
            double onset=trial<0?0:100+trial*5;
            int frame=trial<0?-1:100+trial*450;
            var sample=new EyeTrackingValidationSample { Session=Manager.Status.Session,Sequence=sequence,
                Stage=trial<0?EyeTrackingValidationStage.Preparing:EyeTrackingValidationStage.Measuring,
                Elapsed=elapsed,TrialElapsed=trial<0?0:1.5+sequence*.0001,TrialIndex=trial,TargetIndex=target,
                Repetition=trial<0?-1:trial/13,TargetOnsetOvrSeconds=onset,TargetUnityFrame=frame };
            sample.Capture=new EyeMotionCalibrationSample { Session=sample.Session,Sequence=sequence,Elapsed=elapsed,
                Stage=trial<0?EyeMotionCalibrationStage.Preparing:EyeMotionCalibrationStage.Validation,StageElapsed=sample.TrialElapsed,
                TrackingWorldScale=new Vector3(1,1,1),TrackingWorldRotation=new Quaternion(0,0,0,1),
                TargetPosition=direction,TargetRotation=new Quaternion(0,0,0,1),
                Eye=new EyeGeometrySample { Session=7,Sequence=(uint)sequence,Frame=frame+150,
                    Flags=EyeGeometryFlags.SdkRead|EyeGeometryFlags.WorldTransform|EyeGeometryFlags.Timing|
                        EyeGeometryFlags.LeftSdkValid|EyeGeometryFlags.RightSdkValid|EyeGeometryFlags.LeftRay|EyeGeometryFlags.RightRay|EyeGeometryFlags.CombinedRay,
                    PoseOvrSeconds=100+elapsed,ReadOvrSeconds=100+elapsed,ReadQuestMs=1700000000000+elapsed*1000,
                    LeftDirection=direction,RightDirection=direction,CombinedDirection=direction,LeftConfidence=.5f,RightConfidence=.5f } };
            return sample;
        }
        public void Dispose() { Manager.Cancel(); Motion.Cancel(); Invoke(Manager,"OnDestroy"); Invoke(Motion,"OnDestroy"); }
    }
}
