// ===================================================
// Copyright ©. All rights reserved.
// Author：AA
// CreateTime：2025/1/18 23:11:05
// Version: v1.0
// Description：对象工具集
// ===================================================

namespace GameFramework
{
    /// <summary>
    /// 对象获取类型
    /// </summary>
    public enum EObjPickType
    {
        /// <summary>
        /// 不获取
        /// </summary>
        None,

        /// <summary>
        /// 直接引用
        /// </summary>
        Ref,

        /// <summary>
        /// 通过Tag获取
        /// </summary>
        Tag,

        /// <summary>
        /// 通过路径获取
        /// </summary>
        Path,
    }
}