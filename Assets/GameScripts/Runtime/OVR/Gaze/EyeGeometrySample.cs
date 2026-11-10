using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using GameMain;
using UnityEngine;

namespace GameLogic
{
    [Flags]
    public enum EyeGeometryFlags : uint
    {
        SdkRead = 1, WorldTransform = 2, LeftSdkValid = 4, RightSdkValid = 8,
        LeftRay = 16, RightRay = 32, CombinedRay = 64, RaycastAttempted = 128,
        Hit = 256, Timing = 512
    }

    // Value-only snapshot. No SDK arrays, Transform, Collider or other mutable
    // Unity objects cross into the UDP/writer threads. All vectors are Unity world
    // coordinates; distances are world units, not a claim of calibrated metres.
    public struct EyeGeometrySample
    {
        public EyeGeometryFlags Flags;
        public uint Sequence;
        public long Session;
        public int Frame;
        // Sent as an optional sibling field; preserve the released v1 binary layout.
        public int SceneLoadEpoch;
        public byte Phase; // 0: legacy Update callback; 1: LateUpdate fallback
        public double ReadQuestMs, ReadOvrSeconds, PoseOvrSeconds;
        public float LeftConfidence, RightConfidence, MinimumHitConfidence;
        public int LayerMask;
        public float MaxDistance;
        public Vector3 WorldScale;
        public Vector3 LeftOrigin, LeftDirection, RightOrigin, RightDirection;
        public Vector3 CombinedOrigin, CombinedDirection, HitPoint;
        public float HitDistance;
        public int ColliderInstanceId;

        public bool Has(EyeGeometryFlags flag) => (Flags & flag) != 0;
        public double PoseQuestMs => ReadQuestMs + (PoseOvrSeconds - ReadOvrSeconds) * 1000d;
    }

    public enum EyeGeometryDecodeStatus { Missing, Valid, UnsupportedVersion, Malformed }

    public static class EyeGeometryCodec
    {
        // Fixed little-endian v1 block carried in ONE optional JSON string. This
        // preserves float32 bits without hundreds of repeated JSON field names.
        public const int PacketSize = 170;
        public const byte Version = 1;
        public const int AddedColumnCount = 56;
        public const string CsvHeader =
            "EyeGeometrySchemaVersion,EyeGeometryDecodeStatus,EyeGeometryPacketSequence," +
            "EyeGeometrySessionId,EyeGeometrySampleSequence,EyeGeometrySampleStatus," +
            "EyeGeometryUnityFrame,EyeGeometrySamplingPhase," +
            "EyeGeometryReadQuestUnixMs,EyeGeometryReadPcUnixMs,EyeGeometryReadOvrSeconds," +
            "EyeGeometryPoseOvrSeconds,EyeGeometryPoseQuestUnixMs,EyeGeometryPosePcUnixMs," +
            "EyeGeometryPoseMinusReadMs,EyeGeometryTimingValid,EyeGeometrySdkReadSuccess," +
            "EyeGeometryWorldTransformValid,EyeGeometryLeftSdkValid,EyeGeometryLeftConfidence," +
            "EyeGeometryRightSdkValid,EyeGeometryRightConfidence,EyeGeometryMinimumHitConfidence," +
            "EyeGeometryRaycastLayerMask,EyeGeometryRaycastMaxDistanceWorldUnits," +
            "EyeGeometryScaleX,EyeGeometryScaleY,EyeGeometryScaleZ," +
            "EyeGeometryLeftRayValid,EyeGeometryLeftOriginX,EyeGeometryLeftOriginY,EyeGeometryLeftOriginZ," +
            "EyeGeometryLeftDirectionX,EyeGeometryLeftDirectionY,EyeGeometryLeftDirectionZ," +
            "EyeGeometryRightRayValid,EyeGeometryRightOriginX,EyeGeometryRightOriginY,EyeGeometryRightOriginZ," +
            "EyeGeometryRightDirectionX,EyeGeometryRightDirectionY,EyeGeometryRightDirectionZ," +
            "EyeGeometryCombinedRayValid,EyeGeometryCombinedOriginX,EyeGeometryCombinedOriginY,EyeGeometryCombinedOriginZ," +
            "EyeGeometryCombinedDirectionX,EyeGeometryCombinedDirectionY,EyeGeometryCombinedDirectionZ," +
            "EyeGeometryCombinedRaycastAttempted,EyeGeometryCombinedHitValid," +
            "EyeGeometryCombinedHitX,EyeGeometryCombinedHitY,EyeGeometryCombinedHitZ," +
            "EyeGeometryCombinedHitDistanceWorldUnits,EyeGeometryCombinedHitColliderInstanceId";

        [StructLayout(LayoutKind.Explicit)]
        private struct Bits
        {
            [FieldOffset(0)] public float Float;
            [FieldOffset(0)] public uint UInt;
            [FieldOffset(0)] public double Double;
            [FieldOffset(0)] public ulong ULong;
        }

        public static string Encode(EyeGeometrySample sample, byte[] buffer)
        {
            WritePacket(sample, buffer);
            return Convert.ToBase64String(buffer);
        }

        // The send worker owns both buffers. The original string API remains for
        // existing callers, while hot-path encoding can append these characters
        // directly without allocating a new Base64 string for every eye packet.
        public static int Encode(EyeGeometrySample sample, byte[] buffer, char[] characters)
        {
            if (characters == null || characters.Length < ((PacketSize + 2) / 3) * 4)
                throw new ArgumentException("Eye geometry Base64 buffer size");
            WritePacket(sample, buffer);
            return Convert.ToBase64CharArray(buffer, 0, PacketSize, characters, 0);
        }

        private static void WritePacket(EyeGeometrySample sample, byte[] buffer)
        {
            if (buffer == null || buffer.Length != PacketSize) throw new ArgumentException("Eye geometry buffer size");
            int p = 0;
            buffer[p++] = Version;
            Put(buffer, ref p, (uint)sample.Flags, 4);
            Put(buffer, ref p, sample.Sequence, 4);
            Put(buffer, ref p, unchecked((ulong)sample.Session), 8);
            Put(buffer, ref p, unchecked((uint)sample.Frame), 4);
            buffer[p++] = sample.Phase;
            PutDouble(buffer, ref p, sample.ReadQuestMs);
            PutDouble(buffer, ref p, sample.ReadOvrSeconds);
            PutDouble(buffer, ref p, sample.PoseOvrSeconds);
            PutFloat(buffer, ref p, sample.LeftConfidence);
            PutFloat(buffer, ref p, sample.RightConfidence);
            PutFloat(buffer, ref p, sample.MinimumHitConfidence);
            Put(buffer, ref p, unchecked((uint)sample.LayerMask), 4);
            PutFloat(buffer, ref p, sample.MaxDistance);
            PutVector(buffer, ref p, sample.WorldScale);
            PutVector(buffer, ref p, sample.LeftOrigin);
            PutVector(buffer, ref p, sample.LeftDirection);
            PutVector(buffer, ref p, sample.RightOrigin);
            PutVector(buffer, ref p, sample.RightDirection);
            PutVector(buffer, ref p, sample.CombinedOrigin);
            PutVector(buffer, ref p, sample.CombinedDirection);
            PutVector(buffer, ref p, sample.HitPoint);
            PutFloat(buffer, ref p, sample.HitDistance);
            Put(buffer, ref p, unchecked((uint)sample.ColliderInstanceId), 4);
            if (p != PacketSize) throw new InvalidOperationException("Eye geometry layout mismatch");
        }

        public static EyeGeometryDecodeStatus Decode(string payload, out EyeGeometrySample sample)
        {
            sample = default(EyeGeometrySample);
            if (string.IsNullOrEmpty(payload)) return EyeGeometryDecodeStatus.Missing;
            // Bound allocation even if a malformed peer sends a large JSON string.
            if (payload.Length != ((PacketSize + 2) / 3) * 4) return EyeGeometryDecodeStatus.Malformed;
            byte[] b;
            try { b = Convert.FromBase64String(payload); }
            catch (FormatException) { return EyeGeometryDecodeStatus.Malformed; }
            if (b.Length != PacketSize) return EyeGeometryDecodeStatus.Malformed;
            if (b[0] != Version) return EyeGeometryDecodeStatus.UnsupportedVersion;
            int p = 1;
            sample.Flags = (EyeGeometryFlags)Get(b, ref p, 4);
            sample.Sequence = (uint)Get(b, ref p, 4);
            sample.Session = unchecked((long)Get(b, ref p, 8));
            sample.Frame = unchecked((int)(uint)Get(b, ref p, 4));
            sample.Phase = b[p++];
            sample.ReadQuestMs = GetDouble(b, ref p);
            sample.ReadOvrSeconds = GetDouble(b, ref p);
            sample.PoseOvrSeconds = GetDouble(b, ref p);
            sample.LeftConfidence = GetFloat(b, ref p);
            sample.RightConfidence = GetFloat(b, ref p);
            sample.MinimumHitConfidence = GetFloat(b, ref p);
            sample.LayerMask = unchecked((int)(uint)Get(b, ref p, 4));
            sample.MaxDistance = GetFloat(b, ref p);
            sample.WorldScale = GetVector(b, ref p);
            sample.LeftOrigin = GetVector(b, ref p);
            sample.LeftDirection = GetVector(b, ref p);
            sample.RightOrigin = GetVector(b, ref p);
            sample.RightDirection = GetVector(b, ref p);
            sample.CombinedOrigin = GetVector(b, ref p);
            sample.CombinedDirection = GetVector(b, ref p);
            sample.HitPoint = GetVector(b, ref p);
            sample.HitDistance = GetFloat(b, ref p);
            sample.ColliderInstanceId = unchecked((int)(uint)Get(b, ref p, 4));
            if (!IsValid(sample)) { sample = default(EyeGeometrySample); return EyeGeometryDecodeStatus.Malformed; }
            return EyeGeometryDecodeStatus.Valid;
        }

        private static bool IsValid(EyeGeometrySample s)
        {
            if (((uint)s.Flags & ~1023u) != 0 || s.Phase > 1 || s.Session <= 0
                || !Finite(s.ReadQuestMs) || s.ReadQuestMs <= 0 || !Finite(s.ReadOvrSeconds)
                || !Finite(s.PoseOvrSeconds) || !Confidence(s.LeftConfidence) || !Confidence(s.RightConfidence)
                || !Confidence(s.MinimumHitConfidence) || !Finite(s.MaxDistance) || s.MaxDistance <= 0
                || !Finite(s.WorldScale) || !Finite(s.LeftOrigin) || !Finite(s.LeftDirection)
                || !Finite(s.RightOrigin) || !Finite(s.RightDirection) || !Finite(s.CombinedOrigin)
                || !Finite(s.CombinedDirection) || !Finite(s.HitPoint) || !Finite(s.HitDistance)) return false;
            if (s.Has(EyeGeometryFlags.Timing) && (!s.Has(EyeGeometryFlags.SdkRead)
                || s.ReadOvrSeconds <= 0 || s.PoseOvrSeconds <= 0 || !Finite(s.PoseQuestMs))) return false;
            if ((s.Has(EyeGeometryFlags.LeftSdkValid) || s.Has(EyeGeometryFlags.RightSdkValid)) && !s.Has(EyeGeometryFlags.SdkRead)) return false;
            if (s.Has(EyeGeometryFlags.LeftRay) && (!s.Has(EyeGeometryFlags.LeftSdkValid) || !s.Has(EyeGeometryFlags.WorldTransform) || !Unit(s.LeftDirection))) return false;
            if (s.Has(EyeGeometryFlags.RightRay) && (!s.Has(EyeGeometryFlags.RightSdkValid) || !s.Has(EyeGeometryFlags.WorldTransform) || !Unit(s.RightDirection))) return false;
            if (s.Has(EyeGeometryFlags.CombinedRay) && (!s.Has(EyeGeometryFlags.LeftRay) || !s.Has(EyeGeometryFlags.RightRay) || !Unit(s.CombinedDirection))) return false;
            if (s.Has(EyeGeometryFlags.RaycastAttempted) && !s.Has(EyeGeometryFlags.CombinedRay)) return false;
            if (s.Has(EyeGeometryFlags.Hit) && (!s.Has(EyeGeometryFlags.RaycastAttempted) || s.HitDistance < 0 || s.HitDistance > s.MaxDistance)) return false;
            return true;
        }

        public static bool Finite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
        public static bool Finite(Vector3 v) => Finite(v.x) && Finite(v.y) && Finite(v.z);
        private static bool Confidence(float v) => Finite(v) && v >= 0 && v <= 1;
        private static bool Unit(Vector3 v) => Math.Abs(v.x * v.x + v.y * v.y + v.z * v.z - 1f) < 0.001f;

        // Appends only the new columns. Legacy prefix remains byte-for-byte in
        // its original order and retains the legacy display-point semantics.
        public static void AppendCsv(StringBuilder b, EyeGeometrySample s, EyeGeometryDecodeStatus status,
            uint packetSequence, string sampleStatus, bool clockReady, double clockDiff)
        {
            bool available = status == EyeGeometryDecodeStatus.Valid;
            Number(b, Version, available);
            Text(b, CsvStatus(status));
            CsvFormatting.Append(b.Append(','), packetSequence, provider: CultureInfo.InvariantCulture);
            if (!available)
            {
                b.Append(',', AddedColumnCount - 3);
                return;
            }
            CsvFormatting.Append(b.Append(','), s.Session, provider: CultureInfo.InvariantCulture);
            CsvFormatting.Append(b.Append(','), s.Sequence, provider: CultureInfo.InvariantCulture);
            Text(b, sampleStatus);
            CsvFormatting.Append(b.Append(','), s.Frame, provider: CultureInfo.InvariantCulture);
            Text(b, s.Phase == 0 ? "Update" : "LateUpdate");
            Number(b, s.ReadQuestMs, true, "F3");
            Number(b, s.ReadQuestMs - clockDiff, clockReady, "F3");
            Number(b, s.ReadOvrSeconds, s.ReadOvrSeconds > 0, "F9");
            bool timing = s.Has(EyeGeometryFlags.Timing);
            Number(b, s.PoseOvrSeconds, timing, "F9");
            Number(b, s.PoseQuestMs, timing, "F3");
            Number(b, s.PoseQuestMs - clockDiff, timing && clockReady, "F3");
            Number(b, (s.PoseOvrSeconds - s.ReadOvrSeconds) * 1000d, timing, "F3");
            Flag(b, timing); Flag(b, s.Has(EyeGeometryFlags.SdkRead)); Flag(b, s.Has(EyeGeometryFlags.WorldTransform));
            Flag(b, s.Has(EyeGeometryFlags.LeftSdkValid)); Number(b, s.LeftConfidence, s.Has(EyeGeometryFlags.SdkRead));
            Flag(b, s.Has(EyeGeometryFlags.RightSdkValid)); Number(b, s.RightConfidence, s.Has(EyeGeometryFlags.SdkRead));
            Number(b, s.MinimumHitConfidence);
            CsvFormatting.Append(b.Append(','), s.LayerMask, provider: CultureInfo.InvariantCulture);
            Number(b, s.MaxDistance);
            Vector(b, s.WorldScale, s.Has(EyeGeometryFlags.WorldTransform));
            Ray(b, s.LeftOrigin, s.LeftDirection, s.Has(EyeGeometryFlags.LeftRay));
            Ray(b, s.RightOrigin, s.RightDirection, s.Has(EyeGeometryFlags.RightRay));
            Ray(b, s.CombinedOrigin, s.CombinedDirection, s.Has(EyeGeometryFlags.CombinedRay));
            Flag(b, s.Has(EyeGeometryFlags.RaycastAttempted));
            bool hit = s.Has(EyeGeometryFlags.Hit);
            Flag(b, hit); Vector(b, s.HitPoint, hit); Number(b, s.HitDistance, hit);
            b.Append(',');
            if (hit) CsvFormatting.Append(b, s.ColliderInstanceId, provider: CultureInfo.InvariantCulture);
        }

        private static string CsvStatus(EyeGeometryDecodeStatus status)
        {
            switch (status)
            {
                case EyeGeometryDecodeStatus.Missing: return "Missing";
                case EyeGeometryDecodeStatus.Valid: return "Valid";
                case EyeGeometryDecodeStatus.UnsupportedVersion: return "UnsupportedVersion";
                case EyeGeometryDecodeStatus.Malformed: return "Malformed";
                default: return status.ToString();
            }
        }

        private static void Ray(StringBuilder b, Vector3 origin, Vector3 direction, bool valid)
        { Flag(b, valid); Vector(b, origin, valid); Vector(b, direction, valid); }
        private static void Vector(StringBuilder b, Vector3 v, bool valid)
        { Number(b, v.x, valid); Number(b, v.y, valid); Number(b, v.z, valid); }
        private static void Flag(StringBuilder b, bool value) => Text(b, value ? "true" : "false");
        private static void Text(StringBuilder b, string value) { b.Append(',').Append(value); }
        private static void Number(StringBuilder b, double v, bool valid = true, string format = "G9")
        { b.Append(','); if (valid && Finite(v)) CsvFormatting.Append(b, v, format, CultureInfo.InvariantCulture); }
        private static void Put(byte[] b, ref int p, ulong value, int count)
        { for (int i = 0; i < count; i++) { b[p++] = (byte)value; value >>= 8; } }
        private static ulong Get(byte[] b, ref int p, int count)
        { ulong v = 0; for (int i = 0; i < count; i++) v |= (ulong)b[p++] << (i * 8); return v; }
        private static void PutFloat(byte[] b, ref int p, float v) => Put(b, ref p, new Bits { Float = v }.UInt, 4);
        private static void PutDouble(byte[] b, ref int p, double v) => Put(b, ref p, new Bits { Double = v }.ULong, 8);
        private static float GetFloat(byte[] b, ref int p) => new Bits { UInt = (uint)Get(b, ref p, 4) }.Float;
        private static double GetDouble(byte[] b, ref int p) => new Bits { ULong = Get(b, ref p, 8) }.Double;
        private static void PutVector(byte[] b, ref int p, Vector3 v)
        { PutFloat(b, ref p, v.x); PutFloat(b, ref p, v.y); PutFloat(b, ref p, v.z); }
        private static Vector3 GetVector(byte[] b, ref int p) => new Vector3(GetFloat(b, ref p), GetFloat(b, ref p), GetFloat(b, ref p));
    }
}
