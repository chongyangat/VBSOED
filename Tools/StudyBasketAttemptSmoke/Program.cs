using System;
using System.Linq;
using System.Reflection;
using GameLogic;
using VBSOED;

#if MANAGER_SERVER
#error This fixture must compile the Quest ShoppingBasket branch without MANAGER_SERVER.
#endif

internal static class Program
{
    private static int Main()
    {
        var cases = new (string Name, Action Test)[]
        {
            ("correct and wrong products use the same automatic basket request", CorrectAndWrongUseUnifiedEntry),
            ("unscanned items cannot submit or stick in the basket", ScanRequired),
            ("scan stores task and round context; stale entry cannot rebind", StaleScanContext),
            ("basket stages before request and synchronous acknowledgement leaves it clear", ImmediateAcknowledgement),
            ("pending request rejection rolls back the staged basket reference", PendingRejection),
            ("used SKU rejection rolls back without occupying or locking the next cue", UsedProductRejection),
            ("ordered-study exits and duplicate entries do not emit legacy progress", OrderedExitsAreFinal),
            ("all five legacy research tasks retain progress events and removal accounting", LegacyFiveTaskEvents),
            ("input readiness gate blocks scanning and basket submission", InputReadiness)
        };
        try
        {
            foreach (var test in cases)
            {
                test.Test();
                Console.WriteLine("PASS " + test.Name);
            }
            Console.WriteLine("PASS " + cases.Length + " routing cases; production CashRegister.cs and ShoppingBasket.cs linked directly.");
            Console.WriteLine("Scope: .NET host stubs, Quest preprocessor branch, real AddGood/RemoveProduct and event subscriptions. No Mirror transport, Unity physics, UI rendering, recorder or headset claim.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("FAIL " + error);
            return 1;
        }
    }

    private static void CorrectAndWrongUseUnifiedEntry()
    {
        // The fixture collaborator treats 13 as correct for cue 500 and 1 as
        // wrong. The production basket must route both, without filtering SKU.
        foreach (int id in new[] { 13, 1 })
        {
            using var fixture = new Fixture();
            var product = new Product(id);
            Check(fixture.RegisterScanner.Enter(product), "scan should succeed");
            Check(fixture.Tasks.Requests.Count == 0, "scan alone must not settle");
            Check(fixture.BasketScanner.Enter(product), "correct and wrong basket entries must submit");
            Check(fixture.Tasks.Accepted.Single() == new Attempt("round-A", 500, id), "request must retain actual SKU and current cue");
            Check(fixture.Events.Progress.Count == 0, "ordered request must not also send legacy progress");
        }
    }

    private static void ScanRequired()
    {
        using var fixture = new Fixture();
        Check(!fixture.BasketScanner.Enter(new Product(1)), "unscanned wrong item must be rejected");
        Check(fixture.Tasks.Requests.Count == 0 && fixture.Basket.GetScannedProductCount() == 0, "rejection must not send or retain anything");
    }

    private static void StaleScanContext()
    {
        foreach (bool newRound in new[] { false, true })
        {
            using var fixture = new Fixture();
            var product = new Product(13);
            Check(fixture.RegisterScanner.Enter(product), "scan should succeed");
            Check(fixture.Register.TryGetStudyScanContext(13, out string token, out int taskId)
                && token == "round-A" && taskId == 500, "register must retain scan-time context");
            if (newRound) fixture.Tasks.Token = "round-B";
            else fixture.Tasks.CurrentTaskId = 501;
            Check(!fixture.BasketScanner.Enter(product), "stale context must be rejected by collaborator");
            Check(fixture.Tasks.Requests.Single() == new Attempt("round-A", 500, 13), "basket must pass old receipt, never look up a new cue");
            Check(fixture.Tasks.Accepted.Count == 0 && fixture.Basket.GetScannedProductCount() == 0, "stale rejection must roll back staged basket item");
            fixture.Register.ResetData();
            Check(!fixture.Register.IsScanned(13) && !fixture.Register.TryGetStudyScanContext(13, out _, out _), "reset must clear both scan flags and task receipts");
        }
    }

    private static void ImmediateAcknowledgement()
    {
        foreach (int id in new[] { 13, 1 })
        {
            using var fixture = new Fixture();
            var product = new Product(id);
            bool sawStagedReference = false;
            fixture.Tasks.BeforeRequest = _ =>
            {
                Check(fixture.Basket.GetScannedProductCount() == 1, "request must see its staged basket reference");
                sawStagedReference = true;
            };
            fixture.Tasks.OnAccepted = _ =>
            {
                // Same cleanup called by the production SyncList settlement
                // listener; callback timing is controlled, not real Mirror.
                fixture.Basket.ClearRoundReferences();
                fixture.Register.ResetData();
                fixture.Tasks.CurrentTaskId++;
                fixture.Tasks.Pending = false;
            };
            Check(fixture.RegisterScanner.Enter(product) && fixture.BasketScanner.Enter(product), "entry should submit");
            Check(sawStagedReference && fixture.Basket.GetScannedProductCount() == 0, "return from AddGood must not refill an acknowledged basket");
            Check(!fixture.Register.IsScanned(id) && !fixture.Register.TryGetStudyScanContext(id, out _, out _), "ack must leave register clear");
            Check(fixture.Tasks.CurrentTaskId == 501 && fixture.Tasks.Accepted.Count == 1, "success and failure callbacks must each advance once");
        }
    }

    private static void PendingRejection()
    {
        using var fixture = new Fixture();
        var product = new Product(1);
        Check(fixture.RegisterScanner.Enter(product), "scan before pending should succeed");
        fixture.Tasks.Pending = true;
        Check(!fixture.BasketScanner.Enter(product), "pending collaborator must reject another basket attempt");
        Check(fixture.Basket.GetScannedProductCount() == 0 && fixture.Tasks.Accepted.Count == 0, "pending rejection must not stick in basket");
        Check(!fixture.RegisterScanner.Enter(new Product(27)), "register must honor pending context rejection");
        fixture.Tasks.Pending = false;
        Check(fixture.BasketScanner.Enter(product), "same physical product must be retryable after an unaccepted pending rejection");
    }

    private static void UsedProductRejection()
    {
        using var fixture = new Fixture();
        fixture.Tasks.SubmittedProducts.Add(1);
        var used = new Product(1);
        Check(fixture.RegisterScanner.Enter(used), "register may observe a repeated physical scan");
        Check(!fixture.BasketScanner.Enter(used), "used SKU rejection must propagate to scanner");
        Check(fixture.Basket.GetScannedProductCount() == 0 && !fixture.Tasks.Pending, "used SKU must not occupy basket or lock next cue");
        var fresh = new Product(13);
        Check(fixture.RegisterScanner.Enter(fresh) && fixture.BasketScanner.Enter(fresh), "fresh product must still submit after used SKU rejection");
        Check(fixture.Tasks.Accepted.Single().ProductId == 13, "only the fresh product may be accepted");
    }

    private static void OrderedExitsAreFinal()
    {
        using var fixture = new Fixture();
        var product = new Product(13);
        Check(fixture.RegisterScanner.Enter(product) && fixture.BasketScanner.Enter(product), "entry must submit");
        fixture.BasketScanner.Exit(product);
        Check(fixture.Basket.GetScannedProductCount() == 1 && fixture.Events.Progress.Count == 0, "exit must neither undo an in-flight attempt nor emit a decrement");
        Check(!fixture.BasketScanner.Enter(product) && fixture.Tasks.Requests.Count == 1, "duplicate trigger must not submit another request");
    }

    private static void LegacyFiveTaskEvents()
    {
        using var fixture = new Fixture();
        fixture.Tasks.IsOrderedStudy = false;
        for (int index = 0; index < 5; ++index)
        {
            int firstId = 100 + 2 * index;
            int secondId = firstId + 1;
            fixture.Tasks.LegacyTaskIds[firstId] = index + 5;
            fixture.Tasks.LegacyTaskIds[secondId] = index + 5;
            var first = new Product(firstId);
            var second = new Product(secondId);
            int before = fixture.Events.Progress.Count;
            Check(fixture.RegisterScanner.Enter(first) && fixture.BasketScanner.Enter(first), "legacy first copy must be accepted");
            Check(fixture.Events.Progress.Count == before + 1 && fixture.Events.Progress.Last() == (firstId, 1), "legacy first copy must emit +1");
            Check(!fixture.Register.TryGetStudyScanContext(firstId, out _, out _), "legacy scan must not capture ordered-study receipts");
            Check(fixture.RegisterScanner.Enter(second) && fixture.BasketScanner.Enter(second), "legacy second copy must be accepted");
            Check(fixture.Events.Progress.Count == before + 1, "second copy must not double-credit same legacy target");
            fixture.BasketScanner.Exit(first);
            Check(fixture.Events.Progress.Count == before + 1, "removing one copy must preserve the other copy's credit");
            fixture.BasketScanner.Exit(second);
            Check(fixture.Events.Progress.Count == before + 2 && fixture.Events.Progress.Last() == (secondId, -1), "removing final copy must emit -1");
        }
        Check(fixture.Tasks.Requests.Count == 0 && fixture.Basket.GetScannedProductCount() == 0, "legacy flow must never submit an ordered request");
    }

    private static void InputReadiness()
    {
        using var fixture = new Fixture();
        var product = new Product(13);
        MainLogicSystem.ShoppingRoundInputAllowed = false;
        Check(!fixture.RegisterScanner.Enter(product) && !fixture.BasketScanner.Enter(product), "not-ready round must reject input");
        Check(fixture.Tasks.Requests.Count == 0 && fixture.Register.GetTotalAmount() == 0, "blocked input must not leave accounting");
    }

    private sealed class Fixture : IDisposable
    {
        public readonly CashRegister Register = new CashRegister();
        public readonly ShoppingBasket Basket = new ShoppingBasket();
        public readonly CashRegisterScanner RegisterScanner = new CashRegisterScanner();
        public readonly ShoppingBasketScanner BasketScanner = new ShoppingBasketScanner();
        public readonly TaskSystem Tasks = new TaskSystem();
        public TaskEvents Events => GameEvent.EventMgr.Tasks;

        public Fixture()
        {
            MainLogicSystem.ShoppingRoundInputAllowed = true;
            MainLogicSystem.ResearchProductLayoutActive = true;
            TaskSystem.Instance = Tasks;
            GameEvent.EventMgr = new EventManager();
            Set(Register, "m_GoodTotalAmountShower", new TMPro.TextMeshPro());
            Set(Register, "m_GoodTotalPriceShower", new TMPro.TextMeshPro());
            Set(Register, "m_CashRegisterScanner", RegisterScanner);
            Set(Basket, "m_CashRegister", Register);
            Set(Basket, "m_ShoppingBasketScanner", BasketScanner);
            Call(Register, "OnEnable");
            Call(Basket, "OnEnable");
            Call(Register, "Start");
        }

        public void Dispose()
        {
            Call(Basket, "OnDisable");
            Call(Register, "OnDisable");
        }
    }

    private static void Set(object target, string name, object value) =>
        target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, value);
    private static void Call(object target, string name) =>
        target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(target, null);
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
