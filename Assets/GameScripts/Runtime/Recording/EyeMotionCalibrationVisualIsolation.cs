using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace GameMain
{
    /// <summary>
    /// Main-thread-only, reversible presentation scope for the Quest task.
    /// Only render flags and the task view's layers are changed. Scene objects,
    /// tracking transforms, clocks, SDK tracking and network senders keep running.
    /// </summary>
    public sealed class EyeMotionCalibrationVisualIsolation : IDisposable
    {
        private static EyeMotionCalibrationVisualIsolation s_Active;
        private readonly List<CameraState> m_EyeCameras = new List<CameraState>();
        private readonly List<EnabledState> m_Suppressed = new List<EnabledState>();
        private readonly List<PassthroughState> m_Passthrough = new List<PassthroughState>();
        private readonly List<OverlayState> m_Overlays = new List<OverlayState>();
        private readonly List<LayerState> m_TaskLayers = new List<LayerState>();
        private readonly int m_ThreadId = Thread.CurrentThread.ManagedThreadId;
        private GameObject m_TaskRoot;
        private int m_TaskLayer;
        private bool m_Disposed;
        public bool IsActive => !m_Disposed && m_TaskRoot != null && m_TaskRoot.activeInHierarchy;

        private EyeMotionCalibrationVisualIsolation() { }

        public static EyeMotionCalibrationVisualIsolation Begin(OVRCameraRig rig, GameObject taskViewRoot)
        {
            if (rig == null || !rig.isActiveAndEnabled)
                throw new InvalidOperationException("Calibration camera rig is unavailable.");

            // Capture all three existing eye cameras, including the currently
            // disabled ones: OVRCameraRig may update their enabled flags itself.
            // We do not change its per-eye mode or create/reparent any camera.
            var cameras = new List<Camera>();
            AddEyeCamera(cameras, rig.centerEyeAnchor);
            AddEyeCamera(cameras, rig.leftEyeAnchor);
            AddEyeCamera(cameras, rig.rightEyeAnchor);
            return BeginForCameras(cameras.ToArray(), taskViewRoot);
        }

        private static void AddEyeCamera(List<Camera> cameras, Transform anchor)
        {
            if (anchor == null) return;
            var camera = anchor.GetComponent<Camera>();
            if (camera != null && !cameras.Contains(camera)) cameras.Add(camera);
        }

        private static EyeMotionCalibrationVisualIsolation BeginForCameras(Camera[] cameras, GameObject taskViewRoot)
        {
            if (s_Active != null && !s_Active.m_Disposed)
                throw new InvalidOperationException("Calibration visual isolation is already active.");
            if (taskViewRoot == null || !taskViewRoot.activeInHierarchy)
                throw new InvalidOperationException("Calibration task view is unavailable.");

            var scope = new EyeMotionCalibrationVisualIsolation { m_TaskRoot = taskViewRoot };
            try
            {
                scope.Capture(cameras);
                s_Active = scope;
                scope.Maintain();
                Application.onBeforeRender += scope.OnBeforeRender;
                return scope;
            }
            catch
            {
                // Every snapshot is registered BEFORE its first mutation,
                // including URP camera stacks that require a Base camera.
                scope.Dispose();
                throw;
            }
        }

        private void Capture(Camera[] cameras)
        {
            bool hasActiveEyeCamera = false;
            var eyeSet = new HashSet<Camera>();
            foreach (Camera camera in cameras)
            {
                if (camera == null || !eyeSet.Add(camera)) continue;
                var state = new CameraState(camera);
                m_EyeCameras.Add(state);
                if (camera.isActiveAndEnabled)
                {
                    if (!state.HasHeadsetOutput)
                        throw new InvalidOperationException("Calibration requires the rig's active headset camera.");
                    hasActiveEyeCamera = true;
                }
            }
            if (!hasActiveEyeCamera)
                throw new InvalidOperationException("Calibration has no active headset camera.");

            Transform root = m_TaskRoot.transform;
            bool hasWorldCanvas = false;
            foreach (Canvas canvas in m_TaskRoot.GetComponentsInChildren<Canvas>(true))
                if (canvas.isActiveAndEnabled && canvas.renderMode == RenderMode.WorldSpace) hasWorldCanvas = true;
            if (!hasWorldCanvas)
                throw new InvalidOperationException("Calibration requires an active world-space task canvas.");

            // One startup inventory includes inactive objects, preventing an
            // already-loaded hidden object from later sharing the task layer.
            // No tag/layer settings, scene assets or renderer assets are edited.
            Transform[] allTransforms = Object.FindObjectsOfType<Transform>(true);
            uint occupied = 0;
            foreach (Transform item in allTransforms)
                if (item != root && !item.IsChildOf(root)) occupied |= 1u << item.gameObject.layer;
            m_TaskLayer = -1;
            for (int layer = 31; layer >= 8; layer--)
            {
                if ((occupied & (1u << layer)) == 0 && string.IsNullOrEmpty(LayerMask.LayerToName(layer)))
                { m_TaskLayer = layer; break; }
            }
            if (m_TaskLayer < 0)
                throw new InvalidOperationException("No unused unnamed layer is available for the calibration task.");

            foreach (Transform item in m_TaskRoot.GetComponentsInChildren<Transform>(true))
                m_TaskLayers.Add(new LayerState(item.gameObject));
            foreach (Camera camera in Object.FindObjectsOfType<Camera>(true))
                if (!eyeSet.Contains(camera)) m_Suppressed.Add(new EnabledState(camera));
            foreach (Canvas canvas in Object.FindObjectsOfType<Canvas>(true))
                if (canvas.transform != root && !canvas.transform.IsChildOf(root))
                    m_Suppressed.Add(new EnabledState(canvas));
            foreach (OVRPassthroughLayer layer in Object.FindObjectsOfType<OVRPassthroughLayer>(true))
                m_Passthrough.Add(new PassthroughState(layer));
            foreach (OVROverlay overlay in Object.FindObjectsOfType<OVROverlay>(true))
                m_Overlays.Add(new OverlayState(overlay));
        }

        /// <summary>
        /// Reasserts cached presentation flags without scene searches or pose reads.
        /// The owner may call this from Update inside its normal failure boundary.
        /// It also runs just before headset rendering to handle camera-rig updates.
        /// </summary>
        public void Maintain()
        {
            RequireMainThread();
            if (m_Disposed) throw new ObjectDisposedException(nameof(EyeMotionCalibrationVisualIsolation));
            if (m_TaskRoot == null || !m_TaskRoot.activeInHierarchy)
                throw new InvalidOperationException("Calibration task view became unavailable.");

            bool hasActiveEyeCamera = false;
            foreach (CameraState state in m_EyeCameras)
            {
                if (state.Camera == null) continue;
                if (state.Camera.isActiveAndEnabled)
                {
                    if (!state.HasHeadsetOutput)
                        throw new InvalidOperationException("Calibration headset camera output changed.");
                    hasActiveEyeCamera = true;
                }
                state.Apply(1 << m_TaskLayer);
            }
            if (!hasActiveEyeCamera)
                throw new InvalidOperationException("Calibration headset cameras became unavailable.");

            foreach (LayerState state in m_TaskLayers)
                if (state.Target != null) state.Target.layer = m_TaskLayer;
            foreach (EnabledState state in m_Suppressed)
                if (state.Target != null) state.Target.enabled = false;
            // Hide compositor layers without disabling/reinitializing passthrough
            // or changing OVRManager's global tracking/passthrough configuration.
            foreach (PassthroughState state in m_Passthrough)
                if (state.Target != null) state.Target.hidden = true;
            foreach (OverlayState state in m_Overlays)
                if (state.Target != null) state.Target.hidden = true;
        }

        [BeforeRenderOrder(int.MaxValue)]
        private void OnBeforeRender()
        {
            if (m_Disposed) return;
            try { Maintain(); }
            catch (Exception exception)
            {
                Dispose();
                Debug.LogError("[EyeMotionCalibration] Visual isolation stopped: " + exception.Message);
                // The owner's next Maintain call fails and ends sample collection.
            }
        }

        public void Dispose()
        {
            RequireMainThread();
            if (m_Disposed) return;
            m_Disposed = true;
            Application.onBeforeRender -= OnBeforeRender;

            // Restore independently: one destroyed component or failed restore
            // must never prevent every remaining camera/canvas from recovering.
            foreach (LayerState state in m_TaskLayers) RestoreSafely(state.Restore);
            foreach (CameraState state in m_EyeCameras) RestoreSafely(state.Restore);
            foreach (PassthroughState state in m_Passthrough) RestoreSafely(state.Restore);
            foreach (OverlayState state in m_Overlays) RestoreSafely(state.Restore);
            foreach (EnabledState state in m_Suppressed) RestoreSafely(state.Restore);
            if (ReferenceEquals(s_Active, this)) s_Active = null;
        }

        private void RequireMainThread()
        {
            if (Thread.CurrentThread.ManagedThreadId != m_ThreadId)
                throw new InvalidOperationException("Calibration visual state must be used on its owning Unity main thread.");
        }

        private static void RestoreSafely(Action restore)
        {
            try { restore(); }
            catch (Exception exception)
            { Debug.LogError("[EyeMotionCalibration] Render-state restore failed: " + exception.Message); }
        }

        private sealed class CameraState
        {
            public readonly Camera Camera;
            private readonly CameraClearFlags m_ClearFlags;
            private readonly Color m_Background;
            private readonly int m_CullingMask;
            private readonly Rect m_Rect;
            private readonly bool m_AllowHdr, m_Occlusion, m_Enabled;
            private readonly UrpState m_Urp;
            public bool HasHeadsetOutput => Camera.targetTexture == null &&
                Camera.stereoTargetEye != StereoTargetEyeMask.None && (m_Urp == null || m_Urp.AllowsXrRendering);

            public CameraState(Camera camera)
            {
                Camera = camera;
                m_ClearFlags = camera.clearFlags;
                m_Background = camera.backgroundColor;
                m_CullingMask = camera.cullingMask;
                m_Rect = camera.rect;
                m_AllowHdr = camera.allowHDR;
                m_Occlusion = camera.useOcclusionCulling;
                m_Enabled = camera.enabled;
                var data = camera.GetComponent<UniversalAdditionalCameraData>();
                if (data != null) m_Urp = new UrpState(data);
            }

            public void Apply(int taskMask)
            {
                Camera.clearFlags = CameraClearFlags.SolidColor;
                Camera.backgroundColor = new Color(0f, 0f, 0f, 1f);
                Camera.cullingMask = taskMask;
                Camera.rect = new Rect(0f, 0f, 1f, 1f);
                Camera.allowHDR = false;
                Camera.useOcclusionCulling = false;
                m_Urp?.Apply();
            }

            public void Restore()
            {
                // The additional component may survive even if the camera was
                // removed, so restore it independently before testing Camera.
                if (m_Urp != null) RestoreSafely(m_Urp.Restore);
                if (Camera == null) return;
                Camera.clearFlags = m_ClearFlags;
                Camera.backgroundColor = m_Background;
                Camera.cullingMask = m_CullingMask;
                Camera.rect = m_Rect;
                Camera.allowHDR = m_AllowHdr;
                Camera.useOcclusionCulling = m_Occlusion;
                Camera.enabled = m_Enabled;
            }
        }

        private sealed class UrpState
        {
            private readonly UniversalAdditionalCameraData m_Data;
            private readonly CameraRenderType m_RenderType;
            private readonly bool m_PostProcessing, m_Shadows, m_Dithering;
            private readonly LayerMask m_VolumeMask;
            private readonly AntialiasingMode m_Antialiasing;
            private List<Camera> m_Stack;
            private Camera[] m_PreviousStack;
            private bool m_StackCaptured;
            public bool AllowsXrRendering => m_Data == null || m_Data.allowXRRendering;

            public UrpState(UniversalAdditionalCameraData data)
            {
                m_Data = data;
                m_RenderType = data.renderType;
                m_PostProcessing = data.renderPostProcessing;
                m_Shadows = data.renderShadows;
                m_Dithering = data.dithering;
                m_VolumeMask = data.volumeLayerMask;
                m_Antialiasing = data.antialiasing;
            }

            public void Apply()
            {
                if (m_Data == null) return;
                // Overlay cameras ignore normal background clearing. Switch only
                // this camera, preserving its exact original type and stack.
                m_Data.renderType = CameraRenderType.Base;
                if (!m_StackCaptured)
                {
                    m_Stack = m_Data.cameraStack; // Never queried while Overlay.
                    m_PreviousStack = m_Stack?.ToArray();
                    m_StackCaptured = true;
                }
                m_Stack?.Clear();
                m_Data.renderPostProcessing = false;
                m_Data.renderShadows = false;
                m_Data.dithering = false;
                m_Data.volumeLayerMask = 0;
                m_Data.antialiasing = AntialiasingMode.None;
            }

            public void Restore()
            {
                if (m_Data == null) return;
                if (m_StackCaptured && m_Stack != null)
                {
                    m_Stack.Clear();
                    m_Stack.AddRange(m_PreviousStack);
                }
                m_Data.renderType = m_RenderType;
                m_Data.renderPostProcessing = m_PostProcessing;
                m_Data.renderShadows = m_Shadows;
                m_Data.dithering = m_Dithering;
                m_Data.volumeLayerMask = m_VolumeMask;
                m_Data.antialiasing = m_Antialiasing;
            }
        }

        private sealed class EnabledState
        {
            public readonly Behaviour Target;
            private readonly bool m_Enabled;
            public EnabledState(Behaviour target) { Target = target; m_Enabled = target.enabled; }
            public void Restore() { if (Target != null) Target.enabled = m_Enabled; }
        }

        private sealed class LayerState
        {
            public readonly GameObject Target;
            private readonly int m_Layer;
            public LayerState(GameObject target) { Target = target; m_Layer = target.layer; }
            public void Restore() { if (Target != null) Target.layer = m_Layer; }
        }

        private sealed class PassthroughState
        {
            public readonly OVRPassthroughLayer Target;
            private readonly bool m_Hidden;
            public PassthroughState(OVRPassthroughLayer target) { Target = target; m_Hidden = target.hidden; }
            public void Restore() { if (Target != null) Target.hidden = m_Hidden; }
        }

        private sealed class OverlayState
        {
            public readonly OVROverlay Target;
            private readonly bool m_Hidden;
            private readonly Renderer m_FallbackRenderer;
            private readonly bool m_RendererEnabled;
            public OverlayState(OVROverlay target)
            {
                Target = target;
                m_Hidden = target.hidden;
                // OVROverlay changes this fallback renderer's enabled flag when
                // its compositor visibility changes, even with enabled unchanged.
                m_FallbackRenderer = target.GetComponent<Renderer>();
                if (m_FallbackRenderer != null) m_RendererEnabled = m_FallbackRenderer.enabled;
            }
            public void Restore()
            {
                if (Target != null) Target.hidden = m_Hidden;
                if (m_FallbackRenderer != null) m_FallbackRenderer.enabled = m_RendererEnabled;
            }
        }
    }
}
