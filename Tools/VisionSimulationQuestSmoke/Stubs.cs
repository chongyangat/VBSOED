// Host adapters for deterministic controller tests; no Unity player, native XR,
// Mirror transport, camera, shader or GPU behavior is simulated by this harness.
using System;
using System.Collections.Generic;
using System.Linq;

namespace UnityEngine
{
    public class Object
    {
        public static readonly List<object> Instances = new List<object>();
        public static T[] FindObjectsOfType<T>() => Instances.OfType<T>().ToArray();
        public static void Destroy(object value) { }
        public static void DontDestroyOnLoad(object value) { }
    }
    public class MonoBehaviour : Object
    {
        public bool isActiveAndEnabled = true;
        public GameObject gameObject = new GameObject("host");
    }
    public sealed class GameObject
    {
        public GameObject(string name) { }
        public T AddComponent<T>() where T : new() => new T();
    }
    public enum RuntimeInitializeLoadType { AfterSceneLoad }
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class RuntimeInitializeOnLoadMethodAttribute : Attribute
    { public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType value) { } }
    public static class Time { public static double realtimeSinceStartupAsDouble; public static int frameCount; }
    public static class Debug { public static readonly List<string> Warnings = new List<string>(); public static void LogWarning(object value) => Warnings.Add(value.ToString()); }
    public struct FrameTiming { public double cpuFrameTime, gpuFrameTime; }
    public static class FrameTimingManager
    {
        public static double CpuMs = 8, GpuMs = 6;
        public static bool Available = true;
        public static void CaptureFrameTimings() { }
        public static uint GetLatestTimings(uint count, FrameTiming[] timings)
        { if (!Available) return 0; timings[0] = new FrameTiming { cpuFrameTime = CpuMs, gpuFrameTime = GpuMs }; return 1; }
    }
    public static class JsonUtility
    {
        private static readonly System.Text.Json.JsonSerializerOptions Options = new System.Text.Json.JsonSerializerOptions
        { IncludeFields = true, IgnoreReadOnlyProperties = true };
        public static string ToJson(object value) => System.Text.Json.JsonSerializer.Serialize(value, Options);
        public static T FromJson<T>(string value) => System.Text.Json.JsonSerializer.Deserialize<T>(value, Options);
    }
}
namespace UnityEngine.XR
{
    public static class XRSettings
    {
        public enum StereoRenderingMode { MultiPass, SinglePass, SinglePassInstanced, SinglePassMultiview }
        public static StereoRenderingMode stereoRenderingMode = StereoRenderingMode.MultiPass;
    }
}
namespace UnityEngine.SceneManagement
{
    public struct Scene { }
    public static class SceneManager
    {
        public static event Action<Scene, Scene> activeSceneChanged;
        public static int SubscriberCount => activeSceneChanged?.GetInvocationList().Length ?? 0;
        public static void Raise() => activeSceneChanged?.Invoke(default, default);
    }
}
namespace Mirror
{
    public interface NetworkMessage { }
    public sealed class NetworkConnectionToServer { }
    public static class Channels { public const int Reliable = 0; }
    public static class NetworkClient
    {
        public static bool active = true, ready = true, isConnected = true;
        public static NetworkConnectionToServer connection;
        public static readonly Dictionary<Type, Delegate> Handlers = new Dictionary<Type, Delegate>();
        public static readonly List<object> Sent = new List<object>();
        public static int SendAttempts;
        public static void ReplaceHandler<T>(Action<T> handler) => Handlers[typeof(T)] = handler;
        public static void UnregisterHandler<T>() => Handlers.Remove(typeof(T));
        public static void Send<T>(T value, int channel)
        {
            SendAttempts++;
            if (!active || !isConnected || connection == null)
                throw new InvalidOperationException("NetworkClient Send when not connected to a server");
            Sent.Add(value);
        }
        public static void Receive<T>(T value) => ((Action<T>)Handlers[typeof(T)])(value);
        public static void Reset() { Handlers.Clear(); Sent.Clear(); SendAttempts = 0;
            connection = new NetworkConnectionToServer(); active = ready = isConnected = true; }
    }
}
public sealed class OVRCameraRig : UnityEngine.MonoBehaviour { }
public sealed class OVRDisplay
{
    public event Action RecenteredPose;
    public int SubscriberCount => RecenteredPose?.GetInvocationList().Length ?? 0;
    public void Raise() => RecenteredPose?.Invoke();
}
public static class OVRManager { public static OVRDisplay display; }
namespace GameLogic
{
    public struct EyeGeometrySample { public uint Sequence; public double PoseOvrSeconds; }
    public sealed class GazeDataSender : UnityEngine.MonoBehaviour
    {
        public OVRCameraRig ScientificRig;
        public static event Action<GazeDataSender, EyeGeometrySample, OVRCameraRig> ScientificSampleCaptured;
        public static int SubscriberCount => ScientificSampleCaptured?.GetInvocationList().Length ?? 0;
        public static void Raise(GazeDataSender source, EyeGeometrySample sample, OVRCameraRig rig)
            => ScientificSampleCaptured?.Invoke(source, sample, rig);
    }
}
namespace GameMain
{
    public static class UDPClockSync { public static double GetLocalUnixTimeMsD() => 1000000 + UnityEngine.Time.realtimeSinceStartupAsDouble * 1000; }
    public static class QuestEyeTrackingValidation
    {
        public static bool IsRunning;
        public static event Action<bool> RunningChanged;
        public static int SubscriberCount => RunningChanged?.GetInvocationList().Length ?? 0;
        public static void SetRunning(bool value) { IsRunning = value; RunningChanged?.Invoke(value); }
    }
    public static class QuestEyeMotionCalibration { public static bool IsRunning; }
    public static class VisionSimulationRenderState
    {
        public static bool Suspended;
        public static VisionSimulationQuality EffectiveQuality;
        public static int LastRenderedFrame = -1, EstimatedPassCount, ViewportWidth, ViewportHeight;
        public static int LeftLastRenderedFrame = -1, RightLastRenderedFrame = -1;
        public static string Diagnostic = "host render bridge";
        public static string LeftDiagnostic = "host left bridge", RightDiagnostic = "host right bridge";
        public static double AppliedSdkTime;
        public static uint AppliedGazeSequence;
        public static int ApplyCount, ClearCount, GazeCount;
        public static VisionSimulationProfile Profile;
        public static OVRCameraRig Rig;
        public static void Apply(VisionSimulationProfile profile, uint revision) { ApplyCount++; Profile = profile; }
        public static void SetRig(OVRCameraRig rig) => Rig = rig;
        public static void SetGaze(GameLogic.EyeGeometrySample sample)
        { GazeCount++; AppliedSdkTime = sample.PoseOvrSeconds; AppliedGazeSequence = sample.Sequence; }
        public static void Clear() { ClearCount++; Profile = null; Rig = null; Suspended = false; LastRenderedFrame = -1;
            LeftLastRenderedFrame = RightLastRenderedFrame = -1; ViewportWidth = ViewportHeight = 0; AppliedSdkTime = 0; AppliedGazeSequence = 0; }
        public static void Reset() { Clear(); ApplyCount = ClearCount = GazeCount = 0; }
    }
}
