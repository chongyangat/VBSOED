using GameFramework;
using GameFramework.Event;
using Mirror;
using UnityEngine;

namespace GameMain
{
    /// <summary>
    /// OVRCameraRig 完成 Anchor 更新后采集 Quest HMD 位姿的 Unity 阶段。
    /// </summary>
    public enum QuestPoseSamplePhase : byte
    {
        Unknown = 0,
        Update = 1,
        BeforeRender = 2,
        FixedUpdate = 3
    }

    /// <summary>
    /// 更新头显信息事件。
    /// </summary>
    public sealed class UpdateHMDInfoEventArgs : GameEventArgs
    {
        /// <summary>
        /// 更新头显信息事件编号。
        /// </summary>
        public static readonly int EventId = typeof(UpdateHMDInfoEventArgs).GetHashCode();

        /// <summary>
        /// 初始化更新头显信息事件的新实例。
        /// </summary>
        public UpdateHMDInfoEventArgs()
        {
            Clear();
        }

        /// <summary>
        /// 获取更新头显信息事件编号。
        /// </summary>
        public override int Id
        {
            get
            {
                return EventId;
            }
        }

        /// <summary>
        /// 头显位置。
        /// </summary>
        public Vector3 Position
        {
            get;
            private set;
        }

        /// <summary>
        /// 头显朝向。
        /// </summary>
        public Vector3 Rotation
        {
            get;
            private set;
        }

        /// <summary>
        /// Quest TrackingSpace 下的头显局部位置。
        /// </summary>
        public Vector3 TrackingSpacePosition
        {
            get;
            private set;
        }

        /// <summary>
        /// Quest TrackingSpace 下的头显局部欧拉角。
        /// </summary>
        public Vector3 TrackingSpaceRotation
        {
            get;
            private set;
        }

        /// <summary>
        /// Quest TrackingSpace 下未经欧拉角转换的头显局部四元数。
        /// </summary>
        public Quaternion TrackingSpaceQuaternion
        {
            get;
            private set;
        }

        /// <summary>
        /// Unity 世界空间中未经欧拉角转换的头显四元数。
        /// </summary>
        public Quaternion WorldQuaternion
        {
            get;
            private set;
        }

        /// <summary>OVRPlugin Immediate 返回的 non-predicted HMD 局部位置。</summary>
        public Vector3 RawTrackingSpacePosition { get; private set; }

        /// <summary>OVRPlugin Immediate 返回的 non-predicted HMD 局部四元数。</summary>
        public Quaternion RawTrackingSpaceQuaternion { get; private set; }

        /// <summary>non-predicted HMD 位姿变换到 Unity 世界空间后的位置。</summary>
        public Vector3 RawWorldPosition { get; private set; }

        /// <summary>non-predicted HMD 位姿变换到 Unity 世界空间后的四元数。</summary>
        public Quaternion RawWorldQuaternion { get; private set; }

        /// <summary>
        /// Quest 开始读取该组位姿时的高精度 Unix 时间戳（毫秒）。这是读取时刻，
        /// 不是 raw 传感器采样时刻或预测显示时刻。
        /// </summary>
        public double QuestTimestampMs
        {
            get;
            private set;
        }

        /// <summary>
        /// 调用 OVRPlugin 读取位姿时的 OVR 单调时钟（秒）。这是读取时刻，
        /// 不是传感器采样时刻。
        /// </summary>
        public double PoseReadTimeOvrSeconds { get; private set; }

        /// <summary>
        /// Immediate PoseStatef.Time（OVR 单调时钟秒），即 raw/non-predicted
        /// 位姿状态携带的时间。v72 没有把它进一步定义为传感器曝光时刻。
        /// </summary>
        public double RawPoseSampleTimeOvrSeconds { get; private set; }

        /// <summary>
        /// Step.Render PoseStatef.Time（OVR 单调时钟秒）。Meta XR Core SDK v72
        /// 未公开独立 PredictedDisplayTime API，因此这是 Render 预测目标/显示时刻的最佳代理。
        /// </summary>
        public double PredictedDisplayTimeOvrSeconds { get; private set; }

        /// <summary>PredictedDisplayTime - PoseReadTime，单位毫秒。</summary>
        public float PredictionHorizonMs { get; private set; }

        /// <summary>PoseReadTime - RawPoseSampleTime，单位毫秒。</summary>
        public float RawSampleAgeMs { get; private set; }

        /// <summary>Quest 采集位姿时的 Unity 帧号。</summary>
        public int QuestUnityFrame { get; private set; }

        /// <summary>Quest 采集位姿时所处的 OVRCameraRig 更新阶段。</summary>
        public QuestPoseSamplePhase SamplePhase { get; private set; }

        public bool RawPoseValid { get; private set; }

        public bool RenderPoseTimeValid { get; private set; }

        /// <summary>
        /// Quest 端递增的位姿采样序号。
        /// </summary>
        public uint SampleSequence
        {
            get;
            private set;
        }

        /// <summary>
        /// 产生该位姿的 Mirror 网络对象 ID。
        /// </summary>
        public uint SourceNetId
        {
            get;
            private set;
        }

        /// <summary>
        /// 获取用户自定义数据。
        /// </summary>
        public object UserData
        {
            get;
            private set;
        }

        /// <summary>
        /// 创建更新头显信息事件
        /// </summary>
        /// <param name="pos">头显位置</param>
        /// <param name="rot">头显世界朝向</param>
        /// <param name="trackingSpacePos">头显 TrackingSpace 局部位置</param>
        /// <param name="trackingSpaceRot">头显 TrackingSpace 局部朝向</param>
        /// <param name="questTimestampMs">Quest 采样 Unix 时间戳（毫秒）</param>
        /// <param name="sampleSequence">Quest 位姿采样序号</param>
        /// <param name="sourceNetId">Mirror 网络对象 ID</param>
        /// <param name="worldQuaternion">Unity 世界空间头显原始四元数</param>
        /// <param name="trackingSpaceQuaternion">TrackingSpace 局部头显原始四元数</param>
        /// <returns>创建的更新头显信息事件。</returns>
        public static UpdateHMDInfoEventArgs Create(
            Vector3 pos,
            Vector3 rot,
            Vector3 trackingSpacePos = default,
            Vector3 trackingSpaceRot = default,
            double questTimestampMs = 0d,
            uint sampleSequence = 0,
            uint sourceNetId = 0,
            object userData = null,
            Quaternion worldQuaternion = default,
            Quaternion trackingSpaceQuaternion = default,
            Vector3 rawTrackingSpacePosition = default,
            Quaternion rawTrackingSpaceQuaternion = default,
            Vector3 rawWorldPosition = default,
            Quaternion rawWorldQuaternion = default,
            double poseReadTimeOvrSeconds = 0d,
            double rawPoseSampleTimeOvrSeconds = 0d,
            double predictedDisplayTimeOvrSeconds = 0d,
            float predictionHorizonMs = 0f,
            float rawSampleAgeMs = 0f,
            int questUnityFrame = 0,
            QuestPoseSamplePhase samplePhase = QuestPoseSamplePhase.Unknown,
            bool rawPoseValid = false,
            bool renderPoseTimeValid = false)
        {
            UpdateHMDInfoEventArgs loadPackageEventArgs = ReferencePool.Acquire<UpdateHMDInfoEventArgs>();
            loadPackageEventArgs.Position = pos;
            loadPackageEventArgs.Rotation = rot;
            loadPackageEventArgs.TrackingSpacePosition = trackingSpacePos;
            loadPackageEventArgs.TrackingSpaceRotation = trackingSpaceRot;
            loadPackageEventArgs.TrackingSpaceQuaternion = trackingSpaceQuaternion;
            loadPackageEventArgs.WorldQuaternion = worldQuaternion;
            loadPackageEventArgs.RawTrackingSpacePosition = rawTrackingSpacePosition;
            loadPackageEventArgs.RawTrackingSpaceQuaternion = rawTrackingSpaceQuaternion;
            loadPackageEventArgs.RawWorldPosition = rawWorldPosition;
            loadPackageEventArgs.RawWorldQuaternion = rawWorldQuaternion;
            loadPackageEventArgs.QuestTimestampMs = questTimestampMs;
            loadPackageEventArgs.PoseReadTimeOvrSeconds = poseReadTimeOvrSeconds;
            loadPackageEventArgs.RawPoseSampleTimeOvrSeconds = rawPoseSampleTimeOvrSeconds;
            loadPackageEventArgs.PredictedDisplayTimeOvrSeconds = predictedDisplayTimeOvrSeconds;
            loadPackageEventArgs.PredictionHorizonMs = predictionHorizonMs;
            loadPackageEventArgs.RawSampleAgeMs = rawSampleAgeMs;
            loadPackageEventArgs.QuestUnityFrame = questUnityFrame;
            loadPackageEventArgs.SamplePhase = samplePhase;
            loadPackageEventArgs.RawPoseValid = rawPoseValid;
            loadPackageEventArgs.RenderPoseTimeValid = renderPoseTimeValid;
            loadPackageEventArgs.SampleSequence = sampleSequence;
            loadPackageEventArgs.SourceNetId = sourceNetId;
            loadPackageEventArgs.UserData = userData;
            return loadPackageEventArgs;
        }

        /// <summary>
        /// 清理更新头显信息事件。
        /// </summary>
        public override void Clear()
        {
            Position = default;
            Rotation = default;
            TrackingSpacePosition = default;
            TrackingSpaceRotation = default;
            TrackingSpaceQuaternion = default;
            WorldQuaternion = default;
            RawTrackingSpacePosition = default;
            RawTrackingSpaceQuaternion = default;
            RawWorldPosition = default;
            RawWorldQuaternion = default;
            QuestTimestampMs = 0d;
            PoseReadTimeOvrSeconds = 0d;
            RawPoseSampleTimeOvrSeconds = 0d;
            PredictedDisplayTimeOvrSeconds = 0d;
            PredictionHorizonMs = 0f;
            RawSampleAgeMs = 0f;
            QuestUnityFrame = 0;
            SamplePhase = QuestPoseSamplePhase.Unknown;
            RawPoseValid = false;
            RenderPoseTimeValid = false;
            SampleSequence = 0;
            SourceNetId = 0;
            UserData = null;
        }
    }
}
