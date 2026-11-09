using System;
using UnityEngine;

namespace GameMain
{
    /// <summary>Tracks the visibility of the Quest's CanvasMenu across task-card changes.</summary>
    public sealed class QuestStudyPalmMenu : MonoBehaviour
    {
        public event Action<bool, bool> VisibilityChanged;
        public bool OpenedAutomatically { get; private set; }
        private bool m_ApplyingGesture;
        private static Camera s_BlackedOutCamera;
        private static int s_BlackedOutFrame = -1;

        internal static void MarkBlackedOut(Camera camera)
        {
            s_BlackedOutCamera = camera;
            s_BlackedOutFrame = Time.frameCount;
        }

        public static bool IsHeadsetEyeCamera(Camera camera)
        {
            if (!OVRManager.hasVrFocus || camera == null || (s_BlackedOutFrame == Time.frameCount && camera == s_BlackedOutCamera)
                || camera.cameraType != CameraType.Game || !camera.stereoEnabled || camera.targetTexture != null)
                return false;
            var rig = camera.GetComponentInParent<OVRCameraRig>();
            return rig != null && (camera.transform == rig.centerEyeAnchor || camera.transform == rig.leftEyeAnchor
                || camera.transform == rig.rightEyeAnchor);
        }

        // Called by the existing palm selector for selected and unselected.
        public void SetVisibleFromGesture(bool open)
        {
            if (gameObject.activeSelf == open) return;
            m_ApplyingGesture = true;
            try { gameObject.SetActive(open); }
            finally { m_ApplyingGesture = false; }
        }

        private void OnEnable()
        {
            OpenedAutomatically = !m_ApplyingGesture;
            VisibilityChanged?.Invoke(true, OpenedAutomatically);
        }

        private void OnDisable()
        {
            OpenedAutomatically = false;
            VisibilityChanged?.Invoke(false, false);
        }
    }
}
