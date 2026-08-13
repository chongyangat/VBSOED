// ===================================================
// Copyright ©. All rights reserved.
// Author：AA
// CreateTime：2025/1/18 23:12:31
// Version: v1.0
// Description：UI组根节点
// ===================================================

using UnityEngine;
using UnityGameFramework.Runtime;

namespace GameFramework.UI
{
    internal sealed partial class UIManager : GameFrameworkModule, IUIManager
    {
        private sealed partial class UIGroup : IUIGroup
        {
            /// <summary>
            /// UI组根节点
            /// </summary>
            private sealed class Root 
            {
                /// <summary>
                /// UI组根节点对象获取类型
                /// </summary>
                private EObjPickType m_PickType = EObjPickType.None;

                /// <summary>
                /// UI组根节点对象获取类型
                /// </summary>
                public EObjPickType PickType { get { return m_PickType; } }

                /// <summary>
                /// UI组根节点对象
                /// </summary>
                private RectTransform m_RootObj;

                /// <summary>
                /// UI组根节点对象
                /// </summary>
                public RectTransform RootObj { get { return m_RootObj; } }

                /// <summary>
                /// UI组根节点对象查找标记
                /// </summary>
                private string m_FoundMark;

                /// <summary>
                /// UI组根节点
                /// </summary>
                /// <param name="pickType">UI组根节点对象获取类型</param>
                /// <param name="root">UI组根节点对象</param>
                /// <param name="foundMark">UI组根节点对象查找标记</param>
                public Root(EObjPickType pickType, RectTransform root, string foundMark)
                {
                    m_PickType = pickType;
                    m_RootObj = root;
                    m_FoundMark = foundMark;
                }

                /// <summary>
                /// 根据对象获取类型获取UI组根节点
                /// </summary>
                public RectTransform GetRoot()
                {
                    // 根据获取类型获取根节点
                    switch (m_PickType)
                    {
                        case EObjPickType.Ref:
                            return m_RootObj;
                        case EObjPickType.Tag:
                            if (m_RootObj == null)
                            {
                                if (string.IsNullOrEmpty(m_FoundMark))
                                {
                                    Log.Error("UI group root tag is invalid.");
                                    return null;
                                }
                                var root = GameObject.FindGameObjectWithTag(m_FoundMark);
                                if (root == null)
                                {
                                    // 警告输出未找到
                                    Log.Warning("Could not find the UI group root with tag '{0}'.", m_FoundMark);
                                    return null;
                                }
                                m_RootObj = root.GetComponent<RectTransform>();
                            }
                            return m_RootObj;
                        case EObjPickType.Path:
                            if (m_RootObj == null)
                            {
                                if (string.IsNullOrEmpty(m_FoundMark))
                                {
                                    Log.Error("UI group root path is invalid.");
                                    return null;
                                }
                                var root = GameObject.Find(m_FoundMark);
                                if (root == null)
                                {
                                    Log.Warning("Could not find the UI group root with path '{0}'.", m_FoundMark);
                                    return null;
                                }
                                m_RootObj = root.GetComponent<RectTransform>();
                            }
                            return m_RootObj;
                    }
                    return m_RootObj;
                }
            }
        }
    }
}
