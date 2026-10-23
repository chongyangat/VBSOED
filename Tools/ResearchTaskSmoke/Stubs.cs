using System;
using System.Collections.Generic;

namespace Mirror
{
    public class NetworkBehaviour { }
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class CommandAttribute : Attribute { public bool requiresAuthority; }
    public class SyncList<T> : List<T> { }
}

namespace UnityEngine
{
    public class GameObject { public bool Destroyed; }
    public class MonoBehaviour
    {
        protected static void Destroy(GameObject value) { value.Destroyed = true; }
    }
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class SerializeField : Attribute { }
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class TooltipAttribute : Attribute { public TooltipAttribute(string text) { } }
    public static class Debug { public static void LogWarning(string message) { } }
    public static class Mathf
    {
        public const float Epsilon = float.Epsilon;
        public static int Abs(int value) => Math.Abs(value);
        public static int Clamp(int value, int min, int max) => Math.Clamp(value, min, max);
    }
}

namespace UnityGameFramework.Runtime
{
    public static class Log
    {
        public static void Info(string format, params object[] args) { }
        public static void Warning(string format, params object[] args) { }
    }
}

namespace cfg { public class Tables { } }

namespace GameLogic
{
    public class Product
    {
        public int Id;
        public string name = "Product";
        public UnityEngine.GameObject gameObject = new UnityEngine.GameObject();
    }
    public class CashRegister
    {
        public readonly HashSet<int> Scanned = new HashSet<int>();
        public bool IsScanned(int id) => Scanned.Contains(id);
    }
    public class ShoppingBasketScanner
    {
        public event Func<Product, bool> OnAddProduct;
        public event Action<Product> OnRemoveProduct;
        public bool Add(Product product) => OnAddProduct?.Invoke(product) ?? false;
        public void Remove(Product product) => OnRemoveProduct?.Invoke(product);
    }
    // External MainLogicSystem gate is injected. Its network state machine is not simulated here.
    public static class MainLogicSystem
    {
        public static bool ResearchProductLayoutActive;
        public static bool ShoppingRoundInputAllowed;
    }
    public sealed class TaskSystem
    {
        public static readonly TaskSystem Instance = new TaskSystem();
        public int GetActiveResearchTaskId(int id) => ResearchShoppingRoundRules.GetTargetTaskId(GameEvent.EventMgr.Recorder.Tasks.m_TaskList, id);
    }
    public interface ITaskLogicEvent { void UpdateTaskProgressByProduct(int id, int delta); }
    public sealed class TaskEventRecorder : ITaskLogicEvent
    {
        public readonly List<(int id, int delta)> Calls = new List<(int, int)>();
        public readonly TaskList Tasks = new TaskList();
        public void UpdateTaskProgressByProduct(int id, int delta)
        {
            Calls.Add((id, delta));
            Tasks.UpdateTaskProgressByTargetObj(id, delta);
        }
    }
    public static class IActorLogicEvent_Event { public const int ClearShoppingBasket = 1; }
    public static class GameEvent
    {
        public static EventManager EventMgr = new EventManager();
        public static void AddEventListener(int id, Action action) { }
        public static void RemoveEventListener(int id, Action action) { }
    }
    public sealed class EventManager
    {
        public TaskEventRecorder Recorder = new TaskEventRecorder();
        public T GetInterface<T>() where T : class => Recorder as T;
    }
}
