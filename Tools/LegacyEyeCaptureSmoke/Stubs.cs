// Host adapters only. The actual recorder, receiver, UDP methods and legacy DTO
// are compiled from their production files by the project. This does not run Unity.
using System;
using System.Collections.Generic;
using System.Text.Json;

namespace UnityEngine
{
    public class MonoBehaviour
    {
        protected static T FindObjectOfType<T>() where T : class => null;
    }
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public static Vector3 zero => new Vector3(0f, 0f, 0f);
        public static Vector3 one => new Vector3(1f, 1f, 1f);
    }
    public sealed class HeaderAttribute : Attribute { public HeaderAttribute(string text) { } }
    public sealed class TooltipAttribute : Attribute { public TooltipAttribute(string text) { } }
    public sealed class SerializeField : Attribute { }
    public static class Time { public static int frameCount; }
    public static class Debug
    {
        public static readonly List<string> Errors = new List<string>();
        public static void Log(object value) { }
        public static void LogWarning(object value) { }
        public static void LogError(object value) { lock (Errors) Errors.Add(value?.ToString() ?? string.Empty); }
    }
    public static class JsonUtility
    {
        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions { IncludeFields = true };
        public static string ToJson(object value) => JsonSerializer.Serialize(value, value.GetType(), Options);
        public static T FromJson<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
    }
}
namespace UnityEngine.Events
{
    public sealed class UnityEvent<T1, T2, T3, T4>
    {
        private event Action<T1, T2, T3, T4> listeners;
        public void AddListener(Action<T1, T2, T3, T4> listener) => listeners += listener;
        public void RemoveListener(Action<T1, T2, T3, T4> listener) => listeners -= listener;
        public void Invoke(T1 a, T2 b, T3 c, T4 d) => listeners?.Invoke(a, b, c, d);
    }
}
namespace GameFramework.Event { public class GameEventArgs : EventArgs { } }
namespace GameMain
{
    public static class GameModule { public static readonly EventService Event = new EventService(); }
    public sealed class EventService
    {
        public void Subscribe(int id, EventHandler<GameFramework.Event.GameEventArgs> handler) { }
        public void Unsubscribe(int id, EventHandler<GameFramework.Event.GameEventArgs> handler) { }
    }
    public sealed class GazeSavedEventArgs : GameFramework.Event.GameEventArgs
    {
        public static int EventId;
        public bool IsEnabled;
        public string SavePath;
    }
    public sealed class UpdateHMDInfoEventArgs : GameFramework.Event.GameEventArgs
    {
        public static int EventId;
        public UnityEngine.Vector3 Position, Rotation;
    }
    public static class UDPClockSync
    {
        public readonly struct ClockSyncSnapshot
        {
            public readonly bool IsReady;
            public readonly string State;
            public readonly double ClockDiff, RoundTripTimeMs, AgeMs, OffsetUncertaintyMs;
            public readonly int SampleCount;
            public ClockSyncSnapshot(bool ready, double clockDiff)
            {
                IsReady = ready;
                State = ready ? "SmokeMapping" : "NotReady";
                ClockDiff = clockDiff;
                RoundTripTimeMs = 2;
                AgeMs = 3;
                OffsetUncertaintyMs = 1;
                SampleCount = ready ? 10 : 0;
            }
        }
        private static readonly object Gate = new object();
        private static ClockSyncSnapshot snapshot;
        public static void SetSnapshot(ClockSyncSnapshot value) { lock (Gate) snapshot = value; }
        public static ClockSyncSnapshot GetSnapshot() { lock (Gate) return snapshot; }
        public static void HandleMessage(string message, double arrivalTimeMs) { }
        public static double GetLocalUnixTimeMsD() => 1700000000130d;
    }
    public sealed class NetworkPerformanceMonitor
    {
        public static NetworkPerformanceMonitor Instance;
        public void OnEyeTrackingDataReceived(uint sequence, ulong timestamp, double arrivalTimeMs) { }
        public void UpdateLinkActivity(string name) { }
    }
}
namespace UnityGameFramework.Runtime
{
    public static class Log
    {
        public static void Info(string text) { }
        public static void Debug(string text) { }
        public static void Error(string text) { }
    }
}
namespace MetaQuestProEyeGazePointDraw
{
    public sealed class PointDraw { public void ResetPointsCount() { } }
}
namespace MetaQuestProEyeGazeUDP
{
    public sealed class UDPManager
    {
        public static readonly UDPManager Instance = new UDPManager();
        public readonly UDP udp = new UDP();
        public Func<string, int> TestSend;
        public int Send(string value) => TestSend != null ? TestSend(value) : udp.SocketSend(value);
    }
    public static class MainThreadTaskQueue { public static void EnqueueTask(Action callback) => callback(); }
}

// SDK acquisition is deliberately outside this test. Fail if accidentally called.
public static class OVRPlugin
{
    public enum Eye { Left, Right, Count }
    public enum Step { Render }
    public struct EyeGazeState { }
    public struct EyeGazesState { public EyeGazeState[] EyeGazes; public double Time; }
    public static bool GetEyeGazesState(Step step, int frame, ref EyeGazesState state) =>
        throw new NotSupportedException("Host tests must not simulate or call SDK eye acquisition.");
    public static double GetTimeInSeconds() =>
        throw new NotSupportedException("SDK timing is not exercised by the serialization test.");
}
