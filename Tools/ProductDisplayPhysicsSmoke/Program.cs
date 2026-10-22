using GameLogic;
using GameMain;
using Oculus.Interaction;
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
Console.WriteLine($"Product display lifecycle: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;

void Check(string name, Action body)
{
    try { body(); passed++; Console.WriteLine("PASS: " + name); }
    catch (Exception error) { failed++; Console.WriteLine("FAIL: " + name + ": " + error.Message); }
}
static void Require(bool condition, string detail) { if (!condition) throw new InvalidOperationException(detail); }
static (GameObject Root, Product Product, Rigidbody Body, Grabbable Grab, TestInteractable Interactable) Fixture(bool nested = false)
{
    var root = new GameObject("Yellow bag fixture");
    var content = root;
    if (nested) { content = new GameObject("Product content"); content.transform.SetParent(root.transform); }
    var body = content.AddComponent<Rigidbody>();
    var grab = content.AddComponent<Grabbable>();
    var interactable = content.AddComponent<TestInteractable>();
    var product = content.AddComponent<Product>(); product.Setup(132, 1f);
    return (root, product, body, grab, interactable);
}
