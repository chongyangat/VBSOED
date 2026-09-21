using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

internal static class Lifecycle
{
    public static void Call(object target, string method, params object[] args)
    {
        var callback = target.GetType().GetMethod(method,
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        if (callback == null) return;
        try { callback.Invoke(target, args); }
        catch (TargetInvocationException error) { throw error.InnerException ?? error; }
    }
}

namespace UnityEngine
{
    public class Object { }
    [AttributeUsage(AttributeTargets.Field)] public sealed class SerializeField : Attribute { }
    [AttributeUsage(AttributeTargets.Field)] public sealed class TooltipAttribute : Attribute
    { public TooltipAttribute(string text) { } }
    public struct Vector3 { }
    public struct Quaternion { }
    public class Component : Object
    {
        public GameObject gameObject { get; internal set; }
        public Transform transform => gameObject.transform;
        public string name => gameObject.name;
        public T GetComponent<T>() where T : Component => gameObject.GetComponent<T>();
        public T GetComponentInParent<T>() where T : Component => gameObject.GetComponentInParent<T>();
        public T GetComponentInChildren<T>(bool includeInactive = false) where T : Component
            => gameObject.GetComponentInChildren<T>(includeInactive);
        public bool CompareTag(string tag) => gameObject.CompareTag(tag);
    }
    public class Behaviour : Component
    {
        public bool enabled = true;
        public bool isActiveAndEnabled => enabled && gameObject.activeInHierarchy;
    }
    public class MonoBehaviour : Behaviour
    {
        public void Invoke(string method, float seconds) => Clock.Schedule(this, method, seconds);
        public void CancelInvoke(string method) => Clock.Cancel(this, method);
        public void CancelInvoke() => Clock.Cancel(this, null);
        public bool IsInvoking(string method) => Clock.Has(this, method);
    }
    public class Collider : Behaviour { }
    public sealed class Transform : Component, IEnumerable<Transform>
    {
        public Transform parent;
        public readonly List<Transform> Children = new List<Transform>();
        public Vector3 position;
        public Quaternion rotation;
        public void SetParent(Transform value)
        {
            parent?.Children.Remove(this);
            parent = value;
            value?.Children.Add(this);
        }
        public IEnumerator<Transform> GetEnumerator() => Children.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
    public sealed class GameObject : Object
    {
        public static Component FindResult;
        public static T FindFirstObjectByType<T>() where T : Component => FindResult as T;
        private readonly List<Component> components = new List<Component>();
        public string name;
        public string tag = "Untagged";
        public bool activeSelf { get; private set; } = true;
        public bool activeInHierarchy => activeSelf && (transform.parent == null || transform.parent.gameObject.activeInHierarchy);
        public Transform transform { get; }
        public int ActivationCount { get; private set; }
        public GameObject(string name)
        {
            this.name = name;
            transform = new Transform { gameObject = this };
            components.Add(transform);
        }
        public T AddComponent<T>() where T : Component, new()
        {
            var component = new T { gameObject = this };
            components.Add(component);
            return component;
        }
        public T GetComponent<T>() where T : Component => components.OfType<T>().FirstOrDefault();
        public T GetComponentInParent<T>() where T : Component
            => GetComponent<T>() ?? transform.parent?.gameObject.GetComponentInParent<T>();
        public T GetComponentInChildren<T>(bool includeInactive = false) where T : Component
        {
            var own = GetComponent<T>();
            if (own != null) return own;
            foreach (var child in transform.Children)
            {
                if (!includeInactive && !child.gameObject.activeInHierarchy) continue;
                var result = child.gameObject.GetComponentInChildren<T>(includeInactive);
                if (result != null) return result;
            }
            return null;
        }
        public bool CompareTag(string value) => tag == value;
        public void SetActive(bool active)
        {
            if (activeSelf == active) return;
            var wasActive = activeInHierarchy;
            activeSelf = active;
            if (active) ActivationCount++;
            if (wasActive != activeInHierarchy)
                NotifyHierarchy(activeInHierarchy ? "OnEnable" : "OnDisable");
        }
        private void NotifyHierarchy(string callback)
        {
            foreach (var component in components.OfType<MonoBehaviour>().ToArray())
                if (component.enabled) Lifecycle.Call(component, callback);
            foreach (var child in transform.Children)
                if (child.gameObject.activeSelf) child.gameObject.NotifyHierarchy(callback);
        }
    }
    public static class Clock
    {
        private sealed record Scheduled(MonoBehaviour Owner, string Method, double At);
        private static readonly List<Scheduled> pending = new List<Scheduled>();
        private static double now;
        public static void Reset() { now = 0; pending.Clear(); }
        public static void Schedule(MonoBehaviour owner, string method, float seconds)
            => pending.Add(new Scheduled(owner, method, now + seconds));
        public static void Cancel(MonoBehaviour owner, string method)
            => pending.RemoveAll(item => item.Owner == owner && (method == null || item.Method == method));
        public static bool Has(MonoBehaviour owner, string method)
            => pending.Any(item => item.Owner == owner && item.Method == method);
        public static void Advance(double seconds)
        {
            now += seconds;
            foreach (var item in pending.Where(item => item.At <= now).ToArray())
                if (pending.Remove(item)) Lifecycle.Call(item.Owner, item.Method);
        }
    }
}

namespace Mirror
{
    public sealed class SyncList<T> : IEnumerable<T>
    {
        public enum Operation { OP_ADD, OP_INSERT, OP_SET, OP_REMOVEAT, OP_CLEAR }
        private readonly List<T> items = new();
        public Action<Operation, int, T, T> Callback;
        public int Count => items.Count;
        public T this[int index]
        {
            get => items[index];
            set { var old = items[index]; items[index] = value; Callback?.Invoke(Operation.OP_SET, index, old, value); }
        }
        public void Add(T value) { items.Add(value); Callback?.Invoke(Operation.OP_ADD, items.Count - 1, default, value); }
        public void AddRange(IEnumerable<T> values) { foreach (var value in values) Add(value); }
        public void Insert(int index, T value) { items.Insert(index, value); Callback?.Invoke(Operation.OP_INSERT, index, default, value); }
        public void RemoveAt(int index) { var old = items[index]; items.RemoveAt(index); Callback?.Invoke(Operation.OP_REMOVEAT, index, old, default); }
        public void Clear()
        {
            // Mirror invokes OP_CLEAR before clearing its collection. Consumers
            // must defer reconciliation until the event batch has finished.
            Callback?.Invoke(Operation.OP_CLEAR, 0, default, default);
            items.Clear();
        }
        public int FindIndex(Predicate<T> predicate) => items.FindIndex(predicate);
        public IEnumerator<T> GetEnumerator() => items.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
    public class NetworkIdentity : UnityEngine.Behaviour
    {
        public bool isLocalPlayer;
        public bool isOwned;
    }
    public static class NetworkClient
    {
        public static bool active;
        public static bool isConnected;
        public static bool ready;
        public static NetworkIdentity localPlayer;
    }
}

namespace GameBase
{
    public abstract class BaseLogicSys<T>
    {
        public virtual void OnStart() { }
        public virtual void OnUpdate() { }
        public virtual void OnDestroy() { }
    }
}

namespace GameFramework.Event { public class GameEventArgs : EventArgs { } }
namespace UnityGameFramework.Runtime
{
    public static class Log
    {
        public static readonly List<string> Messages = new List<string>();
        public static void Info(string text, params object[] args) => Messages.Add(text);
        public static void Warning(string text, params object[] args) => Messages.Add(text);
        public static void Error(string text, params object[] args) => Messages.Add(text);
    }
}
namespace GameMain
{
    public sealed class TeleportPlayerEventArgs : GameFramework.Event.GameEventArgs
    {
        public const int EventId = 100;
        public static TeleportPlayerEventArgs Create(UnityEngine.Vector3 position, UnityEngine.Quaternion rotation,
            bool flag, object userData) => new TeleportPlayerEventArgs();
    }
    public sealed class FrameworkEvents
    {
        private readonly Dictionary<int, EventHandler<GameFramework.Event.GameEventArgs>> listeners = new();
        private readonly List<(object Sender, GameFramework.Event.GameEventArgs Args)> queued = new();
        public bool Deferred;
        public int Teleports;
        public void Subscribe(int id, EventHandler<GameFramework.Event.GameEventArgs> handler)
            => listeners[id] = listeners.GetValueOrDefault(id) + handler;
        public void Unsubscribe(int id, EventHandler<GameFramework.Event.GameEventArgs> handler)
            => listeners[id] = listeners.GetValueOrDefault(id) - handler;
        public void Fire(object sender, GameFramework.Event.GameEventArgs value)
        {
            if (value is TeleportPlayerEventArgs)
            {
                Teleports++;
                if (Deferred) queued.Add((sender, value));
                else listeners.GetValueOrDefault(TeleportPlayerEventArgs.EventId)?.Invoke(sender, value);
            }
        }
        public void Flush()
        {
            var messages = queued.ToArray();
            queued.Clear();
            foreach (var message in messages)
                listeners.GetValueOrDefault(TeleportPlayerEventArgs.EventId)?.Invoke(message.Sender, message.Args);
        }
    }
    public static class GameModule { public static FrameworkEvents Event = new FrameworkEvents(); }
}
namespace GameLogic
{
    public enum ETaskStatus { UnCompleted = 1, Completed = 2, Abandoned = 4, Archived = 8 }
    public struct TaskVo
    {
        public int id;
        public string name;
        public ETaskStatus Status;
        public int Score;
        public int GroupId;
    }
    public sealed class TaskList : UnityEngine.Component
    {
        public readonly Mirror.SyncList<TaskVo> m_TaskList = new();
        public void Add(TaskVo task) => m_TaskList.Add(task);
        public void AddList(List<TaskVo> tasks) => m_TaskList.AddRange(tasks);
        public void Remove(int id)
        { int index = m_TaskList.FindIndex(task => task.id == id); if (index >= 0) m_TaskList.RemoveAt(index); }
        public void Clear() => m_TaskList.Clear();
        public void UpdateProgress(int id, int delta) { }
        public void UpdateTaskProgressByTargetObj(int id, int delta) { }
        public void AddCurTaskScore(int score) { }
        public void OnGiveUp(int id) { }
        public void OnArchive(int id) { }
        public TaskVo? GetTaskVo(int id)
        { foreach (var task in m_TaskList) if (task.id == id) return task; return null; }
    }
    public sealed class TimeBar : UnityEngine.MonoBehaviour
    {
        public bool Running;
        public int Starts;
        public void StartUpdate(float seconds) { Running = true; Starts++; }
        public void StopUpdate() { Running = false; }
    }
    public static class ITaskLogicEvent_Event
    {
        public const int OnGetTaskListReturn = 1;
        public const int OnTaskUpdate = 2;
        public const int OnTaskListUpdate = 3;
        public const int Add = 5, AddList = 6, UpdateProgress = 7,
            UpdateTaskProgressByProduct = 8, AddCurTaskScore = 9, Remove = 10,
            GetTask = 11, GetTaskList = 12, Release = 13, GiveUp = 14, Archive = 15;
    }
    public static class IActorLogicEvent_Event { public const int OnTrialReady = 4; }
    public interface ITaskLogicEvent
    {
        void GetTaskList(int qty, ETaskStatus status, bool sameGroup, object userData);
        void UpdateProgress(int id, int delta);
        void OnTaskListUpdate();
        void OnTaskUpdate(TaskVo task);
        void OnGetTaskReturn(TaskVo task);
        void OnGetTaskListReturn(List<TaskVo> tasks, object userData);
    }
    public sealed class TaskEvents : ITaskLogicEvent
    {
        public readonly List<TaskVo> Tasks = new();
        public readonly List<(int Id, int Delta)> Updates = new();
        public bool HasObject;
        public bool UseRealTaskSystem;
        public int Queries;
        public int ListNotifications;
        public int TaskNotifications;
        public void GetTaskList(int qty, ETaskStatus status, bool sameGroup, object userData)
        {
            Queries++;
            if (UseRealTaskSystem)
            {
                GameEvent.Raise(ITaskLogicEvent_Event.GetTaskList, qty, status, sameGroup, userData);
                return;
            }
            if (!HasObject) return; // Real TaskSystem suppresses the result while TaskList is absent.
            var list = Tasks.Where(task => (task.Status & status) != 0);
            if (qty > 0) list = list.Take(qty);
            GameEvent.Raise(ITaskLogicEvent_Event.OnGetTaskListReturn, list.ToList(), userData);
        }
        public void UpdateProgress(int id, int delta) => Updates.Add((id, delta));
        public void OnTaskListUpdate() { ListNotifications++; PublishList(); }
        public void OnTaskUpdate(TaskVo task)
        { TaskNotifications++; GameEvent.Raise(ITaskLogicEvent_Event.OnTaskUpdate, task); }
        public void OnGetTaskReturn(TaskVo task) { }
        public void OnGetTaskListReturn(List<TaskVo> tasks, object userData)
            => GameEvent.Raise(ITaskLogicEvent_Event.OnGetTaskListReturn, tasks, userData);
        public void PublishList() => GameEvent.Raise(ITaskLogicEvent_Event.OnTaskListUpdate);
        public void PublishUpdate(int id, ETaskStatus status)
        {
            int index = Tasks.FindIndex(task => task.id == id);
            var task = Tasks[index];
            task.Status = status;
            Tasks[index] = task;
            GameEvent.Raise(ITaskLogicEvent_Event.OnTaskUpdate, task);
        }
    }
    public sealed class EventManager
    {
        public readonly TaskEvents Tasks = new TaskEvents();
        public T GetInterface<T>() => (T)(object)Tasks;
    }
    public static class GameEvent
    {
        private static readonly Dictionary<int, Delegate> listeners = new();
        public static EventManager EventMgr = new EventManager();
        public static void Reset() { listeners.Clear(); EventMgr = new EventManager(); }
        private static void Add(int id, Delegate callback) => listeners[id] = Delegate.Combine(listeners.GetValueOrDefault(id), callback);
        private static void Remove(int id, Delegate callback) => listeners[id] = Delegate.Remove(listeners.GetValueOrDefault(id), callback);
        public static void AddEventListener(int id, Action callback) => Add(id, callback);
        public static void AddEventListener<T>(int id, Action<T> callback) => Add(id, callback);
        public static void AddEventListener<T, U>(int id, Action<T, U> callback) => Add(id, callback);
        public static void AddEventListener<T, U, V, W>(int id, Action<T, U, V, W> callback) => Add(id, callback);
        public static void RemoveEventListener(int id, Action callback) => Remove(id, callback);
        public static void RemoveEventListener<T>(int id, Action<T> callback) => Remove(id, callback);
        public static void RemoveEventListener<T, U>(int id, Action<T, U> callback) => Remove(id, callback);
        public static void RemoveEventListener<T, U, V, W>(int id, Action<T, U, V, W> callback) => Remove(id, callback);
        public static void Raise(int id) => (listeners.GetValueOrDefault(id) as Action)?.Invoke();
        public static void Raise<T>(int id, T value) => (listeners.GetValueOrDefault(id) as Action<T>)?.Invoke(value);
        public static void Raise<T, U>(int id, T value, U data) => (listeners.GetValueOrDefault(id) as Action<T, U>)?.Invoke(value, data);
        public static void Raise<T, U, V, W>(int id, T first, U second, V third, W fourth)
            => (listeners.GetValueOrDefault(id) as Action<T, U, V, W>)?.Invoke(first, second, third, fourth);
    }
}
