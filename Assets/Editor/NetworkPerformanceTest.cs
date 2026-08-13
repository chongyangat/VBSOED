using System;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using GameMain;

/// <summary>
/// 网络性能监控与时钟同步的编辑器测试
///
/// 核心验证点：
/// 1. 延迟计算正确（ClockDiff + _dynamicClockOffsetMs 双层校正）
/// 2. sentTimestamp = 接收时间 - 最终延迟（不依赖 ClockDiff，始终在 PC 时钟域）
/// 3. EyeTracking 和 MoCap 有不同的时钟源，互不干扰
/// 4. CSV 发出时间和采集时间始终在同一时钟域
/// </summary>
public class NetworkPerformanceTest
{
    /// <summary>
    /// 模拟一帧数据的完整流程
    ///
    /// 关键：sentTimestamp = receiveTime - correctedDelay
    /// 这样无论 ClockDiff 是否生效、_dynamicClockOffsetMs 如何变化，
    /// sentTimestamp 始终在 PC 时钟域，CSV 发出时间与采集时间可比。
    /// </summary>
    private void SimulateFrame(
        double clockDiff,          // UDPClockSync.ClockDiff
        double vrClockOffsetMs,    // 发送端时钟相对 PC 的偏移（正=快，负=慢）
        double wifiDelayMs,        // 真实 WiFi 延迟
        bool useArrivalTime,       // 是否传入到达时间（EyeTracking 路径）
        out double rawDelay,       // 原始延迟（校正前）
        out double correctedDelay, // 最终延迟（校正后，Processed 模式）
        out double csvSendReceiveDiff, // CSV 采集时间-发出时间
        bool applyClockDiff = true  // 是否应用 ClockDiff（EyeTracking=true, MoCap=false）
    )
    {
        double pcNow = UDPClockSync.TestGetLocalTimeMsD();
        double senderNow = pcNow + vrClockOffsetMs;
        double senderSendTime = senderNow - wifiDelayMs;

        ulong frameTimestamp = (ulong)senderSendTime;
        ulong arrivalTimeMs = useArrivalTime ? (ulong)pcNow : 0;

        // 模拟 CalculateFrameArrivalDelay
        // ClockDiff = VR - PC（正值=VR快）
        // PC端接收VR数据: PC = VR - ClockDiff (frameTimestamp是VR时间)
        // VR端接收PC数据: VR = PC + ClockDiff (frameTimestamp是PC时间)
        double receiveTimeD = arrivalTimeMs > 0 ? (double)arrivalTimeMs : pcNow;
        double adjustedFrameTimestamp = applyClockDiff
            ? (double)frameTimestamp - clockDiff  // PC端: VR→PC (测试在PC端运行)
            : (double)frameTimestamp;
        rawDelay = receiveTimeD - adjustedFrameTimestamp;

        // 模拟 UpdateClockOffsetCorrection
        long dynamicOffset = 0;
        long rawDelayLong = (long)rawDelay;
        if (rawDelayLong > 500)
            dynamicOffset = -(rawDelayLong - 5);
        else if (rawDelayLong < -500)
            dynamicOffset = -(rawDelayLong + 5);

        double delayWithOffset = rawDelay + dynamicOffset;
        correctedDelay = delayWithOffset < 0 ? -delayWithOffset : delayWithOffset;

        // 模拟 sentTimestamp 生成（修复后：接收时间 - 最终延迟）
        ulong sentTimestamp = (ulong)(receiveTimeD - Math.Max(0, correctedDelay));

        // 模拟 CSV 列转换
        DateTime sentTime = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            .AddMilliseconds(sentTimestamp).ToLocalTime();
        DateTime sampleTime = DateTime.Now;
        csvSendReceiveDiff = (sampleTime - sentTime).TotalMilliseconds;
    }

    #region sentTimestamp 时钟域测试（核心修复验证）

    [Test]
    [Description("ClockDiff=0（UDP同步未生效）, VR快8秒 → sentTimestamp 仍应在 PC 时钟域")]
    public void Test_SentTimestamp_NoSync_VRFast()
    {
        UDPClockSync.SetClockDiffForTest(0, synced: false);

        SimulateFrame(0, 8000, 5, true,
            out double rawDelay, out double correctedDelay, out double csvDiff);

        // 延迟应被 _dynamicClockOffsetMs 修正
        Assert.AreEqual(5.0, correctedDelay, 2.0,
            $"延迟应≈5ms（_dynamicClockOffsetMs 修正），实际={correctedDelay}");

        // sentTimestamp = receiveTime - delay，不依赖 ClockDiff
        Assert.IsTrue(Math.Abs(csvDiff - 5) < 100,
            $"CSV 采集-发出={csvDiff:F1}ms，应≈5ms（sentTimestamp=接收时间-延迟），不是8000ms");
    }

    [Test]
    [Description("ClockDiff=0, VR慢8秒 → sentTimestamp 仍应在 PC 时钟域")]
    public void Test_SentTimestamp_NoSync_VRSlow()
    {
        UDPClockSync.SetClockDiffForTest(0, synced: false);

        SimulateFrame(0, -8000, 5, true,
            out double rawDelay, out double correctedDelay, out double csvDiff);

        Assert.AreEqual(5.0, correctedDelay, 2.0,
            $"延迟应≈5ms，实际={correctedDelay}");
        Assert.IsTrue(Math.Abs(csvDiff - 5) < 100,
            $"CSV 采集-发出={csvDiff:F1}ms，应≈5ms");
    }

    [Test]
    [Description("ClockDiff 已同步 → sentTimestamp 在 PC 时钟域")]
    public void Test_SentTimestamp_Synced()
    {
        UDPClockSync.SetClockDiffForTest(6000);

        SimulateFrame(6000, 6000, 5, true,
            out double rawDelay, out double correctedDelay, out double csvDiff);

        Assert.IsTrue(Math.Abs(csvDiff - 5) < 100,
            $"CSV 采集-发出={csvDiff:F1}ms，应≈5ms");
    }

    #endregion

    #region EyeTracking vs MoCap 不同时钟源测试

    [Test]
    [Description("EyeTracking(VR时钟快8秒) 和 MoCap(动捕服务器时钟正常) 交错 → 互不干扰")]
    public void Test_MultiClockSource_NoInterference()
    {
        UDPClockSync.SetClockDiffForTest(0, synced: false);
        System.Random rng = new System.Random(42);

        for (int i = 0; i < 10; i++)
        {
            // EyeTracking: VR 时钟快 8 秒，需要 ClockDiff 校正
            SimulateFrame(8000, 8000, 3 + rng.NextDouble() * 7, true,
                out double etRaw, out double etDelay, out double etCsv, applyClockDiff: true);
            Assert.IsTrue(etDelay > 0 && etDelay < 20,
                $"EyeTracking第{i}帧: delay={etDelay:F1}ms 应在0-20ms");
            Assert.IsTrue(Math.Abs(etCsv - etDelay) < 100,
                $"EyeTracking第{i}帧: CSV差={etCsv:F1}ms 应≈delay={etDelay:F1}ms");

            // MoCap: 动捕服务器与 PC 同机，时钟偏移=0，不需要 ClockDiff 校正
            SimulateFrame(0, 0, 3 + rng.NextDouble() * 7, false,
                out double mcRaw, out double mcDelay, out double mcCsv, applyClockDiff: false);
            Assert.IsTrue(mcDelay > 0 && mcDelay < 20,
                $"MoCap第{i}帧: delay={mcDelay:F1}ms 应在0-20ms");
            Assert.IsTrue(Math.Abs(mcCsv - mcDelay) < 100,
                $"MoCap第{i}帧: CSV差={mcCsv:F1}ms 应≈delay={mcDelay:F1}ms");
        }
    }

    [Test]
    [Description("MoCap 时间戳来自动捕服务器（与PC同机），applyClockDiff=false → 不受 VR ClockDiff 影响")]
    public void Test_MoCap_IndependentClock()
    {
        // VR 快 6 秒，但 MoCap 服务器与 PC 同机
        UDPClockSync.SetClockDiffForTest(6000);

        // MoCap: 发送端时钟偏移=0（与PC同机），WiFi 5ms，不应用 ClockDiff
        SimulateFrame(6000, 0, 5, false,
            out double rawDelay, out double correctedDelay, out double csvDiff, applyClockDiff: false);

        // MoCap 不加 ClockDiff，rawDelay 应≈5ms（不是 6005ms）
        Assert.AreEqual(5.0, rawDelay, 1.5,
            $"MoCap rawDelay应≈5ms（不应用ClockDiff），实际={rawDelay}");
        Assert.IsTrue(Math.Abs(csvDiff - 5) < 100,
            $"MoCap CSV差={csvDiff:F1}ms，应≈5ms");
    }

    [Test]
    [Description("MoCap 如果错误应用了 ClockDiff（模拟bug）→ 延迟会偏移")]
    public void Test_MoCap_BugSimulation_ApplyClockDiff()
    {
        UDPClockSync.SetClockDiffForTest(6000);

        // 模拟 bug：MoCap 错误应用了 ClockDiff
        SimulateFrame(6000, 0, 5, false,
            out double rawDelay, out _, out _, applyClockDiff: true);

        // rawDelay = 5 - (0 - 6000) = 6005ms（错误！）
        Assert.IsTrue(rawDelay > 5000,
            $"MoCap错误应用ClockDiff: rawDelay={rawDelay:F1}ms，应>5000ms（确认bug）");
    }

    #endregion

    #region ClockDiff 校正测试

    [Test]
    [Description("VR 快 6 秒, ClockDiff=6000 → 延迟≈5ms")]
    public void Test_VRFast6s_DelayCorrected()
    {
        UDPClockSync.SetClockDiffForTest(6000);
        SimulateFrame(6000, 6000, 5, true,
            out double rawDelay, out double correctedDelay, out double csvDiff);
        Assert.AreEqual(5.0, rawDelay, 1.0, $"rawDelay应≈5ms，实际={rawDelay}");
    }

    [Test]
    [Description("VR 慢 3 秒, ClockDiff=-3000 → 延迟≈5ms")]
    public void Test_VRSlow3s_DelayCorrected()
    {
        UDPClockSync.SetClockDiffForTest(-3000);
        SimulateFrame(-3000, -3000, 5, true,
            out double rawDelay, out double correctedDelay, out double csvDiff);
        Assert.AreEqual(5.0, rawDelay, 1.0, $"rawDelay应≈5ms，实际={rawDelay}");
    }

    [Test]
    [Description("VR 快 1 小时 → 延迟≈5ms")]
    public void Test_VRFast1Hour_DelayCorrected()
    {
        double hourMs = 3600 * 1000;
        UDPClockSync.SetClockDiffForTest(hourMs);
        SimulateFrame(hourMs, hourMs, 5, true,
            out double rawDelay, out _, out _);
        Assert.AreEqual(5.0, rawDelay, 1.0, $"VR快1小时: rawDelay应≈5ms，实际={rawDelay}");
    }

    #endregion

    #region 同步未完成 fallback 测试

    [Test]
    [Description("ClockDiff=0, VR快6秒 → _dynamicClockOffsetMs 修正")]
    public void Test_NoSync_VRFast6s_Fallback()
    {
        UDPClockSync.SetClockDiffForTest(0, synced: false);
        SimulateFrame(0, 6000, 5, true,
            out double rawDelay, out double correctedDelay, out _);
        Assert.IsTrue(rawDelay < -500, $"rawDelay应<-500，实际={rawDelay}");
        Assert.AreEqual(5.0, correctedDelay, 2.0, $"correctedDelay应≈5ms，实际={correctedDelay}");
    }

    [Test]
    [Description("ClockDiff=0, VR慢6秒 → _dynamicClockOffsetMs 修正")]
    public void Test_NoSync_VRSlow6s_Fallback()
    {
        UDPClockSync.SetClockDiffForTest(0, synced: false);
        SimulateFrame(0, -6000, 5, true,
            out double rawDelay, out double correctedDelay, out _);
        Assert.IsTrue(rawDelay > 500, $"rawDelay应>500，实际={rawDelay}");
        Assert.AreEqual(5.0, correctedDelay, 2.0, $"correctedDelay应≈5ms，实际={correctedDelay}");
    }

    #endregion

    #region 正常场景测试

    [Test]
    [Description("正常同步, WiFi 5ms → 延迟≈5ms")]
    public void Test_NormalSync_Delay5ms()
    {
        UDPClockSync.SetClockDiffForTest(0);
        SimulateFrame(0, 0, 5, true,
            out double rawDelay, out _, out _);
        Assert.AreEqual(5.0, rawDelay, 1.5, $"rawDelay应≈5ms，实际={rawDelay}");
    }

    [Test]
    [Description("WiFi 波动 2-15ms → 所有帧延迟为正")]
    public void Test_WiFiJitter_AllPositive()
    {
        UDPClockSync.SetClockDiffForTest(6000);
        System.Random rng = new System.Random(42);
        for (int i = 0; i < 20; i++)
        {
            double wifi = 2 + rng.NextDouble() * 13;
            SimulateFrame(6000, 6000, wifi, true,
                out double rawDelay, out _, out _);
            Assert.IsTrue(rawDelay > 0 && rawDelay < 20,
                $"第{i}帧 WiFi={wifi:F1}ms: rawDelay={rawDelay:F1}ms 应在0-20");
        }
    }

    #endregion

    #region CSV 文件生成验证

    [Test]
    [Description("生成 CSV → 发出时间和采集时间在同一时钟域")]
    public void Test_CSV_GenerateAndVerify()
    {
        string testDir = Path.Combine(Application.dataPath, "..", "Temp", "NetworkPerfTest");
        Directory.CreateDirectory(testDir);
        string csvPath = Path.Combine(testDir, "test_output.csv");

        UDPClockSync.SetClockDiffForTest(0, synced: false);

        using (var writer = new StreamWriter(csvPath, false, System.Text.Encoding.UTF8))
        {
            writer.WriteLine("序号,采集时间,发出时间,链路,延迟(毫秒),抖动(毫秒),丢包率(%),最小延迟,最大延迟,中位延迟,95百分位延迟,99百分位延迟,帧到达延迟,帧间隔（毫秒）,丢帧率(%)");

            for (int i = 1; i <= 10; i++)
            {
                // 模拟 VR 快 8 秒，WiFi 5ms
                SimulateFrame(8000, 8000, 5 + i * 0.5, true,
                    out _, out double delay, out _);

                double pcNow = UDPClockSync.TestGetLocalTimeMsD();
                // sentTimestamp = receiveTime - delay
                ulong sentTs = (ulong)(pcNow - Math.Max(0, delay));
                DateTime sentTime = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                    .AddMilliseconds(sentTs).ToLocalTime();
                DateTime sampleTime = DateTime.Now;

                writer.WriteLine($"{i},{sampleTime:yyyy-MM-dd HH:mm:ss.fff},{sentTime:yyyy-MM-dd HH:mm:ss.fff},EyeTracking→PC,{delay:F2},0,0,{delay:F2},{delay:F2},{delay:F2},{delay:F2},{delay:F2},{delay:F2},10,0");
            }
        }

        string[] lines = File.ReadAllLines(csvPath);
        Assert.AreEqual(11, lines.Length, "CSV应有11行");

        for (int i = 1; i < lines.Length; i++)
        {
            string[] parts = lines[i].Split(',');
            DateTime sampleTime = DateTime.Parse(parts[1]);
            DateTime sentTime = DateTime.Parse(parts[2]);
            double diff = (sampleTime - sentTime).TotalMilliseconds;
            Assert.IsTrue(diff > 0 && diff < 100,
                $"第{i}行: 采集-发出={diff:F1}ms，应在0-100ms，不是8000ms");
        }

        Debug.Log($"[测试] CSV: {csvPath}");
        Debug.Log($"[测试] 首行: {lines[1]}");
    }

    [Test]
    [Description("The recording thread must flush every queued sample before stopping")]
    public void Test_Recording_StopFlushesPendingSamples()
    {
        string testDir = Path.Combine(Application.dataPath, "..", "Temp", "NetworkPerfRecordingTest");
        Directory.CreateDirectory(testDir);
        string csvPath = Path.Combine(testDir, "recording_flush.csv");

        GameObject monitorObject = new GameObject("NetworkPerformanceMonitor_RecordingTest");
        NetworkPerformanceMonitor monitor = monitorObject.AddComponent<NetworkPerformanceMonitor>();

        try
        {
            Assert.IsTrue(monitor.StartRecording(csvPath));

            MethodInfo writeMethod = typeof(NetworkPerformanceMonitor).GetMethod(
                "WriteToRecordingFile",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(writeMethod);

            for (int i = 0; i < 32; i++)
            {
                NetworkPerformanceMonitor.PerformanceData sample = new NetworkPerformanceMonitor.PerformanceData
                {
                    sampleTimestamp = "2026-08-13 23:00:00.000",
                    sentTimestamp = 1786633200000UL,
                    link = "PC<->VR 状态同步",
                    latency = i,
                    jitter = 1f,
                    packetLoss = 0f,
                    latencyMin = 0f,
                    latencyMax = i,
                    latencyMedian = i / 2f,
                    latency95th = i,
                    latency99th = i,
                    frameArrivalDelay = -1f,
                    frameInterval = -1f,
                    frameLossRate = -1f,
                    sequenceNumber = (uint)(i + 1)
                };

                writeMethod.Invoke(monitor, new object[] { sample });
            }

            Assert.AreEqual(csvPath, monitor.StopRecording());
            Assert.AreEqual(33, File.ReadAllLines(csvPath).Length,
                "CSV should contain one header and every queued sample after StopRecording.");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(monitorObject);
        }
    }

    [Test]
    [Description("Resetting statistics must preserve an active link and allow CSV sampling")]
    public void Test_Recording_ActiveLinkProducesCsvRowAfterStatisticsReset()
    {
        const string linkName = "PC<->VR 状态同步";
        string testDir = Path.Combine(Application.dataPath, "..", "Temp", "NetworkPerfRecordingTest");
        Directory.CreateDirectory(testDir);
        string csvPath = Path.Combine(testDir, "active_link.csv");

        GameObject monitorObject = new GameObject("NetworkPerformanceMonitor_ActiveLinkTest");
        NetworkPerformanceMonitor monitor = monitorObject.AddComponent<NetworkPerformanceMonitor>();

        try
        {
            monitor.UpdateLinkActivity(linkName);
            monitor.ResetStatistics();
            Assert.IsTrue(monitor.IsLinkActive(linkName),
                "ResetStatistics must not deactivate a connected link.");

            Assert.IsTrue(monitor.StartRecording(csvPath));
            monitor.SamplePerformanceData(linkName);
            monitor.StopRecording();

            string[] lines = File.ReadAllLines(csvPath);
            Assert.AreEqual(2, lines.Length,
                "CSV should contain a header and one sampled link row.");
            StringAssert.Contains(linkName, lines[1]);
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(monitorObject);
        }
    }

    #endregion

    [TearDown]
    public void TearDown()
    {
        UDPClockSync.SetClockDiffForTest(0, synced: false);
    }
}
