using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using CSNokovSDK;
using Nokov.SDK;

// Compiled with the Android Player symbols by run_android_legacy_smoke.py.
// This is a host managed-path comparison, not an Android/IL2CPP device test.
internal static class AndroidLegacySmoke
{
    private static int checks;

    public static int Main()
    {
        try
        {
            AssertLegacyAssembly();
            using (var first = new NativeFrame(17))
            using (var second = new NativeFrame(31))
            {
                var firstArgs = Deliver(first);
                var firstFrame = firstArgs.MarshaledFrame;
                var secondArgs = Deliver(second);
                var secondFrame = secondArgs.MarshaledFrame;
                Check(ReferenceEquals(firstArgs, secondArgs), "Original SDK shared callback argument retained");
                Check(!ReferenceEquals(firstFrame.RigidBodies, secondFrame.RigidBodies), "Rigid-body array is newly marshaled each frame");
                Check(!ReferenceEquals(firstFrame.MarkerSets, secondFrame.MarkerSets), "Marker-set array is newly marshaled each frame");
                Check(!ReferenceEquals(firstFrame.Skeletons, secondFrame.Skeletons), "Skeleton array is newly marshaled each frame");
                Check(!ReferenceEquals(firstFrame.LabeledMarkers, secondFrame.LabeledMarkers), "Labeled-marker array is newly marshaled each frame");
                Check(!ReferenceEquals(firstFrame.Analogdata, secondFrame.Analogdata), "Analog array is newly marshaled each frame");
                Check(firstFrame.FrameNumber == 17, "Earlier marshaled frame remains distinct");
                Check(secondArgs.NativeFramePointer == second.Pointer, "Original callback pointer lifecycle retained");
                NokovSDKClient.FrameReceivedNativeThunk(first.Pointer, new IntPtr(400));
                Check(secondArgs.NativeFramePointer == second.Pointer, "No subscriber leaves original callback argument untouched");
            }
            Console.WriteLine("PASS android-legacy checks=" + checks);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static void AssertLegacyAssembly()
    {
        Assembly assembly = typeof(NokovSDKClient).Assembly;
        foreach (string name in new[] { "NokovFrameReader", "NokovFrameData", "NokovSkeletonFrame" })
            Check(assembly.GetType("Nokov.SDK." + name) == null, "Android excludes " + name);
        Type args = typeof(NokovSDKClient.NativeFrameReceivedEventArgs);
        Check(args.GetProperty("ApplicationFrame", BindingFlags.NonPublic | BindingFlags.Instance) == null,
            "Android event args exclude ApplicationFrame");
        Check(args.GetField("NextAvailable", BindingFlags.NonPublic | BindingFlags.Instance) == null,
            "Android event args exclude reusable context links");
        Check(typeof(NokovSDKClient).GetField("m_availableFrameReceivedEventArgs", BindingFlags.NonPublic | BindingFlags.Static) == null,
            "Android excludes the per-thread context pool");
        Check(typeof(NokovSDKClient).GetField("m_nativeFrameReceivedEventArgs", BindingFlags.NonPublic | BindingFlags.Static) != null,
            "Android preserves the original SDK event argument");
    }

    private static NokovSDKClient.NativeFrameReceivedEventArgs Deliver(NativeFrame fixture)
    {
        NokovSDKClient.NativeFrameReceivedEventArgs delivered = null;
        sFrameOfMocapData firstRead = default;
        Exception callbackError = null;
        int calls = 0;
        EventHandler<NokovSDKClient.NativeFrameReceivedEventArgs> first = (sender, args) =>
        {
            try
            {
                calls++;
                delivered = args;
                firstRead = args.MarshaledFrame;
                Check(ReferenceEquals(firstRead.RigidBodies, args.MarshaledFrame.RigidBodies),
                    "Repeated reads in one callback share the original marshaled cache");
                fixture.CheckFrame(firstRead);
            }
            catch (Exception error) { callbackError = error; }
        };
        EventHandler<NokovSDKClient.NativeFrameReceivedEventArgs> second = (sender, args) =>
        {
            try
            {
                calls++;
                Check(ReferenceEquals(delivered, args), "Subscribers use original shared args");
                Check(ReferenceEquals(firstRead.RigidBodies, args.MarshaledFrame.RigidBodies),
                    "Subscribers share a single legacy marshaling per callback");
            }
            catch (Exception error) { callbackError = error; }
        };
        NokovSDKClient.NativeFrameReceived += first;
        NokovSDKClient.NativeFrameReceived += second;
        try { NokovSDKClient.FrameReceivedNativeThunk(fixture.Pointer, new IntPtr(300)); }
        finally
        {
            NokovSDKClient.NativeFrameReceived -= first;
            NokovSDKClient.NativeFrameReceived -= second;
        }
        if (callbackError != null) throw callbackError;
        Check(calls == 2 && delivered != null, "All original callback consumers invoked");
        return delivered;
    }

    private static void Check(bool condition, string message)
    {
        checks++;
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void SameFloat(float expected, float actual, string label)
    {
        Check(BitConverter.ToInt32(BitConverter.GetBytes(expected), 0) ==
              BitConverter.ToInt32(BitConverter.GetBytes(actual), 0), label + " bit pattern");
    }

    private sealed class NativeFrame : IDisposable
    {
        private readonly List<IntPtr> allocations = new List<IntPtr>();
        private readonly sFrameOfMocapData expected;
        private readonly sRigidBodyData expectedBone;
        private readonly float[] other;
        internal readonly IntPtr Pointer;

        internal NativeFrame(int seed)
        {
            expectedBone = Body(seed + 100);
            IntPtr bone = Allocate(Marshal.SizeOf(typeof(sRigidBodyData)));
            Marshal.StructureToPtr(expectedBone, bone, false);
            other = new[] { -0.0f, 1.25f, -7.75f, float.PositiveInfinity, float.NegativeInfinity, (float)seed };
            IntPtr otherPointer = Allocate(other.Length * sizeof(float));
            Marshal.Copy(other, 0, otherPointer, other.Length);
            expected = new sFrameOfMocapData
            {
                FrameNumber = seed, Timestamp = 0xFEDCBA9876540000UL + (ulong)seed,
                FLatency = seed * 0.125f, Params = unchecked((short)0x8001),
                MarkerSetCount = 0, MarkerSets = new sMarkerSetData[NokovSDKConstants.MaxMarkersets],
                RigidBodyCount = 1, RigidBodies = new sRigidBodyData[NokovSDKConstants.MaxRigidBodies],
                SkeletonCount = 1, Skeletons = new sSkeletonData[NokovSDKConstants.MaxSkeletons],
                LabeledMarkerCount = 1, LabeledMarkers = new sMarker[NokovSDKConstants.MaxLabeledMarkers],
                AnalogdataCount = 1, Analogdata = new float[NokovSDKConstants.MaxAnalogChannels],
                OtherMarkerCount = 2, OtherMarkers = otherPointer,
                Timecode = 0x89ABCDEF, TimecodeSubframe = 17
            };
            for (int i = 0; i < expected.MarkerSets.Length; i++)
                expected.MarkerSets[i].Name = new char[NokovSDKConstants.MaxNameLength];
            expected.RigidBodies[0] = Body(seed);
            expected.Skeletons[0] = new sSkeletonData { Id = seed + 200, RigidBodyCount = 1, RigidBodies = bone };
            expected.LabeledMarkers[0] = new sMarker { Id = seed, X = -1.25f, Y = 2.5f, Z = -3.75f, Size = .01f, Params = 1 };
            expected.Analogdata[0] = seed + .5f;
            Pointer = Allocate(Marshal.SizeOf(typeof(sFrameOfMocapData)));
            Marshal.StructureToPtr(expected, Pointer, false);
        }

        internal void CheckFrame(sFrameOfMocapData actual)
        {
            Check(actual.FrameNumber == expected.FrameNumber && actual.Timestamp == expected.Timestamp &&
                actual.Params == expected.Params, "Frame header");
            SameFloat(expected.FLatency, actual.FLatency, "FLatency");
            Check(actual.RigidBodyCount == 1 && actual.SkeletonCount == 1 &&
                actual.LabeledMarkerCount == 1 && actual.OtherMarkerCount == 2, "Effective counts");
            Check(actual.RigidBodies.Length == NokovSDKConstants.MaxRigidBodies &&
                actual.MarkerSets.Length == NokovSDKConstants.MaxMarkersets &&
                actual.Skeletons.Length == NokovSDKConstants.MaxSkeletons &&
                actual.LabeledMarkers.Length == NokovSDKConstants.MaxLabeledMarkers &&
                actual.Analogdata.Length == NokovSDKConstants.MaxAnalogChannels, "Full SDK capacities retained");
            CheckBody(expected.RigidBodies[0], actual.RigidBodies[0]);
            Check(actual.Skeletons[0].Id == expected.Skeletons[0].Id && actual.Skeletons[0].RigidBodyCount == 1,
                "Skeleton header");
            Check(actual.Skeletons[0].RigidBodies == expected.Skeletons[0].RigidBodies, "Legacy skeleton pointer retained");
            CheckBody(expectedBone, Marshal.PtrToStructure<sRigidBodyData>(actual.Skeletons[0].RigidBodies));
            var marker = actual.LabeledMarkers[0];
            Check(marker.Id == expected.FrameNumber && marker.Params == 1, "Labeled marker identity");
            SameFloat(-1.25f, marker.X, "Marker X"); SameFloat(2.5f, marker.Y, "Marker Y");
            SameFloat(-3.75f, marker.Z, "Marker Z"); SameFloat(.01f, marker.Size, "Marker size");
            Check(actual.OtherMarkers == expected.OtherMarkers, "Legacy unlabeled pointer retained");
            var coordinates = new float[3];
            for (int i = 0; i < actual.OtherMarkerCount; i++)
            {
                Marshal.Copy(IntPtr.Add(actual.OtherMarkers, 3 * sizeof(float) * i), coordinates, 0, 3);
                for (int j = 0; j < 3; j++) SameFloat(other[3 * i + j], coordinates[j], "Unlabeled coordinate");
            }
            SameFloat(expected.Analogdata[0], actual.Analogdata[0], "Legacy unused analog payload");
        }

        private static sRigidBodyData Body(int id)
        {
            return new sRigidBodyData { Id = id, X = -0.0f, Y = id + .125f, Z = -id - .25f,
                QX = .1f, QY = -.2f, QZ = .3f, QW = -.4f, Params = 1, MeanError = .001f };
        }

        private static void CheckBody(sRigidBodyData expected, sRigidBodyData actual)
        {
            Check(expected.Id == actual.Id && expected.Params == actual.Params && expected.NMarkers == actual.NMarkers,
                "Rigid body identity and flags");
            SameFloat(expected.X, actual.X, "Body X"); SameFloat(expected.Y, actual.Y, "Body Y");
            SameFloat(expected.Z, actual.Z, "Body Z"); SameFloat(expected.QX, actual.QX, "Body QX");
            SameFloat(expected.QY, actual.QY, "Body QY"); SameFloat(expected.QZ, actual.QZ, "Body QZ");
            SameFloat(expected.QW, actual.QW, "Body QW"); SameFloat(expected.MeanError, actual.MeanError, "Body mean error");
        }

        private IntPtr Allocate(int bytes)
        {
            IntPtr pointer = Marshal.AllocHGlobal(bytes);
            allocations.Add(pointer);
            return pointer;
        }

        public void Dispose()
        {
            for (int i = allocations.Count - 1; i >= 0; i--) Marshal.FreeHGlobal(allocations[i]);
        }
    }
}
