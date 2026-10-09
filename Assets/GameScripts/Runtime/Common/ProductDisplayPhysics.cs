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
        private bool m_DisplayInitialized;
        private bool m_HasBeenGrabbed;

        public void BeginDisplay()
        {
            EndDisplay();
            m_DisplayInitialized = true;
            m_HasBeenGrabbed = false;
            if (isActiveAndEnabled)
            {
                HoldForDisplay();
            }
        }

        public void EndDisplay()
        {
            m_DisplayInitialized = false;
            UnsubscribeGrabbables();
            ReleaseDisplayLocks();
        }

        private void OnEnable()
        {
            if (m_DisplayInitialized && !m_HasBeenGrabbed)
            {
                HoldForDisplay();
            }
        }

        private void OnDisable()
        {
            UnsubscribeGrabbables();
            ReleaseDisplayLocks();
        }

        private void HoldForDisplay()
        {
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
        }

        private void OnPointerEvent(PointerEvent pointerEvent)
        {
            if (m_HasBeenGrabbed || pointerEvent.Type != PointerEventType.Select)
            {
                return;
            }

            // Grabbable acquires its own lock before raising Select. Release only
            // our lock; the SDK keeps the body kinematic until the last hand lets go,
            // then restores the original state and applies its normal throw velocity.
            m_HasBeenGrabbed = true;
            UnsubscribeGrabbables();
            ReleaseDisplayLocks();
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
