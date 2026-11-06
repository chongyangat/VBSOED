// Host substitutes only. The linked ShoppingBasket and CashRegister files are
// the production sources; TaskSystem/Mirror/Unity are deliberately not under test.
using System;
using System.Collections.Generic;

namespace UnityEngine
{
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class SerializeField : Attribute { }
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class TooltipAttribute : Attribute { public TooltipAttribute(string value) { } }
    public class GameObject { public bool Destroyed; }
    public class MonoBehaviour
    {
        public string name = "smoke object";
        public GameObject gameObject = new GameObject();
        protected static void Destroy(GameObject target) { target.Destroyed = true; }
    }
    public static class Debug
    {
        public static void Log(object value) { }
        public static void LogWarning(object value) { }
    }
}

namespace TMPro { public sealed class TextMeshPro { public string text; } }
namespace UnityGameFramework.Runtime { public static class Log { } }

namespace GameLogic
{
    public static class MainLogicSystem
    {
        public static bool ShoppingRoundInputAllowed = true;
        public static bool ResearchProductLayoutActive = true;
    }

    public sealed class Product : UnityEngine.MonoBehaviour
    {
        public int Id { get; }
        public float Price { get; }
        public Product(int id, float price = 1) { Id = id; Price = price; name = "product-" + id; }
    }

    public sealed class CashRegisterScanner
    {
        public event Func<Product, bool> OnAddProduct;
        public bool Enter(Product product) => OnAddProduct?.Invoke(product) ?? false;
    }

    public sealed class ShoppingBasketScanner
    {
        public event Func<Product, bool> OnAddProduct;
        public event Action<Product> OnRemoveProduct;
        public bool Enter(Product product) => OnAddProduct?.Invoke(product) ?? false;
        public void Exit(Product product) => OnRemoveProduct?.Invoke(product);
    }

    public readonly record struct Attempt(string Token, int TaskId, int ProductId);

    // Controllable collaborator, not a substitute validation of the production
    // TaskSystem gate. Captures the exact context the real basket passes along.
    public sealed class TaskSystem
    {
        public static TaskSystem Instance = new TaskSystem();
        public bool IsOrderedStudy = true;
        public string Token = "round-A";
        public int CurrentTaskId = 500;
        public bool Pending;
        public readonly HashSet<int> SubmittedProducts = new HashSet<int>();
        public readonly Dictionary<int, int> LegacyTaskIds = new Dictionary<int, int>();
        public readonly List<Attempt> Requests = new List<Attempt>();
        public readonly List<Attempt> Accepted = new List<Attempt>();
        public Action<Attempt> BeforeRequest;
        public Action<Attempt> OnAccepted;

        public bool TryGetStudyAttemptContext(out string token, out int taskId)
        {
            token = null;
            taskId = -1;
            if (!MainLogicSystem.ShoppingRoundInputAllowed || !IsOrderedStudy || Pending || CurrentTaskId < 0)
                return false;
            token = Token;
            taskId = CurrentTaskId;
            return true;
        }

        public bool RequestStudyBasketAttempt(string token, int taskId, int productId)
        {
            var attempt = new Attempt(token, taskId, productId);
            Requests.Add(attempt);
            BeforeRequest?.Invoke(attempt);
            if (Pending || token != Token || taskId != CurrentTaskId || !SubmittedProducts.Add(productId))
                return false;
            Pending = true;
            Accepted.Add(attempt);
            OnAccepted?.Invoke(attempt);
            return true;
        }

        public int GetActiveResearchTaskId(int productId) =>
            LegacyTaskIds.TryGetValue(productId, out int taskId) ? taskId : -1;
    }

    public interface ITaskLogicEvent { void UpdateTaskProgressByProduct(int productId, int delta); }
    public enum IActorLogicEvent_Event { ClearShoppingBasket }

    public sealed class TaskEvents : ITaskLogicEvent
    {
        public readonly List<(int ProductId, int Delta)> Progress = new List<(int, int)>();
        public void UpdateTaskProgressByProduct(int productId, int delta) => Progress.Add((productId, delta));
    }

    public sealed class EventManager
    {
        public readonly TaskEvents Tasks = new TaskEvents();
        public T GetInterface<T>() => (T)(object)Tasks;
    }

    public static class GameEvent
    {
        public static EventManager EventMgr = new EventManager();
        public static void AddEventListener(IActorLogicEvent_Event key, Action action) { }
        public static void RemoveEventListener(IActorLogicEvent_Event key, Action action) { }
    }
}
