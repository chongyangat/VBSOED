using GameBase;
using Mirror;
using System.Collections.Generic;
using UnityEngine;
using UnityGameFramework.Runtime;

namespace GameLogic
{
    /// <summary>
    /// 任务系统。
    /// </summary>
    public partial class TaskSystem : BaseLogicSys<TaskSystem>
    {
        #region 同步

        /// <summary>
        /// 同步任务列表。
        /// </summary>
        private TaskList m_SyncTaskList;
        private bool m_TaskListUpdatePending;
        private string m_StudyAttemptToken;
        private int m_PendingStudyTaskId = -1;
        private readonly HashSet<int> m_SubmittedStudyProducts = new HashSet<int>();
#if !MANAGER_SERVER
        private string m_TimingToken;
        private int m_TimingTaskId = -1;
        private bool m_ReportedCue, m_ReportedGrab;

        public void ReportQuestCuePresented(string token, int taskId) =>
            ReportQuestMark(token, taskId, -1, false, "", -1, Time.realtimeSinceStartupAsDouble);
        public void ReportQuestStableGrab(string token, int taskId, int productId, string hand,
            double selectionStartSeconds, double confirmedAtSeconds) =>
            ReportQuestMark(token, taskId, productId, true, hand, QuestTrialStamp.Microseconds(selectionStartSeconds), confirmedAtSeconds);

        private void ReportQuestMark(string token, int taskId, int productId, bool grab, string hand, long startUs, double observedAt)
        {
            if (!TryGetStudyAttemptContext(out string activeToken, out int currentId)
                || token != activeToken || taskId != currentId
                || (grab && (!TryGetCurrentStudyTarget(out TaskVo current) || !current.MatchesTarget(productId)))) return;
            if (m_TimingToken != token || m_TimingTaskId != taskId)
            {
                m_TimingToken = token;
                m_TimingTaskId = taskId;
                m_ReportedCue = m_ReportedGrab = false;
            }
            if (grab ? m_ReportedGrab : m_ReportedCue) return;
            if (grab) m_ReportedGrab = true;
            else m_ReportedCue = true;
            SendQuestObservation(token, taskId, new QuestTrialObservation
            {
                Kind = grab ? QuestTrialMarker.StableGrab : QuestTrialMarker.CuePresented,
                Stamp = QuestTrialStamp.Capture(observedAt), ProductId = productId, Hand = hand, GrabStartUs = startUs
            });
        }

        public void ReportQuestMenuVisibility(string token, int taskId, bool open, bool initial) =>
            ReportQuestMenu(token, taskId, open ? QuestTrialMarker.MenuOpened : QuestTrialMarker.MenuClosed, open, initial);

        public void ReportQuestMenuBaseline(string token, int taskId, bool open, bool initial = false) =>
            ReportQuestMenu(token, taskId, QuestTrialMarker.MenuBaseline, open, initial);

        public void ReportQuestGrabCandidate(string token, int taskId, int productId, string hand, double selectedAtSeconds, bool ended)
        {
            long start = QuestTrialStamp.Microseconds(selectedAtSeconds);
            SendQuestObservation(token, taskId, new QuestTrialObservation {
                Kind = ended ? QuestTrialMarker.GrabEndedBeforeConfirmation : QuestTrialMarker.GrabSelect,
                Stamp = QuestTrialStamp.Capture(ended ? Time.realtimeSinceStartupAsDouble : selectedAtSeconds),
                ProductId = productId, Hand = hand, GrabStartUs = start
            });
        }

        private void ReportQuestMenu(string token, int taskId, QuestTrialMarker kind, bool open, bool initial)
        {
            SendQuestObservation(token, taskId, new QuestTrialObservation
            {
                Kind = kind, Stamp = QuestTrialStamp.Capture(Time.realtimeSinceStartupAsDouble),
                ProductId = -1, MenuOpen = open, InitialDisplay = initial
            });
        }

        private void SendQuestObservation(string token, int taskId, QuestTrialObservation mark)
        {
            if (!TryBindSyncTaskList() || string.IsNullOrEmpty(token) || token != m_SyncTaskList.ResearchRoundToken) return;
            int index = m_SyncTaskList.m_TaskList.FindIndex(task => task.id == taskId);
            if (index >= 0) m_SyncTaskList.ReportQuestTrialMark(token, taskId, index + 1, mark);
        }
#endif
#if MANAGER_SERVER
        // Research task completion is recorded from the authoritative SyncList
        // callback. A completed task can produce more than one OP_SET callback
        // during Mirror/UI refresh, so keep an idempotent set for the active
        // research round (legacy five-item or V4 eight-item).
        private readonly HashSet<int> m_RecordedResearchTasks = new HashSet<int>();
        private readonly HashSet<int> m_RecordedResearchSettlements = new HashSet<int>();
        private bool m_RecordedResearchRound;
        private bool m_ResearchRoundHadFailure;
#endif

        /// <summary>Resolve basket credit against the current Mirror list, including its selected tea flavor.</summary>
        public int GetActiveResearchTaskId(int productId)
        {
            if (!TryBindSyncTaskList()) return -1;
            if (ResearchStudyV4Rules.IsValid(m_SyncTaskList.m_TaskList))
                return ResearchStudyV4Rules.GetTargetTaskId(m_SyncTaskList.m_TaskList, productId);
            return ResearchShoppingRoundRules.GetTargetTaskId(m_SyncTaskList.m_TaskList, productId);
        }

        public bool IsOrderedStudy => TryBindSyncTaskList() && ResearchStudyV4Rules.IsValid(m_SyncTaskList.m_TaskList);

        public bool TryGetCurrentStudyTarget(out TaskVo task)
        {
            task = default;
            return TryBindSyncTaskList() && ResearchStudyV4Rules.TryGetCurrentTarget(m_SyncTaskList.m_TaskList, out task);
        }

        public bool RequestStudySettlement()
        {
            if (!MainLogicSystem.ShoppingRoundInputAllowed || !TryGetCurrentStudyTarget(out TaskVo task)
                || task.progress < task.target || (task.Status & ETaskStatus.Completed) == 0
                || string.IsNullOrEmpty(m_SyncTaskList.ResearchRoundToken)) return false;
            m_SyncTaskList.SettleResearchTarget(m_SyncTaskList.ResearchRoundToken, task.id);
            return true;
        }

        /// <summary>
        /// Capture the cue when a product is scanned. A later basket entry
        /// must use this context rather than relabel the scan as the next cue.
        /// </summary>
        public bool TryGetStudyAttemptContext(out string roundToken, out int taskId)
        {
            roundToken = null;
            taskId = -1;
            if (!MainLogicSystem.ShoppingRoundInputAllowed || !IsOrderedStudy
                || !TryGetCurrentStudyTarget(out TaskVo task)
                || string.IsNullOrEmpty(m_SyncTaskList.ResearchRoundToken))
                return false;
            if (m_StudyAttemptToken != m_SyncTaskList.ResearchRoundToken)
            {
                m_StudyAttemptToken = m_SyncTaskList.ResearchRoundToken;
                m_PendingStudyTaskId = -1;
                m_SubmittedStudyProducts.Clear();
            }
            // Only the authoritative list (or a new round) releases the gate.
            if (m_PendingStudyTaskId >= 0 && m_PendingStudyTaskId != task.id)
                m_PendingStudyTaskId = -1;
            if (m_PendingStudyTaskId >= 0) return false;
            roundToken = m_StudyAttemptToken;
            taskId = task.id;
            return true;
        }

        public bool RequestStudyBasketAttempt(string scannedRoundToken, int scannedTaskId, int actualProductId)
        {
            if (actualProductId < 0 || !TryGetStudyAttemptContext(out string token, out int taskId)
                || token != scannedRoundToken || taskId != scannedTaskId
                || !m_SubmittedStudyProducts.Add(actualProductId)) return false;
#if !MANAGER_SERVER
            double basketTime = Time.realtimeSinceStartupAsDouble;
            // PhysX can dispatch before OnUpdate. Test holds at this admission
            // instant so sending the grab marker cannot delay the basket stamp.
            ConfirmStableStudyGrabs(basketTime);
            m_PendingStudyTaskId = taskId;
            m_SyncTaskList.SubmitTimedStudyBasketAttempt(token, taskId, actualProductId, basketTime);
#else
            m_PendingStudyTaskId = taskId;
            m_SyncTaskList.SubmitStudyBasketAttempt(token, taskId, actualProductId);
#endif
            return true;
        }

        /// <summary>
        /// 尝试绑定 Mirror 生成的同步任务列表。
        /// TaskList 可能晚于 OnTrialReady 到达客户端，绑定成功后
        /// 需主动通知 UI 重新查询，不能依赖已经错过的 SyncList 初始同步回调。
        /// </summary>
        private bool TryBindSyncTaskList()
        {
            if (m_SyncTaskList != null)
            {
                return true;
            }

            m_SyncTaskList = GameObject.FindFirstObjectByType<TaskList>();
            if (m_SyncTaskList == null)
            {
                return false;
            }

            m_SyncTaskList.m_TaskList.Callback -= OnTasksListChange;
            m_SyncTaskList.m_TaskList.Callback += OnTasksListChange;
#if MANAGER_SERVER
            m_SyncTaskList.QuestTrialMark += OnQuestTrialMark;
#endif
            Log.Info($"可同步任务列表已找到，当前任务数：{m_SyncTaskList.m_TaskList.Count}。");

            // A UI query may bind first. Defer one broadcast to OnUpdate so other
            // consumers also see the initial snapshot, without reentrant queries.
            m_TaskListUpdatePending = true;

            return true;
        }

        private void OnTasksListChange(SyncList<TaskVo>.Operation operation, int index, TaskVo oldTask, TaskVo newTask)
        {
            // 输出日志
            Log.Info($"同步任务列表发生变化，操作：{operation}，索引：{index}，任务：{oldTask.id} -> {newTask.id}");
            // 根据操作类型处理任务列表变化
            switch (operation)
            {
                case SyncList<TaskVo>.Operation.OP_ADD:
                case SyncList<TaskVo>.Operation.OP_INSERT:
                case SyncList<TaskVo>.Operation.OP_REMOVEAT:
                    // 发送任务列表更新事件
                    GameEvent.EventMgr.GetInterface<ITaskLogicEvent>().OnTaskListUpdate();
                    break;
                case SyncList<TaskVo>.Operation.OP_CLEAR:
                    // Mirror invokes CLEAR before removing the items. Defer the
                    // notification so UI queries also observe the empty list.
                    m_TaskListUpdatePending = true;
#if MANAGER_SERVER
                    m_RecordedResearchTasks.Clear();
                    m_RecordedResearchSettlements.Clear();
                    m_RecordedResearchRound = false;
                    m_ResearchRoundHadFailure = false;
#endif
                    break;
                case SyncList<TaskVo>.Operation.OP_SET:
                    bool settled = newTask.GroupId == ResearchStudyV4Rules.GroupId
                        && (oldTask.Status & ETaskStatus.Archived) == 0
                        && (newTask.Status & ETaskStatus.Archived) != 0;
                    bool failed = settled && (newTask.Status & ETaskStatus.Failed) != 0;
#if MANAGER_SERVER
                    // Timestamp the authoritative SET before UI work or clearing the basket.
                    long pcConfirmedUnixMs = settled ? System.DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() : 0;
#endif
                    if (settled)
                    {
                        // Keep physical products, but detach settled accounting from
                        // trigger exits. Both endpoints clear their local register/basket.
                        foreach (var basket in Object.FindObjectsOfType<VBSOED.ShoppingBasket>(true))
                            basket.ClearRoundReferences();
                        foreach (var register in Object.FindObjectsOfType<CashRegister>(true))
                            register.ResetData();
                    }
                    // 发送任务更新事件
                    GameEvent.EventMgr.GetInterface<ITaskLogicEvent>().OnTaskUpdate(newTask);
#if MANAGER_SERVER
                    if (!failed) RecordResearchCompletion(newTask);
                    if (settled) RecordStudySettlement(newTask, index, failed, pcConfirmedUnixMs);
#endif
                    if (settled) GameEvent.EventMgr.GetInterface<IActorLogicEvent>().OnSettlementCompleted();
                    break;
            }
        }

#if MANAGER_SERVER
        private void OnQuestTrialMark(string token, TaskVo task, int sequence, QuestTrialObservation mark)
        {
            var recorder = ProductMovementRecorder.ExistingInstance;
            if (recorder == null || !recorder.IsRecording) return;
            if (mark.Kind == QuestTrialMarker.CuePresented || mark.Kind == QuestTrialMarker.StableGrab)
                recorder.RecordQuestTrialMark(token, task, sequence, mark.ProductId, mark.Stamp,
                    mark.Kind == QuestTrialMarker.StableGrab, MainLogicSystem.ActiveStudyGroup,
                    MainLogicSystem.ActiveStudyStartConfig, MainLogicSystem.ActiveStudyRound, mark.Hand, mark.GrabStartUs);
            else if (mark.Kind == QuestTrialMarker.GrabSelect || mark.Kind == QuestTrialMarker.GrabEndedBeforeConfirmation)
                recorder.RecordQuestGrabCandidate(token, task, sequence, mark, MainLogicSystem.ActiveStudyGroup,
                    MainLogicSystem.ActiveStudyStartConfig, MainLogicSystem.ActiveStudyRound);
            else
                recorder.RecordQuestMenu(token, task, sequence, mark, MainLogicSystem.ActiveStudyGroup,
                    MainLogicSystem.ActiveStudyStartConfig, MainLogicSystem.ActiveStudyRound);
        }

        private void RecordStudySettlement(TaskVo task, int index, bool failed, long pcConfirmedUnixMs)
        {
            if (!m_RecordedResearchSettlements.Add(task.id)) return;
            ProductMovementRecorder recorder = ProductMovementRecorder.ExistingInstance;
            int actualProductId = m_SyncTaskList.LastStudySettledProductId >= 0
                ? m_SyncTaskList.LastStudySettledProductId : TryGetFirstProductId(task.TargetScope);
            int roundIndex = MainLogicSystem.ActiveStudyRound;
            int startConfig = MainLogicSystem.ActiveStudyStartConfig;
            string group = MainLogicSystem.ActiveStudyGroup;
            bool success = !failed;
            if (failed) m_ResearchRoundHadFailure = true;
            string reason = failed
                ? "wrong_product_scanned_basket_entry_auto;single_attempt;sequence=" + (index + 1)
                : "scanned_basket_entry_auto;sequence=" + (index + 1);
            recorder?.RecordStudyEvent("TargetSettled", taskId: task.id, targetScope: task.TargetScope,
                roundIndex: roundIndex, productId: actualProductId, success: success, reason: reason,
                studyId: MainLogicSystem.StudyProtocolId, group: group, startConfig: startConfig);
            recorder?.RecordQuestTrialSettlement(m_SyncTaskList.ResearchRoundToken, task, index + 1,
                actualProductId, m_SyncTaskList.SettlingQuestStamp, success, reason, group, startConfig, roundIndex,
                pcConfirmedUnixMs);
            if (failed)
                recorder?.RecordStudyEvent("TargetFailed", taskId: task.id, productId: actualProductId,
                    targetScope: task.TargetScope, roundIndex: roundIndex, studyId: MainLogicSystem.StudyProtocolId,
                    group: group, startConfig: startConfig, success: false, reason: reason);
            if (ResearchStudyV4Rules.TryGetCurrentTarget(m_SyncTaskList.m_TaskList, out TaskVo next))
                recorder?.RecordStudyEvent("TargetCueAvailable", taskId: next.id, targetScope: next.TargetScope,
                    roundIndex: roundIndex, studyId: MainLogicSystem.StudyProtocolId, group: group,
                    startConfig: startConfig, success: true,
                    reason: "authoritative_queue_advanced;not_actual_menu_visibility");
            else
                recorder?.RecordStudyEvent("TrialEnded", roundIndex: roundIndex,
                    studyId: MainLogicSystem.StudyProtocolId, group: group, startConfig: startConfig,
                    success: !m_ResearchRoundHadFailure,
                    reason: m_ResearchRoundHadFailure
                        ? "all_eight_targets_settled_with_failure"
                        : "all_eight_targets_auto_settled");
            recorder?.RecordShoppingListSnapshot();
        }

        private void RecordResearchCompletion(TaskVo task)
        {
            if (!MainLogicSystem.ResearchProductLayoutActive || m_SyncTaskList == null)
                return;

            bool isV4 = ResearchStudyV4Rules.IsValid(m_SyncTaskList.m_TaskList);
            bool isLegacy = !isV4 && ResearchShoppingRoundRules.IsValid(m_SyncTaskList.m_TaskList);
            if (!isV4 && !isLegacy)
                return;

            if (isV4)
            {
                if (ResearchStudyV4Rules.GetTargetDefinitionIndex(task.id) < 0) return;
            }
            else if (task.id < 5 || task.id >= 5 + ResearchShoppingRoundRules.TaskCount)
                return;

            if (task.progress < task.target || task.target <= 0)
            {
                m_RecordedResearchTasks.Remove(task.id);
                m_RecordedResearchRound = false;
                return;
            }

            ProductMovementRecorder recorder = ProductMovementRecorder.ExistingInstance;
            if (recorder == null || !recorder.IsRecording)
            {
                Log.Info("[ResearchRound] task completed without an active product recording: " + task.id);
                return;
            }

            if (!m_RecordedResearchTasks.Add(task.id))
                return;

            int completed = 0;
            bool allCompleted = true;
            foreach (TaskVo current in m_SyncTaskList.m_TaskList)
            {
                if (current.progress >= current.target && current.target > 0)
                    completed++;
                else
                    allCompleted = false;
            }

            int expectedCount = isV4 ? ResearchStudyV4Rules.TaskCount : ResearchShoppingRoundRules.TaskCount;
            bool roundCompleted = allCompleted && !m_RecordedResearchRound;
            if (recorder.RecordResearchTaskCompleted(task, completed, expectedCount, roundCompleted))
            {
                // Semantic marker used to join the continuous gaze/head/hand
                // streams. The existing ShoppingTaskCompleted event is retained
                // for legacy readers; this marker is additive and idempotent.
                recorder.RecordStudyEvent(
                    "TargetAcquired",
                    taskId: task.id,
                    productId: isV4 ? m_SyncTaskList.LastStudySettledProductId : TryGetFirstProductId(task.TargetScope),
                    targetScope: task.TargetScope,
                    success: true, reason: isV4 ? "scanned_basket_entry_auto;not_release_or_stable_placement" : null);
                if (roundCompleted)
                {
                    if (!isV4) recorder.RecordStudyEvent("TrialEnded", success: true, reason: "all_targets_acquired");
                    m_RecordedResearchRound = true;
                }
            }
        }

        private static int TryGetFirstProductId(string scope)
        {
            if (string.IsNullOrEmpty(scope)) return -1;
            int comma = scope.IndexOf(',');
            string token = comma < 0 ? scope : scope.Substring(0, comma);
            return int.TryParse(token, out int id) ? id : -1;
        }
#endif

        #endregion

        #region 添加任务

        public void Add(TaskVo task)
        {
            if (!TryBindSyncTaskList())
            {
                Log.Error($"添加任务失败：可同步任务列表尚未生成，任务ID：{task.id}。");
                return;
            }

            // 输出日志
            Log.Info("添加任务，任务ID：{0}", task.id);
            m_SyncTaskList.Add(task);
        }

        public void AddList(List<TaskVo> list)
        {
            if (list == null)
            {
                Log.Error("添加任务列表失败：任务数据为 null。");
                return;
            }

            if (!TryBindSyncTaskList())
            {
                Log.Error($"添加任务列表失败：可同步任务列表尚未生成，任务数量：{list.Count}。");
                return;
            }

            // 输出日志
            Log.Info("添加任务列表，任务数量：{0}", list.Count);
            m_SyncTaskList.AddList(list);
        }

        #endregion

        #region 删除任务

        public void Remove(int id)
        {
            m_SyncTaskList.Remove(id);
        }

        public void Release()
        {
            if (m_SyncTaskList == null)
            {
                Log.Warning("可同步任务列表不存在或已被销毁，跳过清空任务列表。");
                return;
            }

            m_SyncTaskList.Clear();
        }

        #endregion

        #region 修改任务

        /// <summary>
        /// 更新任务进度
        /// </summary>
        /// <param name="id"></param>
        /// <param name="add_progress"></param>
        public void UpdateProgress(int id, int add_progress)
        {
            // 输出日志
            Log.Info("更新任务进度，任务ID：{0}，追加进度：{1}", id, add_progress);
            m_SyncTaskList.UpdateProgress(id, add_progress);
        }

        /// <summary>
        /// 更新任务
        /// </summary>
        /// <param name="proId">商品ID</param>
        /// <param name="add_progress">追加进度</param>
        private void UpdateTaskProgressByProduct(int proId, int add_progress)
        {
            // 输出日志
            Log.Info("更新任务进度，商品ID：{0}，追加进度：{1}", proId, add_progress);
            if (!TryBindSyncTaskList() || !MainLogicSystem.ShoppingRoundInputAllowed) return;
            // V4 uses the task-bound basket API; legacy progress notifications
            // (including old basket-exit callbacks) cannot answer another cue.
            if (!IsOrderedStudy)
                m_SyncTaskList.UpdateTaskProgressByTargetObj(proId, add_progress);
        }

        /// <summary>
        /// 增加任务积分
        /// </summary>
        /// <param name="score"></param>
        private void AddCurTaskScore(int score)
        {
            // 输出日志
            Log.Info("更新当前任务积分：{0}", score);
            m_SyncTaskList.AddCurTaskScore(score);
        }

        /// <summary>
        /// 放弃任务
        /// </summary>
        /// <param name="id"></param>
        private void OnGiveUp(int id)
        {
            m_SyncTaskList.OnGiveUp(id);
        }

        /// <summary>
        /// 归档任务
        /// </summary>
        /// <param name="id"></param>
        private void OnArchive(int id)
        {
            m_SyncTaskList.OnArchive(id);
        }

        #endregion

        #region 查询

        /// <summary>
        /// 获取任务列表
        /// </summary>
        /// <param name="status">获取的任务状态</param>
        /// <param name="qty">获取数量，非正数表示全部获取。
        /// <br/>如果<paramref name="isOnlySameGroup"/>为true，则可能无法返回足够数量的任务，因与第一个任务同一组的剩余任务数量可能不足</param>
        /// <param name="isOnlySameGroup">是否只获取同组的任务</param>
        /// <returns></returns>
        public List<TaskVo> GetTaskList(ETaskStatus status, int qty, bool isOnlySameGroup)
        {
            if (!TryBindSyncTaskList())
            {
                Log.Warning("可同步任务列表还未找到，无法获取列表数据。");
                return null;
            }
            // 当任务列表中的任务状态为传入的任务状态中的任意一种时，返回该任务。
            // 按位处理，比如：status = ETaskStatus.Abandoned | ETaskStatus.Completed，则返回任务状态为Abandoned或Completed的任务都返回。
            // 如果qty为正数，则返回qty个任务，否则返回所有任务。
            List<TaskVo> taskList = new(qty > 0 ? qty : m_SyncTaskList.m_TaskList.Count);
            foreach (var itor in m_SyncTaskList.m_TaskList)
            {
                // 似乎归档与放弃的任务不应该被获取
                if ((itor.Status & status) != 0)
                {
                    // 如果isOnlySameGroup为true，则只获取同组的任务
                    if (!isOnlySameGroup || taskList.Count == 0 || taskList[0].GroupId == itor.GroupId)
                    {
                        taskList.Add(itor);
                    }
                    // 如果数量已经达到，则退出循环
                    if (qty > 0 && taskList.Count == qty)
                    {
                        break;
                    }
                }
            }

            // 
            return taskList;
        }

        private void OnGetTask(int id)
        {
            var vo = m_SyncTaskList.GetTaskVo(id);
            if (vo == null)
            {
                Log.Warning($"未找到任务数据,id={id}");
                return;
            }
            GameEvent.EventMgr.GetInterface<ITaskLogicEvent>().OnGetTaskReturn(vo.Value);
        }

        private void OnGetTaskList(int qty, ETaskStatus status, bool isAllisOnlySameGroup, object userData)
        {
            var list = GetTaskList(status, qty, isAllisOnlySameGroup);
            if (list == null)
            {
                Log.Warning("查询任务数据列表失败。");
                return;
            }
            GameEvent.EventMgr.GetInterface<ITaskLogicEvent>().OnGetTaskListReturn(list, userData);
        }

        #endregion

        #region 生命周期

        override public void OnStart()
        {
#if !MANAGER_SERVER
            GameMain.ProductDisplayPhysics.SelectionStarted += OnStudySelectionStarted;
            GameMain.ProductDisplayPhysics.SelectionEnded += OnStudySelectionEnded;
#endif
#if MANAGER_SERVER
            m_RecordedResearchTasks.Clear();
            m_RecordedResearchSettlements.Clear();
            m_RecordedResearchRound = false;
            m_ResearchRoundHadFailure = false;
#endif
            GameEvent.AddEventListener<TaskVo>(ITaskLogicEvent_Event.Add, Add);
            GameEvent.AddEventListener<List<TaskVo>>(ITaskLogicEvent_Event.AddList, AddList);
            GameEvent.AddEventListener<int, int>(ITaskLogicEvent_Event.UpdateProgress, UpdateProgress);
            GameEvent.AddEventListener<int, int>(ITaskLogicEvent_Event.UpdateTaskProgressByProduct, UpdateTaskProgressByProduct);
            GameEvent.AddEventListener<int>(ITaskLogicEvent_Event.AddCurTaskScore, AddCurTaskScore);
            GameEvent.AddEventListener<int>(ITaskLogicEvent_Event.Remove, Remove);
            GameEvent.AddEventListener<int>(ITaskLogicEvent_Event.GetTask, OnGetTask);
            GameEvent.AddEventListener<int, ETaskStatus, bool, object>(ITaskLogicEvent_Event.GetTaskList, OnGetTaskList);
            GameEvent.AddEventListener(ITaskLogicEvent_Event.Release, Release);
            GameEvent.AddEventListener<int>(ITaskLogicEvent_Event.GiveUp, OnGiveUp);
            GameEvent.AddEventListener<int>(ITaskLogicEvent_Event.Archive, OnArchive);
            // 
            TryBindSyncTaskList();
        }

        public override void OnUpdate()
        {
            TryBindSyncTaskList();
#if !MANAGER_SERVER
            if (m_StudyGrabs.Count > 0) ConfirmStableStudyGrabs(Time.realtimeSinceStartupAsDouble);
#endif
            if (m_TaskListUpdatePending)
            {
                m_TaskListUpdatePending = false;
                GameEvent.EventMgr.GetInterface<ITaskLogicEvent>().OnTaskListUpdate();
            }
        }

        public override void OnDestroy()
        {
#if !MANAGER_SERVER
            GameMain.ProductDisplayPhysics.SelectionStarted -= OnStudySelectionStarted;
            GameMain.ProductDisplayPhysics.SelectionEnded -= OnStudySelectionEnded;
            m_StudyGrabs.Clear();
#endif
            GameEvent.RemoveEventListener<TaskVo>(ITaskLogicEvent_Event.Add, Add);
            GameEvent.RemoveEventListener<List<TaskVo>>(ITaskLogicEvent_Event.AddList, AddList);
            GameEvent.RemoveEventListener<int, int>(ITaskLogicEvent_Event.UpdateProgress, UpdateProgress);
            GameEvent.RemoveEventListener<int, int>(ITaskLogicEvent_Event.UpdateTaskProgressByProduct, UpdateTaskProgressByProduct);
            GameEvent.RemoveEventListener<int>(ITaskLogicEvent_Event.AddCurTaskScore, AddCurTaskScore);
            GameEvent.RemoveEventListener<int>(ITaskLogicEvent_Event.Remove, Remove);
            GameEvent.RemoveEventListener<int>(ITaskLogicEvent_Event.GetTask, OnGetTask);
            GameEvent.RemoveEventListener<int, ETaskStatus, bool, object>(ITaskLogicEvent_Event.GetTaskList, OnGetTaskList);
            GameEvent.RemoveEventListener(ITaskLogicEvent_Event.Release, Release);
            GameEvent.RemoveEventListener<int>(ITaskLogicEvent_Event.GiveUp, OnGiveUp);
            GameEvent.RemoveEventListener<int>(ITaskLogicEvent_Event.Archive, OnArchive);

            // Mirror may destroy the spawned TaskList before GameApp tears down its
            // logic systems. Do not send the Clear command during destruction: the
            // network object may already be invalid and its SyncList is discarded
            // together with the object anyway.
            if (m_SyncTaskList != null)
            {
                m_SyncTaskList.m_TaskList.Callback -= OnTasksListChange;
#if MANAGER_SERVER
                m_SyncTaskList.QuestTrialMark -= OnQuestTrialMark;
#endif
            }

            m_SyncTaskList = null;
            m_TaskListUpdatePending = false;
            m_StudyAttemptToken = null;
            m_PendingStudyTaskId = -1;
            m_SubmittedStudyProducts.Clear();
#if MANAGER_SERVER
            m_RecordedResearchTasks.Clear();
            m_RecordedResearchSettlements.Clear();
            m_RecordedResearchRound = false;
            m_ResearchRoundHadFailure = false;
#endif
        }

        #endregion
    }

}
