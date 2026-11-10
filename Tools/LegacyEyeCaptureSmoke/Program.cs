using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GameLogic;
using GameMain;
using MetaQuestProEyeGazeUDP;
using UnityEngine;
using UnityEngine.Events;

internal static partial class Program
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    // Exact 682ceb17 header text: test deliberately does not borrow the new recorder constant.
    private const string LegacyHeader =
        "编号,日期,时间,额中x,y,z,左眼x,y,z,右眼x,y,z,头显位置x,y,z,头显朝向x,y,z," +
        "眼动API读取时刻-Quest本地Unix(ms),眼动API读取时刻-PC时钟域(ms)," +
        "眼动API读取时刻-OVR单调时钟(s),眼动姿态表达时刻-OVR单调时钟(s)," +
        "眼动姿态表达时刻-Quest本地估算(ms),眼动姿态表达时刻-PC时钟域估算(ms)," +
        "眼动姿态表达相对API读取(ms),QuestUnity帧,眼动时间有效," +
        "UDP发送时刻-Quest本地Unix(ms),UDP发送时刻-PC时钟域(ms)," +
        "时钟同步有效,时钟同步状态,时钟偏移VR减PC(ms),同步RTT(ms)," +
        "同步年龄(ms),偏移不确定度上界(ms),同步样本数";

    private static string RepositoryRoot;
    private static string ExtendedHeader => LegacyHeader + "," + EyeGeometryCodec.CsvHeader + ",sceneLoadEpoch";

    private static int Main(string[] args)
    {
        RepositoryRoot = FindRepositoryRoot();
        var tests = new (string name, Action run)[]
        {
            (nameof(EmptyRecordingHasExactLegacyHeader), EmptyRecordingHasExactLegacyHeader),
            (nameof(SingleDeliveryAndRepeatedSamplesRemainDistinct), SingleDeliveryAndRepeatedSamplesRemainDistinct),
            (nameof(StopDrainsAndSessionsDoNotMix), StopDrainsAndSessionsDoNotMix),
            (nameof(ConcurrentStopWritesEveryAcceptedRow), ConcurrentStopWritesEveryAcceptedRow),
            (nameof(ConcurrentHmdSnapshotNeverTears), ConcurrentHmdSnapshotNeverTears),
            (nameof(DtoAndClockSnapshotsRemainReadTimeValues), DtoAndClockSnapshotsRemainReadTimeValues),
            (nameof(InvariantVectorsRejectMalformedWithoutLosingOtherEyes), InvariantVectorsRejectMalformedWithoutLosingOtherEyes),
            (nameof(QuestSenderPreservesInvariantLegacyPayload), QuestSenderPreservesInvariantLegacyPayload),
            (nameof(GazeBufferedPacketsMatchLegacyFormatting), GazeBufferedPacketsMatchLegacyFormatting),
            (nameof(GazeBufferedUtf8GrowthAndReusePreservesBytes), GazeBufferedUtf8GrowthAndReusePreservesBytes),
            (nameof(GazeGeometryBufferedBase64MatchesBinaryReference), GazeGeometryBufferedBase64MatchesBinaryReference),
            (nameof(GazeBufferedSenderAllocationsStayBounded), GazeBufferedSenderAllocationsStayBounded),
            (nameof(InvalidTimingKeepsLegacyMissingValues), InvalidTimingKeepsLegacyMissingValues),
            (nameof(FailedStartDoesNotAcceptOrDamageNextSession), FailedStartDoesNotAcceptOrDamageNextSession),
            (nameof(DisableDrainsAndStartSwitchKeepsItsOriginalPath), DisableDrainsAndStartSwitchKeepsItsOriginalPath),
            (nameof(QueueOverflowIsExplicitAndAcceptedRowsStillDrain), QueueOverflowIsExplicitAndAcceptedRowsStillDrain),
            (nameof(WriterFailureIsExplicitAndNextSessionCanRecover), WriterFailureIsExplicitAndNextSessionCanRecover),
            (nameof(ConcurrentUdpSendsPreserveMessages), ConcurrentUdpSendsPreserveMessages),
            (nameof(LegacyAnalysisAndClockSourcesAreUnchanged), LegacyAnalysisAndClockSourcesAreUnchanged),
            (nameof(LauncherSavesOnceAndCollectorKeepsOnlyRawEyeOutput), LauncherSavesOnceAndCollectorKeepsOnlyRawEyeOutput),
            (nameof(GeometryCodecRoundTripsExactFloatBits), GeometryCodecRoundTripsExactFloatBits),
            (nameof(GeometryCodecRejectsMalformedAndUnsupportedPayloads), GeometryCodecRejectsMalformedAndUnsupportedPayloads),
            (nameof(GeometryCsvSeparatesTrueHitFromLegacyDisplayPoint), GeometryCsvSeparatesTrueHitFromLegacyDisplayPoint),
            (nameof(GeometryCsvRetainsMissInvalidAndMissingPacketDistinctions), GeometryCsvRetainsMissInvalidAndMissingPacketDistinctions),
            (nameof(GeometryCsvMarksRepeatAndOutOfOrderWithoutDroppingRows), GeometryCsvMarksRepeatAndOutOfOrderWithoutDroppingRows),
            (nameof(GeometryRecorderRefusesLegacyHeaderWithoutChangingFile), GeometryRecorderRefusesLegacyHeaderWithoutChangingFile),
            (nameof(GeometrySenderPayloadIsInvariantAndWithinBudget), GeometrySenderPayloadIsInvariantAndWithinBudget),
            (nameof(GeometryCaptureUsesSameSdkReadAndIndependentEyeRays), GeometryCaptureUsesSameSdkReadAndIndependentEyeRays),
            (nameof(CalibrationHookCopiesEachScientificFrameIncludingInvalid), CalibrationHookCopiesEachScientificFrameIncludingInvalid),
            (nameof(GeometryLateUpdateCapturesMissAndInvalidFrames), GeometryLateUpdateCapturesMissAndInvalidFrames),
            (nameof(GeometryLowConfidenceAndInvalidEyeDoNotInventHits), GeometryLowConfidenceAndInvalidEyeDoNotInventHits)
        };
        int passed = 0, failed = 0;
        foreach (var test in tests)
        {
            if (args.Length != 0 && !test.name.Contains(args[0], StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                OVRPlugin.Reset();
                Physics.Reset();
                test.run();
                Console.WriteLine("PASS " + test.name);
                passed++;
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine("FAIL " + test.name + ": " + (exception.InnerException ?? exception));
                failed++;
            }
        }
        Console.WriteLine($"Legacy eye capture smoke: {passed} passed, {failed} failed.");
        Console.WriteLine("Real recorder/receiver/UDP/DTO, .NET file and thread code. Unity lifecycle, JSON adapter, monitoring and clock service are stubbed. This is not a Quest, native-DLL, Unity frame or network-loss/performance validation.");
        return passed > 0 && failed == 0 ? 0 : 1;
    }

    private static void EmptyRecordingHasExactLegacyHeader()
    {
        using var files = new TestFiles();
        using var session = new Recorder();
        string path = files.PathFor("empty.csv");
        session.Start(path);
        Check(File.Exists(path), "Header must exist before Start returns for scheme-file registration.");
        // Windows readers of an active writer must share its existing write access.
        using (var read = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var reader = new StreamReader(read))
            Equal(ExtendedHeader + Environment.NewLine, reader.ReadToEnd(), "Header is flushed before accepting samples");
        Equal(36, LegacyHeader.Split(',').Length, "Legacy schema width");
        Equal(93, ExtendedHeader.Split(',').Length, "Append-only schema width");
        session.Stop();
        Equal(0L, session.Count("AcceptedRowCount"), "Empty accepted");
        Equal(0L, session.Count("WrittenRowCount"), "Empty written");
        Equal(1, File.ReadAllLines(path).Length, "Empty recording must be header only");
        Check(!session.IsRecording, "Stop must close admissions.");
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    private static void SingleDeliveryAndRepeatedSamplesRemainDistinct()
    {
        using var culture = new TestCulture("de-DE");
        using var files = new TestFiles();
        using var session = new Recorder();
        string path = files.PathFor("once.csv");
        session.Start(path);
        var packet = Packet(7);
        var vector = new Vector3(1.25f, -2.5f, 3.75f);
        session.Saver.OnRecieved(packet, vector, null, vector);
        // Same sensor/UDP values delivered twice are still two accepted rows. The
        // duplicate Unity event binding is removed at the scene, not hidden by dedup.
        session.Saver.OnRecieved(packet, vector, null, vector);
        session.Stop();
        string[][] rows = ReadRows(path);
        Equal(2, rows.Length, "Two explicit callbacks must yield exactly two rows");
        for (int index = 0; index < rows.Length; index++)
        {
            Equal(index.ToString(CultureInfo.InvariantCulture), rows[index][0], "Point index");
            Equal("1.25", rows[index][3], "Invariant combined x");
            Equal("-2.5", rows[index][4], "Invariant combined y");
            Equal("3.75", rows[index][5], "Invariant combined z");
            Equal("--", rows[index][9], "Unavailable right eye sentinel");
        }
        Equal(2L, session.Count("AcceptedRowCount"), "Accepted callbacks");
        Equal(2L, session.Count("FlushedRowCount"), "Confirmed flush count");
        session.Saver.OnRecieved(Packet(8), null, null, vector);
        Equal(3, File.ReadAllLines(path).Length, "Late callback after stop must not append");
    }

    private static void StopDrainsAndSessionsDoNotMix()
    {
        using var files = new TestFiles();
        using var session = new Recorder();
        string first = files.PathFor("first.csv"), second = files.PathFor("second.csv");
        session.Start(first);
        Parallel.For(0, 2048, sample => session.Saver.OnRecieved(Packet(sample), null, null,
            new Vector3(sample, 1f, 2f)));
        session.Stop();
        string[][] rows = ReadRows(first);
        Equal(2048, rows.Length, "Stop must drain accepted queue");
        Equal(2048L, session.Count("AcceptedRowCount"), "First-session accepted");
        Equal(2048L, session.Count("WrittenRowCount"), "First-session written");
        Equal(2048L, session.Count("FlushedRowCount"), "First-session flushed");
        Equal(2048, rows.Select(row => row[3]).Distinct().Count(), "No duplicated or omitted concurrent payloads");
        for (int index = 0; index < rows.Length; index++)
            Equal(index.ToString(CultureInfo.InvariantCulture), rows[index][0], "Queue index ordering");
        byte[] frozenFirst = File.ReadAllBytes(first);
        session.Start(second);
        session.Saver.OnRecieved(Packet(9000), null, null, new Vector3(9000f, 0f, 0f));
        session.Stop();
        Equal(1, ReadRows(second).Length, "Next session row count");
        Equal("0", ReadRows(second)[0][0], "Next session resets index");
        Check(frozenFirst.SequenceEqual(File.ReadAllBytes(first)), "Old session file must not change.");
        Equal(1L, session.Count("AcceptedRowCount"), "Counters reset per session");
        Check(string.IsNullOrEmpty(session.Error), "Normal session error: " + session.Error);
    }

    private static void ConcurrentStopWritesEveryAcceptedRow()
    {
        using var files = new TestFiles();
        using var session = new Recorder();
        string path = files.PathFor("concurrent-stop.csv");
        session.Start(path);
        using var begin = new ManualResetEventSlim(false);
        Task[] producers = Enumerable.Range(0, 4).Select(producer => Task.Run(() =>
        {
            begin.Wait();
            for (int sample = 0; sample < 1500; sample++)
            {
                int id = producer * 1500 + sample;
                session.Saver.OnRecieved(Packet(id), null, null, new Vector3(id, 0f, 0f));
            }
        })).ToArray();
        begin.Set();
        Check(SpinWait.SpinUntil(() => session.Count("AcceptedRowCount") >= 100, 5000), "No producer progress.");
        session.Stop();
        Task.WaitAll(producers);
        long accepted = session.Count("AcceptedRowCount");
        Equal(accepted, session.Count("WrittenRowCount"), "Every accepted row written after racing Stop");
        Equal(accepted, session.Count("FlushedRowCount"), "Every accepted row flushed after racing Stop");
        Equal(accepted, (long)ReadRows(path).Length, "CSV row accounting");
        Check(!session.IsRecording, "Recording remains stopped after producers exit.");
        Check(string.IsNullOrEmpty(session.Error), "Unexpected recorder error: " + session.Error);
    }

    private static void ConcurrentHmdSnapshotNeverTears()
    {
        using var files = new TestFiles();
        using var session = new Recorder();
        string path = files.PathFor("hmd.csv");
        session.Start(path);
        session.UpdateHmd(0f);
        using var stop = new CancellationTokenSource();
        Task updater = Task.Run(() =>
        {
            for (int index = 1; !stop.IsCancellationRequested; index = index == 2000 ? 1 : index + 1)
                session.UpdateHmd(index);
        });
        try
        {
            Parallel.For(0, 2000, sample => session.Saver.OnRecieved(Packet(sample), null, null, Vector3.one));
        }
        finally
        {
            stop.Cancel();
            updater.GetAwaiter().GetResult();
        }
        session.Stop();
        foreach (string[] row in ReadRows(path))
        {
            double x = Number(row[12]);
            Equal(x, Number(row[13]), "HMD position y belongs to same snapshot");
            Equal(x, Number(row[14]), "HMD position z belongs to same snapshot");
            Equal(x + 1000d, Number(row[15]), "HMD rotation belongs to same update as position");
            Equal(x + 1000d, Number(row[16]), "HMD rotation y");
            Equal(x + 1000d, Number(row[17]), "HMD rotation z");
        }
    }

    private static void DtoAndClockSnapshotsRemainReadTimeValues()
    {
        using var files = new TestFiles();
        using var session = new Recorder();
        string path = files.PathFor("snapshot.csv");
        session.Start(path);
        var packet = Packet(17);
        UDPClockSync.SetSnapshot(new UDPClockSync.ClockSyncSnapshot(true, 25.5d));
        double expectedQuest = packet.eyePoseReadTimeQuestUnixMs;
        for (int index = 0; index < 1024; index++)
            session.Saver.OnRecieved(packet, Vector3.one, Vector3.one, Vector3.one);
        packet.eyePoseReadTimeQuestUnixMs = 999d;
        packet.eyePoseTimeQuestUnixMs = 999d;
        packet.eyePoseUnityFrame = -123;
        packet.eyePoseTimingValid = false;
        packet.timeStamp = 0;
        UDPClockSync.SetSnapshot(new UDPClockSync.ClockSyncSnapshot(true, 900d));
        session.Stop();
        foreach (string[] row in ReadRows(path))
        {
            Equal(expectedQuest, Number(row[18]), "Copied Quest API-read timestamp");
            Equal(expectedQuest - 25.5d, Number(row[19]), "Mapping snapshot captured at callback, not disk write");
            Equal("17", row[25], "DTO frame copied");
            Equal("true", row[26], "DTO validity copied");
            Equal(25.5d, Number(row[31]), "Recorded offset snapshot");
        }
    }

    private static void InvariantVectorsRejectMalformedWithoutLosingOtherEyes()
    {
        using var culture = new TestCulture("de-DE");
        var receiver = new GazeDataReceiver();
        Vector3? parsed = (Vector3?)Invoke(receiver, "GetGazePoint", true, "(1.25, -2.50, 3e-2)");
        Check(parsed.HasValue, "Invariant vector must parse under de-DE.");
        Equal(1.25f, parsed.Value.x, "Invariant decimal");
        Equal(-2.5f, parsed.Value.y, "Negative decimal");
        Equal(0.03f, parsed.Value.z, "Exponent notation");
        foreach (string malformed in new[] { null, "", "1,2", "1,2,3,4", "NaN,2,3", "Infinity,2,3", "1,not-a-number,3" })
            Check(Invoke(receiver, "GetGazePoint", true, malformed) == null, "Malformed vector must yield null: " + malformed);
        Check(Invoke(receiver, "GetGazePoint", false, "1,2,3") == null, "Invalid SDK flag must remain missing.");

        receiver.OnReceivedGazePoint = new UnityEvent<GazeNetData, Vector3?, Vector3?, Vector3?>();
        receiver.OnReceivedGazePointInUpdate = new UnityEvent<GazeNetData, Vector3?, Vector3?, Vector3?>();
        int callbackCount = 0, updateCount = 0;
        receiver.OnReceivedGazePoint.AddListener((data, left, right, both) =>
        {
            callbackCount++;
            Check(!left.HasValue, "Only malformed eye is missing.");
            Check(right.HasValue && both.HasValue, "Other valid eyes must remain available.");
            Equal(4.5f, right.Value.x, "Valid second eye survives malformed first eye");
        });
        receiver.OnReceivedGazePointInUpdate.AddListener((data, left, right, both) => updateCount++);
        var packet = Packet(1);
        packet.isLeftEyeValid = packet.isRightEyeValid = packet.isDoubleEyesValid = true;
        packet.leftEyeGazePos = "NaN,2,3";
        packet.rightEyeGazePos = "4.5,6.5,7.5";
        packet.doubleEyesGazePos = "1.5,2.5,3.5";
        Invoke(receiver, "ProcessReceivedData", JsonUtility.ToJson(packet), 1700000000200d);
        Invoke(receiver, "Update");
        Equal(1, callbackCount, "One receive callback per packet");
        Equal(1, updateCount, "Legacy native/display Update path remains active");
    }

    private static void InvalidTimingKeepsLegacyMissingValues()
    {
        using var files = new TestFiles();
        using var session = new Recorder();
        string path = files.PathFor("invalid.csv");
        session.Start(path);
        UDPClockSync.SetSnapshot(new UDPClockSync.ClockSyncSnapshot(false, double.NaN));
        var packet = Packet(1);
        packet.eyePoseTimingValid = false;
        packet.timeStamp = 0;
        session.Saver.OnRecieved(packet, null, null, null);
        session.Stop();
        string[] row = ReadRows(path).Single();
        for (int index = 3; index < 18; index++) Equal("--", row[index], "Original missing-vector sentinel");
        for (int index = 18; index < 25; index++) Equal(string.Empty, row[index], "Unavailable timing stays blank");
        Equal("false", row[26], "No invented timing validity");
        Equal(string.Empty, row[27], "Unavailable UDP send timestamp");
        Equal(string.Empty, row[28], "No invented PC timestamp");
        Equal("false", row[29], "No invented sync readiness");
    }

    private static void QuestSenderPreservesInvariantLegacyPayload()
    {
        string english = CaptureQuestSend("en-US");
        string german = CaptureQuestSend("de-DE");
        Equal(english, german, "Legacy Quest JSON must not depend on OS decimal separator");
        GazeNetData packet = JsonUtility.FromJson<GazeNetData>(german);
        Equal("1.250,-2.500,3.750", packet.leftEyeGazePos, "Left eye keeps exactly F3 legacy precision");
        Equal("4.250,5.500,6.750", packet.rightEyeGazePos, "Right eye invariant F3");
        Equal("7.250,8.500,9.750", packet.doubleEyesGazePos, "Combined eye invariant F3");
        Check(packet.isLeftEyeValid && packet.isRightEyeValid && packet.isDoubleEyesValid, "Legacy validity semantics retained");
        Equal(1u, packet.sequence, "Legacy sequence starts at 1");
        Equal(1700000000130L, packet.timeStamp, "Unchanged local Quest UDP-send time field");
    }

    private static string CaptureQuestSend(string cultureName, EyeGeometrySample? geometry = null, Vector3? legacyOverride = null)
    {
        using var culture = new TestCulture(cultureName);
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        FieldInfo socketField = typeof(UDP).GetField("socket", PrivateInstance);
        socketField.SetValue(UDPManager.Instance.udp, socket);
        var sender = new GameLogic.GazeDataSender { udpSendRate = 0.001f };
        typeof(GameLogic.GazeDataSender).GetField("m_LeftEyeGazePosition", PrivateInstance)
            .SetValue(sender, legacyOverride ?? new Vector3(1.25f, -2.5f, 3.75f));
        typeof(GameLogic.GazeDataSender).GetField("m_RightEyeGazePosition", PrivateInstance)
            .SetValue(sender, legacyOverride ?? new Vector3(4.25f, 5.5f, 6.75f));
        typeof(GameLogic.GazeDataSender).GetField("m_DoubleEyesGazePosition", PrivateInstance)
            .SetValue(sender, legacyOverride ?? new Vector3(7.25f, 8.5f, 9.75f));
        FieldInfo running = typeof(GameLogic.GazeDataSender).GetField("m_IsRunning", PrivateInstance);
        if (geometry.HasValue)
        {
            typeof(GameLogic.GazeDataSender).GetField("m_GeometrySample", PrivateInstance).SetValue(sender, geometry.Value);
            typeof(GameLogic.GazeDataSender).GetField("m_HasGeometrySample", PrivateInstance).SetValue(sender, true);
            typeof(GameLogic.GazeDataSender).GetField("m_EyePoseReadTimeQuestUnixMs", PrivateInstance).SetValue(sender, geometry.Value.ReadQuestMs);
            typeof(GameLogic.GazeDataSender).GetField("m_EyePoseReadTimeOvrSeconds", PrivateInstance).SetValue(sender, geometry.Value.ReadOvrSeconds);
            typeof(GameLogic.GazeDataSender).GetField("m_EyePoseTimeOvrSeconds", PrivateInstance).SetValue(sender, geometry.Value.PoseOvrSeconds);
            typeof(GameLogic.GazeDataSender).GetField("m_EyePoseTimeQuestUnixMs", PrivateInstance).SetValue(sender, geometry.Value.PoseQuestMs);
            typeof(GameLogic.GazeDataSender).GetField("m_EyePoseTimeOffsetFromReadMs", PrivateInstance).SetValue(sender, (geometry.Value.PoseOvrSeconds - geometry.Value.ReadOvrSeconds) * 1000d);
            typeof(GameLogic.GazeDataSender).GetField("m_EyePoseUnityFrame", PrivateInstance).SetValue(sender, geometry.Value.Frame);
            typeof(GameLogic.GazeDataSender).GetField("m_EyePoseTimingValid", PrivateInstance).SetValue(sender, geometry.Value.Has(EyeGeometryFlags.Timing));
        }
        running.SetValue(sender, true);
        string payload = null;
        int sendCount = 0;
        UDPManager.Instance.TestSend = text => { payload = text; sendCount++; return Encoding.UTF8.GetByteCount(text); };
        Action<float> stopAfterOne = frequency => running.SetValue(sender, false);
        GameLogic.GazeDataSender.OnGazeSendFrequencyUpdated += stopAfterOne;
        try
        {
            Invoke(sender, "SendDataThread");
            Equal(1, sendCount, "Actual send loop performs one test iteration");
            return payload;
        }
        finally
        {
            GameLogic.GazeDataSender.OnGazeSendFrequencyUpdated -= stopAfterOne;
            UDPManager.Instance.TestSend = null;
            socketField.SetValue(UDPManager.Instance.udp, null);
        }
    }

    private static void FailedStartDoesNotAcceptOrDamageNextSession()
    {
        using var files = new TestFiles();
        using var session = new Recorder();
        string blockedParent = files.PathFor("not-a-directory");
        File.WriteAllText(blockedParent, "keep");
        session.Start(Path.Combine(blockedParent, "blocked.csv"));
        Check(!session.IsRecording, "Failed open must not accept recording.");
        session.Saver.OnRecieved(Packet(1), null, null, Vector3.one);
        Equal(0L, session.Count("AcceptedRowCount"), "Failed start accepted count");
        Check(!string.IsNullOrWhiteSpace(session.Error), "Failed start must provide explicit error.");
        Equal("keep", File.ReadAllText(blockedParent), "Failed start must not alter parent file");
        string recovered = files.PathFor("recovered.csv");
        session.Start(recovered);
        session.Saver.OnRecieved(Packet(2), null, null, Vector3.one);
        session.Stop();
        Equal(1, ReadRows(recovered).Length, "Failed session cannot poison the next session");
        Check(string.IsNullOrEmpty(session.Error), "Successful retry clears prior error.");
    }

    private static void ConcurrentUdpSendsPreserveMessages()
    {
        using var receiver = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        receiver.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        receiver.ReceiveTimeout = 5000;
        receiver.ReceiveBufferSize = 1024 * 1024;
        using var senderSocket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        senderSocket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var udp = new UDP();
        typeof(UDP).GetField("socket", PrivateInstance).SetValue(udp, senderSocket);
        udp.UDPClientAddRess = "127.0.0.1";
        udp.UDPClientPort = ((IPEndPoint)receiver.LocalEndPoint).Port;
        byte[] receiveBuffer = (byte[])typeof(UDP).GetField("recvData", PrivateInstance).GetValue(udp);
        Check(receiveBuffer.Length >= 65535, "Receive datagram buffer must not truncate legacy JSON >1024B.");
        const int perThread = 100;
        var expected = new HashSet<string>(Enumerable.Range(0, perThread * 3).Select(i =>
            i.ToString(CultureInfo.InvariantCulture) + ":" + new string((char)('a' + i % 20), 1500 + i % 300)));
        Task<HashSet<string>> read = Task.Run(() =>
        {
            var actual = new HashSet<string>();
            byte[] buffer = new byte[65535];
            for (int i = 0; i < perThread * 3; i++)
            {
                int length = receiver.Receive(buffer);
                actual.Add(Encoding.UTF8.GetString(buffer, 0, length));
            }
            return actual;
        });
        Task first = Task.Run(() =>
        {
            foreach (string message in expected.Take(perThread)) udp.SocketSend(message);
        });
        Task second = Task.Run(() =>
        {
            foreach (string message in expected.Skip(perThread).Take(perThread)) udp.SocketSend(Encoding.UTF8.GetBytes(message));
        });
        Task third = Task.Run(() =>
        {
            byte[] reusable = new byte[4096];
            Array.Fill(reusable, (byte)'!');
            foreach (string message in expected.Skip(perThread * 2))
            {
                int count = Encoding.UTF8.GetBytes(message, 0, message.Length, reusable, 0);
                Equal(count, udp.SocketSend(reusable, count), "Send count excludes spare capacity");
                // Synchronous ownership contract: immediately reuse the array.
                Array.Fill(reusable, (byte)'!');
            }
        });
        Task.WaitAll(first, second, third);
        HashSet<string> received = read.GetAwaiter().GetResult();
        Check(expected.SetEquals(received), "Concurrent string/byte/counted-buffer sends must not exchange or append stale payload bytes.");
    }

    private static void DisableDrainsAndStartSwitchKeepsItsOriginalPath()
    {
        using var files = new TestFiles();
        using var session = new Recorder();
        string first = files.PathFor("switch-first.csv"), second = files.PathFor("switch-second.csv");
        session.Start(first);
        for (int i = 0; i < 1000; i++) session.Saver.OnRecieved(Packet(i), null, null, Vector3.one);
        // Start-with-a-new-path must finish the old writer before using the new path.
        session.Start(second);
        Equal(1000, ReadRows(first).Length, "Start switch drains first file under its original path");
        session.Saver.OnRecieved(Packet(2), null, null, new Vector3(2f, 2f, 2f));
        Invoke(session.Saver, "OnDisable");
        Equal(1, ReadRows(second).Length, "OnDisable drains final session");
        Check(!session.IsRecording, "OnDisable closes receive admissions");
        using var exclusive = new FileStream(second, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    private static void QueueOverflowIsExplicitAndAcceptedRowsStillDrain()
    {
        using var files = new TestFiles();
        using var session = new Recorder();
        string path = files.PathFor("overflow.csv");
        session.Start(path);
        object gate = typeof(GazeDataSaver).GetField("m_QueueLock", PrivateInstance).GetValue(session.Saver);
        // Hold the actual production admission lock so the worker cannot dequeue.
        // Same-thread callbacks re-enter this monitor; no production test hook needed.
        lock (gate)
        {
            for (int i = 0; i < 8193; i++) session.Saver.OnRecieved(Packet(i), null, null, Vector3.one);
            Equal(8192L, session.Count("AcceptedRowCount"), "Bounded queue accepts no more than capacity");
            Equal(1L, session.Count("RejectedRowCount"), "The overflow triggering callback is explicitly rejected");
            Check(!session.IsRecording, "Overflow stops recording admissions");
            Check(!string.IsNullOrWhiteSpace(session.Error), "Overflow must not silently drop samples");
        }
        session.Stop();
        Equal(8192L, session.Count("WrittenRowCount"), "Already accepted rows still write after overload");
        Equal(8192L, session.Count("FlushedRowCount"), "Already accepted rows still flush after overload");
        Equal(8192, ReadRows(path).Length, "Output retains every accepted row after overload");
    }

    private static void WriterFailureIsExplicitAndNextSessionCanRecover()
    {
        VerifyInjectedWriteFailure(false);
        VerifyInjectedWriteFailure(true);
    }

    private static void VerifyInjectedWriteFailure(bool failOnFlush)
    {
        using var files = new TestFiles();
        using var session = new Recorder();
        string path = files.PathFor("write-failure.csv");
        // Execute the real worker loop on an isolated private session. No active
        // background writer is replaced, so fault injection has no test-side race.
        Type productionSessionType = typeof(GazeDataSaver).GetNestedType("RecordingSession", BindingFlags.NonPublic);
        object productionSession = Activator.CreateInstance(productionSessionType,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new object[] { path }, null);
        productionSessionType.GetField("Writer").SetValue(productionSession, new FailingWriter(failOnFlush));
        productionSessionType.GetField("Accepting").SetValue(productionSession, true);
        typeof(GazeDataSaver).GetField("m_Session", PrivateInstance).SetValue(session.Saver, productionSession);
        session.Saver.OnRecieved(Packet(1), null, null, Vector3.one);
        productionSessionType.GetField("StopRequested").SetValue(productionSession, true);
        Invoke(session.Saver, "SaveThreadLoop", productionSession);
        Check(!session.IsRecording, "Write or flush failure must close admissions");
        session.Stop();
        Equal(1L, session.Count("AcceptedRowCount"), "Failure preserves accepted-count accounting");
        Equal(failOnFlush ? 1L : 0L, session.Count("WrittenRowCount"), "Written and flushed are separate accounting stages");
        Equal(0L, session.Count("FlushedRowCount"), "Failed row/flush cannot be claimed as flushed");
        Check(!string.IsNullOrWhiteSpace(session.Error), "I/O failure must be observable");
        string next = files.PathFor("after-write-failure.csv");
        session.Start(next);
        session.Saver.OnRecieved(Packet(2), null, null, Vector3.one);
        session.Stop();
        Equal(1, ReadRows(next).Length, "Next recording must not inherit failed queue or writer");
        Check(string.IsNullOrEmpty(session.Error), "Next successful session clears prior failure");
    }

    private static void LegacyAnalysisAndClockSourcesAreUnchanged()
    {
        string[] protectedPaths =
        {
            "Assets/Plugins/EyeTrackingNative/x86_64/EyeTrackingNative.dll",
            "Assets/GameScripts/HotFix/GameLogic/Server/IndicatorsParams/Native/NativeFixationDataModule.cs",
            "Assets/GameScripts/HotFix/GameLogic/Server/System/EyesTracking/EyesTrackingMetricsSystem.cs",
            "Packages/MetaQuestPro/EyeGaze/GetazePoint/GetGazePoint.cs",
            "Assets/GameScripts/Runtime/Network/TimeSync/UDPClockSync.cs"
        };
        foreach (string path in protectedPaths)
        {
            string baselineHash = Git("rev-parse", "682ceb17:" + path).Trim();
            string workingHash = Git("hash-object", path).Trim();
            Equal(baselineHash, workingHash, "Protected source must match 682ceb17: " + path);
        }
        // The one optional DTO string is allowed; package sender implementation
        // and every legacy DTO field/type must remain identical.
        const string dtoPath = "Packages/MetaQuestPro/EyeGaze/UDP/GazeDataSender.cs";
        string baselineDto = Git("show", "682ceb17:" + dtoPath).Replace("\r\n", "\n");
        string currentDto = File.ReadAllText(Path.Combine(RepositoryRoot, dtoPath)).Replace("\r\n", "\n");
        const string dtoBoundary = "public class GazeNetData";
        Equal(baselineDto.Substring(0, baselineDto.IndexOf(dtoBoundary, StringComparison.Ordinal)),
            currentDto.Substring(0, currentDto.IndexOf(dtoBoundary, StringComparison.Ordinal)), "Legacy package sender body remains unchanged");
        string[] baselineFields = Regex.Matches(baselineDto.Substring(baselineDto.IndexOf(dtoBoundary, StringComparison.Ordinal)),
            @"public\s+(?:uint|long|bool|string|double|int)\s+\w+\s*;").Select(match => match.Value).ToArray();
        string[] currentFields = Regex.Matches(currentDto.Substring(currentDto.IndexOf(dtoBoundary, StringComparison.Ordinal)),
            @"public\s+(?:uint|long|bool|string|double|int)\s+\w+\s*;").Select(match => match.Value)
            .Where(field => field != "public string eyeGeometryV1;" && field != "public int sceneLoadEpoch;").ToArray();
        Check(baselineFields.SequenceEqual(currentFields), "Original packet DTO field names/types/order are unchanged");
    }

    private static void LauncherSavesOnceAndCollectorKeepsOnlyRawEyeOutput()
    {
        string scene = File.ReadAllText(Path.Combine(RepositoryRoot, "Assets/Scenes/Launcher.unity"));
        int updateStart = scene.IndexOf("  OnReceivedGazePointInUpdate:", StringComparison.Ordinal);
        int receiveStart = scene.IndexOf("  OnReceivedGazePoint:", updateStart, StringComparison.Ordinal);
        Check(updateStart >= 0 && receiveStart > updateStart, "Both receiver events remain serialized.");
        string updateBlock = scene.Substring(updateStart, receiveStart - updateStart);
        Check(!updateBlock.Contains("GameLogic.GazeDataSaver", StringComparison.Ordinal), "Saver cannot subscribe to both UDP and Update events.");
        Equal(1, Regex.Matches(scene, @"m_TargetAssemblyTypeName: GameLogic\.GazeDataSaver, GameMain\.Runtime\s+m_MethodName: OnRecieved").Count,
            "Exactly one persistent saver binding");
        string receiverBlock = scene.Substring(receiveStart, Math.Min(1500, scene.Length - receiveStart));
        Check(receiverBlock.Contains("GameLogic.GazeDataSaver", StringComparison.Ordinal), "Recorder must stay bound to receive event.");
        string scheme = File.ReadAllText(Path.Combine(RepositoryRoot, "Assets/GameScripts/HotFix/GameLogic/Server/System/SchemeSys.cs"));
        foreach (string required in new[]
        {
            "GazeSavedEventArgs.Create(true, eyeTrackingFileFullPath)",
            "GazeSavedEventArgs.Create(false, savePath)",
            "OnSchemeFolderCreated(folderPath)",
            "RefreshSchemeDataFiles(m_CurrentSchemeFolderPath)"
        }) Check(scheme.Contains(required, StringComparison.Ordinal), "Preserve raw recording and actual-file manifest entry: " + required);
        Check(Regex.IsMatch(scheme, @"ExperimentSchemeDataFileCatalog\.ReconcileExisting\(\s*schemeData,\s*folderPath\s*\)"),
            "Scheme metadata must discover actual files, not promise derived output.");
        foreach (string forbidden in new[]
        {
            "gazeTrackingFileFullPath",
            "GameBase.Constant.File.GazeTrackingFile",
            "GetInterface<IActorLogicEvent_EyesTracking>().SaveStart",
            "GetInterface<IActorLogicEvent_EyesTracking>().SaveComplete"
        }) Check(!scheme.Contains(forbidden, StringComparison.Ordinal), "Collector cannot start or advertise derived Gaze output: " + forbidden);

        string registration = File.ReadAllText(Path.Combine(RepositoryRoot, "Assets/GameScripts/HotFix/GameLogic/GameApp_RegisterSystem.cs"));
        Check(!registration.Contains("AddLogicSys(EyesTrackingMetricsSystem.Instance)", StringComparison.Ordinal),
            "Retained legacy metrics implementation must not be registered by the collector.");
        foreach (string required in new[]
        {
            "AddLogicSys(MainLogicSystem.Instance)",
            "AddLogicSys(SchemeSys.Instance)",
            "AddLogicSys(TaskSystem.Instance)"
        }) Check(registration.Contains(required, StringComparison.Ordinal), "Other system registration remains: " + required);

        // Legacy imports and event contracts remain available for old recordings
        // and a deliberate future re-enable; only collection-side startup changes.
        Check(scheme.Contains("GetDataFileByType(\"GazeTracking\")", StringComparison.Ordinal),
            "Existing Gaze recordings must remain discoverable.");
        Check(File.Exists(Path.Combine(RepositoryRoot, "Assets/GameScripts/HotFix/GameLogic/Event/Gen/GroupLogic/IActorLogicEvent_EyesTracking_Gen.cs")),
            "Retain the legacy eye-analysis event contract.");
    }

    private static GazeNetData Packet(int id) => new GazeNetData
    {
        sequence = (uint)id,
        timeStamp = 1700000000130L,
        eyePoseReadTimeQuestUnixMs = 1700000000123.25d,
        eyePoseReadTimeOvrSeconds = 100.25d,
        eyePoseTimeOvrSeconds = 100.24d,
        eyePoseTimeQuestUnixMs = 1700000000113.25d,
        eyePoseTimeOffsetFromReadMs = -10d,
        eyePoseUnityFrame = id,
        eyePoseTimingValid = true
    };

    private static string[][] ReadRows(string path)
    {
        string[] lines = File.ReadAllLines(path);
        Equal(ExtendedHeader, lines[0], "Original schema prefix plus versioned append-only columns");
        Equal(LegacyHeader, string.Join(",", lines[0].Split(',').Take(36)), "First 36 column names remain exact");
        string[][] rows = lines.Skip(1).Select(line => line.Split(',')).ToArray();
        foreach (string[] row in rows) Equal(93, row.Length, "Every CSV row has 36 legacy columns, 56 geometry columns and the epoch");
        return rows;
    }
    private static double Number(string value) => double.Parse(value, CultureInfo.InvariantCulture);
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception(message + ": expected=" + expected + "; actual=" + actual);
    }
    private static object Invoke(object target, string method, params object[] args)
    {
        MethodInfo info = target.GetType().GetMethod(method, PrivateInstance);
        if (info == null) throw new MissingMethodException(target.GetType().FullName, method);
        return info.Invoke(target, args);
    }
    private static string FindRepositoryRoot()
    {
        DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Packages", "manifest.json"))) return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("Cannot locate VBSOED project root from the harness output directory.");
    }
    private static string Git(params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = RepositoryRoot, RedirectStandardOutput = true,
            RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (string argument in args) start.ArgumentList.Add(argument);
        using Process process = Process.Start(start);
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new Exception("Read-only git check failed: " + error);
        return output;
    }
    private sealed class Recorder : IDisposable
    {
        public readonly GazeDataSaver Saver = new GazeDataSaver();
        public void Start(string path)
        {
            UDPClockSync.SetSnapshot(new UDPClockSync.ClockSyncSnapshot(true, 25.5d));
            Invoke(Saver, "OnConfigured", null, new GazeSavedEventArgs { IsEnabled = true, SavePath = path });
        }
        public void Stop() => Invoke(Saver, "OnConfigured", null, new GazeSavedEventArgs { IsEnabled = false, SavePath = "not-the-csv-path.vbsoedtd" });
        public void UpdateHmd(float value) => Invoke(Saver, "UpdateHMD",
            new Vector3(value, value, value), new Vector3(value + 1000f, value + 1000f, value + 1000f));
        public long Count(string name) => Convert.ToInt64(typeof(GazeDataSaver).GetProperty(name).GetValue(Saver), CultureInfo.InvariantCulture);
        public string Error => (string)typeof(GazeDataSaver).GetProperty("LastRecordingError").GetValue(Saver);
        public bool IsRecording => (bool)typeof(GazeDataSaver).GetProperty("IsRecording").GetValue(Saver);
        public void Dispose() => Invoke(Saver, "OnDestroy");
    }
    private sealed class FailingWriter : StreamWriter
    {
        private readonly bool failOnFlush;
        public FailingWriter(bool failOnFlush) : base(new MemoryStream()) { this.failOnFlush = failOnFlush; }
        public override void WriteLine(string value)
        {
            if (!failOnFlush) throw new IOException("Injected host-test WriteLine failure.");
            base.WriteLine(value);
        }
        public override void Write(char[] buffer, int index, int count)
        {
            // The optimized recorder writes a complete line through this overload.
            // Keep write-failure injection active for both old and new paths.
            if (!failOnFlush) throw new IOException("Injected host-test Write(char[]) failure.");
            base.Write(buffer, index, count);
        }
        public override void Flush()
        {
            if (failOnFlush) throw new IOException("Injected host-test Flush failure.");
            base.Flush();
        }
    }
    private sealed class TestCulture : IDisposable
    {
        private readonly CultureInfo prior = CultureInfo.CurrentCulture;
        public TestCulture(string name) => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(name);
        public void Dispose() => CultureInfo.CurrentCulture = prior;
    }
    private sealed class TestFiles : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "VBSOED-LegacyEyeSmoke-" + Guid.NewGuid().ToString("N"));
        public TestFiles() => Directory.CreateDirectory(root);
        public string PathFor(string filename) => Path.Combine(root, filename);
        public void Dispose()
        {
            // Only this harness's uniquely named, already resolved temporary directory.
            string fullPath = Path.GetFullPath(root);
            string temporaryRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(temporaryRoot, StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(fullPath).StartsWith("VBSOED-LegacyEyeSmoke-", StringComparison.Ordinal))
                throw new InvalidOperationException("Refusing cleanup outside the allocated test directory.");
            if (Directory.Exists(fullPath)) Directory.Delete(fullPath, true);
        }
    }
}
