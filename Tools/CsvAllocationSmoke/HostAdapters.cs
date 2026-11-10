// External host adapters only. The production formatters, queue/worker loops,
// data structures and codec are compiled from their actual source files.
using System;
using GameFramework.Event;
using UnityEngine;

namespace Mirror { public interface NetworkMessage { } }
namespace GameFramework.Event { public class GameEventArgs : EventArgs { } }
namespace MetaQuestProEyeGazePointDraw
{
    public sealed class PointDraw : MonoBehaviour { public void ResetPointsCount() { } }
}
namespace GameMain
{
    public static class GameModule { public static readonly EventService Event = new EventService(); }
    public sealed class EventService
    {
        public void Subscribe(int id, EventHandler<GameEventArgs> handler) { }
        public void Unsubscribe(int id, EventHandler<GameEventArgs> handler) { }
    }
    public sealed class GazeSavedEventArgs : GameEventArgs
    {
        public static int EventId = 1;
        public bool IsEnabled;
        public string SavePath;
    }
    public sealed class UpdateHMDInfoEventArgs : GameEventArgs
    {
        public static int EventId = 2;
        public Vector3 Position, Rotation;
    }
    public static class UDPClockSync
    {
        public readonly struct ClockSyncSnapshot
        {
            public readonly bool IsReady;
            public readonly string State;
            public readonly double ClockDiff, RoundTripTimeMs, AgeMs, OffsetUncertaintyMs;
            public readonly int SampleCount;
            public ClockSyncSnapshot(bool ready, double diff, double rtt = 2, double age = 3, double uncertainty = 1, int count = 10, string state = "Ready")
            { IsReady = ready; State = state; ClockDiff = diff; RoundTripTimeMs = rtt; AgeMs = age; OffsetUncertaintyMs = uncertainty; SampleCount = count; }
        }
        public static ClockSyncSnapshot Snapshot;
        public static ClockSyncSnapshot GetSnapshot() { return Snapshot; }
    }
    public partial class NetworkPerformanceMonitor
    {
        internal void AddToHistory(string link, PerformanceData data) { }
        internal static string FormatTimestamp(DateTime utcDateTime)
        { return utcDateTime.AddHours(8).ToString("yyyy-MM-dd HH:mm:ss.fff"); }
    }
    public partial class LegacyNetworkPerformanceMonitor
    {
        internal void AddToHistory(string link, PerformanceData data) { }
        internal static string FormatTimestamp(DateTime utcDateTime)
        { return utcDateTime.AddHours(8).ToString("yyyy-MM-dd HH:mm:ss.fff"); }
    }
}
namespace MetaQuestProEyeGazeUDP
{
    public sealed class GazeNetData
    {
        public uint sequence;
        public long timeStamp;
        public double eyePoseReadTimeQuestUnixMs, eyePoseReadTimeOvrSeconds;
        public double eyePoseTimeOvrSeconds, eyePoseTimeQuestUnixMs, eyePoseTimeOffsetFromReadMs;
        public int eyePoseUnityFrame;
        public bool eyePoseTimingValid;
        public string eyeGeometryV1;
        public int sceneLoadEpoch;
    }
}
