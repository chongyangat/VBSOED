// Host-only substitutes. The lifecycle, protocol, codec and threaded CSV writer
// are linked production code; tests advance a deterministic Unity clock.
using System;
using System.Collections.Generic;

namespace UnityEngine
{
    public class MonoBehaviour
    {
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
}

namespace Mirror
{
    public class NetworkConnectionToClient
    {
        public int connectionId;
        public bool isReady;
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
        public static void Deliver<T>(NetworkConnectionToClient connection, T message) where T : struct, NetworkMessage =>
            ((Action<NetworkConnectionToClient, T>)handlers[typeof(T)])(connection, message);
        public static void Reset() { active = true; connections.Clear(); handlers.Clear(); }
    }
}

namespace GameMain
{
    public static class UDPClockSync
    {
        public struct Snapshot { public bool IsReady; }
        public static bool Ready = true;
        public static Snapshot GetSnapshot() => new Snapshot { IsReady = Ready };
        public static double GetLocalUnixTimeMsD() => 1700000000000d + UnityEngine.Time.realtimeSinceStartupAsDouble * 1000;
    }
}
