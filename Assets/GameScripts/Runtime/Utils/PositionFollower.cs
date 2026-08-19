using UnityEngine;

namespace GameMain
{
    /// <summary>
    /// 跟随目标物体
    /// </summary>
    public class PositionFollower : MonoBehaviour
    {
        [Header("跟随设置")]
        [Tooltip("要跟随的目标物体")]
        public Transform target; // 要跟随的目标物体

        [Tooltip("位置偏移量")]
        public Vector3 positionOffset = Vector3.zero; // 位置偏移量

        [Tooltip("跟随平滑度 (0=即时跟随, 1=完全不跟随)")]
        [Range(0f, 1f)] public float smoothFactor = 0.1f; // 跟随平滑度

        [Header("高级设置")]
        [Tooltip("使用固定Y轴高度")]
        public bool useFixedHeight = false; // 是否使用固定高度

        [Tooltip("固定高度值")]
        public float fixedHeight = 1.5f; // 固定高度值

        [Tooltip("启用高度平滑过渡")]
        public bool smoothHeightTransition = true; // 高度平滑过渡

        [Tooltip("是否应用初始偏移量")]
        public bool applyInitialOffset = true; // 是否应用初始偏移量

        private Vector3 _initialOffset; // 初始偏移量
        private Vector3 _targetPosition; // 目标位置
        private bool _isInitialized = false; // 是否已初始化

        void Start()
        {
            if (!_isInitialized)
            {
                Initialize();
            }
        }

        void LateUpdate()
        {
            if (target == null) return;

            if (!_isInitialized)
            {
                Initialize();
                if (!_isInitialized)
                {
                    return;
                }
            }

            // 计算目标位置（忽略目标旋转）
            _targetPosition = target.position + _initialOffset;

            // 应用位置偏移
            _targetPosition += positionOffset;

            // 处理固定高度
            if (useFixedHeight)
            {
                float targetY = fixedHeight;

                if (smoothHeightTransition)
                {
                    // 平滑过渡到固定高度
                    targetY = Mathf.Lerp(transform.position.y, fixedHeight, smoothFactor * 2);
                }

                _targetPosition.y = targetY;
            }

            // 应用平滑移动
            if (smoothFactor > 0)
            {
                transform.position = Vector3.Lerp(
                    transform.position,
                    _targetPosition,
                    Mathf.Clamp01(1f - smoothFactor)
                );
            }
            else
            {
                transform.position = _targetPosition;
            }
        }

        // 初始化跟随器
        public void Initialize()
        {
            if (target == null)
            {
                Debug.LogWarning("PositionFollower: 没有设置目标物体!");
                return;
            }

            // 计算初始偏移量（基于当前位置和目标位置）
            if (applyInitialOffset)
            {
                _initialOffset = transform.position - target.position;
            }

            // 如果使用固定高度，调整初始偏移的Y值
            if (useFixedHeight)
            {
                _initialOffset.y = 0;
            }

            _isInitialized = true;
        }

        // 设置新的跟随目标
        public void SetTarget(Transform newTarget)
        {
            target = newTarget;
            _isInitialized = false;
            Initialize();
        }

        /// <summary>
        /// 立即把跟随点对齐到指定世界坐标，并重新计算与目标的偏移。
        /// 后续仍会继续跟随目标的位移。
        /// </summary>
        public void SnapTo(Vector3 worldPosition)
        {
            transform.position = worldPosition;

            if (target == null)
            {
                _isInitialized = false;
                Debug.LogWarning("PositionFollower: 对齐后无法继续跟随，因为没有设置目标物体!");
                return;
            }

            _initialOffset = worldPosition - target.position - positionOffset;
            _isInitialized = true;
        }

        // 重置偏移量到当前位置
        public void ResetOffset()
        {
            if (target != null)
            {
                _initialOffset = transform.position - target.position;
                _isInitialized = true;
            }
        }
    }
}
