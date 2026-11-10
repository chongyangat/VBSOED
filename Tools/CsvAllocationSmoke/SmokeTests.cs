using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using GameLogic;
using GameMain;
using Unity.Profiling;
using UnityEngine;
using Object = UnityEngine.Object;

public static class CsvAllocationSmoke
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly List<string> Results = new List<string>();
    private static readonly List<string> Measurements = new List<string>();
    private static string output;
    private static int passed, failed;
    private static long rowComparisons, scalarComparisons;

    public static int Run(string directory)
    {
        output = directory;
        RunTest("ScalarFormattingMatchesRuntimeAtBoundariesAndCultures", ScalarFormatting);
        RunTest("CsvLineBufferPreservesUtf8NewlinesGrowthAndAutoFlush", LineBuffer);
        RunTest("GazeAll92ColumnsMatchGitBaseline", GazeRows);
        RunTest("HandAll60ColumnsMatchGitBaseline", HandRows);
        RunTest("NetworkAll23ColumnsMatchGitBaseline", NetworkRows);
        RunTest("GazeAllocationAgainstLegacyPositiveControl", GazeAllocation);
        RunTest("HandAllocationAgainstLegacyPositiveControl", HandAllocation);
        RunTest("NetworkAllocationAgainstLegacyPositiveControl", NetworkAllocation);
        RunTest("IsolatedDateFormattingAllocationDiagnostic", DateAllocationDiagnostic);
        RunTest("GazeStopDrainsAcceptedRowsAndClosesFile", GazeDrain);
        RunTest("HandStopDrainsAcceptedRowsAndClosesFile", HandDrain);
        RunTest("NetworkStopDrainsAndNextSessionHasNoOldRows", NetworkDrain);
        RunTest("NetworkSlowWriterStopWaitsAndAdmissionCloses", NetworkSlowStop);
        RunTest("NetworkProducerWaitingAtAdmissionRejectsAfterStop", NetworkWaitingAdmission);
        File.WriteAllLines(Path.Combine(output, "test-results.csv"), new[] { "test,status,detail" }.Concat(Results), new UTF8Encoding(true));
        Type monoType = Type.GetType("Mono.Runtime");
        var display = monoType == null ? null : monoType.GetMethod("GetDisplayName", BindingFlags.NonPublic | BindingFlags.Static);
        string mono = display == null ? "unavailable" : (string)display.Invoke(null, null);
        File.WriteAllText(Path.Combine(output, "summary.json"),
            "{\n  \"passed\": " + passed + ",\n  \"failed\": " + failed + ",\n  \"runtime\": " + Json(mono) +
            ",\n  \"row_comparisons\": " + rowComparisons + ",\n  \"scalar_comparisons\": " + scalarComparisons +
            ",\n  \"measurement_api\": \"Unity ProfilerRecorder GC.Alloc, CollectOnlyOnCurrentThread; allocation-positive legacy implementations extracted from git.\",\n  \"measurements\": [" + string.Join(",", Measurements) +
            "],\n  \"boundary\": \"Production formatting and queue/worker code under Unity Mono with synthetic rows and host adapters. Allocation measurement includes formatting, copying, StreamWriter UTF-8 encoding and a pre-created nonallocating sink after warmup; excludes live network, sensors, queue admission and real disk timing.\"\n}\n", new UTF8Encoding(false));
        return failed == 0 ? 0 : 1;
    }

    private static void RunTest(string name, Action action)
    {
        var prior = CultureInfo.CurrentCulture;
        try { action(); passed++; Results.Add(Csv(name) + ",PASS,\"\""); }
        catch (Exception e) { failed++; Results.Add(Csv(name) + ",FAIL," + Csv(e.ToString())); }
        finally { CultureInfo.CurrentCulture = prior; }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Equal<T>(T expected, T actual, string name)
    { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception(name + ": expected=" + expected + ", actual=" + actual); }
    private static string Csv(string s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
    private static string Json(string s) => "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n") + "\"";
    private static string PathFor(string name) => Path.Combine(output, name + ".csv");
    private static T Copy<T>(object source) where T : struct
    {
        object target = default(T);
        foreach (FieldInfo f in source.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public))
            typeof(T).GetField(f.Name).SetValue(target, f.GetValue(source));
        return (T)target;
    }
    private static IEnumerable<CultureInfo> Cultures()
    {
        yield return CultureInfo.GetCultureInfo("en-US");
        yield return CultureInfo.GetCultureInfo("fr-FR");
        yield return CultureInfo.GetCultureInfo("ar-SA");
        var custom = (CultureInfo)Invariant.Clone();
        custom.NumberFormat.NegativeSign = "negative";
        yield return custom;
    }

    private static void ScalarFormatting()
    {
        var builder = new StringBuilder(8192);
        double[] doubles = { 0d, -0d, 0.0000000005, -0.0005, 1.005, 2.675, double.Epsilon, double.MaxValue, double.MinValue, double.NaN, double.PositiveInfinity, double.NegativeInfinity, 1789807667595.080d, -1234.56789 };
        float[] floats = { 0f, -0f, float.Epsilon, float.MaxValue, float.MinValue, float.NaN, float.PositiveInfinity, float.NegativeInfinity, 1.005f, -0.0005f, 123456.789f };
        foreach (var culture in Cultures())
        {
            CultureInfo.CurrentCulture = culture;
            foreach (IFormatProvider provider in new IFormatProvider[] { null, Invariant, culture })
            foreach (string format in new[] { null, "F1", "F2", "F3", "F6", "F9", "G9", "R" })
            {
                foreach (double value in doubles) { builder.Clear(); CsvFormatting.Append(builder, value, format, provider); Equal(value.ToString(format, provider), builder.ToString(), "double " + format); scalarComparisons++; }
                foreach (float value in floats) { builder.Clear(); CsvFormatting.Append(builder, value, format, provider); Equal(value.ToString(format, provider), builder.ToString(), "float " + format); scalarComparisons++; }
            }
            foreach (IFormatProvider provider in new IFormatProvider[] { null, Invariant, culture })
            {
                foreach (int value in new[] { int.MinValue, -1, 0, int.MaxValue }) { builder.Clear(); CsvFormatting.Append(builder, value, provider: provider); Equal(value.ToString(provider), builder.ToString(), "int"); scalarComparisons++; }
                foreach (long value in new[] { long.MinValue, -1L, 0L, long.MaxValue }) { builder.Clear(); CsvFormatting.Append(builder, value, provider: provider); Equal(value.ToString(provider), builder.ToString(), "long"); scalarComparisons++; }
                foreach (uint value in new[] { 0U, uint.MaxValue }) { builder.Clear(); CsvFormatting.Append(builder, value, provider: provider); Equal(value.ToString(provider), builder.ToString(), "uint"); scalarComparisons++; }
                foreach (ulong value in new[] { 0UL, ulong.MaxValue }) { builder.Clear(); CsvFormatting.Append(builder, value, provider: provider); Equal(value.ToString(provider), builder.ToString(), "ulong"); scalarComparisons++; }
            }
            // ar-SA's calendar does not cover DateTime.Min/Max; invariant provider
            // is what production gaze uses, while network needs current culture.
            foreach (DateTime value in new[] { DateTime.MinValue, DateTime.MaxValue, new DateTime(2026, 9, 19, 16, 47, 47, 509) })
            foreach (string format in new[] { "yyyy-MM-dd", "HH:mm:ss.fff", "yyyy-MM-dd HH:mm:ss.fff" })
            { builder.Clear(); CsvFormatting.Append(builder, value, format, Invariant); Equal(value.ToString(format, Invariant), builder.ToString(), "date invariant"); scalarComparisons++; }
            DateTime recent = new DateTime(2026, 9, 19, 16, 47, 47, 509);
            builder.Clear(); CsvFormatting.Append(builder, recent, "yyyy-MM-dd HH:mm:ss.fff"); Equal(recent.ToString("yyyy-MM-dd HH:mm:ss.fff"), builder.ToString(), "date current"); scalarComparisons++;
        }
        // Exercise the compatibility fallback, which is allowed to allocate for
        // deliberately oversized/custom formats outside production's formats.
        var wide = (CultureInfo)Invariant.Clone(); wide.NumberFormat.NegativeSign = new string('x', 500);
        builder.Clear(); CsvFormatting.Append(builder, -12.5, "F9", wide); Equal((-12.5).ToString("F9", wide), builder.ToString(), "oversized fallback"); scalarComparisons++;
    }

    private static void LineBuffer()
    {
        foreach (string newline in new[] { "\r\n", "\n", "END" })
        foreach (bool autoFlush in new[] { false, true })
        {
            var stream = new MemoryStream();
            var writer = new StreamWriter(stream, new UTF8Encoding(false), 128, true) { NewLine = newline, AutoFlush = autoFlush };
            var line = new CsvLineBuffer(writer, 1);
            string[] rows = { "", "x,中,😀", new string('长', 9000), "tail", "" };
            foreach (string row in rows) line.WriteLine(new StringBuilder(row));
            writer.Flush();
            Equal(string.Join(newline, rows) + newline, Encoding.UTF8.GetString(stream.ToArray()), "row bytes/newlines");
            writer.Dispose(); stream.Dispose();
        }
        using (var sink = new CountingStream())
        using (var writer = new StreamWriter(sink, new UTF8Encoding(false), 8192) { AutoFlush = true })
        {
            var line = new CsvLineBuffer(writer);
            var text = new StringBuilder("short,record");
            long before = sink.FlushCount; line.WriteLine(text);
            Equal(1L, sink.FlushCount - before, "one AutoFlush per complete row");
        }
    }

    private static GazeDataSaver.PendingRow GazeRow(int seed)
    {
        var v = new Vector3(1.23456789f, -0.000005f * seed, 123456.789f);
        return new GazeDataSaver.PendingRow {
            Index = seed % 7 == 0 ? long.MaxValue : seed,
            ReceivedLocalTime = new DateTime(2026, 9, 19, 16, 47, 47, 509).AddMilliseconds(seed),
            Left = seed % 2 == 0 ? v : (Vector3?)null, Right = v, Combined = seed % 3 == 0 ? null : (Vector3?)v,
            HmdPosition = v, HmdRotation = seed % 4 == 0 ? null : (Vector3?)v,
            ReadTimeQuestUnixMs = 1789807667595.080 + seed, ReadTimeOvrSeconds = 132.123456789,
            PoseTimeOvrSeconds = 132.137654321, PoseTimeQuestUnixMs = seed % 9 == 0 ? double.NaN : 1789807667609.277,
            PoseTimeOffsetFromReadMs = -0.0005, UnityFrame = seed % 5 == 0 ? int.MinValue : seed,
            TimingValid = seed % 3 != 0, SendTimeQuestUnixMs = seed % 7 == 0 ? 0 : 1789807667610L,
            Sync = new UDPClockSync.ClockSyncSnapshot(seed % 4 != 0, -2.1234, seed % 5 == 0 ? double.NaN : 1.2345, 33.3333, 0.0005, seed, seed % 6 == 0 ? null : "Ready"),
            PacketSequence = seed % 5 == 0 ? uint.MaxValue : (uint)seed,
            Geometry = Geometry(seed), GeometryStatus = (EyeGeometryDecodeStatus)(seed % 4), GeometrySampleStatus = seed % 3 == 0 ? "Repeat" : "New"
        };
    }
    private static EyeGeometrySample Geometry(int seed)
    {
        return new EyeGeometrySample {
            Flags = seed % 2 == 0 ? (EyeGeometryFlags)1023 : EyeGeometryFlags.SdkRead,
            Sequence = (uint)seed, Session = 1789807667509, Frame = seed, Phase = (byte)(seed % 2),
            ReadQuestMs = 1789807667595.080, ReadOvrSeconds = 123.123456789, PoseOvrSeconds = 123.134567891,
            LeftConfidence = 0.875f, RightConfidence = 0.99f, MinimumHitConfidence = 0.5f, LayerMask = -1,
            MaxDistance = 1000f, WorldScale = new Vector3(1, 2, 3), LeftOrigin = new Vector3(-.03f, 1.6f, -.00005f), LeftDirection = Vector3.forward,
            RightOrigin = new Vector3(.03f, 1.6f, .00005f), RightDirection = Vector3.forward,
            CombinedOrigin = new Vector3(0, 1.6f, 0), CombinedDirection = Vector3.forward,
            HitPoint = new Vector3(0, 1.6f, 3), HitDistance = 3f, ColliderInstanceId = -2147483647
        };
    }
    private static HandRigidPoseSample HandRow(int seed)
    {
        object boxed = default(HandRigidPoseSample);
        foreach (FieldInfo field in typeof(HandRigidPoseSample).GetFields())
        {
            if (field.FieldType == typeof(double)) field.SetValue(boxed, seed % 9 == 0 ? double.NaN : 1789807667595.080 + seed * .123);
            else if (field.FieldType == typeof(float)) field.SetValue(boxed, seed % 8 == 0 ? float.PositiveInfinity : -1.005f + seed * .001f);
            else if (field.FieldType == typeof(bool)) field.SetValue(boxed, seed % 3 != 0);
            else if (field.FieldType == typeof(int)) field.SetValue(boxed, seed % 7 == 0 ? int.MinValue : seed);
            else if (field.FieldType == typeof(uint)) field.SetValue(boxed, (uint)seed);
            else if (field.FieldType == typeof(ulong)) field.SetValue(boxed, seed % 5 == 0 ? ulong.MaxValue : (ulong)seed);
            else if (field.FieldType == typeof(long)) field.SetValue(boxed, seed % 11 == 0 ? long.MaxValue : (long)seed);
            else if (field.FieldType == typeof(byte)) field.SetValue(boxed, (byte)(seed % 3));
        }
        var row = (HandRigidPoseSample)boxed;
        row.SessionId = 314159; row.Hand = (RecordedHand)(seed % 2); row.TimestampSource = (HandPoseTimestampSource)(seed % 4);
        row.Palm = new RigidPoseValue { Valid = seed % 2 == 0, Px = -1.005f, Py = 1234.5678f, Pz = -0f, Qx = .12345678f, Qy = -.12345678f, Qz = 0, Qw = 1 };
        row.Wrist = row.Palm; row.Wrist.Valid = seed % 3 != 0;
        return row;
    }
    private static NetworkPerformanceMonitor.PerformanceData NetworkRow(int seed)
    {
        object boxed = default(NetworkPerformanceMonitor.PerformanceData);
        foreach (FieldInfo field in typeof(NetworkPerformanceMonitor.PerformanceData).GetFields())
        {
            if (field.FieldType == typeof(float)) field.SetValue(boxed, seed % 9 == 0 ? float.NaN : -1.005f + seed * .001f);
            else if (field.FieldType == typeof(double)) field.SetValue(boxed, seed % 8 == 0 ? double.PositiveInfinity : -1.23456789 * seed);
        }
        var data = (NetworkPerformanceMonitor.PerformanceData)boxed;
        data.sampleTimestamp = "2026-09-19 16:47:47.509"; data.sentTimestamp = seed % 3 == 0 ? 0UL : 1789807667509UL;
        data.link = "动捕→PC"; data.measurementType = seed % 5 == 0 ? null : "OneWay";
        data.syncValid = seed % 2 == 0; data.syncState = seed % 7 == 0 ? null : "Ready"; data.syncSampleCount = seed % 6 == 0 ? int.MinValue : seed;
        return data;
    }
    private static void GazeRows()
    {
        var old = new StringBuilder(4096); var current = new StringBuilder(4096);
        Equal(LegacyGazeDataSaver.HeaderLine + ",sceneLoadEpoch", GazeDataSaver.HeaderLine, "gaze header");
        foreach (var culture in Cultures())
        {
            CultureInfo.CurrentCulture = culture;
            for (int i = 0; i < 160; i++)
            {
                var row = GazeRow(i);
                LegacyGazeDataSaver.FormatRow(old, Copy<LegacyGazeDataSaver.PendingRow>(row));
                GazeDataSaver.FormatRow(current, row);
                Equal(old.ToString() + ",", current.ToString(), "gaze " + i + " " + culture.Name);
                Equal(93, current.ToString().Split(',').Length, "gaze columns"); rowComparisons++;
            }
            for (int scenario = 0; scenario < 3; scenario++)
            {
                var row = GazeRow(22);
                row.GeometryStatus = scenario == 2 ? (EyeGeometryDecodeStatus)999 : EyeGeometryDecodeStatus.Valid;
                if (scenario == 1) row.Geometry.Flags &= ~EyeGeometryFlags.Hit;
                LegacyGazeDataSaver.FormatRow(old, Copy<LegacyGazeDataSaver.PendingRow>(row));
                GazeDataSaver.FormatRow(current, row);
                Equal(old.ToString() + ",", current.ToString(), "full geometry / no-hit / unknown status " + scenario);
                Equal(93, current.ToString().Split(',').Length, "full geometry columns"); rowComparisons++;
            }
        }
    }
    private static void HandRows()
    {
        var old = new StringBuilder(4096); var current = new StringBuilder(4096);
        Equal(LegacyHandRigidPoseCsvWriter.CsvHeader, HandRigidPoseCsvWriter.CsvHeader, "hand header");
        foreach (var culture in Cultures())
        {
            CultureInfo.CurrentCulture = culture;
            for (int i = 0; i < 160; i++)
            {
                var row = HandRow(i);
                LegacyHandRigidPoseCsvWriter.FormatCsvLine(old, -123, row); HandRigidPoseCsvWriter.FormatCsvLine(current, -123, row);
                Equal(old.ToString(), current.ToString(), "hand " + i + " " + culture.Name);
                Equal(60, current.ToString().Split(',').Length, "hand columns"); rowComparisons++;
            }
        }
    }
    private static void NetworkRows()
    {
        var go = new GameObject("Network CSV comparison");
        try
        {
            var old = go.AddComponent<LegacyNetworkPerformanceMonitor>(); var current = go.AddComponent<NetworkPerformanceMonitor>();
            Equal(LegacyNetworkPerformanceMonitor.GetCsvHeader(), NetworkPerformanceMonitor.GetCsvHeader(), "network header");
            foreach (var culture in Cultures())
            {
                CultureInfo.CurrentCulture = culture;
                for (int i = 0; i < 160; i++)
                {
                    var row = NetworkRow(i); string expected = old.FormatRecordingLine(Copy<LegacyNetworkPerformanceMonitor.PerformanceData>(row));
                    current.FormatRecordingLine(row);
                    Equal(expected, current._recordingSb.ToString(), "network " + i + " " + culture.Name);
                    Equal(23, current._recordingSb.ToString().Split(',').Length, "network columns"); rowComparisons++;
                }
            }
        }
        finally { Object.DestroyImmediate(go); }
    }

    private static long Measure(string name, int iterations, Action action)
    {
        using (var recorder = new ProfilerRecorder(ProfilerCategory.Internal, "GC.Alloc", 65536, ProfilerRecorderOptions.CollectOnlyOnCurrentThread))
        {
            Check(recorder.Valid, "GC.Alloc recorder unavailable");
            recorder.Start(); recorder.Stop(); recorder.Reset();
            var timer = new Stopwatch(); timer.Start(); recorder.Start(); action(); recorder.Stop(); timer.Stop();
            Check(!recorder.WrappedAround && recorder.Count < recorder.Capacity, "recorder capacity exhausted");
            long value = 0, events = 0;
            for (int i = 0; i < recorder.Count; i++) { var sample = recorder.GetSample(i); value += sample.Value; events += sample.Count; }
            Measurements.Add("{\"name\":" + Json(name) + ",\"iterations\":" + iterations + ",\"allocation_events\":" + events + ",\"events_per_row\":" + ((double)events / iterations).ToString("R", Invariant) + ",\"total_value\":" + value + ",\"value_unit\":" + Json(recorder.UnitType.ToString()) + ",\"elapsed_ms\":" + timer.Elapsed.TotalMilliseconds.ToString("R", Invariant) + "}");
            return events;
        }
    }
    private static void AllocationPair(string name, Action current, Action legacy, CountingStream sink)
    {
        CultureInfo.CurrentCulture = Invariant;
        for (int i = 0; i < 256; i++) { current(); legacy(); }
        const int iterations = 256;
        long before = sink.ByteCount;
        long oldEvents = Measure(name + "_legacy_positive_control", iterations, () => { for (int i = 0; i < iterations; i++) legacy(); });
        long newEvents = Measure(name + "_optimized", iterations, () => { for (int i = 0; i < iterations; i++) current(); });
        Check(oldEvents > iterations, name + " legacy must produce allocations");
        Check(newEvents < oldEvents / 2, name + " optimized allocation events must be less than half of legacy; old=" + oldEvents + " new=" + newEvents);
        Check(sink.ByteCount > before, "encoded bytes actually reached sink");
    }
    private static void GazeAllocation()
    {
        var row = GazeRow(22); row.GeometryStatus = EyeGeometryDecodeStatus.Valid;
        var oldRow = Copy<LegacyGazeDataSaver.PendingRow>(row);
        var old = new StringBuilder(8192); var current = new StringBuilder(8192);
        using (var sink = new CountingStream())
        using (var writer = new StreamWriter(sink, new UTF8Encoding(false), 65536) { AutoFlush = true })
        {
            var line = new CsvLineBuffer(writer, 8192);
            AllocationPair("gaze", () => { GazeDataSaver.FormatRow(current, row); line.WriteLine(current); },
                () => { LegacyGazeDataSaver.FormatRow(old, oldRow); writer.WriteLine(old.ToString()); }, sink);
        }
    }
    private static void HandAllocation()
    {
        var row = HandRow(22); var old = new StringBuilder(8192); var current = new StringBuilder(8192);
        using (var sink = new CountingStream())
        using (var writer = new StreamWriter(sink, new UTF8Encoding(false), 65536) { AutoFlush = true })
        {
            var line = new CsvLineBuffer(writer, 8192);
            AllocationPair("hand", () => { HandRigidPoseCsvWriter.FormatCsvLine(current, 7, row); line.WriteLine(current); },
                () => { LegacyHandRigidPoseCsvWriter.FormatCsvLine(old, 7, row); writer.WriteLine(old.ToString()); }, sink);
        }
    }
    private static void NetworkAllocation()
    {
        var go = new GameObject("Network CSV allocations");
        try
        {
            var old = go.AddComponent<LegacyNetworkPerformanceMonitor>(); var current = go.AddComponent<NetworkPerformanceMonitor>();
            var row = NetworkRow(22); var oldRow = Copy<LegacyNetworkPerformanceMonitor.PerformanceData>(row);
            using (var sink = new CountingStream())
            using (var writer = new StreamWriter(sink, new UTF8Encoding(false), 65536) { AutoFlush = true })
            {
                var line = new CsvLineBuffer(writer, 8192);
                AllocationPair("network", () => { current.FormatRecordingLine(row); line.WriteLine(current._recordingSb); },
                    () => writer.WriteLine(old.FormatRecordingLine(oldRow)), sink);
            }
        }
        finally { Object.DestroyImmediate(go); }
    }
    private static void DateAllocationDiagnostic()
    {
        CultureInfo.CurrentCulture = Invariant;
        var builder = new StringBuilder(1024);
        var date = new DateTime(2026, 9, 19, 16, 47, 47, 509);
        const int count = 256;
        foreach (string format in new[] { "yyyy-MM-dd", "HH:mm:ss.fff", "yyyy-MM-dd HH:mm:ss.fff" })
        {
            for (int i = 0; i < count; i++) { builder.Clear(); CsvFormatting.Append(builder, date, format, Invariant); }
            Measure("date_only_" + format, count, () => { for (int i = 0; i < count; i++) { builder.Clear(); CsvFormatting.Append(builder, date, format, Invariant); } });
        }
        for (int i = 0; i < count; i++) { builder.Clear(); CsvFormatting.Append(builder, 1789807667595.080, "F9", Invariant); }
        Measure("double_F9_only", count, () => { for (int i = 0; i < count; i++) { builder.Clear(); CsvFormatting.Append(builder, 1789807667595.080, "F9", Invariant); } });
    }

    private static void GazeDrain()
    {
        var go = new GameObject("Gaze drain");
        var saver = go.AddComponent<GazeDataSaver>();
        string path = PathFor("gaze-drain");
        try
        {
            saver.StartSaveThread(path);
            const int count = 2000;
            var accepted = new List<GazeDataSaver.PendingRow>();
            // Production pending-row queue receives deterministic snapshots, so
            // every complete line can be compared with the independent baseline.
            lock (saver.m_QueueLock)
            {
                for (int i = 0; i < count; i++) { var row = GazeRow(i); row.Index = i; saver.m_Session.Rows.Enqueue(row); saver.m_Session.Accepted++; accepted.Add(row); }
                saver.m_Session.Available.Set();
            }
            saver.StopSaveThread(); saver.StopSaveThread();
            Equal((long)count, saver.AcceptedRowCount, "gaze accepted"); Equal((long)count, saver.WrittenRowCount, "gaze written"); Equal((long)count, saver.FlushedRowCount, "gaze flushed");
            Check(saver.LastRecordingError == null, "gaze no failure");
            string[] lines = File.ReadAllLines(path); Equal(count + 1, lines.Length, "gaze disk rows");
            var expected = new StringBuilder(8192);
            for (int i = 0; i < count; i++) { LegacyGazeDataSaver.FormatRow(expected, Copy<LegacyGazeDataSaver.PendingRow>(accepted[i])); Equal(expected.ToString() + ",", lines[i + 1], "gaze drained row " + i); rowComparisons++; }
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            saver.StartSaveThread(PathFor("gaze-empty-restart")); saver.StopSaveThread();
            Equal(1, File.ReadAllLines(PathFor("gaze-empty-restart")).Length, "gaze restart empty");
        }
        finally { if (saver != null) saver.StopSaveThread(); Object.DestroyImmediate(go); }
    }
    private static void HandDrain()
    {
        string path = PathFor("hand-drain"); const int count = 2000;
        using (var writer = new HandRigidPoseCsvWriter())
        {
            Check(writer.StartRecording(path, 314159, 4096), "hand start");
            for (int i = 0; i < count; i++) Check(writer.TryEnqueue(7, HandRow(i)), "hand admission " + i);
            writer.ReportQuestStatus(7, new HandRigidPoseStatusMessage { SessionId = 314159, Kind = HandRigidPoseStatusKind.StoppedByManager, LeftSamplesSent = count, LeftApiAttempts = count, LeftRowCandidates = count, Recording = false });
            var result = writer.StopRecording();
            Equal((long)count, result.Enqueued, "hand accepted"); Equal((long)count, result.Written, "hand written"); Equal(0L, result.QueueDropped, "hand drop"); Check(result.Complete, "hand complete");
            string[] lines = File.ReadAllLines(path); Equal(count + 1, lines.Length, "hand file rows");
            var expected = new StringBuilder(8192);
            for (int i = 0; i < count; i++) { var row = HandRow(i); row.QueueDroppedBeforeRow = 0; LegacyHandRigidPoseCsvWriter.FormatCsvLine(expected, 7, row); Equal(expected.ToString(), lines[i + 1], "hand drained row " + i); rowComparisons++; }
            Check(!writer.TryEnqueue(7, HandRow(1)), "hand rejects after stop");
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        }
    }
    private static void NetworkDrain()
    {
        var go = new GameObject("Network drain"); var recorder = go.AddComponent<NetworkPerformanceMonitor>();
        var legacy = go.AddComponent<LegacyNetworkPerformanceMonitor>(); const int count = 2000;
        try
        {
            string path = PathFor("network-drain"); Check(recorder.StartRecording(path), "network start");
            for (int i = 0; i < count; i++) recorder.WriteToRecordingFile(NetworkRow(i));
            recorder.StopRecording(); Equal(0, recorder._recordingQueue.Count, "network queue empty");
            string[] lines = File.ReadAllLines(path); Equal(count + 1, lines.Length, "network rows");
            for (int i = 0; i < count; i++) { Equal(legacy.FormatRecordingLine(Copy<LegacyNetworkPerformanceMonitor.PerformanceData>(NetworkRow(i))), lines[i + 1], "network drained row " + i); rowComparisons++; }
            recorder.WriteToRecordingFile(NetworkRow(42)); Equal(0, recorder._recordingQueue.Count, "network rejects after stop");
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            Check(recorder.StartRecording(PathFor("network-restart")), "network restart");
            recorder.WriteToRecordingFile(NetworkRow(43)); recorder.StopRecording();
            Equal(2, File.ReadAllLines(PathFor("network-restart")).Length, "network restart exactly one row");
            Check(File.ReadAllLines(PathFor("network-restart"))[1].StartsWith("1,"), "new network sequence starts at one");
        }
        finally { recorder.StopRecordingInternal(); Object.DestroyImmediate(go); }
    }
    private static void NetworkSlowStop()
    {
        var go = new GameObject("Slow network sink"); var recorder = go.AddComponent<NetworkPerformanceMonitor>();
        var sink = new BlockingStream(); Thread stopper = null;
        try
        {
            var trackedWriter = new TrackingStreamWriter(sink) { AutoFlush = true };
            recorder._recordingWriter = trackedWriter;
            recorder._recordingFilePath = "synthetic-blocking-sink";
            recorder._isRecording = true; recorder.StartRecordingThread();
            const int count = 80;
            for (int i = 0; i < count; i++) recorder.WriteToRecordingFile(NetworkRow(i));
            Check(sink.WriteEntered.WaitOne(3000), "writer reached blocked sink");
            stopper = new Thread(recorder.StopRecordingInternal); stopper.Start();
            var timeout = Stopwatch.StartNew();
            while (recorder._isRecording && timeout.ElapsedMilliseconds < 3000) Thread.Yield();
            Check(!recorder._isRecording, "stop closes admission before waiting");
            // Old Join(1000) disposes a still-active writer; hold >1000 ms to
            // prove the revised ownership rule instead of just a fast-path stop.
            Check(!stopper.Join(1200), "stop must remain pending while the sink is blocked");
            // Checking Join alone is insufficient: a broken Stop can leave Join
            // after its timeout and then block in Flush. Observe virtual entry
            // before base Flush/Dispose to prove the stopper has reached neither.
            Equal(0, Volatile.Read(ref trackedWriter.ExplicitFlushCalls), "stop has not entered Flush before worker completion");
            Equal(0, Volatile.Read(ref trackedWriter.DisposeCalls), "stop has not entered Dispose before worker completion");
            Check(!sink.Disposed, "worker still owns sink while blocked");
            int queued;
            lock (recorder._queueLock) queued = recorder._recordingQueue.Count;
            var producers = new Thread[4];
            for (int t = 0; t < producers.Length; t++) { producers[t] = new Thread(() => { for (int i = 0; i < 200; i++) recorder.WriteToRecordingFile(NetworkRow(i)); }); producers[t].Start(); }
            foreach (var producer in producers) producer.Join();
            lock (recorder._queueLock) Equal(queued, recorder._recordingQueue.Count, "concurrent calls after close do not enqueue");
            sink.Release.Set(); Check(stopper.Join(5000), "stop finishes once sink recovers");
            Check(sink.Disposed, "sink closes only after drain"); Equal(0, recorder._recordingQueue.Count, "blocked queue drained");
            string recorded = Encoding.UTF8.GetString(sink.Bytes.ToArray());
            Equal(count, recorded.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries).Length, "all pre-stop rows written");
        }
        finally
        {
            sink.Release.Set(); if (stopper != null) stopper.Join(5000);
            recorder.StopRecordingInternal(); Object.DestroyImmediate(go); sink.WriteEntered.Dispose(); sink.Release.Dispose();
        }
    }
    private static void NetworkWaitingAdmission()
    {
        var go = new GameObject("Network admission race"); var recorder = go.AddComponent<NetworkPerformanceMonitor>();
        Thread producer = null;
        try
        {
            // Deliberately omit the worker: only admission/stop ownership is
            // exercised, without disk or another queue consumer affecting it.
            recorder._recordingWriter = new StreamWriter(new MemoryStream(), new UTF8Encoding(false));
            recorder._isRecording = true;
            lock (recorder._queueLock)
            {
                producer = new Thread(() => recorder.WriteToRecordingFile(NetworkRow(22)));
                producer.Start();
                var watch = Stopwatch.StartNew();
                while ((producer.ThreadState & System.Threading.ThreadState.WaitSleepJoin) == 0 && watch.ElapsedMilliseconds < 3000) Thread.Yield();
                Check((producer.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0, "producer reached contended queue lock after outer check");
                recorder.StopRecordingInternal();
            }
            Check(producer.Join(3000), "waiting producer returns after stop");
            Equal(0, recorder._recordingQueue.Count, "inner admission check rejects a producer that passed the earlier check");
        }
        finally
        {
            if (producer != null) producer.Join(3000);
            recorder.StopRecordingInternal(); Object.DestroyImmediate(go);
        }
    }

    private sealed class CountingStream : Stream
    {
        public long ByteCount, FlushCount;
        public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => true;
        public override long Length => ByteCount;
        public override long Position { get => ByteCount; set => throw new NotSupportedException(); }
        public override void Flush() { FlushCount++; }
        public override void Write(byte[] buffer, int offset, int count) { ByteCount += count; }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
    private sealed class TrackingStreamWriter : StreamWriter
    {
        public int ExplicitFlushCalls, DisposeCalls;
        public TrackingStreamWriter(Stream stream) : base(stream, new UTF8Encoding(false), 128) { }
        public override void Flush() { Interlocked.Increment(ref ExplicitFlushCalls); base.Flush(); }
        protected override void Dispose(bool disposing) { Interlocked.Increment(ref DisposeCalls); base.Dispose(disposing); }
    }
    private sealed class BlockingStream : Stream
    {
        public readonly ManualResetEvent WriteEntered = new ManualResetEvent(false);
        public readonly ManualResetEvent Release = new ManualResetEvent(false);
        public readonly MemoryStream Bytes = new MemoryStream();
        public volatile bool Disposed;
        public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => true;
        public override long Length => Bytes.Length;
        public override long Position { get => Bytes.Position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override void Write(byte[] buffer, int offset, int count) { WriteEntered.Set(); Release.WaitOne(); Check(!Disposed, "write after dispose"); Bytes.Write(buffer, offset, count); }
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
