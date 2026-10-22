using System.Collections.Generic;
using Oculus.Interaction;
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

        public bool IsDisplayInitialized => m_DisplayInitialized;
        public bool HasBeenGrabbed => m_HasBeenGrabbed;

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
            if (m_DisplayInitialized && !m_HasBeenGrabbed)
            {
                HoldForDisplay();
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
            if (m_ProductId == 131 || m_ProductId == 132)
                Debug.Log($"[ProductDisplay] protected id={m_ProductId} position={transform.position} bodies={m_LockedBodies.Count}", this);
        }

        private void OnPointerEvent(PointerEvent pointerEvent)
        {
            if (pointerEvent.Type != PointerEventType.Select
                && pointerEvent.Type != PointerEventType.Unselect
                && pointerEvent.Type != PointerEventType.Cancel) return;
            Debug.Log($"[ProductDisplay] id={m_ProductId} event={pointerEvent.Type} pointer={pointerEvent.Identifier} ready={m_NetworkReady} blocks={m_InteractionBlocks} position={transform.position}", this);
            if (m_HasBeenGrabbed || pointerEvent.Type != PointerEventType.Select) return;

            // Grabbable acquires its own lock before raising Select. Release only
            // our lock; the SDK keeps the body kinematic until the last hand lets go,
            // then restores the original state and applies its normal throw velocity.
            m_HasBeenGrabbed = true;
            ReleaseDisplayLocks();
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
