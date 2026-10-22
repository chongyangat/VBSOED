# Product display lifecycle regression

Run from the acquisition project root, without starting or stopping Unity:

```powershell
dotnet run --project Tools/ProductDisplayPhysicsSmoke/ProductDisplayPhysicsSmoke.csproj --configuration Release
```

The host links the shipped `ProductDisplayPhysics`,
`ProductLayoutInteractionGuard`, and `Product` sources, plus the installed Meta
Interaction SDK 72 `RigidbodyKinematicLocker` implementation. It never modifies
production code, scenes, participant recordings, or a running Quest session.
Build output remains in this tool's ignored `bin`/`obj` folders.

Eleven deterministic scenarios exercise the initialization/interaction boundary:

- Protection is already active before Mirror calls the delayed `OnStartClient`.
- Network readiness and layout transaction release are both required, regardless
  of which happens first.
- Nested layout guards can release in either order; repeated disposal is safe.
- Repeated preparation and late/repeated network callbacks do not duplicate a
  lock or freeze a product after it has already been picked up.
- The SDK's lock survives display-lock release on selection; the last hand's
  release restores the original kinematic state and preserves gravity and
  collision settings.
- Deactivation/reactivation and network stop release/reacquire only the locks
  appropriate to that lifecycle; pre-disabled interactables stay disabled.
- Held products reject a layout transaction.
- A Product on a prefab child stays guarded, both with and without a parent
  NetworkIdentity. With an identity, the display component covers the root.

`Stubs.cs` supplies a small deterministic Unity object/component hierarchy and
explicit lifecycle callbacks. Its Grabbable raises events in the order observed
in the installed SDK's `PointableElementUpdated`: SDK lock first, notification
second. The SDK lock itself is the actual source, not a test reimplementation.
This does **not** simulate PhysX, Mirror's transport, actual hand tracking, or
the complete SDK state machine. Native Unity compilation and Quest interaction
tests remain required for those surfaces.
