// Minimal host-only adapters. Tests exercise the actual production controller and
// transport state machine, not Unity rendering, Mirror serialization or sockets.
using System;
using System.Collections.Generic;
using System.Reflection;

namespace UnityEngine
{
    public static class Debug
    {
        public static void LogWarning(object message) { }
    }

    public class Object
    {
        public static void DontDestroyOnLoad(Object value) { }
        public static T[] FindObjectsOfType<T>(bool includeInactive) where T : Object => Array.Empty<T>();
    }
    public class Component : Object
    {
        public GameObject gameObject;
        public Transform transform => gameObject?.transform;
    }
    public class MonoBehaviour : Component { }
    public sealed class GameObject : Object
    {
        public UnityEngine.SceneManagement.Scene scene;
        public string name;
        public readonly Transform transform;
        public GameObject(string name) { this.name = name; transform = new Transform { gameObject = this }; }
        public static GameObject Find(string name) => null;
        public T[] GetComponentsInChildren<T>(bool includeInactive) where T : Object => Array.Empty<T>();
        public T AddComponent<T>() where T : MonoBehaviour, new()
        {
            T component = new T { gameObject = this };
            typeof(T).GetMethod("OnEnable", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(component, null);
            return component;
        }
    }
    public sealed class Transform : Component
    {
        public Transform parent;
    }
    public enum LightShadows { None, Hard, Soft }
    public sealed class Light : Component
    {
        public float intensity;
        public LightType type;
        public LightShadows shadows;
    }
    public sealed class Renderer : Component
    {
        public Material[] sharedMaterials = Array.Empty<Material>();
        public void GetPropertyBlock(MaterialPropertyBlock block, int materialIndex) { }
        public void SetPropertyBlock(MaterialPropertyBlock block, int materialIndex) { }
    }
    public sealed class Material : Object
    {
        public string name;
        public bool HasProperty(int id) => true;
        public bool IsKeywordEnabled(string keyword) => keyword == "_EMISSION";
        public Color GetColor(int id) => new Color(1, 1, 1, 1);
    }
    public sealed class MaterialPropertyBlock
    {
        public void SetColor(int id, Color color) { }
    }
    public sealed class Shader : Object
    {
        public static int PropertyToID(string name) => name.GetHashCode();
    }
    public enum LightType { Spot, Directional, Point, Area }
    public struct Color
    {
        public float r, g, b, a;
        public Color(float r, float g, float b, float a) { this.r = r; this.g = g; this.b = b; this.a = a; }
        public static Color operator *(Color color, float scale) => new Color(color.r * scale, color.g * scale, color.b * scale, color.a * scale);
    }
    public static class Mathf
    {
        public static float Clamp(float value, float min, float max) => Math.Clamp(value, min, max);
        public static float Clamp01(float value) => Math.Clamp(value, 0f, 1f);
        public static float Max(float left, float right) => Math.Max(left, right);
    }
    public static class Time { public static double realtimeSinceStartupAsDouble; }
    [AttributeUsage(AttributeTargets.Field)] public sealed class HeaderAttribute : Attribute { public HeaderAttribute(string text) { } }
    public enum RuntimeInitializeLoadType { SubsystemRegistration, BeforeSceneLoad }
    [AttributeUsage(AttributeTargets.Method)] public sealed class RuntimeInitializeOnLoadMethodAttribute : Attribute
    { public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType type) { } }
}
namespace UnityEngine.SceneManagement
{
    public struct Scene
    {
        public string path;
        public string name;
        public static bool operator ==(Scene left, Scene right) => left.path == right.path && left.name == right.name;
        public static bool operator !=(Scene left, Scene right) => !(left == right);
        public override bool Equals(object obj) => obj is Scene other && this == other;
        public override int GetHashCode() => (path, name).GetHashCode();
    }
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
