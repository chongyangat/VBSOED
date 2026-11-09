#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Codex.Editor
{
    /// <summary>Exercises the real low-frequency writer, queue/flush and JSON serialization, without a network session.</summary>
    public static class CodexShoppingRecordingValidation
    {
        private const string FirstLayoutHash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        private const string SecondLayoutHash = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

        [MenuItem("Tools/Codex/Validate Shopping Recording")]
        public static void Validate()
        {
#if MANAGER_SERVER
            Require(!EditorApplication.isPlaying, "Run the isolated writer fixture outside Play Mode.");
            Type recorderType = FindType("GameLogic.ProductMovementRecorder");
            Type listType = FindType("GameLogic.TaskList");
            Type taskType = FindType("GameLogic.TaskVo");
            Type rulesType = FindType("GameLogic.ResearchShoppingRoundRules");
            Type statusType = FindType("GameLogic.ETaskStatus");
            foreach (Type type in new[] { recorderType, listType, FindType("GameLogic.Product") })
                Require(Object.FindObjectsOfType(type).Length == 0,
                    "Refusing to touch an existing experiment: active " + type.Name + " objects found.");
            Require((bool)FindType("GameLogic.MainLogicSystem").GetProperty("ShoppingRoundInputAllowed").GetValue(null),
                "The existing experiment is switching layouts; leave it untouched.");

            string output = Path.GetFullPath(Path.Combine("Build", "ShoppingRecordingValidation",
                DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8)));
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "SYNTHETIC-NOT-HUMAN.txt"),
                "Synthetic recorder regression, not participant data. No products were instantiated. Layout hashes are synthetic; all five targets use the production catalog-2 scopes, labels and icons.\n");
            var report = new StringBuilder();
            GameObject recorderObject = null, taskObject = null, duplicateObject = null;
            Component recorder = null;
            object live = null;
            Func<bool> originalWritable = null, originalNetworkRecording = null;
            FieldInfo writableField = FindType("Mirror.SyncObject").GetField("IsWritable");
            FieldInfo recordingField = FindType("Mirror.SyncObject").GetField("IsRecording");
            FieldInfo singleton = recorderType.GetField("m_Instance", BindingFlags.Static | BindingFlags.NonPublic);
            object originalSingleton = singleton.GetValue(null);
            try
            {
                recorderObject = new GameObject("[Validation] Shopping Recorder");
                recorder = recorderObject.AddComponent(recorderType);
                singleton.SetValue(null, recorder);
                taskObject = NewTaskListObject("[Validation] Shopping List", listType);
                live = listType.GetField("m_TaskList").GetValue(taskObject.GetComponent(listType));
                // Mirror Weaver installs authority predicates that require an active
                // network. This fixture owns only this temporary list: make its local
                // setup writable and disable dirty-delta recording, without starting
                // a server or changing any global/network authority state.
                originalWritable = (Func<bool>)writableField.GetValue(live);
                originalNetworkRecording = (Func<bool>)recordingField.GetValue(live);
                writableField.SetValue(live, (Func<bool>)(() => true));
                recordingField.SetValue(live, (Func<bool>)(() => false));
                Array template = Template(taskType, statusType);
                Array first = ToArray(taskType, (IEnumerable)CallStatic(rulesType, "CreateForLayout", "A1", template));
                Array second = ToArray(taskType, (IEnumerable)CallStatic(rulesType, "CreateForLayout", "A2", template));
                string firstDefinition = Hash(rulesType, "ComputeDefinitionHash", first);
                string secondDefinition = Hash(rulesType, "ComputeDefinitionHash", second);
                Require(firstDefinition != secondDefinition, "Changing the five layout-bound SKUs must change the definition hash.");
                SetTasks(live, taskType, first);
                ApplyLayout(recorder, "A1", 1, FirstLayoutHash, "verified");
                Require(!(bool)Call(recorder, "RecordShoppingListSnapshot"), "A stopped recorder must not write list snapshots.");
                string before = Hash(rulesType, "ComputeFullHash", ToArray(taskType, (IEnumerable)live));
                Start(recorder, Path.Combine(output, "ProductMovement_Shopping.csv"));
                string firstPath = (string)recorderType.GetProperty("LayoutEventFilePath").GetValue(recorder);
                string firstSettlementPath = (string)recorderType.GetProperty("StudyTaskEventFilePath").GetValue(recorder);
                Require(File.Exists(firstSettlementPath), "Start Recording must open the dedicated study-task CSV.");
                Require(Hash(rulesType, "ComputeFullHash", ToArray(taskType, (IEnumerable)live)) == before,
                    "Starting Recording must not reset live TaskVo progress or definitions.");

                ApplyLayout(recorder, "A2", 2, SecondLayoutHash, "verified");
                Require(!(bool)Call(recorder, "RecordShoppingListSnapshot"), "A2 metadata must reject the still-active A1 shopping list.");
                SetTasks(live, taskType, second);
                ApplyLayout(recorder, "A2", 2, SecondLayoutHash, "failed");
                Require(!(bool)Call(recorder, "RecordShoppingListSnapshot"), "Failed layout synchronization must not become a list boundary.");
                ApplyLayout(recorder, "A2", 2, SecondLayoutHash, "verified");
                duplicateObject = NewTaskListObject("[Validation] Ambiguous Shopping List", listType);
                Require(!(bool)Call(recorder, "RecordShoppingListSnapshot"), "Multiple active lists must be rejected instead of choosing one.");
                Object.DestroyImmediate(duplicateObject); duplicateObject = null;
                Require((bool)Call(recorder, "RecordShoppingListSnapshot"), "The synchronized A2 list must be recorded.");
                object completed = Complete(live, taskType, statusType, 0, 7);
                Array partial = ToArray(taskType, (IEnumerable)live);
                Require(Hash(rulesType, "ComputeDefinitionHash", partial) == secondDefinition,
                    "Definition hash must not change as a shopping task progresses.");
                Require((bool)Call(recorder, "RecordShoppingListSnapshot"), "Current partial progress must be snapshot-able.");
                Require((bool)Call(recorder, "RecordResearchTaskCompleted", completed, 1, 5, false),
                    "Production task-success writer must accept the completed item.");
                Require((bool)Call(recorder, "RecordResearchTaskSettlement", 2, 3, "F", 1,
                    (int)taskType.GetField("id").GetValue(completed),
                    (string)taskType.GetField("TargetScope").GetValue(completed), 13,
                    true, "success", "synthetic_success", 0L),
                    "Started recording must accept a task settlement CSV row.");
                Require((bool)Call(recorder, "RecordResearchTaskSettlement", 2, 3, "F", 2,
                    (int)taskType.GetField("id").GetValue(completed),
                    (string)taskType.GetField("TargetScope").GetValue(completed), 999,
                    false, "failure", "wrong_product_at_settlement", 0L),
                    "Started recording must accept a failed task settlement CSV row.");
                Call(recorder, "StopRecording");
                List<JObject> firstRows = ReadAll(firstPath);
                Require(firstRows.Count == 4, "Rejected list attempts must not append a JSONL record.");
                CheckSnapshot(firstRows[0], first, "A1", 1, FirstLayoutHash, firstDefinition);
                CheckSnapshot(firstRows[1], second, "A2", 2, SecondLayoutHash, secondDefinition);
                CheckSnapshot(firstRows[2], partial, "A2", 2, SecondLayoutHash, secondDefinition);
                CheckSuccess(firstRows[3], 5, 1, false);
                string[] firstSettlementRows = File.ReadAllLines(firstSettlementPath);
                Require(firstSettlementRows.Length == 3 && firstSettlementRows[0].Contains("roundIndex")
                    && firstSettlementRows[1].Contains(",2,3,F,") && firstSettlementRows[1].Contains(",13,1,success,")
                    && firstSettlementRows[2].Contains(",999,0,failure,"),
                    "Study-task CSV must preserve round/start/group, sequence/task, actual product and success/failure result.");
                Require(firstRows[0]["shoppingTasks"].All(task => (int)task["progress"] == 0),
                    "Recording must include all five not-yet-completed targets before any success event.");
                report.AppendLine("PASS initial five-item list; A1/A2 binding; rejected mismatches, failed sync and ambiguous lists; exact task fields/hash and valid task-success JSON.");

                string partialFullHash = Hash(rulesType, "ComputeFullHash", partial);
                Start(recorder, Path.Combine(output, "ProductMovement_Shopping_Restart.csv"));
                string secondPath = (string)recorderType.GetProperty("LayoutEventFilePath").GetValue(recorder);
                Require(Hash(rulesType, "ComputeFullHash", ToArray(taskType, (IEnumerable)live)) == partialFullHash,
                    "Restart Recording must preserve current A2 progress, status and score.");
                object last = null;
                for (int i = 1; i < 5; ++i)
                {
                    last = Complete(live, taskType, statusType, i, i + 7);
                    Require((bool)Call(recorder, "RecordResearchTaskCompleted", last, i + 1, 5, false),
                        "Each additional completed item must serialize.");
                }
                Require((bool)Call(recorder, "RecordResearchTaskCompleted", last, 5, 5, true),
                    "The production whole-round writer must serialize its boolean and closing object delimiter.");
                Array complete = ToArray(taskType, (IEnumerable)live);
                Require((bool)Call(recorder, "RecordShoppingListSnapshot"), "Completed-round state must remain recordable.");
                Call(recorder, "StopRecording");
                List<JObject> secondRows = ReadAll(secondPath);
                Require(secondRows.Count == 7, "Restart output must include one current snapshot, four task successes, one round success and one final snapshot.");
                CheckSnapshot(secondRows[0], partial, "A2", 2, SecondLayoutHash, secondDefinition);
                for (int i = 1; i < 5; ++i) CheckSuccess(secondRows[i], i + 5, i + 1, false);
                CheckSuccess(secondRows[5], 9, 5, true);
                CheckSnapshot(secondRows[6], complete, "A2", 2, SecondLayoutHash, secondDefinition);
                Require((string)firstRows[0]["sessionId"] != (string)secondRows[0]["sessionId"],
                    "Separate Recording sessions require distinct session IDs.");
                Require(Hash(rulesType, "ComputeDefinitionHash", complete) == secondDefinition,
                    "Completion and recording restarts must retain the selected list definition hash.");
                report.AppendLine("PASS Stop flushes every queued record; Restart begins with current A2 state without resetting progress; all success booleans parse; each session has ordered events and its own ID.");
                // Recording may begin before TaskSystem has received its first synchronized list.
                SetTasks(live, taskType, Array.CreateInstance(taskType, 0));
                ApplyLayout(recorder, "A1", 3, FirstLayoutHash, "verified");
                Start(recorder, Path.Combine(output, "ProductMovement_Shopping_EarlyStart.csv"));
                string thirdPath = (string)recorderType.GetProperty("LayoutEventFilePath").GetValue(recorder);
                Require(!(bool)Call(recorder, "RecordShoppingListSnapshot"),
                    "Early Recording must reject an empty list instead of recording a wrong definition.");
                Require((long)recorderType.GetField("_layoutEventSequence", BindingFlags.Instance | BindingFlags.NonPublic)
                    .GetValue(recorder) == 0L, "No list event may be queued before the task list becomes ready.");
                SetTasks(live, taskType, first);
                string readyHash = Hash(rulesType, "ComputeFullHash", ToArray(taskType, (IEnumerable)live));
                Require((bool)Call(recorder, "RecordShoppingListSnapshot"),
                    "Task readiness after early Recording must write the first complete list.");
                Require(Hash(rulesType, "ComputeFullHash", ToArray(taskType, (IEnumerable)live)) == readyHash,
                    "Recording the ready list must not mutate task progress or definitions.");
                Call(recorder, "StopRecording");
                List<JObject> thirdRows = ReadAll(thirdPath);
                Require(thirdRows.Count == 1, "Early Recording must contain exactly one complete list after readiness, with no empty/stale predecessor.");
                CheckSnapshot(thirdRows[0], first, "A1", 3, FirstLayoutHash, firstDefinition);
                Require((string)thirdRows[0]["sessionId"] != (string)firstRows[0]["sessionId"]
                    && (string)thirdRows[0]["sessionId"] != (string)secondRows[0]["sessionId"],
                    "The early-start recording must have its own session ID.");
                report.AppendLine("PASS early Recording queues no empty/stale shopping list; task readiness writes exactly one full A1 definition/state and Stop flushes it. JSONL event counts: 4 / 7 / 1.");
                // The authoritative writer must preserve every one of the nine
                // new lists, rather than only exercising a round-1/round-2 pair.
                string[] layoutIds = { "A1", "A2", "A3", "B1", "B2", "B3", "C1", "C2", "C3" };
                var nineTasks = new List<Array>();
                for (int index = 0; index < layoutIds.Length; ++index)
                {
                    string layoutId = layoutIds[index];
                    Array tasks = ToArray(taskType, (IEnumerable)CallStatic(rulesType, "CreateForLayout", layoutId, template));
                    nineTasks.Add(tasks);
                    ApplyLayout(recorder, layoutId, 100 + index, (index + 1).ToString("x").PadLeft(64, '0'), "verified");
                    SetTasks(live, taskType, tasks);
                    if (index == 0) Start(recorder, Path.Combine(output, "ProductMovement_Shopping_NineRounds.csv"));
                    else Require((bool)Call(recorder, "RecordShoppingListSnapshot"), "Every confirmed round must record its complete list.");
                }
                string ninePath = (string)recorderType.GetProperty("LayoutEventFilePath").GetValue(recorder);
                Call(recorder, "StopRecording");
                List<JObject> nineRows = ReadAll(ninePath);
                Require(nineRows.Count == 9, "The three-material, three-round recording needs exactly nine list snapshots.");
                for (int index = 0; index < layoutIds.Length; ++index)
                    CheckSnapshot(nineRows[index], nineTasks[index], layoutIds[index], 100 + index,
                        (index + 1).ToString("x").PadLeft(64, '0'), Hash(rulesType, "ComputeDefinitionHash", nineTasks[index]));
                report.AppendLine("PASS all nine catalog-2 layouts write their five actual SKU definitions, quantities and clear state in order.");
                File.WriteAllText(Path.Combine(output, "validation.txt"), report.ToString());
                Debug.Log("[ShoppingRecordingValidation] " + report + "Output: " + output);
            }
            catch (Exception error)
            {
                File.WriteAllText(Path.Combine(output, "validation.txt"), report + "FAIL: " + error);
                throw;
            }
            finally
            {
                if (recorder != null && (bool)recorderType.GetProperty("IsRecording").GetValue(recorder)) Call(recorder, "StopRecording");
                if (live != null)
                {
                    writableField.SetValue(live, originalWritable);
                    recordingField.SetValue(live, originalNetworkRecording);
                }
                if (duplicateObject != null) Object.DestroyImmediate(duplicateObject);
                if (taskObject != null) Object.DestroyImmediate(taskObject);
                if (recorderObject != null) Object.DestroyImmediate(recorderObject);
                singleton.SetValue(null, originalSingleton);
            }
#else
            throw new InvalidOperationException("Shopping recording validation requires the PC MANAGER_SERVER target.");
#endif
        }

        public static void ValidateQuestTimingAndCompile()
        {
#if MANAGER_SERVER
            ValidateQuestTrialTiming();
            CodexManagerRecordingValidation.Validate();
#endif
            CodexStudyQueueValidation.RunAndCompile();
        }

        [MenuItem("Tools/Codex/Validate Quest Trial Timing Recording")]
        public static void ValidateQuestTrialTiming()
        {
#if MANAGER_SERVER
            Require(!EditorApplication.isPlaying, "Run this writer fixture outside Play Mode.");
            Type recorderType = FindType("GameLogic.ProductMovementRecorder");
            foreach (Type type in new[] { recorderType, FindType("GameLogic.Product"), FindType("GameLogic.TaskList") })
                Require(Object.FindObjectsOfType(type).Length == 0, "Active experiment component: " + type.Name);

            string output = Path.GetFullPath(Path.Combine("Build", "QuestTrialTimingValidation", Guid.NewGuid().ToString("N")));
            var fixture = new GameObject("[Synthetic] Quest Trial Writer");
            Component recorder = null;
            try
            {
                recorder = fixture.AddComponent(recorderType);
                object task = Activator.CreateInstance(FindType("GameLogic.TaskVo"));
                Set(task, "id", 7);
                Set(task, "target", 1);
                Set(task, "TargetScope", "41,42");
                Type stampType = FindType("GameLogic.QuestTrialStamp");
                object Stamp(long us, long pcMs = 0)
                {
                    object stamp = Activator.CreateInstance(stampType);
                    Set(stamp, "QuestUs", us);
                    Set(stamp, "ClockId", "synthetic-clock");
                    Set(stamp, "AlignedPcMs", pcMs);
                    return stamp;
                }

                void Mark(string token, long us, bool grab = false, int round = 1) =>
                    Call(recorder, "RecordQuestTrialMark", token, task, 1, grab ? 41 : -1, Stamp(us), grab, "F", 2, round,
                        grab ? "Left" : "", grab ? us - 100000 : -1L);
                void Settle(string token, long us, int product = 41, bool success = true, int round = 1, long pcMs = 0) =>
                    Call(recorder, "RecordQuestTrialSettlement", token, task, 1, product, Stamp(us, pcMs),
                        success, success ? "success" : "wrong_product", "F", 2, round, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                void Menu(string kind, long us, bool open, bool initial = false)
                {
                    object observation = Activator.CreateInstance(FindType("GameLogic.QuestTrialObservation"));
                    Set(observation, "Kind", Enum.Parse(FindType("GameLogic.QuestTrialMarker"), kind));
                    Set(observation, "Stamp", Stamp(us));
                    Set(observation, "MenuOpen", open);
                    Set(observation, "InitialDisplay", initial);
                    Call(recorder, "RecordQuestMenu", "round-a", task, 1, observation, "F", 2, 1);
                }
                string PathFor(string property) => (string)recorderType.GetProperty(property).GetValue(recorder);

                Start(recorder, Path.Combine(output, "ProductMovement_SyntheticTrials.csv"));
                string csv = PathFor("StudyTaskEventFilePath"), json = PathFor("LayoutEventFilePath");
                Menu("MenuBaseline", 900000, false);
                Menu("MenuOpened", 990000, true, true);
                Mark("round-a", 1000000);
                Menu("MenuClosed", 1050000, false);
                Mark("round-a", 1100000);
                Menu("MenuOpened", 1110000, true);
                Menu("MenuClosed", 1200000, false);
                Mark("round-a", 1234125, true);
                Mark("round-a", 1250000, true);
                const long alignedBasket = 1780000000123L;
                Settle("round-a", 1734625, pcMs: alignedBasket);
                Settle("round-a", 2100000);
                Mark("round-b", 3000000, round: 2);
                Settle("round-b", 3400000, round: 2);
                Mark("wrong", 4000000);
                Mark("wrong", 4100000, true);
                Settle("wrong", 4400000, 99, false);
                Mark("copy", 5000000);
                Mark("copy", 5200000, true);
                Settle("copy", 5500000, 42);
                Mark("partial", 6000000);
                Mark("partial", 6100000, true);
                Call(recorder, "StopRecording");

                var rows = ReadTrialSettlements(csv);
                Require(rows.Count == 4, "Duplicate or incomplete trials created a settlement row.");
                var first = rows["round-a:1"];
                Require(first["t0QuestUs"] == "1000000" && first["tGQuestUs"] == "1234125" &&
                    first["tBQuestUs"] == "1734625" && first["grabProductId"] == "41" &&
                    first["timingStatus"] == "complete" && first["grabHand"] == "Left" &&
                    first["grabStartQuestUs"] == "1134125" && first["questClockId"] == "synthetic-clock" &&
                    first["basketAttemptQuestUs"] == "1734625" &&
                    long.Parse(first["pcConfirmedUnixMs"], CultureInfo.InvariantCulture) > 0,
                    "A duplicate replaced an original stage or the writer lost its hand, clock, or PC confirmation.");
                Require(decimal.Parse(first["searchToGrabMs"], CultureInfo.InvariantCulture) == 234.125m &&
                    decimal.Parse(first["grabToBasketMs"], CultureInfo.InvariantCulture) == 500.5m,
                    "Durations must use the recorded Quest microseconds.");
                var second = rows["round-b:1"];
                Require(second["roundIndex"] == "2" && second["t0QuestUs"] == "3000000" &&
                    second["tBQuestUs"] == "3400000" && second["tGQuestUs"] == "" &&
                    second["searchToGrabMs"] == "" && second["grabToBasketMs"] == "" &&
                    second["timingStatus"] != "complete", "A missing grab borrowed a stage from the previous round.");
                var wrong = rows["wrong:1"];
                Require(wrong["actualProductId"] == "99" && wrong["success"] == "0" &&
                    wrong["timingStatus"] == "wrong_product" && wrong["tGQuestUs"] == "4100000" &&
                    wrong["tBQuestUs"] == "" && wrong["basketAttemptQuestUs"] == "4400000" &&
                    wrong["grabToBasketMs"] == "", "A failed attempt acquired a basket stage or lost its attempt time.");
                var copy = rows["copy:1"];
                Require(copy["grabProductId"] == "41" && copy["actualProductId"] == "42" &&
                    copy["tGQuestUs"] == "5200000" && copy["tBQuestUs"] == "5500000" &&
                    copy["grabToBasketMs"] == "" && copy["timingStatus"] == "different_grab_instance",
                    "Changing physical copies must preserve both IDs and exclude the carry interval.");

                var stages = ReadAll(json).Where(row => row["trialId"] != null).ToList();
                var firstEvents = stages.Where(row => (string)row["trialId"] == "round-a:1").ToList();
                var menuEvents = firstEvents.Where(row => ((string)row["eventType"]).StartsWith("Menu", StringComparison.Ordinal)).ToList();
                Require(menuEvents.Select(row => (string)row["eventType"]).SequenceEqual(
                    new[] { "MenuStateAtTrialStart", "MenuOpened", "MenuClosed", "MenuOpened", "MenuClosed" }) &&
                    menuEvents.Select(row => (long)row["questUs"]).SequenceEqual(new[] { 900000L, 990000L, 1050000L, 1110000L, 1200000L }) &&
                    menuEvents.Select(row => (bool)row["menuOpen"]).SequenceEqual(new[] { false, true, false, true, false }) &&
                    menuEvents.Select(row => (bool)row["initialDisplay"]).SequenceEqual(new[] { false, true, false, false, false }),
                    "The raw menu timeline must distinguish the initial display, subsequent re-open and closed periods.");
                string[] stageNames = { "QuestCuePresented", "QuestStableGrab", "QuestBasketAccepted" };
                var firstStages = firstEvents.Where(row => stageNames.Contains((string)row["eventType"])).ToList();
                Require(firstStages.Select(row => (string)row["eventType"]).SequenceEqual(
                    stageNames) &&
                    firstStages.Select(row => (long)row["questUs"]).SequenceEqual(new[] { 1000000L, 1234125L, 1734625L }),
                    "JSONL must retain the first source stamp exactly once at each stage.");
                Require(firstStages.All(row => (string)row["questClockId"] == "synthetic-clock") &&
                    firstStages[0]["alignedPcMs"] == null && firstStages[1]["alignedPcMs"] == null &&
                    (long)firstStages[2]["alignedPcMs"] == alignedBasket, "An unavailable PC alignment was invented or a supplied alignment lost.");
                Require(!stages.Any(row => (string)row["trialId"] == "wrong:1" && (string)row["eventType"] == "QuestBasketAccepted") &&
                    stages.Count(row => (string)row["trialId"] == "partial:1") == 2,
                    "Unsettled stage marks must survive Stop, and a wrong basket cannot log an accepted stage.");

                Mark("partial", 6200000);
                Start(recorder, Path.Combine(output, "ProductMovement_SyntheticRestart.csv"));
                string restartCsv = PathFor("StudyTaskEventFilePath"), restartJson = PathFor("LayoutEventFilePath");
                Settle("partial", 6500000);
                Call(recorder, "StopRecording");
                var restarted = ReadTrialSettlements(restartCsv)["partial:1"];
                Require(restarted["sessionId"] != first["sessionId"] && restarted["t0QuestUs"] == "" &&
                    restarted["tGQuestUs"] == "" && restarted["tBQuestUs"] == "6500000" &&
                    restarted["searchToGrabMs"] == "" && restarted["grabToBasketMs"] == "" &&
                    restarted["timingStatus"] != "complete", "Restart carried stages into a new recording.");
                JObject restartStage = ReadAll(restartJson).Single(row => stageNames.Contains((string)row["eventType"]));
                Require((string)restartStage["eventType"] == "QuestBasketAccepted" &&
                    (long)restartStage["questUs"] == 6500000 && restartStage["alignedPcMs"] == null,
                    "A late-start recording must contain only the observed stage.");
                File.WriteAllText(Path.Combine(output, "validation.txt"),
                    "PASS synthetic Quest trial writer: original times, duplicate suppression, round and session isolation, missing grab, wrong product, changed copy and menu timeline.\n");
                Debug.Log("[QuestTrialTimingValidation] PASS " + output);
            }
            finally
            {
                if (recorder != null && (bool)recorderType.GetProperty("IsRecording").GetValue(recorder))
                    Call(recorder, "StopRecording");
                Object.DestroyImmediate(fixture);
            }
#else
            throw new InvalidOperationException("Quest trial timing validation requires the PC MANAGER_SERVER target.");
#endif
        }

        private static Dictionary<string, Dictionary<string, string>> ReadTrialSettlements(string path)
        {
            string[] lines = File.ReadAllLines(path, Encoding.UTF8);
            string[] names = lines[0].Split(',');
            // All fixture fields are single-line. A comma inside the quoted target scope is part of its field.
            var rows = new Dictionary<string, Dictionary<string, string>>();
            foreach (string line in lines.Skip(1))
            {
                var fields = new List<string>();
                var value = new StringBuilder();
                bool quoted = false;
                foreach (char c in line)
                {
                    if (c == '"') quoted = !quoted;
                    else if (c == ',' && !quoted) { fields.Add(value.ToString()); value.Clear(); }
                    else value.Append(c);
                }
                fields.Add(value.ToString());
                Require(!quoted && names.Length == fields.Count, "Malformed settlement CSV row: " + line);
                var row = names.Zip(fields, (name, field) => new { name, field }).ToDictionary(pair => pair.name, pair => pair.field);
                rows.Add(row["trialId"], row);
            }
            return rows;
        }

        private static GameObject NewTaskListObject(string name, Type listType)
        {
            var instance = new GameObject(name);
            instance.AddComponent(FindType("Mirror.NetworkIdentity"));
            instance.AddComponent(listType);
            return instance;
        }
        private static Array Template(Type taskType, Type statusType)
        {
            string[] scopes = { "25,26", "97,98,99,100", "131,132", "145,146", "63,64,65,66" };
            Array tasks = Array.CreateInstance(taskType, 5);
            for (int i = 0; i < 5; ++i)
            {
                object task = Activator.CreateInstance(taskType);
                Set(task, "id", i + 5); Set(task, "GroupId", 10002); Set(task, "target", 1);
                Set(task, "TargetScope", scopes[i]); Set(task, "Status", Enum.ToObject(statusType, 1));
                Set(task, "name", "验证商品\"" + i + "\"\n仅用于回归");
                Set(task, "imageUrl", "Assets/Validation/图标_" + i + ".png");
                tasks.SetValue(task, i);
            }
            return tasks;
        }
        private static object Complete(object live, Type taskType, Type statusType, int index, int score)
        {
            PropertyInfo item = live.GetType().GetProperty("Item");
            object task = item.GetValue(live, new object[] { index });
            Set(task, "progress", 1); Set(task, "Score", score); Set(task, "Status", Enum.ToObject(statusType, 2));
            item.SetValue(live, task, new object[] { index });
            return task;
        }
        private static void SetTasks(object live, Type taskType, Array tasks)
        {
            live.GetType().GetMethod("Clear").Invoke(live, null);
            MethodInfo add = live.GetType().GetMethod("Add", new[] { taskType });
            foreach (object task in tasks) add.Invoke(live, new[] { task });
        }
        private static Array ToArray(Type taskType, IEnumerable source)
        {
            object[] items = source.Cast<object>().ToArray();
            Array result = Array.CreateInstance(taskType, items.Length);
            for (int i = 0; i < items.Length; ++i) result.SetValue(items[i], i);
            return result;
        }
        private static void ApplyLayout(Component recorder, string id, int revision, string hash, string status)
        {
            Type placement = recorder.GetType().GetNestedType("LayoutPlacement");
            Call(recorder, "RecordLayoutApplied", "LayoutReset", 1, "SYNTHETIC-ShoppingRecorder", revision, 0,
                Array.CreateInstance(placement, 0), "research", id, 3, hash, status);
        }
        private static void Start(Component recorder, string path) =>
            Require((bool)Call(recorder, "StartRecording", path), "Production recorder failed to open " + path);
        private static List<JObject> ReadAll(string path)
        {
            Require(File.Exists(path), "Production JSONL output was not created.");
            var rows = new List<JObject>();
            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                // Strictly parse every line; malformed booleans/missing '}' cannot hide behind substring assertions.
                JObject row = JObject.Parse(line);
                Require((long)row["eventSequence"] == rows.Count + 1, "Event sequence must be continuous after flush.");
                Require(!string.IsNullOrEmpty((string)row["sessionId"]) && (long)row["timePcMs"] > 0,
                    "Every event needs its session and PC timestamp.");
                if (rows.Count > 0) Require((string)row["sessionId"] == (string)rows[0]["sessionId"], "One file cannot mix sessions.");
                rows.Add(row);
            }
            return rows;
        }
        private static void CheckSnapshot(JObject row, Array tasks, string layout, int revision, string layoutHash, string definitionHash)
        {
            Require((string)row["eventType"] == "ShoppingListSnapshot", "Expected a complete list boundary.");
            Require((string)row["layoutId"] == layout && (int)row["layoutRevision"] == revision
                && (string)row["layoutHash"] == layoutHash && (string)row["syncStatus"] == "verified", "Snapshot layout metadata mismatch.");
            Require((int)row["shoppingCatalogVersion"] == 2 && (int)row["shoppingHashVersion"] == 2
                && (string)row["shoppingListId"] == layout && (string)row["shoppingListHash"] == definitionHash, "Selected definition/hash identity mismatch.");
            var recorded = (JArray)row["shoppingTasks"];
            Require(recorded != null && recorded.Count == 5, "Snapshot must contain every target, including unfinished ones.");
            for (int i = 0; i < 5; ++i)
            {
                object task = tasks.GetValue(i);
                foreach (string field in new[] { "id", "GroupId", "name", "TargetScope", "imageUrl", "target", "progress", "Status", "Score" })
                {
                    string jsonField = field == "id" ? "taskId" : field == "GroupId" ? "groupId"
                        : field == "TargetScope" ? "targetScope" : field == "Status" ? "status" : field == "Score" ? "score" : field;
                    object expected = task.GetType().GetField(field).GetValue(task);
                    if (expected is Enum) expected = Convert.ToInt32(expected);
                    Require(JToken.DeepEquals(recorded[i][jsonField], JToken.FromObject(expected)), "Task snapshot differs at " + i + "." + jsonField);
                }
            }
        }
        private static void CheckSuccess(JObject row, int taskId, int completedCount, bool wholeRound)
        {
            Require((string)row["eventType"] == (wholeRound ? "ShoppingRoundCompleted" : "ShoppingTaskCompleted"), "Wrong success event kind.");
            Require(row["success"].Type == JTokenType.Boolean && (bool)row["success"], "Success must be a valid JSON boolean.");
            Require(row["roundCompleted"].Type == JTokenType.Boolean && (bool)row["roundCompleted"] == wholeRound, "Round completion boolean mismatch.");
            Require((int)row["taskId"] == taskId && (int)row["completedTaskCount"] == completedCount
                && (int)row["totalTaskCount"] == 5 && (int)row["progress"] == 1 && (int)row["target"] == 1
                && (string)row["layoutId"] == "A2" && (int)row["layoutRevision"] == 2, "Task-success metadata/state mismatch.");
        }
        private static void Set(object owner, string field, object value) => owner.GetType().GetField(field).SetValue(owner, value);
        private static object Call(object owner, string method, params object[] args)
        {
            MethodInfo selected = owner.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(candidate => candidate.Name == method
                    && candidate.GetParameters().Length == args.Length)
                .FirstOrDefault();
            if (selected == null)
                throw new MissingMethodException(owner.GetType().FullName, method + "(" + args.Length + ")");
            return selected.Invoke(owner, args);
        }
        private static object CallStatic(Type type, string method, params object[] args) => type.GetMethod(method).Invoke(null, args);
        private static string Hash(Type rules, string method, Array tasks) => (string)CallStatic(rules, method, tasks);
        private static Type FindType(string name) => AppDomain.CurrentDomain.GetAssemblies()
            .Select(assembly => assembly.GetType(name, false)).FirstOrDefault(type => type != null)
            ?? throw new InvalidOperationException("Production type not loaded: " + name);
        private static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException(message); }
    }
}
#endif
