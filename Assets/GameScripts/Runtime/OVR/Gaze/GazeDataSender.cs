using System;
using System.Text;
using System.Threading;
using System.Diagnostics;
using System.Globalization;
using UnityEngine;
using MetaQuestProEyeGazeUDP;
using GameMain;

namespace GameLogic
{
    /// <summary>
    /// 凝视点数据发送（TODO 临时：已直接修改）
    /// </summary>
    public partial class GazeDataSender : MonoBehaviour
    {

        /// <summary>
        /// 左眼凝视点数据
        /// </summary>
        private Vector3? m_LeftEyeGazePosition;

        /// <summary>
        /// 右眼凝视点数据
        /// </summary>
        private Vector3? m_RightEyeGazePosition;

        /// <summary>
        /// 双眼凝视点数据
        /// </summary>
        private Vector3? m_DoubleEyesGazePosition;

        // Meta XR Core SDK v72 exposes EyeGazesState.Time for Step.Render, but
        // does not expose the physical eye-camera capture timestamp through this
        // managed API. EyeGazesState.Time is when the returned pose is expressed
        // (tracked, interpolated, or extrapolated). Keep it separate from the
        // closest observable API read time so their semantics cannot be confused.
        private OVRPlugin.EyeGazesState m_EyeGazesState = new OVRPlugin.EyeGazesState
        {
            EyeGazes = new OVRPlugin.EyeGazeState[(int)OVRPlugin.Eye.Count]
        };
        private double m_EyePoseReadTimeQuestUnixMs;
        private double m_EyePoseReadTimeOvrSeconds;
        private double m_EyePoseTimeOvrSeconds;
        private double m_EyePoseTimeQuestUnixMs;
        private double m_EyePoseTimeOffsetFromReadMs;
        private int m_EyePoseUnityFrame;
        private bool m_EyePoseTimingValid;

        [Header("发送间隔")]
        [Tooltip("UDP数据发送间隔（秒），眼动追踪建议使用0.016-0.033秒（30-60Hz）")]
        public float udpSendRate = 0.016f;

        //发送的数据格式
        enum DataType
        {
            Json,
            Byte,
        }
        [SerializeField] private DataType dataType;

        /// <summary>
        /// 发送数据线程
        /// </summary>
        private Thread m_SendThread;

        /// <summary>
        /// 线程运行标志
        /// </summary>
        private volatile bool m_IsRunning;

        /// <summary>
        /// 线程安全锁对象
        /// </summary>
        private object m_LockObj = new object();

        /// <summary>
        /// 时间戳提供器
        /// 通过依赖注入获得，用于获取同步后的时间戳
        /// </summary>
        private ITimestampProvider m_TimestampProvider;

        /// <summary>
        /// 是否开启日志输出
        /// </summary>
        [SerializeField]
        private bool m_IsShowLog = false;

        private readonly StringBuilder m_JsonBuilder = new StringBuilder(1024);
        private readonly byte[] m_GeometryWireBuffer = new byte[EyeGeometryCodec.PacketSize];
        private readonly char[] m_GeometryBase64Buffer = new char[((EyeGeometryCodec.PacketSize + 2) / 3) * 4];
        // Only SendDataThread accesses these buffers. Socket.SendTo is synchronous,
        // so reuse cannot race with the independent clock-sync send producer.
        private char[] m_JsonCharacters = new char[2048];
        private byte[] m_JsonUtf8 = new byte[Encoding.UTF8.GetMaxByteCount(2048)];
        private EyeGeometrySample m_GeometrySample;
        private bool m_HasGeometrySample;

        /// <summary>
        /// 上次发送时间（毫秒）
        /// 用于计算发送频率，使用Stopwatch毫秒值
        /// </summary>
        private long m_LastSendTime;
        private uint m_SendSequence;

        /// <summary>
        /// 发送频率更新事件（注意这是在独立线程调用的）
        /// </summary>/
        public static event Action<float> OnGazeSendFrequencyUpdated;

        #region Unity生命周期

        private void OnEnable()
        {
            ResetScientificCapture();
            UDPManager.Instance.udp.receiveCallback += GetReceive;
            m_IsRunning = true;
            m_SendThread = new Thread(SendDataThread);
            m_SendThread.IsBackground = true;
            m_SendThread.Start();
            m_LastSendTime = 0;
        }

        private void OnDisable()
        {
            EyeHitColliderRegistry.EndEyeSession(m_GeometrySession);
            m_IsRunning = false;
            if (m_SendThread != null)
            {
                m_SendThread.Abort();
                m_SendThread = null;
            }
            UDPManager.Instance.udp.receiveCallback -= GetReceive;
        }

        #endregion

        /// <summary>
        /// 调发送时间间隔
        /// </summary>
        /// <param name="value"></param>
        public void SetUDPSendRate(string value)
        {
            try
            {
                float v = float.Parse(value);
                if (v <= 0)
                    v = 0.1f;
                udpSendRate = v;
            }
            catch (Exception)
            {
                throw;
            }
        }

        public void UpdateGazePosition(Vector3? leftEyeGazePos, Vector3? rightEyeGazePos, Vector3? doubleEyesGazePos)
        {
            // OVREyeGaze has execution order -80 while GetGazePoint (which invokes
            // this method) uses the default order. Query the same Step.Render state
            // here, immediately after the gaze point was calculated, and timestamp
            // the API read before the data crosses to the UDP worker thread.
            bool stateRead = OVRPlugin.GetEyeGazesState(
                OVRPlugin.Step.Render,
                -1,
                ref m_EyeGazesState);
            double readTimeOvrSeconds = OVRPlugin.GetTimeInSeconds();
            double readTimeQuestUnixMs = UDPClockSync.GetLocalUnixTimeMsD();
            double eyePoseTimeOvrSeconds = stateRead
                ? m_EyeGazesState.Time
                : 0d;
            bool timingValid = IsPositiveFinite(readTimeOvrSeconds)
                && IsPositiveFinite(readTimeQuestUnixMs)
                && IsPositiveFinite(eyePoseTimeOvrSeconds);
            double eyePoseTimeQuestUnixMs = timingValid
                ? readTimeQuestUnixMs
                    + (eyePoseTimeOvrSeconds - readTimeOvrSeconds) * 1000d
                : 0d;
            double eyePoseTimeOffsetFromReadMs = timingValid
                ? (eyePoseTimeOvrSeconds - readTimeOvrSeconds) * 1000d
                : 0d;
            int unityFrame = Time.frameCount;
            // Scientific vectors and times share one SDK result, not the display
            // Transforms. Multiple callbacks in a frame reuse its first scientific
            // sample (including that sample's own times), avoiding extra casts.
            EyeGeometrySample geometry = CaptureScientificGeometry(stateRead,
                readTimeQuestUnixMs, readTimeOvrSeconds, eyePoseTimeOvrSeconds, 0);

            lock (m_LockObj)
            {
                m_LeftEyeGazePosition = leftEyeGazePos;
                m_RightEyeGazePosition = rightEyeGazePos;
                m_DoubleEyesGazePosition = doubleEyesGazePos;
                m_EyePoseReadTimeQuestUnixMs = readTimeQuestUnixMs;
                m_EyePoseReadTimeOvrSeconds = readTimeOvrSeconds;
                m_EyePoseTimeOvrSeconds = eyePoseTimeOvrSeconds;
                m_EyePoseTimeQuestUnixMs = eyePoseTimeQuestUnixMs;
                m_EyePoseTimeOffsetFromReadMs = eyePoseTimeOffsetFromReadMs;
                m_EyePoseUnityFrame = unityFrame;
                m_EyePoseTimingValid = timingValid;
                m_GeometrySample = geometry;
                m_HasGeometrySample = true;
            }
        }

        /// <summary>
        /// 设置时间戳提供器
        /// 
        /// 此方法用于依赖注入，由 Assets 层调用并传入具体实现。
        /// 必须在组件启用前调用，以确保能获取到正确的时间戳。
        /// 
        /// 如果未设置，将使用本地 UTC 时间作为默认值。
        /// </summary>
        /// <param name="provider">时间戳提供器实例（通常由 Assets 层创建）</param>
        public void SetTimestampProvider(ITimestampProvider provider)
        {
            m_TimestampProvider = provider;
            // 输出日志
            UnityEngine.Debug.Log("SetTimestampProvider: " + provider);
        }

        #region 接收数据

        /// <summary>
        /// UDP接收回调
        /// </summary>
        /// <param name="msg">接收到的消息</param>
        private void GetReceive(string msg, double arrivalTimeMs)
        {
            // 处理时钟同步请求（来自 PC 端）
            if (msg.Contains("\"clocksync\"") && !msg.Contains("clocksync_resp"))
            {
                UDPClockSync.HandleMessage(msg, arrivalTimeMs);
                return;
            }

            // switch (dataType)
            // {
            //     case DataType.Json:
            //         //GazeNetData data = JsonUtility.FromJson<GazeNetData>(msg);
            //         break;
            //     case DataType.Byte:
            //         break;
            //     default:
            //         break;
            // }
        }



        #endregion

        #region 发送数据

        /// <summary>
        /// 发数据，循环（后台线程）
        /// </summary>
        private void SendDataThread()
        {
            // 重置发送序列号
            m_SendSequence = 0;
            long sendIntervalMs = (long)(udpSendRate * 1000);
            var stopwatch = new Stopwatch();
            stopwatch.Start();

            while (m_IsRunning)
            {
                while (!UDPManager.Instance.udp.ConnectState())
                {
                    Thread.Sleep(10);
                    if (!m_IsRunning) return;
                }

                switch (dataType)
                {
                    case DataType.Json:
                        m_SendSequence++;
                        m_JsonBuilder.Clear();
                        m_JsonBuilder.Append("{");
                        m_JsonBuilder.Append("\"sequence\":");
                        CsvFormatting.Append(m_JsonBuilder, m_SendSequence).Append(',');
                        Vector3? leftEye, rightEye, doubleEye;
                        double eyePoseReadTimeQuestUnixMs;
                        double eyePoseReadTimeOvrSeconds;
                        double eyePoseTimeOvrSeconds;
                        double eyePoseTimeQuestUnixMs;
                        double eyePoseTimeOffsetFromReadMs;
                        int eyePoseUnityFrame;
                        bool eyePoseTimingValid;
                        EyeGeometrySample geometry;
                        bool hasGeometry;
                        lock (m_LockObj)
                        {
                            leftEye = m_LeftEyeGazePosition;
                            rightEye = m_RightEyeGazePosition;
                            doubleEye = m_DoubleEyesGazePosition;
                            eyePoseReadTimeQuestUnixMs = m_EyePoseReadTimeQuestUnixMs;
                            eyePoseReadTimeOvrSeconds = m_EyePoseReadTimeOvrSeconds;
                            eyePoseTimeOvrSeconds = m_EyePoseTimeOvrSeconds;
                            eyePoseTimeQuestUnixMs = m_EyePoseTimeQuestUnixMs;
                            eyePoseTimeOffsetFromReadMs = m_EyePoseTimeOffsetFromReadMs;
                            eyePoseUnityFrame = m_EyePoseUnityFrame;
                            eyePoseTimingValid = m_EyePoseTimingValid;
                            geometry = m_GeometrySample;
                            hasGeometry = m_HasGeometrySample;
                        }

                        AppendJsonEye("isLeftEyeValid", "leftEyeGazePos", leftEye);
                        AppendJsonEye("isRightEyeValid", "rightEyeGazePos", rightEye);
                        AppendJsonEye("isDoubleEyesValid", "doubleEyesGazePos", doubleEye);

                        // Capture the Quest-local timestamp immediately before
                        // serialization completes and Socket.SendTo is called.
                        // Use exactly the same monotonic local clock as the four-
                        // timestamp synchronization and UDP receive boundary.
                        // TimestampProvider may use a separately initialized time
                        // base, which would introduce a small constant bias.
                        long ticks = (long)UDPClockSync.GetLocalUnixTimeMsD();
                        m_JsonBuilder.Append("\"timeStamp\":");
                        CsvFormatting.Append(m_JsonBuilder, ticks).Append(',');
                        AppendJsonDouble("eyePoseReadTimeQuestUnixMs", eyePoseReadTimeQuestUnixMs);
                        m_JsonBuilder.Append(',');
                        AppendJsonDouble("eyePoseReadTimeOvrSeconds", eyePoseReadTimeOvrSeconds);
                        m_JsonBuilder.Append(',');
                        AppendJsonDouble("eyePoseTimeOvrSeconds", eyePoseTimeOvrSeconds);
                        m_JsonBuilder.Append(',');
                        AppendJsonDouble("eyePoseTimeQuestUnixMs", eyePoseTimeQuestUnixMs);
                        m_JsonBuilder.Append(',');
                        AppendJsonDouble("eyePoseTimeOffsetFromReadMs", eyePoseTimeOffsetFromReadMs);
                        m_JsonBuilder.Append(",\"eyePoseUnityFrame\":");
                        CsvFormatting.Append(m_JsonBuilder, eyePoseUnityFrame).Append(',');
                        m_JsonBuilder.Append("\"eyePoseTimingValid\":").Append(eyePoseTimingValid ? "true" : "false");

                        // Old peers ignore this optional string. No second UDP
                        // packet, no Unity APIs or SDK array access on this thread.
                        if (hasGeometry)
                        {
                            // JsonUtility gives old packets a zero for this absent field. Send -1
                            // for an explicitly unbound transition and a positive Quest epoch otherwise.
                            m_JsonBuilder.Append(",\"sceneLoadEpoch\":");
                            if (geometry.SceneLoadEpoch > 0) CsvFormatting.Append(m_JsonBuilder, geometry.SceneLoadEpoch);
                            else m_JsonBuilder.Append("-1");
                            int base64Count = EyeGeometryCodec.Encode(geometry, m_GeometryWireBuffer, m_GeometryBase64Buffer);
                            m_JsonBuilder.Append(",\"eyeGeometryV1\":\"")
                                .Append(m_GeometryBase64Buffer, 0, base64Count).Append('"');
                        }

                        m_JsonBuilder.Append("}");

                        int byteCount = EncodeJsonToUtf8();
                        var sentCnt = UDPManager.Instance.Send(m_JsonUtf8, byteCount);

                        long currentElapsedMs = stopwatch.ElapsedMilliseconds;
                        float deltaTime = (currentElapsedMs - m_LastSendTime) / 1000f;
                        float frequency = deltaTime > 0.001f ? 1.0f / deltaTime : 0f;
                        m_LastSendTime = currentElapsedMs;

                        OnGazeSendFrequencyUpdated?.Invoke(frequency);

                        if (m_IsShowLog)
                        {
                            UnityEngine.Debug.Log($"Gaze UDP Send({frequency:F2}Hz):{sentCnt}):{m_JsonBuilder}");
                        }
                        break;
                    case DataType.Byte:
                        break;
                    default:
                        break;
                }

                Thread.Sleep((int)sendIntervalMs);
            }
        }

        #endregion

        public byte[] ToBytes(Vector3 vector)
        {
            byte[] bytes = new byte[12];
            System.Buffer.BlockCopy(BitConverter.GetBytes(vector.x), 0, bytes, 0, 4);
            System.Buffer.BlockCopy(BitConverter.GetBytes(vector.y), 0, bytes, 4, 4);
            System.Buffer.BlockCopy(BitConverter.GetBytes(vector.z), 0, bytes, 8, 4);
            return bytes;
        }

        private void AppendJsonDouble(string fieldName, double value)
        {
            m_JsonBuilder.Append('\"').Append(fieldName).Append("\":");
            if (IsFinite(value)) CsvFormatting.Append(m_JsonBuilder, value, "R", CultureInfo.InvariantCulture);
            else m_JsonBuilder.Append('0');
        }

        private void AppendJsonEye(string validName, string positionName, Vector3? position)
        {
            m_JsonBuilder.Append('"').Append(validName).Append("\":")
                .Append(position.HasValue ? "true" : "false").Append(',')
                .Append('"').Append(positionName).Append("\":\"");
            if (position.HasValue)
            {
                Vector3 value = position.Value;
                // Keep float32 F3 formatting; widening to double changes rounding.
                CsvFormatting.Append(m_JsonBuilder, value.x, "F3", CultureInfo.InvariantCulture).Append(',');
                CsvFormatting.Append(m_JsonBuilder, value.y, "F3", CultureInfo.InvariantCulture).Append(',');
                CsvFormatting.Append(m_JsonBuilder, value.z, "F3", CultureInfo.InvariantCulture);
            }
            else m_JsonBuilder.Append("(0,0,0)");
            m_JsonBuilder.Append("\",");
        }

        private int EncodeJsonToUtf8()
        {
            int characterCount = m_JsonBuilder.Length;
            if (m_JsonCharacters.Length < characterCount)
                m_JsonCharacters = new char[Math.Max(characterCount, m_JsonCharacters.Length * 2)];
            m_JsonBuilder.CopyTo(0, m_JsonCharacters, 0, characterCount);
            int maximumBytes = Encoding.UTF8.GetMaxByteCount(characterCount);
            if (m_JsonUtf8.Length < maximumBytes)
                m_JsonUtf8 = new byte[maximumBytes];
            return Encoding.UTF8.GetBytes(m_JsonCharacters, 0, characterCount, m_JsonUtf8, 0);
        }

        private static bool IsPositiveFinite(double value)
        {
            return value > 0d && IsFinite(value);
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

    }

}
