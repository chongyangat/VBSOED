using System.Collections.Generic;
using Oculus.Interaction;
using Oculus.Interaction.Input;
using UnityEngine;

namespace GameMain
{
    /// <summary>
    /// Holds shelf stock in its spawn pose until it is first grabbed.
    /// Shares Meta's kinematic locks so releasing the display lock does not
    /// interrupt a grab or change the body's original physics settings.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class ProductDisplayPhysics : MonoBehaviour
    {
        private readonly List<Rigidbody> m_LockedBodies = new List<Rigidbody>();
        private readonly List<Grabbable> m_Grabbables = new List<Grabbable>();
        private readonly List<MonoBehaviour> m_SuspendedInteractables = new List<MonoBehaviour>();
        private bool m_DisplayInitialized;
        private bool m_HasBeenGrabbed;
        private bool m_NetworkReady;
        private int m_InteractionBlocks;
        private int m_ProductId;

        public bool IsNetworkSpawnConfirmed => m_NetworkReady;
        public bool IsDisplayInitialized => m_DisplayInitialized;
        public bool HasBeenGrabbed => m_HasBeenGrabbed;
        public int ProductId => m_ProductId;
        public static event System.Action<Selection> SelectionStarted;
        // A null pointer ends all selections on disable/despawn. Only a normal
        // SDK Unselect carries a release time that can confirm a completed hold.
        public static event System.Action<ProductDisplayPhysics, int?, double?> SelectionEnded;

        public readonly struct Selection
        {
            public readonly ProductDisplayPhysics Product;
            public readonly int PointerId;
            public readonly double SelectedAt;
            public readonly string Hand;
            private readonly TouchHandGrabInteractor m_Interactor;

            internal Selection(ProductDisplayPhysics product, PointerEvent pointer, double selectedAt)
            {
                Product = product;
                PointerId = pointer.Identifier;
                SelectedAt = selectedAt;
                // Launcher uses the SDK's default pointer Data (the interactor)
                // and its same-object tracked HandRef for both physical hands.
                m_Interactor = pointer.Data as TouchHandGrabInteractor;
                var hand = m_Interactor != null ? m_Interactor.GetComponent<HandRef>() : null;
                Hand = hand == null ? "unknown" : hand.Handedness == Handedness.Left ? "left" : "right";
            }

            public bool IsActive()
            {
                if (Product == null || !Product.isActiveAndEnabled || !Product.HasActiveSelection()) return false;
                if (m_Interactor == null) return true;
                var target = m_Interactor.SelectedInteractable;
                return m_Interactor.State == InteractorState.Select && target != null
                    && target.GetComponentInParent<ProductDisplayPhysics>() == Product;
            }
        }

        public void SetProductId(int productId) => m_ProductId = productId;

        public void BeginDisplay()
        {
            // SpawnHandler and OnStartClient may be separated by multiple frames.
            // The later callback must not reset a live grab or acquire a second lock.
            if (m_DisplayInitialized) return;
            m_DisplayInitialized = true;
            m_HasBeenGrabbed = false;
            m_NetworkReady = false;
            if (isActiveAndEnabled)
            {
                HoldForDisplay();
                BindGrabbables();
                SuspendInteractables();
            }
        }

        public void ConfirmNetworkSpawn()
        {
            BeginDisplay();
            m_NetworkReady = true;
            RefreshInteractionGate();
        }

        public void BlockLayoutInteraction()
        {
            m_InteractionBlocks++;
            SuspendInteractables();
        }

        public void ReleaseLayoutInteraction()
        {
            if (m_InteractionBlocks > 0) m_InteractionBlocks--;
            RefreshInteractionGate();
        }

        public void EndDisplay()
        {
            m_DisplayInitialized = false;
            m_NetworkReady = false;
            m_InteractionBlocks = 0;
            UnsubscribeGrabbables();
            ReleaseDisplayLocks();
            RestoreInteractables();
        }

        private void OnEnable()
        {
            if (m_DisplayInitialized)
            {
                if (!m_HasBeenGrabbed) HoldForDisplay();
                BindGrabbables();
            }
            RefreshInteractionGate();
        }

        private void OnDisable()
        {
            UnsubscribeGrabbables();
            ReleaseDisplayLocks();
            RestoreInteractables();
        }

        private void HoldForDisplay()
        {
            if (m_LockedBodies.Count != 0) return;
            foreach (var body in GetComponentsInChildren<Rigidbody>(true))
            {
                if (!body.isKinematic)
                {
                    body.velocity = Vector3.zero;
                    body.angularVelocity = Vector3.zero;
                }
                body.LockKinematic();
                m_LockedBodies.Add(body);
            }
            if (m_ProductId == 131 || m_ProductId == 132)
                Debug.Log($"[ProductDisplay] protected id={m_ProductId} position={transform.position} bodies={m_LockedBodies.Count}", this);
        }

        private void BindGrabbables()
        {
            if (m_Grabbables.Count != 0) return;
            foreach (var grabbable in GetComponentsInChildren<Grabbable>(true))
            {
                // A subset of legacy product prefabs leaves Grabbable's optional
                // Rigidbody reference empty. Bind the nearest product body so the
                // SDK can retain its own kinematic lock while the item is held.
                var body = grabbable.GetComponent<Rigidbody>()
                    ?? grabbable.GetComponentInParent<Rigidbody>()
                    ?? grabbable.GetComponentInChildren<Rigidbody>(true);
                if (body == null && m_LockedBodies.Count == 1)
                {
                    body = m_LockedBodies[0];
                }
                if (body != null)
                {
                    grabbable.InjectOptionalRigidbody(body);
                }
                grabbable.WhenPointerEventRaised += OnPointerEvent;
                m_Grabbables.Add(grabbable);
            }
        }

        private void OnPointerEvent(PointerEvent pointerEvent)
        {
            if (pointerEvent.Type != PointerEventType.Select
                && pointerEvent.Type != PointerEventType.Unselect
                && pointerEvent.Type != PointerEventType.Cancel) return;
            double observedAt = Time.realtimeSinceStartupAsDouble;
            Debug.Log($"[ProductDisplay] id={m_ProductId} event={pointerEvent.Type} pointer={pointerEvent.Identifier} ready={m_NetworkReady} blocks={m_InteractionBlocks} position={transform.position}", this);
            // Grabbable acquires its own lock before raising Select. Release only
            // our lock; the SDK keeps the body kinematic until the last hand lets go,
            // then restores the original state and applies its normal throw velocity.
            if (!m_HasBeenGrabbed && pointerEvent.Type == PointerEventType.Select)
            {
                m_HasBeenGrabbed = true;
                ReleaseDisplayLocks();
            }

            if (pointerEvent.Type != PointerEventType.Select)
                SelectionEnded?.Invoke(this, pointerEvent.Identifier,
                    pointerEvent.Type == PointerEventType.Unselect ? observedAt : (double?)null);
            else if (m_NetworkReady && m_InteractionBlocks == 0)
                SelectionStarted?.Invoke(new Selection(this, pointerEvent, observedAt));
        }

        private bool HasActiveSelection()
        {
            if (!m_NetworkReady || m_InteractionBlocks != 0) return false;
            foreach (var grab in m_Grabbables)
                if (grab != null && grab.isActiveAndEnabled && grab.SelectingPointsCount > 0)
                    return true;
            return false;
        }

        private void RefreshInteractionGate()
        {
            if (!m_DisplayInitialized || !isActiveAndEnabled) return;
            if (m_NetworkReady && m_InteractionBlocks == 0) RestoreInteractables();
            else SuspendInteractables();
        }

        private void SuspendInteractables()
        {
            // Only on spawn/layout events; never scans products in Update.
            foreach (var behaviour in GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (behaviour != null && behaviour.enabled && behaviour is IInteractable)
                {
                    m_SuspendedInteractables.Add(behaviour);
                    behaviour.enabled = false;
                }
            }
        }

        private void RestoreInteractables()
        {
            foreach (var behaviour in m_SuspendedInteractables)
                if (behaviour != null) behaviour.enabled = true;
            m_SuspendedInteractables.Clear();
        }

        private void UnsubscribeGrabbables()
        {
            SelectionEnded?.Invoke(this, null, null);
            foreach (var grabbable in m_Grabbables)
            {
                if (grabbable != null)
                {
                    grabbable.WhenPointerEventRaised -= OnPointerEvent;
                }
            }
            m_Grabbables.Clear();
        }

        private void ReleaseDisplayLocks()
        {
            foreach (var body in m_LockedBodies)
            {
                if (body != null)
                {
                    body.UnlockKinematic();
                }
            }
            m_LockedBodies.Clear();
        }
    }
}
