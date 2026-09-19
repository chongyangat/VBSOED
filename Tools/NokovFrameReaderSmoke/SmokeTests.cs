using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using CSNokovSDK;
using Nokov.SDK;
using Unity.Profiling;

// These tests compile the production reader and Client.cs into the same isolated
// Unity assembly. Fixtures use the original SDK structs, never a duplicate ABI.
internal static class NokovFrameReaderSmoke
{
    private static readonly List<string> Results = new List<string>();
    private static readonly List<string> Measurements = new List<string>();
    private static long checksum;
    private static int passed, failed;
    private static Func<long> allocatedBytes;

    public static int Run(string output)
    {
        Directory.CreateDirectory(output);
        var counter = typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread", BindingFlags.Public | BindingFlags.Static);
        if (counter != null) allocatedBytes = (Func<long>)Delegate.CreateDelegate(typeof(Func<long>), counter);
        WriteLayout(Path.Combine(output, "sdk-layout-unity-mono.csv"));
        RunTest("EmptyFrameMatchesLegacy", EmptyFrameMatchesLegacy);
        RunTest("PopulatedFramesMatchLegacy", PopulatedFramesMatchLegacy);
        RunTest("BoundaryCountsMatchLegacy", BoundaryCountsMatchLegacy);
        RunTest("GrowthShrinkAndRefillReuseCapacity", GrowthShrinkAndRefillReuseCapacity);
        RunTest("DecodedDataSurvivesNativeRelease", DecodedDataSurvivesNativeRelease);
        RunTest("InvalidCountsAndPointersRejectThenRecover", InvalidCountsAndPointersRejectThenRecover);
        RunTest("StableReaderAllocationAndLegacyPositiveControl", StableReaderAllocationAndLegacyPositiveControl);
        RunTest("EventArgsLazyReuseAndPointerInvalidation", EventArgsLazyReuseAndPointerInvalidation);
        RunTest("CallbackSubscribersShareOneFrame", CallbackSubscribersShareOneFrame);
        RunTest("ConcurrentCallbacksHaveIndependentContexts", ConcurrentCallbacksHaveIndependentContexts);
        RunTest("ReentrantCallbackPreservesOuterContext", ReentrantCallbackPreservesOuterContext);
        RunTest("ThrowingSubscriberReleasesContext", ThrowingSubscriberReleasesContext);
        RunTest("StableCallbackAllocation", StableCallbackAllocation);
        File.WriteAllLines(Path.Combine(output, "test-results.csv"), new[] { "test,status,detail" }.Concat(Results), new UTF8Encoding(true));
        string mono = "unavailable";
        var mt = Type.GetType("Mono.Runtime");
        if (mt != null)
        {
            var display = mt.GetMethod("GetDisplayName", BindingFlags.NonPublic | BindingFlags.Static);
            mono = display == null ? "Mono.Runtime present" : (string)display.Invoke(null, null);
        }
        string json = "{\n  \"passed\": " + passed + ",\n  \"failed\": " + failed + ",\n  \"runtime\": " + Json(mono) + ",\n  \"environment_version\": " + Json(Environment.Version.ToString()) + ",\n  \"pointer_size\": " + IntPtr.Size + ",\n  \"sdk_frame_native_bytes\": " + Marshal.SizeOf(typeof(sFrameOfMocapData)) + ",\n  \"clr_allocation_api_present\": " + (allocatedBytes != null ? "true" : "false") + ",\n  \"measurement_api\": \"Unity ProfilerRecorder GC.Alloc, CollectOnlyOnCurrentThread; CLR counter is diagnostic only and must pass the positive control before interpretation.\",\n  \"measurements\": [" + string.Join(",", Measurements) + "],\n  \"checksum\": " + checksum + ",\n  \"boundary\": \"Synthetic native memory and real SDK structs under Unity Mono; no native SDK client, network, headset, or live motion-capture acquisition.\"\n}\n";
        File.WriteAllText(Path.Combine(output, "summary.json"), json, new UTF8Encoding(false));
        return failed == 0 ? 0 : 1;
    }

    private static void RunTest(string name, Action test)
    {
        try { test(); passed++; Results.Add(Csv(name) + ",PASS,\"\""); }
        catch (Exception e) { failed++; Results.Add(Csv(name) + ",FAIL," + Csv(e.ToString())); }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Equal<T>(T expected, T actual, string label)
    { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception(label + ": expected " + expected + ", got " + actual); }
    private static void Float(float expected, float actual, string label)
    { Equal(BitConverter.ToInt32(BitConverter.GetBytes(expected), 0), BitConverter.ToInt32(BitConverter.GetBytes(actual), 0), label + " (float bits)"); }
    private static void Reject(Action action, string label, Type expected = null)
    {
        try { action(); }
        catch (Exception e)
        {
            Check(expected == null ? e is ArgumentException || e is InvalidOperationException : expected.IsInstanceOfType(e), label + " wrong exception: " + e);
            return;
        }
        throw new Exception(label + " did not reject invalid input");
    }

    private static void EmptyFrameMatchesLegacy()
    { using (var f = new NativeFixture(0, 0, 0, 0, 0, 11)) Compare(LegacySnapshot.Read(f.Pointer), new NokovFrameReader().Read(f.Pointer)); }
    private static void PopulatedFramesMatchLegacy()
    {
        foreach (int seed in new[] { 1, 17, 4096 })
            using (var f = new NativeFixture(3, 2, 4, 7, 5, seed)) Compare(LegacySnapshot.Read(f.Pointer), new NokovFrameReader().Read(f.Pointer));
    }
    private static void BoundaryCountsMatchLegacy()
    {
        using (var f = new NativeFixture(1000, 100, 1, 1000, 1000, 31)) Compare(LegacySnapshot.Read(f.Pointer), new NokovFrameReader().Read(f.Pointer));
        using (var f = new NativeFixture(1, 1, 200, 1, 1, 37)) Compare(LegacySnapshot.Read(f.Pointer), new NokovFrameReader().Read(f.Pointer));
    }
    private static void GrowthShrinkAndRefillReuseCapacity()
    {
        var reader = new NokovFrameReader();
        using (var large = new NativeFixture(9, 3, 7, 31, 13, 41))
        using (var small = new NativeFixture(1, 1, 1, 2, 1, 43))
        using (var empty = new NativeFixture(0, 0, 0, 0, 0, 47))
        {
            Compare(LegacySnapshot.Read(small.Pointer), reader.Read(small.Pointer));
            var result = reader.Read(large.Pointer);
            var bodies = result.RigidBodies; var skeletons = result.Skeletons; var bones = result.Skeletons[0].RigidBodies;
            var labels = result.LabeledMarkers; var others = result.OtherMarkers;
            Compare(LegacySnapshot.Read(large.Pointer), result);
            Check(ReferenceEquals(result, reader.Read(small.Pointer)), "One reader reuses its view");
            Compare(LegacySnapshot.Read(small.Pointer), result);
            Compare(LegacySnapshot.Read(empty.Pointer), reader.Read(empty.Pointer));
            Compare(LegacySnapshot.Read(large.Pointer), reader.Read(large.Pointer));
            Check(ReferenceEquals(bodies, result.RigidBodies), "Rigid-body capacity was unnecessarily replaced");
            Check(ReferenceEquals(skeletons, result.Skeletons), "Skeleton capacity was unnecessarily replaced");
            Check(ReferenceEquals(bones, result.Skeletons[0].RigidBodies), "Bone capacity was unnecessarily replaced");
            Check(ReferenceEquals(labels, result.LabeledMarkers), "Labeled capacity was unnecessarily replaced");
            Check(ReferenceEquals(others, result.OtherMarkers), "Unlabeled capacity was unnecessarily replaced");
        }
    }
    private static void DecodedDataSurvivesNativeRelease()
    {
        LegacySnapshot expected; NokovFrameData actual;
        using (var f = new NativeFixture(3, 2, 4, 5, 6, 53))
        { expected = LegacySnapshot.Read(f.Pointer); actual = new NokovFrameReader().Read(f.Pointer); }
        // No native pointer is dereferenced after disposal: the oracle captured
        // old decoder's pointee values beforehand, independently of the reader.
        Compare(expected, actual);
    }
    private static void InvalidCountsAndPointersRejectThenRecover()
    {
        var reader = new NokovFrameReader();
        Reject(() => reader.Read(IntPtr.Zero), "null frame");
        using (var f = new NativeFixture(1, 1, 2, 1, 1, 59))
        {
            foreach (var item in new[] { Tuple.Create("MarkerSetCount", 200), Tuple.Create("AnalogdataCount", 32), Tuple.Create("RigidBodyCount", 1000), Tuple.Create("SkeletonCount", 100), Tuple.Create("LabeledMarkerCount", 1000), Tuple.Create("OtherMarkerCount", 1000) })
            {
                int offset = Offset(typeof(sFrameOfMocapData), item.Item1); int original = Marshal.ReadInt32(f.Pointer, offset);
                foreach (int bad in new[] { -1, item.Item2 + 1, int.MaxValue })
                { Marshal.WriteInt32(f.Pointer, offset, bad); Reject(() => reader.Read(f.Pointer), item.Item1 + "=" + bad); }
                Marshal.WriteInt32(f.Pointer, offset, original);
            }
            int otherOffset = Offset(typeof(sFrameOfMocapData), "OtherMarkers"); var other = Marshal.ReadIntPtr(f.Pointer, otherOffset);
            Marshal.WriteIntPtr(f.Pointer, otherOffset, IntPtr.Zero); Reject(() => reader.Read(f.Pointer), "unlabeled count with null pointer"); Marshal.WriteIntPtr(f.Pointer, otherOffset, other);
            IntPtr skeleton = IntPtr.Add(f.Pointer, Offset(typeof(sFrameOfMocapData), "Skeletons"));
            int countOffset = Offset(typeof(sSkeletonData), "RigidBodyCount");
            foreach (int bad in new[] { -1, 201, int.MaxValue })
            { Marshal.WriteInt32(skeleton, countOffset, bad); Reject(() => reader.Read(f.Pointer), "bone count=" + bad); }
            Marshal.WriteInt32(skeleton, countOffset, 2);
            int ptrOffset = Offset(typeof(sSkeletonData), "RigidBodies"); var bones = Marshal.ReadIntPtr(skeleton, ptrOffset);
            Marshal.WriteIntPtr(skeleton, ptrOffset, IntPtr.Zero); Reject(() => reader.Read(f.Pointer), "bone count with null pointer"); Marshal.WriteIntPtr(skeleton, ptrOffset, bones);
            Compare(LegacySnapshot.Read(f.Pointer), reader.Read(f.Pointer));
        }
    }
    private static void StableReaderAllocationAndLegacyPositiveControl()
    {
        using (var f = new NativeFixture(3, 2, 4, 25, 10, 61))
        {
            var reader = new NokovFrameReader(); for (int i = 0; i < 128; i++) checksum += reader.Read(f.Pointer).FrameNumber;
            const int iterations = 4096;
            var readerMeasurement = RecordAllocations("reader_stable", iterations, () => { for (int i = 0; i < iterations; i++) checksum += reader.Read(f.Pointer).FrameNumber; });
            Equal(0L, readerMeasurement, "Warmed reader GC.Alloc events");
            for (int i = 0; i < 4; i++) checksum += ((sFrameOfMocapData)Marshal.PtrToStructure(f.Pointer, typeof(sFrameOfMocapData))).FrameNumber;
            const int legacyIterations = 128;
            long legacyCount = RecordAllocations("legacy_full_marshal_positive_control", legacyIterations, () => { for (int i = 0; i < legacyIterations; i++) checksum += ((sFrameOfMocapData)Marshal.PtrToStructure(f.Pointer, typeof(sFrameOfMocapData))).FrameNumber; });
            Check(legacyCount > 0, "Unity recorder failed the allocating legacy positive control");
        }
    }
    private static void EventArgsLazyReuseAndPointerInvalidation()
    {
        using (var first = new NativeFixture(2, 1, 2, 4, 3, 67))
        using (var second = new NativeFixture(1, 0, 0, 2, 0, 71))
        {
            var args = new NokovSDKClient.NativeFrameReceivedEventArgs { NativeFramePointer = first.Pointer, ClientHandle = new IntPtr(101) };
            var view = args.ApplicationFrame; var array = view.RigidBodies;
            Check(ReferenceEquals(view, args.ApplicationFrame), "Repeated consumers must share one decoded frame");
            var legacy = args.MarshaledFrame; Check(ReferenceEquals(legacy.RigidBodies, args.MarshaledFrame.RigidBodies), "Legacy lazy getter remains cached");
            Compare(LegacySnapshot.Read(first.Pointer), view);
            args.NativeFramePointer = second.Pointer;
            Compare(LegacySnapshot.Read(second.Pointer), args.ApplicationFrame);
            Check(ReferenceEquals(array, args.ApplicationFrame.RigidBodies), "New event data should reuse capacity");
            Equal(71, args.MarshaledFrame.FrameNumber, "Legacy cache invalidated by pointer replacement");
            args.NativeFramePointer = IntPtr.Zero;
            Reject(() => { var unused = args.ApplicationFrame; }, "ApplicationFrame outside callback", typeof(InvalidOperationException));
        }
    }
    private static void CallbackSubscribersShareOneFrame()
    {
        using (var f = new NativeFixture(2, 1, 2, 2, 2, 73))
        {
            NokovFrameData first = null; NokovSDKClient.NativeFrameReceivedEventArgs held = null; Exception failure = null; int deliveries = 0;
            EventHandler<NokovSDKClient.NativeFrameReceivedEventArgs> a = (sender, args) => { held = args; first = args.ApplicationFrame; deliveries++; };
            EventHandler<NokovSDKClient.NativeFrameReceivedEventArgs> b = (sender, args) =>
            { try { Check(ReferenceEquals(first, args.ApplicationFrame), "Two consumers did not share view"); Equal(new IntPtr(173), args.ClientHandle, "Callback userData handle"); Equal(f.Pointer, args.NativeFramePointer, "Callback native pointer"); deliveries++; } catch (Exception e) { failure = e; } };
            NokovSDKClient.NativeFrameReceived += a; NokovSDKClient.NativeFrameReceived += b;
            try { NokovSDKClient.FrameReceivedNativeThunk(f.Pointer, new IntPtr(173)); }
            finally { NokovSDKClient.NativeFrameReceived -= a; NokovSDKClient.NativeFrameReceived -= b; }
            if (failure != null) throw failure; Equal(2, deliveries, "Both subscribers ran");
            Equal(IntPtr.Zero, held.NativeFramePointer, "Callback return clears pointer"); Equal(IntPtr.Zero, held.ClientHandle, "Callback return clears handle");
            Reject(() => { var unused = held.ApplicationFrame; }, "Retained args must reject post-callback access", typeof(InvalidOperationException));
        }
    }
    private static void ConcurrentCallbacksHaveIndependentContexts()
    {
        using (var first = new NativeFixture(1, 1, 1, 1, 1, 79))
        using (var second = new NativeFixture(2, 1, 2, 2, 2, 83))
        using (var barrier = new Barrier(2))
        {
            var errors = new Exception[2]; var contexts = new NokovSDKClient.NativeFrameReceivedEventArgs[2]; var frames = new NokovFrameData[2];
            var pointers = new[] { first.Pointer, second.Pointer }; var expected = new[] { 79, 83 }; var handles = new[] { new IntPtr(179), new IntPtr(183) };
            Thread t0 = null, t1 = null;
            EventHandler<NokovSDKClient.NativeFrameReceivedEventArgs> handler = (sender, args) =>
            {
                int slot = Thread.CurrentThread.ManagedThreadId == t0.ManagedThreadId ? 0 : 1;
                try
                {
                    contexts[slot] = args; Check(barrier.SignalAndWait(10000), "Overlapping callback entry timeout");
                    Equal(pointers[slot], args.NativeFramePointer, "Thread-local native pointer"); Equal(handles[slot], args.ClientHandle, "Thread-local userData");
                    frames[slot] = args.ApplicationFrame; Equal(expected[slot], frames[slot].FrameNumber, "Thread-local frame value");
                    Check(barrier.SignalAndWait(10000), "Overlapping callback read timeout");
                    Equal(expected[slot], args.ApplicationFrame.FrameNumber, "Other thread must not overwrite view");
                }
                catch (Exception e) { errors[slot] = e; }
            };
            t0 = new Thread(() => NokovSDKClient.FrameReceivedNativeThunk(pointers[0], handles[0]));
            t1 = new Thread(() => NokovSDKClient.FrameReceivedNativeThunk(pointers[1], handles[1]));
            NokovSDKClient.NativeFrameReceived += handler;
            try { t0.Start(); t1.Start(); Check(t0.Join(15000) && t1.Join(15000), "Callback threads did not finish"); }
            finally { NokovSDKClient.NativeFrameReceived -= handler; }
            foreach (var error in errors) if (error != null) throw error;
            Check(contexts[0] != null && contexts[1] != null && !ReferenceEquals(contexts[0], contexts[1]), "Concurrent callbacks need distinct args");
            Check(!ReferenceEquals(frames[0], frames[1]) && !ReferenceEquals(frames[0].RigidBodies, frames[1].RigidBodies), "Concurrent callbacks need distinct reader storage");
        }
    }
    private static void ReentrantCallbackPreservesOuterContext()
    {
        using (var outer = new NativeFixture(2, 1, 2, 2, 2, 89))
        using (var inner = new NativeFixture(3, 1, 3, 3, 3, 97))
        {
            Exception failure = null; int count = 0; NokovSDKClient.NativeFrameReceivedEventArgs outerArgs = null;
            NokovFrameData outerView = null;
            EventHandler<NokovSDKClient.NativeFrameReceivedEventArgs> handler = (sender, args) =>
            {
                try
                {
                    count++;
                    if (args.ClientHandle == new IntPtr(189))
                    {
                        outerArgs = args; outerView = args.ApplicationFrame;
                        NokovSDKClient.FrameReceivedNativeThunk(inner.Pointer, new IntPtr(197));
                        Equal(outer.Pointer, args.NativeFramePointer, "Reentry preserves outer pointer"); Equal(new IntPtr(189), args.ClientHandle, "Reentry preserves outer handle");
                        Equal(89, outerView.FrameNumber, "Reentry preserves outer decoded view"); Check(ReferenceEquals(outerView, args.ApplicationFrame), "Outer lazy value remains identical");
                    }
                    else
                    {
                        Check(!ReferenceEquals(outerArgs, args), "Nested callback cannot share active args");
                        Equal(97, args.ApplicationFrame.FrameNumber, "Nested frame value");
                        Check(!ReferenceEquals(outerView.RigidBodies, args.ApplicationFrame.RigidBodies), "Nested callback cannot share outer buffers");
                    }
                }
                catch (Exception e) { failure = e; }
            };
            NokovSDKClient.NativeFrameReceived += handler;
            try { NokovSDKClient.FrameReceivedNativeThunk(outer.Pointer, new IntPtr(189)); }
            finally { NokovSDKClient.NativeFrameReceived -= handler; }
            if (failure != null) throw failure; Equal(2, count, "Both nesting levels ran");
        }
    }
    private static void ThrowingSubscriberReleasesContext()
    {
        using (var f = new NativeFixture(1, 0, 0, 1, 1, 101))
        {
            NokovSDKClient.NativeFrameReceivedEventArgs prior = null, next = null;
            EventHandler<NokovSDKClient.NativeFrameReceivedEventArgs> bad = (sender, args) => { prior = args; var value = args.ApplicationFrame; throw new InvalidOperationException("intentional smoke subscriber failure"); };
            NokovSDKClient.NativeFrameReceived += bad;
            try { NokovSDKClient.FrameReceivedNativeThunk(f.Pointer, new IntPtr(201)); }
            finally { NokovSDKClient.NativeFrameReceived -= bad; }
            Check(prior != null, "Throwing subscriber was not invoked"); Equal(IntPtr.Zero, prior.NativeFramePointer, "Exception path clears pointer");
            EventHandler<NokovSDKClient.NativeFrameReceivedEventArgs> good = (sender, args) => { next = args; checksum += args.ApplicationFrame.FrameNumber; };
            NokovSDKClient.NativeFrameReceived += good;
            try { NokovSDKClient.FrameReceivedNativeThunk(f.Pointer, new IntPtr(202)); }
            finally { NokovSDKClient.NativeFrameReceived -= good; }
            Check(next != null && ReferenceEquals(prior, next), "Exception path must return inactive context for reuse");
        }
    }
    private static void StableCallbackAllocation()
    {
        using (var f = new NativeFixture(3, 1, 3, 25, 10, 103))
        {
            int delivered = 0; var handle = new IntPtr(203);
            EventHandler<NokovSDKClient.NativeFrameReceivedEventArgs> handler = (sender, args) => { checksum += args.ApplicationFrame.FrameNumber; delivered++; };
            NokovSDKClient.NativeFrameReceived += handler;
            try
            {
                for (int i = 0; i < 128; i++) NokovSDKClient.FrameReceivedNativeThunk(f.Pointer, handle);
                const int count = 4096;
                long allocations = RecordAllocations("callback_with_one_reader_consumer_stable", count, () => { for (int i = 0; i < count; i++) NokovSDKClient.FrameReceivedNativeThunk(f.Pointer, handle); });
                Equal(128 + count, delivered, "Callback allocation run delivery count"); Equal(0L, allocations, "Warmed callback+reader GC.Alloc events");
            }
            finally { NokovSDKClient.NativeFrameReceived -= handler; }
        }
    }

    private sealed class LegacySnapshot
    {
        internal sFrameOfMocapData Frame;
        internal sRigidBodyData[][] Bones;
        internal float[] Other;
        internal static LegacySnapshot Read(IntPtr pointer)
        {
            var result = new LegacySnapshot { Frame = (sFrameOfMocapData)Marshal.PtrToStructure(pointer, typeof(sFrameOfMocapData)) };
            result.Bones = new sRigidBodyData[result.Frame.SkeletonCount][];
            for (int i = 0; i < result.Bones.Length; i++)
            {
                var skel = result.Frame.Skeletons[i]; result.Bones[i] = new sRigidBodyData[skel.RigidBodyCount];
                for (int j = 0; j < skel.RigidBodyCount; j++) result.Bones[i][j] = Marshal.PtrToStructure<sRigidBodyData>(IntPtr.Add(skel.RigidBodies, j * Marshal.SizeOf(typeof(sRigidBodyData))));
            }
            result.Other = new float[result.Frame.OtherMarkerCount * 3];
            if (result.Other.Length > 0) Marshal.Copy(result.Frame.OtherMarkers, result.Other, 0, result.Other.Length);
            return result;
        }
    }
    private static void Compare(LegacySnapshot old, NokovFrameData now)
    {
        Equal(old.Frame.FrameNumber, now.FrameNumber, "FrameNumber"); Equal(old.Frame.Timestamp, now.Timestamp, "Timestamp"); Float(old.Frame.FLatency, now.FLatency, "FLatency"); Equal(old.Frame.Params, now.Params, "Params");
        Equal(old.Frame.RigidBodyCount, now.RigidBodyCount, "RigidBodyCount");
        for (int i = 0; i < now.RigidBodyCount; i++) CompareBody(old.Frame.RigidBodies[i], now.RigidBodies[i]);
        Equal(old.Frame.SkeletonCount, now.SkeletonCount, "SkeletonCount");
        for (int i = 0; i < now.SkeletonCount; i++)
        {
            Equal(old.Frame.Skeletons[i].Id, now.Skeletons[i].Id, "Skeleton.Id"); Equal(old.Bones[i].Length, now.Skeletons[i].RigidBodyCount, "Skeleton.RigidBodyCount");
            for (int j = 0; j < old.Bones[i].Length; j++) CompareBody(old.Bones[i][j], now.Skeletons[i].RigidBodies[j]);
        }
        Equal(old.Frame.LabeledMarkerCount, now.LabeledMarkerCount, "LabeledMarkerCount");
        for (int i = 0; i < now.LabeledMarkerCount; i++)
        {
            var a = old.Frame.LabeledMarkers[i]; var b = now.LabeledMarkers[i]; Equal(a.Id, b.Id, "Marker.Id"); Float(a.X, b.X, "Marker.X"); Float(a.Y, b.Y, "Marker.Y"); Float(a.Z, b.Z, "Marker.Z"); Float(a.Size, b.Size, "Marker.Size"); Equal(a.Params, b.Params, "Marker.Params");
        }
        Equal(old.Frame.OtherMarkerCount, now.OtherMarkerCount, "OtherMarkerCount");
        for (int i = 0; i < old.Other.Length; i++) Float(old.Other[i], now.OtherMarkers[i], "OtherMarkers[" + i + "]");
    }
    private static void CompareBody(sRigidBodyData a, sRigidBodyData b)
    {
        Equal(a.Id, b.Id, "RigidBody.Id"); Float(a.X, b.X, "RigidBody.X"); Float(a.Y, b.Y, "RigidBody.Y"); Float(a.Z, b.Z, "RigidBody.Z");
        Float(a.QX, b.QX, "RigidBody.QX"); Float(a.QY, b.QY, "RigidBody.QY"); Float(a.QZ, b.QZ, "RigidBody.QZ"); Float(a.QW, b.QW, "RigidBody.QW");
        Equal(a.NMarkers, b.NMarkers, "RigidBody.NMarkers"); Float(a.MeanError, b.MeanError, "RigidBody.MeanError"); Equal(a.Params, b.Params, "RigidBody.Params");
        Equal(IntPtr.Zero, b.Markers, "Borrowed native marker pointer must not escape"); Equal(IntPtr.Zero, b.MarkerIDs, "Borrowed native IDs pointer must not escape"); Equal(IntPtr.Zero, b.MarkerSizes, "Borrowed native sizes pointer must not escape");
    }

    private sealed class NativeFixture : IDisposable
    {
        private readonly List<IntPtr> allocations = new List<IntPtr>();
        internal IntPtr Pointer { get; private set; }
        internal NativeFixture(int bodies, int skeletons, int bones, int labels, int others, int seed)
        {
            var markerPositions = Floats(new[] { 1f, 2f, 3f, 4f, 5f, 6f }); var markerIds = Allocate(8); Marshal.WriteInt32(markerIds, 0, 11); Marshal.WriteInt32(markerIds, 4, 12); var markerSizes = Floats(new[] { 0.5f, 0.75f });
            var frame = new sFrameOfMocapData
            {
                FrameNumber = seed, Timestamp = 0xFEDCBA9876540000UL + (ulong)seed, FLatency = -0.125f * seed, Params = unchecked((short)0x8103),
                MarkerSetCount = 0, MarkerSets = new sMarkerSetData[200], RigidBodyCount = bodies, RigidBodies = new sRigidBodyData[1000],
                SkeletonCount = skeletons, Skeletons = new sSkeletonData[100], LabeledMarkerCount = labels, LabeledMarkers = new sMarker[1000],
                OtherMarkerCount = others, AnalogdataCount = 0, Analogdata = new float[32], Timecode = 0x89ABCDEF, TimecodeSubframe = 17
            };
            for (int i = 0; i < frame.MarkerSets.Length; i++) frame.MarkerSets[i].Name = new char[256];
            for (int i = 0; i < bodies; i++) frame.RigidBodies[i] = Body(seed + i, markerPositions, markerIds, markerSizes);
            for (int i = 0; i < skeletons; i++)
            {
                var ptr = bones == 0 ? IntPtr.Zero : Allocate(bones * Marshal.SizeOf(typeof(sRigidBodyData)));
                for (int j = 0; j < bones; j++) Marshal.StructureToPtr(Body(seed + i * 256 + j, markerPositions, markerIds, markerSizes), IntPtr.Add(ptr, j * Marshal.SizeOf(typeof(sRigidBodyData))), false);
                frame.Skeletons[i] = new sSkeletonData { Id = seed + i, RigidBodyCount = bones, RigidBodies = ptr };
            }
            for (int i = 0; i < labels; i++) frame.LabeledMarkers[i] = new sMarker { Id = seed * 1024 + i, X = i == 0 ? Bits(0x7FC54321) : -i - 0.25f, Y = i + 0.5f, Z = i * 0.125f, Size = 0.01f * i, Params = unchecked((short)(0x8000 | (i & 31))) };
            var values = new float[others * 3]; for (int i = 0; i < values.Length; i++) values[i] = i % 2 == 0 ? i + 0.25f : -i - 0.5f;
            if (values.Length >= 6) { values[0] = BitConverter.ToSingle(BitConverter.GetBytes(unchecked((int)0x80000000)), 0); values[1] = float.PositiveInfinity; values[2] = float.NegativeInfinity; values[3] = BitConverter.ToSingle(BitConverter.GetBytes(unchecked((int)0x7FC12345)), 0); }
            frame.OtherMarkers = values.Length == 0 ? IntPtr.Zero : Floats(values);
            Pointer = Allocate(Marshal.SizeOf(typeof(sFrameOfMocapData))); Marshal.StructureToPtr(frame, Pointer, false);
        }
        private static sRigidBodyData Body(int n, IntPtr markers, IntPtr ids, IntPtr sizes)
        { return new sRigidBodyData { Id = n, X = n == 17 ? Bits(unchecked((int)0x80000000)) : -n - 0.25f, Y = n == 17 ? Bits(0x7FC12345) : n + 0.5f, Z = n * 0.125f, QX = n == 17 ? float.PositiveInfinity : -0.1f, QY = n == 17 ? float.NegativeInfinity : 0.2f, QZ = -0.3f, QW = 0.4f, NMarkers = 2, Markers = markers, MarkerIDs = ids, MarkerSizes = sizes, MeanError = n * 0.001f, Params = unchecked((short)0x8001) }; }
        private static float Bits(int value) { return BitConverter.ToSingle(BitConverter.GetBytes(value), 0); }
        private IntPtr Floats(float[] values) { var p = Allocate(values.Length * sizeof(float)); Marshal.Copy(values, 0, p, values.Length); return p; }
        private IntPtr Allocate(int bytes) { var p = Marshal.AllocHGlobal(bytes); allocations.Add(p); return p; }
        public void Dispose() { for (int i = allocations.Count - 1; i >= 0; i--) Marshal.FreeHGlobal(allocations[i]); allocations.Clear(); Pointer = IntPtr.Zero; }
    }
    private static int Offset(Type type, string field) { return Marshal.OffsetOf(type, field).ToInt32(); }
    private static void WriteLayout(string path)
    {
        var rows = new List<string> { "type,native_size,field,offset,field_type" };
        foreach (var type in new[] { typeof(sFrameOfMocapData), typeof(sRigidBodyData), typeof(sSkeletonData), typeof(sMarker), typeof(sMarkerSetData) })
            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public)) rows.Add(string.Join(",", Csv(type.FullName), Marshal.SizeOf(type), Csv(field.Name), Offset(type, field.Name), Csv(field.FieldType.FullName)));
        File.WriteAllLines(path, rows, new UTF8Encoding(true));
    }
    private static long RecordAllocations(string name, int iterations, Action action)
    {
        // No SumAllSamplesInFrame flag: retain individual events immediately,
        // without needing another editor update or including unrelated threads.
        using (var recorder = new ProfilerRecorder(ProfilerCategory.Internal, "GC.Alloc", 65536, ProfilerRecorderOptions.CollectOnlyOnCurrentThread))
        {
            Check(recorder.Valid, "GC.Alloc recorder unavailable");
            recorder.Start(); recorder.Stop(); recorder.Reset();
            var timer = new Stopwatch(); long before = allocatedBytes == null ? 0 : allocatedBytes();
            timer.Start(); recorder.Start(); action(); recorder.Stop(); timer.Stop();
            long clrBytes = allocatedBytes == null ? 0 : allocatedBytes() - before;
            Check(!recorder.WrappedAround && recorder.Count < recorder.Capacity, "Allocation recorder capacity exhausted");
            long value = 0, count = 0;
            for (int i = 0; i < recorder.Count; i++) { var sample = recorder.GetSample(i); value += sample.Value; count += sample.Count; }
            string unit = recorder.UnitType.ToString();
            Measurements.Add("{\"name\":" + Json(name) + ",\"iterations\":" + iterations + ",\"allocation_events\":" + count + ",\"recorder_samples\":" + recorder.Count + ",\"value_unit\":" + Json(unit) + ",\"data_type\":" + Json(recorder.DataType.ToString()) + ",\"total_value\":" + value + ",\"value_per_iteration\":" + ((double)value / iterations).ToString("R", CultureInfo.InvariantCulture) + ",\"clr_api_reported_bytes\":" + clrBytes + ",\"elapsed_ms\":" + timer.Elapsed.TotalMilliseconds.ToString("R", CultureInfo.InvariantCulture) + "}");
            return count;
        }
    }
    private static string Csv(string value) { return "\"" + (value ?? "").Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ") + "\""; }
    private static string Json(string value) { return "\"" + (value ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n") + "\""; }
}
