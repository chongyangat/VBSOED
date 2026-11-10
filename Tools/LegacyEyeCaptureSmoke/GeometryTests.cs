using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using GameLogic;
using GameMain;
using MetaQuestProEyeGazeUDP;
using UnityEngine;

internal static partial class Program
{
    private static EyeGeometrySample Geometry(uint sequence = 1) => new EyeGeometrySample
    {
        Flags = EyeGeometryFlags.SdkRead | EyeGeometryFlags.WorldTransform | EyeGeometryFlags.LeftSdkValid |
            EyeGeometryFlags.RightSdkValid | EyeGeometryFlags.LeftRay | EyeGeometryFlags.RightRay |
            EyeGeometryFlags.CombinedRay | EyeGeometryFlags.RaycastAttempted | EyeGeometryFlags.Hit | EyeGeometryFlags.Timing,
        Sequence = sequence,
        Session = 638928125012345678L,
        Frame = 123,
        Phase = 0,
        ReadQuestMs = 1700000000123.25d,
        ReadOvrSeconds = 100.25d,
        PoseOvrSeconds = 100.24d,
        LeftConfidence = 0.9f,
        RightConfidence = 0.85f,
        MinimumHitConfidence = 0.5f,
        LayerMask = 20177,
        MaxDistance = 1000f,
        WorldScale = Vector3.one,
        LeftOrigin = new Vector3(-0.03f, 0f, 0f),
        RightOrigin = new Vector3(0.03f, 0f, 0f),
        LeftDirection = Vector3.forward,
        RightDirection = Vector3.forward,
        CombinedOrigin = Vector3.zero,
        CombinedDirection = Vector3.forward,
        HitPoint = new Vector3(0f, 0f, 5f),
        HitDistance = 5f,
        ColliderInstanceId = -347
    };

    private static string EncodeGeometry(EyeGeometrySample sample) =>
        EyeGeometryCodec.Encode(sample, new byte[EyeGeometryCodec.PacketSize]);

    private static GazeNetData GeometryPacket(EyeGeometrySample sample, uint packetSequence = 50)
    {
        var packet = Packet(123);
        packet.sequence = packetSequence;
        packet.eyeGeometryV1 = EncodeGeometry(sample);
        return packet;
    }

    private static string Column(string[] row, string name)
    {
        int index = Array.IndexOf(ExtendedHeader.Split(','), name);
        Check(index >= 36, "Missing appended header: " + name);
        return row[index];
    }

    private static void GeometryCodecRoundTripsExactFloatBits()
    {
        var sample = Geometry(uint.MaxValue);
        sample.Frame = int.MaxValue;
        sample.LayerMask = int.MinValue + 1;
        sample.LeftConfidence = BitConverter.Int32BitsToSingle(0x3eaaaaab);
        sample.LeftOrigin.x = BitConverter.Int32BitsToSingle(unchecked((int)0x80000000));
        sample.RightOrigin.y = BitConverter.Int32BitsToSingle(0x00000001);
        sample.HitPoint.x = BitConverter.Int32BitsToSingle(0x3f9e0652);
        sample.ReadQuestMs = BitConverter.Int64BitsToDouble(0x4278bcfe5687b400);
        string encoded = EncodeGeometry(sample);
        Equal(228, encoded.Length, "170-byte v1 geometry payload has fixed base64 size");
        byte[] wire = Convert.FromBase64String(encoded);
        Equal(170, wire.Length, "Fixed wire record size");
        Equal((byte)1, wire[0], "Version byte");
        Equal((byte)0xff, wire[1], "Flags little-endian low byte");
        Equal((byte)3, wire[2], "Flags little-endian high byte");
        Equal(EyeGeometryDecodeStatus.Valid, EyeGeometryCodec.Decode(encoded, out EyeGeometrySample decoded), "Decode status");
        foreach (FieldInfo field in typeof(EyeGeometrySample).GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            object expected = field.GetValue(sample), actual = field.GetValue(decoded);
            if (expected is float single)
                Equal(BitConverter.SingleToInt32Bits(single), BitConverter.SingleToInt32Bits((float)actual), "Float32 bits: " + field.Name);
            else if (expected is double precise)
                Equal(BitConverter.DoubleToInt64Bits(precise), BitConverter.DoubleToInt64Bits((double)actual), "Float64 bits: " + field.Name);
            else if (expected is Vector3 vector)
                ExactVectorBits(vector, (Vector3)actual, field.Name);
            else Equal(expected, actual, "Round-trip field: " + field.Name);
        }
        Equal(encoded, EncodeGeometry(decoded), "Re-encoding must reproduce every byte");
    }

    private static void GeometryCodecRejectsMalformedAndUnsupportedPayloads()
    {
        Equal(EyeGeometryDecodeStatus.Missing, EyeGeometryCodec.Decode(null, out _), "Old peer null extension");
        Equal(EyeGeometryDecodeStatus.Missing, EyeGeometryCodec.Decode(string.Empty, out _), "Old peer empty extension");
        foreach (string invalid in new[] { "x", new string('!', 228), new string('A', 100000),
            Convert.ToBase64String(new byte[169]), Convert.ToBase64String(new byte[171]) })
            Equal(EyeGeometryDecodeStatus.Malformed, EyeGeometryCodec.Decode(invalid, out _), "Reject invalid base64 or length");
        byte[] wire = Convert.FromBase64String(EncodeGeometry(Geometry()));
        wire[0] = 99;
        Equal(EyeGeometryDecodeStatus.UnsupportedVersion, EyeGeometryCodec.Decode(Convert.ToBase64String(wire), out _), "Reject future layout without interpreting it");
        var invalidSamples = new EyeGeometrySample[8];
        for (int index = 0; index < invalidSamples.Length; index++) invalidSamples[index] = Geometry();
        invalidSamples[0].Flags = (EyeGeometryFlags)0x80000000;
        invalidSamples[1].Phase = 2;
        invalidSamples[2].Session = 0;
        invalidSamples[3].ReadQuestMs = double.NaN;
        invalidSamples[4].RightConfidence = 1.1f;
        invalidSamples[5].LeftDirection = new Vector3(0f, 0f, 3f);
        invalidSamples[6].Flags = EyeGeometryFlags.Hit;
        invalidSamples[7].HitDistance = 1001f;
        foreach (EyeGeometrySample invalid in invalidSamples)
            Equal(EyeGeometryDecodeStatus.Malformed, EyeGeometryCodec.Decode(EncodeGeometry(invalid), out _), "Reject inconsistent/non-finite decoded state");
        bool rejected = false;
        try { EyeGeometryCodec.Encode(Geometry(), new byte[169]); }
        catch (ArgumentException) { rejected = true; }
        Check(rejected, "Encoder must reject wrong scratch-buffer size");
    }

    private static void GeometryCsvSeparatesTrueHitFromLegacyDisplayPoint()
    {
        using var culture = new TestCulture("de-DE");
        using var files = new TestFiles();
        using var recorder = new Recorder();
        string path = files.PathFor("geometry.csv");
        recorder.Start(path);
        var sample = Geometry(7);
        var packet = GeometryPacket(sample, 55);
        packet.sceneLoadEpoch = 17;
        recorder.Saver.OnRecieved(packet, null, null, new Vector3(0f, 0f, 4.9f));
        // The queued extension must be the immutable value observed at receipt.
        packet.sceneLoadEpoch = 400;
        packet.eyeGeometryV1 = "changed-after-receipt";
        recorder.Stop();
        string[] row = ReadRows(path).Single();
        Equal("4.9", row[5], "Legacy display-offset point is untouched");
        Equal("5", Column(row, "EyeGeometryCombinedHitZ"), "New true hit must have no 0.1 display offset");
        Equal("Valid", Column(row, "EyeGeometryDecodeStatus"), "New packet decoded");
        Equal("55", Column(row, "EyeGeometryPacketSequence"), "UDP packet sequence recorded separately");
        Equal("7", Column(row, "EyeGeometrySampleSequence"), "Capture sequence recorded separately");
        Equal("New", Column(row, "EyeGeometrySampleStatus"), "First sample is new");
        Equal(sample.ReadQuestMs - 25.5d, Number(Column(row, "EyeGeometryReadPcUnixMs")), "Read time PC mapping uses receipt sync");
        Equal("true", Column(row, "EyeGeometryCombinedHitValid"), "True-hit validity");
        Equal("-347", Column(row, "EyeGeometryCombinedHitColliderInstanceId"), "Collider ID retains integer sign");
        Equal("17", Column(row, "sceneLoadEpoch"), "The saved epoch belongs to the enqueued geometry payload");
    }

    private static void GeometryCsvRetainsMissInvalidAndMissingPacketDistinctions()
    {
        using var files = new TestFiles();
        using var recorder = new Recorder();
        string path = files.PathFor("geometry-quality.csv");
        recorder.Start(path);
        var miss = Geometry(1);
        miss.Flags &= ~EyeGeometryFlags.Hit;
        miss.HitPoint = Vector3.zero;
        miss.HitDistance = 0;
        var transition = GeometryPacket(miss, 1);
        transition.sceneLoadEpoch = -1;
        recorder.Saver.OnRecieved(transition, null, null, Vector3.one);
        var invalid = Geometry(2);
        invalid.Flags = EyeGeometryFlags.WorldTransform;
        invalid.ReadOvrSeconds = invalid.PoseOvrSeconds = 0;
        recorder.Saver.OnRecieved(GeometryPacket(invalid, 2), null, null, Vector3.one);
        recorder.Saver.OnRecieved(Packet(3), null, null, Vector3.one);
        var malformed = Packet(4); malformed.eyeGeometryV1 = "not-base64";
        recorder.Saver.OnRecieved(malformed, null, null, Vector3.one);
        var future = Packet(5); byte[] futureBytes = Convert.FromBase64String(EncodeGeometry(Geometry(5))); futureBytes[0] = 2;
        future.eyeGeometryV1 = Convert.ToBase64String(futureBytes);
        recorder.Saver.OnRecieved(future, null, null, Vector3.one);
        recorder.Stop();
        string[][] rows = ReadRows(path);
        Equal(5, rows.Length, "No quality class silently discards legacy packet rows");
        Equal("true", Column(rows[0], "EyeGeometryCombinedRaycastAttempted"), "Miss has attempted raycast");
        Equal("false", Column(rows[0], "EyeGeometryCombinedHitValid"), "Miss is not a hit");
        Equal("0", Column(rows[0], "sceneLoadEpoch"), "Known transition is explicitly unmapped");
        Equal("", Column(rows[1], "sceneLoadEpoch"), "A V1 peer without an epoch produces a blank field");
        Equal(string.Empty, Column(rows[0], "EyeGeometryCombinedHitZ"), "Miss geometry blank, not stale hit");
        Equal("false", Column(rows[1], "EyeGeometrySdkReadSuccess"), "Invalid SDK frame distinct from raycast miss");
        Equal("false", Column(rows[1], "EyeGeometryCombinedRaycastAttempted"), "Invalid SDK frame did not cast");
        Equal(string.Empty, Column(rows[1], "EyeGeometryPosePcUnixMs"), "Invalid SDK time not invented");
        foreach (var item in new[] { (row: rows[2], status: "Missing"), (row: rows[3], status: "Malformed"), (row: rows[4], status: "UnsupportedVersion") })
        {
            Equal(item.status, Column(item.row, "EyeGeometryDecodeStatus"), "Distinct decode states");
            Equal(string.Empty, item.row[36], "Unavailable schema version blank");
            Check(item.row.Skip(39).All(string.IsNullOrEmpty), "Unavailable geometry columns remain blank, including no fake zeros/validity");
        }
    }

    private static void GeometryCsvMarksRepeatAndOutOfOrderWithoutDroppingRows()
    {
        using var files = new TestFiles();
        using var recorder = new Recorder();
        string path = files.PathFor("geometry-order.csv");
        recorder.Start(path);
        uint[] captureSequences = { 10, 10, 8, 10, 11 };
        for (int index = 0; index < captureSequences.Length; index++)
            recorder.Saver.OnRecieved(GeometryPacket(Geometry(captureSequences[index]), (uint)index + 1), null, null, Vector3.one);
        var resetSession = Geometry(1); resetSession.Session++;
        recorder.Saver.OnRecieved(GeometryPacket(resetSession, 6), null, null, Vector3.one);
        var wrap = Geometry(uint.MaxValue); wrap.Session += 2;
        recorder.Saver.OnRecieved(GeometryPacket(wrap, 7), null, null, Vector3.one);
        wrap.Sequence = 0;
        recorder.Saver.OnRecieved(GeometryPacket(wrap, 8), null, null, Vector3.one);
        recorder.Stop();
        string[][] rows = ReadRows(path);
        Equal(8, rows.Length, "Ordering annotations never delete raw packet rows");
        string[] expected = { "New", "Repeat", "OutOfOrder", "Repeat", "New", "New", "New", "New" };
        for (int index = 0; index < expected.Length; index++)
            Equal(expected[index], Column(rows[index], "EyeGeometrySampleStatus"), "Sequence classification at row " + index);
    }

    private static void GeometryRecorderRefusesLegacyHeaderWithoutChangingFile()
    {
        using var files = new TestFiles();
        using var recorder = new Recorder();
        string path = files.PathFor("existing-36-column.csv");
        byte[] original = Encoding.UTF8.GetBytes(LegacyHeader + Environment.NewLine);
        File.WriteAllBytes(path, original);
        recorder.Start(path);
        Check(!recorder.IsRecording, "Do not append 92 columns to an existing legacy header");
        Check(!string.IsNullOrWhiteSpace(recorder.Error), "Header mismatch is observable");
        recorder.Saver.OnRecieved(GeometryPacket(Geometry()), null, null, Vector3.one);
        recorder.Stop();
        Check(original.SequenceEqual(File.ReadAllBytes(path)), "Refused file remains byte-for-byte unchanged");
        Equal(0L, recorder.Count("AcceptedRowCount"), "No sample admitted under wrong schema");
    }

    private static void GeometrySenderPayloadIsInvariantAndWithinBudget()
    {
        var mapped = Geometry();
        mapped.SceneLoadEpoch = 19;
        string english = CaptureQuestSend("en-US", mapped);
        string german = CaptureQuestSend("de-DE", mapped);
        Equal(english, german, "Full legacy+geometry JSON remains locale invariant");
        var packet = JsonUtility.FromJson<GazeNetData>(english);
        Check(!string.IsNullOrEmpty(packet.eyeGeometryV1), "One optional extension string is present");
        Equal(EyeGeometryDecodeStatus.Valid, EyeGeometryCodec.Decode(packet.eyeGeometryV1, out EyeGeometrySample decoded), "Actual sender extension decodes");
        Equal(Geometry().Sequence, decoded.Sequence, "Sender captured extension payload under lock");
        Equal(19, packet.sceneLoadEpoch, "The UDP epoch comes from the buffered Unity sample");
        int bytes = Encoding.UTF8.GetByteCount(english);
        Check(bytes <= 1200, "Representative full v1 packet must remain below 1200-byte design budget; actual=" + bytes);
        Console.WriteLine("INFO Representative full legacy+geometry UDP JSON: " + bytes + " UTF-8 bytes (not a worst-case arbitrary-float guarantee).");
        Equal("1.250,-2.500,3.750", packet.leftEyeGazePos, "Legacy F3 coordinate is still present");
        foreach (Vector3 extreme in new[]
        {
            new Vector3(11558.125f, -11558.125f, 11558.125f),
            new Vector3(float.MaxValue, -float.MaxValue, float.MaxValue)
        })
        {
            string extremeEnglish = CaptureQuestSend("en-US", Geometry(), extreme);
            string extremeGerman = CaptureQuestSend("de-DE", Geometry(), extreme);
            Equal(extremeEnglish, extremeGerman, "Extreme legacy coordinates remain locale invariant");
            int extremeBytes = Encoding.UTF8.GetByteCount(extremeEnglish);
            Check(extremeBytes <= 1200, "Actual send loop must fit 1200 bytes with nine extreme F3 values; actual=" + extremeBytes);
            Console.WriteLine("INFO Extreme legacy x=" + extreme.x.ToString("G9", CultureInfo.InvariantCulture)
                + " with full geometry: " + extremeBytes + " UTF-8 bytes.");
            var extremePacket = JsonUtility.FromJson<GazeNetData>(extremeEnglish);
            Equal(EyeGeometryDecodeStatus.Valid, EyeGeometryCodec.Decode(extremePacket.eyeGeometryV1, out _), "Extreme legacy values cannot damage fixed geometry block");
        }
    }

    private static void GeometryCaptureUsesSameSdkReadAndIndependentEyeRays()
    {
        Time.frameCount = 500;
        var tracking = new Transform { position = new Vector3(10f, 20f, 30f), rotation = Yaw(90f), lossyScale = new Vector3(2f, 3f, 4f) };
        var sender = ScientificSender(tracking);
        var leftOrigin = new Vector3(-0.03f, 0.02f, 0.01f);
        var rightOrigin = new Vector3(0.03f, 0.025f, 0.015f);
        var leftRotation = Yaw(-8f); var rightRotation = Yaw(12f);
        InstallEyes(leftOrigin, leftRotation, rightOrigin, rightRotation, 0.9f, 0.85f);
        Physics.TestRaycast = (Vector3 origin, Vector3 direction, out RaycastHit hit, float distance, int mask, QueryTriggerInteraction trigger) =>
        {
            hit = new RaycastHit { point = origin + direction * 3f, distance = 3f, collider = new Collider { TestInstanceId = 77 } };
            return true;
        };
        sender.UpdateGazePosition(new Vector3(111f, 111f, 111f), new Vector3(222f, 222f, 222f), new Vector3(333f, 333f, 333f));
        Equal(1, OVRPlugin.EyeStateCalls, "Scientific geometry reuses this actual sender SDK call");
        Equal(1, Physics.RaycastCalls, "Only one extra combined raycast, no extra per-eye hit queries");
        var sample = CapturedGeometry(sender);
        NearVector(tracking.TransformPoint(leftOrigin), sample.LeftOrigin, "SDK left origin uses explicit tracking-space world transform");
        NearVector(tracking.TransformPoint(rightOrigin), sample.RightOrigin, "SDK right origin stays independent");
        NearVector(tracking.TransformVector(leftRotation * Vector3.forward).normalized, sample.LeftDirection, "Left SDK rotation not legacy fused direction");
        NearVector(tracking.TransformVector(rightRotation * Vector3.forward).normalized, sample.RightDirection, "Right SDK rotation independent");
        Check((sample.LeftDirection - sample.RightDirection).sqrMagnitude > 0.01f, "Synthetic eyes must have distinct directions");
        NearVector((sample.LeftOrigin + sample.RightOrigin) * 0.5f, sample.CombinedOrigin, "Combined midpoint origin");
        NearVector((sample.LeftDirection + sample.RightDirection).normalized, sample.CombinedDirection, "Explicit combined-ray convention");
        NearVector(sample.CombinedOrigin + sample.CombinedDirection * 3f, sample.HitPoint, "True hit has no legacy display offset");
        Equal(QueryTriggerInteraction.Ignore, Physics.LastTrigger, "Raycast policy is explicitly Ignore, not project-global trigger policy");
        Equal(20177, Physics.LastMask, "Explicit filter recorded");
        Equal(1000f, Physics.LastMaxDistance, "Explicit max distance");
        Equal(OVRPlugin.TestOvrTime, sample.ReadOvrSeconds, "Read time uses same synthetic SDK read");
        Equal(100.24d, sample.PoseOvrSeconds, "Pose time comes from returned sample");
        Equal((byte)0, sample.Phase, "Legacy Update callback phase");
        Invoke(sender, "LateUpdate");
        Equal(1, OVRPlugin.EyeStateCalls, "LateUpdate reuses same-frame Update sample without a second SDK query");
        Equal(1, Physics.RaycastCalls, "LateUpdate cannot recast same frame");
        sender.UpdateGazePosition(null, null, null);
        Equal(1, Physics.RaycastCalls, "Repeated legacy callback may read SDK again but cannot repeat geometry cast");
        Equal(sample.Sequence, CapturedGeometry(sender).Sequence, "At most one scientific capture sequence per frame");
    }

    private static void GeometryLateUpdateCapturesMissAndInvalidFrames()
    {
        Time.frameCount = 600;
        var sender = ScientificSender(new Transform());
        InstallEyes(Vector3.zero, Quaternion.identity, new Vector3(0.06f, 0f, 0f), Quaternion.identity, 0.9f, 0.9f);
        Physics.TestRaycast = Miss;
        Invoke(sender, "LateUpdate");
        var miss = CapturedGeometry(sender);
        Equal((byte)1, miss.Phase, "No legacy-hit callback still yields LateUpdate sample");
        Check(miss.Has(EyeGeometryFlags.RaycastAttempted) && !miss.Has(EyeGeometryFlags.Hit), "No-hit is an explicit fresh sample, not old hit reuse");
        Equal(1, OVRPlugin.EyeStateCalls, "One fallback SDK read");
        Invoke(sender, "LateUpdate");
        Equal(1, OVRPlugin.EyeStateCalls, "No repeated fallback query in same frame");
        Equal(1, Physics.RaycastCalls, "No repeated fallback raycast in same frame");
        Time.frameCount++;
        OVRPlugin.TestEyeState = (OVRPlugin.Step step, int frame, ref OVRPlugin.EyeGazesState state) => false;
        Invoke(sender, "LateUpdate");
        var invalid = CapturedGeometry(sender);
        Equal(miss.Sequence + 1, invalid.Sequence, "Invalid frame is represented in capture sequence");
        Check(!invalid.Has(EyeGeometryFlags.SdkRead) && !invalid.Has(EyeGeometryFlags.CombinedRay)
            && !invalid.Has(EyeGeometryFlags.Hit), "SDK-read failure does not retain old geometry flags");
        Equal(EyeGeometryDecodeStatus.Valid, EyeGeometryCodec.Decode(EncodeGeometry(invalid), out _), "Valid record of an invalid sensor read remains serializable");
        Equal(1, Physics.RaycastCalls, "Failed SDK read cannot raycast stale state");
    }

    private static void GeometryLowConfidenceAndInvalidEyeDoNotInventHits()
    {
        Time.frameCount = 700;
        var sender = ScientificSender(new Transform());
        InstallEyes(Vector3.zero, Quaternion.identity, new Vector3(0.06f, 0f, 0f), Quaternion.identity, 0.2f, 0.9f);
        Physics.TestRaycast = Miss;
        Invoke(sender, "LateUpdate");
        var lowConfidence = CapturedGeometry(sender);
        Check(lowConfidence.Has(EyeGeometryFlags.LeftRay) && lowConfidence.Has(EyeGeometryFlags.RightRay), "Low-confidence valid SDK rays remain raw observations");
        Equal(0.2f, lowConfidence.LeftConfidence, "Low confidence is recorded rather than silently dropped");
        Check(!lowConfidence.Has(EyeGeometryFlags.RaycastAttempted), "Confidence gate applies only to combined hit query");
        Equal(0, Physics.RaycastCalls, "No low-confidence raycast cost");
        Time.frameCount++;
        InstallEyes(Vector3.zero, Quaternion.identity, new Vector3(0.06f, 0f, 0f), Quaternion.identity, 0.9f, 0.9f, leftValid: false);
        Invoke(sender, "LateUpdate");
        var oneEye = CapturedGeometry(sender);
        Check(!oneEye.Has(EyeGeometryFlags.LeftSdkValid) && !oneEye.Has(EyeGeometryFlags.LeftRay)
            && oneEye.Has(EyeGeometryFlags.RightRay) && !oneEye.Has(EyeGeometryFlags.CombinedRay), "A missing eye is not fabricated from the other eye");
        Equal(0, Physics.RaycastCalls, "No binocular hit fabricated with only one valid eye");
        Time.frameCount++;
        var noRig = ScientificSender(null);
        Invoke(noRig, "LateUpdate");
        var noWorld = CapturedGeometry(noRig);
        Check(!noWorld.Has(EyeGeometryFlags.WorldTransform) && !noWorld.Has(EyeGeometryFlags.RightRay), "Missing explicit rig cannot fall back to observer camera");
    }

    private static bool Miss(Vector3 origin, Vector3 direction, out RaycastHit hit, float maxDistance, int mask, QueryTriggerInteraction trigger)
    { hit = default; return false; }

    private static GameLogic.GazeDataSender ScientificSender(Transform tracking)
    {
        var sender = new GameLogic.GazeDataSender();
        typeof(GameLogic.GazeDataSender).GetField("m_ScientificRig", PrivateInstance)
            .SetValue(sender, tracking != null ? new OVRCameraRig { trackingSpace = tracking } : null);
        Invoke(sender, "ResetScientificCapture");
        return sender;
    }

    private static EyeGeometrySample CapturedGeometry(GameLogic.GazeDataSender sender) =>
        (EyeGeometrySample)typeof(GameLogic.GazeDataSender).GetField("m_GeometrySample", PrivateInstance).GetValue(sender);

    private static Quaternion Yaw(float degrees)
    {
        float half = degrees * MathF.PI / 360f;
        return new Quaternion(0f, MathF.Sin(half), 0f, MathF.Cos(half));
    }

    private static void InstallEyes(Vector3 leftOrigin, Quaternion leftRotation, Vector3 rightOrigin,
        Quaternion rightRotation, float leftConfidence, float rightConfidence, bool leftValid = true, bool rightValid = true)
    {
        OVRPlugin.TestEyeState = (OVRPlugin.Step step, int frame, ref OVRPlugin.EyeGazesState state) =>
        {
            Equal(OVRPlugin.Step.Render, step, "Existing Step.Render contract is not silently changed");
            Equal(-1, frame, "Existing latest-frame request");
            state.EyeGazes = new[]
            {
                SyntheticEye(leftOrigin, leftRotation, leftConfidence, leftValid),
                SyntheticEye(rightOrigin, rightRotation, rightConfidence, rightValid)
            };
            state.Time = 100.24d;
            return true;
        };
    }

    private static OVRPlugin.EyeGazeState SyntheticEye(Vector3 unityOrigin, Quaternion unityRotation, float confidence, bool valid) =>
        new OVRPlugin.EyeGazeState
        {
            Confidence = confidence,
            IsValid = valid,
            Pose = new OVRPlugin.Posef
            {
                Position = new OVRPlugin.Vector3f { x = unityOrigin.x, y = unityOrigin.y, z = -unityOrigin.z },
                Orientation = new OVRPlugin.Quatf { x = -unityRotation.x, y = -unityRotation.y, z = unityRotation.z, w = unityRotation.w }
            }
        };

    private static void NearVector(Vector3 expected, Vector3 actual, string message)
    {
        Check((expected - actual).sqrMagnitude < 0.00000001f,
            message + $": expected=({expected.x},{expected.y},{expected.z}); actual=({actual.x},{actual.y},{actual.z})");
    }

    private static void ExactVectorBits(Vector3 expected, Vector3 actual, string message)
    {
        Equal(BitConverter.SingleToInt32Bits(expected.x), BitConverter.SingleToInt32Bits(actual.x), message + ".x");
        Equal(BitConverter.SingleToInt32Bits(expected.y), BitConverter.SingleToInt32Bits(actual.y), message + ".y");
        Equal(BitConverter.SingleToInt32Bits(expected.z), BitConverter.SingleToInt32Bits(actual.z), message + ".z");
    }
}
