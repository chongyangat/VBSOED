#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GameLogic;
using GameMain;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Codex.Editor
{
    public static class CodexEyeHitColliderRegistryValidation
    {
        private const int Layer = 31;
        private const long Session = 91001;
        private sealed class Batch
        {
            internal long Session;
            internal int Epoch, Frame;
            internal EyeHitMapOperation Operation;
            internal EyeHitColliderEntry[] Rows;
        }

        public static void Validate()
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Run this isolated fixture in a batch editor.");
            var root = new GameObject("EyeHitRegistryFixture");
            var batches = new List<Batch>();
            void Collect(long session, int epoch, string layout, int frame, EyeHitMapOperation kind, EyeHitColliderEntry[] rows)
                => batches.Add(new Batch { Session = session, Epoch = epoch, Frame = frame, Operation = kind, Rows = rows });
            EyeHitColliderRegistry.EditorBatchObserved += Collect;
            try
            {
                root.transform.position = new Vector3(900, 850, 800);
                var product = Spawn("arbitrary-unrelated-display-name", root);
                var display = product.AddComponent<ProductDisplayPhysics>();
                display.SetProductId(14);
                var front = Spawn("wrap", product).AddComponent<BoxCollider>();
                var back = Spawn("second collider", product).AddComponent<BoxCollider>();
                back.transform.localPosition = Vector3.right * 2;
                var shelf = Spawn("Shelf_kicg9f_test", root).AddComponent<BoxCollider>();
                shelf.transform.localPosition = Vector3.right * 6;
                var trigger = Spawn("ignored trigger", root).AddComponent<BoxCollider>();
                trigger.isTrigger = true;
                var excluded = Spawn("ignored layer", root).AddComponent<BoxCollider>();
                excluded.gameObject.layer = 2;
                var inactive = Spawn("Floor_TestPooled", root).AddComponent<BoxCollider>();
                inactive.gameObject.SetActive(false);

                display.ConfirmNetworkSpawn();
                EyeHitColliderRegistry.ProductSpawned(display, 14, "Assets/experiment/Aoliao_yuanwei.prefab");
                EyeHitColliderRegistry.ApplyLayout("L1");
                EyeHitColliderRegistry.BeginRecording();
                Require(batches.Count == 0, "No complete snapshot can precede the eye session.");
                Call("BeginEyeSession", Session, 1 << Layer);
                var snapshot = batches.Single(b => b.Operation == EyeHitMapOperation.Snapshot);
                var ids = snapshot.Rows.ToDictionary(r => r.colliderInstanceId);
                foreach (var c in new[] { front, back })
                {
                    var entry = ids[c.GetInstanceID()];
                    Require(entry.productId == 14 && entry.skuKey == "Aoliao_yuanwei" &&
                        entry.productName == "奥利奥原味" && entry.objectType == "product", "Compound SKU identity.");
                }
                Require(ids[shelf.GetInstanceID()].objectType == "shelf" && ids[shelf.GetInstanceID()].productId == -1, "Static shelf.");
                Require(!ids.ContainsKey(trigger.GetInstanceID()) && !ids.ContainsKey(excluded.GetInstanceID()) &&
                    !ids.ContainsKey(inactive.GetInstanceID()), "Trigger, layer and active filters.");
                var provisional = Spawn("same prefab, provisional id", root);
                var pendingDisplay = provisional.AddComponent<ProductDisplayPhysics>();
                pendingDisplay.SetProductId(14);
                var provisionalCollider = provisional.AddComponent<BoxCollider>();
                provisional.transform.localPosition = Vector3.right * 12;
                EyeHitColliderRegistry.TrackHierarchy(provisional);
                Require(batches.Last().Rows.Any(r => r.colliderInstanceId == provisionalCollider.GetInstanceID() &&
                    r.productId == -1 && r.objectType == "unknown"), "Another instance must not inherit cached SKU by ID.");
                pendingDisplay.SetProductId(15);
                pendingDisplay.ConfirmNetworkSpawn();
                EyeHitColliderRegistry.ProductSpawned(pendingDisplay, 15, "Assets/experiment/Aoliao_yuanwei.prefab");
                Require(batches.Last().Rows.Any(r => r.colliderInstanceId == provisionalCollider.GetInstanceID() &&
                    r.productId == 15 && r.skuKey == "Aoliao_yuanwei"), "Mirror SyncVar identity replaces provisional metadata.");
                Physics.SyncTransforms();
                Require(Physics.Raycast(front.bounds.center - Vector3.forward * 2, Vector3.forward, out var hit, 3,
                    1 << Layer, QueryTriggerInteraction.Ignore) && hit.collider == front, "Real physics hit.");
                Call("ObserveHit", front, Session, Time.frameCount);
                Call("FinishSample", Session, Time.frameCount);
                int changeFrame = Time.frameCount + 1;
                int old = front.GetInstanceID();
                EyeHitColliderRegistry.NotifyColliderRemoving(front);
                Object.DestroyImmediate(front);
                var rebuilt = product.transform.GetChild(0).gameObject.AddComponent<BoxCollider>();
                EyeHitColliderRegistry.NotifyColliderChanged(rebuilt);
                Require(batches.Any(b => b.Operation == EyeHitMapOperation.Close && b.Frame == changeFrame &&
                    b.Rows.Any(r => r.colliderInstanceId == old)), "Close after this frame's sampled hit.");
                Require(batches.Any(b => b.Operation == EyeHitMapOperation.Open && b.Frame == changeFrame &&
                    b.Rows.Any(r => r.colliderInstanceId == rebuilt.GetInstanceID() && r.productId == 14)), "Open replacement.");
                inactive.gameObject.SetActive(true);
                // Edit-mode callbacks vary by Unity version. This is also the explicit
                // component/layer change entry point used by runtime physics controls.
                EyeHitColliderRegistry.NotifyColliderChanged(inactive);
                Require(batches.Any(b => b.Operation == EyeHitMapOperation.Open &&
                    b.Rows.Any(r => r.colliderInstanceId == inactive.GetInstanceID() && r.objectType == "floor")), "Eligible pooled collider.");
                EyeHitColliderRegistry.BeginLayoutTransition();
                Require(EyeHitColliderRegistry.SceneLoadEpoch == 0, "Transition sample must be unassigned.");
                EyeHitColliderRegistry.ApplyLayout("L1");
                var second = batches.Last();
                Require(second.Operation == EyeHitMapOperation.Snapshot && second.Epoch > snapshot.Epoch &&
                    second.Frame == changeFrame && second.Rows.Any(r => r.colliderInstanceId == rebuilt.GetInstanceID() && r.productId == 14), "Same-layout reload boundary.");
                Call("BeginEyeSession", Session + 1, 1 << Layer);
                Require(batches.Last().Session == Session + 1 && batches.Last().Epoch == second.Epoch &&
                    batches.Last().Operation == EyeHitMapOperation.Snapshot, "Independent session snapshot.");
                var late = Spawn("Unannounced plugin object", root).AddComponent<SphereCollider>();
                int lateId = late.GetInstanceID();
                Call("ObserveHit", late, Session + 1, Time.frameCount);
                Require(batches.Last().Operation == EyeHitMapOperation.Open &&
                    batches.Last().Rows.Any(r => r.colliderInstanceId == lateId), "First-hit discovery.");
                Object.DestroyImmediate(late); // GameObject survives; sibling OnDestroy will not fire.
                for (int i = 0; i < 32; i++) Call("FinishSample", Session + 1, Time.frameCount);
                Require(batches.Any(b => b.Operation == EyeHitMapOperation.Close && b.Rows.Any(r => r.colliderInstanceId == lateId)),
                    "Unannounced component-only destruction is detected.");
                EyeHitColliderRegistry.EndRecording();
                Require(batches.Last().Operation == EyeHitMapOperation.EndEpoch, "Stop closes the final epoch.");
                Debug.Log("[EyeHitColliderRegistryValidation] PASS real ray, compound SKU, static scene, filters, " +
                    "component recreation, frame boundary, pooling, repeated layout and sender restart.");
            }
            finally
            {
                EyeHitColliderRegistry.EndRecording();
                Call("EndEyeSession", Session + 1);
                EyeHitColliderRegistry.EditorBatchObserved -= Collect;
                foreach (var owner in root.GetComponentsInChildren<ProductDisplayPhysics>(true))
                    EyeHitColliderRegistry.ProductDespawned(owner);
                Object.DestroyImmediate(root);
            }
        }

        private static GameObject Spawn(string name, GameObject parent)
        {
            var go = new GameObject(name) { layer = Layer };
            go.transform.SetParent(parent.transform, false);
            return go;
        }

        private static void Call(string method, params object[] args)
            => typeof(EyeHitColliderRegistry).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, args);

        private static void Require(bool ok, string condition)
        {
            if (!ok) throw new InvalidOperationException("[EyeHitColliderRegistryValidation] " + condition);
        }
    }
}
#endif
