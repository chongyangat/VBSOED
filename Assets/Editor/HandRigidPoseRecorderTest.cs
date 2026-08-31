using System;
using System.Globalization;
using System.IO;
using GameMain;
using NUnit.Framework;
using UnityEngine;

public class HandRigidPoseRecorderTest
{
    [TestCase(100000d, 50d, 99950d)]
    [TestCase(100000d, -20d, 100020d)]
    public void QuestToPcMapping_AlwaysSubtractsVrMinusPcOffset(
        double questTime,
        double clockDiff,
        double expectedPcTime)
    {
        Assert.IsTrue(HandRigidPoseTime.TryMapQuestToPc(
            questTime,
            clockDiff,
            true,
            out double pcTime));
        Assert.AreEqual(expectedPcTime, pcTime, 1e-9d);
    }

    [Test]
    public void QuestToPcMapping_IsInvalidUntilClockSyncIsReady()
    {
        Assert.IsFalse(HandRigidPoseTime.TryMapQuestToPc(
            100000d,
            50d,
            false,
            out double pcTime));
        Assert.AreEqual(0d, pcTime);
    }

    [Test]
    public void CsvWriter_DrainsQueue_UsesInvariantCulture_AndWritesSummary()
    {
        string directory = Path.Combine(
            Application.dataPath,
            "..",
            "Temp",
            "HandRigidPoseRecordingTest");
        Directory.CreateDirectory(directory);
        string uniqueName = Guid.NewGuid().ToString("N");
        string csvPath = Path.Combine(directory, uniqueName + ".csv");
        string summaryPath = Path.ChangeExtension(csvPath, ".summary.json");
        var writer = new HandRigidPoseCsvWriter();
        CultureInfo originalCulture = CultureInfo.CurrentCulture;

        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.AreEqual(
                HandRigidPoseCsvWriter.CsvColumnCount,
                HandRigidPoseCsvWriter.CsvHeader.Split(',').Length);
            Assert.IsTrue(writer.StartRecording(csvPath, 123u));

            HandRigidPoseSample sample = CreateValidSample(123u);
            Assert.IsTrue(writer.TryEnqueue(7, sample));
            writer.ReportQuestStatus(7, new HandRigidPoseStatusMessage
            {
                ProtocolVersion = HandRigidPoseProtocol.CurrentVersion,
                SessionId = 123u,
                Kind = HandRigidPoseStatusKind.StoppedByManager,
                Available = true,
                Recording = false,
                LeftApiAttempts = 1,
                LeftRowCandidates = 1,
                LeftSamplesSent = 1,
                Reason = "Stopped"
            });

            HandRigidPoseRecordingResult result = writer.StopRecording(true);
            Assert.IsTrue(result.Complete);
            Assert.AreEqual(1, result.Enqueued);
            Assert.AreEqual(1, result.Written);
            Assert.AreEqual(0, result.QueueDropped);

            string[] lines = File.ReadAllLines(csvPath);
            Assert.AreEqual(2, lines.Length);
            string[] header = lines[0].Split(',');
            string[] row = lines[1].Split(',');
            Assert.AreEqual(HandRigidPoseCsvWriter.CsvColumnCount, header.Length);
            Assert.AreEqual(header.Length, row.Length);
            Assert.AreEqual("7", row[0]);
            Assert.AreEqual("123", row[1]);
            Assert.AreEqual("Left", row[4]);
            Assert.AreEqual("1.250000", row[12]);
            Assert.AreEqual("1.125000", row[38]);
            Assert.AreEqual("0.900000000", row[44]);
            Assert.AreEqual("", row[47]);
            Assert.IsFalse(lines[1].Contains("1,25"));

            string summary = File.ReadAllText(summaryPath);
            StringAssert.Contains("\"complete\": true", summary);
            StringAssert.Contains("\"interruptionCount\": 0", summary);
            StringAssert.Contains("\"coordinateSpace\": \"QuestTrackingSpace\"", summary);
            StringAssert.Contains("\"jointValidityMeaning\"", summary);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            writer.Dispose();
            if (File.Exists(csvPath))
            {
                File.Delete(csvPath);
            }
            if (File.Exists(summaryPath))
            {
                File.Delete(summaryPath);
            }
        }
    }

    [Test]
    public void CsvWriter_InterruptionCannotBeReportedAsComplete()
    {
        string directory = Path.Combine(
            Application.dataPath,
            "..",
            "Temp",
            "HandRigidPoseRecordingTest");
        Directory.CreateDirectory(directory);
        string csvPath = Path.Combine(
            directory,
            Guid.NewGuid().ToString("N") + ".csv");
        string summaryPath = Path.ChangeExtension(csvPath, ".summary.json");
        var writer = new HandRigidPoseCsvWriter();

        try
        {
            Assert.IsTrue(writer.StartRecording(csvPath, 456u));
            writer.ReportQuestStatus(9, new HandRigidPoseStatusMessage
            {
                SessionId = 456u,
                Kind = HandRigidPoseStatusKind.Started,
                Available = true,
                Recording = true
            });
            writer.ReportQuestStatus(9, new HandRigidPoseStatusMessage
            {
                SessionId = 456u,
                Kind = HandRigidPoseStatusKind.Interrupted,
                Available = true,
                Recording = false,
                Reason = "Network gap"
            });
            writer.ReportQuestStatus(9, new HandRigidPoseStatusMessage
            {
                SessionId = 456u,
                Kind = HandRigidPoseStatusKind.Resumed,
                Available = true,
                Recording = true
            });
            Assert.IsTrue(writer.TryEnqueue(9, CreateValidSample(456u)));
            writer.ReportQuestStatus(9, new HandRigidPoseStatusMessage
            {
                SessionId = 456u,
                Kind = HandRigidPoseStatusKind.StoppedByManager,
                Available = true,
                Recording = false,
                LeftApiAttempts = 1,
                LeftRowCandidates = 1,
                LeftSamplesSent = 1
            });

            HandRigidPoseRecordingResult result = writer.StopRecording(true);
            Assert.IsFalse(result.Complete);
            StringAssert.Contains(
                "\"interruptionCount\": 1",
                File.ReadAllText(summaryPath));
        }
        finally
        {
            writer.Dispose();
            if (File.Exists(csvPath))
            {
                File.Delete(csvPath);
            }
            if (File.Exists(summaryPath))
            {
                File.Delete(summaryPath);
            }
        }
    }

    private static HandRigidPoseSample CreateValidSample(uint sessionId)
    {
        return new HandRigidPoseSample
        {
            SessionId = sessionId,
            Sequence = 1,
            ApiAttemptIndex = 1,
            Hand = RecordedHand.Left,
            UnityFrame = 42,
            SamplePhase = HandRigidPoseProtocol.LateUpdatePhase,
            ApiSuccess = true,
            IsTracked = true,
            HandConfidence = 1,
            HandScale = 1.25f,
            RequestedTimeOvrS = 10d,
            SourceSampleTimeOvrS = 9.99d,
            ReadTimeOvrS = 10.01d,
            ReadTimeQuestUnixMs = 100010d,
            ReadTimeValid = true,
            RequestedTimeValid = true,
            RequestedTimeQuestUnixMs = 100000d,
            RequestedTimePcMs = 99950d,
            RequestedPcTimeValid = true,
            SourceSampleTimeValid = true,
            SourceSampleTimeQuestUnixMs = 99990d,
            SourceSampleTimePcMs = 99940d,
            SourceSamplePcTimeValid = true,
            PoseTimeOvrS = 10d,
            PoseTimeQuestUnixMs = 100000d,
            PoseTimePcMs = 99950d,
            PoseTimeValid = true,
            PosePcTimeValid = true,
            RequestedMinusSampleMs = 10f,
            ReadMinusSampleMs = 20f,
            BridgeSpanMs = 0.02f,
            TimestampSource = HandPoseTimestampSource.RequestedTime,
            Palm = new RigidPoseValue
            {
                Valid = true,
                Px = 1.125f,
                Py = 2.25f,
                Pz = 3.5f,
                Qx = 0.1f,
                Qy = 0.2f,
                Qz = 0.3f,
                Qw = 0.9f
            },
            Wrist = new RigidPoseValue
            {
                Valid = false
            },
            SyncValid = true,
            ClockDiffVrMinusPcMs = 50d,
            SyncRttMs = 4d,
            SyncAgeMs = 5d,
            OffsetUncertaintyMs = 0.5d,
            SyncSampleCount = 8
        };
    }
}
