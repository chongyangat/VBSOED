// Quest deliberately keeps the legacy SDK decoder. This reader and its reusable
// frame types are only compiled for the PC/Editor path verified for this change.
#if !UNITY_ANDROID || UNITY_EDITOR
using System;
using System.Runtime.InteropServices;
using CSNokovSDK;

namespace Nokov.SDK
{
    /// <summary>
    /// Application-owned data needed by the streaming and calibration consumers.
    /// This is not a complete SDK frame: marker sets, names, analog channels and
    /// rigid-body marker attachments are deliberately omitted. Rigid-body native
    /// pointer fields are always zero. Only elements below their count are valid.
    /// The object and its buffers are borrowed until the reader's next Read call.
    /// </summary>
    internal sealed class NokovFrameData
    {
        public int FrameNumber;
        public ulong Timestamp;
        public float FLatency;
        public short Params;
        public int RigidBodyCount;
        public sRigidBodyData[] RigidBodies = Array.Empty<sRigidBodyData>();
        public int SkeletonCount;
        public NokovSkeletonFrame[] Skeletons = Array.Empty<NokovSkeletonFrame>();
        public int LabeledMarkerCount;
        public sMarker[] LabeledMarkers = Array.Empty<sMarker>();
        public int OtherMarkerCount;
        public float[] OtherMarkers = Array.Empty<float>();
    }

    internal sealed class NokovSkeletonFrame
    {
        public int Id;
        public int RigidBodyCount;
        public sRigidBodyData[] RigidBodies = Array.Empty<sRigidBodyData>();
    }

    /// <summary>
    /// Reads native data synchronously while the SDK callback still owns it.
    /// All data exposed by the returned view has been copied before Read returns;
    /// no native pointers escape. One reader must not be used concurrently or
    /// reentrantly. The caller owns that isolation and the native pointer lifetime.
    /// Initial use and capacity growth allocate; stable capacities reuse buffers.
    /// A failed Read invalidates the previously borrowed view and does not return
    /// a partially decoded frame.
    /// </summary>
    internal sealed class NokovFrameReader
    {
        private readonly NokovFrameData m_frame = new NokovFrameData();

        public NokovFrameData Read(IntPtr nativeFrame)
        {
            // A borrowed view becomes invalid as soon as the next read begins.
            m_frame.RigidBodyCount = 0;
            m_frame.SkeletonCount = 0;
            m_frame.LabeledMarkerCount = 0;
            m_frame.OtherMarkerCount = 0;
            RequirePointer(nativeFrame, nameof(nativeFrame));

            // Validate even the unused inline-array counts, without reading or
            // materializing their payloads. Capacities come from the real SDK ABI.
            ValidateCount(Marshal.ReadInt32(nativeFrame, Layout.MarkerSetCount),
                Layout.MaxMarkerSets, nameof(sFrameOfMocapData.MarkerSetCount));
            ValidateCount(Marshal.ReadInt32(nativeFrame, Layout.AnalogdataCount),
                Layout.MaxAnalogChannels, nameof(sFrameOfMocapData.AnalogdataCount));
            int rigidBodyCount = Marshal.ReadInt32(nativeFrame, Layout.RigidBodyCount);
            int skeletonCount = Marshal.ReadInt32(nativeFrame, Layout.SkeletonCount);
            int labeledMarkerCount = Marshal.ReadInt32(nativeFrame, Layout.LabeledMarkerCount);
            int otherMarkerCount = Marshal.ReadInt32(nativeFrame, Layout.OtherMarkerCount);
            ValidateCount(rigidBodyCount, Layout.MaxRigidBodies, nameof(sFrameOfMocapData.RigidBodyCount));
            ValidateCount(skeletonCount, Layout.MaxSkeletons, nameof(sFrameOfMocapData.SkeletonCount));
            ValidateCount(labeledMarkerCount, Layout.MaxLabeledMarkers, nameof(sFrameOfMocapData.LabeledMarkerCount));
            ValidateCount(otherMarkerCount, NokovSDKConstants.MaxUnLabeledMarkers,
                nameof(sFrameOfMocapData.OtherMarkerCount));

            EnsureCapacity(ref m_frame.RigidBodies, rigidBodyCount, Layout.MaxRigidBodies);
            IntPtr rigidBodies = IntPtr.Add(nativeFrame, Layout.RigidBodies);
            for (int i = 0; i < rigidBodyCount; ++i)
            {
                m_frame.RigidBodies[i] = ReadRigidBody(
                    IntPtr.Add(rigidBodies, checked(i * Layout.RigidBodyStride)));
            }

            EnsureCapacity(ref m_frame.Skeletons, skeletonCount, Layout.MaxSkeletons);
            IntPtr skeletons = IntPtr.Add(nativeFrame, Layout.Skeletons);
            for (int i = 0; i < skeletonCount; ++i)
            {
                IntPtr skeleton = IntPtr.Add(skeletons, checked(i * Layout.SkeletonStride));
                int boneCount = Marshal.ReadInt32(skeleton, Layout.SkeletonRigidBodyCount);
                ValidateCount(boneCount, NokovSDKConstants.MaxSkeletonRigidBodies,
                    nameof(sSkeletonData.RigidBodyCount));
                IntPtr bones = Marshal.ReadIntPtr(skeleton, Layout.SkeletonRigidBodies);
                if (boneCount != 0)
                    RequirePointer(bones, nameof(sSkeletonData.RigidBodies));

                NokovSkeletonFrame target = m_frame.Skeletons[i];
                if (target == null)
                {
                    target = new NokovSkeletonFrame();
                    m_frame.Skeletons[i] = target;
                }
                EnsureCapacity(ref target.RigidBodies, boneCount, NokovSDKConstants.MaxSkeletonRigidBodies);
                for (int boneIndex = 0; boneIndex < boneCount; ++boneIndex)
                {
                    target.RigidBodies[boneIndex] = ReadRigidBody(
                        IntPtr.Add(bones, checked(boneIndex * Layout.RigidBodyStride)));
                }
                target.Id = Marshal.ReadInt32(skeleton, Layout.SkeletonId);
                target.RigidBodyCount = boneCount;
            }

            EnsureCapacity(ref m_frame.LabeledMarkers, labeledMarkerCount, Layout.MaxLabeledMarkers);
            IntPtr labeledMarkers = IntPtr.Add(nativeFrame, Layout.LabeledMarkers);
            for (int i = 0; i < labeledMarkerCount; ++i)
            {
                m_frame.LabeledMarkers[i] = ReadMarker(
                    IntPtr.Add(labeledMarkers, checked(i * Layout.MarkerStride)));
            }

            int otherCoordinateCount = checked(otherMarkerCount * 3);
            EnsureCapacity(ref m_frame.OtherMarkers, otherCoordinateCount,
                checked(NokovSDKConstants.MaxUnLabeledMarkers * 3));
            if (otherCoordinateCount != 0)
            {
                IntPtr otherMarkers = Marshal.ReadIntPtr(nativeFrame, Layout.OtherMarkers);
                RequirePointer(otherMarkers, nameof(sFrameOfMocapData.OtherMarkers));
                Marshal.Copy(otherMarkers, m_frame.OtherMarkers, 0, otherCoordinateCount);
            }

            m_frame.FrameNumber = Marshal.ReadInt32(nativeFrame, Layout.FrameNumber);
            m_frame.Timestamp = unchecked((ulong)Marshal.ReadInt64(nativeFrame, Layout.Timestamp));
            m_frame.FLatency = ReadFloat(nativeFrame, Layout.FLatency);
            m_frame.Params = Marshal.ReadInt16(nativeFrame, Layout.FrameParams);
            m_frame.RigidBodyCount = rigidBodyCount;
            m_frame.SkeletonCount = skeletonCount;
            m_frame.LabeledMarkerCount = labeledMarkerCount;
            m_frame.OtherMarkerCount = otherMarkerCount;
            return m_frame;
        }

        private static sRigidBodyData ReadRigidBody(IntPtr nativeBody)
        {
            // Copy all scalar fields. The unused attachment pointers intentionally
            // remain zero so a managed consumer cannot retain native frame memory.
            sRigidBodyData result = default;
            result.Id = Marshal.ReadInt32(nativeBody, Layout.RigidBodyId);
            result.X = ReadFloat(nativeBody, Layout.RigidBodyX);
            result.Y = ReadFloat(nativeBody, Layout.RigidBodyY);
            result.Z = ReadFloat(nativeBody, Layout.RigidBodyZ);
            result.QX = ReadFloat(nativeBody, Layout.RigidBodyQX);
            result.QY = ReadFloat(nativeBody, Layout.RigidBodyQY);
            result.QZ = ReadFloat(nativeBody, Layout.RigidBodyQZ);
            result.QW = ReadFloat(nativeBody, Layout.RigidBodyQW);
            result.NMarkers = Marshal.ReadInt32(nativeBody, Layout.RigidBodyNMarkers);
            result.MeanError = ReadFloat(nativeBody, Layout.RigidBodyMeanError);
            result.Params = Marshal.ReadInt16(nativeBody, Layout.RigidBodyParams);
            return result;
        }

        private static sMarker ReadMarker(IntPtr nativeMarker)
        {
            sMarker result = default;
            result.Id = Marshal.ReadInt32(nativeMarker, Layout.MarkerId);
            result.X = ReadFloat(nativeMarker, Layout.MarkerX);
            result.Y = ReadFloat(nativeMarker, Layout.MarkerY);
            result.Z = ReadFloat(nativeMarker, Layout.MarkerZ);
            result.Size = ReadFloat(nativeMarker, Layout.MarkerSize);
            result.Params = Marshal.ReadInt16(nativeMarker, Layout.MarkerParams);
            return result;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct FloatBits
        {
            [FieldOffset(0)] public int Bits;
            [FieldOffset(0)] public float Value;
        }

        private static float ReadFloat(IntPtr pointer, int offset)
        {
            FloatBits bits = new FloatBits { Bits = Marshal.ReadInt32(pointer, offset) };
            return bits.Value;
        }

        private static void RequirePointer(IntPtr pointer, string fieldName)
        {
            if (pointer == IntPtr.Zero)
                throw new ArgumentException("Native frame data pointer is null for a nonempty read.", fieldName);
        }

        private static void ValidateCount(int count, int capacity, string fieldName)
        {
            if ((uint)count > (uint)capacity)
                throw new ArgumentOutOfRangeException(fieldName, count,
                    "Native frame count is outside the SDK capacity.");
        }

        private static void EnsureCapacity<T>(ref T[] buffer, int count, int maximum)
        {
            if (buffer.Length >= count)
                return;
            int capacity = Math.Max(count, Math.Min(maximum, Math.Max(4, buffer.Length * 2)));
            Array.Resize(ref buffer, capacity);
        }

        // Reflection and native layout discovery run once, not in the frame loop.
        // In particular, offsets use native layout rather than managed array sizes.
        private static class Layout
        {
            private static readonly Type FrameType = typeof(sFrameOfMocapData);
            private static readonly Type RigidBodyType = typeof(sRigidBodyData);
            private static readonly Type SkeletonType = typeof(sSkeletonData);
            private static readonly Type MarkerType = typeof(sMarker);

            internal static readonly int FrameNumber = Offset(FrameType, nameof(sFrameOfMocapData.FrameNumber));
            internal static readonly int Timestamp = Offset(FrameType, nameof(sFrameOfMocapData.Timestamp));
            internal static readonly int FLatency = Offset(FrameType, nameof(sFrameOfMocapData.FLatency));
            internal static readonly int FrameParams = Offset(FrameType, nameof(sFrameOfMocapData.Params));
            internal static readonly int MarkerSetCount = Offset(FrameType, nameof(sFrameOfMocapData.MarkerSetCount));
            internal static readonly int AnalogdataCount = Offset(FrameType, nameof(sFrameOfMocapData.AnalogdataCount));
            internal static readonly int RigidBodyCount = Offset(FrameType, nameof(sFrameOfMocapData.RigidBodyCount));
            internal static readonly int RigidBodies = Offset(FrameType, nameof(sFrameOfMocapData.RigidBodies));
            internal static readonly int SkeletonCount = Offset(FrameType, nameof(sFrameOfMocapData.SkeletonCount));
            internal static readonly int Skeletons = Offset(FrameType, nameof(sFrameOfMocapData.Skeletons));
            internal static readonly int LabeledMarkerCount = Offset(FrameType, nameof(sFrameOfMocapData.LabeledMarkerCount));
            internal static readonly int LabeledMarkers = Offset(FrameType, nameof(sFrameOfMocapData.LabeledMarkers));
            internal static readonly int OtherMarkerCount = Offset(FrameType, nameof(sFrameOfMocapData.OtherMarkerCount));
            internal static readonly int OtherMarkers = Offset(FrameType, nameof(sFrameOfMocapData.OtherMarkers));

            internal static readonly int MaxMarkerSets = Capacity(FrameType, nameof(sFrameOfMocapData.MarkerSets));
            internal static readonly int MaxAnalogChannels = Capacity(FrameType, nameof(sFrameOfMocapData.Analogdata));
            internal static readonly int MaxRigidBodies = Capacity(FrameType, nameof(sFrameOfMocapData.RigidBodies));
            internal static readonly int MaxSkeletons = Capacity(FrameType, nameof(sFrameOfMocapData.Skeletons));
            internal static readonly int MaxLabeledMarkers = Capacity(FrameType, nameof(sFrameOfMocapData.LabeledMarkers));

            internal static readonly int RigidBodyStride = Marshal.SizeOf(RigidBodyType);
            internal static readonly int RigidBodyId = Offset(RigidBodyType, nameof(sRigidBodyData.Id));
            internal static readonly int RigidBodyX = Offset(RigidBodyType, nameof(sRigidBodyData.X));
            internal static readonly int RigidBodyY = Offset(RigidBodyType, nameof(sRigidBodyData.Y));
            internal static readonly int RigidBodyZ = Offset(RigidBodyType, nameof(sRigidBodyData.Z));
            internal static readonly int RigidBodyQX = Offset(RigidBodyType, nameof(sRigidBodyData.QX));
            internal static readonly int RigidBodyQY = Offset(RigidBodyType, nameof(sRigidBodyData.QY));
            internal static readonly int RigidBodyQZ = Offset(RigidBodyType, nameof(sRigidBodyData.QZ));
            internal static readonly int RigidBodyQW = Offset(RigidBodyType, nameof(sRigidBodyData.QW));
            internal static readonly int RigidBodyNMarkers = Offset(RigidBodyType, nameof(sRigidBodyData.NMarkers));
            internal static readonly int RigidBodyMeanError = Offset(RigidBodyType, nameof(sRigidBodyData.MeanError));
            internal static readonly int RigidBodyParams = Offset(RigidBodyType, nameof(sRigidBodyData.Params));

            internal static readonly int SkeletonStride = Marshal.SizeOf(SkeletonType);
            internal static readonly int SkeletonId = Offset(SkeletonType, nameof(sSkeletonData.Id));
            internal static readonly int SkeletonRigidBodyCount = Offset(SkeletonType, nameof(sSkeletonData.RigidBodyCount));
            internal static readonly int SkeletonRigidBodies = Offset(SkeletonType, nameof(sSkeletonData.RigidBodies));

            internal static readonly int MarkerStride = Marshal.SizeOf(MarkerType);
            internal static readonly int MarkerId = Offset(MarkerType, nameof(sMarker.Id));
            internal static readonly int MarkerX = Offset(MarkerType, nameof(sMarker.X));
            internal static readonly int MarkerY = Offset(MarkerType, nameof(sMarker.Y));
            internal static readonly int MarkerZ = Offset(MarkerType, nameof(sMarker.Z));
            internal static readonly int MarkerSize = Offset(MarkerType, nameof(sMarker.Size));
            internal static readonly int MarkerParams = Offset(MarkerType, nameof(sMarker.Params));

            private static int Offset(Type type, string fieldName)
            {
                return checked((int)Marshal.OffsetOf(type, fieldName).ToInt64());
            }

            private static int Capacity(Type type, string fieldName)
            {
                var field = type.GetField(fieldName);
                if (field == null)
                    throw new InvalidOperationException("SDK frame field is missing: " + fieldName);
                var attributes = field.GetCustomAttributes(typeof(MarshalAsAttribute), false);
                if (attributes.Length != 1)
                    throw new InvalidOperationException("SDK frame array layout is missing: " + fieldName);
                var layout = (MarshalAsAttribute)attributes[0];
                if (layout.Value != UnmanagedType.ByValArray || layout.SizeConst <= 0)
                    throw new InvalidOperationException("SDK frame array is not fixed capacity: " + fieldName);
                return layout.SizeConst;
            }
        }
    }
}
#endif
