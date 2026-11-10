// Minimal deterministic host surface. The shipped display/guard/Product and the
// installed SDK's real RigidbodyKinematicLocker are compiled without replacement.
// This is lifecycle/ownership coverage, not a substitute for PhysX or real hands.
using System.Reflection;

namespace UnityEngine
{
    public static class Time { public static double realtimeSinceStartupAsDouble; }
    public class Object { }
    public sealed class DisallowMultipleComponent : Attribute { }
    public sealed class RequireComponent : Attribute { public RequireComponent(Type type) { } }
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public static Vector3 zero => new Vector3();
    }
    public class Component : Object
    {
        public GameObject gameObject;
        public Transform transform => gameObject.transform;
        public T GetComponent<T>() where T : Component => gameObject.GetComponent<T>();
        public bool TryGetComponent<T>(out T result) where T : Component => (result = GetComponent<T>()) != null;
        public T[] GetComponentsInChildren<T>(bool includeInactive = false) where T : Component => gameObject.GetComponentsInChildren<T>(includeInactive);
        public T GetComponentInChildren<T>(bool includeInactive = false) where T : Component => GetComponentsInChildren<T>(includeInactive).FirstOrDefault();
        public T GetComponentInParent<T>() where T : Component
        {
            for (Transform parent = transform; parent != null; parent = parent.parent)
                if (parent.GetComponent<T>() is T result) return result;
            return null;
        }
    }
    public class MonoBehaviour : Component
    {
        private bool m_Enabled = true;
        public bool enabled
        {
            get => m_Enabled;
            set
            {
                bool previous = isActiveAndEnabled;
                m_Enabled = value;
                if (previous != isActiveAndEnabled) Lifecycle(this, isActiveAndEnabled ? "OnEnable" : "OnDisable");
            }
        }
        public bool isActiveAndEnabled => enabled && gameObject.activeInHierarchy;
        internal static void Lifecycle(Component instance, string method)
        {
            instance.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.Invoke(instance, null);
        }
    }
    public sealed class Transform : Component
    {
        public Vector3 position;
        public Transform parent;
        public readonly List<Transform> Children = new List<Transform>();
        public void SetParent(Transform value) { parent?.Children.Remove(this); parent = value; parent?.Children.Add(this); }
    }
    public sealed class GameObject : Object
    {
        private readonly List<Component> m_Components = new List<Component>();
        private bool m_Active = true;
        public string name;
        public Transform transform;
        public bool activeInHierarchy => m_Active && (transform.parent == null || transform.parent.gameObject.activeInHierarchy);
        public GameObject(string name = "Fixture") { this.name = name; transform = new Transform { gameObject = this }; m_Components.Add(transform); }
        public T AddComponent<T>() where T : Component, new()
        {
            T instance = new T { gameObject = this };
            m_Components.Add(instance);
            MonoBehaviour.Lifecycle(instance, "Awake");
            if (instance is MonoBehaviour behaviour && behaviour.isActiveAndEnabled) MonoBehaviour.Lifecycle(instance, "OnEnable");
            return instance;
        }
        public T GetComponent<T>() where T : Component => m_Components.OfType<T>().FirstOrDefault();
        public T[] GetComponentsInChildren<T>(bool includeInactive = false) where T : Component
        {
            var result = new List<T>();
            if (includeInactive || activeInHierarchy) result.AddRange(m_Components.OfType<T>());
            foreach (var child in transform.Children) result.AddRange(child.gameObject.GetComponentsInChildren<T>(includeInactive));
            return result.ToArray();
        }
        public void SetActive(bool active)
        {
            var states = GetComponentsInChildren<MonoBehaviour>(true).ToDictionary(b => b, b => b.isActiveAndEnabled);
            m_Active = active;
            foreach (var state in states)
                if (state.Value != state.Key.isActiveAndEnabled) MonoBehaviour.Lifecycle(state.Key, state.Key.isActiveAndEnabled ? "OnEnable" : "OnDisable");
        }
    }
    public sealed class Rigidbody : Component
    {
        public bool isKinematic, useGravity = true, detectCollisions = true;
        public Vector3 velocity, angularVelocity;
    }
    public sealed class Collision { public GameObject gameObject; }
    public static class Debug
    {
        public static void Log(object value, Object context = null) { }
        public static void LogError(object value, Object context = null) => throw new InvalidOperationException(value.ToString());
    }
}
namespace Oculus.Interaction
{
    using UnityEngine;
    public enum InteractableState { Normal, Hover, Select, Disabled }
    public interface IInteractable { InteractableState State { get; } }
    public enum PointerEventType { Select, Unselect, Cancel, Move }
    public enum InteractorState { Normal, Select }
    public sealed class TouchHandGrabInteractor : MonoBehaviour
    {
        public InteractorState State;
        public TestInteractable SelectedInteractable;
    }
    public struct PointerEvent { public PointerEventType Type; public int Identifier; public object Data; }
    public class Grabbable : MonoBehaviour
    {
        public event Action<PointerEvent> WhenPointerEventRaised;
        public int SelectingPointsCount { get; private set; }
        public Rigidbody Body { get; private set; }
        public int SubscriberCount => WhenPointerEventRaised?.GetInvocationList().Length ?? 0;
        public void InjectOptionalRigidbody(Rigidbody body) { Body = body; }
        public void Select(int pointer = 1, object data = null)
        {
            // Matches SDK Grabbable.PointableElementUpdated: SDK lock precedes event.
            if (SelectingPointsCount++ == 0) Body?.LockKinematic();
            WhenPointerEventRaised?.Invoke(new PointerEvent { Type = PointerEventType.Select, Identifier = pointer, Data = data });
        }
        public void Release(PointerEventType type = PointerEventType.Unselect, int pointer = 1)
        {
            if (SelectingPointsCount > 0 && --SelectingPointsCount == 0) Body?.UnlockKinematic();
            WhenPointerEventRaised?.Invoke(new PointerEvent { Type = type, Identifier = pointer });
        }
    }
    public sealed class TestInteractable : MonoBehaviour, IInteractable { public InteractableState State { get; set; } }
}
namespace Oculus.Interaction.Input
{
    public enum Handedness { Left, Right }
    public sealed class HandRef : UnityEngine.MonoBehaviour { public Handedness Handedness; }
}
namespace Mirror
{
    public sealed class SyncVarAttribute : Attribute { }
    public sealed class NetworkIdentity : UnityEngine.Component { }
    public class NetworkBehaviour : UnityEngine.MonoBehaviour
    {
        public bool isServer;
        public uint netId;
        public object netIdentity;
        public virtual void OnStartClient() { }
        public virtual void OnStopClient() { }
    }
}
namespace UnityGameFramework.Runtime { public static class Log { public static void Debug(string value) { } } }
namespace GameMain
{
    public static class GameModule { public static readonly TestEvents Event = new TestEvents(); }
    public sealed class TestEvents { public void Fire(int id, object value) { } }
    public static class AssignNetObjOwnerEventArgs { public const int EventId = 1; public static object Create(object identity) => identity; }
}
namespace GameLogic
{
    public static class MainLogicSystem { public static bool ResearchProductLayoutActive = true; }
    public struct TaskVo { public bool MatchesTarget(int id) => id == 132 || id == 133; }
    public class TestLogicLifecycle { public virtual void OnApplicationPause(bool pause) { } }
    // Captures calls at the qualifier/recorder boundary. The network validity
    // and first-observation guards are exercised independently of this fixture.
    public partial class TaskSystem : TestLogicLifecycle, IDisposable
    {
        public string Token = "round-A";
        public int TaskId = 500;
        public readonly List<(string token, int task, int id, string hand, double start, double confirmation)> Reports = new();
        public readonly List<(int id, string hand, double start, bool ended)> Raw = new();
        public TaskSystem()
        {
            GameMain.ProductDisplayPhysics.SelectionStarted += OnStudySelectionStarted;
            GameMain.ProductDisplayPhysics.SelectionEnded += OnStudySelectionEnded;
            UnityEngine.Time.realtimeSinceStartupAsDouble = 0;
        }
        public void Tick(double seconds)
        {
            UnityEngine.Time.realtimeSinceStartupAsDouble = seconds;
            ConfirmStableStudyGrabs(seconds);
        }
        public void ConfirmAtAdmission(double observedAt) => ConfirmStableStudyGrabs(observedAt);
        public void Dispose()
        {
            GameMain.ProductDisplayPhysics.SelectionStarted -= OnStudySelectionStarted;
            GameMain.ProductDisplayPhysics.SelectionEnded -= OnStudySelectionEnded;
        }
        private bool TryGetStudyAttemptContext(out string token, out int taskId)
        { token = Token; taskId = TaskId; return token != null; }
        private bool TryGetCurrentStudyTarget(out TaskVo target) { target = default; return true; }
        private void ReportQuestStableGrab(string token, int task, int id, string hand, double start, double observedAt) =>
            Reports.Add((token, task, id, hand, start, observedAt));
        private void ReportQuestGrabCandidate(string token, int task, int id, string hand, double start, bool ended) =>
            Raw.Add((id, hand, start, ended));
    }
    public sealed class ProductMovementRecorder
    {
        public static ProductMovementRecorder Instance => null;
        public void RegisterProduct(Product product) { }
        public void UnregisterProduct(Product product) { }
    }
}
// Small catalog for testing the real Product.OnStartClient boundary without loading Unity assets.
namespace GameProto
{
    internal sealed class ConfigSystem
    {
        internal static readonly ConfigSystem Instance = new ConfigSystem();
        internal readonly ProductCatalog Tables = new ProductCatalog();
    }
    internal sealed class ProductCatalog { internal readonly ProductTable TbProductsList = new ProductTable(); }
    internal sealed class ProductTable
    {
        internal ProductConfig GetOrDefault(int id) => id >= 13 && id <= 16 ? new ProductConfig() : null;
    }
    internal sealed class ProductConfig { internal readonly ProductAsset Obj = new ProductAsset(); }
    internal sealed class ProductAsset { internal string PrefabPath => "Products/Aoliao_yuanwei.prefab"; }
}
namespace GameLogic
{
    internal static class EyeHitColliderRegistry
    {
        internal static GameMain.ProductDisplayPhysics Owner;
        internal static int ConfirmedId;
        internal static void ProductSpawned(GameMain.ProductDisplayPhysics root, int id, string path)
        {
            if (!root.IsNetworkSpawnConfirmed || root.ProductId != id || path != "Products/Aoliao_yuanwei.prefab")
                throw new InvalidOperationException("Collider attribution requires the network-confirmed product identity.");
            Owner = root;
            ConfirmedId = id;
        }
        internal static void ProductDespawned(GameMain.ProductDisplayPhysics root)
        {
            if (Owner == root) Owner = null;
        }
    }
}
