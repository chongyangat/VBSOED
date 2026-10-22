using System;
using Oculus.Interaction;
using Oculus.Interaction.Input;
using UnityEngine;

namespace GameMain
{
    /// <summary>
    /// Recovers a product TouchHandGrab only after sustained, valid tracked full-hand opening.
    /// Keeps the SDK's normal Unselect, finger unlock, Rigidbody lock and two-hand behaviour.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class ProductTouchGrabReleaseRecovery : MonoBehaviour
    {
        private TouchHandGrabInteractor m_Interactor;
        private IHand m_TrackedHand;
        private TouchHandGrabInteractable m_Selected;
        private ProductDisplayPhysics m_Product;
        private readonly ProductOpenHandReleasePolicy m_Policy = new ProductOpenHandReleasePolicy();
        private bool m_ListeningToState;
        private bool m_ListeningToHand;
        private bool m_OwnsPendingOverride;
        private static readonly Func<bool> RequestRelease = () => true;

        /// <summary>
        /// Call once when preparing the Quest experiment scene (repeat calls are harmless).
        /// Resolves the existing same-object HandRef used by the Launcher touch interactors.
        /// No scene/prefab edits, reflection or per-product/per-frame scans are required.
        /// </summary>
        public static int InstallForSceneHands()
        {
            int installed = 0;
            foreach (var interactor in FindObjectsOfType<TouchHandGrabInteractor>(true))
            {
                var hand = interactor.GetComponent<HandRef>();
                if (hand == null)
                {
                    Debug.LogWarning("[ProductGrabRecovery] Missing tracked HandRef on " + interactor.name
                        + "; recovery was not installed.");
                    continue;
                }
                var recovery = interactor.GetComponent<ProductTouchGrabReleaseRecovery>();
                if (recovery == null) recovery = interactor.gameObject.AddComponent<ProductTouchGrabReleaseRecovery>();
                recovery.Configure(interactor, hand);
                ++installed;
            }
            return installed;
        }

        public void Configure(TouchHandGrabInteractor interactor, IHand trackedHand)
        {
            if (interactor == null) throw new ArgumentNullException(nameof(interactor));
            if (trackedHand == null || trackedHand is SyntheticHand)
                throw new ArgumentException("A tracked hand is required, never the synthetic or static open-hand reference.", nameof(trackedHand));
            if (m_Interactor == interactor && ReferenceEquals(m_TrackedHand, trackedHand)) return;
            Detach();
            m_Interactor = interactor;
            m_TrackedHand = trackedHand;
            if (isActiveAndEnabled) Attach();
        }

        private void OnEnable() => Attach();
        private void OnDisable() => Detach();
        private void OnDestroy() => Detach();

        private void Attach()
        {
            if (m_Interactor == null || m_TrackedHand == null || m_ListeningToState) return;
            m_Interactor.WhenStateChanged += OnStateChanged;
            m_ListeningToState = true;
            RefreshSelection();
        }

        private void Detach()
        {
            StopHandSampling();
            if (m_ListeningToState && m_Interactor != null)
                m_Interactor.WhenStateChanged -= OnStateChanged;
            m_ListeningToState = false;
        }

        private void OnStateChanged(InteractorStateChangeArgs args) => RefreshSelection();

        private void RefreshSelection()
        {
            if (m_Interactor == null) { StopHandSampling(); return; }
            var selected = m_Interactor.State == InteractorState.Select ? m_Interactor.SelectedInteractable : null;
            if (selected == m_Selected && m_ListeningToHand) return;
            StopHandSampling();
            if (selected == null) return;
            // GameMain cannot depend on hot-update GameLogic.Product. Its display
            // physics component marks actual network stock without touching other SDK objects.
            var product = selected.GetComponentInParent<ProductDisplayPhysics>();
            if (product == null || !product.isActiveAndEnabled) return;
            m_Selected = selected;
            m_Product = product;
            m_Policy.Reset();
            m_TrackedHand.WhenHandUpdated += OnHandUpdated;
            m_ListeningToHand = true;
        }

        private void StopHandSampling()
        {
            if (m_ListeningToHand && m_TrackedHand != null)
                m_TrackedHand.WhenHandUpdated -= OnHandUpdated;
            m_ListeningToHand = false;
            // Normal SDK Unselect clears this before its state event, but SDK Disable
            // can transition directly to Hover without clearing it. Always relinquish
            // our pending override, or the next grab could immediately release.
            if (m_OwnsPendingOverride && m_Interactor != null)
                m_Interactor.ClearComputeShouldUnselectOverride();
            m_OwnsPendingOverride = false;
            m_Selected = null;
            m_Product = null;
            m_Policy.Reset();
        }

        private void OnHandUpdated()
        {
            if (m_Interactor == null || m_Selected == null || m_Product == null
                || m_Interactor.State != InteractorState.Select || m_Interactor.SelectedInteractable != m_Selected)
            {
                RefreshSelection();
                return;
            }
            if (m_OwnsPendingOverride) return;
            var handRef = m_TrackedHand as HandRef;
            // A HandRef can exist on an inactive rig before its Awake has run.
            if (handRef != null && (handRef.Hand == null || handRef.Hand is SyntheticHand)) return;

            bool valid = m_TrackedHand.IsConnected && m_TrackedHand.IsTrackedDataValid && m_TrackedHand.IsHighConfidence;
            bool noPinch = true;
            for (int index = 0; valid && index < 5; ++index)
            {
                var finger = (HandFinger)index;
                valid &= m_TrackedHand.GetFingerIsHighConfidence(finger);
                noPinch &= !m_TrackedHand.GetFingerIsPinching(finger);
            }
            bool open = false;
            if (valid)
            {
                valid = m_TrackedHand.GetJointPosesFromWrist(out var joints)
                    && joints != null && joints.Count >= (int)HandJointId.HandEnd;
                if (valid && noPinch)
                {
                    var pose = new ProductOpenHandReleasePolicy.HandPose {
                        Wrist = Position(joints, HandJointId.HandWristRoot),
                        ThumbProximal = Position(joints, HandJointId.HandThumb2),
                        ThumbDistal = Position(joints, HandJointId.HandThumb3),
                        ThumbTip = Position(joints, HandJointId.HandThumbTip),
                        Index = Finger(joints, HandJointId.HandIndex1, HandJointId.HandIndex2, HandJointId.HandIndex3, HandJointId.HandIndexTip),
                        Middle = Finger(joints, HandJointId.HandMiddle1, HandJointId.HandMiddle2, HandJointId.HandMiddle3, HandJointId.HandMiddleTip),
                        Ring = Finger(joints, HandJointId.HandRing1, HandJointId.HandRing2, HandJointId.HandRing3, HandJointId.HandRingTip),
                        Pinky = Finger(joints, HandJointId.HandPinky1, HandJointId.HandPinky2, HandJointId.HandPinky3, HandJointId.HandPinkyTip)
                    };
                    open = ProductOpenHandReleasePolicy.IsFullyOpen(pose);
                }
            }
            if (!m_Policy.Observe(m_TrackedHand.CurrentDataVersion, Time.realtimeSinceStartupAsDouble, valid, open)) return;

            // Only request the release. The SDK's next normal processing pass clears
            // finger locks and updates Grabbable's pointer count / shared body lock.
            m_OwnsPendingOverride = true;
            m_Interactor.SetComputeShouldUnselectOverride(RequestRelease, true);
            Debug.Log("[ProductGrabRecovery] Requesting SDK release for " + m_Product.name
                + ", hand=" + m_TrackedHand.Handedness + ", dataVersion=" + m_TrackedHand.CurrentDataVersion
                + ", reason=tracked full hand open for " + ProductOpenHandReleasePolicy.OpenDurationSeconds + "s.");
        }

        private static ProductOpenHandReleasePolicy.Point Position(ReadOnlyHandJointPoses joints, HandJointId joint)
        {
            var position = joints[(int)joint].position;
            return new ProductOpenHandReleasePolicy.Point(position.x, position.y, position.z);
        }

        private static ProductOpenHandReleasePolicy.Finger Finger(ReadOnlyHandJointPoses joints,
            HandJointId proximal, HandJointId intermediate, HandJointId distal, HandJointId tip)
            => new ProductOpenHandReleasePolicy.Finger(Position(joints, proximal), Position(joints, intermediate),
                Position(joints, distal), Position(joints, tip));
    }
}
