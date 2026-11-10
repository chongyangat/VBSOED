using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using GameLogic;
using MetaQuestProEyeGazeUDP;
using UnityEngine;

internal static partial class Program
{
    private static readonly string[] TimingFields = {
        "eyePoseReadTimeQuestUnixMs", "eyePoseReadTimeOvrSeconds", "eyePoseTimeOvrSeconds",
        "eyePoseTimeQuestUnixMs", "eyePoseTimeOffsetFromReadMs"
    };

    private static void GazeBufferedPacketsMatchLegacyFormatting()
    {
        var custom = (CultureInfo)CultureInfo.GetCultureInfo("en-US").Clone();
        custom.NumberFormat.NegativeSign = "minus";
        CultureInfo original = CultureInfo.CurrentCulture;
        var vectors = new Vector3?[] {
            null, new Vector3(1.2345f, -2.3455f, 0f),
            new Vector3(float.MaxValue, float.MinValue, float.Epsilon),
            new Vector3(float.NaN, float.PositiveInfinity, float.NegativeInfinity),
            new Vector3(BitConverter.Int32BitsToSingle(unchecked((int)0x80000000)), -0.00049f, -0.0005f)
        };
        var times = new[] {
            new[] { 1700000000123.25d, 123.456789012345d, 123.450000000012d, 1700000000116.46d, -6.789012333d },
            new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, double.MaxValue, double.Epsilon }
        };
        int cases = 0;
        try
        {
            foreach (CultureInfo culture in new[] { CultureInfo.GetCultureInfo("en-US"), CultureInfo.GetCultureInfo("de-DE"), CultureInfo.GetCultureInfo("fr-FR"), custom })
            {
                CultureInfo.CurrentCulture = culture;
                for (int i = 0; i < vectors.Length; i++)
                foreach (double[] timing in times)
                foreach (bool includeGeometry in new[] { false, true })
                {
                    Vector3? left = vectors[i], right = vectors[(i + 1) % vectors.Length], both = vectors[(i + 2) % vectors.Length];
                    EyeGeometrySample? geometry = includeGeometry ? Geometry(uint.MaxValue) : null;
                    int frame = i % 2 == 0 ? int.MaxValue : int.MinValue;
                    bool timingValid = i % 2 == 0;
                    var sender = MakeEncodingSender(left, right, both, timing, frame, timingValid, geometry);
                    string actual = null;
                    RunEncodingSender(sender, 1, (bytes, count) => actual = Encoding.UTF8.GetString(bytes, 0, count));
                    string expected = LegacyWirePacket(left, right, both, timing, frame, timingValid, geometry);
                    if (includeGeometry)
                        actual = actual.Replace(",\"sceneLoadEpoch\":-1,", ",");
                    Equal(expected, actual, "Byte-equivalent former serializer: " + culture.Name + "/" + i + "/" + includeGeometry);
                    cases++;
                }
            }
        }
        finally { CultureInfo.CurrentCulture = original; }
        Console.WriteLine("INFO Exact legacy JSON comparison: " + cases + " packets, including nonfinite/missing vectors and timing.");
    }

    // Independent former formatting recipe. This deliberately does not call the
    // production TryFormat/JSON helpers or new geometry encoding implementation.
    private static string LegacyWirePacket(Vector3? left, Vector3? right, Vector3? both,
        double[] timing, int frame, bool valid, EyeGeometrySample? geometry)
    {
        var b = new StringBuilder("{\"sequence\":1,");
        LegacyEye(b, "isLeftEyeValid", "leftEyeGazePos", left);
        LegacyEye(b, "isRightEyeValid", "rightEyeGazePos", right);
        LegacyEye(b, "isDoubleEyesValid", "doubleEyesGazePos", both);
        b.Append($"\"timeStamp\":{(long)1700000000130},");
        for (int i = 0; i < TimingFields.Length; i++)
        {
            b.Append('"').Append(TimingFields[i]).Append("\":");
            b.Append(double.IsNaN(timing[i]) || double.IsInfinity(timing[i]) ? "0" : timing[i].ToString("R", CultureInfo.InvariantCulture));
            if (i != TimingFields.Length - 1) b.Append(',');
        }
        b.Append($",\"eyePoseUnityFrame\":{frame},");
        b.Append($"\"eyePoseTimingValid\":{(valid ? "true" : "false")}");
        if (geometry.HasValue) b.Append(",\"eyeGeometryV1\":\"").Append(LegacyGeometryBase64(geometry.Value)).Append('"');
        return b.Append('}').ToString();
    }

    private static void LegacyEye(StringBuilder b, string validName, string positionName, Vector3? position)
    {
        b.Append($"\"{validName}\":{(position.HasValue ? "true" : "false")},");
        if (position.HasValue)
            b.Append('"').Append(positionName).Append("\":\"").AppendFormat(CultureInfo.InvariantCulture,
                "{0:F3},{1:F3},{2:F3}\",", position.Value.x, position.Value.y, position.Value.z);
        else b.Append('"').Append(positionName).Append("\":\"(0,0,0)\",");
    }

    private static GameLogic.GazeDataSender MakeEncodingSender(Vector3? left, Vector3? right, Vector3? both,
        double[] timing, int frame, bool valid, EyeGeometrySample? geometry)
    {
        var sender = new GameLogic.GazeDataSender { udpSendRate = 0f };
        SetSenderField(sender, "m_LeftEyeGazePosition", left);
        SetSenderField(sender, "m_RightEyeGazePosition", right);
        SetSenderField(sender, "m_DoubleEyesGazePosition", both);
        for (int i = 0; i < TimingFields.Length; i++)
            SetSenderField(sender, "m_" + char.ToUpperInvariant(TimingFields[i][0]) + TimingFields[i].Substring(1), timing[i]);
        SetSenderField(sender, "m_EyePoseUnityFrame", frame);
        SetSenderField(sender, "m_EyePoseTimingValid", valid);
        if (geometry.HasValue) SetSenderField(sender, "m_GeometrySample", geometry.Value);
        SetSenderField(sender, "m_HasGeometrySample", geometry.HasValue);
        return sender;
    }

    private static void SetSenderField(GameLogic.GazeDataSender sender, string name, object value) =>
        typeof(GameLogic.GazeDataSender).GetField(name, PrivateInstance).SetValue(sender, value);

    private static long RunEncodingSender(GameLogic.GazeDataSender sender, int packets, Action<byte[], int> onSend = null)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        FieldInfo socketField = typeof(UDP).GetField("socket", PrivateInstance);
        socketField.SetValue(UDPManager.Instance.udp, socket);
        Action run = (Action)Delegate.CreateDelegate(typeof(Action), sender,
            typeof(GameLogic.GazeDataSender).GetMethod("SendDataThread", PrivateInstance));
        int sends = 0;
        UDPManager.Instance.TestSendBytes = (bytes, count) => { onSend?.Invoke(bytes, count); sends++; return count; };
        // Reflection happens only once at the end, not per measured packet.
        Action<float> stop = frequency => { if (sends == packets) SetSenderField(sender, "m_IsRunning", false); };
        GameLogic.GazeDataSender.OnGazeSendFrequencyUpdated += stop;
        SetSenderField(sender, "m_IsRunning", true);
        try
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            run();
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Equal(packets, sends, "One packet per original loop iteration");
            return bytes;
        }
        finally
        {
            GameLogic.GazeDataSender.OnGazeSendFrequencyUpdated -= stop;
            UDPManager.Instance.TestSendBytes = null;
            socketField.SetValue(UDPManager.Instance.udp, null);
        }
    }

    private static void GazeBufferedUtf8GrowthAndReusePreservesBytes()
    {
        var sender = new GameLogic.GazeDataSender();
        var builder = (StringBuilder)typeof(GameLogic.GazeDataSender).GetField("m_JsonBuilder", PrivateInstance).GetValue(sender);
        var encode = (Func<int>)Delegate.CreateDelegate(typeof(Func<int>), sender,
            typeof(GameLogic.GazeDataSender).GetMethod("EncodeJsonToUtf8", PrivateInstance));
        foreach (string message in new[] { "short", new string('中', 5000) + "😀\ud800", "tiny", "", "é\r\n" })
        {
            builder.Clear().Append(message);
            int count = encode();
            var bytes = (byte[])typeof(GameLogic.GazeDataSender).GetField("m_JsonUtf8", PrivateInstance).GetValue(sender);
            Check(Encoding.UTF8.GetBytes(message).SequenceEqual(bytes.Take(count)), "Growth/shrink preserves UTF-8 bytes and replacement behavior");
        }
    }

    private static void GazeGeometryBufferedBase64MatchesBinaryReference()
    {
        var buffer = new byte[EyeGeometryCodec.PacketSize];
        var characters = new char[256];
        for (int i = 0; i < 32; i++)
        {
            var sample = Geometry(unchecked((uint)(i * 123456789)));
            sample.Frame = i - 16;
            sample.LeftOrigin.x = BitConverter.Int32BitsToSingle(unchecked((int)(0x7fc00000u + (uint)i)));
            sample.RightOrigin.y = i % 2 == 0 ? float.PositiveInfinity : float.NegativeInfinity;
            sample.HitPoint.z = BitConverter.Int32BitsToSingle(unchecked((int)0x80000000));
            sample.PoseOvrSeconds = BitConverter.Int64BitsToDouble(unchecked((long)(0x7ff8000000000000ul + (ulong)i)));
            string expected = LegacyGeometryBase64(sample);
            Equal(expected, EyeGeometryCodec.Encode(sample, buffer), "Original string codec remains compatible");
            int count = EyeGeometryCodec.Encode(sample, buffer, characters);
            Equal(228, count, "Fixed Base64 size");
            Equal(expected, new string(characters, 0, count), "Bit-exact binary block including NaN payload and negative zero");
        }
    }

    private static string LegacyGeometryBase64(EyeGeometrySample s)
    {
        using var memory = new MemoryStream();
        using var w = new BinaryWriter(memory);
        w.Write((byte)1); w.Write((uint)s.Flags); w.Write(s.Sequence); w.Write(s.Session); w.Write(s.Frame); w.Write(s.Phase);
        w.Write(s.ReadQuestMs); w.Write(s.ReadOvrSeconds); w.Write(s.PoseOvrSeconds);
        w.Write(s.LeftConfidence); w.Write(s.RightConfidence); w.Write(s.MinimumHitConfidence);
        w.Write(s.LayerMask); w.Write(s.MaxDistance);
        foreach (Vector3 v in new[] { s.WorldScale, s.LeftOrigin, s.LeftDirection, s.RightOrigin, s.RightDirection, s.CombinedOrigin, s.CombinedDirection, s.HitPoint })
        { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
        w.Write(s.HitDistance); w.Write(s.ColliderInstanceId);
        return Convert.ToBase64String(memory.ToArray());
    }

    private static void GazeBufferedSenderAllocationsStayBounded()
    {
        using var culture = new TestCulture("en-US");
        var timing = new[] { 1700000000123.25d, 100.25d, 100.24d, 1700000000113.25d, -10d };
        var vector = new Vector3(1.25f, -2.5f, 3.75f);
        var sender = MakeEncodingSender(vector, vector, vector, timing, 123, true, Geometry());
        RunEncodingSender(sender, 128);
        long actual = RunEncodingSender(sender, 4096);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 4096; i++)
        {
            string text = LegacyWirePacket(vector, vector, vector, timing, 123, true, Geometry());
            GC.KeepAlive(Encoding.UTF8.GetBytes(text));
        }
        long legacy = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(actual < 4096, "Warmed encode/send loop should not allocate per packet: " + actual + " bytes");
        Check(legacy > 4096 * 1000, "Allocating reference must be a positive allocation control");
        Console.WriteLine("INFO .NET 9 host only, 4096 warmed send-loop packets: " + actual +
            " managed bytes; allocating reference=" + legacy +
            ". The independent BinaryWriter reference is not a former-runtime allocation baseline; Socket/SDK/Unity/IL2CPP performance is not measured.");
    }
}
