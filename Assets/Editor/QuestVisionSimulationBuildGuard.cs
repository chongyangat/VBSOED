#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.XR.OpenXR;

namespace Codex.Editor
{
    /// <summary>
    /// The current Quest visual-simulation pass supports separate 2D eye targets.
    /// Keep that player contract explicit without changing the operator's saved XR settings.
    /// </summary>
    internal sealed class QuestVisionSimulationBuildGuard : IPreprocessBuildWithReport, IProcessSceneWithReport
    {
        private static int s_ScopeDepth;
        public int callbackOrder => int.MaxValue - 32;

        public static IDisposable BeginBuildScope()
        {
            return EditorUserBuildSettings.activeBuildTarget == BuildTarget.Android ? new Scope() : null;
        }

        private static OpenXRSettings AndroidSettings()
        {
            var settings = OpenXRSettings.GetSettingsForBuildTargetGroup(BuildTargetGroup.Android);
            if (settings == null) throw new BuildFailedException("Quest visual simulation requires Android OpenXR settings.");
            return settings;
        }

        public void OnPreprocessBuild(BuildReport report)
        {
            if (report.summary.platform != BuildTarget.Android) return;
            var settings = AndroidSettings();
            // Run after package preprocessing. A package may have reapplied its recommended mode.
            if (s_ScopeDepth > 0 && settings.renderMode != OpenXRSettings.RenderMode.MultiPass)
            {
                settings.renderMode = OpenXRSettings.RenderMode.MultiPass;
                EditorUtility.SetDirty(settings);
            }
            RequireSupportedMode(settings);
            Debug.Log("[QuestVisionBuild] Android OpenXR MultiPass confirmed; visual simulation uses separate 2D eye targets.");
        }

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            if (report == null || report.summary.platform != BuildTarget.Android) return;
            // Fail if a later build hook changed the contract after preprocessing.
            RequireSupportedMode(AndroidSettings());
        }

        private static void RequireSupportedMode(OpenXRSettings settings)
        {
            if (settings.renderMode != OpenXRSettings.RenderMode.MultiPass)
                throw new BuildFailedException("Quest visual simulation cannot render with SinglePassInstanced. "
                    + "Use CodexQuestBuildTools.BuildAndroidPlayerWithFreshBundles (scoped MultiPass) or explicitly select Android OpenXR MultiPass.");
        }

        private sealed class Scope : IDisposable
        {
            private readonly OpenXRSettings m_Settings;
            private readonly OpenXRSettings.RenderMode m_Previous;
            private bool m_Disposed;

            public Scope()
            {
                m_Settings = AndroidSettings();
                m_Previous = m_Settings.renderMode;
                ++s_ScopeDepth;
                m_Settings.renderMode = OpenXRSettings.RenderMode.MultiPass;
                EditorUtility.SetDirty(m_Settings);
                Debug.Log("[QuestVisionBuild] Scoped Android render mode: " + m_Previous + " -> MultiPass.");
            }

            public void Dispose()
            {
                if (m_Disposed) return;
                m_Disposed = true;
                m_Settings.renderMode = m_Previous;
                EditorUtility.SetDirty(m_Settings);
                --s_ScopeDepth;
                Debug.Log("[QuestVisionBuild] Restored Android editor render mode: " + m_Previous + ".");
            }
        }
    }
}
#endif
