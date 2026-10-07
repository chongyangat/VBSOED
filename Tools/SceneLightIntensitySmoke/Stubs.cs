// Minimal host-only adapters. Tests exercise the actual production controller and
// transport state machine, not Unity rendering, Mirror serialization or sockets.
using System;
using System.Collections.Generic;
using System.Reflection;

namespace UnityEngine
{
    public class Object { public static void DontDestroyOnLoad(Object value) { } }
    public class MonoBehaviour : Object { public GameObject gameObject; }
    public sealed class GameObject : Object
    {
        public UnityEngine.SceneManagement.Scene scene;
        public GameObject(string name) { }
        public T AddComponent<T>() where T : MonoBehaviour, new()
        {
            T component = new T { gameObject = this };
            typeof(T).GetMethod("OnEnable", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(component, null);
            return component;
        }
    }
    public sealed class Light : Object { public float intensity; }
    public static class Mathf
    {
        public static float Clamp(float value, float min, float max) => Math.Clamp(value, min, max);
        public static float Abs(float value) => Math.Abs(value);
        public static float Max(float a, float b) => Math.Max(a, b);
    }
    public static class RenderSettings
    {
        public static float ambientIntensity = 1f;
        public static float reflectionIntensity = 1f;
    }
    public static class Time { public static double realtimeSinceStartupAsDouble; }
    [AttributeUsage(AttributeTargets.Field)] public sealed class HeaderAttribute : Attribute { public HeaderAttribute(string text) { } }
    public enum RuntimeInitializeLoadType { SubsystemRegistration, BeforeSceneLoad }
    [AttributeUsage(AttributeTargets.Method)] public sealed class RuntimeInitializeOnLoadMethodAttribute : Attribute
    { public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType type) { } }
}
namespace UnityEngine.SceneManagement
{
    public struct Scene { public string path; public string name; }
    public static class SceneManager
    {
        public static event Action<Scene> sceneUnloaded;
        public static void Unload(string path) => sceneUnloaded?.Invoke(new Scene { path = path });
        public static void Reset() => sceneUnloaded = null;
    }
}
namespace Mirror
{
    public interface NetworkMessage { }
    public class NetworkBehaviour : UnityEngine.MonoBehaviour { }
    public static class Channels { public const int Reliable = 0; }
    public class NetworkConnectionToClient
    {
        public bool isReady = true, isAuthenticated = true;
        public readonly List<object> sent = new List<object>();
        public void Send<T>(T message, int channel) { if (channel != Channels.Reliable) throw new Exception("Unreliable channel"); sent.Add(message); }
    }
    public class LocalConnectionToClient : NetworkConnectionToClient { }
    public class NetworkConnectionToServer { }
    public static class NetworkServer
    {
        public static bool active;
        public static Action<NetworkConnectionToClient> OnDisconnectedEvent;
        public static readonly Dictionary<int, NetworkConnectionToClient> connections = new Dictionary<int, NetworkConnectionToClient>();
        public static readonly Dictionary<Type, Delegate> handlers = new Dictionary<Type, Delegate>();
        public static void ReplaceHandler<T>(Action<NetworkConnectionToClient, T> handler) => handlers[typeof(T)] = handler;
        public static void UnregisterHandler<T>() => handlers.Remove(typeof(T));
        public static void Receive<T>(NetworkConnectionToClient from, T message) => ((Action<NetworkConnectionToClient, T>)handlers[typeof(T)])(from, message);
    }
    public static class NetworkClient
    {
        public static bool active, isConnected, ready;
        public static NetworkConnectionToServer connection;
        public static readonly List<object> sent = new List<object>();
        public static readonly Dictionary<Type, Delegate> handlers = new Dictionary<Type, Delegate>();
        public static void ReplaceHandler<T>(Action<T> handler) => handlers[typeof(T)] = handler;
        public static void UnregisterHandler<T>() => handlers.Remove(typeof(T));
        public static void Send<T>(T message, int channel) { if (channel != Channels.Reliable) throw new Exception("Unreliable channel"); sent.Add(message); }
        public static void Receive<T>(T message) => ((Action<T>)handlers[typeof(T)])(message);
    }
}
