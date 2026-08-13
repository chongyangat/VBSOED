using GameFramework;
using System;
using UnityEngine;

namespace UnityGameFramework.Runtime
{
    public sealed partial class UIComponent : GameFrameworkComponent
    {
        [Serializable]
        private sealed class UIGroup
        {
            [SerializeField]
            private string m_Name = null;

            [Tooltip("独立的UI组根节点")]
            [SerializeField]
            private UIGroupRoot m_Root;

            /// <summary>
            /// 独立的UI组根节点
            /// </summary>
            public UIGroupRoot Root => m_Root;

            [Tooltip("UI组层名称，留空表示使用“UI”层")]
            [SerializeField]
            private string m_LayerName = "";

            /// <summary>

            /// <summary>
            /// 独立的UI组层
            /// </summary>
            //public int Layer => LayerMask.NameToLayer("UI");
            public string LayerName => m_LayerName;

            [SerializeField]
            private int m_Depth = 0;

            public string Name
            {
                get
                {
                    return m_Name;
                }
            }

            public int Depth
            {
                get
                {
                    return m_Depth;
                }
            }
        }

        /// <summary>
        /// UI组根节点
        /// </summary>
        [Serializable]
        private sealed class UIGroupRoot
        {
            [Tooltip("UI组根节点对象获取类型")]
            [SerializeField]
            private EObjPickType m_PickType = EObjPickType.None;

            [Tooltip("UI组根节点对象")]
            [SerializeField]
            private RectTransform m_Root;

            [Tooltip("UI组根节点对象Tag")]
            [SerializeField]
            private string m_RootTag;

            [Tooltip("UI组根节点对象路径")]
            [SerializeField]
            private string m_RootPath;

            /// <summary>
            /// UI组根节点对象获取类型
            /// </summary>
            public EObjPickType PickType => m_PickType;

            /// <summary>
            /// UI组根节点对象
            /// </summary>
            public RectTransform Root => m_Root;

            /// <summary>
            /// UI组根节点对象Tag
            /// </summary>
            public string RootTag => m_RootTag;

            /// <summary>
            /// UI组根节点对象路径
            /// </summary>
            public string RootPath => m_RootPath;
        }
    }
}
