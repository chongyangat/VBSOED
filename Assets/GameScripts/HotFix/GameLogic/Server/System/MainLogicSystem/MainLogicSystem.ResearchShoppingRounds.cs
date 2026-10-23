using System.Linq;
using UnityEngine;
using UnityGameFramework.Runtime;

namespace GameLogic
{
    public sealed partial class MainLogicSystem
    {
        // A round is the complete five-item list, in the participant's own order.
        // Only an explicit PC layout load/restart starts another round.
        private static void ClearShoppingRoundReferences()
        {
            // Old network products were replaced by the layout transaction. Do
            // not call ClearGoods: it destroys objects and can decrement tasks
            // through trigger-exit callbacks while the next round is starting.
            foreach (var basket in Object.FindObjectsOfType<VBSOED.ShoppingBasket>(true))
                basket.ClearRoundReferences();
            foreach (var register in Object.FindObjectsOfType<CashRegister>(true))
                register.ResetData();
        }

        private static void NotifyShoppingRoundReset()
        {
            foreach (var form in Object.FindObjectsOfType<Supermarket.TaskListForm>(true))
                form.OnResearchShoppingRoundReset();
        }

#if MANAGER_SERVER
        private string ValidateResearchShoppingTasks()
        {
            var list = m_TasksListObj != null ? m_TasksListObj.GetComponent<TaskList>() : null;
            if (list == null || !ResearchShoppingRoundRules.IsValid(list.m_TaskList))
                return "Research rounds require the five supermarket tasks with quantities 1/1/1/1/1. Wait for tasks to load or update the task configuration.";
            return null;
        }

        private void ResetResearchShoppingTasks()
        {
            var list = m_TasksListObj.GetComponent<TaskList>();
            string previousProgress = string.Join(",", list.m_TaskList.Select(task =>
                task.id + ":" + task.progress + "/" + task.target + ":" + task.Status));
            // Set on the authoritative SyncList, so Mirror sends the exact same
            // statuses to Quest. Keep all five entries, including completed ones.
            var fresh = ResearchShoppingRoundRules.CreateForLayout(m_LayoutId, list.m_TaskList);
            for (int i = 0; i < fresh.Count; ++i)
                list.m_TaskList[i] = fresh[i];
            Log.Info("[ResearchRound] Started layout=" + m_LayoutId + ", revision=" + m_ProductLayoutRevision
                + ", shopping catalog=" + ResearchShoppingRoundRules.CatalogVersion
                + ", targets=[" + string.Join("; ", fresh.Select(task => task.id + ":" + task.name + "(" + task.TargetScope + ")")) + "]"
                + ", previous task progress=[" + previousProgress + "]; five requirements reset to 0/1."
                + " Full shopping list; participant chooses order; next round requires PC Load.");
        }
#endif
    }
}
