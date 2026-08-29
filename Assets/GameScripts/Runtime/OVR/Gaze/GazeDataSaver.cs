using UnityEngine;
using System.IO;
using System.Collections.Generic;
using GameMain;
using GameFramework.Event;
using System.Text;
using MetaQuestProEyeGazePointDraw;
using MetaQuestProEyeGazeUDP;
using System.Threading;
using System;
using System.Globalization;

namespace GameLogic
{
    /// <summary>
    /// 眼动数据保存器
    /// </summary>
    public class GazeDataSaver : MonoBehaviour
    {
        // 写入线程
        private Thread m_SaveThread;
        // 线程安全队列
        private readonly Queue<string> m_DataQueue = new Queue<string>();
        private readonly object m_QueueLock = new object();
        // 线程控制
        private volatile bool m_IsRunning = false;
        private readonly AutoResetEvent m_DataEvent = new AutoResetEvent(false);

        //点编号计数器
        private int pointCounter = 0;

        private PointDraw m_PointDraw;


        #region 控制

        /// <summary>
        /// 是否启用
        /// </summary>
        private bool m_IsEnabled = false;

        /// <summary>
        /// 配置眼动数据保存
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">事件参数</param>
        private void OnConfigured(object sender, GameEventArgs e)
        {
            var args = e as GazeSavedEventArgs;
            if (args == null) return;
            
            bool previousEnabled = m_IsEnabled;
            m_IsEnabled = args.IsEnabled;
            
            // 禁用时需要重置头显数据
            ResetHMD();
            
            // 重置编号计数器
            if (m_IsEnabled)
            {
                pointCounter = 0;
                // 重置绘制点计数
                if (m_PointDraw != null)
                {
                    m_PointDraw.ResetPointsCount();
                }
                
                // 如果之前未启用，现在启用，启动写入线程
                if (!previousEnabled)
                {
                    StartSaveThread();
                }
            }
            else
            {
                // 如果之前启用，现在禁用，停止写入线程
                if (previousEnabled)
                {
                    StopSaveThread();
                }
            }
            
            m_SaveFilePath = args.SavePath;
            Debug.Log($"GazeDataSaver: {m_IsEnabled}, {m_SaveFilePath}");
        }

        /// <summary>
        /// 启动写入线程
        /// </summary>
        private void StartSaveThread()
        {
            if (m_SaveThread != null && m_SaveThread.IsAlive) return;
            
            m_IsRunning = true;
            m_SaveThread = new Thread(SaveThreadLoop)
            {
                IsBackground = true,
                Name = "GazeDataSaveThread"
            };
            m_SaveThread.Start();
            Debug.Log("GazeDataSaver: 写入线程已启动");
        }

        /// <summary>
        /// 停止写入线程
        /// </summary>
        private void StopSaveThread()
        {
            if (m_SaveThread == null || !m_SaveThread.IsAlive) return;
            
            m_IsRunning = false;
            m_DataEvent.Set(); // 唤醒线程
            m_SaveThread.Join(1000); // 等待最多1秒
            Debug.Log("GazeDataSaver: 写入线程已停止");
        }

        /// <summary>
        /// 写入线程循环
        /// </summary>
        private void SaveThreadLoop()
        {
            while (m_IsRunning)
            {
                // 等待数据
                m_DataEvent.WaitOne();
                
                // 处理队列中的所有数据
                while (m_IsRunning)
                {
                    string lineToWrite = null;
                    
                    lock (m_QueueLock)
                    {
                        if (m_DataQueue.Count > 0)
                        {
                            lineToWrite = m_DataQueue.Dequeue();
                        }
                    }
                    
                    if (lineToWrite == null)
                    {
                        break; // 队列已空
                    }
                    
                    // 写入文件
                    try
                    {
                        WriteLastLine(m_SaveFilePath, lineToWrite);
                    }
                    catch (System.Exception ex)
                    {
                        Debug.LogError($"GazeDataSaver: 写入文件失败 - {ex}");
                    }
                }
            }
        }

        #endregion

        #region 接收与解析数据

        public void OnRecieved(GazeNetData gazePoint, Vector3? leftEyeGazePos, Vector3? rightEyeGazePos, Vector3? doubleEyesGazePos)
        {
            if (!m_IsEnabled) return;
            var message = new StringBuilder();
            // 格式化的时间戳：年-月-日 时:分:秒
            // var time = new System.DateTime(timeStamp);
            // TODO 临时 头显传送过程的时间戳有问题，先用管理端本地的时间戳代替
            var time = System.DateTime.Now;

            // 点编号
            message.Append(pointCounter.ToString());
            message.Append(',');

            // 日期
            message.Append(time.ToString("yyyy-MM-dd"));
            // 时间
            message.Append(',');
            message.Append('\'');
            message.Append(time.ToString("HH:mm:ss.fff"));
            // 双眼
            message.Append(',');
            message.Append(Vec3ToString(doubleEyesGazePos));
            // 左眼
            message.Append(',');
            message.Append(Vec3ToString(leftEyeGazePos));
            // 右眼
            message.Append(',');
            message.Append(Vec3ToString(rightEyeGazePos));
            // 头显位置
            message.Append(',');
            message.Append(Vec3ToString(m_HMDPos));
            // 头显朝向
            message.Append(',');
            message.Append(Vec3ToString(m_HMDRotation));

            // eyePoseReadTimeQuestUnixMs is captured on Quest immediately after
            // GetEyeGazesState. It is the closest observable managed-code read
            // instant in SDK v72, not the physical eye-camera capture instant.
            UDPClockSync.ClockSyncSnapshot sync = UDPClockSync.GetSnapshot();
            bool readTimeValid = gazePoint.eyePoseTimingValid
                && IsPositiveFinite(gazePoint.eyePoseReadTimeQuestUnixMs);
            double readTimePcUnixMs = readTimeValid && sync.IsReady
                ? gazePoint.eyePoseReadTimeQuestUnixMs - sync.ClockDiff
                : double.NaN;
            bool eyePoseTimeValid = gazePoint.eyePoseTimingValid
                && IsPositiveFinite(gazePoint.eyePoseTimeQuestUnixMs);
            double eyePoseTimePcUnixMs = eyePoseTimeValid && sync.IsReady
                ? gazePoint.eyePoseTimeQuestUnixMs - sync.ClockDiff
                : double.NaN;
            bool udpSendTimeValid = gazePoint.timeStamp > 0;
            double udpSendTimePcUnixMs = udpSendTimeValid && sync.IsReady
                ? gazePoint.timeStamp - sync.ClockDiff
                : double.NaN;

            message.Append(',');
            AppendOptionalDouble(message, gazePoint.eyePoseReadTimeQuestUnixMs, readTimeValid, "F3");
            message.Append(',');
            AppendOptionalDouble(message, readTimePcUnixMs, readTimeValid && sync.IsReady, "F3");
            message.Append(',');
            AppendOptionalDouble(message, gazePoint.eyePoseReadTimeOvrSeconds, gazePoint.eyePoseTimingValid, "F9");
            message.Append(',');
            AppendOptionalDouble(message, gazePoint.eyePoseTimeOvrSeconds, gazePoint.eyePoseTimingValid, "F9");
            message.Append(',');
            AppendOptionalDouble(message, gazePoint.eyePoseTimeQuestUnixMs, eyePoseTimeValid, "F3");
            message.Append(',');
            AppendOptionalDouble(message, eyePoseTimePcUnixMs, eyePoseTimeValid && sync.IsReady, "F3");
            message.Append(',');
            AppendOptionalDouble(message, gazePoint.eyePoseTimeOffsetFromReadMs, gazePoint.eyePoseTimingValid, "F3");
            message.Append(',').Append(gazePoint.eyePoseUnityFrame);
            message.Append(',').Append(gazePoint.eyePoseTimingValid ? "true" : "false");
            message.Append(',');
            AppendOptionalDouble(message, gazePoint.timeStamp, udpSendTimeValid, "F3");
            message.Append(',');
            AppendOptionalDouble(message, udpSendTimePcUnixMs, udpSendTimeValid && sync.IsReady, "F3");
            message.Append(',').Append(sync.IsReady ? "true" : "false");
            message.Append(',').Append(sync.State ?? string.Empty);
            message.Append(',');
            AppendOptionalDouble(message, sync.ClockDiff, IsFinite(sync.ClockDiff), "F3");
            message.Append(',');
            AppendOptionalDouble(message, sync.RoundTripTimeMs, sync.RoundTripTimeMs >= 0d, "F3");
            message.Append(',');
            AppendOptionalDouble(message, sync.AgeMs, sync.AgeMs >= 0d, "F1");
            message.Append(',');
            AppendOptionalDouble(message, sync.OffsetUncertaintyMs, sync.OffsetUncertaintyMs >= 0d, "F3");
            message.Append(',').Append(sync.SampleCount);
            
            // 将数据放入队列，由单独线程写入文件
            string lineToWrite = message.ToString();
            lock (m_QueueLock)
            {
                m_DataQueue.Enqueue(lineToWrite);
            }
            m_DataEvent.Set(); // 唤醒写入线程

            //增加计数器
            pointCounter++;
        }

        /// <summary>
        /// Vector3转字符串
        /// </summary>
        private string Vec3ToString(Vector3? pos)
        {
            if (pos == null)
            {
                return "--,--,--";
            }
            else
            {
                return $"{pos.Value.x},{pos.Value.y},{pos.Value.z}";
            }
        }

        private static void AppendOptionalDouble(
            StringBuilder builder,
            double value,
            bool isValid,
            string format)
        {
            if (isValid && IsFinite(value))
            {
                builder.Append(value.ToString(format, CultureInfo.InvariantCulture));
            }
        }

        private static bool IsPositiveFinite(double value)
        {
            return value > 0d && IsFinite(value);
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        #endregion

        #region 头显方位数据

        /// <summary>
        /// 头显位置
        /// </summary>
        private Vector3? m_HMDPos;

        /// <summary>
        /// 头显朝向
        /// </summary>
        private Vector3? m_HMDRotation;

        /// <summary>
        /// 更新头显位置
        /// </summary>
        /// <param name="pos"></param>
        /// <param name="rotation"></param>
        private void UpdateHMD(Vector3 pos, Vector3 rotation)
        {
            if (!m_IsEnabled) return;
            //
            m_HMDPos = pos;
            m_HMDRotation = rotation;
        }

        private void OnUpdateHMDInfo(object sender, GameEventArgs e)
        {
            var args = e as UpdateHMDInfoEventArgs;
            if (args == null)
            {
                return;
            }
            UpdateHMD(args.Position, args.Rotation);
        }

        /// <summary>
        /// 重置头显数据
        /// </summary>
        private void ResetHMD()
        {
            m_HMDPos = null;
            m_HMDRotation = null;
        }

        #endregion

        #region U3D

        private void Awake()
        {
            m_PointDraw = FindObjectOfType<PointDraw>();
        }

        private void OnEnable()
        {
            // 订阅眼动数据保存事件
            GameModule.Event.Subscribe(GazeSavedEventArgs.EventId, OnConfigured);
            // 订阅头显位置更新事件
            GameModule.Event.Subscribe(UpdateHMDInfoEventArgs.EventId, OnUpdateHMDInfo);
        }

        private void OnDisable()
        {
            // 取消订阅眼动数据保存事件
            GameModule.Event.Unsubscribe(GazeSavedEventArgs.EventId, OnConfigured);
            // 取消订阅头显位置更新事件
            GameModule.Event.Unsubscribe(UpdateHMDInfoEventArgs.EventId, OnUpdateHMDInfo);
            // 停止写入线程
            StopSaveThread();
        }

        private void OnDestroy()
        {
            // 停止写入线程
            StopSaveThread();
            // 释放事件资源
            m_DataEvent?.Dispose();
        }

        #endregion

        #region 写入数据

        /// <summary>
        /// 保存文件的路径
        /// </summary>
        private string m_SaveFilePath;

        public static void WriteLastLine(string filePath, string content)
        {
            string headerLine =
                "编号,日期,时间,额中x,y,z,左眼x,y,z,右眼x,y,z,头显位置x,y,z,头显朝向x,y,z," +
                "眼动API读取时刻-Quest本地Unix(ms),眼动API读取时刻-PC时钟域(ms)," +
                "眼动API读取时刻-OVR单调时钟(s),眼动姿态表达时刻-OVR单调时钟(s)," +
                "眼动姿态表达时刻-Quest本地估算(ms),眼动姿态表达时刻-PC时钟域估算(ms)," +
                "眼动姿态表达相对API读取(ms),QuestUnity帧,眼动时间有效," +
                "UDP发送时刻-Quest本地Unix(ms),UDP发送时刻-PC时钟域(ms)," +
                "时钟同步有效,时钟同步状态,时钟偏移VR减PC(ms),同步RTT(ms)," +
                "同步年龄(ms),偏移不确定度上界(ms),同步样本数";

            if (!File.Exists(filePath))
            {
                File.WriteAllText(filePath, headerLine + System.Environment.NewLine);
            }

            File.AppendAllText(filePath, content + System.Environment.NewLine);
        }

        #endregion
    }

}

