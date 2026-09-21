using GameFramework.Event;
using GameMain;
using System.Collections.Generic;
using UnityEngine;
using UnityGameFramework.Runtime;

namespace GameLogic
{
    public class TargetPointsManager : MonoBehaviour
    {
        #region 任务

        // Coalesce SyncList bursts and teleport callbacks. Always query the latest
        // ordered state after event delivery, rather than activating an OP_SET item.
        private bool m_RefreshRequested;

        private void OnTaskListReceived(List<TaskVo> tasksList, object userData)
        {
            if (userData == null || userData is not string || !(userData as string).Equals(GetType().FullName))
            {
                return;
            }
            if (!isActiveAndEnabled || tasksList == null)
            {
                return;
            }
            TargetPoint nextPoint = null;
            foreach (var task in tasksList)
            {
                if (task.Status != ETaskStatus.UnCompleted)
                {
                    continue;
                }
                if (m_TargetPointsList.TryGetValue(task.name, out var targetPoint))
                {
                    targetPoint.SetTaskId(task.id);
                    // A local completion can precede the server's OP_SET. Do not
                    // re-show/re-trigger that same task while awaiting its echo.
                    if (!targetPoint.IsAwaitingCompletion)
                    {
                        nextPoint = targetPoint;
                    }
                }
                else
                {
                    Log.Warning($"街道任务没有匹配的目标点：{task.name}，TaskId:{task.id}");
                }
                break;
            }

            // Empty lists (including task removal) hide stale points. Only the
            // first unfinished task may be active on either PC or Quest.
            foreach (var point in m_TargetPointsList.Values)
            {
                bool shouldBeActive = point == nextPoint;
                if (point.gameObject.activeSelf == shouldBeActive)
                {
                    continue;
                }
                point.gameObject.SetActive(shouldBeActive);
                if (shouldBeActive)
                {
                    Log.Info("激活目标点: " + point.ToString());
                }
            }
        }

        /// <summary>
        /// 获取下一批任务列表
        /// </summary>
        public void RequestNextTaskList()
        {
            if (isActiveAndEnabled)
            {
                m_RefreshRequested = true;
            }
        }

        private void OnTaskListUpdate()
        {
            RequestNextTaskList();
        }

        /// <summary>
        /// 任务更新
        /// </summary>
        private void OnTaskUpdate(TaskVo task)
        {
#if MANAGER_SERVER
            if (task.Status == ETaskStatus.Completed
                && m_TargetPointsList.TryGetValue(task.name, out var point))
            {
                point.FollowParticipantCompletion(task.id);
            }
#endif
            RequestNextTaskList();
        }

        #endregion

        #region 目标点

        /// <summary>
        /// 目标点列表
        /// </summary>
        private readonly Dictionary<string, TargetPoint> m_TargetPointsList = new();

        /// <summary>
        /// 初始化目标点
        /// </summary>
        private void InitTargetPoints()
        {
            // 从子对象中获取目标点
            foreach (Transform child in transform)
            {
                var targetPoint = child.GetComponent<TargetPoint>();
                m_TargetPointsList.Add(targetPoint.gameObject.name, targetPoint);
            }
        }

        #endregion

        private void OnTrialReady()
        {
            // 发送请求获取任务列表
            RequestNextTaskList();
        }

        /// <summary>
        /// 传送角色完成
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void OnTeleportPlayer(object sender, GameEventArgs e)
        {
            TeleportPlayerEventArgs ne = (TeleportPlayerEventArgs)e;
            if (ne == null)
            {
                return;
            }
            // 传送成功，发送请求获取下一批任务列表
            RequestNextTaskList();
        }

        #region U3D

        private void Awake()
        {
            InitTargetPoints();
        }

        private void OnEnable()
        {
            // 监听任务列表更新事件
            GameEvent.AddEventListener<List<TaskVo>, object>(ITaskLogicEvent_Event.OnGetTaskListReturn, OnTaskListReceived);
            // Late Mirror spawn/initial snapshot and OP_ADD also need to activate
            // points, not just refresh the task-list UI.
            GameEvent.AddEventListener(ITaskLogicEvent_Event.OnTaskListUpdate, OnTaskListUpdate);
            // 监听任务更新事件
            GameEvent.AddEventListener<TaskVo>(ITaskLogicEvent_Event.OnTaskUpdate, OnTaskUpdate);
            // 监听试验就绪事件
            GameEvent.AddEventListener(IActorLogicEvent_Event.OnTrialReady, OnTrialReady);
            // 监听传送事件
            GameModule.Event.Subscribe(TeleportPlayerEventArgs.EventId, OnTeleportPlayer);
            RequestNextTaskList();
        }

        private void LateUpdate()
        {
            if (!m_RefreshRequested)
            {
                return;
            }
            m_RefreshRequested = false;
            GameEvent.EventMgr.GetInterface<ITaskLogicEvent>().GetTaskList(
                1, ETaskStatus.UnCompleted, false, GetType().FullName);
        }

        private void OnDisable()
        {
            // 取消监听任务列表更新事件
            GameEvent.RemoveEventListener<List<TaskVo>, object>(ITaskLogicEvent_Event.OnGetTaskListReturn, OnTaskListReceived);
            GameEvent.RemoveEventListener(ITaskLogicEvent_Event.OnTaskListUpdate, OnTaskListUpdate);
            // 移除任务更新事件监听
            GameEvent.RemoveEventListener<TaskVo>(ITaskLogicEvent_Event.OnTaskUpdate, OnTaskUpdate);
            // 取消监听试验就绪事件
            GameEvent.RemoveEventListener(IActorLogicEvent_Event.OnTrialReady, OnTrialReady);
            // 取消监听传送事件
            GameModule.Event.Unsubscribe(TeleportPlayerEventArgs.EventId, OnTeleportPlayer);
            m_RefreshRequested = false;
        }

        #endregion
    }
}
