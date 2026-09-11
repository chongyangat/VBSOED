using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR;

namespace GameMain
{
    /// <summary>
    /// Reversible, main-thread-only render settings for the 13-point assessment.
    /// Does not change tracking, sampling, camera poses, refresh rate or scene assets.
    /// The performance bootstrap yields its resolution/foveation control while active.
    /// </summary>
    public sealed class EyeTrackingValidationRenderQualityScope : IDisposable
    {
        // Small settings seam permits lifecycle/rollback tests without an XR runtime.
        public interface ISettings
        {
            bool DynamicResolution { get; set; }
            float EyeTextureScale { get; set; }
            float ViewportScale { get; set; }
            Vector2 ScalableBufferScale { get; set; }
            float? PipelineRenderScale { get; set; }
            bool DynamicFoveation { get; set; }
            bool EyeTrackedFoveation { get; set; }
            int FoveationLevel { get; set; }
        }

        private static EyeTrackingValidationRenderQualityScope s_Active;
        public static bool IsActive => s_Active != null && !s_Active.m_Disposed;
        private readonly ISettings m_Settings;
        private readonly int m_ThreadId = Thread.CurrentThread.ManagedThreadId;
        private bool m_Disposed, m_Captured;
        private bool m_DynamicResolution, m_DynamicFoveation, m_EyeTrackedFoveation;
        private float m_EyeTextureScale, m_ViewportScale;
        private float? m_PipelineRenderScale;
        private Vector2 m_ScalableBufferScale;
        private int m_FoveationLevel;

        private EyeTrackingValidationRenderQualityScope(ISettings settings) { m_Settings = settings; }

        public static EyeTrackingValidationRenderQualityScope Begin() => Begin(new UnitySettings());

        public static EyeTrackingValidationRenderQualityScope Begin(ISettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (IsActive) throw new InvalidOperationException("13-point validation render quality is already controlled.");
            var scope = new EyeTrackingValidationRenderQualityScope(settings);
            try
            {
                // Complete the snapshot before the first setter; getters may fail.
                scope.Capture();
                s_Active = scope;
                scope.Apply();
                return scope;
            }
            catch (Exception startFailure)
            {
                try { scope.Dispose(); }
                catch (Exception restoreFailure)
                { throw new AggregateException("Validation render setup and restoration failed.", startFailure, restoreFailure); }
                throw;
            }
        }

        private void Capture()
        {
            m_DynamicResolution = m_Settings.DynamicResolution;
            m_EyeTextureScale = m_Settings.EyeTextureScale;
            m_ViewportScale = m_Settings.ViewportScale;
            m_ScalableBufferScale = m_Settings.ScalableBufferScale;
            m_PipelineRenderScale = m_Settings.PipelineRenderScale;
            m_DynamicFoveation = m_Settings.DynamicFoveation;
            m_EyeTrackedFoveation = m_Settings.EyeTrackedFoveation;
            m_FoveationLevel = m_Settings.FoveationLevel;
            m_Captured = true;
        }

        private void Apply()
        {
            m_Settings.DynamicResolution = false;
            m_Settings.DynamicFoveation = false;
            m_Settings.EyeTrackedFoveation = false;
            m_Settings.FoveationLevel = 0; // OVRManager.FoveatedRenderingLevel.Off.
            if (m_EyeTextureScale != 1f) m_Settings.EyeTextureScale = 1f;
            m_Settings.ViewportScale = 1f;
            // SDK 72 also resizes these buffers during dynamic resolution: simply
            // disabling its boolean would otherwise retain the last reduced scale.
            m_Settings.ScalableBufferScale = Vector2.one;
            if (m_PipelineRenderScale.HasValue && m_PipelineRenderScale.Value != 1f)
                m_Settings.PipelineRenderScale = 1f;
        }

        public void Dispose()
        {
            if (Thread.CurrentThread.ManagedThreadId != m_ThreadId)
                throw new InvalidOperationException("Validation render settings must be restored on their owning Unity main thread.");
            if (m_Disposed) return;
            m_Disposed = true;
            List<Exception> failures = null;
            try
            {
                if (!m_Captured) return;
                // Restore independently. A destroyed manager or failed native setter
                // must not prevent recovery of all remaining state or the bootstrap.
                Restore(() => m_Settings.PipelineRenderScale = m_PipelineRenderScale, ref failures);
                Restore(() => m_Settings.EyeTextureScale = m_EyeTextureScale, ref failures);
                Restore(() => m_Settings.ViewportScale = m_ViewportScale, ref failures);
                Restore(() => m_Settings.ScalableBufferScale = m_ScalableBufferScale, ref failures);
                Restore(() => m_Settings.FoveationLevel = m_FoveationLevel, ref failures);
                Restore(() => m_Settings.EyeTrackedFoveation = m_EyeTrackedFoveation, ref failures);
                Restore(() => m_Settings.DynamicFoveation = m_DynamicFoveation, ref failures);
                Restore(() => m_Settings.DynamicResolution = m_DynamicResolution, ref failures);
            }
            finally
            {
                if (ReferenceEquals(s_Active, this)) s_Active = null;
            }
            if (failures != null) throw new AggregateException("Validation render settings could not all be restored.", failures);
        }

        private static void Restore(Action restore, ref List<Exception> failures)
        {
            try { restore(); }
            catch (Exception exception)
            {
                if (failures == null) failures = new List<Exception>();
                failures.Add(exception);
            }
        }

        private sealed class UnitySettings : ISettings
        {
            private readonly OVRManager m_Manager;
            private readonly UniversalRenderPipelineAsset m_Pipeline;

            public UnitySettings()
            {
                m_Manager = OVRManager.instance;
                if (m_Manager == null || !OVRPlugin.initialized)
                    throw new InvalidOperationException("Quest rendering is not ready for a fixed-quality eye assessment.");
                // GameMain already references URP for visual isolation. Use the
                // typed API so IL2CPP does not depend on reflected member retention.
                m_Pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            }

            public bool DynamicResolution
            {
                get => m_Manager.enableDynamicResolution;
                set { if (m_Manager != null) m_Manager.enableDynamicResolution = value; }
            }
            public float EyeTextureScale
            {
                get => XRSettings.eyeTextureResolutionScale;
                set { if (XRSettings.eyeTextureResolutionScale != value) XRSettings.eyeTextureResolutionScale = value; }
            }
            public float ViewportScale { get => XRSettings.renderViewportScale; set => XRSettings.renderViewportScale = value; }
            public Vector2 ScalableBufferScale
            {
                get => new Vector2(ScalableBufferManager.widthScaleFactor, ScalableBufferManager.heightScaleFactor);
                set => ScalableBufferManager.ResizeBuffers(value.x, value.y);
            }
            public float? PipelineRenderScale
            {
                get => m_Pipeline != null ? (float?)m_Pipeline.renderScale : null;
                set { if (value.HasValue && m_Pipeline != null) m_Pipeline.renderScale = value.Value; }
            }
            public bool DynamicFoveation { get => OVRManager.useDynamicFoveatedRendering; set => OVRManager.useDynamicFoveatedRendering = value; }
            public bool EyeTrackedFoveation
            {
                get => OVRManager.eyeTrackedFoveatedRenderingEnabled;
                set => OVRManager.eyeTrackedFoveatedRenderingEnabled = value;
            }
            public int FoveationLevel
            {
                get => (int)OVRManager.foveatedRenderingLevel;
                set => OVRManager.foveatedRenderingLevel = (OVRManager.FoveatedRenderingLevel)value;
            }
        }
    }
}
