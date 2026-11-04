#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.Build.Player;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Codex.Editor
{
    /// <summary>
    /// Isolated regression of the production S1 queue and settlement state machine.
    /// No scene stock, UI, recording session or global Mirror authority is modified.
    /// </summary>
    public static class CodexStudyQueueValidation
    {
        private static readonly int[][] ExpectedEIds =
        {
            new[] { 1, 2, 8, 3, 7, 4, 6, 5 },
            new[] { 2, 3, 1, 4, 8, 5, 7, 6 },
            new[] { 3, 4, 2, 5, 1, 6, 8, 7 },
            new[] { 4, 5, 3, 6, 2, 7, 1, 8 }
        };

        [MenuItem("Tools/Codex/Validate Study S1 Queue")]
        public static void Run()
        {
            Require(!EditorApplication.isPlaying, "Run the isolated queue fixture outside Play Mode.");
            Type rulesType = FindType("GameLogic.ResearchStudyV4Rules");
            foreach (object definition in (IEnumerable)rulesType.GetProperty("TargetDefinitions").GetValue(null))
            {
                string path = (string)definition.GetType().GetField("Icon").GetValue(definition);
                Sprite sprite = AssetDatabase.LoadAssetAtPath<Sprite>(path);
                Require(sprite != null && Mathf.Max(sprite.rect.width, sprite.rect.height) >= 256
                    && Mathf.Min(sprite.rect.width, sprite.rect.height) >= 32,
                    "Target artwork must import as a usable Sprite: " + path);
            }
            Type taskType = FindType("GameLogic.TaskVo");
            Type listType = FindType("GameLogic.TaskList");
            Type statusType = FindType("GameLogic.ETaskStatus");
            Require(Object.FindObjectsOfType(listType).Length == 0,
                "Refusing to modify an existing experiment: active TaskList objects found.");
            string output = Path.GetFullPath(Path.Combine("Build", "StudyQueueValidation"));
            Directory.CreateDirectory(output);
            var report = new StringBuilder();
            GameObject fixture = null;
            object live = null;
            Func<bool> originalWritable = null, originalRecording = null;
            Type syncType = FindType("Mirror.SyncObject");
            FieldInfo writable = syncType.GetField("IsWritable");
            FieldInfo recording = syncType.GetField("IsRecording");
            try
            {
                fixture = new GameObject("[Validation] S1 Queue (synthetic)");
                fixture.AddComponent(FindType("Mirror.NetworkIdentity"));
                Component component = fixture.AddComponent(listType);
                live = listType.GetField("m_TaskList").GetValue(component);
                // The fixture owns this temporary SyncList. Avoid starting a
                // server just to exercise the same non-Command settlement core.
                originalWritable = (Func<bool>)writable.GetValue(live);
                originalRecording = (Func<bool>)recording.GetValue(live);
                writable.SetValue(live, (Func<bool>)(() => true));
                recording.SetValue(live, (Func<bool>)(() => false));
                var hashes = new HashSet<string>();
                for (int round = 1; round <= 4; ++round)
                {
                    Array tasks = ToArray(taskType, (IEnumerable)CallStatic(rulesType, "CreateForRound", round));
                    int[] expected = ExpectedEIds[round - 1].Select(id => 499 + id).ToArray();
                    Require(tasks.Length == 8 && tasks.Cast<object>().Select(Id).SequenceEqual(expected),
                        "R" + round + " does not match the independently transcribed S1 Table S5 queue.");
                    Require((bool)CallStatic(rulesType, "IsValid", tasks), "S1 queue must retain all eight catalog definitions.");
                    string definitionHash = (string)CallStatic(rulesType, "ComputeDefinitionHash", tasks);
                    Require(!string.IsNullOrEmpty(definitionHash) && hashes.Add(definitionHash),
                        "Each round-specific queue must have its own nonempty definition hash.");
                    Array swapped = ToArray(taskType, tasks);
                    object first = swapped.GetValue(0);
                    swapped.SetValue(swapped.GetValue(1), 0);
                    swapped.SetValue(first, 1);
                    Require(definitionHash != (string)CallStatic(rulesType, "ComputeDefinitionHash", swapped),
                        "Swapping queue entries must change the handshake definition hash.");
                    string token = "synthetic-round-" + round;
                    SetTasks(live, taskType, tasks);
                    listType.GetField("ResearchRoundToken").SetValue(component, token);
                    Require(CurrentId(rulesType, live) == expected[0], "A round reset must present its first S1 item.");
                    string initialState = FullHash(rulesType, live);
                    Require(!Settle(component, token, expected[0]), "An uncompleted current item must not settle.");
                    Require(!Settle(component, token, expected[1]), "A later queue item must not settle out of order.");
                    Require(FullHash(rulesType, live) == initialState, "Rejected settlements must not mutate the list.");

                    for (int index = 0; index < expected.Length; ++index)
                    {
                        Require(CurrentId(rulesType, live) == expected[index], "Queue skipped or reordered an S1 target.");
                        Complete(live, taskType, statusType, index);
                        Require(CurrentId(rulesType, live) == expected[index],
                            "Basket completion alone must retain the current Quest card until settlement.");
                        string completedState = FullHash(rulesType, live);
                        Require(!Settle(component, "", expected[index]), "An empty round token must be rejected.");
                        Require(!Settle(component, "stale-round", expected[index]), "A stale round token must be rejected.");
                        Require(!Settle(component, token, expected[(index + 1) % expected.Length]),
                            "A wrong expected task ID must be rejected, including after the last item.");
                        Require(FullHash(rulesType, live) == completedState, "Invalid token/target changed live progress.");
                        Require(Settle(component, token, expected[index]), "A completed current target must settle once.");
                        object settled = GetItem(live, index);
                        int status = Convert.ToInt32(taskType.GetField("Status").GetValue(settled));
                        Require((status & 2) != 0 && (status & 8) != 0,
                            "Settled targets must preserve Completed for PC checkmarks and add Archived for Quest progression.");
                        string settledState = FullHash(rulesType, live);
                        Require(!Settle(component, token, expected[index]), "A repeated settlement must be idempotently rejected.");
                        Require(FullHash(rulesType, live) == settledState, "Repeated settlement changed state.");
                        Require(CurrentId(rulesType, live) == (index == 7 ? -1 : expected[index + 1]),
                            "Settlement must move exactly one item and must not wrap after item eight.");
                        Require(((IEnumerable)live).Cast<object>().Count() == 8,
                            "Settling must retain all eight entries for the PC full list and recording snapshot.");
                        Require((string)CallStatic(rulesType, "ComputeDefinitionHash", live) == definitionHash,
                            "Progress and settlement must not change the round's queue definition hash.");
                    }
                    Array reset = ToArray(taskType, (IEnumerable)CallStatic(rulesType, "ResetProgress", live));
                    Require(reset.Cast<object>().Select(Id).SequenceEqual(expected), "ResetProgress must preserve queue order.");
                    SetTasks(live, taskType, reset);
                    listType.GetField("ResearchRoundToken").SetValue(component, token + "-restart");
                    Require(CurrentId(rulesType, live) == expected[0], "Restart must return to the first item.");
                    Complete(live, taskType, statusType, 0);
                    Require(!Settle(component, token, expected[0]), "A delayed command from before restart must be rejected.");
                    Require(Settle(component, token + "-restart", expected[0]), "Restarted round must accept its new token.");
                    report.AppendLine("PASS R" + round + ": S1 order, 8 retained cards, ordered settlement, stale/wrong/duplicate rejection, no wrap, restart token.");
                }
                SetTasks(live, taskType, Array.CreateInstance(taskType, 0));
                Require(CurrentId(rulesType, live) == -1, "An empty list must have no current item.");
                Require(!Settle(fixture.GetComponent(listType), "synthetic-round-4-restart", 503),
                    "An empty list must not settle.");
                report.AppendLine("PASS all four queue hashes are distinct and order-sensitive; definition hashes exclude progress.");
                report.AppendLine("Scope: production rules and settlement core only; no headset/UI rendering/network transport claim.");
                File.WriteAllText(Path.Combine(output, "validation.txt"), report.ToString());
                Debug.Log("[StudyQueueValidation] PASS\n" + report + "Output: " + output);
            }
            catch (Exception error)
            {
                File.WriteAllText(Path.Combine(output, "validation.txt"), report + "FAIL: " + error);
                throw;
            }
            finally
            {
                if (live != null)
                {
                    writable.SetValue(live, originalWritable);
                    recording.SetValue(live, originalRecording);
                }
                if (fixture != null) Object.DestroyImmediate(fixture);
            }
        }

        public static void RunAndCompile()
        {
            Run();
            BuildTarget target = EditorUserBuildSettings.activeBuildTarget;
            string output = Path.GetFullPath("Build/StudyQueueValidation/Player-" + target);
            Directory.CreateDirectory(output);
            ScriptCompilationResult result = PlayerBuildInterface.CompilePlayerScripts(new ScriptCompilationSettings
            {
                target = target, group = BuildPipeline.GetBuildTargetGroup(target),
                options = ScriptCompilationOptions.DevelopmentBuild
            }, output);
            Require(result.assemblies != null, "Native player compiler returned no assemblies.");
            foreach (string assembly in new[] { "GameLogic", "GameMain.Runtime", "GameProto" })
                Require(result.assemblies.Any(path => Path.GetFileNameWithoutExtension(path) == assembly)
                    && File.Exists(Path.Combine(output, assembly + ".dll")), "Missing compiled player assembly " + assembly);
            File.WriteAllText(Path.Combine(output, "validation.txt"), "PASS native player compilation: " + target);
            Debug.Log("[StudyQueueValidation] PLAYER COMPILE PASS " + target);
        }

        private static int CurrentId(Type rulesType, object tasks)
        {
            object[] args = { tasks, null };
            bool hasCurrent = (bool)rulesType.GetMethod("TryGetCurrentTarget").Invoke(null, args);
            return hasCurrent ? Id(args[1]) : -1;
        }

        private static bool Settle(object component, string token, int expectedId) =>
            (bool)Call(component, "TrySettleResearchTarget", token, expectedId);

        private static string FullHash(Type rulesType, object tasks) =>
            (string)CallStatic(rulesType, "ComputeFullHash", tasks);

        private static int Id(object task) => (int)task.GetType().GetField("id").GetValue(task);

        private static object GetItem(object live, int index) => live.GetType().GetProperty("Item").GetValue(live, new object[] { index });

        private static void Complete(object live, Type taskType, Type statusType, int index)
        {
            object task = GetItem(live, index);
            taskType.GetField("progress").SetValue(task, 1);
            taskType.GetField("Status").SetValue(task, Enum.ToObject(statusType, 2));
            live.GetType().GetProperty("Item").SetValue(live, task, new object[] { index });
        }

        private static void SetTasks(object live, Type taskType, Array tasks)
        {
            Call(live, "Clear");
            MethodInfo add = live.GetType().GetMethod("Add", new[] { taskType });
            foreach (object task in tasks) add.Invoke(live, new[] { task });
        }

        private static Array ToArray(Type taskType, IEnumerable tasks)
        {
            object[] source = tasks.Cast<object>().ToArray();
            Array result = Array.CreateInstance(taskType, source.Length);
            for (int index = 0; index < source.Length; ++index) result.SetValue(source[index], index);
            return result;
        }

        private static Type FindType(string fullName) => AppDomain.CurrentDomain.GetAssemblies()
            .Select(assembly => assembly.GetType(fullName, false)).FirstOrDefault(type => type != null)
            ?? throw new InvalidOperationException("Missing production type " + fullName);

        private static object CallStatic(Type type, string name, params object[] args) =>
            type.GetMethod(name, BindingFlags.Public | BindingFlags.Static).Invoke(null, args);

        private static object Call(object target, string name, params object[] args) =>
            target.GetType().GetMethod(name, BindingFlags.Public | BindingFlags.Instance).Invoke(target, args);

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
#endif
