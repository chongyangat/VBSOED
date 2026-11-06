// Host-only adapters for the actual linked production ring/statistics methods.
// No networking, clock capture, SDK acquisition or Unity rendering is simulated.
using System;
using System.Collections.Generic;

namespace UnityEngine
{
    public class MonoBehaviour { }
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
    }
    public static class Mathf
    {
        public static int Min(int a, int b) => Math.Min(a, b);
        public static float Min(float a, float b) => Math.Min(a, b);
        public static float Max(float a, float b) => Math.Max(a, b);
        public static int FloorToInt(float value) => (int)Math.Floor(value);
        public static int CeilToInt(float value) => (int)Math.Ceiling(value);
    }
    public static class Debug { public static void Log(object message) { } }
    public static class Time { public static float time; }
}

namespace GameMain
{
    public partial class NetworkPerformanceMonitor
    {
        private int _bufferSize;
        private string _currentLink = "MoCap→VR";
        private readonly Dictionary<string, LinkData> _linkDataDict = new();
        public NetworkPerformanceMonitor(int capacity) { _bufferSize = capacity; }
        private LinkData GetLinkData(string link)
        {
            lock (_linkDataDict)
            {
                if (!_linkDataDict.TryGetValue(link, out var data))
                    _linkDataDict.Add(link, data = new LinkData(_bufferSize, 20));
                return data;
            }
        }
        private ulong GetCurrentUnixTimeMilliseconds() => 12345;
        private DateTime GetCompensatedDateTime() => DateTime.UnixEpoch;
        private string FormatTimestamp(DateTime value) => value.ToString("O");
        private void ExportToCsv(string filePath, string link) => throw new NotSupportedException();
        public void Add(PerformanceData data, string link = "MoCap→VR") => AddToHistory(link, data);
        public void Replace(PerformanceData data, string link = "MoCap→VR") => ReplaceLatestHistory(link, data);
        public void Reset(string link = "MoCap→VR") => GetLinkData(link).Reset();
        public (float, float, float, float, float) Stats(bool arrival, string link = "MoCap→VR") =>
            arrival ? CalculateFrameArrivalDelayStatistics(link) : CalculateLatencyStatistics(link);
        public void CheckAtomic(Action<List<PerformanceData>, (float, float, float, float, float), (float, float, float, float, float)> check)
        {
            var link = GetLinkData(_currentLink);
            lock (link.historyLock)
                check(GetAllHistoryData(), Stats(false), Stats(true));
        }
    }
}
