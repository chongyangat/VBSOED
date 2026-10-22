// Minimal deterministic host surface. The shipped display/guard/Product and the
// installed SDK's real RigidbodyKinematicLocker are compiled without replacement.
// This is lifecycle/ownership coverage, not a substitute for PhysX or real hands.
using System.Reflection;

namespace UnityEngine
{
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
    public struct PointerEvent { public PointerEventType Type; public int Identifier; }
    public class Grabbable : MonoBehaviour
    {
        public event Action<PointerEvent> WhenPointerEventRaised;
        public int SelectingPointsCount { get; private set; }
        public Rigidbody Body { get; private set; }
        public int SubscriberCount => WhenPointerEventRaised?.GetInvocationList().Length ?? 0;
        public void InjectOptionalRigidbody(Rigidbody body) { Body = body; }
        public void Select()
        {
            // Matches SDK Grabbable.PointableElementUpdated: SDK lock precedes event.
            if (SelectingPointsCount++ == 0) Body?.LockKinematic();
            WhenPointerEventRaised?.Invoke(new PointerEvent { Type = PointerEventType.Select, Identifier = 1 });
        }
        public void Release(PointerEventType type = PointerEventType.Unselect)
        {
            if (SelectingPointsCount > 0 && --SelectingPointsCount == 0) Body?.UnlockKinematic();
            WhenPointerEventRaised?.Invoke(new PointerEvent { Type = type, Identifier = 1 });
        }
    }
    public sealed class TestInteractable : MonoBehaviour, IInteractable { public InteractableState State { get; set; } }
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
    public sealed class ProductMovementRecorder
    {
        public static ProductMovementRecorder Instance => null;
        public void RegisterProduct(Product product) { }
        public void UnregisterProduct(Product product) { }
    }
}
