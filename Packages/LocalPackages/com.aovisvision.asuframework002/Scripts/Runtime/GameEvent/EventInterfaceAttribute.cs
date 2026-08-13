using System;

namespace UnityGameFramework.Runtime
{
    /// <summary>
    /// 事件分组枚举。
    /// </summary>
    public enum EEventGroup
    {
        /// <summary>
        /// UI相关的交互。
        /// </summary>
        GroupUI,   

        /// <summary>
        /// 逻辑层内部相关的交互。
        /// </summary>
        GroupLogic,
    }

    /// <summary>
    /// 事件自定义ID特性。
    /// </summary>
    [AttributeUsage(AttributeTargets.Method)]
    public class EventCustomIDAttribute : Attribute
    {

    }

    /// <summary>
    /// 事件自定义处理特性。
    /// </summary>
    [AttributeUsage(AttributeTargets.Method)]
    public class EventCustomHandleAttribute : Attribute
    {
        
    }

    /// <summary>
    /// 事件接口特性。
    /// </summary>
    [AttributeUsage(AttributeTargets.Interface)]
    public class EventInterfaceAttribute : Attribute
    {
        public EEventGroup EventGroup { get; }

        public EventInterfaceAttribute(EEventGroup group)
        {
            EventGroup = group;
        }
    }
}