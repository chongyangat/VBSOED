using System;
using System.Collections.Generic;
using Mirror;
namespace Mirror
{
    public interface NetworkMessage { }
    public class NetworkConnectionToClient
    {
        public int connectionId; public bool isReady;
        public readonly List<object> Sent = new List<object>();
        public void Send<T>(T message) where T : struct, NetworkMessage => Sent.Add(message);
    }
    public class LocalConnectionToClient : NetworkConnectionToClient { }
    public static class NetworkServer
    {
        public static bool active;
        public static readonly Dictionary<int, NetworkConnectionToClient> connections = new Dictionary<int, NetworkConnectionToClient>();
        private static readonly Dictionary<Type, Delegate> handlers = new Dictionary<Type, Delegate>();
        public static void ReplaceHandler<T>(Action<NetworkConnectionToClient, T> handler) where T : struct, NetworkMessage => handlers[typeof(T)] = handler;
        public static void UnregisterHandler<T>() where T : struct, NetworkMessage => handlers.Remove(typeof(T));
        public static bool HasHandler<T>() where T : struct, NetworkMessage => handlers.ContainsKey(typeof(T));
        public static void Deliver<T>(NetworkConnectionToClient connection, T message) where T : struct, NetworkMessage
        {
            if (!handlers.TryGetValue(typeof(T), out var handler))
                throw new InvalidOperationException("Mirror would disconnect on unknown message: " + typeof(T).Name);
            ((Action<NetworkConnectionToClient, T>)handler)(connection, message);
        }
        public static void Reset() { active = true; connections.Clear(); handlers.Clear(); }
    }
}
namespace UnityEngine
{
    public class MonoBehaviour
    {
        public bool isActiveAndEnabled = true;
        public GameObject gameObject;
        protected static void DontDestroyOnLoad(object value) { }
        protected static void Destroy(object value) { }
    }
    public class GameObject
    {
        public GameObject(string name) { }
        public T AddComponent<T>() where T : MonoBehaviour, new() => new T { gameObject = this };
    }
    public static class Time { public static double realtimeSinceStartupAsDouble; }
    public static class Debug
    {
        public static void Log(object value) { }
        public static void LogWarning(object value) { }
    }
    // Host substitutes only; actual Unity JsonUtility and Mirror Weaver are verified separately.
    public static class JsonUtility
    {
        private static System.Text.Json.JsonSerializerOptions Options(bool pretty = false) =>
            new System.Text.Json.JsonSerializerOptions { IncludeFields = true, IgnoreReadOnlyProperties = true, WriteIndented = pretty };
        public static string ToJson(object value, bool prettyPrint = false) => System.Text.Json.JsonSerializer.Serialize(value, Options(prettyPrint));
        public static T FromJson<T>(string json) => System.Text.Json.JsonSerializer.Deserialize<T>(json, Options());
    }
}
namespace GameMain
{
    public static class UDPClockSync
    {
        public static bool Ready = true;
        public static double GetLocalUnixTimeMsD() => 1700000000000d + UnityEngine.Time.realtimeSinceStartupAsDouble * 1000;
    }
    public sealed class EyeTrackingValidationManager
    { public static EyeTrackingValidationManager Instance; public bool IsRunning; }
    public sealed class EyeMotionCalibrationManager
    {
        public static EyeMotionCalibrationManager Instance;
        public bool IsRunning;
        public static bool TryGetReadyQuest(out NetworkConnectionToClient selected, out string reason)
        {
            selected = null; reason = "No unique ready Quest"; int count = 0;
            if (!NetworkServer.active || !UDPClockSync.Ready) return false;
            foreach (var c in NetworkServer.connections.Values)
            { if (c == null || c is LocalConnectionToClient) continue; count++; if (c.isReady) selected = c; }
            return count == 1 && selected != null;
        }
    }
}
