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
        public static Vector3 forward => new Vector3(0f, 0f, 1f);
        public float sqrMagnitude => x * x + y * y + z * z;
        public Vector3 normalized => sqrMagnitude > 0f ? this * (1f / MathF.Sqrt(sqrMagnitude)) : zero;
        public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
        public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
        public static Vector3 operator *(Vector3 a, float b) => new Vector3(a.x * b, a.y * b, a.z * b);
    }
    public struct Quaternion
    {
        public float x, y, z, w;
        public Quaternion(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }
        public static Quaternion identity => new Quaternion(0f, 0f, 0f, 1f);
        public static Vector3 operator *(Quaternion rotation, Vector3 point)
        {
            var result = System.Numerics.Vector3.Transform(new System.Numerics.Vector3(point.x, point.y, point.z),
                new System.Numerics.Quaternion(rotation.x, rotation.y, rotation.z, rotation.w));
            return new Vector3(result.X, result.Y, result.Z);
        }
    }
    public sealed class Transform
    {
        public Vector3 position;
        public Quaternion rotation = Quaternion.identity;
        public Vector3 lossyScale = Vector3.one;
        public Vector3 TransformVector(Vector3 value) => rotation * new Vector3(value.x * lossyScale.x, value.y * lossyScale.y, value.z * lossyScale.z);
        public Vector3 TransformPoint(Vector3 value) => position + TransformVector(value);
    }
    public struct LayerMask
    {
        private int value;
        public static implicit operator int(LayerMask mask) => mask.value;
        public static implicit operator LayerMask(int value) => new LayerMask { value = value };
    }
    public static class Mathf { public static float Clamp01(float value) => Math.Clamp(value, 0f, 1f); }
    public enum QueryTriggerInteraction { UseGlobal, Ignore, Collide }
    public sealed class Collider
    {
        public int TestInstanceId;
        public int GetInstanceID() => TestInstanceId;
    }
    public struct RaycastHit { public Vector3 point; public float distance; public Collider collider; }
    public static class Physics
    {
        public delegate bool RaycastProvider(Vector3 origin, Vector3 direction, out RaycastHit hit, float maxDistance, int mask, QueryTriggerInteraction trigger);
        public static RaycastProvider TestRaycast;
        public static int RaycastCalls;
        public static Vector3 LastOrigin, LastDirection;
        public static float LastMaxDistance;
        public static int LastMask;
        public static QueryTriggerInteraction LastTrigger;
        public static bool Raycast(Vector3 origin, Vector3 direction, out RaycastHit hit, float maxDistance, int mask, QueryTriggerInteraction trigger)
        {
            if (TestRaycast == null) throw new NotSupportedException("Physics has no synthetic provider; this harness never accesses a Unity scene.");
            RaycastCalls++;
            LastOrigin = origin; LastDirection = direction; LastMaxDistance = maxDistance; LastMask = mask; LastTrigger = trigger;
            return TestRaycast(origin, direction, out hit, maxDistance, mask, trigger);
        }
        public static void Reset() { TestRaycast = null; RaycastCalls = 0; }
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
        public Func<byte[], int, int> TestSendBytes;
        public int Send(string value) => TestSend != null ? TestSend(value) : udp.SocketSend(value);
        public int Send(byte[] value, int count) => TestSendBytes != null ? TestSendBytes(value, count)
            : TestSend != null ? TestSend(System.Text.Encoding.UTF8.GetString(value, 0, count)) : udp.SocketSend(value, count);
    }
    public static class MainThreadTaskQueue { public static void EnqueueTask(Action callback) => callback(); }
}

// These deterministic providers exercise the production math/control flow only.
// They are NOT the Quest SDK or sensor data. Fail unless a test opts in explicitly.
public static class OVRPlugin
{
    public enum Eye { Left, Right, Count }
    public enum Step { Render }
    public struct Vector3f { public float x, y, z; }
    public struct Quatf { public float x, y, z, w; }
    public struct Posef { public Vector3f Position; public Quatf Orientation; }
    public struct EyeGazeState { public Posef Pose; public float Confidence; public bool IsValid; }
    public struct EyeGazesState { public EyeGazeState[] EyeGazes; public double Time; }
    public delegate bool EyeStateProvider(Step step, int frame, ref EyeGazesState state);
    public static EyeStateProvider TestEyeState;
    public static double TestOvrTime = 100.25d;
    public static int EyeStateCalls;
    public static bool GetEyeGazesState(Step step, int frame, ref EyeGazesState state)
    {
        if (TestEyeState == null) throw new NotSupportedException("No synthetic eye state installed. Host tests never access a Quest sensor.");
        EyeStateCalls++;
        return TestEyeState(step, frame, ref state);
    }
    public static double GetTimeInSeconds()
    {
        if (TestEyeState == null) throw new NotSupportedException("No synthetic SDK clock installed.");
        return TestOvrTime;
    }
    public static void Reset() { TestEyeState = null; EyeStateCalls = 0; TestOvrTime = 100.25d; }
}
public sealed class OVRCameraRig { public UnityEngine.Transform trackingSpace; }
public struct OVRPose { public UnityEngine.Vector3 position; public UnityEngine.Quaternion orientation; }
public static class HostOvrPoseConversion
{
    // Exactly the handedness formulas in SDK v72 OVRCommon.cs:158-165. The
    // extension remains a test adapter; hardware/native pose semantics are not validated.
    public static OVRPose ToOVRPose(this OVRPlugin.Posef pose) => new OVRPose
    {
        position = new UnityEngine.Vector3(pose.Position.x, pose.Position.y, -pose.Position.z),
        orientation = new UnityEngine.Quaternion(-pose.Orientation.x, -pose.Orientation.y, pose.Orientation.z, pose.Orientation.w)
    };
}

namespace GameLogic
{
    // This fixture exercises the shipping gaze transport/recorder; the actual Unity
    // collider registry/lifecycle is covered by CodexEyeHitColliderRegistryValidation.
    internal static class EyeHitColliderRegistry
    {
        internal static int SceneLoadEpoch;
        internal static int EpochForSample(long id, int mask) => SceneLoadEpoch;
        internal static void BeginEyeSession(long id, int mask) { }
        internal static void EndEyeSession(long id) { }
        internal static void ObserveHit(UnityEngine.Collider collider, long id, int frame) { }
        internal static void FinishSample(long id, int frame) { }
    }
}
