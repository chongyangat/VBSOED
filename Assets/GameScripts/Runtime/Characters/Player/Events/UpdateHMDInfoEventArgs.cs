using GameFramework;
using GameFramework.Event;
using Mirror;
using UnityEngine;

namespace GameMain
{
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

        /// <summary>
        /// Quest 采样时使用的高精度 Unix 时间戳（毫秒）。
        /// </summary>
        public double QuestTimestampMs
        {
            get;
            private set;
        }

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
            Quaternion trackingSpaceQuaternion = default)
        {
            UpdateHMDInfoEventArgs loadPackageEventArgs = ReferencePool.Acquire<UpdateHMDInfoEventArgs>();
            loadPackageEventArgs.Position = pos;
            loadPackageEventArgs.Rotation = rot;
            loadPackageEventArgs.TrackingSpacePosition = trackingSpacePos;
            loadPackageEventArgs.TrackingSpaceRotation = trackingSpaceRot;
            loadPackageEventArgs.TrackingSpaceQuaternion = trackingSpaceQuaternion;
            loadPackageEventArgs.WorldQuaternion = worldQuaternion;
            loadPackageEventArgs.QuestTimestampMs = questTimestampMs;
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
            QuestTimestampMs = 0d;
            SampleSequence = 0;
            SourceNetId = 0;
            UserData = null;
        }
    }
}
