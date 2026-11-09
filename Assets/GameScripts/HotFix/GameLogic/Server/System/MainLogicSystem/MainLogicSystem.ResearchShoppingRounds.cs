using System.Collections.Generic;
using System.Linq;
using UGFExtensions.Await;
using UnityEngine;
using UnityGameFramework.Runtime;

namespace GameLogic
{
    public sealed partial class MainLogicSystem
    {
        private static bool s_ReopeningSupermarketTaskList;

        // Legacy rounds use a free-order list; V4 uses eight ordered targets.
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
            bool notified = false;
            foreach (var form in Object.FindObjectsOfType<Supermarket.TaskListForm>(true))
            {
                // Lowering the wrist hides the parent CanvasMenu, but its open
                // form still receives the next card, including on a round restart.
                if (form == null || !form.Available)
                    continue;
                form.OnResearchShoppingRoundReset();
                notified = true;
            }
            if (!notified && !s_ReopeningSupermarketTaskList)
                ReopenSupermarketTaskList();
        }

        private static async void ReopenSupermarketTaskList()
        {
            s_ReopeningSupermarketTaskList = true;
            try
            {
#if MANAGER_SERVER
                const string path = "Assets/AssetRaw/UI/Server/TaskS/SupermarketTasksListForm.prefab";
                const string layer = "UI";
#else
                const string path = "Assets/AssetRaw/UI/Client/TaskC/SupermarketTasksListForm.prefab";
                const string layer = "3DUIInHand";
#endif
                var form = await GameModule.UI.OpenUIFormAsync(path, layer, 0, false, null);
                var taskForm = form != null ? form.GetComponent<Supermarket.TaskListForm>() : null;
                if (taskForm != null)
                    taskForm.OnResearchShoppingRoundReset();
            }
            catch (System.Exception exception)
            {
                Log.Warning("[ResearchRound] Failed to reopen supermarket shopping list: " + exception.Message);
            }
            finally
            {
                s_ReopeningSupermarketTaskList = false;
            }
        }

#if MANAGER_SERVER
        private string ValidateResearchShoppingTasks()
        {
            var list = m_TasksListObj != null ? m_TasksListObj.GetComponent<TaskList>() : null;
            if (list == null)
                return "Research round tasks are not ready. Wait for the task list to load.";
            if (m_PendingStudyV4)
            {
                // The V4 list is committed after Quest acknowledges the layout
                // prepare phase. The old five-item list is therefore valid at
                // this point; the tasks phase performs the strict V4 check.
                if (ResearchStudyV4Rules.IsValid(list.m_TaskList)
                    || ResearchShoppingRoundRules.IsValid(list.m_TaskList)) return null;
                return "Research V4 tasks are not ready. Wait for the task list to load.";
            }
            if (!ResearchShoppingRoundRules.IsValid(list.m_TaskList))
                return "Legacy research rounds require five supermarket tasks with quantities 1/1/1/1/1.";
            return null;
        }

        private void ResetResearchShoppingTasks()
        {
            var list = m_TasksListObj.GetComponent<TaskList>();
            string previousProgress = string.Join(",", list.m_TaskList.Select(task =>
                task.id + ":" + task.progress + "/" + task.target + ":" + task.Status));
            List<TaskVo> fresh;
            list.SetResearchRoundToken(m_PendingStudyV4 ? m_LayoutRequest.token : "");
            if (m_PendingStudyV4)
            {
                // Replace the list atomically from the server's SyncList so
                // Quest receives exactly the same eight definitions and hashes.
                fresh = ResearchStudyV4Rules.CreateForRound(m_PendingStudyRound);
                list.m_TaskList.Clear();
                list.m_TaskList.AddRange(fresh);
            }
            else
            {
                // Set on the authoritative SyncList, so Mirror sends the exact
                // same statuses to Quest. Keep all legacy entries, including
                // completed ones.
                fresh = ResearchShoppingRoundRules.CreateForLayout(m_LayoutId, list.m_TaskList);
                for (int i = 0; i < fresh.Count; ++i)
                    list.m_TaskList[i] = fresh[i];
            }
            int catalogVersion = m_PendingStudyV4 ? ResearchStudyV4Rules.CatalogVersion : ResearchShoppingRoundRules.CatalogVersion;
            int protocolVersion = m_PendingStudyV4 ? ResearchStudyV4Rules.ProtocolVersion : ResearchShoppingRoundRules.ProtocolVersion;
            Log.Info("[ResearchRound] Started layout=" + m_LayoutId + ", revision=" + m_ProductLayoutRevision
                + ", shopping catalog=" + catalogVersion + ", protocol=" + protocolVersion
                + ", targets=[" + string.Join("; ", fresh.Select(task => task.id + ":" + task.name + "(" + task.TargetScope + ")")) + "]"
                + ", previous task progress=[" + previousProgress + "]; requirements reset to 0/1."
                + (m_PendingStudyV4 ? " PC full list; Quest sequential cards auto-advance after scanned basket entry." : " Full shopping list; participant chooses order.")
                + " Next round requires PC Load.");
        }
#endif
    }
}
