#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using UnityEditor;
using UnityEngine;

namespace Codex.Editor
{
    /// <summary>
    /// End-to-end writer regression using the production recorder/Product types.
    /// Production types live in the autoReferenced=false GameLogic assembly, so
    /// this editor entry intentionally resolves and invokes them by reflection.
    /// </summary>
    public static class CodexProductLayoutContinuityValidation
    {
        private const int ProductCount = 206;
        private const int FirstRevision = 1;
        private const int SecondRevision = 2;
        private const string FirstHash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        private const string SecondHash = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        private const string FixtureMarker = "SYNTHETIC-NOT-HUMAN.txt";
        private const string FixtureMarkerContents =
            "SYNTHETIC-NOT-HUMAN: this recorder fixture is not an actual A1/A2 catalog layout or participant recording. " +
            "Product IDs 10000-10205, positions, rotations, and SHA-256 strings are fabricated test data.\n";

        [Serializable]
        private sealed class LayoutEventDto
        {
            public long eventSequence;
            public string sessionId;
            public string eventType;
            public int layoutRevision;
            public string layoutId;
            public string layoutHash;
            public string syncStatus;
            public long timePcMs;
            public PlacementDto[] placements;
        }

        [Serializable]
        private sealed class PlacementDto
        {
            public int productId;
            public PoseDto position;
            public PoseDto rotation;
        }

        [Serializable]
        private sealed class PoseDto
        {
            public float x;
            public float y;
            public float z;
        }

        /// <summary>
        /// Can be called from Unity batch mode. Writes real recorder output under
        /// Build/LayoutContinuity-20261022 for the analysis project to consume.
        /// </summary>
        public static void ExportAndValidate()
        {
            string output = Path.GetFullPath(Path.Combine(Application.dataPath,
                "..", "Build", "LayoutContinuity-20261022"));
            string summary = RunScenario(output);
            Debug.Log("[LayoutContinuity] " + summary + " Output=" + output);
        }

        /// <summary>
        /// Executes the temporal scenario in a caller-owned directory. NUnit calls
        /// this same method with a temporary directory; batch validation uses Build.
        /// </summary>
        public static string RunScenario(string outputDirectory)
        {
            Require(!string.IsNullOrWhiteSpace(outputDirectory), "Output directory is required.");
            Require(UnityEditor.EditorApplication.isPlaying == false,
                "Run this isolated writer fixture outside Play Mode.");

            Assembly gameLogic = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(assembly => assembly.GetName().Name == "GameLogic");
            Require(gameLogic != null, "The GameLogic assembly is not loaded.");
            Type recorderType = gameLogic.GetType("GameLogic.ProductMovementRecorder");
            Type productType = gameLogic.GetType("GameLogic.Product");
            Require(recorderType != null && productType != null, "Production recorder/Product types were not found.");
            Type networkIdentityType = AppDomain.CurrentDomain.GetAssemblies()
                .Select(assembly => assembly.GetType("Mirror.NetworkIdentity"))
                .FirstOrDefault(type => type != null);
            Require(networkIdentityType != null, "The Product NetworkIdentity dependency was not found.");

            Array activeProducts = UnityEngine.Object.FindObjectsOfType(productType);
            Require(activeProducts.Length == 0,
                "Refusing to run writer fixture while active Product objects exist in the open scene.");
            Component[] existingRecorders = UnityEngine.Object.FindObjectsOfType(recorderType)
                .Cast<Component>().ToArray();
            foreach (Component existing in existingRecorders)
            {
                PropertyInfo isRecording = recorderType.GetProperty("IsRecording");
                Require(isRecording == null || !(bool)isRecording.GetValue(existing, null),
                    "Refusing to run writer fixture while a ProductMovementRecorder is recording.");
            }

            Directory.CreateDirectory(outputDirectory);
            string firstCsv = Path.Combine(outputDirectory, "ProductMovement_LayoutContinuity.csv");
            string firstJsonl = Path.Combine(outputDirectory, "ProductLayoutEvents_LayoutContinuity.jsonl");
            string secondCsv = Path.Combine(outputDirectory, "ProductMovement_LayoutContinuity_Restart.csv");
            string secondJsonl = Path.Combine(outputDirectory, "ProductLayoutEvents_LayoutContinuity_Restart.jsonl");
            string validation = Path.Combine(outputDirectory, "validation.txt");
            string markerPath = Path.Combine(outputDirectory, FixtureMarker);
            string[] fixtureFiles = { firstCsv, firstJsonl, secondCsv, secondJsonl, validation };
            bool hasFixtureOutput = fixtureFiles.Any(File.Exists);
            if (File.Exists(markerPath))
            {
                Require(File.ReadAllText(markerPath) == FixtureMarkerContents,
                    "Refusing to overwrite a directory with an unrecognized synthetic-data marker.");
                foreach (string path in fixtureFiles)
                    if (File.Exists(path)) File.Delete(path);
            }
            else Require(!hasFixtureOutput,
                "Refusing to overwrite existing files without this fixture's synthetic-data marker.");
            File.WriteAllText(markerPath, FixtureMarkerContents);

            FieldInfo singletonField = recorderType.GetField("m_Instance",
                BindingFlags.Static | BindingFlags.NonPublic);
            object previousSingleton = singletonField?.GetValue(null);
            GameObject recorderObject = null;
            Component recorder = null;
            var productObjects = new List<GameObject>(ProductCount);
            var products = new List<Component>(ProductCount);
            try
            {
                recorderObject = new GameObject("Codex Isolated Layout Continuity Recorder");
                recorder = recorderObject.AddComponent(recorderType);
                // Product.OnEnable registers through ProductMovementRecorder.Instance.
                // Point that singleton at this isolated recorder before creating any
                // fixture products so an idle scene recorder is never mutated.
                if (singletonField != null) singletonField.SetValue(null, recorder);
                MethodInfo setup = productType.GetMethod("Setup", BindingFlags.Instance | BindingFlags.Public);
                MethodInfo register = recorderType.GetMethod("RegisterProduct", BindingFlags.Instance | BindingFlags.Public);
                MethodInfo recordLayout = recorderType.GetMethod("RecordLayoutApplied", BindingFlags.Instance | BindingFlags.Public);
                MethodInfo start = recorderType.GetMethod("StartRecording", BindingFlags.Instance | BindingFlags.Public);
                MethodInfo stop = recorderType.GetMethod("StopRecording", BindingFlags.Instance | BindingFlags.Public);
                MethodInfo updateStatus = recorderType.GetMethod("UpdateLayoutSyncStatus", BindingFlags.Instance | BindingFlags.Public);
                PropertyInfo isRecordingProperty = recorderType.GetProperty("IsRecording");
                Require(setup != null && register != null && recordLayout != null && start != null
                    && stop != null && updateStatus != null && isRecordingProperty != null,
                    "A required production recorder/Product API was not found.");

                Type placementType = recorderType.GetNestedType("LayoutPlacement", BindingFlags.Public);
                ConstructorInfo placementConstructor = placementType?.GetConstructor(new[] {
                    typeof(int), typeof(string), typeof(Vector3), typeof(Vector3) });
                Require(placementConstructor != null, "Production LayoutPlacement constructor was not found.");
                var placementListType = typeof(List<>).MakeGenericType(placementType);

                for (int index = 0; index < ProductCount; index++)
                {
                    var productObject = new GameObject("LayoutContinuityProduct_" + index.ToString(CultureInfo.InvariantCulture));
                    productObjects.Add(productObject);
                    productObject.SetActive(false);
                    // Match the production Product's required component contract
                    // without spawning these isolated objects on a network.
                    productObject.AddComponent(networkIdentityType);
                    Component product = productObject.AddComponent(productType);
                    products.Add(product);
                    setup.Invoke(product, new object[] { 10000 + index, 1f });
                    productObject.transform.position = PositionFor(index, false);
                    productObject.transform.rotation = RotationFor(index, false);
                    productObject.SetActive(true);
                    register.Invoke(recorder, new[] { product });
                }

                // Layout A1 was selected before recording. Recorder must cache its
                // metadata and write the live A1 poses when recording begins.
                recordLayout.Invoke(recorder, new object[] {
                    "LayoutInitialized", 1, "SupermarketForZBLib2", FirstRevision, 0,
                    MakePlacements(products, placementListType, placementConstructor),
                    "research", "A1", 2, FirstHash, "pending" });
                StartRecording(start, recorder, firstCsv, isRecordingProperty);
                Thread.Sleep(10);

                // Load A2 while the same file stays open. The production writer
                // must put one complete live pose baseline in CSV and sidecar.
                for (int index = 0; index < products.Count; index++)
                {
                    Transform transform = ((Component)products[index]).transform;
                    transform.position = PositionFor(index, true);
                    transform.rotation = RotationFor(index, true);
                }
                recordLayout.Invoke(recorder, new object[] {
                    "FixedLayoutLoaded", 1, "SupermarketForZBLib2", SecondRevision, 0,
                    MakePlacements(products, placementListType, placementConstructor),
                    "research", "A2", 2, SecondHash, "pending" });

                // Exercise the production sampler, not a parallel writer: Update
                // detects the changed ProductState, calls CaptureProductData, and
                // enqueues its ordinary movement row.
                int movedIndex = 0;
                Vector3 movementPose = PositionFor(movedIndex, true) + new Vector3(3f, 0.25f, -0.5f);
                ((Component)products[movedIndex]).transform.position = movementPose;
                Thread.Sleep(10);
                recorderType.GetField("_sampleInterval", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.SetValue(recorder, 0f);
                MethodInfo update = recorderType.GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic);
                Require(update != null, "Production ProductMovementRecorder.Update was not found.");
                update.Invoke(recorder, null);

                // ACK is metadata only and must not produce another pose boundary.
                updateStatus.Invoke(recorder, new object[] { SecondRevision, "verified" });
                StopRecording(stop, recorder, isRecordingProperty);

                List<LayoutEventDto> firstEvents = ReadEvents(firstJsonl);
                Require(firstEvents.Count == 3, "Expected exactly A1, A2, and one sync status event.");
                Require(firstEvents[0].eventSequence == 1 && firstEvents[0].eventType == "LayoutInitialized",
                    "The recording's initial event is not the cached A1 baseline.");
                AssertSnapshot(firstEvents[0], "A1", FirstRevision, FirstHash, false);
                Require(firstEvents[1].eventSequence == 2 && firstEvents[1].eventType == "FixedLayoutLoaded",
                    "A2 is missing or out of sequence.");
                AssertSnapshot(firstEvents[1], "A2", SecondRevision, SecondHash, true);
                Require(firstEvents[2].eventSequence == 3 && firstEvents[2].eventType == "LayoutSyncStatus"
                    && firstEvents[2].syncStatus == "verified" && firstEvents[2].placements.Length == 0,
                    "The ACK must be a pose-free annotation after A2.");
                AssertCsvBaseline(firstCsv, firstEvents[0]);
                AssertCsvBaseline(firstCsv, firstEvents[1]);
                AssertOrdinaryMovementSample(firstCsv, 10000 + movedIndex, movementPose,
                    firstEvents[1].timePcMs);

                // The next recording starts from a live pose that differs from
                // cached A2, proving the current Product transforms take priority.
                Vector3 thirdPose = PositionFor(movedIndex, true) + new Vector3(50f, 0.5f, 1.25f);
                ((Component)products[movedIndex]).transform.position = thirdPose;
                StartRecording(start, recorder, secondCsv, isRecordingProperty);
                StopRecording(stop, recorder, isRecordingProperty);
                List<LayoutEventDto> restartedEvents = ReadEvents(secondJsonl);
                Require(restartedEvents.Count == 1, "Stop/Start must produce one new current-layout baseline.");
                AssertSnapshot(restartedEvents[0], "A2", SecondRevision, SecondHash, products);
                Require(restartedEvents[0].eventType == "LayoutInitialized"
                    && restartedEvents[0].syncStatus == "verified"
                    && restartedEvents[0].sessionId != firstEvents[0].sessionId,
                    "The restarted file must be a new session with the current A2 metadata.");
                AssertCsvBaseline(secondCsv, restartedEvents[0]);

                string result = "PASS: 206 actual Product components; pre-record A1 baseline, in-record A2 boundary, " +
                    "production movement sample, pose-free verified ACK, and Stop/Start live third-pose baseline. " +
                    "CSV/JSONL timestamps and poses match. Synthetic fixture only.";
                File.WriteAllText(validation, result + Environment.NewLine);
                return result;
            }
            finally
            {
                if (recorder != null)
                {
                    PropertyInfo isRecording = recorderType.GetProperty("IsRecording");
                    if (isRecording != null && (bool)isRecording.GetValue(recorder, null))
                        recorderType.GetMethod("StopRecording")?.Invoke(recorder, null);
                    MethodInfo unregister = recorderType.GetMethod("UnregisterProduct", BindingFlags.Instance | BindingFlags.Public);
                    if (unregister != null)
                        foreach (Component product in products)
                            if (product != null) unregister.Invoke(recorder, new object[] { product });
                }
                foreach (GameObject productObject in productObjects)
                    if (productObject != null) UnityEngine.Object.DestroyImmediate(productObject);
                if (recorderObject != null) UnityEngine.Object.DestroyImmediate(recorderObject);
                if (singletonField != null) singletonField.SetValue(null, previousSingleton);
            }
        }

        private static IList MakePlacements(IReadOnlyList<Component> products, Type listType, ConstructorInfo constructor)
        {
            IList placements = (IList)Activator.CreateInstance(listType);
            foreach (Component product in products)
                placements.Add(constructor.Invoke(new object[] {
                    (int)product.GetType().GetProperty("Id").GetValue(product, null), product.name,
                    product.transform.position, product.transform.eulerAngles }));
            return placements;
        }

        private static Vector3 PositionFor(int index, bool secondLayout)
        {
            return new Vector3(index * 0.01f + (secondLayout ? 20f : 0f),
                0.5f + (index % 5) * 0.1f, (index % 4) * 0.25f);
        }

        private static Quaternion RotationFor(int index, bool secondLayout)
        {
            return Quaternion.Euler(0f, (index * 7 + (secondLayout ? 90 : 0)) % 360, 0f);
        }

        private static void StartRecording(MethodInfo start, Component recorder, string path, PropertyInfo isRecording)
        {
            bool result = (bool)start.Invoke(recorder, new object[] { path });
            Require(result && (bool)isRecording.GetValue(recorder, null), "ProductMovementRecorder failed to start: " + path);
        }

        private static void StopRecording(MethodInfo stop, Component recorder, PropertyInfo isRecording)
        {
            stop.Invoke(recorder, null);
            Require(!(bool)isRecording.GetValue(recorder, null), "ProductMovementRecorder failed to stop cleanly.");
        }

        private static List<LayoutEventDto> ReadEvents(string path)
        {
            Require(File.Exists(path), "Missing recorder sidecar: " + path);
            return File.ReadAllLines(path).Where(line => !string.IsNullOrWhiteSpace(line))
                .Select(JsonUtility.FromJson<LayoutEventDto>).ToList();
        }

        private static void AssertSnapshot(LayoutEventDto value, string layoutId, int revision,
            string hash, bool secondLayout)
        {
            Require(value.layoutId == layoutId && value.layoutRevision == revision && value.layoutHash == hash,
                "Layout metadata mismatch for " + layoutId + ".");
            Require(value.placements != null && value.placements.Length == ProductCount,
                "Expected a complete " + ProductCount + "-product snapshot for " + layoutId + ".");
            int[] actualIds = value.placements.Select(placement => placement.productId).OrderBy(id => id).ToArray();
            Require(actualIds.SequenceEqual(Enumerable.Range(10000, ProductCount)),
                "Snapshot product IDs are missing, duplicated, or out of expected range.");
            foreach (PlacementDto placement in value.placements)
            {
                int index = placement.productId - 10000;
                Vector3 expected = PositionFor(index, secondLayout);
                Vector3 expectedRotation = RotationFor(index, secondLayout).eulerAngles;
                Require(Mathf.Abs(placement.position.x - expected.x) < 0.00001f
                    && Mathf.Abs(placement.position.y - expected.y) < 0.00001f
                    && Mathf.Abs(placement.position.z - expected.z) < 0.00001f
                    && Mathf.Abs(Mathf.DeltaAngle(placement.rotation.x, expectedRotation.x)) < 0.01f
                    && Mathf.Abs(Mathf.DeltaAngle(placement.rotation.y, expectedRotation.y)) < 0.01f
                    && Mathf.Abs(Mathf.DeltaAngle(placement.rotation.z, expectedRotation.z)) < 0.01f,
                    "Snapshot pose mismatch for product " + placement.productId + ".");
            }
        }

        private static void AssertSnapshot(LayoutEventDto value, string layoutId, int revision,
            string hash, IReadOnlyList<Component> products)
        {
            Require(value.layoutId == layoutId && value.layoutRevision == revision && value.layoutHash == hash,
                "Layout metadata mismatch for " + layoutId + ".");
            Require(value.placements != null && value.placements.Length == ProductCount,
                "Expected a complete " + ProductCount + "-product snapshot for " + layoutId + ".");
            var productById = products.ToDictionary(product =>
                (int)product.GetType().GetProperty("Id").GetValue(product, null));
            int[] actualIds = value.placements.Select(placement => placement.productId).OrderBy(id => id).ToArray();
            Require(actualIds.SequenceEqual(productById.Keys.OrderBy(id => id)),
                "Snapshot product IDs are missing or duplicated.");
            foreach (PlacementDto placement in value.placements)
            {
                Transform current = productById[placement.productId].transform;
                Vector3 expectedPosition = current.position;
                Vector3 expectedRotation = current.eulerAngles;
                Require(Mathf.Abs(placement.position.x - expectedPosition.x) < 0.00001f
                    && Mathf.Abs(placement.position.y - expectedPosition.y) < 0.00001f
                    && Mathf.Abs(placement.position.z - expectedPosition.z) < 0.00001f
                    && Mathf.Abs(Mathf.DeltaAngle(placement.rotation.x, expectedRotation.x)) < 0.01f
                    && Mathf.Abs(Mathf.DeltaAngle(placement.rotation.y, expectedRotation.y)) < 0.01f
                    && Mathf.Abs(Mathf.DeltaAngle(placement.rotation.z, expectedRotation.z)) < 0.01f,
                    "Restart baseline did not capture current live pose for product " + placement.productId + ".");
            }
        }

        private static void AssertOrdinaryMovementSample(string csvPath, int productId,
            Vector3 expectedPosition, long layoutBoundaryTimePcMs)
        {
            string[] matches = File.ReadAllLines(csvPath).Skip(1).Where(row =>
            {
                string[] fields = row.Split(',');
                return fields.Length == 11
                    && fields[2] != layoutBoundaryTimePcMs.ToString(CultureInfo.InvariantCulture)
                    && fields[3] == productId.ToString(CultureInfo.InvariantCulture)
                    && Mathf.Abs(float.Parse(fields[5], CultureInfo.InvariantCulture) - expectedPosition.x) < 0.00001f
                    && Mathf.Abs(float.Parse(fields[6], CultureInfo.InvariantCulture) - expectedPosition.y) < 0.00001f
                    && Mathf.Abs(float.Parse(fields[7], CultureInfo.InvariantCulture) - expectedPosition.z) < 0.00001f;
            }).ToArray();
            Require(matches.Length == 1,
                "Expected one ordinary movement row from production Update/CaptureProductData/EnqueueData.");
        }

        private static void AssertCsvBaseline(string csvPath, LayoutEventDto layoutEvent)
        {
            string[] rows = File.ReadAllLines(csvPath).Skip(1).ToArray();
            string[][] baseline = rows.Select(row => row.Split(','))
                .Where(fields => fields.Length == 11
                    && fields[2] == layoutEvent.timePcMs.ToString(CultureInfo.InvariantCulture))
                .ToArray();
            Require(baseline.Length == ProductCount,
                "CSV does not contain one complete baseline at sidecar timestamp " + layoutEvent.timePcMs + ".");
            var rowsById = baseline.ToDictionary(fields => int.Parse(fields[3], CultureInfo.InvariantCulture));
            foreach (PlacementDto placement in layoutEvent.placements)
            {
                string[] fields = rowsById[placement.productId];
                Require(Mathf.Abs(float.Parse(fields[5], CultureInfo.InvariantCulture) - placement.position.x) < 0.00001f
                    && Mathf.Abs(float.Parse(fields[6], CultureInfo.InvariantCulture) - placement.position.y) < 0.00001f
                    && Mathf.Abs(float.Parse(fields[7], CultureInfo.InvariantCulture) - placement.position.z) < 0.00001f
                    && Mathf.Abs(Mathf.DeltaAngle(float.Parse(fields[8], CultureInfo.InvariantCulture), placement.rotation.x)) < 0.01f
                    && Mathf.Abs(Mathf.DeltaAngle(float.Parse(fields[9], CultureInfo.InvariantCulture), placement.rotation.y)) < 0.01f
                    && Mathf.Abs(Mathf.DeltaAngle(float.Parse(fields[10], CultureInfo.InvariantCulture), placement.rotation.z)) < 0.01f,
                    "CSV baseline and sidecar pose disagree for product " + placement.productId + ".");
            }
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("[LayoutContinuity] " + message);
        }
    }
}
#endif
