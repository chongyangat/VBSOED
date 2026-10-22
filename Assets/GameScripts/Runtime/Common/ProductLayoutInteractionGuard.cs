using System;
using System.Collections.Generic;
using Oculus.Interaction;
using UnityEngine;

namespace GameMain
{
    /// <summary>A short transaction gate. Never changes colliders, bodies or SDK grab settings.</summary>
    public sealed class ProductLayoutInteractionGuard : IDisposable
    {
        private readonly List<MonoBehaviour> m_Disabled = new List<MonoBehaviour>();
        private readonly List<ProductDisplayPhysics> m_Displays = new List<ProductDisplayPhysics>();

        public bool TryAdd(GameObject root, bool beforeStart = false)
        {
            foreach (var grab in root.GetComponentsInChildren<Grabbable>(true))
                if (grab.SelectingPointsCount != 0) return false;
            var behaviours = root.GetComponentsInChildren<MonoBehaviour>(true);
            foreach (var behaviour in behaviours)
                if (behaviour is IInteractable view && view.State == InteractableState.Select) return false;
            foreach (var display in root.GetComponentsInChildren<ProductDisplayPhysics>(true))
            {
                if (!display.IsDisplayInitialized) continue;
                // Share the spawn gate so an early layout release cannot enable
                // an object still waiting for Mirror's initial batch to finish.
                display.BlockLayoutInteraction();
                m_Displays.Add(display);
            }
            foreach (var behaviour in behaviours)
            {
                if (behaviour != null && behaviour.isActiveAndEnabled
                    && behaviour is IInteractable interactable
                    && (beforeStart || interactable.State != InteractableState.Disabled))
                {
                    behaviour.enabled = false;
                    m_Disabled.Add(behaviour);
                }
            }
            return true;
        }

        public void Dispose()
        {
            foreach (var behaviour in m_Disabled)
                if (behaviour != null) behaviour.enabled = true;
            m_Disabled.Clear();
            foreach (var display in m_Displays)
                if (display != null) display.ReleaseLayoutInteraction();
            m_Displays.Clear();
        }
    }
}
