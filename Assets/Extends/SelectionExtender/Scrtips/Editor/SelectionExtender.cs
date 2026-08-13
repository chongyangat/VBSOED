// ===================================================
// Copyright ©. All rights reserved.
// Author：AA
// CreateTime：2025/6/25 22:05:13
// Version: v1.1
// Description：选择增强工具
// ===================================================

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Custom_.Editor_.SelectionExtender_.Editor_
{
    /// <summary>
    /// 选择增强工具
    /// </summary>
    public static class SelectionExtender
    {

        /// <summary>
        /// 选择所选对象的所有子对象
        /// </summary>
        [MenuItem("Tools/Editor/Selection/SelectAllChildren %#a")]
        public static void SelectAllChildren()
        {
            SelectAllChildren(null);
        }

        /// <summary>
        /// 选择所选对象的所有子渲染对象
        /// </summary>
        [MenuItem("Tools/Editor/Selection/SelectAllRenderChildren")]
        public static void SelectAllRenderChildren()
        {
            // 必须包含渲染器，且是场景可见的
            SelectAllChildren((child) => child.GetComponent<Renderer>() != null && child.gameObject.activeInHierarchy);
        }

        #region 工具

        private static void SelectAllChildren(Func<Transform, bool> onFilter)
        {
            // 如果没有选择对象，则输出日志
            var count = Selection.gameObjects.Length;
            if (count == 0)
            {
                Debug.Log("没有选择对象");
                return;
            }
            // 创建一个对象列表
            var objsList = new List<GameObject>();
            // 一个个寻找子对象中的子对象
            for (int index = 0; index < count; index++)
            {
                var select = Selection.gameObjects[index];
                // 获取子对象
                for (int i = 0; i < select.transform.childCount; i++)
                {
                    var child = select.transform.GetChild(i);
                    // 添加到对象列表
                    if (onFilter == null || onFilter(child))
                    {
                        objsList.Add(child.gameObject);
                    }
                }
            }
            // 多选
            if (objsList.Count > 0)
            {
                Selection.objects = objsList.ToArray();
            }
            else
            {
                Debug.Log("所有所选对象下均没有子对象");
            }
        }

        #endregion

    }
}