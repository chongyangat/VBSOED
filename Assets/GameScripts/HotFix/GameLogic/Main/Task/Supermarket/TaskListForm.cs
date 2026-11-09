using Cysharp.Threading.Tasks;
#if MANAGER_SERVER
using GameFramework.Event;
#else
using System;
using UnityEngine.Rendering;
# endif
using GameMain;
using System.Collections.Generic;
using System.Threading.Tasks;
using UGFExtensions.Await;
using UnityEngine;
using UnityEngine.UI;
using UnityGameFramework.Runtime;

namespace GameLogic.Supermarket
{
    public class TaskListForm : UIFormLogic
    {

        #region 公共

        /// <summary>
        /// 开始时间
        /// </summary>
        private float m_StartTime;

        /// <summary>
        /// 任务统计
        /// </summary>
        private Dictionary<int, bool> m_TaskStatistics = new Dictionary<int, bool>();
        private int m_ListGeneration;
        private int m_OperationGeneration;
        private bool m_FormOpen;
        private bool m_ResultOpening;
#if !MANAGER_SERVER
        private bool m_QuestSingleCardLayoutApplied;
        private Vector2 m_PreSingleCardCellSize, m_PreSingleCardSpacing, m_PreSingleCardContentSize;
        private RectOffset m_PreSingleCardPadding;
        private TextAnchor m_PreSingleCardAlignment;
        private string m_QuestCueRoundToken;
        private TaskShowerController m_QuestCueCard;
        private QuestStudyPalmMenu m_QuestPalmMenu;
        private string m_PalmTrialToken;
        private int m_PalmTaskId = -1;
        private readonly List<Vector3> m_CueCorners = new List<Vector3>(4);
        private readonly Vector3[] m_CueClipA = new Vector3[12], m_CueClipB = new Vector3[12];
        private readonly Plane[] m_CueFrustum = new Plane[6];
#endif

        /// <summary>
        /// 初始化任务系统
        /// </summary>
        public void Init()
        {
            // 初始化任务开始时间
            m_StartTime = Time.time;
        }

        /// <summary>Reset bookkeeping only; keep the existing hand-menu pose and opening behavior.</summary>
        public void OnResearchShoppingRoundReset()
        {
            ++m_ListGeneration;
            ++m_OperationGeneration;
            m_StartTime = Time.time;
            m_TaskStatistics.Clear();
            m_IsOperatorUpdate = false;
            ClearOldTasks();
#if MANAGER_SERVER
            // Keep a semantic round boundary beside the continuous gaze/head/
            // hand streams. The PC/server is the single writer; Quest receives
            // the synchronized list but must not emit a duplicate marker.
            ProductMovementRecorder.ExistingInstance?.RecordStudyEvent(
                "RoundTransition", success: true);
            ProductMovementRecorder.ExistingInstance?.RecordStudyEvent(
                "ShoppingListShown", success: true, reason: "pc_complete_list;quest_ordered_target_cards");
#endif
#if !MANAGER_SERVER
            SwitchButton(false, false);
#endif
            if (m_FormOpen)
                RequestTasksList();
        }

        private bool IsCurrentList(int generation)
        {
            return this != null && m_FormOpen && content != null && generation == m_ListGeneration;
        }

        private void OnTrialReady()
        {
            // 发送请求获取任务列表
            RequestTasksList();
        }

        #endregion

        [Header("Tasks List")]
        [Tooltip("任务项预制体")]
        public GameObject taskShowerPrefab; // 任务项预制体

        [Tooltip("任务列表父物体")]
        public Transform content; // Content（任务列表父物体）

        #region 列表

        // 通过方法动态加载任务数据
        private void OnTaskListReceived(List<TaskVo> taskVoList, object userData = null)
        {
            if (!m_FormOpen)
                return;
            if (userData == null || userData is not string || !(userData as string).Equals(GetType().FullName))
            {
                // 输出日志
                Log.Warning("⚠ 任务列表更新，但不是当前界面触发的，忽略。");
                return;
            }
            if (taskVoList == null || taskVoList.Count == 0)
            {
                Debug.LogWarning("⚠ 任务列表为空，可能已经没有要做的任务了。");
            }
            _ = UpdateTaskList(taskVoList);
        }

        /// <summary>
        /// 更新任务列表
        /// </summary>
        public async Task UpdateTaskList(List<TaskVo> taskVoList)
        {
            if (this == null || !m_FormOpen || content == null)
                return;
            int generation = ++m_ListGeneration;
            // SyncList updates may rebuild while an earlier image is still loading.
            var tasks = taskVoList == null ? new List<TaskVo>() : new List<TaskVo>(taskVoList);
            if (MainLogicSystem.ResearchProductLayoutActive
                && tasks.Count != ResearchStudyV4Rules.TaskCount
                && tasks.Count != ResearchShoppingRoundRules.TaskCount)
            {
                Log.Warning($"[ResearchRound] Shopping List has {tasks.Count} items while the active research protocol expects "
                    + $"{ResearchStudyV4Rules.TaskCount} (V4) or {ResearchShoppingRoundRules.TaskCount} (legacy). "
                    + "The list will remain empty until the layout/task handshake completes.");
            }
#if !MANAGER_SERVER
            string cueRoundToken = null;
            int cueTaskId = -1;
            if (MainLogicSystem.ResearchProductLayoutActive && ResearchStudyV4Rules.IsValid(tasks))
            {
                // Advance only from the authoritative list. The server adds
                // Archived when it confirms the current scanned item in the basket.
                TaskVo current;
                if (ResearchStudyV4Rules.TryGetCurrentTarget(tasks, out current))
                {
                    cueRoundToken = MainLogicSystem.QuestStudyReleasedToken;
                    cueTaskId = current.id;
                }
                else
                    current = tasks[tasks.Count - 1]; // final completed card stays until the next round
                tasks = new List<TaskVo> { current };
            }
            // Capture the initial menu state before asynchronous artwork loading.
            // Rebuilding the same card keeps the same trial and open interval.
            if (cueRoundToken != m_PalmTrialToken || cueTaskId != m_PalmTaskId)
            {
                m_PalmTrialToken = cueRoundToken;
                m_PalmTaskId = cueTaskId;
                if (m_PalmTrialToken != null && m_QuestPalmMenu != null)
                    TaskSystem.Instance.ReportQuestMenuBaseline(m_PalmTrialToken, m_PalmTaskId,
                        m_QuestPalmMenu.gameObject.activeInHierarchy, m_QuestPalmMenu.OpenedAutomatically);
            }
#endif
            ConfigureResearchShoppingGrid(tasks.Count);
            // 清空旧任务
            ClearOldTasks();
            //
            var isHasTask = tasks.Count > 0;
            var isAllTasksCompleted = isHasTask;
            // 创建新任务
            foreach (var taskVo in tasks)
            {
                if (!IsCurrentList(generation))
                    return;
                var taskShower = await CreateTaskItem(taskVo, generation);
                if (!IsCurrentList(generation))
                    return;
                // 
                if (taskShower == null)
                {
                    // 输出日志
                    Debug.LogWarning($"⚠ 任务{taskVo.id}创建失败，请检查任务配置。");
                    return;
                }
#if !MANAGER_SERVER
                if (!string.IsNullOrEmpty(cueRoundToken) && cueRoundToken == MainLogicSystem.QuestStudyReleasedToken
                    && taskShower.m_ProductImgShower != null && taskShower.m_ProductImgShower.sprite != null)
                {
                    m_QuestCueRoundToken = cueRoundToken;
                    m_QuestCueCard = taskShower;
                    RenderPipelineManager.endCameraRendering += OnQuestCueFrameRendered;
                }
#endif
                // 
                if (isAllTasksCompleted)
                {
                    isAllTasksCompleted = taskShower.IsCompleted;
                }
            }
#if !MANAGER_SERVER
            // 检查任务是否全部完成
            SwitchButton(isHasTask, isAllTasksCompleted);
#endif
        }

        /// <summary>
        /// Keep the study list at two columns even when a legacy prefab or a
        /// rebuilt UI form is used.  The authored prefab already contains a
        /// GridLayoutGroup; setting the contract at runtime makes the V4 eight
        /// target list deterministic on both PC and Quest without changing the
        /// legacy five-item flow.
        /// </summary>
        private void ConfigureResearchShoppingGrid(int taskCount)
        {
            if (content == null)
                return;

            var grid = content.GetComponent<GridLayoutGroup>();
            if (grid == null)
                return;
#if !MANAGER_SERVER
            RestoreQuestSingleCardLayout(grid);
#endif
            if (!MainLogicSystem.ResearchProductLayoutActive)
                return;

            grid.startCorner = GridLayoutGroup.Corner.UpperLeft;
            grid.startAxis = GridLayoutGroup.Axis.Horizontal;
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = 2;
#if !MANAGER_SERVER
            if (taskCount == 1)
            {
                ConfigureQuestSingleCardLayout(grid);
                return;
            }
#endif

            // The authored cards are intentionally large enough for the old
            // five-item list.  V4 has four rows, so keep all eight targets in
            // the visible Shopping List panel instead of pushing the last
            // row below the manager/Quest viewport.  Width remains close to
            // the authored card width, while the image/progress regions keep
            // their existing aspect-preserving behavior.
            if (taskCount == ResearchStudyV4Rules.TaskCount)
            {
#if MANAGER_SERVER
                grid.cellSize = new Vector2(145f, 106f);
                grid.spacing = new Vector2(9f, 6f);
#else
                grid.cellSize = new Vector2(175f, 160f);
                grid.spacing = new Vector2(10f, 8f);
#endif
            }

            // Preserve the authored card size.  Only increase the content
            // height when a V4 list adds the fourth row; the parent viewport
            // remains responsible for clipping/scrolling on smaller panels.
            var contentRect = content as RectTransform;
            if (contentRect == null)
                return;
            int rows = Mathf.Max(1, Mathf.CeilToInt(Mathf.Max(1, taskCount) / 2f));
            float requiredHeight = grid.padding.top + grid.padding.bottom
                + rows * grid.cellSize.y + Mathf.Max(0, rows - 1) * grid.spacing.y;
            if (contentRect.sizeDelta.y < requiredHeight)
            {
                Vector2 size = contentRect.sizeDelta;
                size.y = requiredHeight;
                contentRect.sizeDelta = size;
            }
        }

#if !MANAGER_SERVER
        private void OnPalmMenuVisibilityChanged(bool open, bool initial)
        {
            if (m_FormOpen && m_PalmTrialToken != null && m_PalmTrialToken == MainLogicSystem.QuestStudyReleasedToken)
                TaskSystem.Instance.ReportQuestMenuVisibility(m_PalmTrialToken, m_PalmTaskId, open, initial);
        }

        private void OnQuestCueFrameRendered(ScriptableRenderContext context, Camera camera)
        {
            if (this == null || m_QuestCueCard == null || !m_FormOpen
                || m_QuestCueRoundToken != MainLogicSystem.QuestStudyReleasedToken)
            {
                CancelQuestCueFrame();
                return;
            }
            if (m_QuestPalmMenu == null || !m_QuestPalmMenu.gameObject.activeInHierarchy || !Visible
                || !MainLogicSystem.ShoppingRoundInputAllowed || !QuestStudyPalmMenu.IsHeadsetEyeCamera(camera))
                return;

            Image image = m_QuestCueCard.m_ProductImgShower;
            if (image == null || !image.isActiveAndEnabled || image.sprite == null || image.canvas == null
                || !image.canvas.isActiveAndEnabled || !image.canvas.rootCanvas.isActiveAndEnabled
                || image.canvasRenderer.cull || image.canvasRenderer.GetInheritedAlpha() <= 0f
                || image.canvasRenderer.GetAlpha() <= 0f || image.color.a <= 0f || image.rectTransform.rect.width <= 0f
                || image.rectTransform.rect.height <= 0f
                || (camera.cullingMask & (1 << image.gameObject.layer)) == 0) return;

            // TaskItem's Simple Image submits a quad fitted to the sprite's
            // aspect ratio. Its RectTransform also contains empty margins.
            Mesh submitted = image.canvasRenderer.GetMesh();
            if (submitted == null || submitted.vertexCount != 4) return;
            submitted.GetVertices(m_CueCorners);
            for (int i = 0; i < m_CueCorners.Count; ++i)
                m_CueCorners[i] = image.rectTransform.TransformPoint(m_CueCorners[i]);
            bool left = (camera.stereoTargetEye & StereoTargetEyeMask.Left) != 0
                && camera.stereoActiveEye != Camera.MonoOrStereoscopicEye.Right;
            bool right = (camera.stereoTargetEye & StereoTargetEyeMask.Right) != 0
                && camera.stereoActiveEye != Camera.MonoOrStereoscopicEye.Left;
            if (!(left && InEyeFrustum(camera, Camera.StereoscopicEye.Left))
                && !(right && InEyeFrustum(camera, Camera.StereoscopicEye.Right))) return;

            TaskSystem.Instance?.ReportQuestCuePresented(m_QuestCueRoundToken, m_QuestCueCard.m_TaskID);
            CancelQuestCueFrame();
        }

        private bool InEyeFrustum(Camera camera, Camera.StereoscopicEye eye)
        {
            GeometryUtility.CalculateFrustumPlanes(camera.GetStereoProjectionMatrix(eye)
                * camera.GetStereoViewMatrix(eye), m_CueFrustum);
            // Clip the rotated wrist card itself; its world-space bounding box
            // can touch the view even while the entire artwork is off-screen.
            Vector3[] input = m_CueClipA, output = m_CueClipB;
            m_CueCorners.CopyTo(input);
            int count = 4;
            foreach (var plane in m_CueFrustum)
            {
                int written = 0;
                Vector3 previous = input[count - 1];
                float from = plane.GetDistanceToPoint(previous);
                for (int i = 0; i < count; ++i)
                {
                    Vector3 current = input[i];
                    float to = plane.GetDistanceToPoint(current);
                    if ((from >= 0f) != (to >= 0f))
                        output[written++] = Vector3.LerpUnclamped(previous, current, from / (from - to));
                    if (to >= 0f) output[written++] = current;
                    previous = current;
                    from = to;
                }
                if (written < 3) return false;
                count = written;
                var swap = input;
                input = output;
                output = swap;
            }
            return true;
        }

        private void CancelQuestCueFrame()
        {
            if (m_QuestCueRoundToken == null) return;
            RenderPipelineManager.endCameraRendering -= OnQuestCueFrameRendered;
            m_QuestCueRoundToken = null;
            m_QuestCueCard = null;
        }

        private void ConfigureQuestSingleCardLayout(GridLayoutGroup grid)
        {
            var contentRect = content as RectTransform;
            var viewport = content.parent as RectTransform;
            if (contentRect == null || viewport == null)
                return;

            // Reuse the existing wrist-menu viewport; neither its world pose nor
            // the overall panel footprint changes. One target uses the space
            // previously reserved for the two-column shopping list.
            m_PreSingleCardCellSize = grid.cellSize;
            m_PreSingleCardSpacing = grid.spacing;
            m_PreSingleCardPadding = grid.padding;
            m_PreSingleCardAlignment = grid.childAlignment;
            m_PreSingleCardContentSize = contentRect.sizeDelta;
            m_QuestSingleCardLayoutApplied = true;
            grid.constraintCount = 1;
            grid.childAlignment = TextAnchor.UpperCenter;
            grid.padding = new RectOffset(8, 8, 8, 8);
            grid.spacing = Vector2.zero;
            Vector2 available = viewport.rect.size;
            grid.cellSize = new Vector2(Mathf.Max(1f, available.x - grid.padding.horizontal),
                Mathf.Max(1f, available.y - grid.padding.vertical));
            contentRect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, available.x);
            contentRect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, available.y);
        }

        private void RestoreQuestSingleCardLayout(GridLayoutGroup grid)
        {
            if (!m_QuestSingleCardLayoutApplied)
                return;
            grid.cellSize = m_PreSingleCardCellSize;
            grid.spacing = m_PreSingleCardSpacing;
            grid.padding = m_PreSingleCardPadding;
            grid.childAlignment = m_PreSingleCardAlignment;
            grid.constraintCount = 2;
            if (content is RectTransform rect) rect.sizeDelta = m_PreSingleCardContentSize;
            m_QuestSingleCardLayoutApplied = false;
        }
#endif

        private void RequestTasksList()
        {
            if (this == null || !m_FormOpen)
                return;
            var status = MainLogicSystem.ResearchProductLayoutActive
                ? ETaskStatus.UnCompleted | ETaskStatus.Completed | ETaskStatus.Failed | ETaskStatus.Archived
                : ETaskStatus.UnCompleted;
            GameEvent.EventMgr.GetInterface<ITaskLogicEvent>().GetTaskList(-1, status, true, GetType().FullName);
        }

        private void OnTaskListUpdate()
        {
            // 任务系统告诉我们任务列表更新了，我们重新获取任务列表
            RequestTasksList();
        }

        #endregion

        #region 切换结果界面

        /// <summary>
        /// 切换结果
        /// </summary>
        private async Task GoToResult()
        {
            if (this == null || !m_FormOpen || !MainLogicSystem.ShoppingRoundInputAllowed
                || MainLogicSystem.ResearchProductLayoutActive || m_ResultOpening)
                return;
            int operation = m_OperationGeneration;
            m_ResultOpening = true;
            try
            {
                // 准备数据
                // 消耗时间，用00:00:00表示，基于当前时间与m_StartTime计算。
                var caosTime = Time.time - m_StartTime;
                var hour = (int)caosTime / 3600;
                var minute = (int)(caosTime % 3600) / 60;
                var second = (int)(caosTime % 3600) % 60;
                var timeStr = $"{hour:D2}:{minute:D2}:{second:D2}";
                // 统计任务数量
                var completedTasksQty = 0;
                foreach (var taskVo in m_TaskStatistics)
                {
                    if (taskVo.Value)
                    {
                        completedTasksQty++;
                    }
                }
                // 装载数据
                var data = new Dictionary<string, object>
                    {
                        { "CostTime", timeStr },
                        { "CompletedTasksQty", completedTasksQty},
                        { "TotalTasksQty", m_TaskStatistics.Count},
                    };
#if MANAGER_SERVER
                // 打开任务结算界面
                var resultForm = await GameModule.UI.OpenUIFormAsync("Assets/AssetRaw/UI/Server/TaskS/SupermarketTasksResultForm.prefab", "UI", 0, false, data);
#else
                // 同步管理端
                GameModule.Event.Fire(NetSyncStateWillChangeEventArgs.EventId, NetSyncStateWillChangeEventArgs.Create("GoToResult", null));
                // 打开任务结算界面
                var resultForm = await GameModule.UI.OpenUIFormAsync("Assets/AssetRaw/UI/Client/TaskC/SupermarketTasksResultForm.prefab", "3DUIInHand", 0, false, data);
#endif
                if (this == null || !m_FormOpen || operation != m_OperationGeneration
                    || !MainLogicSystem.ShoppingRoundInputAllowed
                    || MainLogicSystem.ResearchProductLayoutActive)
                {
                    if (resultForm != null)
                        GameModule.UI.CloseUIForm(resultForm);
                    return;
                }
                // 关闭任务列表界面
                GameModule.UI.CloseUIForm(GetComponent<UIForm>());
            }
            finally
            {
                if (this != null)
                    m_ResultOpening = false;
            }
        }

        #endregion

#if MANAGER_SERVER
        #region Mirror

        /// <summary>
        /// 网络同步状态改变后
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void OnNetSyncStateChanged(object sender, GameEventArgs e)
        {
            var ne = (NetSyncStateChangedEventArgs)e;
            if (ne == null)
            {
                return;
            }
            if (ne.StateName != "GoToResult")
            {
                return;
            }
            // 
            _ = GoToResult();
        }

        #endregion  
#endif

        #region 任务操作

        [Header("Task Operation")]
        [Tooltip("放弃任务")]
        [SerializeField]
        private Button m_GiveUpButton;

        /// <summary>
        /// 是否为操作更新
        /// </summary>
        private bool m_IsOperatorUpdate = false;

#if !MANAGER_SERVER
        /// <summary>
        /// 放弃任务
        /// </summary>
        private void OnGiveUpTaskClick()
        {
            if (!m_FormOpen || !MainLogicSystem.ShoppingRoundInputAllowed || MainLogicSystem.ResearchProductLayoutActive)
                return;
            // 先禁用按钮，避免重复点击
            m_GiveUpButton.interactable = false;
            // 放弃未完成的任务
            foreach (Transform child in content)
            {
                var taskShower = child.GetComponent<TaskShowerController>();
                if (!taskShower.IsCompleted)
                {
                    GameEvent.EventMgr.GetInterface<ITaskLogicEvent>().GiveUp(taskShower.m_TaskID);
                }
                // 归档任务
                GameEvent.EventMgr.GetInterface<ITaskLogicEvent>().Archive(taskShower.m_TaskID);
            }
            // 
            _ = RefreshTaskList(
                // 刷新后重新启用按钮
                () => m_GiveUpButton.interactable = true
                );
        }
#endif

        [Tooltip("完成任务")]
        [SerializeField]
        private Button m_CompletedButton;

#if !MANAGER_SERVER
        /// <summary>
        /// 完成任务
        /// </summary>
        private void OnCompletedTaskClick()
        {
            if (!m_FormOpen || !MainLogicSystem.ShoppingRoundInputAllowed || MainLogicSystem.ResearchProductLayoutActive)
                return;
            // 先禁用按钮，避免重复点击
            m_CompletedButton.interactable = false;
            // 归档所有的任务
            ArchiveAllTasks();
            // 
            _ = RefreshTaskList(
                // 刷新后重新启用按钮
                () => m_CompletedButton.interactable = true
                );
        }

        /// <summary>
        /// 刷新任务列表
        /// </summary>
        /// <returns></returns>
        private async Task RefreshTaskList(Action onRefreshed = null)
        {
            if (!MainLogicSystem.ShoppingRoundInputAllowed || MainLogicSystem.ResearchProductLayoutActive)
                return;
            int operation = m_OperationGeneration;
            // TODO 临时：等服务端处理完再刷新，这里可以优化，万一服务端处理慢了，这里就获取的就不是最新数据了。
            await UniTask.Delay(1000);
            if (this == null || !m_FormOpen || operation != m_OperationGeneration
                || !MainLogicSystem.ShoppingRoundInputAllowed
                || MainLogicSystem.ResearchProductLayoutActive)
                return;
            // 清空购物篮
            GameEvent.EventMgr.GetInterface<IActorLogicEvent>().ClearShoppingBasket();
            // 获取下一个批任务
            RequestTasksList();

            // 标记为操作更新
            m_IsOperatorUpdate = true;
            // 
            onRefreshed?.Invoke();
        }

        /// <summary>
        /// 切换按钮
        /// </summary>
        /// <param name="isHasTask"></param>
        /// <param name="isAllCompleted"></param>
        private void SwitchButton(bool isHasTask, bool isAllCompleted)
        {
            if (MainLogicSystem.ResearchProductLayoutActive)
            {
                if (m_CompletedButton != null)
                {
                    m_CompletedButton.interactable = false;
                    m_CompletedButton.gameObject.SetActive(false);
                }
                if (m_GiveUpButton != null)
                {
                    m_GiveUpButton.interactable = false;
                    m_GiveUpButton.gameObject.SetActive(false);
                }
                return;
            }
            m_CompletedButton.interactable = isHasTask && MainLogicSystem.ShoppingRoundInputAllowed;
            m_CompletedButton.gameObject.SetActive(isAllCompleted);
            m_GiveUpButton.interactable = isHasTask && MainLogicSystem.ShoppingRoundInputAllowed;
            m_GiveUpButton.gameObject.SetActive(!isAllCompleted);
        }

#endif

        /// <summary>
        /// 归档当前任务列表任务
        /// </summary>
        private void ArchiveAllTasks()
        {
            if (!MainLogicSystem.ShoppingRoundInputAllowed || MainLogicSystem.ResearchProductLayoutActive)
                return;
            foreach (Transform child in content)
            {
                var taskShower = child.GetComponent<TaskShowerController>();
                GameEvent.EventMgr.GetInterface<ITaskLogicEvent>().Archive(taskShower.m_TaskID);
            }
        }

#if DEBUG_TASK_LIST_FORM
        /// <summary>
        /// 放弃当前任务列表任务
        /// </summary>
        private void GiveUpAllTasks()
        {
            if (!MainLogicSystem.ShoppingRoundInputAllowed || MainLogicSystem.ResearchProductLayoutActive)
                return;
            foreach (Transform child in content)
            {
                var taskShower = child.GetComponent<TaskShowerController>();
                GameEvent.EventMgr.GetInterface<ITaskLogicEvent>().GiveUp(taskShower.m_TaskID);
            }
        }
#endif

        #endregion

        #region 任务

        /// <summary>
        /// 创建单个任务项
        /// </summary>
        private async Task<TaskShowerController> CreateTaskItem(TaskVo task, int generation)
        {
            // TODO: 希望在服务端生成
            // 生成任务项
            GameObject newTask = Instantiate(taskShowerPrefab, content.transform);
            //#if !MANAGER_SERVER
            //            // 同步在服务端生成
            //            GameModule.Event.Fire(CreateNetObjEventArgs.EventId, CreateNetObjEventArgs.Create(newTask));
            //#endif      
            // 将对象名称设置为任务ID
            newTask.name = task.id.ToString();
            // 获取任务项
            await UpdateTaskItemInfo(newTask.GetComponent<TaskShowerController>(), task, generation);
            // 
            if (IsCurrentList(generation) && newTask != null)
            {
                return newTask.GetComponent<TaskShowerController>();
            }
            return null;
        }

        /// <summary>
        /// 任务更新
        /// </summary>
        private void OnTaskUpdate(TaskVo task)
        {
            _ = UpdateTaskAsync(task);
        }

        private async Task UpdateTaskAsync(TaskVo task)
        {
            int generation = m_ListGeneration;
            if (!IsCurrentList(generation))
                return;
            var isFound = false;
            //
            var isHasTask = content.childCount > 0;
            var isAllTasksCompleted = isHasTask;
#if MANAGER_SERVER
            // 是否已无任务可完成，即所有任务，要么已经完成，要么已放弃，要么已归档
            // TODO 先简化为已归档就行
            var isNotTaskCanComplete = true;
#endif
            // 查找列表中匹配的任务项
            foreach (Transform child in content)
            {
                var taskShower = child.GetComponent<TaskShowerController>();
                if (taskShower == null)
                    continue;
                if (taskShower.m_TaskID == task.id)
                {
                    isFound = true;
                    await UpdateTaskItemInfo(taskShower, task, generation);
                    if (!IsCurrentList(generation) || taskShower == null)
                        return;
                    // 检查剩余任务都完成了
                }
                // 检查任务都完成了
                if (isAllTasksCompleted)
                {
                    isAllTasksCompleted = taskShower.IsCompleted;
                }
#if MANAGER_SERVER
                // 检查任务都归档了
                if (isNotTaskCanComplete)
                {
                    isNotTaskCanComplete = (taskShower.Status & ETaskStatus.Archived) > 0;
                }
#endif
            }

            if (!isFound)
            {
                // The item may not have been instantiated yet by an image-loading list build.
                if (MainLogicSystem.ResearchProductLayoutActive)
                {
                    RequestTasksList();
                    return;
                }
                // 输出日志
                Debug.LogWarning($"任务更新，但未找到匹配任务(ID:{task.id})的任务项");
                return;
            }
#if MANAGER_SERVER
            // 如已无任务可完成
            if (isNotTaskCanComplete && !MainLogicSystem.ResearchProductLayoutActive)
            {
                // 输出日志
                Debug.LogWarning($"任务更新，但已无任务可完成");
                // 自动获取下一个批任务
                RequestTasksList();
            }
#else
            // 检查任务是否全部完成
            SwitchButton(isHasTask, isAllTasksCompleted);
#endif

        }

        /// <summary>
        /// 更新任务项信息
        /// </summary>
        private async Task UpdateTaskItemInfo(TaskShowerController taskShower, TaskVo task, int generation)
        {
            if (!IsCurrentList(generation) || taskShower == null)
                return;
            taskShower.m_TaskID = task.id;
            // Apply state before awaiting artwork: an older image completion must
            // never overwrite a newer progress update or a reset round.
            taskShower.SetProgress(task.progress, task.target); // 设置进度
            bool failed = (task.Status & ETaskStatus.Failed) > 0;
            taskShower.SetCompletedStatus(!failed && (task.Status & ETaskStatus.Completed) > 0); // 设置是否完成
            taskShower.SetFailedStatus(failed);
            // 设置任务状态
            taskShower.Status = task.Status;

            // 更新统计
            // 如有就更新，没有就添加
            if (m_TaskStatistics.ContainsKey(task.id))
            {
                m_TaskStatistics[task.id] = taskShower.IsCompleted;
            }
            else
            {
                m_TaskStatistics.Add(task.id, taskShower.IsCompleted);
            }
#if !MANAGER_SERVER
            if (IsCurrentList(generation) && taskShower != null && task.GroupId == ResearchStudyV4Rules.GroupId)
            {
                // The final card remains an explicit waiting state, not an
                // empty list that could look like another loading failure.
                taskShower.m_CurrentProgressShower.text = (task.Status & ETaskStatus.Archived) != 0
                    ? "本轮完成"
                    : (task.Status & ETaskStatus.Completed) != 0 ? "正在确认" : "待完成";
            }
#endif
            await taskShower.SetImage(task.imageUrl);
        }

        /// <summary>
        /// 清空旧任务
        /// </summary>
        private void ClearOldTasks()
        {
#if !MANAGER_SERVER
            CancelQuestCueFrame();
#endif
            if (content == null)
                return;
            // Destroy is deferred until end of frame. Detach immediately so a
            // second rebuild cannot enumerate the old and new rows together.
            while (content.childCount > 0)
            {
                var child = content.GetChild(0);
                child.gameObject.SetActive(false);
                child.SetParent(null, false);
                Destroy(child.gameObject);
            }
        }

#endregion

        #region 视角修正

        [Header("View Adjustment")]
        [SerializeField]
        private Button m_ViewAdjustmentButton;

        /// <summary>
        /// 视角修正
        /// </summary>
        private void OnViewAdjustmentClick()
        {
            GameEvent.EventMgr.GetInterface<IActorLogicEvent>().FixViewByMotionCapture();
        }

        #endregion

        #region 生命期

        protected override void OnOpen(object userData)
        {
            base.OnOpen(userData);
            m_FormOpen = true;
#if !MANAGER_SERVER
            m_QuestPalmMenu = GetComponentInParent<QuestStudyPalmMenu>(true);
            if (m_QuestPalmMenu != null)
                m_QuestPalmMenu.VisibilityChanged += OnPalmMenuVisibilityChanged;
#endif
            // 
            // 监听任务列表更新事件
            GameEvent.AddEventListener<List<TaskVo>, object>(ITaskLogicEvent_Event.OnGetTaskListReturn, OnTaskListReceived);
            // 监听任务列表更新事件
            GameEvent.AddEventListener(ITaskLogicEvent_Event.OnTaskListUpdate, OnTaskListUpdate);
            // 监听任务更新事件
            GameEvent.AddEventListener<TaskVo>(ITaskLogicEvent_Event.OnTaskUpdate, OnTaskUpdate);
            // 监听试验就绪事件
            GameEvent.AddEventListener(IActorLogicEvent_Event.OnTrialReady, OnTrialReady);
            // 监听结算完成事件
            GameEvent.AddEventListener(IActorLogicEvent_Event.OnSettlementCompleted, OnSettlementCompleted);
#if MANAGER_SERVER
            // 监听网络同步状态改变后事件
            GameModule.Event.Subscribe(NetSyncStateChangedEventArgs.EventId, OnNetSyncStateChanged);
#else
            //
            m_GiveUpButton.onClick.AddListener(OnGiveUpTaskClick);
            m_ViewAdjustmentButton.onClick.AddListener(OnViewAdjustmentClick);
            m_CompletedButton.onClick.AddListener(OnCompletedTaskClick);
#endif

            // 初始化任务
            Init();
            if (MainLogicSystem.ResearchProductLayoutActive)
                RequestTasksList();
#if !MANAGER_SERVER
            if (MainLogicSystem.ResearchProductLayoutActive)
                SwitchButton(false, false);
#endif
        }

        /// <summary>
        /// 结算完成后刷新购物清单。
        ///
        /// 超市场景的初始化五项任务是进入研究轮次前的热身流程；
        /// 每一次商品结算都必须保留清单和场景，不能像旧版一样立刻
        /// 打开结果页并关闭菜单，否则 PC 端无法继续加载 Start/Round。
        /// 研究轮次同样沿用这一刷新路径，结果由采集记录保存。
        /// </summary>
        private void OnSettlementCompleted()
        {
            // Fired only after the authoritative SyncList confirms completion.
            // The next task/card is selected from that synchronized list.
            RequestTasksList();
        }

#if DEBUG_TASK_LIST_FORM
        public override void OnUpdate(float elapseSeconds, float realElapseSeconds)
        {
            base.OnUpdate(elapseSeconds, realElapseSeconds);

#if !MANAGER_SERVER
            // 测试完成任务
            if (Input.GetKeyDown(KeyCode.C))
            {
                OnCompletedTaskClick();
                // 输出日志
                Debug.Log("[测试]完成任务");
            }
            // 测试放弃任务
            if (Input.GetKeyDown(KeyCode.G))
            {
                OnGiveUpTaskClick();
                // 输出日志
                Debug.Log("[测试]放弃任务");
            }
#endif
            // 测试获取任务
            if (Input.GetKeyDown(KeyCode.R))
            {
                RequestTasksList();
                // 输出日志
                Debug.Log("[测试]获取任务列表");
            }
            // 测试归档所有任务
            if (Input.GetKeyDown(KeyCode.A))
            {
                GiveUpAllTasks();
                ArchiveAllTasks();
                // 输出日志
                Debug.Log("[测试]放弃并归档所有任务");
            }
            // 测试跳转到任务结算界面
            if (Input.GetKeyDown(KeyCode.T))
            {
                _ = GoToResult();
            }
        }
#endif

        public override void OnClose(bool isShutdown, object userData)
        {
            m_FormOpen = false;
#if !MANAGER_SERVER
            if (m_QuestPalmMenu != null)
                m_QuestPalmMenu.VisibilityChanged -= OnPalmMenuVisibilityChanged;
            m_QuestPalmMenu = null;
            m_PalmTrialToken = null;
            m_PalmTaskId = -1;
#endif
            ++m_ListGeneration;
            ++m_OperationGeneration;
            // 移除任务列表更新事件监听
            GameEvent.RemoveEventListener<List<TaskVo>, object>(ITaskLogicEvent_Event.OnGetTaskListReturn, OnTaskListReceived);
            // 移除任务列表更新事件监听
            GameEvent.RemoveEventListener(ITaskLogicEvent_Event.OnTaskListUpdate, OnTaskListUpdate);
            // 移除任务更新事件监听
            GameEvent.RemoveEventListener<TaskVo>(ITaskLogicEvent_Event.OnTaskUpdate, OnTaskUpdate);
            // 移除试验就绪事件监听
            GameEvent.RemoveEventListener(IActorLogicEvent_Event.OnTrialReady, OnTrialReady);
            // 移除结算完成事件监听
            GameEvent.RemoveEventListener(IActorLogicEvent_Event.OnSettlementCompleted, OnSettlementCompleted);
#if MANAGER_SERVER
            // 移除网络同步状态改变后事件监听
            GameModule.Event.Unsubscribe(NetSyncStateChangedEventArgs.EventId, OnNetSyncStateChanged);
#else

            //
            m_GiveUpButton.onClick.RemoveListener(OnGiveUpTaskClick);
            m_ViewAdjustmentButton.onClick.RemoveListener(OnViewAdjustmentClick);
            m_CompletedButton.onClick.RemoveListener(OnCompletedTaskClick);
#endif
            // 清空任务列表
            ClearOldTasks();
            // 
            base.OnClose(isShutdown, userData);
        }

        #endregion
    }

}

