using System;
using UnityEngine;

namespace GameMain
{
    /// <summary>
    /// 基于 UDP 的双向时钟同步
    /// 
    /// 在 UDP 接收线程上执行，不经过主线程，无帧处理延迟。
    /// RTT = 2 × WiFi传输延迟（纯净），不含 Mirror 帧延迟。
    /// 
    /// 协议：
    /// PC → VR: {"cmd":"clocksync","t1":PC_local_ms}
    /// VR → PC: {"cmd":"clocksync_resp","t1":original_t1,"t2":VR_local_ms}
    /// PC 计算: RTT = T3 - T1, clockDiff = T2 + RTT/2 - T3
    /// </summary>
    public static class UDPClockSync
    {
        /// <summary>
        /// 时钟差（毫秒）：clockDiff = VR_local - PC_local
        /// 即 VR 时间 = PC 时间 + clockDiff（正值表示 VR 快，负值表示 VR 慢）
        /// </summary>
        public static double ClockDiff { get; private set; }

        /// <summary>
        /// 是否已完成同步
        /// </summary>
        public static bool IsSynced { get; private set; }

        /// <summary>
        /// 最近一次 RTT（毫秒）
        /// </summary>
        public static double LastRTT { get; private set; }

        // 高精度计时
        private static DateTime s_baseTime;
        private static long s_baseTimestamp;
        private static readonly object s_timeLock = new object();

        // 重同步间隔
        private static float s_resyncInterval = 10f;
        private static float s_lastSyncTime;
        private static bool s_isServer;

        // 远端 Client 地址（从 Mirror 连接动态获取）
        private static string s_currentClientIP;
        private static int s_clientPort = 8081; // VR 端的接收端口（UDPManager.m_SendTargetPort）

        /// <summary>
        /// 获取高精度的本地 Unix 时间戳（毫秒，含小数）
        /// </summary>
        public static double GetLocalUnixTimeMsD()
        {
            lock (s_timeLock)
            {
                if (s_baseTime == default(DateTime))
                {
                    s_baseTime = DateTime.UtcNow;
                    s_baseTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
                }

                long elapsed = System.Diagnostics.Stopwatch.GetTimestamp() - s_baseTimestamp;
                double elapsedMs = (double)elapsed / System.Diagnostics.Stopwatch.Frequency * 1000.0;

                DateTimeOffset baseOffset = new DateTimeOffset(s_baseTime);
                return baseOffset.ToUnixTimeMilliseconds() + elapsedMs;
            }
        }

        /// <summary>
        /// 初始化
        /// </summary>
        public static void Initialize(bool isServer)
        {
            s_isServer = isServer;
            IsSynced = false;
            ClockDiff = 0;

            // PC 端首次同步立即发起（不等 10 秒）
            if (isServer)
            {
                s_lastSyncTime = -s_resyncInterval;
            }
            else
            {
                s_lastSyncTime = Time.time;
            }

            Debug.Log($"[UDPClockSync] Initialized as {(isServer ? "Server(PC)" : "Client(VR)")}");
        }

        /// <summary>
        /// 在 Update 中调用，PC 端定期发送同步请求
        /// </summary>
        public static void Update()
        {
            if (!s_isServer)
                return;

            if (Time.time - s_lastSyncTime >= s_resyncInterval)
            {
                SendSyncRequest();
                s_lastSyncTime = Time.time;
            }
        }

        /// <summary>
        /// 设置远端 Client 地址（由 ASUNetworkRoomManager.OnServerConnect 调用）
        /// </summary>
        public static void SetClientAddress(string ip)
        {
            if (string.IsNullOrEmpty(ip) || ip == s_currentClientIP)
                return;

            s_currentClientIP = ip;
            var udp = MetaQuestProEyeGazeUDP.UDPManager.Instance;
            if (udp != null && udp.udp != null)
            {
                udp.udp.UDPClientAddRess = ip;
                udp.udp.UDPClientPort = s_clientPort;
                Debug.Log($"[UDPClockSync] UDP 目标地址已更新: {ip}:{s_clientPort}");
            }
        }

        /// <summary>
        /// 发送同步请求（PC 端调用）
        /// </summary>
        private static void SendSyncRequest()
        {
            try
            {
                double t1 = GetLocalUnixTimeMsD();
                string msg = JsonUtility.ToJson(new ClockSyncRequest
                {
                    cmd = "clocksync",
                    t1 = t1,
                    // 发送当前时钟差
                    clockDiff = ClockDiff
                });
                SendUDP(msg);
                Debug.Log($"[UDPClockSync] Sent sync request, t1={t1}, clockDiff={ClockDiff}");
            }
            catch (Exception e)
            {
                Debug.LogError($"[UDPClockSync] SendSyncRequest error: {e}");
            }
        }

        /// <summary>
        /// 处理收到的 UDP 消息（在接收线程调用）
        /// 返回 true 表示消息已被处理，false 表示不是时钟同步消息
        /// </summary>
        public static bool HandleMessage(string msg)
        {
            try
            {
                if (msg.Contains("\"clocksync\""))
                {
                    // VR 端收到 PC 的同步请求
                    var req = JsonUtility.FromJson<ClockSyncRequest>(msg);
                    if (req.cmd == "clocksync")
                    {
                        // VR 端收到 PC 的同步请求，更新时钟差
                        ClockDiff = req.clockDiff;
                        Debug.Log($"[UDPClockSync] Received sync request, t1={req.t1}, clockDiff={req.clockDiff}");
                        // 发送响应
                        double t2 = GetLocalUnixTimeMsD();
                        var resp = new ClockSyncResponse
                        {
                            cmd = "clocksync_resp",
                            t1 = req.t1,
                            t2 = t2
                        };
                        SendUDP(JsonUtility.ToJson(resp));
                        Debug.Log($"[UDPClockSync] Sent sync response, t1={req.t1}, t2={t2}");
                        return true;
                    }
                }
                else 
                if (msg.Contains("\"clocksync_resp\""))
                {
                    // PC 端收到 VR 的同步响应
                    var resp = JsonUtility.FromJson<ClockSyncResponse>(msg);
                    if (resp.cmd == "clocksync_resp")
                    {
                        double t3 = GetLocalUnixTimeMsD();
                        double rtt = t3 - resp.t1;
                        double oneWayDelay = rtt / 2.0;
                        double newClockDiff = resp.t2 + oneWayDelay - t3;

                        if (!IsSynced)
                        {
                            ClockDiff = newClockDiff;
                        }
                        else
                        {
                            // EMA 平滑
                            ClockDiff = (ClockDiff + newClockDiff) / 2.0;
                        }

                        LastRTT = rtt;
                        IsSynced = true;

                        Debug.Log($"[UDPClockSync] Synced - RTT={rtt:F2}ms, OneWay={oneWayDelay:F2}ms, ClockDiff={ClockDiff:F2}ms");
                    }
                    return true;
                }
            }
            catch (Exception e)
            {
                Debug.LogError($"[UDPClockSync] HandleMessage error: {e}");
            }
            return false;
        }

        /// <summary>
        /// 发送 UDP 消息
        /// </summary>
        private static void SendUDP(string msg)
        {
            var udp = MetaQuestProEyeGazeUDP.UDPManager.Instance;
            if (udp != null && udp.udp != null && udp.udp.ConnectState())
            {
                udp.udp.SocketSend(msg);
            }
            else
            {
                Debug.LogWarning($"[UDPClockSync] SendUDP error: UDPManager not initialized or not connected");
            }
        }

        [Serializable]
        private class ClockSyncRequest
        {
            public string cmd;
            public double t1;

            /// <summary>
            /// 计算好的时钟差（毫秒），同步到 VR 端
            /// </summary>
            public double clockDiff;
        }

        [Serializable]
        private class ClockSyncResponse
        {
            public string cmd;
            public double t1;
            public double t2;
        }

        #region 测试支持

        /// <summary>
        /// 测试用：手动设置时钟差
        /// </summary>
        public static void SetClockDiffForTest(double diff, bool synced = true)
        {
            ClockDiff = diff;
            IsSynced = synced;
        }

        /// <summary>
        /// 测试用：获取本地时间（暴露给外部测试）
        /// </summary>
        public static double TestGetLocalTimeMsD()
        {
            return GetLocalUnixTimeMsD();
        }

        #endregion
    }
}
