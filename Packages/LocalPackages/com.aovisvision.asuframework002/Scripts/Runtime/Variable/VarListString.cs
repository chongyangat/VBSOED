using GameFramework;
using System.Collections.Generic;

namespace UnityGameFramework.Runtime
{
    /// <summary>
    /// System.string 列表变量类。
    /// </summary>
    public sealed class VarListString : Variable<List<string>>
    {
        /// <summary>
        /// 初始化 System.string 列表变量类的新实例。
        /// </summary>
        public VarListString()
        {
        }

        /// <summary>
        /// 从 System.string 列表到 System.string 列表变量类的隐式转换。
        /// </summary>
        /// <param name="value">值。</param>
        public static implicit operator VarListString(List<string> value)
        {
            VarListString varValue = ReferencePool.Acquire<VarListString>();
            varValue.Value = value;
            return varValue;
        }

        /// <summary>
        /// 从 System.string 列表变量类到 System.string 列表的隐式转换。
        /// </summary>
        /// <param name="value">值。</param>
        public static implicit operator List<string>(VarListString value)
        {
            return value.Value;
        }
    }
}
