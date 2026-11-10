using System;
using System.IO;
using System.Linq;
using System.Reflection;
using GameLogic;
using NUnit.Framework;
using UnityEngine;

namespace Project.Test
{
    public class ExperimentSchemeDataFileCatalogTests
    {
        private string m_TestDirectory;

        [SetUp]
        public void SetUp()
        {
            m_TestDirectory = Path.Combine(
                Path.GetTempPath(),
                "VbsoedSchemeCatalogTests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_TestDirectory);
        }

        [TearDown]
        public void TearDown()
        {
            if (!string.IsNullOrEmpty(m_TestDirectory) &&
                Directory.Exists(m_TestDirectory))
            {
                Directory.Delete(m_TestDirectory, true);
            }
        }

        [Test]
        public void CollectExisting_RegistersOnlyActualKnownArtifacts()
        {
            CreateFile("GazeTracking_20260901_140356.csv");
            CreateFile("QuestPose_20260901_140356.csv");
            CreateFile("HandPalmWrist_20260901_140356.csv");
            CreateFile("HandPalmWrist_20260901_140356.summary.json");
            CreateFile("ProductMovement_20260901_140356.csv");
            CreateFile("StudyTaskEvents_20260901_140356.csv");
            CreateFile("NetworkPerformance_20260901_140356.csv");
            CreateFile("QuestPose_ignored.tmp");

            var files = ExperimentSchemeDataFileCatalog.CollectExisting(
                m_TestDirectory);

            CollectionAssert.AreEqual(
                new[]
                {
                    ExperimentSchemeDataFileCatalog.GazeTrackingType,
                    ExperimentSchemeDataFileCatalog.QuestPoseType,
                    ExperimentSchemeDataFileCatalog.HandPalmWristType,
                    ExperimentSchemeDataFileCatalog.HandPalmWristSummaryType,
                    ExperimentSchemeDataFileCatalog.ProductMovementType,
                    ExperimentSchemeDataFileCatalog.StudyTaskEventsType,
                    ExperimentSchemeDataFileCatalog.NetworkPerformanceType
                },
                files.Select(file => file.Type).ToArray());
            Assert.That(
                files.All(file => !Path.IsPathRooted(file.Path)),
                Is.True);
            Assert.That(
                files.Any(file => file.Type ==
                    ExperimentSchemeDataFileCatalog.EyesTrackingType),
                Is.False);
        }

        [Test]
        public void ReconcileExisting_RemovesMissingEntriesAndIsStable()
        {
            CreateFile("EyesTracking_20260901_140356.csv");
            CreateFile("ProductMovement_20260901_140356.csv");
            CreateFile("custom.bin");
            CreateFile(Path.Combine("nested", "custom-nested.bin"));
            var scheme = new ExperimentSchemeData("test");
            scheme.AddDataFile(
                ExperimentSchemeDataFileCatalog.QuestPoseType,
                "QuestPose_missing.csv",
                "stale");
            scheme.AddDataFile("Custom", "custom.bin", "preserved");
            scheme.AddDataFile(
                "NestedCustom",
                Path.Combine("nested", "custom-nested.bin"),
                "preserved relative path");

            Assert.That(
                ExperimentSchemeDataFileCatalog.ReconcileExisting(
                    scheme,
                    m_TestDirectory),
                Is.True);
            CollectionAssert.AreEqual(
                new[]
                {
                    ExperimentSchemeDataFileCatalog.EyesTrackingType,
                    ExperimentSchemeDataFileCatalog.ProductMovementType,
                    "Custom",
                    "NestedCustom"
                },
                scheme.DataFiles.Select(file => file.Type).ToArray());
            Assert.That(
                scheme.DataFiles.Any(file =>
                    file.Path == "QuestPose_missing.csv"),
                Is.False);
            Assert.That(
                scheme.DataFiles.Single(file => file.Type == "NestedCustom").Path,
                Is.EqualTo(Path.Combine("nested", "custom-nested.bin")));
            Assert.That(
                ExperimentSchemeDataFileCatalog.ReconcileExisting(
                    scheme,
                    m_TestDirectory),
                Is.False);
        }

        [Test]
        public void ProductMovementCsv_UsesEpochInvariantNumbersAndEscapesNames()
        {
            var data = new ProductMovementData
            {
                productId = 7,
                productName = "Milk, \"Large\"\r\nBottle",
                timestamp = "2026-09-01 14:03:56.661",
                timePcMs = 1788242636661L,
                posX = 1.5f,
                posY = -2.25f,
                posZ = 3f,
                rotX = 0f,
                rotY = 90.5f,
                rotZ = 180f
            };

            string line = data.ToCsvLine(1);
            StringAssert.Contains(",1788242636661,7,\"Milk, \"\"Large\"\" Bottle\",", line);
            Assert.That(line.IndexOf('\r'), Is.EqualTo(-1));
            Assert.That(line.IndexOf('\n'), Is.EqualTo(-1));
            StringAssert.Contains(",1.500000,-2.250000,3.000000,", line);
        }

        [Test]
        public void ProductMovementRecorder_StopDrainsQueueAndNextSessionStartsClean()
        {
            string firstPath = Path.Combine(m_TestDirectory, "products-first.csv");
            string secondPath = Path.Combine(m_TestDirectory, "products-second.csv");
            GameObject recorderObject = new GameObject("ProductMovementRecorder Test");
            ProductMovementRecorder recorder =
                recorderObject.AddComponent<ProductMovementRecorder>();
            MethodInfo enqueueData = typeof(ProductMovementRecorder).GetMethod(
                "EnqueueData",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(enqueueData);

            try
            {
                Assert.IsTrue(recorder.StartRecording(firstPath));
                for (int index = 0; index < 128; index++)
                {
                    enqueueData.Invoke(recorder, new object[]
                    {
                        new ProductMovementData
                        {
                            productId = index,
                            productName = "Product " + index,
                            timestamp = "2026-09-02 00:00:00.000",
                            timePcMs = 1788278400000L + index,
                            posX = index,
                            rotY = 90f
                        }
                    });
                }
                recorder.StopRecording();
                Assert.AreEqual(129, File.ReadAllLines(firstPath).Length);

                Assert.IsTrue(recorder.StartRecording(secondPath));
                recorder.StopRecording();
                Assert.AreEqual(1, File.ReadAllLines(secondPath).Length);
            }
            finally
            {
                if (recorder != null && recorder.IsRecording)
                {
                    recorder.StopRecording();
                }
                UnityEngine.Object.DestroyImmediate(recorderObject);
            }
        }

        [Test]
        public void ProductMovementRecorder_EmitsInitialSnapshotForEverySession()
        {
            string firstPath = Path.Combine(m_TestDirectory, "snapshot-first.csv");
            string secondPath = Path.Combine(m_TestDirectory, "snapshot-second.csv");
            GameObject recorderObject = new GameObject("ProductMovementRecorder Snapshot Test");
            ProductMovementRecorder recorder =
                recorderObject.AddComponent<ProductMovementRecorder>();
            GameObject productObject = new GameObject("SnapshotProduct");
            productObject.SetActive(false);
            Product product = productObject.AddComponent<Product>();
            product.Setup(42, 1f);
            productObject.transform.position = new Vector3(1f, 2f, 3f);
            productObject.SetActive(true);
            recorder.RegisterProduct(product);

            try
            {
                Assert.IsTrue(recorder.StartRecording(firstPath));
                recorder.StopRecording();
                Assert.AreEqual(2, File.ReadAllLines(firstPath).Length);

                Assert.IsTrue(recorder.StartRecording(secondPath));
                recorder.StopRecording();
                Assert.AreEqual(2, File.ReadAllLines(secondPath).Length);
            }
            finally
            {
                if (recorder != null && recorder.IsRecording)
                {
                    recorder.StopRecording();
                }
                UnityEngine.Object.DestroyImmediate(productObject);
                UnityEngine.Object.DestroyImmediate(recorderObject);
            }
        }

#if UNITY_EDITOR
        [Test]
        public void ProductMovementRecorder_RecordsLayoutBoundariesAndRestartsFromCurrentLayout()
        {
            if (Application.isPlaying) Assert.Ignore("This isolated recorder fixture is EditMode-only.");
            Type validationType = AppDomain.CurrentDomain.GetAssemblies()
                .Select(assembly => assembly.GetType("Codex.Editor.CodexProductLayoutContinuityValidation"))
                .FirstOrDefault(type => type != null);
            Assert.IsNotNull(validationType, "Editor continuity validation entry was not compiled.");
            MethodInfo run = validationType.GetMethod("RunScenario", BindingFlags.Public | BindingFlags.Static);
            Assert.IsNotNull(run, "Editor continuity scenario entry was not found.");

            string outputDirectory = Path.Combine(m_TestDirectory, "LayoutContinuity");
            object summary = run.Invoke(null, new object[] { outputDirectory });
            StringAssert.Contains("PASS", summary as string);
            Assert.IsTrue(File.Exists(Path.Combine(outputDirectory, "ProductMovement_LayoutContinuity.csv")));
            Assert.IsTrue(File.Exists(Path.Combine(outputDirectory, "ProductLayoutEvents_LayoutContinuity.jsonl")));
            Assert.IsTrue(File.Exists(Path.Combine(outputDirectory, "ProductMovement_LayoutContinuity_Restart.csv")));
            Assert.IsTrue(File.Exists(Path.Combine(outputDirectory, "ProductLayoutEvents_LayoutContinuity_Restart.jsonl")));
            StringAssert.Contains("SYNTHETIC-NOT-HUMAN",
                File.ReadAllText(Path.Combine(outputDirectory, "SYNTHETIC-NOT-HUMAN.txt")));
        }
#endif

        private void CreateFile(string fileName)
        {
            string fullPath = Path.Combine(m_TestDirectory, fileName);
            string directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            File.WriteAllText(fullPath, "test");
        }
    }
}
