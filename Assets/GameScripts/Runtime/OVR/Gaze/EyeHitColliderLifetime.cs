using System.Collections.Generic;
using UnityEngine;

namespace GameLogic
{
    // No Update, physics component or change to an object's interaction properties.
    [DisallowMultipleComponent]
    public sealed class EyeHitColliderLifetime : MonoBehaviour
    {
        internal int RegistryIndex = -1;
        internal readonly List<int> Keys = new List<int>(1);

        private void OnEnable() => EyeHitColliderRegistry.HostEnabled(this);
        private void OnDisable() => EyeHitColliderRegistry.HostDisabled(this);
        private void OnDestroy() => EyeHitColliderRegistry.HostDestroyed(this);
        private void OnTransformParentChanged()
        {
            if (RegistryIndex >= 0) EyeHitColliderRegistry.TrackHierarchy(gameObject);
        }
        private void OnTransformChildrenChanged()
        {
            if (RegistryIndex >= 0) EyeHitColliderRegistry.TrackHierarchy(gameObject);
        }
    }
}
