using System;
using System.Linq;
using System.Reflection;
using GameLogic;
using GameMain;
using Mirror;
using UnityEngine;

internal static class Program
{
    private static int checks;
    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
        checks++;
    }
    private static void Set(object target, string field, object value)
        => target.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, value);
    private static int TaskId(TargetPoint point)
        => (int)typeof(TargetPoint).GetField("m_TaskId", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(point);

    private sealed class Fixture
    {
        public readonly TargetPointsManager Manager;
        public readonly TargetPoint[] Points;
        public TaskEvents Tasks => GameEvent.EventMgr.Tasks;
        public Fixture(bool withTasks = true)
        {
            GameEvent.Reset(); Clock.Reset(); GameModule.Event = new FrameworkEvents();
            UnityGameFramework.Runtime.Log.Messages.Clear();
            NetworkClient.active = NetworkClient.isConnected = NetworkClient.ready = true;
            NetworkClient.localPlayer = null;
            GameObject.FindResult = null;
            var root = new GameObject("TargetPoints");
            Manager = root.AddComponent<TargetPointsManager>();
            Points = Enumerable.Range(1, 3).Select(index =>
            {
                var obj = new GameObject("Point" + index);
                obj.SetActive(false);
                obj.transform.SetParent(root.transform);
                obj.AddComponent<TimeBar>();
                var point = obj.AddComponent<TargetPoint>();
                Set(point, "m_TeleportPoint", new GameObject("Teleport" + index).transform);
                Lifecycle.Call(point, "Start");
                return point;
            }).ToArray();
            if (withTasks) SupplyTasks();
            Lifecycle.Call(Manager, "Awake");
            Lifecycle.Call(Manager, "OnEnable");
        }
        public void SupplyTasks()
        {
            Tasks.HasObject = true;
            Tasks.Tasks.AddRange(Enumerable.Range(1, 3).Select(index => new TaskVo
                { id = index, name = "Point" + index, Status = ETaskStatus.UnCompleted }));
        }
        public void Tick() => Lifecycle.Call(Manager, "LateUpdate");
        public void ExpectOnly(int index, string context)
        {
            for (int i = 0; i < Points.Length; i++)
                Check(Points[i].gameObject.activeSelf == (i == index), context + ": active point " + (i + 1));
        }
        public Collider Player(bool local = true, bool owned = true)
        {
            var obj = new GameObject(local ? "LocalPlayer" : "RemotePlayer") { tag = "Player" };
            var identity = obj.AddComponent<NetworkIdentity>();
            identity.isLocalPlayer = local; identity.isOwned = owned;
            if (local) NetworkClient.localPlayer = identity;
            return obj.AddComponent<Collider>();
        }
        public Collider ChildCollider(Collider player)
        {
            var obj = new GameObject("ChildCollider") { tag = "Player" };
            obj.transform.SetParent(player.transform);
            return obj.AddComponent<Collider>();
        }
        public void Enter(Collider collider) => Lifecycle.Call(Points[0], "OnTriggerEnter", collider);
        public void Exit(Collider collider) => Lifecycle.Call(Points[0], "OnTriggerExit", collider);
    }

    private static void ManagerTests()
    {
        var f = new Fixture(false);
        f.Tick(); f.ExpectOnly(-1, "Missing TaskList");
        Check(f.Tasks.Queries == 1, "Missing object performs one requested query.");
        for (int i = 0; i < 30; i++) f.Tick();
        Check(f.Tasks.Queries == 1, "Missing object does not cause frame polling.");
        f.SupplyTasks(); f.Tasks.PublishList(); f.Tick();
        f.ExpectOnly(0, "Late snapshot activates first point");
        Check(TaskId(f.Points[0]) == 1, "Late first point has its correct task ID.");

        f = new Fixture(false); f.Tasks.HasObject = true;
        f.Tick(); f.ExpectOnly(-1, "Initial empty task data");
        f.SupplyTasks();
        for (int i = 0; i < 50; i++) f.Tasks.PublishList();
        GameEvent.Raise(IActorLogicEvent_Event.OnTrialReady);
        GameModule.Event.Fire(null, TeleportPlayerEventArgs.Create(default, default, true, null));
        Check(f.Tasks.Queries == 1, "Event bursts do not query inline.");
        f.Tick();
        Check(f.Tasks.Queries == 2, "List, ready and teleport bursts coalesce into one query.");
        f.ExpectOnly(0, "Burst resolves to first unfinished point");
        int activations = f.Points[0].gameObject.ActivationCount;
        for (int i = 0; i < 3; i++) { f.Tasks.PublishList(); f.Tick(); }
        Check(f.Points[0].gameObject.ActivationCount == activations, "Repeated snapshots never toggle an already active point.");

        GameEvent.Raise(ITaskLogicEvent_Event.OnGetTaskListReturn,
            new System.Collections.Generic.List<TaskVo>(), (object)"GameLogic.Street.TaskListForm");
        f.ExpectOnly(0, "Foreign UI responses ignored");
        f.Tasks.PublishUpdate(3, ETaskStatus.UnCompleted); f.Tick();
        f.ExpectOnly(0, "Unrelated later task OP_SET cannot activate a later point");
        f.Tasks.PublishUpdate(1, ETaskStatus.Completed); f.Tick();
        f.ExpectOnly(1, "Completion advances to second point");
        Check(TaskId(f.Points[1]) == 2, "OP_SET advancement assigns the second task ID.");
        f.Tasks.PublishUpdate(2, ETaskStatus.Abandoned); f.Tick();
        f.ExpectOnly(2, "Abandonment advances to third point");
        f.Tasks.Tasks.Clear(); f.Tasks.PublishList(); f.Tick();
        f.ExpectOnly(-1, "Empty authoritative list hides stale points");

        f = new Fixture(); f.Tick();
        f.Manager.gameObject.SetActive(false);
        f.Tasks.PublishUpdate(1, ETaskStatus.Completed);
        int queries = f.Tasks.Queries;
        f.Tick();
        Check(f.Tasks.Queries == queries, "Disabled manager clears pending work and unsubscribes.");
        f.Manager.gameObject.SetActive(true); f.Tick();
        f.ExpectOnly(1, "Reenabled manager reconciles state changed while disabled");
        f.Tasks.Tasks[1] = new TaskVo { id = 2, name = "UnknownPoint", Status = ETaskStatus.UnCompleted };
        f.Tasks.PublishList(); f.Tick();
        f.ExpectOnly(-1, "Unmatched first task cannot silently skip forward");
    }

    private static void TriggerTests()
    {
        var f = new Fixture(); f.Tick();
        var local = f.Player();
        var remote = f.Player(false, false);
        f.Enter(remote); Clock.Advance(2);
        Check(f.Tasks.Updates.Count == 0, "Remote mirrored player cannot complete tasks.");
        f.Enter(local);
#if MANAGER_SERVER
        Clock.Advance(2);
        Check(f.Tasks.Updates.Count == 0 && GameModule.Event.Teleports == 0,
            "Manager host local player cannot submit progress or teleport.");
        Check(!f.Points[0].IsAwaitingCompletion, "Manager only observes, never latches local completion.");
        f.ExpectOnly(0, "Manager retains visible current target while standing in it");
        f.Tasks.PublishUpdate(1, ETaskStatus.Completed); f.Tick();
        f.ExpectOnly(1, "Manager still observes participant progress");
#else
        f.Enter(local); f.Exit(remote);
        Clock.Advance(1.4);
        Check(f.Tasks.Updates.Count == 0, "No completion before configured 1.5-second dwell.");
        Clock.Advance(.2);
        Check(f.Tasks.Updates.Count == 1 && f.Tasks.Updates[0] == (1, 1),
            "Local owned participant submits exactly one correct completion.");
        Check(GameModule.Event.Teleports == 1, "Valid completion teleports once.");
        Check(f.Points[0].IsAwaitingCompletion, "Completion latch is retained while server echo is pending.");
        f.Tick(); f.Tasks.PublishList(); f.Tick();
        f.ExpectOnly(-1, "Stale uncompleted snapshot cannot redisplay a submitted task");
        Lifecycle.Call(f.Points[0], "Triggle"); f.Enter(local); Clock.Advance(2);
        Check(f.Tasks.Updates.Count == 1, "Repeated callbacks cannot submit a completed task again.");
        f.Points[0].gameObject.SetActive(true); f.Enter(local); Clock.Advance(2);
        Check(f.Tasks.Updates.Count == 1, "Disable/enable alone cannot reset the completion latch.");
        f.Tasks.PublishUpdate(1, ETaskStatus.Completed); f.Tick();
        f.ExpectOnly(1, "Server acknowledgment reveals next point");
        Check(TaskId(f.Points[1]) == 2, "Next point receives correct ID after acknowledgment.");

        f = new Fixture(); f.Tick(); local = f.Player(); f.Enter(local); f.Exit(local); Clock.Advance(2);
        Check(f.Tasks.Updates.Count == 0 && !f.Points[0].GetComponent<TimeBar>().Running,
            "Exiting the only local collider cancels dwell and progress bar.");
        f.Enter(local); f.Points[0].gameObject.SetActive(false); Clock.Advance(2);
        Check(f.Tasks.Updates.Count == 0 && !f.Points[0].IsAwaitingCompletion,
            "Disable cancels a pending Invoke without claiming completion.");
        f.Points[0].gameObject.SetActive(true); f.Enter(local); Clock.Advance(2);
        Check(f.Tasks.Updates.Count == 1, "A canceled dwell can start afresh after enable.");

        f = new Fixture(); f.Tick(); local = f.Player(); var child = f.ChildCollider(local);
        f.Enter(local); f.Enter(child); f.Exit(local); Clock.Advance(2);
        Check(f.Tasks.Updates.Count == 1, "One exiting collider does not cancel another eligible collider still inside.");

        f = new Fixture(); f.Tick(); local = f.Player(); f.Enter(local); Clock.Advance(.9);
        local.enabled = false; // Unity may omit Exit when a collider disappears.
        child = f.ChildCollider(local); f.Enter(child); Clock.Advance(.7);
        Check(f.Tasks.Updates.Count == 0,
            "New eligible collider after an invalid collider with no Exit starts a fresh dwell, not the old timer.");
        Clock.Advance(.9);
        Check(f.Tasks.Updates.Count == 1, "Fresh replacement collider completes only after its own full dwell.");

        foreach (var mode in new[] { "ownership", "tag", "enabled", "active", "network", "identity" })
        {
            f = new Fixture(); f.Tick(); local = f.Player(); f.Enter(local);
            switch (mode)
            {
                case "ownership": local.GetComponent<NetworkIdentity>().isOwned = false; break;
                case "tag": local.gameObject.tag = "Untagged"; break;
                case "enabled": local.enabled = false; break;
                case "active": local.gameObject.SetActive(false); break;
                case "network": NetworkClient.active = false; break;
                case "identity": NetworkClient.localPlayer = null; break;
            }
            Clock.Advance(2);
            Check(f.Tasks.Updates.Count == 0, "Delayed callback rechecks " + mode + ".");
        }

        f = new Fixture(); f.Tick(); local = f.Player();
        f.Points[0].SetTaskId(-1); f.Enter(local); Clock.Advance(2);
        Check(f.Tasks.Updates.Count == 0, "Unassigned task ID cannot start a dwell.");
        f.Points[0].SetTaskId(1); f.Enter(local); Clock.Advance(2);
        f.Tasks.Tasks[0] = new TaskVo { id = 99, name = "Point1", Status = ETaskStatus.UnCompleted };
        f.Tasks.PublishList(); f.Tick();
        Check(!f.Points[0].IsAwaitingCompletion && TaskId(f.Points[0]) == 99,
            "A genuinely new task ID resets the submission latch.");
        f.Enter(local); Clock.Advance(2);
        Check(f.Tasks.Updates.Last() == (99, 1), "Reused point submits the new task ID.");
#endif
    }

    private static void TaskSystemTests()
    {
        var f = new Fixture(false);
        f.Tasks.UseRealTaskSystem = true;
        var system = new TaskSystem();
        system.OnStart();
        f.Tick(); f.ExpectOnly(-1, "Real TaskSystem with missing network object");
        Check(f.Tasks.ListNotifications == 0, "No false snapshot-ready event before network spawn.");

        var list = new GameObject("TaskList").AddComponent<TaskList>();
        list.m_TaskList.Add(new TaskVo { id = 1, name = "Point1", Status = ETaskStatus.UnCompleted });
        list.m_TaskList.Add(new TaskVo { id = 2, name = "Point2", Status = ETaskStatus.UnCompleted });
        GameObject.FindResult = list;
        // A different UI binds first, with no new list callback and no manager
        // event. It must not steal the eventual initial-snapshot notification.
        var otherUiSnapshot = system.GetTaskList(ETaskStatus.UnCompleted, 1, false);
        Check(otherUiSnapshot.Count == 1 && otherUiSnapshot[0].id == 1, "Other UI can bind and query the initial snapshot.");
        Check(f.Tasks.ListNotifications == 0, "First binding does not notify reentrantly inside a query.");
        system.OnUpdate(); f.Tick();
        Check(f.Tasks.ListNotifications == 1, "Any first binder queues one snapshot notification for OnUpdate.");
        f.ExpectOnly(0, "Deferred binding notification reaches target manager");
        for (int i = 0; i < 30; i++) { system.OnUpdate(); f.Tick(); }
        Check(f.Tasks.ListNotifications == 1, "Already-bound updates do not continuously rebroadcast.");

        list.m_TaskList.Insert(0, new TaskVo { id = 3, name = "Point3", Status = ETaskStatus.UnCompleted });
        Check(f.Tasks.ListNotifications == 2, "OP_INSERT routes through list-update notification.");
        f.Tick(); f.ExpectOnly(2, "Insertion reconciles authoritative task ordering");
        var third = list.m_TaskList[0]; third.Status = ETaskStatus.Completed; list.m_TaskList[0] = third;
        Check(f.Tasks.TaskNotifications == 1, "OP_SET routes through task-update notification.");
        f.Tick(); f.ExpectOnly(0, "Real TaskSystem OP_SET advances to first unfinished task");
        list.m_TaskList.RemoveAt(1); f.Tick();
        f.ExpectOnly(1, "OP_REMOVEAT removes the old active task");
        int observedCountDuringClearNotification = -1;
        GameEvent.AddEventListener(ITaskLogicEvent_Event.OnTaskListUpdate,
            () => observedCountDuringClearNotification = list.m_TaskList.Count);
        list.m_TaskList.Clear();
        Check(f.Tasks.ListNotifications == 3 && observedCountDuringClearNotification == -1,
            "OP_CLEAR never notifies synchronously while Mirror still exposes old items.");
        system.OnUpdate(); f.Tick();
        Check(f.Tasks.ListNotifications == 4, "OP_CLEAR routes through list-update notification.");
        Check(observedCountDuringClearNotification == 0, "Every UI sees an actually empty list in the deferred clear notification.");
        f.ExpectOnly(-1, "OP_CLEAR is reconciled after Mirror has actually cleared items");
        system.Add(new TaskVo { id = 1, name = "Point1", Status = ETaskStatus.UnCompleted });
        f.Tick(); f.ExpectOnly(0, "OP_ADD routes through list-update notification");
        int notifications = f.Tasks.ListNotifications;
        system.OnDestroy();
        list.m_TaskList.Add(new TaskVo { id = 2, name = "Point2", Status = ETaskStatus.UnCompleted });
        Check(f.Tasks.ListNotifications == notifications, "Destroyed TaskSystem unsubscribes from SyncList callbacks.");
    }

    private static void CompletionAndQueuedTeleportTests()
    {
        var f = new Fixture(); f.Tick();
        GameModule.Event.Deferred = true;
        f.Tasks.PublishUpdate(1, ETaskStatus.UnCompleted); f.Tick();
        Check(GameModule.Event.Teleports == 0 && f.Tasks.Updates.Count == 0,
            "Uncompleted score/state updates never synthesize a manager teleport or progress command.");
#if MANAGER_SERVER
        f.Tasks.PublishUpdate(1, ETaskStatus.Completed);
        Check(GameModule.Event.Teleports == 1 && f.Tasks.Updates.Count == 0,
            "Confirmed participant completion emits one PC visual teleport without submitting progress.");
        f.Tick(); f.ExpectOnly(1, "PC acknowledgment advances target before queued teleport delivery");
        f.Tasks.PublishUpdate(1, ETaskStatus.Completed); f.Tick();
        Check(GameModule.Event.Teleports == 1 && f.Tasks.Updates.Count == 0,
            "Duplicate completed OP_SET cannot repeat the PC visual teleport.");
        GameModule.Event.Flush(); f.Tick();
        f.ExpectOnly(1, "Next-frame PC teleport refresh cannot roll target backward");
        f.Points[0].FollowParticipantCompletion(1);
        Check(GameModule.Event.Teleports == 1, "Direct duplicate completion-follow call is also idempotent.");
        f.Tasks.PublishUpdate(2, ETaskStatus.Abandoned); f.Tick();
        Check(GameModule.Event.Teleports == 1, "Abandonment advances targets without a fabricated completion teleport.");
        f.Tasks.PublishUpdate(3, ETaskStatus.Completed); f.Tick();
        Check(GameModule.Event.Teleports == 2 && f.Tasks.Updates.Count == 0,
            "A later distinct completed task has its own single visual teleport.");
#else
        f.Points[0].FollowParticipantCompletion(99);
        Check(GameModule.Event.Teleports == 0 && TaskId(f.Points[0]) == 1 && !f.Points[0].IsAwaitingCompletion,
            "PC completion-follow helper is a complete no-op on the Quest/client branch.");
        var local = f.Player(); f.Enter(local); Clock.Advance(2);
        Check(GameModule.Event.Teleports == 1 && f.Tasks.Updates.Count == 1,
            "Quest completion emits one queued teleport and one pending progress command.");
        f.Tasks.PublishList(); f.Tick(); f.ExpectOnly(-1, "Pending acknowledgment rejects pre-teleport stale snapshot");
        GameModule.Event.Flush(); f.Tick();
        f.ExpectOnly(-1, "Next-frame teleport query cannot redisplay submitted task before acknowledgment");
        f.Tasks.PublishUpdate(1, ETaskStatus.Completed); f.Tick();
        f.ExpectOnly(1, "Acknowledgment advances after deferred teleport delivery");
        f.Tasks.PublishUpdate(1, ETaskStatus.Completed); f.Tick();
        Check(GameModule.Event.Teleports == 1 && f.Tasks.Updates.Count == 1,
            "Duplicate completed OP_SET cannot teleport or submit progress again on Quest.");

        f = new Fixture(); f.Tick(); GameModule.Event.Deferred = true;
        local = f.Player(); f.Enter(local); Clock.Advance(2);
        f.Tasks.PublishUpdate(1, ETaskStatus.Completed); f.Tick();
        GameModule.Event.Flush(); f.Tick();
        f.ExpectOnly(1, "Acknowledgment-before-queued-teleport ordering also retains the next target");
#endif
    }

    private static void Main()
    {
        ManagerTests(); TriggerTests(); TaskSystemTests(); CompletionAndQueuedTeleportTests();
#if MANAGER_SERVER
        const string branch = "MANAGER_SERVER";
#else
        const string branch = "Quest/client";
#endif
        Console.WriteLine($"PASS: {checks} checks ({branch}); linked production Street target-point and TaskSystem scripts.");
    }
}
