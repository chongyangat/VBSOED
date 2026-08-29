using System.IO;
using System.Globalization;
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
                new Quaternion(-0.4f, 0.5f, -0.6f, 0.7f),
                new Vector3(13f, 14f, 15f),
                new Quaternion(0.11f, 0.22f, 0.33f, 0.88f),
                new Vector3(16f, 17f, 18f),
                new Quaternion(-0.44f, 0.55f, -0.66f, 0.77f),
                1000d,
                999.995d,
                1000.012d,
                12f,
                5f,
                123,
                QuestPoseSamplePhase.BeforeRender,
                true,
                true));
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
            Assert.AreEqual(62, header.Length);
            Assert.AreEqual(header.Length, row.Length);
            Assert.AreEqual("PoseReadTime-QuestUnix(ms)", header[7]);
            Assert.AreEqual("PoseReadTime-OVR单调时钟(s)", header[37]);
            Assert.AreEqual("RawPoseSampleTime-OVR单调时钟(s)", header[38]);
            Assert.AreEqual("PredictedDisplayTime代理-OVR单调时钟(s)", header[40]);
            Assert.AreEqual("Quest采样阶段", header[45]);
            Assert.AreEqual("42", row[5]);
            Assert.AreEqual("7", row[6]);
            Assert.AreEqual("1.000000", row[10]);
            Assert.AreEqual("7.000000", row[16]);
            Assert.AreEqual("true", row[22]);
            Assert.AreEqual("0.1", row[29]);
            Assert.AreEqual("0.9", row[32]);
            Assert.AreEqual("-0.4", row[33]);
            Assert.AreEqual("0.7", row[36]);
            Assert.AreEqual("1000.000000000", row[37]);
            Assert.AreEqual("999.995000000", row[38]);
            Assert.AreEqual("1000.012000000", row[40]);
            Assert.That(
                double.Parse(row[39], CultureInfo.InvariantCulture),
                Is.EqualTo(questTimestampMs - 5d).Within(0.001d));
            Assert.That(
                double.Parse(row[41], CultureInfo.InvariantCulture),
                Is.EqualTo(questTimestampMs + 12d).Within(0.001d));
            Assert.AreEqual("12.000", row[42]);
            Assert.AreEqual("5.000", row[43]);
            Assert.AreEqual("123", row[44]);
            Assert.AreEqual("BeforeRender", row[45]);
            Assert.AreEqual("true", row[46]);
            Assert.AreEqual("true", row[47]);
            Assert.AreEqual("13.000000", row[48]);
            Assert.AreEqual("0.88", row[54]);
            Assert.AreEqual("16.000000", row[55]);
            Assert.AreEqual("0.77", row[61]);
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
