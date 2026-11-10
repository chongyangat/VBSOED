using System;
using System.Collections.Generic;
using System.IO;
using GameMain;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace GameLogic
{
    // All Unity object access happens on the Quest main thread. Only detached value
    // rows cross into the reliable transport. Frames form [validFrom,validTo).
    public static class EyeHitColliderRegistry
    {
        private struct Mapping
        {
            public Collider Collider;
            public EyeHitColliderLifetime Owner;
            public EyeHitColliderEntry Row;
        }

        private static readonly Dictionary<int, Mapping> Open = new Dictionary<int, Mapping>();
        private static readonly Dictionary<ProductDisplayPhysics, EyeHitColliderEntry> Products = new Dictionary<ProductDisplayPhysics, EyeHitColliderEntry>();
        private static readonly List<EyeHitColliderLifetime> Owners = new List<EyeHitColliderLifetime>();
        private static readonly List<Collider> OnObject = new List<Collider>();
        private static readonly List<EyeHitColliderEntry> NewRows = new List<EyeHitColliderEntry>();
        private static readonly List<EyeHitColliderEntry> ClosedRows = new List<EyeHitColliderEntry>();
        private static long session;
        private static int mask, epochCounter, lastSampleFrame = -1, auditCursor;
        private static string layout;
        private static bool recording, snapshotOpen;

        public static long SessionId => session;
#if UNITY_EDITOR
        public static event Action<long, int, string, int, EyeHitMapOperation, EyeHitColliderEntry[]> EditorBatchObserved;
#endif
        public static int SceneLoadEpoch { get; private set; }
        // A change after this frame's eye sample takes effect on the next frame.
        private static int Boundary => Time.frameCount == lastSampleFrame ? lastSampleFrame + 1 : Time.frameCount;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            SceneManager.sceneLoaded -= SceneLoaded;
            SceneManager.sceneLoaded += SceneLoaded;
            ClearRows();
            Products.Clear();
            session = 0;
            recording = false;
            layout = null;
            SceneLoadEpoch = epochCounter = 0;
            lastSampleFrame = -1;
        }

        private static void SceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (!snapshotOpen || mode != LoadSceneMode.Additive) return;
            foreach (var root in scene.GetRootGameObjects()) TrackHierarchy(root);
        }

        public static void BeginRecording()
        {
            if (recording) return;
            recording = true;
            Snapshot();
        }

        public static void EndRecording()
        {
            CloseSnapshot();
            recording = false;
        }

        public static void BeginLayoutTransition()
        {
            CloseSnapshot();
            SceneLoadEpoch = 0;
        }

        public static void ApplyLayout(string layoutId)
        {
            if (string.IsNullOrEmpty(layoutId)) throw new ArgumentException("Missing confirmed layout ID.", nameof(layoutId));
            CloseSnapshot();
            layout = layoutId;
            SceneLoadEpoch = checked(++epochCounter);
            Snapshot();
        }

        public static void CancelLayoutTransition()
        {
            if (SceneLoadEpoch == 0 && !string.IsNullOrEmpty(layout)) ApplyLayout(layout);
        }

        internal static void BeginEyeSession(long id, int layerMask)
        {
            CloseSnapshot();
            session = id;
            mask = layerMask;
            lastSampleFrame = -1;
            Snapshot();
        }

        internal static void EndEyeSession(long id)
        {
            if (id == 0 || id != session) return;
            CloseSnapshot();
            session = 0;
        }

        internal static int EpochForSample(long id, int layerMask)
        {
            if (session != id) return 0;
            if (layerMask != mask)
            {
                CloseSnapshot();
                mask = layerMask;
                if (SceneLoadEpoch != 0) ApplyLayout(layout);
            }
            return SceneLoadEpoch;
        }

        internal static void FinishSample(long id, int frame)
        {
            if (session != id) return;
            if (snapshotOpen)
            {
                // A third-party script can remove/disable a Collider component while
                // keeping its GameObject alive. There is no Unity lifecycle callback
                // on the sibling in this case. Check a bounded number of hosts and
                // verify the actual hit reference before every hit is published.
                int count = Mathf.Min(2, Owners.Count);
                for (int i = 0; i < count; i++)
                {
                    if (auditCursor >= Owners.Count) auditCursor = 0;
                    var owner = Owners[auditCursor++];
                    if (owner != null && owner.isActiveAndEnabled) Refresh(owner, false);
                }
                FlushChanges(frame);
                if ((frame & 127) == 0) EyeHitColliderTransport.Watermark(session, SceneLoadEpoch, frame);
            }
            lastSampleFrame = frame;
        }

        internal static void ObserveHit(Collider collider, long id, int frame)
        {
            if (!snapshotOpen || id != session || collider == null) return;
            int key = collider.GetInstanceID();
            if (Open.TryGetValue(key, out var previous) && ReferenceEquals(previous.Collider, collider)) return;
            Observe(collider, false);
            FlushChanges(frame);
        }

        // The hot-update Product owns the configured prefab path and authoritative
        // instance ID. ProductDisplayPhysics is attached to the network identity
        // root, so child colliders can resolve the same owner without name matching.
        public static void ProductSpawned(ProductDisplayPhysics root, int productId, string prefabPath)
        {
            if (root == null || !root.IsNetworkSpawnConfirmed || root.ProductId != productId || string.IsNullOrEmpty(prefabPath)) return;
            string sku = Path.GetFileNameWithoutExtension(prefabPath);
            Products[root] = new EyeHitColliderEntry
            {
                productId = productId, objectType = "product", skuKey = sku, productName = EyeProductCatalog.GetName(sku)
            };
            TrackHierarchy(root.gameObject);
        }

        public static void ProductDespawned(ProductDisplayPhysics root)
        {
            if (ReferenceEquals(root, null) || !Products.Remove(root) || root == null) return;
            // A collider may survive one more render before its GameObject is disabled.
            TrackHierarchy(root.gameObject);
        }

        public static void TrackHierarchy(GameObject root)
        {
            if (!snapshotOpen || root == null) return;
            Watch(root);
            foreach (var collider in root.GetComponentsInChildren<Collider>(true)) Observe(collider, true);
            FlushChanges(Boundary);
        }

        public static void NotifyColliderChanged(Collider collider)
        {
            if (!snapshotOpen || collider == null) return;
            Observe(collider, true);
            FlushChanges(Boundary);
        }

        // Use before component-only removal by custom runtime components.
        public static void NotifyColliderRemoving(Collider collider)
        {
            if (!snapshotOpen || collider == null) return;
            int key = collider.GetInstanceID();
            if (Open.TryGetValue(key, out var old) && ReferenceEquals(old.Collider, collider))
                Close(key, old);
            FlushChanges(Boundary);
        }

        private static void Snapshot()
        {
            if (!recording || session == 0 || SceneLoadEpoch == 0) return;
            snapshotOpen = true;
            foreach (var collider in UnityEngine.Object.FindObjectsByType<Collider>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                Observe(collider, false);
            // Unsorted: identity is the collider instance ID, never enumeration order.
            var rows = NewRows.ToArray();
            NewRows.Clear();
            Emit(Boundary, EyeHitMapOperation.Snapshot, rows);
        }

        private static void CloseSnapshot()
        {
            if (snapshotOpen)
                Emit(Boundary, EyeHitMapOperation.EndEpoch, Array.Empty<EyeHitColliderEntry>());
            ClearRows();
        }

        private static void ClearRows()
        {
            snapshotOpen = false;
            foreach (var owner in Owners)
            {
                if (owner == null) continue;
                owner.RegistryIndex = -1;
                owner.Keys.Clear();
            }
            Owners.Clear();
            Open.Clear();
            NewRows.Clear();
            ClosedRows.Clear();
            auditCursor = 0;
        }

        private static bool Included(Collider collider)
        {
            if ((mask & (1 << collider.gameObject.layer)) == 0) return false;
            var scene = collider.gameObject.scene;
            return scene.IsValid() && scene.isLoaded && scene.GetPhysicsScene().Equals(Physics.defaultPhysicsScene);
        }

        private static EyeHitColliderLifetime Watch(GameObject go)
        {
            if (!go.TryGetComponent<EyeHitColliderLifetime>(out var owner))
                owner = go.AddComponent<EyeHitColliderLifetime>();
            if (owner.RegistryIndex < 0)
            {
                owner.RegistryIndex = Owners.Count;
                Owners.Add(owner);
            }
            return owner;
        }

        private static void Observe(Collider collider, bool reclassify)
        {
            if (collider == null) return;
            int key = collider.GetInstanceID();
            bool existing = Open.TryGetValue(key, out var previous);
            if (existing && !ReferenceEquals(collider, previous.Collider))
            {
                Close(key, previous);
                existing = false;
            }
            if (!Included(collider))
            {
                if (existing) Close(key, previous);
                return;
            }
            // Watch inactive/trigger colliders too; create a row only once eligible.
            var owner = existing ? previous.Owner : Watch(collider.gameObject);
            if (!collider.enabled || collider.isTrigger || !collider.gameObject.activeInHierarchy)
            {
                if (existing) Close(key, previous);
                return;
            }
            if (existing && !reclassify) return;
            var row = Describe(collider, key);
            if (existing && previous.Row.productId == row.productId && previous.Row.skuKey == row.skuKey &&
                previous.Row.objectType == row.objectType && previous.Row.productName == row.productName) return;
            if (existing) Close(key, previous);
            Open[key] = new Mapping { Collider = collider, Owner = owner, Row = row };
            owner.Keys.Add(key);
            NewRows.Add(row);
        }

        private static void Close(int key, Mapping mapping)
        {
            Open.Remove(key);
            if (!ReferenceEquals(mapping.Owner, null)) mapping.Owner.Keys.Remove(key);
            ClosedRows.Add(mapping.Row);
        }

        private static EyeHitColliderEntry Describe(Collider collider, int key)
        {
            var product = collider.GetComponentInParent<ProductDisplayPhysics>();
            if (product != null && product.IsNetworkSpawnConfirmed && Products.TryGetValue(product, out var row) && row.productId == product.ProductId)
            {
                row.colliderInstanceId = key;
                return row;
            }
            return new EyeHitColliderEntry
            {
                colliderInstanceId = key, productId = -1, objectType = product == null ? Category(collider) : "unknown",
                skuKey = "", productName = ""
            };
        }

        private static string Category(Collider collider)
        {
            for (var t = collider.transform; t != null; t = t.parent)
            {
                string n = t.name;
                if (n.StartsWith("Shelf", StringComparison.OrdinalIgnoreCase)) return "shelf";
                if (n.StartsWith("Floor", StringComparison.OrdinalIgnoreCase) || n.StartsWith("Ground", StringComparison.OrdinalIgnoreCase)) return "floor";
                if (n.StartsWith("Wall", StringComparison.OrdinalIgnoreCase) || n == "AiErWall") return "wall";
                if (n.IndexOf("Basket", StringComparison.OrdinalIgnoreCase) >= 0) return "basket";
                if (n.StartsWith("Checkout", StringComparison.OrdinalIgnoreCase) || n.StartsWith("CashRegister", StringComparison.OrdinalIgnoreCase)) return "checkout";
                if (n.IndexOf("LeftHand", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("RightHand", StringComparison.OrdinalIgnoreCase) >= 0) return "hand";
            }
            switch (LayerMask.LayerToName(collider.gameObject.layer))
            {
                case "Controller": return "controller";
                case "Player":
                case "MirroredCharacter": return "participant";
                case "Obstacle": return "obstacle";
                default: return "environment";
            }
        }

        internal static void HostEnabled(EyeHitColliderLifetime owner)
        {
            if (!snapshotOpen || owner.RegistryIndex < 0) return;
            Refresh(owner, true);
            FlushChanges(Boundary);
        }

        private static void Refresh(EyeHitColliderLifetime owner, bool reclassify)
        {
            for (int i = owner.Keys.Count - 1; i >= 0; i--)
            {
                int key = owner.Keys[i];
                var mapping = Open[key];
                if (mapping.Collider == null) Close(key, mapping);
            }
            owner.GetComponents(OnObject);
            foreach (var collider in OnObject) Observe(collider, reclassify);
            OnObject.Clear();
        }

        internal static void HostDisabled(EyeHitColliderLifetime owner)
        {
            if (!snapshotOpen || owner.RegistryIndex < 0) return;
            while (owner.Keys.Count != 0)
            {
                int key = owner.Keys[owner.Keys.Count - 1];
                Close(key, Open[key]);
            }
            FlushChanges(Boundary);
        }

        internal static void HostDestroyed(EyeHitColliderLifetime owner)
        {
            int index = owner.RegistryIndex;
            if (index < 0) return;
            HostDisabled(owner);
            int last = Owners.Count - 1;
            var replacement = Owners[last];
            Owners[index] = replacement;
            replacement.RegistryIndex = index;
            Owners.RemoveAt(last);
            owner.RegistryIndex = -1;
        }

        private static void Emit(int frame, EyeHitMapOperation operation, EyeHitColliderEntry[] rows)
        {
#if UNITY_EDITOR
            EditorBatchObserved?.Invoke(session, SceneLoadEpoch, layout, frame, operation, rows);
#endif
            EyeHitColliderTransport.Publish(session, SceneLoadEpoch, layout, frame, operation, rows);
        }

        private static void FlushChanges(int frame)
        {
            if (ClosedRows.Count > 0)
            {
                var rows = ClosedRows.ToArray();
                ClosedRows.Clear();
                Emit(frame, EyeHitMapOperation.Close, rows);
            }
            if (NewRows.Count > 0)
            {
                var rows = NewRows.ToArray();
                NewRows.Clear();
                Emit(frame, EyeHitMapOperation.Open, rows);
            }
        }
    }
}
