using GameLogic;
using GameMain;
using Oculus.Interaction;
using Oculus.Interaction.Input;
using UnityEngine;

int passed = 0, failed = 0;
Check("spawn locks before delayed OnStartClient and prevents interaction", () =>
{
    var f = Fixture();
    f.Product.PrepareNetworkDisplay();
    Require(f.Body.isKinematic && f.Body.IsLocked() && !f.Interactable.enabled, "protected before network ready");
    f.Product.OnStartClient();
    Require(f.Body.isKinematic && f.Interactable.enabled, "network opens interaction while display lock remains");
    Require(f.Grab.SubscriberCount == 1, "late start does not duplicate event subscription");
});
Check("collider owner is bound only after Mirror supplies the instance ID", () =>
{
    var f = Fixture();
    f.Product.Setup(16, 0);
    f.Product.PrepareNetworkDisplay();
    Require(EyeHitColliderRegistry.Owner == null, "provisional spawn handler ID is never registered");
    f.Product.Setup(14, 0); // Incoming SyncVar supersedes the shared prefab factory's provisional ID.
    f.Product.OnStartClient();
    Require(EyeHitColliderRegistry.Owner == f.Root.GetComponent<ProductDisplayPhysics>() &&
        EyeHitColliderRegistry.ConfirmedId == 14, "confirmed network root and copy ID registered");
    f.Product.OnStopClient();
    Require(EyeHitColliderRegistry.Owner == null, "network removal expires the cached owner");
});
Check("layout releases before network, network confirmation is still required", () =>
{
    var f = Fixture(); f.Product.PrepareNetworkDisplay();
    var gate = new ProductLayoutInteractionGuard(); Require(gate.TryAdd(f.Root, true), "gate acquired");
    gate.Dispose(); Require(!f.Interactable.enabled, "layout release alone cannot enable");
    f.Product.OnStartClient(); Require(f.Interactable.enabled, "network completion enables");
});
Check("network confirms before layout, layout release is still required", () =>
{
    var f = Fixture(); f.Product.PrepareNetworkDisplay();
    var gate = new ProductLayoutInteractionGuard(); Require(gate.TryAdd(f.Root, true), "gate acquired");
    f.Product.OnStartClient(); Require(!f.Interactable.enabled, "network confirmation alone cannot enable");
    gate.Dispose(); Require(f.Interactable.enabled, "layout completion enables");
});
Check("independent layout gates release in either order and dispose is idempotent", () =>
{
    foreach (bool reverse in new[] { false, true })
    {
        var f = Fixture(); f.Product.OnStartClient();
        var a = new ProductLayoutInteractionGuard(); var b = new ProductLayoutInteractionGuard();
        Require(a.TryAdd(f.Root) && b.TryAdd(f.Root), "nested gates acquire");
        var first = reverse ? b : a; var last = reverse ? a : b;
        first.Dispose(); first.Dispose(); Require(!f.Interactable.enabled, "remaining gate retains lock");
        last.Dispose(); Require(f.Interactable.enabled, "final release enables");
    }
});
Check("SDK lock survives display handoff and duplicate initialization never resurrects it", () =>
{
    foreach (bool originalKinematic in new[] { false, true })
    foreach (bool gravity in new[] { false, true })
    {
        var f = Fixture(); f.Body.isKinematic = originalKinematic; f.Body.useGravity = gravity;
        f.Product.PrepareNetworkDisplay(); f.Product.OnStartClient();
        Require(f.Grab.Body == f.Body, "optional SDK rigidbody injected");
        f.Grab.Select(); Require(f.Body.isKinematic && f.Body.IsLocked(), "SDK owns lock after Select");
        f.Product.PrepareNetworkDisplay(); f.Product.OnStartClient();
        Require(f.Grab.SubscriberCount == 1, "duplicate startup is harmless even after grab");
        f.Grab.Release();
        Require(!f.Body.IsLocked() && f.Body.isKinematic == originalKinematic && f.Body.useGravity == gravity && f.Body.detectCollisions,
            "original physics restored on release without stale display lock");
        f.Product.PrepareNetworkDisplay(); Require(!f.Body.IsLocked(), "released product never becomes display stock again");
    }
});
Check("disable and re-enable untouched product restores one lock and pending gates", () =>
{
    var f = Fixture(); f.Product.PrepareNetworkDisplay();
    var gate = new ProductLayoutInteractionGuard(); Require(gate.TryAdd(f.Root, true), "gate acquired");
    f.Root.SetActive(false); Require(!f.Body.IsLocked() && !f.Body.isKinematic, "disable releases own physics lock");
    f.Root.SetActive(true); Require(f.Body.IsLocked() && !f.Interactable.enabled && f.Grab.SubscriberCount == 1, "enable restores exactly one protection");
    f.Product.OnStartClient(); Require(!f.Interactable.enabled, "layout gate survives activation");
    gate.Dispose(); Require(f.Interactable.enabled, "release after re-enable");
});
Check("network stop releases state and later guard disposal cannot reacquire it", () =>
{
    var f = Fixture(); f.Product.OnStartClient();
    var gate = new ProductLayoutInteractionGuard(); Require(gate.TryAdd(f.Root), "gate acquired");
    f.Product.OnStopClient(); gate.Dispose();
    Require(!f.Body.IsLocked() && !f.Body.isKinematic && f.Grab.SubscriberCount == 0, "stopped display is fully torn down");
});
Check("pre-disabled interactables remain disabled after both gates release", () =>
{
    var f = Fixture(); f.Interactable.enabled = false;
    f.Product.PrepareNetworkDisplay();
    using var gate = new ProductLayoutInteractionGuard(); Require(gate.TryAdd(f.Root, true), "gate acquired");
    f.Product.OnStartClient(); gate.Dispose();
    Require(!f.Interactable.enabled && f.Body.IsLocked(), "pre-existing disabled state is preserved");
});
Check("two hands retain the SDK lock until the last unselect", () =>
{
    var f = Fixture(); f.Product.OnStartClient();
    f.Grab.Select(); f.Grab.Select(); f.Grab.Release();
    Require(f.Body.IsLocked() && f.Body.isKinematic, "first release cannot unlock the other hand");
    f.Grab.Release(); Require(!f.Body.IsLocked() && !f.Body.isKinematic, "last release restores dynamic body");
});
Check("already selected product rejects layout transaction", () =>
{
    var f = Fixture(); f.Product.OnStartClient(); f.Grab.Select();
    using var gate = new ProductLayoutInteractionGuard();
    Require(!gate.TryAdd(f.Root) && f.Interactable.enabled, "held product cannot enter reset gate");
    f.Grab.Release(PointerEventType.Cancel); Require(!f.Body.IsLocked(), "SDK cancel releases normally");
});
Check("nested Product component remains layout-gated when network starts", () =>
{
    foreach (bool hasIdentity in new[] { false, true })
    {
        var f = Fixture(nested: true); if (hasIdentity) f.Root.AddComponent<Mirror.NetworkIdentity>();
        f.Product.PrepareNetworkDisplay();
        if (hasIdentity) Require(f.Root.GetComponent<ProductDisplayPhysics>() != null, "display covers the network root");
        var gate = new ProductLayoutInteractionGuard(); Require(gate.TryAdd(f.Root, true), "gate acquired on prefab root");
        f.Product.OnStartClient(); Require(!f.Interactable.enabled, "child display cannot bypass root layout transaction");
        gate.Dispose(); Require(f.Interactable.enabled, "child re-enables only after release");
    }
});
Check("stable selection keeps the actual hand and raw onset; overlapping hands never share dwell", () =>
{
    using var tasks = new TaskSystem();
    var f = Fixture(); f.Product.OnStartClient();
    var left = Hand(Handedness.Left, f.Interactable);
    var right = Hand(Handedness.Right, f.Interactable);
    tasks.Tick(0.010); f.Grab.Select(11, left);
    tasks.Tick(0.080); f.Grab.Select(22, right);
    tasks.Tick(0.090); f.Grab.Release(PointerEventType.Unselect, 11);
    tasks.Tick(0.175);
    Require(tasks.Reports.Count == 0, "right hand has held only 95 ms");
    tasks.Tick(0.185); tasks.Tick(0.300);
    Require(tasks.Reports.Single() == ("round-A", 500, 132, "right", 0.080, 0.185),
        "first observed stable right hold keeps its own start and confirmation times");
    Require(tasks.Raw.SequenceEqual(new[] { (132, "left", 0.010, false), (132, "right", 0.080, false),
        (132, "left", 0.010, true) }), "a short selection and release remain independently auditable");
});
Check("wrong product, cancel, pause and disabled stock cannot qualify; reactivated stock can be regrabbed", () =>
{
    using var tasks = new TaskSystem();
    var wrong = Fixture(id: 10); wrong.Product.OnStartClient(); wrong.Grab.Select();
    var f = Fixture(); f.Product.OnStartClient();
    f.Grab.Select(); tasks.Tick(0.050); f.Grab.Release(PointerEventType.Cancel);
    tasks.Tick(1); f.Grab.Select(); tasks.OnApplicationPause(true); tasks.Tick(2); f.Grab.Release();
    tasks.Tick(3); f.Grab.Select(); f.Root.SetActive(false); tasks.Tick(4); f.Grab.Release();
    Require(tasks.Reports.Count == 0, "no eligible continuous target hold");
    Require(tasks.Raw.All(mark => mark.id == 132) && tasks.Raw.Count(mark => mark.ended) == 3,
        "wrong SKU is filtered; cancel, pause and disable each close a raw selection");
    f.Root.SetActive(true);
    var left = Hand(Handedness.Left, f.Interactable);
    f.Grab.Select(31, left); tasks.Tick(4.110);
    Require(tasks.Reports.Single() == ("round-A", 500, 132, "left", 4.0, 4.110),
        "reactivation restores observability without relocking the product");
});
Check("independent target copies preserve the cue at selection and label unrecognized hands unknown", () =>
{
    using var tasks = new TaskSystem();
    var a = Fixture(); var b = Fixture(id: 133); a.Product.OnStartClient(); b.Product.OnStartClient();
    a.Grab.Select(42); tasks.Tick(0.032); b.Grab.Select(54); a.Grab.Release(PointerEventType.Cancel, 42);
    tasks.Token = "round-B"; tasks.TaskId = 501; tasks.Tick(0.150);
    Require(tasks.Reports.Single() == ("round-A", 500, 133, "unknown", 0.032, 0.150),
        "only surviving copy confirms and it is never rebound to a newer task");
});
Check("normal release after 100 ms confirms a hold between frame observations; cancel cannot", () =>
{
    using var tasks = new TaskSystem();
    var f = Fixture(); f.Product.OnStartClient();
    f.Grab.Select(1); Time.realtimeSinceStartupAsDouble = 0.125; f.Grab.Release(PointerEventType.Cancel, 1);
    f.Grab.Select(2, Hand(Handedness.Left, f.Interactable));
    Time.realtimeSinceStartupAsDouble = 0.228; f.Grab.Release(PointerEventType.Unselect, 2);
    tasks.Tick(1);
    Require(tasks.Reports.Single() == ("round-A", 500, 132, "left", 0.125, 0.228),
        "normal release confirms at its observation; a prior canceled selection stays missing");
});
Check("basket uses its admission sample for the qualification threshold and confirmation stamp", () =>
{
    using var tasks = new TaskSystem();
    var f = Fixture(); f.Product.OnStartClient(); f.Grab.Select();
    // Make callback execution visibly later than either acquisition sample.
    Time.realtimeSinceStartupAsDouble = 0.500;
    tasks.ConfirmAtAdmission(0.097);
    Require(tasks.Reports.Count == 0, "a post-admission clock read must not turn a short hold into a valid one");
    tasks.ConfirmAtAdmission(0.105);
    Require(tasks.Reports.Single().confirmation == 0.105, "same observation yields tG == tB despite writer delay");
});
Console.WriteLine($"Product display lifecycle and stable grabs: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;

void Check(string name, Action body)
{
    try { body(); passed++; Console.WriteLine("PASS: " + name); }
    catch (Exception error) { failed++; Console.WriteLine("FAIL: " + name + ": " + error.Message); }
}
static void Require(bool condition, string detail) { if (!condition) throw new InvalidOperationException(detail); }
static TouchHandGrabInteractor Hand(Handedness side, TestInteractable target)
{
    var root = new GameObject(side.ToString());
    root.AddComponent<HandRef>().Handedness = side;
    var interactor = root.AddComponent<TouchHandGrabInteractor>();
    interactor.State = InteractorState.Select;
    interactor.SelectedInteractable = target;
    return interactor;
}
static (GameObject Root, Product Product, Rigidbody Body, Grabbable Grab, TestInteractable Interactable) Fixture(bool nested = false, int id = 132)
{
    var root = new GameObject("Yellow bag fixture");
    var content = root;
    if (nested) { content = new GameObject("Product content"); content.transform.SetParent(root.transform); }
    var body = content.AddComponent<Rigidbody>();
    var grab = content.AddComponent<Grabbable>();
    var interactable = content.AddComponent<TestInteractable>();
    var product = content.AddComponent<Product>(); product.Setup(id, 1f);
    return (root, product, body, grab, interactable);
}
