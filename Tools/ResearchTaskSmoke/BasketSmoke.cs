using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GameLogic;
using VBSOED;

internal static class BasketSmoke
{
    private sealed class Fixture
    {
        public readonly ShoppingBasket Basket = new ShoppingBasket();
        public readonly CashRegister Register = new CashRegister();
        public readonly TaskEventRecorder Events = new TaskEventRecorder();
        public Fixture(List<TaskVo> definitions, bool research = true)
        {
            MainLogicSystem.ResearchProductLayoutActive = research;
            MainLogicSystem.ShoppingRoundInputAllowed = true;
            Events.Tasks.AddList(ResearchShoppingRoundRules.CreateFresh(definitions));
            GameEvent.EventMgr.Recorder = Events;
            typeof(ShoppingBasket).GetField("m_CashRegister", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(Basket, Register);
        }
        public Product Product(int id) { Register.Scanned.Add(id); return new Product { Id = id }; }
        public void Remove(Product product) => typeof(ShoppingBasket).GetMethod("RemoveProduct", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(Basket, new object[] { product });
        public int Progress(int taskId) => Events.Tasks.m_TaskList.Single(task => task.id == taskId).progress;
    }

    public static void Run(Action<bool, string> check, List<TaskVo> definitions)
    {
        var f = new Fixture(definitions);
        Product first = f.Product(97), second = f.Product(98);
        check(f.Basket.AddGood(first) && f.Basket.AddGood(second), "Both distinct red-bull instances can enter");
        check(f.Events.Calls.SequenceEqual(new[] { (97, 1) }) && f.Progress(6) == 1, "Two same-SKU instances credit the one-item task only once");
        f.Remove(first);
        check(f.Events.Calls.Count == 1 && f.Progress(6) == 1 && f.Basket.GetScannedProductCount() == 1, "Removing one copy preserves credit while another remains");
        f.Remove(second);
        check(f.Events.Calls.Last() == (98, -1) && f.Progress(6) == 0 && f.Basket.GetScannedProductCount() == 0, "Removing the last copy removes exactly one credit");
        check(f.Basket.AddGood(first) && f.Progress(6) == 1, "Re-entering after the last copy left restores one credit");
        int calls = f.Events.Calls.Count;
        check(!f.Basket.AddGood(first) && f.Events.Calls.Count == calls, "Repeated trigger for the same instance never double-counts");
        f.Remove(f.Product(97));
        check(f.Progress(6) == 1 && f.Basket.GetScannedProductCount() == 1 && f.Events.Calls.Count == calls, "Different object with the same ID cannot remove the original reference");
        check(!f.Basket.AddGood(new Product { Id = 26 }), "Unscanned product is rejected");
        check(!f.Basket.AddGood(null), "Null product is rejected");
        Product other = f.Product(101);
        check(f.Basket.AddGood(other) && f.Events.Calls.Count == calls, "Non-target product can enter without changing research-task progress");
        f.Remove(other);
        check(f.Events.Calls.Count == calls, "Non-target removal does not debit a research task");

        int[][] orders = { new[] { 63, 145, 25, 131, 97 }, new[] { 97, 131, 25, 145, 66 } };
        foreach (int[] order in orders)
        {
            f = new Fixture(definitions);
            foreach (int id in order) check(f.Basket.AddGood(f.Product(id)), "Each SKU can be picked in an arbitrary order");
            check(f.Events.Calls.Count == 5 && f.Events.Tasks.m_TaskList.All(task => task.progress == 1 && task.Status == ETaskStatus.Completed), "All five freely ordered picks complete exactly the five one-item tasks");
        }

        f = new Fixture(definitions);
        first = f.Product(97); second = f.Product(98);
        f.Basket.AddGood(first); f.Basket.AddGood(second); calls = f.Events.Calls.Count;
        f.Basket.ClearGoods();
        check(f.Basket.GetScannedProductCount() == 2 && !first.gameObject.Destroyed && !second.gameObject.Destroyed, "Research ClearGoods preserves stock and basket references");
        check(f.Events.Calls.Count == calls, "Research ClearGoods emits no progress event");
        f.Basket.ClearRoundReferences();
        check(f.Basket.GetScannedProductCount() == 0 && !first.gameObject.Destroyed && !second.gameObject.Destroyed, "ClearRoundReferences drops references without destroying stock");
        check(f.Events.Calls.Count == calls, "ClearRoundReferences emits no removal/debit event");
        f.Remove(first);
        check(f.Events.Calls.Count == calls, "Late exit after clearing references cannot debit the new round");

        // The production basket receives a closed gate for both busy and failed transitions.
        // MainLogicSystem gate computation itself is an integration responsibility.
        foreach (string reason in new[] { "busy", "failed" })
        {
            f = new Fixture(definitions);
            first = f.Product(97); second = f.Product(98); f.Basket.AddGood(first);
            MainLogicSystem.ShoppingRoundInputAllowed = false; calls = f.Events.Calls.Count;
            check(!f.Basket.AddGood(second), reason + " gate blocks additions");
            f.Remove(first); f.Basket.ClearGoods();
            check(f.Basket.GetScannedProductCount() == 1 && f.Events.Calls.Count == calls && !first.gameObject.Destroyed, reason + " gate blocks removals and destructive clear");
            f.Basket.ClearRoundReferences();
            check(f.Basket.GetScannedProductCount() == 0 && f.Events.Calls.Count == calls && !first.gameObject.Destroyed, reason + " gate still permits transaction-owned reference cleanup");
        }

        foreach (string layout in new[] { "A1", "A2", "B1", "B2", "C1", "C2" })
        {
            var layoutTasks = ResearchShoppingRoundRules.CreateForLayout(layout, definitions);
            int[] teaIds = layoutTasks.Single(task => task.id == 9).TargetScope.Split(',').Select(int.Parse).ToArray();
            f = new Fixture(layoutTasks);
            foreach (int id in Enumerable.Range(63, 12).Except(teaIds))
            {
                var distractor = f.Product(id);
                check(f.Basket.AddGood(distractor), "Distractor tea may physically enter the basket");
                f.Remove(distractor);
            }
            check(f.Events.Calls.Count == 0 && f.Progress(9) == 0, "Other tea flavors do not advance or debit " + layout);
            var tea1 = f.Product(teaIds[0]); var tea2 = f.Product(teaIds[1]);
            check(f.Basket.AddGood(tea1) && f.Basket.AddGood(tea2), "Two valid tea copies may physically enter " + layout);
            check(f.Progress(9) == 1 && f.Events.Calls.Count == 1, "Valid duplicates count once for " + layout);
            f.Remove(tea1);
            check(f.Progress(9) == 1 && f.Events.Calls.Count == 1, "Removing one valid copy preserves credit in " + layout);
            f.Remove(tea2);
            check(f.Progress(9) == 0 && f.Events.Calls.Count == 2, "Last valid tea exit removes exactly one credit in " + layout);
        }

        f = new Fixture(definitions, false);
        first = f.Product(97); second = f.Product(98); other = f.Product(101);
        check(f.Basket.AddGood(first) && f.Basket.AddGood(second) && f.Basket.AddGood(other), "Legacy mode accepts scanned products");
        check(f.Events.Calls.SequenceEqual(new[] { (97, 1), (98, 1), (101, 1) }), "Legacy mode retains one progress event per product, including non-research products");
        f.Remove(first);
        check(f.Events.Calls.Last() == (97, -1), "Legacy removal retains its original per-object debit");
        calls = f.Events.Calls.Count;
        MainLogicSystem.ShoppingRoundInputAllowed = false; f.Basket.ClearGoods();
        check(f.Basket.GetScannedProductCount() == 2 && !second.gameObject.Destroyed && !other.gameObject.Destroyed, "Closed gate protects legacy stock too");
        MainLogicSystem.ShoppingRoundInputAllowed = true; f.Basket.ClearGoods();
        check(f.Basket.GetScannedProductCount() == 0 && second.gameObject.Destroyed && other.gameObject.Destroyed && !first.gameObject.Destroyed, "Legacy clear retains destruction of basket contents only");
        check(f.Events.Calls.Count == calls, "Legacy clear retains its original no-progress-event behavior");
        MainLogicSystem.ResearchProductLayoutActive = false;
        MainLogicSystem.ShoppingRoundInputAllowed = true;
    }
}
