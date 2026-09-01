using System;
using System.IO;
using System.Linq;
using GameLogic;
using NUnit.Framework;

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
                    ExperimentSchemeDataFileCatalog.ProductMovementType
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
