// ===================================================
// Copyright ©. All rights reserved.
// Author：AA
// CreateTime：2024/10/15 19:38:51
// Version: v1.0
// Description：调试宏处理
// ===================================================

using UnityEditor;

namespace UnityGameFramework.Editor
{
    /// <summary>
    /// 调试宏处理
    /// </summary>
    public class DebuggerDefineSymbols
    {
        private const string ENABLE_UGUI_DEBUGGER = "ENABLE_UGUI_DEBUGGER";
        
        /// <summary>
        /// 禁用UGUI调试界面显示宏定义。
        /// </summary>
        [MenuItem("Game Framework/Debugger/Disable UGUI Debugger", false)]
        public static void DisableUGUIDebugger()
        {
            ScriptingDefineSymbols.RemoveScriptingDefineSymbol(ENABLE_UGUI_DEBUGGER);
        }

        /// <summary>
        /// 开启UGUI调试界面显示宏定义。
        /// </summary>
        [MenuItem("Game Framework/Debugger/Enable UGUI Debugger", false)]
        public static void EnableUGUIDebugger()
        {
            DisableUGUIDebugger();
            ScriptingDefineSymbols.AddScriptingDefineSymbol(ENABLE_UGUI_DEBUGGER);
        }

        //[MenuItem("Game Framework/Debugger/Enable UGUI Debugger", true)]
        //public static bool ValidEnableUGUIDebugger()
        //{
        //    return ScriptingDefineSymbols.HasScriptingDefineSymbol(, ENABLE_UGUI_DEBUGGER);
        //}
    }
}