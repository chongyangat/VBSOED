using System;
using System.IO;
using System.Linq;
using System.Reflection;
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
        var tests = new (string Name, Action Test)[]
        {
            ("full task without NOKOV; compatible control and CSV", FullTaskWithoutNokov),
            ("calibration CSV shares reserved experiment session exactly once", CalibrationRecordingDirectoryIntegration),
            ("PC server, one ready Quest and clock readiness remain required", ReadinessGuards),
            ("missing Quest acknowledgement times out", () => FailureGuard(h => { Time.realtimeSinceStartupAsDouble = 8.01; h.Tick(); }, "did not acknowledge")),
            ("acknowledged Quest silence times out", () => FailureGuard(h => { h.Status(); Time.realtimeSinceStartupAsDouble = 8.01; h.Tick(); }, "status timed out")),
            ("Quest disconnect fails and retains partial data", () => FailureGuard(h => { h.Quest.isReady = false; h.Tick(); }, "disconnected")),
            ("sequence gap remains fatal", () => FailureGuard(h => h.Eye(2), "sequence discontinuity")),
            ("completed sample-count mismatch remains fatal", () => FailureGuard(h => { h.Eye(1); h.Status(EyeMotionCalibrationStage.Completed, 2); }, "sample counts differ")),
            ("overall time limit remains enforced with live Quest", () => FailureGuard(h => { Time.realtimeSinceStartupAsDouble = EyeMotionCalibrationProtocol.TotalSeconds + 20.01; h.Status(); h.Tick(); }, "time limit")),
            ("writer failure remains fatal", WriterFailure),
            ("foreign session / connection is ignored; cancel remains reliable", SessionIsolationAndCancel)
        };
        int passed = 0;
        foreach (var test in tests)
        {
            try { test.Test(); Console.WriteLine("PASS " + test.Name); passed++; }
            catch (Exception e) { Console.Error.WriteLine("FAIL " + test.Name + "\n" + e); }
        }
        Console.WriteLine($"{passed}/{tests.Length} passed; artifacts: {ArtifactRoot}");
        return passed == tests.Length ? 0 : 1;
    }

    private static void FullTaskWithoutNokov()
    {
        using var h = new Harness();
        h.Start();
        Check(h.Quest.Sent.OfType<EyeMotionCalibrationControl>().Single().RigidBodyId == -1, "compatible eyes/head-only sentinel");
        Check(!EyeMotionCalibrationNokovCapture.HasSubscribers, "no native subscription on start");
        Check(Path.GetDirectoryName(Path.GetDirectoryName(h.Manager.OutputPath)) == h.Root, "calibration is an immediate subfolder of supplied recording session");
        Check(Path.GetFileName(Path.GetDirectoryName(h.Manager.OutputPath)).StartsWith("Calibration_"), "unique calibration subdirectory retained");
        h.Status();
        for (int second = 1; second <= (int)EyeMotionCalibrationProtocol.TotalSeconds; second++)
        {
            Time.realtimeSinceStartupAsDouble = second;
            h.Eye((ulong)second);
            h.Status();
            h.Tick();
            Check(h.Manager.IsRunning, "task stays running without NOKOV at second " + second);
            Check(!EyeMotionCalibrationNokovCapture.HasSubscribers, "no native subscription during task");
        }
        h.Status(EyeMotionCalibrationStage.Completed, (ulong)EyeMotionCalibrationProtocol.TotalSeconds);
        Check(!h.Manager.IsRunning && h.Manager.Status.Stage == EyeMotionCalibrationStage.Completed, "completed by Quest");
        var lines = File.ReadAllLines(h.Manager.OutputPath);
        Check(lines[0] == EyeMotionCalibrationWriter.CsvHeader && lines[0].Split(',').Length == 146, "unchanged 146-column schema");
        Check(lines.Count(line => line.Split(',')[1] == "Eye") == (int)EyeMotionCalibrationProtocol.TotalSeconds, "all eye samples flushed");
        Check(lines.All(line => line.Split(',')[1] != "Nokov"), "no NOKOV rows generated");
        Check(lines.Last().Split(',')[1] == "End", "writer completes with End row");
    }

    private static void CalibrationRecordingDirectoryIntegration()
    {
        using var h = new Harness();
        var directory = new ExperimentRecordingDirectory();
        string reservedSession = directory.PrepareCalibration(h.Root);
        Check(h.Manager.Begin(reservedSession), "calibration starts in reserved formal recording directory");
        h.Status(); h.Eye(1); h.Status(EyeMotionCalibrationStage.Completed, 1);
        Check(h.Manager.Status.Stage == EyeMotionCalibrationStage.Completed, "calibration finishes before formal recording");
        string calibrationCsv = h.Manager.OutputPath;
        string calibrationFolder = Path.GetDirectoryName(calibrationCsv);
        Check(File.Exists(calibrationCsv), "calibration CSV exists after completion");

        string firstRecording = directory.BeginRecording(h.Root);
        Check(firstRecording == reservedSession && Path.GetDirectoryName(calibrationFolder) == firstRecording,
            "first recording consumes the reservation and is calibration folder parent");
        Check(File.Exists(calibrationCsv), "starting formal recording preserves completed calibration CSV");

        string nextRecording = directory.BeginRecording(h.Root);
        Check(nextRecording != firstRecording, "reservation is consumed only once");
        Check(!File.Exists(Path.Combine(nextRecording, Path.GetFileName(calibrationFolder), EyeMotionCalibrationProtocol.FileName)),
            "next recording does not inherit earlier calibration CSV");
        Check(!Directory.GetFiles(nextRecording, EyeMotionCalibrationProtocol.FileName, SearchOption.AllDirectories).Any(),
            "next recording contains no previous calibration CSV under any subdirectory");
        Check(File.Exists(calibrationCsv), "earlier calibration remains retained in original session");
    }

    private static void ReadinessGuards()
    {
        using var h = new Harness();
        NetworkServer.active = false;
        Check(!h.Manager.Begin(h.Root), "inactive PC refused");
        NetworkServer.active = true; NetworkServer.connections.Clear();
        Check(!h.Manager.Begin(h.Root), "disconnected Quest refused");
        NetworkServer.connections[1] = h.Quest; h.Quest.isReady = false;
        Check(!h.Manager.Begin(h.Root), "nonready Quest refused");
        h.Quest.isReady = true; UDPClockSync.Ready = false;
        Check(!h.Manager.Begin(h.Root), "unsynchronized clock refused");
        UDPClockSync.Ready = true;
        NetworkServer.connections[2] = new NetworkConnectionToClient { connectionId = 2, isReady = true };
        Check(!h.Manager.Begin(h.Root), "multiple remote clients refused");
        NetworkServer.connections.Remove(2);
        Check(!h.Manager.Begin(" ") && h.Quest.Sent.Count == 0, "empty folder refused before sending start");
        Check(!EyeMotionCalibrationNokovCapture.HasSubscribers, "readiness never subscribes native data");
    }

    private static void FailureGuard(Action<Harness> action, string reasonPart)
    {
        using var h = new Harness(); h.Start(); action(h);
        Check(!h.Manager.IsRunning && h.Manager.Status.Stage == EyeMotionCalibrationStage.Failed, "failure closes task");
        Check(h.Manager.DisplayMessage.Contains(reasonPart), "expected reason: " + reasonPart);
        Check(File.ReadAllLines(h.Manager.OutputPath).Last().Split(',')[1] == "End", "partial CSV retained and closed");
    }

    private static void WriterFailure()
    {
        FailureGuard(h =>
        {
            var writer = (EyeMotionCalibrationWriter)typeof(EyeMotionCalibrationManager)
                .GetField("m_Writer", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(h.Manager);
            // Failure injection only. Production lifecycle + writer cleanup run unchanged.
            typeof(EyeMotionCalibrationWriter).GetField("m_Error", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(writer, "host-injected write failure");
            h.Tick();
        }, "CSV writer failed");
    }

    private static void SessionIsolationAndCancel()
    {
        using var h = new Harness(); h.Start();
        var valid = h.Manager.Status;
        valid.Stage = EyeMotionCalibrationStage.Failed;
        NetworkServer.Deliver(new NetworkConnectionToClient { connectionId = 1, isReady = true }, valid);
        valid.Session++;
        NetworkServer.Deliver(h.Quest, valid);
        Check(h.Manager.IsRunning, "foreign status does not terminate session");
        h.Eye(1); h.Manager.Cancel();
        Check(!h.Manager.IsRunning && h.Manager.Status.Stage == EyeMotionCalibrationStage.Cancelled, "operator cancellation");
        var stop = h.Quest.Sent.OfType<EyeMotionCalibrationControl>().Last();
        Check(!stop.Start && stop.Session == h.Manager.Status.Session && stop.RigidBodyId == -1, "matching compatible stop message");
        Check(!EyeMotionCalibrationNokovCapture.HasSubscribers, "cancel leaves no native subscriber");
    }

    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }

    private sealed class Harness : IDisposable
    {
        internal readonly EyeMotionCalibrationManager Manager = new EyeMotionCalibrationManager();
        internal readonly NetworkConnectionToClient Quest = new NetworkConnectionToClient { connectionId = 1, isReady = true };
        internal readonly string Root = Path.Combine(ArtifactRoot, Guid.NewGuid().ToString("N"));
        internal Harness()
        {
            NetworkServer.Reset(); NetworkServer.connections[1] = Quest;
            UDPClockSync.Ready = true; Time.realtimeSinceStartupAsDouble = 0;
        }
        internal void Start() => Check(Manager.Begin(Root), "task starts: " + Manager.DisplayMessage);
        internal void Tick() => typeof(EyeMotionCalibrationManager).GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(Manager, null);
        internal void Status(EyeMotionCalibrationStage stage = EyeMotionCalibrationStage.Preparing, ulong count = 0)
        {
            var status = Manager.Status; status.Stage = stage; status.SampleCount = count; status.Reason = "host Quest status";
            NetworkServer.Deliver(Quest, status);
        }
        internal void Eye(ulong sequence)
        {
            NetworkServer.Deliver(Quest, new EyeMotionCalibrationBatch
            {
                Version = EyeMotionCalibrationProtocol.Version, Session = Manager.Status.Session, Count = 1,
                Sample0 = new EyeMotionCalibrationSample { Session = Manager.Status.Session, Sequence = sequence,
                    Eye = new EyeGeometrySample { Flags = EyeGeometryFlags.SdkRead } }
            });
        }
        public void Dispose() { Manager.Cancel(); }
    }
}
