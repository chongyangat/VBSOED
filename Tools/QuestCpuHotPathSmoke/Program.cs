using System.Diagnostics;
using GameMain;
using UnityEngine;
using Data = GameMain.NetworkPerformanceMonitor.PerformanceData;
using Stats = (float Min, float Max, float Median, float P95, float P99);

internal static class Program
{
    private static int checks;
    private static object allocationSink;
    private static float resultSink;

    private static void Main()
    {
        WindowsMatchFullSort();
        IndependentLinks();
        ConcurrentWindowReads();
        MarkerFrames();
        AllocationAndTiming();
        Console.WriteLine($"PASS: {checks} checks; scope=.NET host, no Quest/Unity/native SDK measurements");
    }

    private static void Check(bool condition, string detail)
    {
        checks++;
        if (!condition) throw new InvalidOperationException(detail);
    }

    private static Stats FullSort(IEnumerable<Data> history, bool arrival)
    {
        var values = history.Select(d => arrival ? d.frameArrivalDelay : d.latency)
            .Where(value => arrival ? value >= 0f : value > 0f).ToList();
        values.Sort();
        if (values.Count == 0) return (-1f, -1f, -1f, -1f, -1f);
        int count = values.Count;
        float median = count % 2 == 0
            ? (values[count / 2 - 1] + values[count / 2]) / 2
            : values[count / 2];
        float Percentile(int p)
        {
            float index = (count - 1) * p / 100f;
            int lower = (int)Math.Floor(index), upper = (int)Math.Ceiling(index);
            if (lower == upper) return values[lower];
            float fraction = index - lower;
            return values[lower] * (1 - fraction) + values[upper] * fraction;
        }
        return (values[0], values[count - 1], median, Percentile(95), Percentile(99));
    }

    private static void Equal(Stats expected, Stats actual, string detail)
    {
        // Single.Equals also preserves the old NaN outcomes for infinity math.
        Check(expected.Equals(actual), $"{detail}: expected {expected}, actual {actual}");
    }

    private static void WindowsMatchFullSort()
    {
        float[] edge = { -1f, -99f, 0f, -0f, float.NaN, float.NegativeInfinity,
            float.PositiveInfinity, float.Epsilon, 1f, 1f, 50f, float.MaxValue };
        foreach (int capacity in new[] { 1, 2, 3, 16, 31, 1000 })
        {
            var monitor = new NetworkPerformanceMonitor(capacity);
            var reference = new List<Data>();
            var random = new Random(170 + capacity);
            Equal(FullSort(reference, false), monitor.Stats(false), "empty latency");
            Equal(FullSort(reference, true), monitor.Stats(true), "empty arrival");
            for (int i = 0; i < 7000; i++)
            {
                if (i % 1601 == 1600)
                {
                    monitor.Reset();
                    reference.Clear();
                    monitor.Replace(new Data { latency = 999f, frameArrivalDelay = 999f });
                    Check(monitor.GetHistoryCount() == 0, "replace after reset must not resurrect data");
                }
                Data item = new Data
                {
                    latency = i % 3 == 0 ? edge[i % edge.Length] : random.Next(-5, 70) / 4f,
                    frameArrivalDelay = i % 4 == 0 ? edge[(i / 4) % edge.Length] : random.Next(-5, 70) / 7f,
                    sequenceNumber = (uint)i,
                    sentTimestamp = 1000000UL + (uint)i,
                    sampleTimestamp = "original capture time"
                };
                monitor.Add(item);
                if (reference.Count == capacity) reference.RemoveAt(0);
                reference.Add(item);
                Equal(FullSort(reference, false), monitor.Stats(false), "latency window");
                Equal(FullSort(reference, true), monitor.Stats(true), "arrival window");

                // Normal packet path replaces only summaries; exercise numeric
                // replacement too so a later caller cannot silently stale the cache.
                item.latencyMedian = 123f;
                if (i % 19 == 0) item.frameArrivalDelay = edge[(i / 19) % edge.Length];
                if (i % 23 == 0) item.latency = edge[(i / 23 + 2) % edge.Length];
                monitor.Replace(item);
                reference[reference.Count - 1] = item;
                Equal(FullSort(reference, false), monitor.Stats(false), "replaced latency window");
                Equal(FullSort(reference, true), monitor.Stats(true), "replaced arrival window");
                if (i % 41 == 0)
                {
                    var actual = monitor.GetAllHistoryData();
                    Check(actual.Count == reference.Count, "ring count must preserve every sample in window");
                    for (int j = 0; j < actual.Count; j++)
                    {
                        Check(actual[j].sequenceNumber == reference[j].sequenceNumber &&
                            actual[j].sentTimestamp == reference[j].sentTimestamp &&
                            actual[j].sampleTimestamp == reference[j].sampleTimestamp,
                            "ring sequence/timestamps/order changed");
                    }
                }
            }
        }
    }

    private static void IndependentLinks()
    {
        var monitor = new NetworkPerformanceMonitor(3);
        monitor.Add(new Data { latency = 5f, frameArrivalDelay = 0f }, "MoCap→VR");
        monitor.Add(new Data { latency = 99f, frameArrivalDelay = 12f }, "Eyes");
        Equal((5, 5, 5, 5, 5), monitor.Stats(false, "MoCap→VR"), "separate latency windows");
        Equal((12, 12, 12, 12, 12), monitor.Stats(true, "Eyes"), "separate arrival windows");
        monitor.Reset("MoCap→VR");
        Equal((12, 12, 12, 12, 12), monitor.Stats(true, "Eyes"), "reset only selected link");
    }

    private static void ConcurrentWindowReads()
    {
        var monitor = new NetworkPerformanceMonitor(37);
        monitor.Add(default);
        var producer = Task.Run(() =>
        {
            for (int i = 0; i < 10000; i++)
            {
                if (i % 211 == 0) monitor.Reset();
                monitor.Add(new Data { latency = i % 111, frameArrivalDelay = i % 83 });
            }
        });
        for (int i = 0; i < 2000; i++)
            monitor.CheckAtomic((history, latency, arrival) =>
            {
                Equal(FullSort(history, false), latency, "concurrent latency view");
                Equal(FullSort(history, true), arrival, "concurrent arrival view");
            });
        producer.GetAwaiter().GetResult();
    }

    private static void MarkerFrames()
    {
        var client = new StreamingSlice();
        var random = new Random(38);
        int peak = 0;
        List<NokovMarkerState> retained = null;
        List<NokovMarkerState> retainedUnlabeled = null;
        int retainedFrame = -1;
        for (int frame = 0; frame < 2000; frame++)
        {
            var expected = new Dictionary<int, NokovMarkerState>();
            client.BeginFrame();
            int count = frame % 127 == 0 ? 0 : random.Next(0, 80);
            for (int i = 0; i < count; i++)
            {
                int id = frame * 1000 + i / 2; // duplicates and constantly changing IDs
                var state = client.Rent(id);
                if (!expected.ContainsKey(id))
                    Check(state.Position.Equals(default(Vector3)) && state.Size == 0f && !state.Labeled && state.Id == 0,
                        "rented entry must start with new-object defaults");
                state.Position = new Vector3(frame, id, i);
                state.Size = frame;
                state.Labeled = true;
                state.Id = id;
                expected[id] = new NokovMarkerState { Position = state.Position, Size = state.Size, Labeled = true, Id = id };
                Check(ReferenceEquals(client.Rent(id), state), "duplicate ID must use one state/pool slot");
                var unlabeled = client.Rent(id, true);
                Check(!ReferenceEquals(state, unlabeled), "labeled/unlabeled pools must be independent");
                Check(!unlabeled.Labeled, "unlabeled state cannot inherit labeled flag");
                unlabeled.Position = new Vector3(frame, id, -i);
                unlabeled.Size = frame;
                unlabeled.Id = id;
            }
            peak = Math.Max(peak, expected.Count);
            Check(client.PeakCount == peak && client.ActiveCount == expected.Count,
                "pool must be bounded by frame peak; no stale ID may remain active");
            var copied = client.GetLatestMarkerStates();
            Check(copied.Count == expected.Count, "snapshot has exactly current frame IDs");
            foreach (var state in copied)
            {
                var wanted = expected[state.Id];
                Check(state.Position.Equals(wanted.Position) && state.Size == wanted.Size && state.Labeled == wanted.Labeled,
                    "snapshot values differ from the allocating baseline");
            }
            if (retained != null)
                foreach (var state in retained)
                    Check(state.Size == retainedFrame && state.Position.x == retainedFrame,
                        "older snapshot changed after pool reuse");
            var copiedUnlabeled = client.GetLatestUnlabeledMarkerStates();
            Check(copiedUnlabeled.Count == expected.Count, "unlabeled snapshot has current IDs only");
            foreach (var state in copiedUnlabeled)
            {
                var wanted = expected[state.Id];
                Check(state.Position.x == wanted.Position.x && state.Position.y == wanted.Position.y &&
                    state.Position.z == -wanted.Position.z && state.Size == wanted.Size && !state.Labeled,
                    "unlabeled snapshot values differ from baseline");
            }
            if (retainedUnlabeled != null)
                foreach (var state in retainedUnlabeled)
                    Check(state.Size == retainedFrame && state.Position.x == retainedFrame,
                        "older unlabeled snapshot changed after pool reuse");
            retained = copied;
            retainedUnlabeled = copiedUnlabeled;
            retainedFrame = frame;
        }
        client.BeginFrame();
        Check(client.GetLatestMarkerStates().Count == 0 && client.GetLatestUnlabeledMarkerStates().Count == 0,
            "empty frame removes all prior labeled and unlabeled markers");
    }

    private static void AllocationAndTiming()
    {
        var monitor = new NetworkPerformanceMonitor(1000);
        var client = new StreamingSlice();
        for (int i = 0; i < 12000; i++)
        {
            monitor.Add(new Data { latency = i % 811, frameArrivalDelay = i % 757 });
            _ = monitor.Stats(true);
            client.BeginFrame();
            for (int j = 0; j < 128; j++) client.Rent(j);
        }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++)
        {
            monitor.Add(new Data { latency = i % 811, frameArrivalDelay = i % 757 });
            resultSink = monitor.Stats(true).Item3 + monitor.Stats(false).Item3;
            client.BeginFrame();
            for (int j = 0; j < 128; j++) client.Rent(j);
        }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(bytes == 0, $"warmed host hot paths allocated {bytes} bytes");
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) allocationSink = new NokovMarkerState();
        long positiveBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(positiveBytes > 0, "allocation counter positive control");

        const int iterations = 20000;
        var stopwatch = Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++)
        {
            monitor.Add(new Data { latency = i % 811, frameArrivalDelay = i % 757 });
            resultSink = monitor.Stats(true).Item3;
        }
        stopwatch.Stop();
        double optimizedMs = stopwatch.Elapsed.TotalMilliseconds;
        // Independent old algorithm, reusing the list as production previously did.
        var ring = new float[1000];
        var list = new List<float>(1000);
        stopwatch.Restart();
        for (int i = 0; i < iterations; i++)
        {
            ring[i % ring.Length] = i % 757;
            list.Clear();
            foreach (float value in ring) if (value >= 0f) list.Add(value);
            list.Sort();
            resultSink = list[500];
        }
        stopwatch.Stop();
        Console.WriteLine($"Host warm allocations: {bytes} bytes / 10000 ring+stats updates and 1280000 marker rentals; positive control={positiveBytes} bytes.");
        Console.WriteLine($"Host 1000-row microbenchmark, {iterations} updates: sorted-window={optimizedMs:F2}ms, prior rescan+sort={stopwatch.Elapsed.TotalMilliseconds:F2}ms. Not a Quest timing claim.");
        GC.KeepAlive(allocationSink);
        GC.KeepAlive(resultSink);
    }
}
