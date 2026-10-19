using System;
using Oculus.Interaction.Input;
using UnityEngine;

namespace Mosaic.VR
{
    /// <summary>
    /// Keeps the Interaction SDK hand source from publishing an invalid pose when
    /// OVRHand reports a valid frame before its bone arrays are populated.
    ///
    /// Quest can expose that transient frame during OpenXR hand startup. The
    /// package implementation dereferences the arrays immediately, which makes
    /// every Hand consumer throw and leaves the palm menu at the origin. During
    /// the short retry window this source publishes a disconnected hand instead;
    /// once a complete frame is available the normal package path is restored.
    /// </summary>
    public sealed class StableFromOVRHandDataSource : FromOVRHandDataSource
    {
        [SerializeField, Min(0.1f)]
        private float _malformedDataRetrySeconds = 0.5f;

        [SerializeField, Min(0.5f)]
        private float _warningIntervalSeconds = 2f;

        private bool _retryPending;
        private float _retryAt;
        private float _lastWarningAt = float.NegativeInfinity;

        protected override void UpdateData()
        {
            if (_retryPending && Time.unscaledTime < _retryAt)
            {
                InvalidateData();
                return;
            }

            try
            {
                base.UpdateData();
                _retryPending = false;
            }
            catch (NullReferenceException exception)
            {
                HandleMalformedData(exception);
            }
            catch (IndexOutOfRangeException exception)
            {
                HandleMalformedData(exception);
            }
        }

        private void HandleMalformedData(Exception exception)
        {
            _retryPending = true;
            _retryAt = Time.unscaledTime + Mathf.Max(0.1f, _malformedDataRetrySeconds);
            InvalidateData();

            if (Time.unscaledTime - _lastWarningAt >= Mathf.Max(0.5f, _warningIntervalSeconds))
            {
                _lastWarningAt = Time.unscaledTime;
                Debug.LogWarning(
                    $"{nameof(StableFromOVRHandDataSource)} suppressed an incomplete OVR hand frame " +
                    $"({exception.GetType().Name}); retrying when bone data is available.");
            }
        }

        private void InvalidateData()
        {
            HandDataAsset data = DataAsset;
            if (data == null)
            {
                return;
            }

            data.IsDataValid = false;
            data.IsConnected = false;
            data.IsTracked = false;
            data.IsHighConfidence = false;
            data.IsDominantHand = false;
            data.Root = default;
            data.RootPoseOrigin = default;
            data.PointerPose = default;
            data.PointerPoseOrigin = default;
            data.HandScale = 0f;

            if (data.IsFingerPinching != null)
            {
                Array.Clear(data.IsFingerPinching, 0, data.IsFingerPinching.Length);
            }

            if (data.IsFingerHighConfidence != null)
            {
                Array.Clear(data.IsFingerHighConfidence, 0, data.IsFingerHighConfidence.Length);
            }

            if (data.FingerPinchStrength != null)
            {
                Array.Clear(data.FingerPinchStrength, 0, data.FingerPinchStrength.Length);
            }

#if ISDK_OPENXR_HAND
            if (data.JointPoses != null)
            {
                Array.Clear(data.JointPoses, 0, data.JointPoses.Length);
            }

            if (data.JointRadii != null)
            {
                Array.Clear(data.JointRadii, 0, data.JointRadii.Length);
            }
#endif

#pragma warning disable 0618
            if (data.Joints != null)
            {
                Array.Clear(data.Joints, 0, data.Joints.Length);
            }
#pragma warning restore 0618
        }
    }
}
