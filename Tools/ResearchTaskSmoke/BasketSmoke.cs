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

        int[] catalogProductIds = CatalogSmoke.Layouts.SelectMany(layout => ResearchShoppingRoundRules.CreateForLayout(layout, definitions))
            .SelectMany(task => task.TargetScope.Split(',').Select(int.Parse)).Distinct().ToArray();
        foreach (string layout in CatalogSmoke.Layouts)
        {
            var layoutTasks = ResearchShoppingRoundRules.CreateForLayout(layout, definitions);
            int[] activeIds = layoutTasks.SelectMany(task => task.TargetScope.Split(',').Select(int.Parse)).ToArray();
            f = new Fixture(layoutTasks);
            foreach (int id in catalogProductIds.Except(activeIds))
            {
                var distractor = f.Product(id);
                check(f.Basket.AddGood(distractor), "Inactive family variants may physically enter the basket");
                f.Remove(distractor);
            }
            check(f.Events.Calls.Count == 0 && f.Events.Tasks.m_TaskList.All(task => task.progress == 0), "Inactive variants never advance or debit any task in " + layout);
            foreach (TaskVo task in layoutTasks)
            {
                int[] ids = task.TargetScope.Split(',').Select(int.Parse).ToArray();
                var copy1 = f.Product(ids[0]); var copy2 = f.Product(ids[1]);
                calls = f.Events.Calls.Count;
                check(f.Basket.AddGood(copy1) && f.Basket.AddGood(copy2), "Two equivalent active copies may physically enter " + layout + " task " + task.id);
                check(f.Progress(task.id) == 1 && f.Events.Calls.Count == calls + 1, "All five families credit their active variant only once");
                f.Remove(copy1);
                check(f.Progress(task.id) == 1 && f.Events.Calls.Count == calls + 1, "Removing one equivalent copy preserves credit");
                f.Remove(copy2);
                check(f.Progress(task.id) == 0 && f.Events.Calls.Count == calls + 2, "Removing the last equivalent copy removes exactly one credit");
            }
            f = new Fixture(layoutTasks);
            foreach (TaskVo task in layoutTasks.AsEnumerable().Reverse())
                check(f.Basket.AddGood(f.Product(int.Parse(task.TargetScope.Split(',').Last()))), "Any allowed copy can be picked in freely chosen order: " + layout);
            check(f.Events.Calls.Count == 5 && f.Events.Tasks.m_TaskList.All(task => task.progress == 1 && task.Status == ETaskStatus.Completed),
                "All five new variants complete exactly one task each in " + layout);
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
