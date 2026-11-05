#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.Build.Player;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Codex.Editor
{
    /// <summary>
    /// Isolated regression of the production S1 queue and automatic scanned-basket completion.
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
            Require(Object.FindObjectsOfType(listType).Length == 0,
                "Refusing to modify an existing experiment: active TaskList objects found.");
            string output = Path.GetFullPath(Path.Combine("Build", "StudyQueueValidation"));
            Directory.CreateDirectory(output);
            var report = new StringBuilder();
            GameObject fixture = null;
            object live = null;
            ChangeProbe probe = null;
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
                // server just to exercise the same non-Command progress core.
                originalWritable = (Func<bool>)writable.GetValue(live);
                originalRecording = (Func<bool>)recording.GetValue(live);
                writable.SetValue(live, (Func<bool>)(() => true));
                recording.SetValue(live, (Func<bool>)(() => false));
                probe = new ChangeProbe(live, rulesType);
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
                        int productId = ProductId(GetItem(live, index));
                        string before = FullHash(rulesType, live);
                        probe.Reset();
                        Require(!Apply(component, "", productId, 1), "An empty round token must be rejected.");
                        Require(!Apply(component, "stale-round", productId, 1), "A stale round token must be rejected.");
                        Require(!Apply(component, token, int.MaxValue, 1), "A product outside the current target scope must be rejected.");
                        Require(!Apply(component, token, productId, 2), "Unsupported progress deltas must be rejected.");
                        if (index < expected.Length - 1)
                            Require(!Apply(component, token, ProductId(GetItem(live, index + 1)), 1),
                                "A later target must not be credited before the current target.");
                        Require(FullHash(rulesType, live) == before && probe.Count == 0,
                            "Rejected progress must not mutate the list or send a SyncList update.");

                        // Exercise the exact server progress core invoked by the
                        // scanned-basket Command, not a manually completed row.
                        int nextId = index == 7 ? -1 : expected[index + 1];
                        Require(Apply(component, token, productId, 1), "The current scanned-basket target must be accepted.");
                        object settled = GetItem(live, index);
                        int status = Convert.ToInt32(taskType.GetField("Status").GetValue(settled));
                        Require((int)taskType.GetField("progress").GetValue(settled) == 1
                            && (status & 2) != 0 && (status & 8) != 0,
                            "One accepted basket entry must atomically preserve Completed for PC and add Archived for Quest.");
                        probe.RequireSingleAdvance(index, expected[index], nextId);
                        Require(CurrentId(rulesType, live) == nextId,
                            "Basket entry must move exactly one item without a checkout click, and must not wrap after item eight.");
                        string settledState = FullHash(rulesType, live);
                        probe.Reset();
                        Require(!Apply(component, token, productId, 1), "Duplicate credit for a settled product must be rejected.");
                        Require(!Apply(component, token, productId, -1), "An old product leaving the basket must not undo checkout or decrement the next item.");
                        Require(!Settle(component, token, expected[index]), "A late manual checkout must not advance an automatically settled item twice.");
                        Require(FullHash(rulesType, live) == settledState && probe.Count == 0,
                            "Duplicate/late events changed state or sent another SyncList update.");
                        Require(((IEnumerable)live).Cast<object>().Count() == 8,
                            "Automatic completion must retain all eight entries for the PC full list and recording snapshot.");
                        Require((string)CallStatic(rulesType, "ComputeDefinitionHash", live) == definitionHash,
                            "Automatic progress must not change the round's queue definition hash.");
                    }
                    Array reset = ToArray(taskType, (IEnumerable)CallStatic(rulesType, "ResetProgress", live));
                    Require(reset.Cast<object>().Select(Id).SequenceEqual(expected), "ResetProgress must preserve queue order.");
                    SetTasks(live, taskType, reset);
                    listType.GetField("ResearchRoundToken").SetValue(component, token + "-restart");
                    Require(CurrentId(rulesType, live) == expected[0], "Restart must return to the first item.");
                    string restartState = FullHash(rulesType, live);
                    int restartProduct = ProductId(GetItem(live, 0));
                    probe.Reset();
                    Require(!Apply(component, token, restartProduct, 1), "A delayed basket command from before restart must be rejected.");
                    Require(!Settle(component, token, expected[0]), "A delayed checkout from before restart must be rejected.");
                    Require(FullHash(rulesType, live) == restartState && probe.Count == 0, "Old-round events modified the restarted round.");
                    Require(Apply(component, token + "-restart", restartProduct, 1), "Restarted round must accept its new token.");
                    probe.RequireSingleAdvance(0, expected[0], expected[1]);
                    if (round == 1)
                    {
                        // A wrong scanned SKU is resolved at the settlement
                        // point, not at basket entry. It must archive the
                        // current cue as Failed|Archived, advance exactly one
                        // card, and reject a duplicate failure.
                        Array failureTasks = ToArray(taskType,
                            (IEnumerable)CallStatic(rulesType, "CreateForRound", round));
                        SetTasks(live, taskType, failureTasks);
                        listType.GetField("ResearchRoundToken").SetValue(component, "synthetic-failure-round");
                        int failureTarget = expected[0];
                        int ownProduct = ProductId(GetItem(live, 0));
                        int wrongProduct = ProductId(GetItem(live, 1));
                        probe.Reset();
                        Require(!(bool)Call(component, "TryFailStudyTarget", "synthetic-failure-round",
                            failureTarget, ownProduct), "A target's own product must not be treated as a failure.");
                        Require((bool)Call(component, "TryFailStudyTarget", "synthetic-failure-round",
                            failureTarget, wrongProduct), "A wrong settled SKU must fail the current cue.");
                        object failed = GetItem(live, 0);
                        int failedStatus = Convert.ToInt32(taskType.GetField("Status").GetValue(failed));
                        Require((int)taskType.GetField("progress").GetValue(failed) == 0
                            && (failedStatus & 16) != 0 && (failedStatus & 8) != 0,
                            "A wrong settlement must preserve zero progress and atomically set Failed|Archived.");
                        Require(probe.Count == 1 && CurrentId(rulesType, live) == expected[1],
                            "A failed settlement must advance exactly one ordered-study cue.");
                        Require(!(bool)Call(component, "TryFailStudyTarget", "synthetic-failure-round",
                            failureTarget, wrongProduct), "A duplicate failure must not advance twice.");
                    }
                    report.AppendLine("PASS R" + round + ": S1 order, 8 retained PC entries, basket-only automatic advance, failed settlement X transition, one atomic OP_SET with current next target visible in callback, stale/wrong/duplicate rejection, no decrement/no wrap, restart token.");
                }
                SetTasks(live, taskType, Array.CreateInstance(taskType, 0));
                Require(CurrentId(rulesType, live) == -1, "An empty list must have no current item.");
                Require(!Settle(fixture.GetComponent(listType), "synthetic-round-4-restart", 503),
                    "An empty list must not settle.");
                report.AppendLine("PASS all four queue hashes are distinct and order-sensitive; definition hashes exclude progress.");
                report.AppendLine("Scope: production rules, scanned-basket server core and actual SyncList callbacks; no headset/UI rendering/network transport claim.");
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
                probe?.Dispose();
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

        private static bool Apply(object component, string token, int productId, int delta) =>
            (bool)Call(component, "TryApplyStudyProgress", token, productId, delta);

        private static int ProductId(object task) => int.Parse(
            ((string)task.GetType().GetField("TargetScope").GetValue(task)).Split(',')[0],
            System.Globalization.CultureInfo.InvariantCulture);

        // Subscribe to the real generic Mirror callback without adding a
        // compile-time dependency on the hot-update TaskVo assembly. Capturing
        // state inside the callback detects intermediate Completed-only writes.
        private sealed class ChangeProbe : IDisposable
        {
            private readonly object live;
            private readonly Type rules;
            private readonly FieldInfo callbackField;
            private readonly Delegate listener;
            private string operation;
            private int index, oldStatus, newStatus, currentId, changedId;
            public int Count { get; private set; }

            public ChangeProbe(object list, Type rulesType)
            {
                live = list;
                rules = rulesType;
                callbackField = live.GetType().GetField("Callback");
                Type callbackType = callbackField.FieldType;
                ParameterExpression[] parameters = callbackType.GetMethod("Invoke").GetParameters()
                    .Select(parameter => Expression.Parameter(parameter.ParameterType, parameter.Name)).ToArray();
                MethodInfo record = GetType().GetMethod(nameof(Record), BindingFlags.NonPublic | BindingFlags.Instance);
                listener = Expression.Lambda(callbackType, Expression.Call(Expression.Constant(this), record,
                    Expression.Convert(parameters[0], typeof(object)), parameters[1],
                    Expression.Convert(parameters[2], typeof(object)), Expression.Convert(parameters[3], typeof(object))), parameters).Compile();
                callbackField.SetValue(live, Delegate.Combine((Delegate)callbackField.GetValue(live), listener));
            }

            private void Record(object op, int itemIndex, object oldItem, object newItem)
            {
                ++Count;
                operation = op.ToString();
                index = itemIndex;
                changedId = Id(newItem);
                oldStatus = Convert.ToInt32(oldItem.GetType().GetField("Status").GetValue(oldItem));
                newStatus = Convert.ToInt32(newItem.GetType().GetField("Status").GetValue(newItem));
                currentId = CurrentId(rules, live);
            }

            public void Reset() => Count = 0;

            public void RequireSingleAdvance(int expectedIndex, int expectedId, int nextId)
            {
                Require(Count == 1 && operation == "OP_SET" && index == expectedIndex && changedId == expectedId,
                    "Each basket completion must emit exactly one real SyncList OP_SET for the current target.");
                Require((oldStatus & 8) == 0 && (newStatus & 10) == 10 && currentId == nextId,
                    "SyncList callback must see the atomic Completed|Archived transition and the next current target.");
            }

            public void Dispose() => callbackField.SetValue(live,
                Delegate.Remove((Delegate)callbackField.GetValue(live), listener));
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
