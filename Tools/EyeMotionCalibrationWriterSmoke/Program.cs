using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GameLogic;
using GameMain;
using UnityEngine;

internal static class Program
{
    private const uint Session = 314159;
    private const int ExpectedColumnCount = 146;
    private static readonly string ArtifactRoot = Path.Combine(AppContext.BaseDirectory,
        "smoke-artifacts", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)
        + "-" + Guid.NewGuid().ToString("N"));

    private static int Main()
    {
        Directory.CreateDirectory(ArtifactRoot);
        var tests = new (string Name, Action Test)[]
        {
            ("all row types, invariant numbers, escaping and value snapshots", TestRows),
            ("nonmatching sessions are rejected", TestSessionIsolation),
            ("empty recording and repeated stop/dispose", TestEmptyAndRepeatedStop),
            ("stop drains accepted work and closes the file", TestDrainAndClosure),
            ("CreateNew never overwrites an existing file", TestCreateNew),
            ("concurrent admission preserves each producer's FIFO", TestConcurrentFifo),
            ("an output fault is observable and Stop reports failure", TestWriteFailure),
            ("blocked write times out without surrendering worker ownership", () => TestStopTimeout(false)),
            ("blocked flush times out without surrendering worker ownership", () => TestStopTimeout(true)),
            ("queue overflow closes admission and drains every accepted row", TestQueueOverflow),
            ("unavailable raw pose stays blank while render-only data survives", TestRenderOnly),
            ("protocol v2 timing, wire values and explicit stage classification", TestProtocolStages),
            ("instruction and measurement samples retain distinct CSV stages", TestInstructionRows),
            ("native callback snapshots isolate stopped and newly started sessions", TestNokovSubscriberSnapshot),
            ("head projection composes tracking translation, rotation and non-unit scale", ProjectionTests.HeadTrackingTransform),
            ("head projection never falls back to raw pose", ProjectionTests.RenderPoseOnly),
            ("head projection rejects invalid values without leaking partial outputs", ProjectionTests.InvalidHeadValues),
            ("scientific target error reproduces known zero and ten-degree rays", ProjectionTests.KnownTargetAngles),
            ("target error rejects invalid rays, confidence and targets", ProjectionTests.InvalidTargetValues),
            ("target error ignores physics hit and unrelated legacy or head data", ProjectionTests.IndependentScientificRay),
            ("preview budgets the fitted image inside wide and tall windows", PreviewResolutionTests.LetterboxedWindows),
            ("preview remains readable in a thumbnail and caps a full-screen 4K display", PreviewResolutionTests.MinimumAndMaximum),
            ("preview honors low GPU texture limits with an exact 16:9 result", PreviewResolutionTests.HardwareLimits),
            ("preview survives hidden and malformed layout dimensions", PreviewResolutionTests.UnavailableLayout),
            ("preview does not repeatedly reallocate around window size boundaries", PreviewResolutionTests.BoundaryJitter),
            ("preview grows immediately and releases excess pixels after a large shrink", PreviewResolutionTests.GrowAndShrink)
        };
        int failures = 0;
        foreach (var test in tests)
        {
            try { test.Test(); Console.WriteLine("PASS " + test.Name); }
            catch (Exception ex)
            {
                failures++;
                Console.Error.WriteLine("FAIL " + test.Name + ": " + ex);
            }
        }
        Console.WriteLine($"{tests.Length - failures}/{tests.Length} tests passed.");
        Console.WriteLine("Artifacts: " + ArtifactRoot);
        return failures == 0 ? 0 : 1;
    }

    private static void TestRows()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo previousUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fr-FR");
            string path = CsvPath("rows");
            const string reason = "Pause, say \"ready\"\r\nnext line\nlast";
            using (var writer = new EyeMotionCalibrationWriter(path, Session))
            {
                var status = MakeStatus(reason);
                Check(writer.EnqueueStatus(status, 1700000000100.125), "status accepted");
                status.Reason = "MUTATED AFTER ADMISSION";
                status.TargetPosition = new Vector3(900, 900, 900);
                var sample = MakeEye(42);
                Check(writer.EnqueueEye(17, sample, 1700000000101.375), "eye accepted");
                sample.Sequence = 900;
                sample.Eye.Frame = 900;
                sample.Eye.LeftOrigin = new Vector3(900, 900, 900);
                sample.HeadRaw.Px = 900;
                sample.TargetPosition = new Vector3(900, 900, 900);
                var nokov = MakeNokov(123);
                Check(writer.EnqueueNokov(nokov), "Nokov accepted");
                nokov.Frame = 900;
                nokov.SdkPosition = new Vector3(900, 900, 900);
                Check(writer.Stop("Done, \"safe\"\nfinish"), "normal stop succeeds");
                var csv = ReadCsv(path);
                AssertRowTypes(csv, "Session", "Status", "Eye", "Nokov", "End");
                AssertCounts(writer, csv, 3);
                var statusRow = csv.OfType("Status").Single();
                Equal(reason.Replace("\r", "\\r").Replace("\n", "\\n"),
                    csv.Cell(statusRow, "reason"), "status escaping and snapshot");
                Numeric(csv, statusRow, "TargetPositionX", 7.25);
                Numeric(csv, statusRow, "statusSampleCount", 10);
                Numeric(csv, statusRow, "statusValidEyeCount", 9);
                var eye = csv.OfType("Eye").Single();
                Equal("42", csv.Cell(eye, "sampleSequence"), "sequence snapshot");
                Equal("17", csv.Cell(eye, "connectionId"), "connection ID");
                Numeric(csv, eye, "elapsedSeconds", 26.125);
                Numeric(csv, eye, "stageElapsedSeconds", 1.125);
                Numeric(csv, eye, "pcReceiveUnixMs", 1700000000101.375);
                Numeric(csv, eye, "EyeGeometryUnityFrame", 120);
                Numeric(csv, eye, "EyeGeometryLeftOriginX", 1.25);
                Numeric(csv, eye, "EyeGeometryReadPcUnixMs", 1700000000000.125 - 13.25);
                Numeric(csv, eye, "EyeGeometryPoseMinusReadMs", -1.25);
                Numeric(csv, eye, "EyeGeometryLeftConfidence", 0.875);
                Numeric(csv, eye, "EyeGeometryCombinedHitDistanceWorldUnits", 2.5);
                Equal("true", csv.Cell(eye, "EyeGeometryCombinedHitValid"), "hit valid");
                Equal("true", csv.Cell(eye, "EyeSourceRepeated"), "repeated SDK source does not omit application read");
                Numeric(csv, eye, "TrackingWorldPositionX", 10.25);
                Numeric(csv, eye, "TrackingWorldScaleY", 1.5);
                Numeric(csv, eye, "TargetPositionX", 7.25);
                Numeric(csv, eye, "HeadRawTrackingX_m", 0.125);
                Numeric(csv, eye, "HeadRenderTrackingX_m", 0.25);
                Numeric(csv, eye, "HeadRawSampleAgeMs", 0.25);
                Numeric(csv, eye, "HeadRenderMinusReadMs", 9.75);
                Numeric(csv, eye, "HeadReadMinusEyeReadMs", 0.25);
                Numeric(csv, eye, "ClockDiffVrMinusPcMs", 13.25);
                var nokovRow = csv.OfType("Nokov").Single();
                Numeric(csv, nokovRow, "NokovFrame", 123);
                Numeric(csv, nokovRow, "NokovSdkPositionX", 100.25);
                Numeric(csv, nokovRow, "NokovSdkFrameGroupUnixMs", 200.125);
                Numeric(csv, nokovRow, "NokovSdkCaptureToSendLatencyRaw", 0.25);
                Numeric(csv, nokovRow, "NokovPcCallbackUnixMs", 1700000000102.625);
                Numeric(csv, nokovRow, "NokovUpAxis", 1);
                Numeric(csv, nokovRow, "NokovLengthUnit", 2);
                Equal("true", csv.Cell(nokovRow, "NokovConvertedValid"), "conversion validity retained");
                Equal("", csv.Cell(nokovRow, "EyeGeometryReadQuestUnixMs"), "Nokov is not populated from stale eye data");
                Equal("", csv.Cell(eye, "NokovFrame"), "eye is not populated from stale Nokov data");
                Equal("Done, \"safe\"\\nfinish", csv.Cell(csv.OfType("End").Single(), "reason"), "end escaping");
                Equal(csv.Rows.Count, File.ReadAllLines(path).Length, "one physical line per CSV record");
                Check(!File.ReadAllText(path).Contains("MUTATED AFTER ADMISSION"), "status copied by value");
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
            CultureInfo.CurrentUICulture = previousUi;
        }
    }

    private static void TestSessionIsolation()
    {
        string path = CsvPath("session-isolation");
        using (var writer = new EyeMotionCalibrationWriter(path, Session))
        {
            var wrongEye = MakeEye(1);
            wrongEye.Session = Session + 1;
            Check(!writer.EnqueueEye(1, wrongEye, 1), "wrong-session eye rejected");
            var wrongStatus = MakeStatus("wrong-session");
            wrongStatus.Session = Session + 1;
            Check(!writer.EnqueueStatus(wrongStatus, 2), "wrong-session status rejected");
            Check(writer.EnqueueEye(1, MakeEye(2), 3), "correct session remains usable");
            Check(writer.Stop("done"), "stop after rejected sessions");
            var csv = ReadCsv(path);
            AssertRowTypes(csv, "Session", "Eye", "End");
            AssertCounts(writer, csv, 1);
            Equal("2", csv.Cell(csv.OfType("Eye").Single(), "sampleSequence"), "wrong sample absent");
        }
    }

    private static void TestEmptyAndRepeatedStop()
    {
        string path = CsvPath("empty");
        var writer = new EyeMotionCalibrationWriter(path, Session);
        Check(writer.Stop("empty"), "empty stop succeeds");
        string first = File.ReadAllText(path);
        Check(writer.Stop("ignored second reason"), "repeated successful stop succeeds");
        Check(!writer.EnqueueEye(1, MakeEye(1), 1), "eye rejected after stop");
        Check(!writer.EnqueueNokov(MakeNokov(1)), "Nokov rejected after stop");
        Check(!writer.EnqueueStatus(MakeStatus("late"), 1), "status rejected after stop");
        writer.Dispose();
        writer.Dispose();
        Equal(first, File.ReadAllText(path), "repeated stop/dispose cannot append extra End rows");
        var csv = ReadCsv(path);
        AssertRowTypes(csv, "Session", "End");
        AssertCounts(writer, csv, 0);
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
    }

    private static void TestDrainAndClosure()
    {
        string path = CsvPath("drain");
        const int count = 256;
        using (var writer = new EyeMotionCalibrationWriter(path, Session))
        {
            for (int i = 1; i <= count; i++)
                Check(writer.EnqueueEye(5, MakeEye((ulong)i), 1000 + i), "drain sample accepted");
            Check(writer.Stop("drained"), "stop drains successfully");
            // Open before Dispose: Stop itself must release the Windows file handle.
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            var csv = ReadCsv(path);
            AssertCounts(writer, csv, count);
            Equal(count, csv.OfType("Eye").Count(), "all queued samples drained");
            Equal("End", csv.Cell(csv.Rows.Last(), "rowType"), "End follows every sample");
            var sequences = csv.OfType("Eye").Select(row => int.Parse(csv.Cell(row, "sampleSequence"), CultureInfo.InvariantCulture));
            Check(sequences.SequenceEqual(Enumerable.Range(1, count)), "single-producer FIFO");
        }
    }

    private static void TestCreateNew()
    {
        string path = CsvPath("existing");
        byte[] sentinel = Encoding.UTF8.GetBytes("existing participant recording\r\nDO NOT REPLACE\0\u4fdd\u7559");
        File.WriteAllBytes(path, sentinel);
        bool rejected = false;
        try
        {
            using (var writer = new EyeMotionCalibrationWriter(path, Session))
            {
                rejected = !string.IsNullOrEmpty(writer.Error);
                Check(!writer.Stop("must not append"), "unopened writer cannot claim success");
            }
        }
        catch (IOException) { rejected = true; }
        Check(rejected, "existing path visibly rejected");
        Check(sentinel.SequenceEqual(File.ReadAllBytes(path)), "existing contents preserved byte-for-byte");
    }

    private static void TestConcurrentFifo()
    {
        string path = CsvPath("concurrent");
        const int producers = 4;
        const int each = 64;
        using (var writer = new EyeMotionCalibrationWriter(path, Session))
        using (var barrier = new Barrier(producers + 1))
        {
            var jobs = new Task[producers];
            for (int p = 0; p < producers; p++)
            {
                int producer = p;
                jobs[p] = Task.Factory.StartNew(() =>
                {
                    Check(barrier.SignalAndWait(TimeSpan.FromSeconds(10)), "producer start barrier");
                    for (int i = 1; i <= each; i++)
                    {
                        Check(writer.EnqueueEye(producer, MakeEye((ulong)i), 2000 + i), "concurrent sample accepted");
                        if ((i & 7) == 0) Thread.Yield();
                    }
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }
            Check(barrier.SignalAndWait(TimeSpan.FromSeconds(10)), "main start barrier");
            Check(Task.WaitAll(jobs, TimeSpan.FromSeconds(20)), "producers complete without deadlock");
            Check(writer.Stop("concurrent complete"), "concurrent stop succeeds");
            var csv = ReadCsv(path);
            AssertCounts(writer, csv, producers * each);
            var eyeRows = csv.OfType("Eye").ToArray();
            Equal(producers * each, eyeRows.Length, "concurrent total");
            for (int p = 0; p < producers; p++)
            {
                string connection = p.ToString(CultureInfo.InvariantCulture);
                var actual = eyeRows.Where(row => csv.Cell(row, "connectionId") == connection)
                    .Select(row => int.Parse(csv.Cell(row, "sampleSequence"), CultureInfo.InvariantCulture));
                Check(actual.SequenceEqual(Enumerable.Range(1, each)), "producer " + p + " has no losses, duplicates or reordering");
            }
        }
    }

    private static void TestWriteFailure()
    {
        string path = CsvPath("injected-fault");
        using (var writer = new EyeMotionCalibrationWriter(path, Session))
        {
            // Isolated host test only: deliberately invalidate the owned stream.
            // No production fault-injection API or production behavior is added.
            var field = typeof(EyeMotionCalibrationWriter).GetFields(BindingFlags.NonPublic | BindingFlags.Instance)
                .SingleOrDefault(candidate => typeof(TextWriter).IsAssignableFrom(candidate.FieldType));
            Check(field != null, "writer exposes one private TextWriter for deterministic fault injection");
            var stream = (TextWriter)field.GetValue(writer);
            Check(stream != null, "constructor initialized stream");
            stream.Dispose();
            writer.EnqueueStatus(MakeStatus("trigger disposed writer"), 42);
            Check(!writer.Stop("cannot flush"), "I/O failure makes Stop false");
            Check(!string.IsNullOrWhiteSpace(writer.Error), "I/O failure is visible in Error");
            Check(!writer.Stop("still failed"), "repeated Stop cannot conceal failure");
            Check(!writer.EnqueueEye(1, MakeEye(1), 43), "no admission after I/O failure");
        }
    }

    private static void TestStopTimeout(bool blockFlush)
    {
        string path = CsvPath(blockFlush ? "blocked-flush" : "blocked-write");
        var writer = new EyeMotionCalibrationWriter(path, Session);
        using (var entered = new ManualResetEventSlim(false))
        using (var release = new ManualResetEventSlim(false))
        {
            Thread worker = (Thread)PrivateField("m_Worker").GetValue(writer);
            Task<bool> stopTask = null;
            try
            {
                object gate = PrivateField("m_Gate").GetValue(writer);
                lock (gate)
                {
                    var original = (StreamWriter)PrivateField("m_Writer").GetValue(writer);
                    PrivateField("m_Writer").SetValue(writer, new BlockingStreamWriter(original, entered, release, blockFlush));
                    Check(writer.EnqueueEye(4, MakeEye(1), 1), "sample before blocked output accepted");
                    Check(writer.EnqueueEye(4, MakeEye(2), 2), "second sample before blocked output accepted");
                }
                // A flush-only blocker may first be reached on the normal 250 ms
                // idle flush; a write blocker stops before the first sample write.
                Check(entered.Wait(TimeSpan.FromSeconds(3)), "worker reached blocked output");
                var timer = Stopwatch.StartNew();
                stopTask = Task.Run(() => writer.Stop("blocked output"));
                Check(stopTask.Wait(TimeSpan.FromSeconds(9)), "first Stop is bounded even with blocked I/O");
                Check(!stopTask.Result, "timeout cannot claim successful Stop");
                Check(timer.Elapsed >= TimeSpan.FromSeconds(4.5) && timer.Elapsed < TimeSpan.FromSeconds(8),
                    "Stop observes the configured five-second budget");
                Check(!string.IsNullOrEmpty(writer.Error) && writer.Error.Contains("timed out", StringComparison.OrdinalIgnoreCase),
                    "timeout is visible in Error");
                Equal(0L, writer.DroppedCount, "timeout alone is not reported as dropped samples");
                Check(worker.IsAlive, "timed-out worker retains ownership until I/O is released");
                var repeated = Task.Run(() =>
                {
                    Check(!writer.Stop("repeat timeout"), "repeated timeout remains unsuccessful");
                    writer.Dispose();
                    writer.Dispose();
                });
                Check(repeated.Wait(TimeSpan.FromSeconds(1.5)), "Stop/Dispose after timeout do not wait another five seconds");
                RejectLateCallbacks(writer);
                release.Set();
                Check(worker.Join(TimeSpan.FromSeconds(5)), "released worker drains and exits");
                using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                Parallel.For(0, 32, _ => RejectLateCallbacks(writer));
                Check(!writer.Stop("worker eventually completed"), "later completion cannot erase observed timeout");
                Equal(0L, writer.DroppedCount, "eventual drain loses no accepted rows");
                var csv = ReadCsv(path);
                AssertRowTypes(csv, "Session", "Eye", "Eye", "End");
                Equal(4L, writer.WrittenCount, "worker completed all rows after release");
                Equal("2", csv.Cell(csv.OfType("End").Single(), "acceptedCount"), "accepted queue drained after timeout");
            }
            finally
            {
                // Even a failed assertion must not strand a background worker.
                release.Set();
                worker.Join(TimeSpan.FromSeconds(10));
                if (stopTask != null) stopTask.Wait(TimeSpan.FromSeconds(2));
                writer.Dispose();
            }
        }
    }

    private static void RejectLateCallbacks(EyeMotionCalibrationWriter writer)
    {
        Check(!writer.EnqueueEye(4, MakeEye(999), 999), "late eye callback rejected without touching disposed event");
        Check(!writer.EnqueueStatus(MakeStatus("late"), 999), "late status rejected without touching disposed event");
        Check(!writer.EnqueueNokov(MakeNokov(999)), "late Nokov callback rejected without touching disposed event");
    }

    private static void TestQueueOverflow()
    {
        const int queueCapacity = 8192;
        string path = CsvPath("queue-overflow");
        var writer = new EyeMotionCalibrationWriter(path, Session);
        using (var entered = new ManualResetEventSlim(false))
        using (var release = new ManualResetEventSlim(false))
        {
            Thread worker = (Thread)PrivateField("m_Worker").GetValue(writer);
            try
            {
                lock (PrivateField("m_Gate").GetValue(writer))
                {
                    var original = (StreamWriter)PrivateField("m_Writer").GetValue(writer);
                    PrivateField("m_Writer").SetValue(writer, new BlockingStreamWriter(original, entered, release, false));
                    Check(writer.EnqueueEye(4, MakeEye(1), 1), "in-flight first sample accepted");
                }
                Check(entered.Wait(TimeSpan.FromSeconds(3)), "first row has left the queue and blocked on write");
                for (int frame = 1; frame <= queueCapacity; frame++)
                    Check(writer.EnqueueNokov(MakeNokov(frame)), "queue slot " + frame + " accepted");
                Check(!writer.EnqueueNokov(MakeNokov(queueCapacity + 1)), "first over-capacity row rejected");
                Check(!string.IsNullOrEmpty(writer.Error) && writer.Error.Contains("queue is full", StringComparison.OrdinalIgnoreCase),
                    "overflow is explicitly visible in Error");
                Equal(1L, writer.DroppedCount, "exactly the overflow-triggering row is counted as dropped");
                RejectLateCallbacks(writer);
                Equal(1L, writer.DroppedCount, "callbacks after closed admission do not inflate overflow count");
                release.Set();
                Check(!writer.Stop("overflow drain"), "overflow cannot claim successful recording");
                Check(worker.Join(TimeSpan.FromSeconds(5)), "overflow worker exits after drain");
                using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                var csv = ReadCsv(path);
                Equal(queueCapacity + 4, csv.Rows.Count, "header, Session, in-flight Eye, queued Nokov rows and End retained");
                Equal((long)queueCapacity + 3, writer.WrittenCount, "written count is accepted rows plus Session and End");
                Equal(1L, writer.DroppedCount, "drain does not silently drop accepted tail");
                Equal(1, csv.OfType("Eye").Count(), "in-flight first sample retained");
                Check(csv.OfType("Nokov").Select(row => int.Parse(csv.Cell(row, "NokovFrame"), CultureInfo.InvariantCulture))
                    .SequenceEqual(Enumerable.Range(1, queueCapacity)), "all accepted queued rows drained exactly once in FIFO order");
                var end = csv.OfType("End").Single();
                Equal((queueCapacity + 1).ToString(CultureInfo.InvariantCulture), csv.Cell(end, "acceptedCount"), "End records all accepted rows");
                Equal("1", csv.Cell(end, "droppedCount"), "End records overflow count");
                Check(csv.Cell(end, "reason").Contains("QueueOverflow", StringComparison.Ordinal), "End explains overflow");
                Equal("End", csv.Cell(csv.Rows.Last(), "rowType"), "End follows entire accepted tail");
            }
            finally
            {
                release.Set();
                writer.Stop("test cleanup");
                worker.Join(TimeSpan.FromSeconds(10));
                writer.Dispose();
            }
        }
    }

    private static void TestRenderOnly()
    {
        string path = CsvPath("render-only");
        using (var writer = new EyeMotionCalibrationWriter(path, Session))
        {
            var sample = MakeEye(100);
            sample.HeadRaw.Valid = false; // Leave stale, nonzero raw values in the value struct.
            Check(writer.EnqueueEye(1, sample, 1), "render-only synced sample accepted");
            sample.Sequence = 101;
            sample.SyncValid = false;
            Check(writer.EnqueueEye(1, sample, 2), "render-only unsynced sample accepted");
            Check(writer.Stop("render only"), "render-only recording succeeds");
            var csv = ReadCsv(path);
            AssertCounts(writer, csv, 2);
            var eyes = csv.OfType("Eye").ToArray();
            foreach (var eye in eyes)
            {
                Equal("false", csv.Cell(eye, "HeadRawValid"), "raw pose unavailable");
                foreach (string column in csv.Header.Where(name => name.StartsWith("HeadRaw", StringComparison.Ordinal) && name != "HeadRawValid"))
                    Equal("", csv.Cell(eye, column), "unavailable raw field is blank: " + column);
                Equal("true", csv.Cell(eye, "HeadRenderValid"), "render pose remains valid independently");
                Numeric(csv, eye, "HeadRenderTrackingX_m", 0.25);
                Numeric(csv, eye, "HeadRenderExpressedTimeOvrSeconds", 100.26);
                Numeric(csv, eye, "HeadRenderMinusReadMs", 9.75);
            }
            Numeric(csv, eyes[0], "HeadReadPcUnixMs", sample.HeadReadQuestMs - sample.ClockDiff);
            foreach (string column in new[] { "EyeGeometryReadPcUnixMs", "EyeGeometryPosePcUnixMs", "HeadReadPcUnixMs",
                "HeadRawSampleTimePcUnixEstimateMs", "HeadRenderExpressedTimePcUnixEstimateMs" })
                Equal("", csv.Cell(eyes[1], column), "unsynced PC estimate is blank: " + column);
        }
    }

    private static void TestProtocolStages()
    {
        Equal(2, EyeMotionCalibrationProtocol.Version, "protocol v2");
        Equal(10d, EyeMotionCalibrationProtocol.InstructionSeconds, "ten seconds to read each instruction");
        Equal(5d, EyeMotionCalibrationProtocol.BaselineSeconds, "five-second baseline measurement");
        Equal(12d, EyeMotionCalibrationProtocol.MovementSeconds, "twelve-second movement measurement");
        Equal(81d, EyeMotionCalibrationProtocol.TotalSeconds, "protocol duration");

        // Wire values are deliberately not chronological: extending the protocol
        // must not renumber previously serialized stages.
        var wireStages = new[]
        {
            EyeMotionCalibrationStage.Idle, EyeMotionCalibrationStage.Preparing,
            EyeMotionCalibrationStage.Baseline, EyeMotionCalibrationStage.Yaw,
            EyeMotionCalibrationStage.Pitch, EyeMotionCalibrationStage.Validation,
            EyeMotionCalibrationStage.Completed, EyeMotionCalibrationStage.Cancelled,
            EyeMotionCalibrationStage.Failed, EyeMotionCalibrationStage.YawInstruction,
            EyeMotionCalibrationStage.PitchInstruction, EyeMotionCalibrationStage.ValidationInstruction
        };
        Equal(typeof(byte), Enum.GetUnderlyingType(typeof(EyeMotionCalibrationStage)), "stage wire type remains byte");
        Equal(wireStages.Length, Enum.GetValues<EyeMotionCalibrationStage>().Length, "expected complete stage set");
        for (int i = 0; i < wireStages.Length; i++)
            Equal(i, (int)wireStages[i], "stable wire value: " + wireStages[i]);

        var stages = new (double Start, double Duration, EyeMotionCalibrationStage Stage, bool Instruction)[]
        {
            (0, 10, EyeMotionCalibrationStage.Preparing, true),
            (10, 5, EyeMotionCalibrationStage.Baseline, false),
            (15, 10, EyeMotionCalibrationStage.YawInstruction, true),
            (25, 12, EyeMotionCalibrationStage.Yaw, false),
            (37, 10, EyeMotionCalibrationStage.PitchInstruction, true),
            (47, 12, EyeMotionCalibrationStage.Pitch, false),
            (59, 10, EyeMotionCalibrationStage.ValidationInstruction, true),
            (69, 12, EyeMotionCalibrationStage.Validation, false)
        };
        Equal(81d, stages.Sum(item => item.Duration), "independent stage durations add to total");
        Equal(40d, stages.Where(item => item.Instruction).Sum(item => item.Duration), "four full instruction periods");
        Equal(41d, stages.Where(item => !item.Instruction).Sum(item => item.Duration), "measurement-only duration");
        for (int i = 0; i < stages.Length; i++)
        {
            var stage = stages[i];
            Equal(stage.Stage, EyeMotionCalibrationProtocol.StageAt(stage.Start, out double startElapsed), "stage starts at " + stage.Start);
            Equal(0d, startElapsed, "stage clock resets at boundary");
            Equal(stage.Duration, EyeMotionCalibrationProtocol.StageDuration(stage.Stage), "stage duration: " + stage.Stage);
            Equal(stage.Stage, EyeMotionCalibrationProtocol.StageAt(stage.Start + stage.Duration / 2, out double middleElapsed), "stage midpoint");
            Equal(stage.Duration / 2, middleElapsed, "stage-local elapsed at midpoint");
            Equal(stage.Stage, EyeMotionCalibrationProtocol.StageAt(stage.Start + stage.Duration - 0.125, out double tailElapsed), "stage remains active until next boundary");
            Equal(stage.Duration - 0.125, tailElapsed, "stage-local elapsed at tail");
            double beforeEnd = Math.BitDecrement(stage.Start + stage.Duration);
            Equal(stage.Stage, EyeMotionCalibrationProtocol.StageAt(beforeEnd, out double beforeEndElapsed), "last representable instant before next boundary");
            Equal(beforeEnd - stage.Start, beforeEndElapsed, "stage-local elapsed immediately before boundary");
            Check(beforeEndElapsed >= 0 && beforeEndElapsed < stage.Duration, "active elapsed remains within stage duration");
            if (i + 1 < stages.Length)
                Equal(stage.Start + stage.Duration, stages[i + 1].Start, "contiguous stage schedule");
        }
        foreach (double elapsed in new[] { 81d, Math.BitIncrement(81d), 99d, double.MaxValue })
        {
            Equal(EyeMotionCalibrationStage.Completed, EyeMotionCalibrationProtocol.StageAt(elapsed, out double completedElapsed), "complete at and beyond 81 seconds");
            Equal(0d, completedElapsed, "completed stage clock");
        }
        foreach (double elapsed in new[] { -double.Epsilon, -1d, -double.MaxValue })
        {
            Equal(EyeMotionCalibrationStage.Preparing, EyeMotionCalibrationProtocol.StageAt(elapsed, out double clamped), "negative elapsed clamps to preparation");
            Equal(0d, clamped, "negative elapsed clamped to zero");
        }
        foreach (double nonFinite in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            Equal(EyeMotionCalibrationStage.Failed, EyeMotionCalibrationProtocol.StageAt(nonFinite, out double invalidElapsed),
                "non-finite elapsed fails explicitly: " + nonFinite.ToString(CultureInfo.InvariantCulture));
            Equal(0d, invalidElapsed, "failed non-finite stage resets its clock to zero");
        }

        // Enumerate undefined values too, and reject accidental enum-range
        // classification that would omit instruction stages appended after Failed.
        for (int value = byte.MinValue; value <= byte.MaxValue; value++)
        {
            var stage = (EyeMotionCalibrationStage)value;
            bool instruction = stages.Any(item => item.Stage == stage && item.Instruction);
            bool measurement = stages.Any(item => item.Stage == stage && !item.Instruction);
            Equal(instruction, EyeMotionCalibrationProtocol.IsInstruction(stage), "instruction classification: " + stage);
            Equal(measurement, EyeMotionCalibrationProtocol.IsMeasurement(stage), "measurement classification: " + stage);
            Equal(instruction || measurement, EyeMotionCalibrationProtocol.IsActive(stage), "active is union of instruction and measurement: " + stage);
            Check(!(EyeMotionCalibrationProtocol.IsInstruction(stage) && EyeMotionCalibrationProtocol.IsMeasurement(stage)), "instruction and measurement are disjoint: " + stage);
            if (!instruction && !measurement)
                Equal(0d, EyeMotionCalibrationProtocol.StageDuration(stage), "inactive or undefined stages have no timed duration: " + stage);
        }
    }

    private static void TestInstructionRows()
    {
        var phases = new (EyeMotionCalibrationStage Stage, double Start)[]
        {
            (EyeMotionCalibrationStage.Preparing, 0),
            (EyeMotionCalibrationStage.Baseline, 10),
            (EyeMotionCalibrationStage.YawInstruction, 15),
            (EyeMotionCalibrationStage.Yaw, 25),
            (EyeMotionCalibrationStage.PitchInstruction, 37),
            (EyeMotionCalibrationStage.Pitch, 47),
            (EyeMotionCalibrationStage.ValidationInstruction, 59),
            (EyeMotionCalibrationStage.Validation, 69)
        };
        string path = CsvPath("instruction-measurement-stages");
        using (var writer = new EyeMotionCalibrationWriter(path, Session))
        {
            for (int i = 0; i < phases.Length; i++)
            {
                var phase = phases[i];
                var status = MakeStatus("stage transition");
                status.Stage = phase.Stage;
                status.Elapsed = phase.Start;
                status.StageElapsed = 0;
                Check(writer.EnqueueStatus(status, 1000 + i * 2), "stage status accepted: " + phase.Stage);
                var sample = MakeEye((ulong)(i + 1));
                sample.Stage = phase.Stage;
                sample.Elapsed = phase.Start + 0.125;
                sample.StageElapsed = 0.125;
                Check(writer.EnqueueEye(17, sample, 1001 + i * 2), "instruction and measurement samples both retained: " + phase.Stage);
            }
            Check(writer.Stop("all phases retained"), "instruction recording drains successfully");
            var csv = ReadCsv(path);
            AssertCounts(writer, csv, phases.Length * 2);
            var statuses = csv.OfType("Status").ToArray();
            var eyes = csv.OfType("Eye").ToArray();
            Equal(phases.Length, statuses.Length, "every stage status retained");
            Equal(phases.Length, eyes.Length, "instruction samples are not filtered out");
            for (int i = 0; i < phases.Length; i++)
            {
                Equal(phases[i].Stage.ToString(), csv.Cell(statuses[i], "stage"), "status stage retains distinct phase name");
                Equal(phases[i].Stage.ToString(), csv.Cell(eyes[i], "stage"), "eye stage retains distinct phase name");
                Equal((i + 1).ToString(CultureInfo.InvariantCulture), csv.Cell(eyes[i], "sampleSequence"), "phase samples keep admission order");
                Numeric(csv, statuses[i], "elapsedSeconds", phases[i].Start);
                Numeric(csv, statuses[i], "stageElapsedSeconds", 0);
                Numeric(csv, eyes[i], "elapsedSeconds", phases[i].Start + 0.125);
                Numeric(csv, eyes[i], "stageElapsedSeconds", 0.125);
                Numeric(csv, eyes[i], "EyeGeometryLeftOriginX", 1.25);
                Numeric(csv, eyes[i], "HeadRawTrackingX_m", 0.125);
            }
            Check(eyes.Select(row => csv.Cell(row, "stage")).Distinct(StringComparer.Ordinal).Count() == phases.Length,
                "instruction and measurement phases can be separated offline without changing CSV shape");
        }
    }

    private static void TestNokovSubscriberSnapshot()
    {
        Check(!EyeMotionCalibrationNokovCapture.HasSubscribers, "test starts without native subscribers");
        string pathA = CsvPath("native-session-a");
        string pathB = CsvPath("native-session-b");
        using (var writerA = new EyeMotionCalibrationWriter(pathA, Session))
        using (var writerB = new EyeMotionCalibrationWriter(pathB, Session + 1))
        {
            int callsA = 0;
            int callsB = 0;
            bool acceptedA = false;
            bool acceptedB = false;
            Action<EyeMotionCalibrationNokovSample> subscriberA = sample =>
            {
                callsA++;
                acceptedA = writerA.EnqueueNokov(sample);
            };
            Action<EyeMotionCalibrationNokovSample> subscriberB = sample =>
            {
                callsB++;
                acceptedB = writerB.EnqueueNokov(sample);
            };
            try
            {
                EyeMotionCalibrationNokovCapture.SampleReceived += subscriberA;
                var snapshotA = EyeMotionCalibrationNokovCapture.SnapshotSubscribers();
                Check(snapshotA != null, "active A callback snapshot exists");
                snapshotA(MakeNokov(100));
                Check(acceptedA, "A accepts its original frame before stopping");
                Equal(1, callsA, "initial snapshot invokes A exactly once");

                EyeMotionCalibrationNokovCapture.SampleReceived -= subscriberA;
                Check(writerA.Stop("session A stopped"), "A stops and closes before late callback");
                EyeMotionCalibrationNokovCapture.SampleReceived += subscriberB;
                snapshotA(MakeNokov(101)); // Native frame began before the session changed.
                Equal(2, callsA, "old snapshot still invokes only A after subscription changes");
                Check(!acceptedA, "stopped A rejects the late frame without touching disposed state");
                Equal(0, callsB, "new B does not receive the old in-flight frame");

                var snapshotB = EyeMotionCalibrationNokovCapture.SnapshotSubscribers();
                Check(snapshotB != null, "new callback snapshots B");
                snapshotB(MakeNokov(200));
                Equal(2, callsA, "fresh snapshot does not invoke old A");
                Equal(1, callsB, "fresh snapshot invokes B exactly once");
                Check(acceptedB, "B accepts its own fresh frame");
                Check(writerB.Stop("session B stopped"), "B drains its fresh frame");

                var csvA = ReadCsv(pathA);
                var csvB = ReadCsv(pathB);
                AssertRowTypes(csvA, "Session", "Nokov", "End");
                AssertRowTypes(csvB, "Session", "Nokov", "End");
                Equal("100", csvA.Cell(csvA.OfType("Nokov").Single(), "NokovFrame"), "A retains only its pre-stop frame");
                Equal("200", csvB.Cell(csvB.OfType("Nokov").Single(), "NokovFrame"), "B contains no previous-session frame");
                foreach (var row in csvB.Rows.Skip(1))
                    Equal((Session + 1).ToString(CultureInfo.InvariantCulture), csvB.Cell(row, "sessionId"), "B uses its distinct session ID");
                Equal(0L, writerA.DroppedCount, "late rejection does not count as an admitted-row loss");
                Equal(0L, writerB.DroppedCount, "B loses no admitted rows");
            }
            finally
            {
                EyeMotionCalibrationNokovCapture.SampleReceived -= subscriberA;
                EyeMotionCalibrationNokovCapture.SampleReceived -= subscriberB;
            }
        }
        Check(!EyeMotionCalibrationNokovCapture.HasSubscribers, "test removes all its subscriptions");
        Check(EyeMotionCalibrationNokovCapture.SnapshotSubscribers() == null, "empty subscriber snapshot is null");
    }

    private static FieldInfo PrivateField(string name) => typeof(EyeMotionCalibrationWriter)
        .GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new InvalidOperationException("Missing private writer field for failure-only host test: " + name);

    private sealed class BlockingStreamWriter : StreamWriter
    {
        private readonly StreamWriter inner;
        private readonly ManualResetEventSlim entered;
        private readonly ManualResetEventSlim release;
        private readonly bool blockFlush;
        internal BlockingStreamWriter(StreamWriter inner, ManualResetEventSlim entered, ManualResetEventSlim release, bool blockFlush)
            : base(Stream.Null)
        { this.inner = inner; this.entered = entered; this.release = release; this.blockFlush = blockFlush; }
        public override void WriteLine(string value)
        {
            if (!blockFlush) Block();
            inner.WriteLine(value);
        }
        public override void Flush()
        {
            if (blockFlush) Block();
            inner.Flush();
        }
        private void Block() { entered.Set(); release.Wait(); }
        protected override void Dispose(bool disposing)
        {
            try { if (disposing) inner.Dispose(); }
            finally { base.Dispose(disposing); }
        }
    }

    private static EyeMotionCalibrationStatus MakeStatus(string reason) => new EyeMotionCalibrationStatus
    {
        Version = EyeMotionCalibrationProtocol.Version, Session = Session,
        Stage = EyeMotionCalibrationStage.Yaw, Elapsed = 26.125, StageElapsed = 1.125,
        SampleCount = 10, ValidEyeCount = 9, Reason = reason,
        TargetPosition = new Vector3(7.25f, 8.5f, 9.75f), TargetRotation = new Quaternion(0, 0, 0, 1)
    };

    private static EyeMotionCalibrationSample MakeEye(ulong sequence) => new EyeMotionCalibrationSample
    {
        Session = Session, Sequence = sequence, Stage = EyeMotionCalibrationStage.Yaw,
        Elapsed = 26.125, StageElapsed = 1.125, EyeSourceRepeated = true,
        Eye = new EyeGeometrySample
        {
            Flags = (EyeGeometryFlags)1023, Sequence = 7, Session = 1700000000000L, Frame = 120, Phase = 0,
            ReadQuestMs = 1700000000000.125, ReadOvrSeconds = 100.25, PoseOvrSeconds = 100.24875,
            LeftConfidence = 0.875f, RightConfidence = 0.75f, MinimumHitConfidence = 0.5f,
            LayerMask = -1, MaxDistance = 20, WorldScale = new Vector3(1, 1, 1),
            LeftOrigin = new Vector3(1.25f, 2.5f, 3.75f), LeftDirection = new Vector3(0, 0, 1),
            RightOrigin = new Vector3(1.5f, 2.5f, 3.75f), RightDirection = new Vector3(0, 0, 1),
            CombinedOrigin = new Vector3(1.375f, 2.5f, 3.75f), CombinedDirection = new Vector3(0, 0, 1),
            HitPoint = new Vector3(1.375f, 2.5f, 6.25f), HitDistance = 2.5f, ColliderInstanceId = 246
        },
        TrackingWorldPosition = new Vector3(10.25f, 11.5f, 12.75f),
        TrackingWorldRotation = new Quaternion(0, 0, 0, 1), TrackingWorldScale = new Vector3(1, 1.5f, 2),
        TargetPosition = new Vector3(7.25f, 8.5f, 9.75f), TargetRotation = new Quaternion(0, 0, 0, 1),
        HeadReadQuestMs = 1700000000000.375, HeadReadOvrSeconds = 100.25025,
        HeadRawTimeOvrSeconds = 100.25, HeadRenderTimeOvrSeconds = 100.26,
        HeadRaw = new RigidPoseValue { Valid = true, Px = 0.125f, Py = 1.75f, Pz = 0.5f, Qw = 1 },
        HeadRender = new RigidPoseValue { Valid = true, Px = 0.25f, Py = 1.875f, Pz = 0.625f, Qw = 1 },
        SyncValid = true, ClockDiff = 13.25, SyncRttMs = 4.5, SyncAgeMs = 100.75,
        SyncUncertaintyMs = 2.25, SyncSampleCount = 12
    };

    private static EyeMotionCalibrationNokovSample MakeNokov(int frame) => new EyeMotionCalibrationNokovSample
    {
        RigidBodyId = 3, Frame = frame, Tracked = true, SdkTimestamp = 200.125, SdkLatency = 0.25,
        PcCallbackUnixMs = 1700000000102.625, SdkPosition = new Vector3(100.25f, 200.5f, 300.75f),
        SdkRotation = new Quaternion(0, 0, 0, 1), ConvertedValid = true, UpAxis = 1, LengthUnit = 2,
        UnityPosition = new Vector3(0.10025f, 0.2005f, 0.30075f), UnityRotation = new Quaternion(0, 0, 0, 1)
    };

    private static void AssertCounts(EyeMotionCalibrationWriter writer, CsvTable csv, int accepted)
    {
        Equal((long)csv.Rows.Count - 1, (long)writer.WrittenCount, "written count includes Session and End, not header");
        Equal(0L, (long)writer.DroppedCount, "no unintended drops");
        Check(string.IsNullOrEmpty(writer.Error), "clean writer has no Error: " + writer.Error);
        Equal(accepted.ToString(CultureInfo.InvariantCulture), csv.Cell(csv.OfType("End").Single(), "acceptedCount"), "End accepted count");
        foreach (var row in csv.Rows.Skip(1))
            Equal(Session.ToString(CultureInfo.InvariantCulture), csv.Cell(row, "sessionId"), "row session association");
    }

    private static CsvTable ReadCsv(string path)
    {
        var csv = new CsvTable(ParseCsv(File.ReadAllText(path)));
        Equal(ExpectedColumnCount, csv.Header.Length, "independent fixed column count");
        Equal(ExpectedColumnCount, EyeMotionCalibrationWriter.CsvColumnCount, "production schema column count");
        Equal(csv.Header.Length, csv.Header.Distinct(StringComparer.Ordinal).Count(), "unique headers");
        Check(csv.Header.All(name => name.Length > 0), "nonempty header names");
        string[] prefix = "schemaVersion,rowType,sessionId,stage,elapsedSeconds,stageElapsedSeconds,pcReceiveUnixMs,connectionId,sampleSequence,reason,acceptedCount,writtenBeforeRow,droppedCount,statusSampleCount,statusValidEyeCount".Split(',');
        Check(csv.Header.Take(prefix.Length).SequenceEqual(prefix), "fixed metadata prefix");
        Check(csv.Header.Skip(prefix.Length).Take(EyeGeometryCodec.AddedColumnCount)
            .SequenceEqual(EyeGeometryCodec.CsvHeader.Split(',')), "geometry schema preserves existing order");
        const string suffix =
            "EyeSourceRepeated,TrackingWorldPositionX,TrackingWorldPositionY,TrackingWorldPositionZ," +
            "TrackingWorldRotationX,TrackingWorldRotationY,TrackingWorldRotationZ,TrackingWorldRotationW," +
            "TrackingWorldScaleX,TrackingWorldScaleY,TrackingWorldScaleZ," +
            "TargetPositionX,TargetPositionY,TargetPositionZ,TargetRotationX,TargetRotationY,TargetRotationZ,TargetRotationW," +
            "HeadReadQuestUnixMs,HeadReadPcUnixMs,HeadReadOvrSeconds," +
            "HeadRawSampleTimeOvrSeconds,HeadRawSampleTimeQuestUnixEstimateMs,HeadRawSampleTimePcUnixEstimateMs," +
            "HeadRenderExpressedTimeOvrSeconds,HeadRenderExpressedTimeQuestUnixEstimateMs,HeadRenderExpressedTimePcUnixEstimateMs," +
            "HeadRawSampleAgeMs,HeadRenderMinusReadMs,HeadReadMinusEyeReadMs," +
            "HeadRawValid,HeadRawTrackingX_m,HeadRawTrackingY_m,HeadRawTrackingZ_m,HeadRawQuatX,HeadRawQuatY,HeadRawQuatZ,HeadRawQuatW," +
            "HeadRenderValid,HeadRenderTrackingX_m,HeadRenderTrackingY_m,HeadRenderTrackingZ_m,HeadRenderQuatX,HeadRenderQuatY,HeadRenderQuatZ,HeadRenderQuatW," +
            "ClockSyncValid,ClockDiffVrMinusPcMs,SyncRttMs,SyncAgeMs,SyncUncertaintyMs,SyncSampleCount," +
            "NokovRigidBodyId,NokovFrame,NokovTracked,NokovSdkFrameGroupUnixMs,NokovSdkCaptureToSendLatencyRaw,NokovPcCallbackUnixMs," +
            "NokovSdkPositionX,NokovSdkPositionY,NokovSdkPositionZ,NokovSdkQuatX,NokovSdkQuatY,NokovSdkQuatZ,NokovSdkQuatW," +
            "NokovConvertedValid,NokovUpAxis,NokovLengthUnit,NokovUnityPositionX,NokovUnityPositionY,NokovUnityPositionZ," +
            "NokovUnityQuatX,NokovUnityQuatY,NokovUnityQuatZ,NokovUnityQuatW";
        Check(csv.Header.Skip(prefix.Length + EyeGeometryCodec.AddedColumnCount)
            .SequenceEqual(suffix.Split(',')), "fixed calibration schema suffix and order");
        foreach (var row in csv.Rows.Skip(1))
        {
            Equal(csv.Header.Length, row.Length, "rectangular " + csv.Cell(row, "rowType") + " row");
            Equal("2", csv.Cell(row, "schemaVersion"), "protocol v2 is recorded in the unchanged schemaVersion column");
        }
        return csv;
    }

    // RFC 4180-style parser, including commas and doubled quotes. Checking physical
    // lines is separate so a accidentally unescaped line break cannot slip by.
    private static List<string[]> ParseCsv(string input)
    {
        var rows = new List<string[]>();
        var row = new List<string>();
        var cell = new StringBuilder();
        bool quoted = false;
        bool closedQuote = false;
        for (int i = 0; i < input.Length; i++)
        {
            char ch = input[i];
            if (quoted)
            {
                if (ch != '"') { cell.Append(ch); continue; }
                if (i + 1 < input.Length && input[i + 1] == '"') { cell.Append('"'); i++; continue; }
                quoted = false; closedQuote = true; continue;
            }
            if (ch == '"')
            {
                Check(cell.Length == 0 && !closedQuote, "opening CSV quote is at field start");
                quoted = true; continue;
            }
            if (ch == ',' || ch == '\r' || ch == '\n')
            {
                row.Add(cell.ToString()); cell.Clear(); closedQuote = false;
                if (ch == ',') continue;
                if (ch == '\r' && i + 1 < input.Length && input[i + 1] == '\n') i++;
                rows.Add(row.ToArray()); row.Clear(); continue;
            }
            Check(!closedQuote, "no unexpected content after closing CSV quote");
            cell.Append(ch);
        }
        Check(!quoted, "CSV contains no unterminated quoted field");
        if (cell.Length > 0 || row.Count > 0 || closedQuote) { row.Add(cell.ToString()); rows.Add(row.ToArray()); }
        Check(rows.Count > 0, "CSV header exists");
        return rows;
    }

    private static void AssertRowTypes(CsvTable csv, params string[] expected) =>
        Check(csv.Rows.Skip(1).Select(row => csv.Cell(row, "rowType")).SequenceEqual(expected), "expected row types in admission order");

    private static void Numeric(CsvTable csv, string[] row, string column, double expected)
    {
        string actual = csv.Cell(row, column);
        Check(!actual.Contains(','), column + " does not use culture-specific decimal comma");
        Check(double.TryParse(actual, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed), column + " is an invariant number: " + actual);
        Check(Math.Abs(parsed - expected) <= Math.Max(0.000001, Math.Abs(expected) * 1e-14), column + " expected " + expected.ToString("R", CultureInfo.InvariantCulture) + ", got " + actual);
    }

    private static string CsvPath(string name) => Path.Combine(ArtifactRoot, name + ".csv");
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static void Equal<T>(T expected, T actual, string message) =>
        Check(EqualityComparer<T>.Default.Equals(expected, actual), message + ": expected [" + expected + "], got [" + actual + "]");

    private sealed class CsvTable
    {
        internal readonly List<string[]> Rows;
        internal readonly string[] Header;
        private readonly Dictionary<string, int> indexes;
        internal CsvTable(List<string[]> rows)
        {
            Rows = rows; Header = rows[0];
            indexes = Header.Select((name, index) => (name, index)).ToDictionary(pair => pair.name, pair => pair.index, StringComparer.Ordinal);
        }
        internal string Cell(string[] row, string name) => row[indexes[name]];
        internal IEnumerable<string[]> OfType(string type) => Rows.Skip(1).Where(row => Cell(row, "rowType") == type);
    }
}
