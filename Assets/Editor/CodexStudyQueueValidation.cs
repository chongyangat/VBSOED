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
    /// Isolated regression of the production S1 queue and one scanned-basket attempt per item.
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
                // server just to exercise the same non-Command settlement core.
                originalWritable = (Func<bool>)writable.GetValue(live);
                originalRecording = (Func<bool>)recording.GetValue(live);
                writable.SetValue(live, (Func<bool>)(() => true));
                recording.SetValue(live, (Func<bool>)(() => false));
                probe = new ChangeProbe(live, rulesType, component);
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
                    Call(component, "SetResearchRoundToken", token);
                    Require(CurrentId(rulesType, live) == expected[0], "A round reset must present its first S1 item.");
                    string initialState = FullHash(rulesType, live);
                    Require(!Settle(component, token, expected[0]), "An uncompleted current item must not settle.");
                    Require(!Settle(component, token, expected[1]), "A later queue item must not settle out of order.");
                    Require(FullHash(rulesType, live) == initialState, "Rejected settlements must not mutate the list.");

                    int acceptedAttempts = 0;
                    var attemptedProducts = new HashSet<int>();
                    for (int index = 0; index < expected.Length; ++index)
                    {
                        Require(CurrentId(rulesType, live) == expected[index], "Queue skipped or reordered an S1 target.");
                        bool success = (round + index) % 2 == 0;
                        // The other physical copy belongs to a different real
                        // catalog target. It must fail THIS cue, without silently
                        // fulfilling that product's later queue entry.
                        int productId = success ? ProductId(GetItem(live, index))
                            : ProductId(GetItem(live, (index + 1) % expected.Length), 1);
                        Require(attemptedProducts.Add(productId), "Fixture attempts must use distinct physical product IDs.");
                        string before = FullHash(rulesType, live);
                        probe.Reset();
                        Require(!Attempt(component, "", expected[index], productId), "An empty round token must be rejected.");
                        Require(!Attempt(component, "stale-round", expected[index], productId), "A stale round token must be rejected.");
                        Require(!Attempt(component, token, expected[index], -1), "A missing actual product must be rejected.");
                        if (index < expected.Length - 1)
                            Require(!Attempt(component, token, expected[index + 1], productId),
                                "An attempt bound to a later cue must not settle the current cue.");
                        if (index > 0)
                            Require(!Attempt(component, token, expected[index - 1], productId),
                                "An old cue's delayed attempt must not be reinterpreted against the current cue.");
                        Require(FullHash(rulesType, live) == before && probe.Count == 0,
                            "Rejected attempts must not mutate the list or send a SyncList update.");

                        // Exercise the exact server core invoked by the basket
                        // Command for BOTH outcomes, without a checkout click.
                        int nextId = index == 7 ? -1 : expected[index + 1];
                        long observedUs = round * 1000000L + index * 1500L;
                        var stamp = Activator.CreateInstance(FindType("GameLogic.QuestTrialStamp"));
                        stamp.GetType().GetField("ClockId").SetValue(stamp, "synthetic-clock");
                        stamp.GetType().GetField("QuestUs").SetValue(stamp, observedUs);
                        Require(!(bool)Call(component, "TrySubmitTimedStudyBasketAttempt", token, index + 2,
                            expected[index], productId, stamp), "Incorrect trial sequence must not accept a basket timestamp.");
                        Require((bool)Call(component, "TrySubmitTimedStudyBasketAttempt", token, index + 1, expected[index], productId, stamp),
                            "The first scanned-basket attempt must settle the current cue, regardless of correctness.");
                        Require(probe.BasketQuestUs == observedUs, "Settlement callback lost the Quest source timestamp.");
                        object cleared = listType.GetProperty("SettlingQuestStamp").GetValue(component);
                        Require(!(bool)cleared.GetType().GetProperty("IsValid").GetValue(cleared), "A prior attempt's time leaked.");
                        ++acceptedAttempts;
                        object settled = GetItem(live, index);
                        int status = Convert.ToInt32(taskType.GetField("Status").GetValue(settled));
                        Require((int)taskType.GetField("progress").GetValue(settled) == (success ? 1 : 0)
                            && status == (success ? 2 | 8 : 16 | 8),
                            "One basket attempt must atomically produce either Completed|Archived or Failed|Archived.");
                        Require((int)listType.GetField("LastStudySettledProductId").GetValue(component) == productId
                            && (bool)listType.GetField("LastStudySettlementFailed").GetValue(component) == !success,
                            "The authoritative settlement metadata must retain the actual SKU and correct CSV outcome.");
                        probe.RequireSingleAdvance(index, expected[index], nextId, success, productId);
                        Require(CurrentId(rulesType, live) == nextId,
                            "Basket entry must move exactly one item without a checkout click, and must not wrap after item eight.");
                        string settledState = FullHash(rulesType, live);
                        probe.Reset();
                        Require(!Attempt(component, token, expected[index], productId), "A duplicated attempt must be rejected.");
                        Require(!Attempt(component, token, expected[index], int.MaxValue),
                            "A second product sent for an already settled cue must be rejected.");
                        if (nextId >= 0)
                            Require(!Attempt(component, token, nextId, productId),
                                "The same physical product re-entering after acknowledgement must not fail the next cue.");
                        Require(!Apply(component, token, productId, -1), "An old product leaving the basket must not undo checkout or decrement the next item.");
                        Require(!Settle(component, token, expected[index]), "A late manual checkout must not advance an automatically settled item twice.");
                        Require(FullHash(rulesType, live) == settledState && probe.Count == 0,
                            "Duplicate/late events changed state or sent another SyncList update.");
                        Require((int)listType.GetField("LastStudySettledProductId").GetValue(component) == productId
                            && (bool)listType.GetField("LastStudySettlementFailed").GetValue(component) == !success,
                            "Rejected attempts must not overwrite the last authoritative CSV settlement metadata.");
                        Require(((IEnumerable)live).Cast<object>().Count() == 8,
                            "Automatic completion must retain all eight entries for the PC full list and recording snapshot.");
                        Require(((IEnumerable)live).Cast<object>().Count(task =>
                            (Convert.ToInt32(taskType.GetField("Status").GetValue(task)) & 8) != 0) == index + 1,
                            "Each accepted attempt must archive exactly one new row, including a failed attempt.");
                        Require((string)CallStatic(rulesType, "ComputeDefinitionHash", live) == definitionHash,
                            "Automatic progress must not change the round's queue definition hash.");
                    }
                    Require(acceptedAttempts == 8 && CurrentId(rulesType, live) == -1,
                        "A mixed success/failure round must stop after exactly eight attempts.");
                    Require(((IEnumerable)live).Cast<object>().Count(task =>
                        (Convert.ToInt32(taskType.GetField("Status").GetValue(task)) & 16) != 0) == 4,
                        "Every round fixture must retain four failed PC rows alongside four successful rows.");
                    string completedState = FullHash(rulesType, live);
                    probe.Reset();
                    foreach (int oldTaskId in expected)
                        Require(!Attempt(component, token, oldTaskId, int.MaxValue),
                            "A completed round must not accept a ninth attempt or restart an old cue.");
                    Require(FullHash(rulesType, live) == completedState && probe.Count == 0,
                        "Attempts after item eight must not wrap, clear or reset the completed round.");
                    Array reset = ToArray(taskType, (IEnumerable)CallStatic(rulesType, "ResetProgress", live));
                    Require(reset.Cast<object>().Select(Id).SequenceEqual(expected), "ResetProgress must preserve queue order.");
                    SetTasks(live, taskType, reset);
                    Call(component, "SetResearchRoundToken", token + "-restart");
                    Require(CurrentId(rulesType, live) == expected[0], "Restart must return to the first item.");
                    string restartState = FullHash(rulesType, live);
                    int restartProduct = ProductId(GetItem(live, 0));
                    probe.Reset();
                    Require(!Attempt(component, token, expected[0], restartProduct), "A delayed basket command from before restart must be rejected.");
                    Require(!Settle(component, token, expected[0]), "A delayed checkout from before restart must be rejected.");
                    Require(FullHash(rulesType, live) == restartState && probe.Count == 0, "Old-round events modified the restarted round.");
                    Require((int)listType.GetField("LastStudySettledProductId").GetValue(component) == -1,
                        "Restart must clear settlement metadata before accepting new attempts.");
                    Require(Attempt(component, token + "-restart", expected[0], restartProduct), "Restarted round must accept its new token.");
                    probe.RequireSingleAdvance(0, expected[0], expected[1], true, restartProduct);
                    // Reuse a product that was consumed in the previous token,
                    // including after a failed cue; deduplication is per round.
                    int reusedProduct = attemptedProducts.First(product => product != restartProduct);
                    probe.Reset();
                    bool reuseSuccess = (bool)taskType.GetMethod("MatchesTarget").Invoke(GetItem(live, 1), new object[] { reusedProduct });
                    Require(Attempt(component, token + "-restart", expected[1], reusedProduct),
                        "A new round token must allow a physical product consumed in the previous round.");
                    probe.RequireSingleAdvance(1, expected[1], expected[2], reuseSuccess, reusedProduct);
                    report.AppendLine("PASS R" + round + ": S1 order; 8 retained rows; 4 success and 4 failure basket attempts; one atomic OP_SET per cue with actual SKU metadata visible in callback; old token/cue, duplicate and reused-product rejection; no decrement, wrap or implicit reset; explicit restart token.");
                }
                SetTasks(live, taskType, Array.CreateInstance(taskType, 0));
                Require(CurrentId(rulesType, live) == -1, "An empty list must have no current item.");
                Require(!Settle(fixture.GetComponent(listType), "synthetic-round-4-restart", 503),
                    "An empty list must not settle.");
                Require(!Attempt(fixture.GetComponent(listType), "synthetic-round-4-restart", 503, 13),
                    "An empty list must not accept a scanned-basket attempt.");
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

        private static bool Attempt(object component, string token, int expectedId, int productId) =>
            (bool)Call(component, "TrySubmitStudyBasketAttempt", token, expectedId, productId);

        private static int ProductId(object task, int copyIndex = 0) => int.Parse(
            ((string)task.GetType().GetField("TargetScope").GetValue(task)).Split(',')[copyIndex],
            System.Globalization.CultureInfo.InvariantCulture);

        // Subscribe to the real generic Mirror callback without adding a
        // compile-time dependency on the hot-update TaskVo assembly. Capturing
        // state inside the callback detects intermediate Completed-only writes.
        private sealed class ChangeProbe : IDisposable
        {
            private readonly object live;
            private readonly object component;
            private readonly Type rules;
            private readonly FieldInfo callbackField;
            private readonly Delegate listener;
            private string operation;
            private int index, oldStatus, newStatus, currentId, changedId;
            private int actualProductId;
            private bool failed;
            public int Count { get; private set; }
            public long BasketQuestUs { get; private set; }

            public ChangeProbe(object list, Type rulesType, object taskListComponent)
            {
                live = list;
                component = taskListComponent;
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
                actualProductId = (int)component.GetType().GetField("LastStudySettledProductId").GetValue(component);
                object stamp = component.GetType().GetProperty("SettlingQuestStamp").GetValue(component);
                BasketQuestUs = (long)stamp.GetType().GetField("QuestUs").GetValue(stamp);
                failed = (bool)component.GetType().GetField("LastStudySettlementFailed").GetValue(component);
            }

            public void Reset() => Count = 0;

            public void RequireSingleAdvance(int expectedIndex, int expectedId, int nextId, bool success, int productId)
            {
                Require(Count == 1 && operation == "OP_SET" && index == expectedIndex && changedId == expectedId,
                    "Each basket attempt must emit exactly one real SyncList OP_SET for the current target.");
                Require((oldStatus & 8) == 0 && newStatus == (success ? 2 | 8 : 16 | 8) && currentId == nextId,
                    "SyncList callback must see the final success/failure status and the next current target atomically.");
                Require(actualProductId == productId && failed == !success,
                    "The authoritative SyncList callback must already see this attempt's actual SKU and outcome for recording.");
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
