#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using GameMain;
using Oculus.Interaction;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Codex.Editor
{
    /// <summary>
    /// Real Unity/Meta component regression in disposable preview scenes. This
    /// exercises SDK pointer events and kinematic locks, not hand sensor input,
    /// network transport, rendered scenes or a physics simulation over time.
    /// </summary>
    public static class CodexProductPhysicsValidation
    {
        private static int s_Checks;

        public static void ValidateAndCompileActiveTarget()
        {
            Validate();
            CodexFixedProductLayoutValidation.ValidateAndCompileActiveTarget();
        }

        [MenuItem("Tools/Codex/Validate Product Display Physics")]
        public static void Validate()
        {
            Require(!EditorApplication.isPlayingOrWillChangePlaymode,
                "Run this validation in Edit Mode with no Play transition pending.");
            s_Checks = 0;
            var errors = new List<string>();
            Application.LogCallback onLog = (message, trace, type) =>
            {
                if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                    errors.Add(message);
            };
            Application.logMessageReceived += onLog;
            try
            {
                ValidateSpawnGate(true);
                ValidateSpawnGate(false);
                ValidateSingleHandAndMissingBody();
                ValidateTwoHands(false);
                ValidateTwoHands(true);
                ValidateCancel();
                ValidateUnselectedCleanup(false);
                ValidateUnselectedCleanup(true);
                ValidateOriginallyKinematic();
                ValidateRecoveryOverrideCleanup("StopHandSampling");
                ValidateRecoveryOverrideCleanup("OnDisable");
                Require(errors.Count == 0, "Unity/Meta reported errors: " + string.Join(" | ", errors));
                string directory = Path.GetFullPath("Build/ProductPhysicsValidation");
                Directory.CreateDirectory(directory);
                string summary = "PASS: " + s_Checks + " assertions; real Unity Rigidbody/Collider, Meta Grabbable/GrabInteractable/"
                    + "RigidbodyKinematicLocker, ProductDisplayPhysics and ProductLayoutInteractionGuard.";
                File.WriteAllLines(Path.Combine(directory, "validation.txt"), new[]
                {
                    summary, "UTC: " + DateTime.UtcNow.ToString("O"),
                    "Isolated preview scenes; no Play Mode, scene save, hand-tracking input or network simulation."
                });
                Debug.Log("[ProductPhysicsValidation] " + summary);
            }
            finally
            {
                Application.logMessageReceived -= onLog;
            }
        }

        private static void ValidateSpawnGate(bool confirmNetworkFirst)
        {
            using (var f = new Fixture())
            {
                f.Display.BeginDisplay();
                Require(f.Body.isKinematic && f.Body.IsLocked(), "BeginDisplay did not immediately protect the body.");
                Require(!f.Interactable.enabled, "BeginDisplay left the interaction entry enabled.");
                for (int i = 0; i < 4; i++) f.Display.BeginDisplay();
                using (var guard = new ProductLayoutInteractionGuard())
                {
                    Require(guard.TryAdd(f.Root, true), "Unselected object rejected its layout guard.");
                    if (confirmNetworkFirst)
                    {
                        f.Display.ConfirmNetworkSpawn();
                        Require(!f.Interactable.enabled, "Network acknowledgement bypassed the layout gate.");
                    }
                    else
                    {
                        guard.Dispose();
                        Require(!f.Interactable.enabled, "Layout release bypassed the network gate.");
                        f.Display.ConfirmNetworkSpawn();
                    }
                }
                Require(f.Interactable.enabled, "Both completed gates did not restore interaction.");
                Require(!f.InitiallyDisabled.enabled, "A pre-disabled interaction entry was incorrectly enabled.");
                Require(f.Body.isKinematic, "Confirmation released ungrabbed shelf stock.");
                f.Display.EndDisplay();
                f.Display.EndDisplay();
                f.RequireRestored("Repeated Begin/End must leave no extra display lock");
            }
        }

        private static void ValidateSingleHandAndMissingBody()
        {
            using (var f = new Fixture(deferGrabbableStart: true))
            {
                // Emulates legacy prefabs with an empty optional Rigidbody slot.
                // BeginDisplay must bind it before the SDK's real Start runs.
                f.Display.BeginDisplay();
                f.StartGrabbable();
                f.Display.ConfirmNetworkSpawn();
                f.Select(11);
                Require(f.Display.HasBeenGrabbed && f.Grab.SelectingPointsCount == 1 && f.Body.isKinematic,
                    "First SDK Select did not transfer the display lock to the grab lock.");
                using (var guard = new ProductLayoutInteractionGuard())
                {
                    Require(!guard.TryAdd(f.Root, true), "Layout guard accepted a selected product.");
                    Require(f.Interactable.enabled && f.Grab.SelectingPointsCount == 1,
                        "Rejected layout request disrupted the live grab.");
                }
                for (int i = 0; i < 4; i++) f.Display.BeginDisplay();
                f.Display.ConfirmNetworkSpawn();
                Require(f.Display.HasBeenGrabbed, "Repeated spawn callbacks reset the grabbed state.");
                f.Send(11, PointerEventType.Unselect);
                f.RequireRestored("Single-hand release after repeated BeginDisplay");
                f.Select(12);
                Require(f.Body.isKinematic, "A second grab did not acquire its SDK lock.");
                f.Send(12, PointerEventType.Unselect);
                f.RequireRestored("Second single-hand release");
            }
        }

        private static void ValidateTwoHands(bool transfer)
        {
            using (var f = new Fixture())
            {
                f.Grab.TransferOnSecondSelection = transfer;
                f.Display.BeginDisplay();
                f.Display.ConfirmNetworkSpawn();
                f.Select(21);
                f.Select(22);
                Require(f.Body.isKinematic && f.Grab.SelectingPointsCount == (transfer ? 1 : 2),
                    "SDK two-hand selection/transfer state was not preserved.");
                if (!transfer)
                {
                    f.Send(21, PointerEventType.Unselect);
                    Require(f.Body.isKinematic && f.Body.IsLocked() && f.Grab.SelectingPointsCount == 1,
                        "Releasing the first hand released the remaining hand's lock.");
                }
                f.Send(22, PointerEventType.Unselect);
                f.RequireRestored(transfer ? "SDK transfer-on-second-selection release" : "Final two-hand release");
            }
        }

        private static void ValidateCancel()
        {
            using (var f = new Fixture())
            {
                f.Display.BeginDisplay();
                f.Display.ConfirmNetworkSpawn();
                f.Select(31);
                f.Send(31, PointerEventType.Cancel);
                f.RequireRestored("SDK cancellation");
            }
        }

        private static void ValidateUnselectedCleanup(bool disable)
        {
            using (var f = new Fixture())
            {
                f.Display.BeginDisplay();
                if (disable)
                {
                    f.Display.enabled = false;
                    // These non-ExecuteAlways behaviours do not receive a normal
                    // play lifecycle in Edit Mode. Invoke the real callback only.
                    InvokeLifecycle(f.Display, "OnDisable");
                }
                else f.Display.EndDisplay();
                Require(f.Interactable.enabled && !f.InitiallyDisabled.enabled,
                    "Cleanup did not restore the original interaction enable states.");
                f.RequireRestored(disable ? "Unselected OnDisable" : "Unselected EndDisplay");
            }
        }

        private static void ValidateOriginallyKinematic()
        {
            using (var f = new Fixture(initiallyKinematic: true))
            {
                f.Display.BeginDisplay();
                f.Display.ConfirmNetworkSpawn();
                f.Select(41);
                // Cancel exercises final lock release without asking the SDK to
                // apply throw velocities to an originally kinematic body.
                f.Send(41, PointerEventType.Cancel);
                f.RequireRestored("Originally kinematic body");
            }
        }

        private static void ValidateRecoveryOverrideCleanup(string callback)
        {
            Scene scene = EditorSceneManager.NewPreviewScene();
            var root = new GameObject("ProductRecoveryOverrideValidation") { hideFlags = HideFlags.HideAndDontSave };
            SceneManager.MoveGameObjectToScene(root, scene);
            root.SetActive(false);
            try
            {
                // No hand sensor dependencies are initialized: the regression is
                // ownership cleanup after SDK Disable has already left Select.
                var interactor = root.AddComponent<TouchHandGrabInteractor>();
                var recovery = root.AddComponent<ProductTouchGrabReleaseRecovery>();
                Require(interactor.State != InteractorState.Select, "Cleanup fixture must have left Select.");
                FieldInfo sdkOverride = FindField(interactor.GetType(), "_computeShouldUnselectOverride");
                FieldInfo adapterInteractor = FindField(recovery.GetType(), "m_Interactor");
                FieldInfo adapterOwnsOverride = FindField(recovery.GetType(), "m_OwnsPendingOverride");
                adapterInteractor.SetValue(recovery, interactor);
                adapterOwnsOverride.SetValue(recovery, true);
                interactor.SetComputeShouldUnselectOverride(() => true, true);
                Require(sdkOverride.GetValue(interactor) != null, "SDK override was not installed through its public API.");
                InvokeLifecycle(recovery, callback);
                Require(sdkOverride.GetValue(interactor) == null,
                    callback + " left an owned SDK unselect override pending after leaving Select.");
                Require(!(bool)adapterOwnsOverride.GetValue(recovery), callback + " retained adapter override ownership.");

                // A different caller's override must not be cleared when this
                // adapter does not own a pending release request.
                interactor.SetComputeShouldUnselectOverride(() => true, true);
                object unrelatedOverride = sdkOverride.GetValue(interactor);
                InvokeLifecycle(recovery, callback);
                Require(ReferenceEquals(sdkOverride.GetValue(interactor), unrelatedOverride),
                    callback + " cleared an override that the adapter did not own.");
                interactor.ClearComputeShouldUnselectOverride();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        private static FieldInfo FindField(Type type, string name)
        {
            for (Type current = type; current != null; current = current.BaseType)
            {
                FieldInfo field = current.GetField(name,
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly);
                if (field != null) return field;
            }
            throw new InvalidOperationException("[ProductPhysicsValidation] Missing field: " + type.Name + "." + name);
        }

        private sealed class Fixture : IDisposable
        {
            private readonly Scene m_Scene;
            private readonly bool m_InitiallyKinematic;
            private bool m_GrabStarted;
            private float m_Time;
            public readonly GameObject Root;
            public readonly Rigidbody Body;
            public readonly BoxCollider Collider;
            public readonly Grabbable Grab;
            public readonly GrabInteractable Interactable;
            public readonly GrabInteractable InitiallyDisabled;
            public readonly ProductDisplayPhysics Display;

            public Fixture(bool initiallyKinematic = false, bool deferGrabbableStart = false)
            {
                m_InitiallyKinematic = initiallyKinematic;
                m_Scene = EditorSceneManager.NewPreviewScene();
                Root = new GameObject("ProductPhysicsValidation") { hideFlags = HideFlags.HideAndDontSave };
                SceneManager.MoveGameObjectToScene(Root, m_Scene);
                Body = Root.AddComponent<Rigidbody>();
                Body.isKinematic = initiallyKinematic;
                Body.mass = 1.7f;
                Body.useGravity = true;
                Body.constraints = RigidbodyConstraints.FreezeRotationX;
                Body.interpolation = RigidbodyInterpolation.Interpolate;
                Body.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
                Collider = Root.AddComponent<BoxCollider>();
                // In Edit Mode the SDK's dynamically added locker would not get
                // Awake automatically. Pre-create it and run only that lifecycle.
                InvokeLifecycle(Root.AddComponent<RigidbodyKinematicLocker>(), "Awake");
                Grab = Root.AddComponent<Grabbable>();
                Grab.InjectOptionalRigidbody(deferGrabbableStart ? null : Body);
                Grab.SetTimeProvider(() => m_Time);
                InvokeLifecycle(Grab, "Awake");
                if (!deferGrabbableStart) StartGrabbable();
                Interactable = CreateInteractable();
                InitiallyDisabled = CreateInteractable();
                InitiallyDisabled.Disable();
                InitiallyDisabled.enabled = false;
                Display = Root.AddComponent<ProductDisplayPhysics>();
                Display.SetProductId(132);
            }

            private GrabInteractable CreateInteractable()
            {
                var entry = Root.AddComponent<GrabInteractable>();
                entry.InjectRigidbody(Body);
                entry.InjectOptionalPointableElement(Grab);
                InvokeLifecycle(entry, "Awake");
                // Keep this real interaction entry in its pre-Start phase, as
                // when SpawnHandler applies the gate. GrabInteractable.Start
                // registers runtime collision broadcasters whose cleanup uses
                // deferred Destroy, unsupported by an Edit Mode validation.
                // Grabbable and the actual kinematic locker ARE fully started;
                // selection/release below uses their real SDK implementation.
                return entry;
            }

            public void StartGrabbable()
            {
                Require(!m_GrabStarted, "Fixture attempted to start Grabbable twice.");
                InvokeLifecycle(Grab, "Start");
                m_GrabStarted = true;
            }

            public void Select(int id)
            {
                Send(id, PointerEventType.Hover);
                Send(id, PointerEventType.Select);
            }

            public void Send(int id, PointerEventType type)
            {
                m_Time += 0.02f;
                Grab.ProcessPointerEvent(new PointerEvent(id, type,
                    new Pose(new Vector3(id % 2 == 0 ? 0.1f : -0.1f, 0f, 0f), Quaternion.identity)));
            }

            public void RequireRestored(string context)
            {
                Require(Grab.SelectingPointsCount == 0, context + ": selected points remain.");
                Require(!Body.IsLocked(), context + ": SDK kinematic lock remains.");
                Require(Body.isKinematic == m_InitiallyKinematic, context + ": original kinematic state not restored.");
                Require(Body.useGravity && Body.detectCollisions && Collider.enabled && !Collider.isTrigger,
                    context + ": collision/gravity settings changed.");
                Require(Body.mass == 1.7f && Body.constraints == RigidbodyConstraints.FreezeRotationX
                    && Body.interpolation == RigidbodyInterpolation.Interpolate
                    && Body.collisionDetectionMode == CollisionDetectionMode.ContinuousSpeculative,
                    context + ": original body properties changed.");
            }

            public void Dispose()
            {
                try
                {
                    if (Grab != null && m_GrabStarted) InvokeLifecycle(Grab, "OnDisable");
                    if (Display != null) Display.EndDisplay();
                    if (Interactable != null) Interactable.Disable();
                    if (InitiallyDisabled != null) InitiallyDisabled.Disable();
                    if (Grab != null) InvokeLifecycle(Grab, "OnDestroy");
                }
                finally
                {
                    if (Root != null) UnityEngine.Object.DestroyImmediate(Root);
                    if (m_Scene.IsValid()) EditorSceneManager.ClosePreviewScene(m_Scene);
                }
            }
        }

        private static void InvokeLifecycle(MonoBehaviour component, string name)
        {
            MethodInfo method = component.GetType().GetMethod(name,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            Require(method != null, "Missing lifecycle method: " + component.GetType().Name + "." + name);
            method.Invoke(component, null);
        }

        private static void Require(bool condition, string message)
        {
            s_Checks++;
            if (!condition) throw new InvalidOperationException("[ProductPhysicsValidation] " + message);
        }
    }
}
#endif
