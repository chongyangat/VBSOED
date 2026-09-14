using System;
using System.IO;
using System.Text;
using GameLogic;
using Mirror;
using UnityEngine;

namespace GameMain
{
    /// <summary>PC task lifecycle. Recording and validation may share a directory,
    /// but each task owns its files and neither resets or stops the other clock.</summary>
    public sealed class EyeTrackingValidationManager : MonoBehaviour
    {
        public static EyeTrackingValidationManager Instance { get; private set; }
        public bool IsRunning { get; private set; }
        public EyeTrackingValidationStatus Status { get; private set; }
        public EyeTrackingValidationSample LatestSample { get; private set; }
        public bool HasSample { get; private set; }
        public ulong ReceivedSampleCount { get; private set; }
        public string OutputPath { get; private set; } = "";
        public string RecordingDirectory { get; private set; } = "";
        public string DisplayMessage { get; private set; } = "先完成Quest系统眼动校准，再开始13点评估。";
        public EyeTrackingValidationReport Report { get; private set; }
        private EyeTrackingValidationWriter m_Writer;
        private NetworkConnectionToClient m_Connection;
        private double m_Started, m_LastContact, m_LastElapsed;
        private bool m_Acknowledged;
        private ulong m_Sequence;
        private int m_Seed;
        private int[] m_Order;
        private string m_Folder;

        [Serializable] private sealed class SessionMetadata
        {
            public int SchemaVersion = 2;
            public int ProtocolVersion = EyeTrackingValidationProtocol.Version;
            public string Task = "EyeTrackingValidation13";
            public uint Session;
            public int Seed, Repetitions, TargetCount;
            public float DistanceMeters, TargetDiameterDegrees;
            public string LayoutId = EyeTrackingValidationProtocol.LayoutId;
            public string TargetShapeId = EyeTrackingValidationProtocol.TargetShapeId;
            public string MetricMethodId = EyeTrackingValidationMetrics.MethodId;
            public float TargetStrokeDegrees = EyeTrackingValidationProtocol.TargetStrokeDegrees;
            public float TargetRingDiameterDegrees = EyeTrackingValidationProtocol.TargetRingDiameterDegrees;
            public float TargetRingStrokeDegrees = EyeTrackingValidationProtocol.TargetRingStrokeDegrees;
            public float TargetCenterDiameterDegrees = EyeTrackingValidationProtocol.TargetCenterDiameterDegrees;
            public float TargetCenterGapDiameterDegrees = EyeTrackingValidationProtocol.TargetCenterGapDiameterDegrees;
            public float TargetDiameterMeters, TargetStrokeMeters, TargetRingDiameterMeters,
                TargetRingStrokeMeters, TargetCenterDiameterMeters, TargetCenterGapDiameterMeters;
            public float[] TargetRgba = { 1f, 1f, 1f, 1f };
            public float[] BackgroundRgba = { 0f, 0f, 0f, 1f };
            public string Contrast = "Unlit opaque white features against black camera clear; digital RGB endpoints only, not measured luminance/physical contrast. No HDR, bloom or tone mapping during the task.";
            public string TargetPlane = "Each target is planar and tangent-facing the initial HMD reference on a fixed-radius world sphere; there is no shared flat screen. Exact target centre/rotation are recorded per sample. Diameter metres = 2 * distance * tan(diameter degrees / 2).";
            public string FixationInstruction = "Fixate the small central dot, not the large cross arms or ring. Target extent never defines an accuracy acceptance region.";
            public string RenderingPolicy = "During this task request full allocated XR viewport, disable dynamic resolution and fixed/dynamic/eye-tracked foveation; restore prior state on exit. No physical display luminance or optical sharpness guarantee.";
            public double PreparationSeconds, SettlingSeconds, MeasurementSeconds;
            public int[] TrialOrder;
            public Vector2[] TargetYawElevationDegrees;
            public string Layout = "Project-defined outer 3x3 {-15,0,15} deg plus inner (+/-5,+/-5) deg; not verified author source coordinates.";
            public string CoordinateConvention = "Unity world-locked sphere established from initial HMD; per-eye SDK world rays; 1 Unity unit = 1 metre.";
            public string Sampling = "Application SDK snapshots; Step.Render pose-expression time is not eye-camera exposure time. SDK output may already be smoothed.";
            public string Calibration = "Operator instructed to complete Quest system calibration; its actual completion is not programmatically verified.";
            public string MissingMetrics = "HasMetrics/HasBias/HasPrecision/HasRms/HasSphericalSpread independently mark availability; unavailable CSV metrics remain empty, not zero. QualitySufficient describes data sufficiency, not guaranteed metric definability or hardware accuracy.";
            public string CreatedUtc, PcApplicationVersion, PcUnityVersion;
            public string DeviceModel, OperatingSystem, ApplicationVersion, RuntimeVersion;
            public string FinalStage, Reason;
            public ulong ReceivedSampleCount;
            public long WrittenSampleCount, DroppedCount;
            public bool FilesComplete;
        }
        public static EyeTrackingValidationManager EnsureInstance()
        {
            if (Instance == null)
            {
                var host = new GameObject("[PC] 13 Point Eye Assessment");
                DontDestroyOnLoad(host); host.AddComponent<EyeTrackingValidationManager>();
            }
            return Instance;
        }
        private void Awake()
        { if (Instance != null && Instance != this) { Destroy(gameObject); return; } Instance = this; }
        public bool Begin(string recordingDirectory)
        {
#if MANAGER_SERVER
            if (IsRunning) return false;
            if (QuestSystemEyeCalibrationGate.IsBusy)
                return Refuse("请先完成 Quest 系统眼动校准并返回实验，再开始13点评估。");
            if (EyeMotionCalibrationManager.Instance != null && EyeMotionCalibrationManager.Instance.IsRunning)
                return Refuse("请先完成或取消81秒头动任务。");
            if (!EyeMotionCalibrationManager.TryGetReadyQuest(out var quest, out string reason)) return Refuse(reason);
            if (string.IsNullOrWhiteSpace(recordingDirectory)) return Refuse("请先选择记录目录。");
            try
            {
                RecordingDirectory = Path.GetFullPath(recordingDirectory);
                uint session = unchecked((uint)DateTime.UtcNow.Ticks ^ (uint)Environment.TickCount);
                if (session == 0) session = 1;
                m_Seed = unchecked((int)session);
                m_Order = EyeTrackingValidationProtocol.BuildTrialOrder(m_Seed, EyeTrackingValidationProtocol.DefaultRepetitions);
                m_Folder = Path.Combine(RecordingDirectory, "EyeTrackingValidation_" +
                    DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + "_" + Guid.NewGuid().ToString("N").Substring(0,8));
                Directory.CreateDirectory(m_Folder);
                OutputPath = Path.Combine(m_Folder, EyeTrackingValidationProtocol.FileName);
                ReceivedSampleCount = m_Sequence = 0; m_LastElapsed = 0;
                HasSample = false; Report = null; m_Acknowledged = false;
                Status = new EyeTrackingValidationStatus { Version = EyeTrackingValidationProtocol.Version,
                    Session = session, Stage = EyeTrackingValidationStage.Idle, TrialIndex = -1, TargetIndex = -1,
                    Repetition = -1, Reason = "等待Quest确认；请确认已完成系统眼动校准。" };
                WriteNew(Path.Combine(m_Folder, "session.json"), JsonUtility.ToJson(Metadata(false,0,0), true));
                m_Writer = new EyeTrackingValidationWriter(m_Folder, session, m_Order.Length);
                m_Connection = quest; m_Started = m_LastContact = Time.realtimeSinceStartupAsDouble;
                NetworkServer.ReplaceHandler<EyeTrackingValidationStatus>(OnStatus);
                NetworkServer.ReplaceHandler<EyeTrackingValidationBatch>(OnBatch);
                IsRunning = true; DisplayMessage = Status.Reason;
                m_Writer.EnqueueEvent("StartRequested", DisplayMessage, UDPClockSync.GetLocalUnixTimeMsD(),0);
                quest.Send(new EyeTrackingValidationControl { Version = EyeTrackingValidationProtocol.Version,
                    Session = session, Start = true, Seed = m_Seed,
                    Repetitions = EyeTrackingValidationProtocol.DefaultRepetitions,
                    DistanceMeters = EyeTrackingValidationProtocol.DefaultDistanceMeters });
                return true;
            }
            catch (Exception e) { Finish(EyeTrackingValidationStage.Failed, "无法开始评估：" + e.Message, true); return false; }
#else
            return Refuse("请通过PC采集端启动13点评估。");
#endif
        }
        private bool Refuse(string reason) { DisplayMessage = reason; return false; }
        private void Update()
        {
#if MANAGER_SERVER
            if (!IsRunning) return;
            double now = Time.realtimeSinceStartupAsDouble;
            if (!NetworkServer.active || m_Connection == null || !m_Connection.isReady ||
                !NetworkServer.connections.TryGetValue(m_Connection.connectionId,out var active) || !ReferenceEquals(active,m_Connection))
                Finish(EyeTrackingValidationStage.Failed,"Quest连接或场景已改变，保留部分数据。",false);
            else if (m_Writer != null && (m_Writer.Error != null || m_Writer.DroppedCount > 0))
                Finish(EyeTrackingValidationStage.Failed,"写盘失败或队列溢出：" + m_Writer.Error,true);
            else if (now - m_LastContact > 8)
                Finish(EyeTrackingValidationStage.Failed,m_Acknowledged ? "Quest状态超时。" : "Quest未确认13点任务，请更新Quest APK。",true);
            else if (now - m_Started > EyeTrackingValidationProtocol.TotalSeconds(EyeTrackingValidationProtocol.DefaultRepetitions)+20)
                Finish(EyeTrackingValidationStage.Failed,"13点任务超时。",true);
#endif
        }
        private void OnStatus(NetworkConnectionToClient connection, EyeTrackingValidationStatus status)
        {
            if (!IsRunning || !ReferenceEquals(connection,m_Connection) || status.Session != Status.Session) return;
            if (status.Version != EyeTrackingValidationProtocol.Version)
            {
                Finish(EyeTrackingValidationStage.Failed,
                    "PC与Quest的13点评估协议不同，请更新Quest APK及PC代码后重试；未接受旧目标条件。", true);
                return;
            }
            if (!Enum.IsDefined(typeof(EyeTrackingValidationStage),status.Stage)) return;
            m_Acknowledged = true; m_LastContact = Time.realtimeSinceStartupAsDouble; Status = status;
            m_Writer.EnqueueEvent("QuestStatus", JsonUtility.ToJson(status), UDPClockSync.GetLocalUnixTimeMsD(),m_Sequence);
            DisplayMessage = status.Reason;
            if (status.Stage == EyeTrackingValidationStage.Completed)
            {
                bool complete = ReceivedSampleCount > 0 && status.SampleCount == ReceivedSampleCount;
                Finish(complete ? status.Stage : EyeTrackingValidationStage.Failed,
                    complete ? "13点采集完成。" : "Quest与PC样本数不一致，数据不完整。",false);
            }
            else if (status.Stage == EyeTrackingValidationStage.Cancelled || status.Stage == EyeTrackingValidationStage.Failed)
                Finish(status.Stage,status.Reason,false);
        }
        private void OnBatch(NetworkConnectionToClient connection, EyeTrackingValidationBatch batch)
        {
            if (!IsRunning || !ReferenceEquals(connection,m_Connection) || batch.Session != Status.Session ||
                batch.Version != EyeTrackingValidationProtocol.Version || batch.Count < 1 || batch.Count > 2) return;
            double received = UDPClockSync.GetLocalUnixTimeMsD();
            AcceptSample(batch.Sample0,received); if (batch.Count==2) AcceptSample(batch.Sample1,received);
        }
        private void AcceptSample(EyeTrackingValidationSample sample, double received)
        {
            if (!IsRunning) return;
            bool measuring = sample.Stage == EyeTrackingValidationStage.Settling || sample.Stage == EyeTrackingValidationStage.Measuring;
            bool valid = sample.Session == Status.Session && sample.Capture.Session == sample.Session &&
                sample.Sequence == m_Sequence+1 && sample.Capture.Sequence == sample.Sequence &&
                !double.IsNaN(sample.Elapsed) && !double.IsInfinity(sample.Elapsed) && sample.Elapsed >= m_LastElapsed &&
                EyeGeometryCodec.Finite(sample.TrialElapsed) && sample.TrialElapsed >= 0 &&
                EyeGeometryCodec.Finite(sample.TargetOnsetOvrSeconds) && sample.TargetOnsetOvrSeconds >= 0 &&
                (sample.Stage == EyeTrackingValidationStage.Preparing || measuring);
            if (measuring) valid &= sample.TrialIndex >= 0 && sample.TrialIndex < m_Order.Length &&
                sample.Repetition == sample.TrialIndex / EyeTrackingValidationProtocol.TargetCount &&
                sample.TargetIndex == m_Order[sample.TrialIndex] && sample.TargetUnityFrame >= 0;
            else valid &= sample.TrialIndex == -1 && sample.TargetIndex == -1 && sample.Repetition == -1;
            if (!valid) { Finish(EyeTrackingValidationStage.Failed,"样本序列、目标身份或阶段异常；未补点。",true); return; }
            if (!m_Writer.Enqueue(sample,m_Connection.connectionId,received))
            { Finish(EyeTrackingValidationStage.Failed,"样本无法写入队列。",true); return; }
            m_Sequence = sample.Sequence; m_LastElapsed = sample.Elapsed; ReceivedSampleCount++;
            LatestSample = sample; HasSample = true; m_LastContact = Time.realtimeSinceStartupAsDouble;
        }
        public void AnnotateFormalRecording(string eventName, string recordingDirectory)
        {
            if (!IsRunning || m_Writer == null || string.IsNullOrEmpty(recordingDirectory)) return;
            if (eventName != "RecordAlreadyActive" && eventName != "RecordStarted" && eventName != "RecordStopped") return;
            try
            {
                string a = Path.GetFullPath(recordingDirectory).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
                string b = RecordingDirectory.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
                if (!string.Equals(a,b,Path.DirectorySeparatorChar=='\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return;
                m_Writer.EnqueueEvent(eventName,"PC observation; not a sensor/frame onset",UDPClockSync.GetLocalUnixTimeMsD(),m_Sequence);
            }
            catch (Exception e) { Debug.LogWarning("Validation Record annotation failed: " + e.Message); }
        }
        public void Cancel() { if (IsRunning) Finish(EyeTrackingValidationStage.Cancelled,"操作者取消13点评估，部分数据保留。",true); }
        private void Finish(EyeTrackingValidationStage stage, string reason, bool notifyQuest)
        {
            if (!IsRunning && m_Writer == null) { DisplayMessage = reason; return; }
            IsRunning = false;
            if (notifyQuest && m_Connection != null && NetworkServer.active)
                try { m_Connection.Send(new EyeTrackingValidationControl { Version=EyeTrackingValidationProtocol.Version,Session=Status.Session,Start=false }); }
                catch (Exception e) { reason += " Stop: " + e.Message; }
            var status=Status; status.Stage=stage; status.Reason=reason; Status=status;
            bool complete = false; long written = 0, dropped = 0;
            try
            {
                if (m_Writer != null)
                {
                    m_Writer.EnqueueEvent("Stop",reason,UDPClockSync.GetLocalUnixTimeMsD(),m_Sequence);
                    bool closed=m_Writer.Stop(reason,stage==EyeTrackingValidationStage.Completed);
                    written=m_Writer.WrittenSampleCount; dropped=m_Writer.DroppedCount;
                    complete=closed && written==(long)ReceivedSampleCount && dropped==0;
                    if (!complete) { status.Stage=EyeTrackingValidationStage.Failed; status.Reason += " 文件不完整："+m_Writer.Error; }
                    if (closed) Report=m_Writer.Report;
                    m_Writer=null; // A timed-out worker retains its own file ownership.
                }
                Status=status;
                if (Report != null)
                {
                    WriteNew(Path.Combine(m_Folder,"results.json"),JsonUtility.ToJson(Report,true));
                    WriteNew(Path.Combine(m_Folder,"metrics.csv"),EyeTrackingValidationMetrics.ToCsv(Report));
                }
                WriteNew(Path.Combine(m_Folder,"completion.json"),JsonUtility.ToJson(Metadata(complete,written,dropped),true));
                DisplayMessage=Status.Reason + (Report == null ? "" : "\n"+EyeTrackingValidationMetrics.Summary(Report));
            }
            catch (Exception e)
            { status.Stage=EyeTrackingValidationStage.Failed; status.Reason += " 结果保存失败："+e.Message; Status=status; DisplayMessage=status.Reason; }
            finally { m_Connection=null; }
            Debug.Log("[EyeTrackingValidation] "+DisplayMessage+"\n"+OutputPath);
        }
        private SessionMetadata Metadata(bool complete,long written,long dropped)
        {
            var angles=new Vector2[EyeTrackingValidationProtocol.TargetCount];
            for(int i=0;i<angles.Length;i++) angles[i]=EyeTrackingValidationProtocol.TargetAnglesDegrees(i);
            return new SessionMetadata { Session=Status.Session,Seed=m_Seed,Repetitions=EyeTrackingValidationProtocol.DefaultRepetitions,
                TargetCount=EyeTrackingValidationProtocol.TargetCount,DistanceMeters=EyeTrackingValidationProtocol.DefaultDistanceMeters,
                TargetDiameterDegrees=EyeTrackingValidationProtocol.TargetDiameterDegrees,PreparationSeconds=EyeTrackingValidationProtocol.PreparationSeconds,
                TargetDiameterMeters=EyeTrackingValidationProtocol.AngularSizeMeters(EyeTrackingValidationProtocol.TargetDiameterDegrees,EyeTrackingValidationProtocol.DefaultDistanceMeters),
                TargetStrokeMeters=EyeTrackingValidationProtocol.AngularSizeMeters(EyeTrackingValidationProtocol.TargetStrokeDegrees,EyeTrackingValidationProtocol.DefaultDistanceMeters),
                TargetRingDiameterMeters=EyeTrackingValidationProtocol.AngularSizeMeters(EyeTrackingValidationProtocol.TargetRingDiameterDegrees,EyeTrackingValidationProtocol.DefaultDistanceMeters),
                TargetRingStrokeMeters=EyeTrackingValidationProtocol.AngularSizeMeters(EyeTrackingValidationProtocol.TargetRingStrokeDegrees,EyeTrackingValidationProtocol.DefaultDistanceMeters),
                TargetCenterDiameterMeters=EyeTrackingValidationProtocol.AngularSizeMeters(EyeTrackingValidationProtocol.TargetCenterDiameterDegrees,EyeTrackingValidationProtocol.DefaultDistanceMeters),
                TargetCenterGapDiameterMeters=EyeTrackingValidationProtocol.AngularSizeMeters(EyeTrackingValidationProtocol.TargetCenterGapDiameterDegrees,EyeTrackingValidationProtocol.DefaultDistanceMeters),
                SettlingSeconds=EyeTrackingValidationProtocol.SettlingSeconds,MeasurementSeconds=EyeTrackingValidationProtocol.MeasurementSeconds,
                TrialOrder=m_Order,TargetYawElevationDegrees=angles,CreatedUtc=DateTime.UtcNow.ToString("O"),
                PcApplicationVersion=Application.version,PcUnityVersion=Application.unityVersion,
                DeviceModel=Status.DeviceModel,OperatingSystem=Status.OperatingSystem,ApplicationVersion=Status.ApplicationVersion,RuntimeVersion=Status.RuntimeVersion,
                FinalStage=Status.Stage.ToString(),Reason=Status.Reason,ReceivedSampleCount=ReceivedSampleCount,
                WrittenSampleCount=written,DroppedCount=dropped,FilesComplete=complete };
        }
        private static void WriteNew(string path,string text)
        { using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read)) using(var writer=new StreamWriter(stream,new UTF8Encoding(false))) writer.Write(text); }
        private void OnDisable() { if(IsRunning) Cancel(); }
        private void OnApplicationQuit() { if(IsRunning) Cancel(); }
        private void OnDestroy() { if(Instance==this) Instance=null; }
    }
}
