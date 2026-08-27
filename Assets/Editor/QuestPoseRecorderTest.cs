using System.IO;
using GameMain;
using NUnit.Framework;
using UnityEngine;

public class QuestPoseRecorderTest
{
    [SetUp]
    public void SetUp()
    {
        UDPClockSync.ResetForTest();
    }

    [Test]
    public void Recording_WritesOneRowPerQuestSequenceAndFlushesOnStop()
    {
        string testDirectory = Path.Combine(
            Application.dataPath,
            "..",
            "Temp",
            "QuestPoseRecordingTest");
        Directory.CreateDirectory(testDirectory);
        string csvPath = Path.Combine(testDirectory, "quest_pose.csv");
        var recorder = new QuestPoseRecorder();

        try
        {
            UDPClockSync.SetClockDiffForTest(100d, true);
            double questTimestampMs = UDPClockSync.GetLocalUnixTimeMsD() + 100d;

            Assert.IsTrue(recorder.StartRecording(csvPath));
            Assert.IsTrue(recorder.RecordPose(
                42u,
                7u,
                questTimestampMs,
                new Vector3(1f, 2f, 3f),
                new Vector3(4f, 5f, 6f),
                new Vector3(7f, 8f, 9f),
                new Vector3(10f, 11f, 12f),
                new Quaternion(0.1f, 0.2f, 0.3f, 0.9f),
                new Quaternion(-0.4f, 0.5f, -0.6f, 0.7f)));
            Assert.IsFalse(recorder.RecordPose(
                42u,
                7u,
                questTimestampMs,
                Vector3.zero,
                Vector3.zero,
                Vector3.zero,
                Vector3.zero));

            Assert.AreEqual(csvPath, recorder.StopRecording());

            string[] lines = File.ReadAllLines(csvPath);
            Assert.AreEqual(2, lines.Length);
            string[] header = lines[0].Split(',');
            string[] row = lines[1].Split(',');
            Assert.AreEqual(37, header.Length);
            Assert.AreEqual(header.Length, row.Length);
            Assert.AreEqual("42", row[5]);
            Assert.AreEqual("7", row[6]);
            Assert.AreEqual("1.000000", row[10]);
            Assert.AreEqual("7.000000", row[16]);
            Assert.AreEqual("true", row[22]);
            Assert.AreEqual("0.1", row[29]);
            Assert.AreEqual("0.9", row[32]);
            Assert.AreEqual("-0.4", row[33]);
            Assert.AreEqual("0.7", row[36]);
        }
        finally
        {
            recorder.Dispose();
            if (File.Exists(csvPath))
            {
                File.Delete(csvPath);
            }
        }
    }

    [TearDown]
    public void TearDown()
    {
        UDPClockSync.ResetForTest();
    }
}
