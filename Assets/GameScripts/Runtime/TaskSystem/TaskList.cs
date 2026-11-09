using Mirror;
using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityGameFramework.Runtime;

namespace GameLogic
{
    /// <summary>
    /// 同步任务列表
    /// </summary>
    public class TaskList : NetworkBehaviour
    {
        /// <summary>
        /// TODO （可同步）任务列表（目前仅能放在AOT层，否则会无法找到NetworkWriter解析，时间关系，原因未知）
        /// </summary>
        public readonly SyncList<TaskVo> m_TaskList = new();

        // Unique per Load/Restart, including restarting the same layout/round.
        // A delayed checkout must never apply to a newly reset task list.
        [SyncVar] public string ResearchRoundToken = "";
        // The authoritative server writes the product which caused the latest
        // atomic success/failure transition.  These low-frequency sync vars
        // let the PC recorder retain the actual scanned SKU without adding a
        // second network event or changing TaskVo/hash compatibility.
        [SyncVar] public int LastStudySettledProductId = -1;
        [SyncVar] public bool LastStudySettlementFailed;
        private readonly HashSet<int> m_StudySettledProductIds = new HashSet<int>();
        public event Action<string, TaskVo, int, QuestTrialObservation> QuestTrialMark;
        // TrySubmitStudyBasketAttempt archives with a synchronous server-side OP_SET.
        // Expose its source stamp only during that callback.
        public QuestTrialStamp SettlingQuestStamp { get; private set; }

        [Command(requiresAuthority = false)]
        public void ReportQuestTrialMark(string token, int taskId, int sequence, QuestTrialObservation mark)
        {
            if (string.IsNullOrEmpty(token) || token != ResearchRoundToken || !mark.Stamp.IsValid
                || sequence < 1 || sequence > m_TaskList.Count) return;
            TaskVo task = m_TaskList[sequence - 1];
            if (task.id != taskId || task.GroupId != ResearchStudyV4Rules.GroupId) return;
            bool menu = mark.Kind == QuestTrialMarker.MenuOpened || mark.Kind == QuestTrialMarker.MenuClosed
                || mark.Kind == QuestTrialMarker.MenuBaseline;
            if (!menu && (!ResearchStudyV4Rules.TryGetCurrentTarget(m_TaskList, out TaskVo current)
                || current.id != taskId)) return;
            bool grab = mark.Kind == QuestTrialMarker.StableGrab || mark.Kind == QuestTrialMarker.GrabSelect
                || mark.Kind == QuestTrialMarker.GrabEndedBeforeConfirmation;
            if (grab && (mark.ProductId < 0 || !task.MatchesTarget(mark.ProductId)
                || mark.GrabStartUs < 0 || mark.GrabStartUs > mark.Stamp.QuestUs)) return;
            QuestTrialMark?.Invoke(token, task, sequence, mark);
        }

        public void SubmitTimedStudyBasketAttempt(string token, int taskId, int productId, double questSeconds)
        {
            int index = m_TaskList.FindIndex(task => task.id == taskId);
            if (index >= 0) CmdTimedStudyBasketAttempt(token, index + 1, taskId, productId, QuestTrialStamp.Capture(questSeconds));
        }

        [Command(requiresAuthority = false)]
        private void CmdTimedStudyBasketAttempt(string token, int sequence, int taskId, int productId, QuestTrialStamp stamp)
        {
            if (!TrySubmitTimedStudyBasketAttempt(token, sequence, taskId, productId, stamp))
                Log.Warning("[StudyQueue] Rejected basket attempt: task=" + taskId + ", product=" + productId);
        }

        public bool TrySubmitTimedStudyBasketAttempt(string token, int sequence, int taskId, int productId, QuestTrialStamp stamp)
        {
            if (sequence < 1 || sequence > m_TaskList.Count || m_TaskList[sequence - 1].id != taskId) return false;
            SettlingQuestStamp = stamp;
            try
            {
                return TrySubmitStudyBasketAttempt(token, taskId, productId);
            }
            finally { SettlingQuestStamp = default; }
        }

        public void SetResearchRoundToken(string token)
        {
            if (ResearchRoundToken != token) m_StudySettledProductIds.Clear();
            ResearchRoundToken = token;
            LastStudySettledProductId = -1;
            LastStudySettlementFailed = false;
        }

        [Command(requiresAuthority = false)]
        public void SettleResearchTarget(string roundToken, int expectedTaskId)
        {
            if (!TrySettleResearchTarget(roundToken, expectedTaskId))
                Log.Warning("[StudyQueue] Checkout rejected: stale round, wrong target or target not yet in basket.");
        }

        public bool TrySettleResearchTarget(string roundToken, int expectedTaskId)
        {
            if (string.IsNullOrEmpty(roundToken) || roundToken != ResearchRoundToken
                || !ResearchStudyV4Rules.TryGetCurrentTarget(m_TaskList, out TaskVo current)
                || current.id != expectedTaskId || current.progress < current.target
                || (current.Status & ETaskStatus.Completed) == 0)
                return false;
            current.Status = ETaskStatus.Completed | ETaskStatus.Archived;
            int index = m_TaskList.FindIndex(task => task.id == expectedTaskId);
            m_TaskList[index] = current;
            Log.Info("[StudyQueue] Checkout confirmed: task=" + expectedTaskId + ", sequence=" + (index + 1));
            return true;
        }

        #region 添加任务

        [Command(requiresAuthority = false)]
        public void Add(TaskVo task)
        {
            // 输出日志
            Log.Info($"添加任务:{task.id}");
            // 添加任务
            m_TaskList.Add(task);
        }

        [Command(requiresAuthority = false)]
        public void AddList(List<TaskVo> list)
        {
            // 输出日志
            Log.Info($"添加任务列表:{(list != null ? list.Count : string.Empty)}");
            // 添加任务列表
            m_TaskList.AddRange(list);
        }

        #endregion

        #region 删除任务

        [Command(requiresAuthority = false)]
        public void Remove(int id)
        {
            // 输出日志
            Log.Info($"删除任务,id={id}");
            // 根据id获取任务
            var index = m_TaskList.FindIndex(itor => itor.id == id);
            if (index < 0) return;
            m_TaskList.RemoveAt(index);
        }

        [Command(requiresAuthority = false)]
        public void Clear()
        {
            // 输出日志
            Log.Info("清空任务列表");
            m_TaskList.Clear();
        }

        #endregion

        #region 修改任务

        /// <summary>
        /// 获取任务
        /// </summary>
        /// <param name="id"></param>
        /// <param name="progressDelta">进度变化量</param>
        [Command(requiresAuthority = false)]
        public void UpdateProgress(int id, int progressDelta)
        {
            if (ResearchStudyV4Rules.IsValid(m_TaskList)) return; // Token-protected API below owns V4 progress.
            ApplyProgress(id, progressDelta);
        }

        private void ApplyProgress(int id, int progressDelta)
        {
            // 输出日志
            Log.Info($"更新任务进度,id={id},进度变化量={progressDelta}");
            // 根据id获取任务，要求任务状态不能是放弃或归档
            var task = GetTaskVo(id, true, task => { 
                task.UpdateProgress(progressDelta); 
                return task;
            });
            if (task == null)
            {
                Log.Warning($"未找到任务数据,id={id}");
                return;
            }
        }

        /// <summary>
        /// 更新任务
        /// </summary>
        /// <param name="targetId">目标物品ID</param>
        /// <param name="progressDelta">追加进度</param>
        [Command(requiresAuthority = false)]
        public void UpdateTaskProgressByTargetObj(int targetId, int progressDelta)
        {
            if (ResearchStudyV4Rules.IsValid(m_TaskList)) return; // V4 requires a round token.
            // 输出日志
            Log.Info($"更新任务进度,商品id={targetId},追加进度={progressDelta}");
            // 根据proId获取任务，要求任务状态不能是放弃或归档
            foreach (var task in m_TaskList)
            {
                if ((task.Status & ETaskStatus.Abandoned) == 0 && (task.Status & ETaskStatus.Archived) == 0
                    && task.MatchesTarget(targetId))
                {
                    ApplyProgress(task.id, progressDelta);
                    return;
                }
            }

            Log.Warning($"未找到任务数据，商品id={targetId}");
            return;
        }

        [Command(requiresAuthority = false)]
        public void UpdateStudyProgressByTarget(string roundToken, int targetId, int progressDelta)
        {
            TryApplyStudyProgress(roundToken, targetId, progressDelta);
        }

        // One scanned basket entry is one attempt, regardless of SKU match.
        // Capture the task at scan time: late/duplicate triggers must never be
        // reinterpreted as answers to the next displayed cue.
        [Command(requiresAuthority = false)]
        public void SubmitStudyBasketAttempt(string roundToken, int expectedTaskId, int actualProductId)
        {
            if (!TrySubmitStudyBasketAttempt(roundToken, expectedTaskId, actualProductId))
                Log.Warning("[StudyQueue] Basket attempt rejected: stale round/task or reused product. task="
                    + expectedTaskId + ", product=" + actualProductId);
        }

        public bool TrySubmitStudyBasketAttempt(string roundToken, int expectedTaskId, int actualProductId)
        {
            if (string.IsNullOrEmpty(roundToken) || roundToken != ResearchRoundToken || actualProductId < 0
                || !ResearchStudyV4Rules.TryGetCurrentTarget(m_TaskList, out TaskVo current)
                || current.id != expectedTaskId || !m_StudySettledProductIds.Add(actualProductId))
                return false;

            bool accepted = current.MatchesTarget(actualProductId)
                ? TryApplyStudyProgress(roundToken, actualProductId, 1)
                : TryFailStudyTarget(roundToken, expectedTaskId, actualProductId);
            if (!accepted) m_StudySettledProductIds.Remove(actualProductId);
            return accepted;
        }

        /// <summary>
        /// Archive the current ordered-study target as a failed attempt after a
        /// wrong scanned product reaches the settlement point.  The wrong
        /// product id is part of the command so the recorder can explain the
        /// failure; it must not match the current target and an empty failure
        /// is rejected.  The transition is atomic, just like success:
        /// PC keeps the row for its X marker while Quest advances to the next
        /// cue from the same SyncList update.
        /// </summary>
        [Command(requiresAuthority = false)]
        public void FailStudyTarget(string roundToken, int expectedTaskId, int wrongProductId)
        {
            if (!TryFailStudyTarget(roundToken, expectedTaskId, wrongProductId))
                Log.Warning("[StudyQueue] Failure rejected: stale round, wrong target or no wrong product.");
        }

        public bool TryFailStudyTarget(string roundToken, int expectedTaskId, int wrongProductId)
        {
            if (string.IsNullOrEmpty(roundToken) || roundToken != ResearchRoundToken
                || wrongProductId < 0
                || !ResearchStudyV4Rules.TryGetCurrentTarget(m_TaskList, out TaskVo current)
                || current.id != expectedTaskId || current.MatchesTarget(wrongProductId))
                return false;

            current.progress = 0;
            current.Status = ETaskStatus.Failed | ETaskStatus.Archived;
            int index = m_TaskList.FindIndex(task => task.id == expectedTaskId);
            if (index < 0) return false;
            LastStudySettledProductId = wrongProductId;
            LastStudySettlementFailed = true;
            m_TaskList[index] = current;
            Log.Info("[StudyQueue] Wrong scanned product archived as failed: task=" + expectedTaskId
                + ", product=" + wrongProductId + ", sequence=" + (index + 1));
            return true;
        }

        /// <summary>
        /// The basket reports credit only after the item has been scanned and entered it.
        /// Complete and archive atomically so both endpoints observe one transition:
        /// PC checks the item, Quest presents the next cue, and recording sees both events.
        /// </summary>
        public bool TryApplyStudyProgress(string roundToken, int targetId, int progressDelta)
        {
            if (string.IsNullOrEmpty(roundToken) || roundToken != ResearchRoundToken
                || !ResearchStudyV4Rules.TryGetCurrentTarget(m_TaskList, out TaskVo current)
                || !current.MatchesTarget(targetId) || (progressDelta != 1 && progressDelta != -1)) return false;

            int previousProgress = current.progress;
            current.UpdateProgress(progressDelta);
            if (current.progress == previousProgress) return false;

            bool completed = current.progress >= current.target;
            if (completed)
            {
                current.Status = ETaskStatus.Completed | ETaskStatus.Archived;
                LastStudySettledProductId = targetId;
                LastStudySettlementFailed = false;
            }
            int index = m_TaskList.FindIndex(task => task.id == current.id);
            m_TaskList[index] = current;
            if (completed)
                Log.Info("[StudyQueue] Automatic checkout after scanned basket entry: task=" + current.id
                    + ", product=" + targetId + ", sequence=" + (index + 1));
            return true;
        }

        /// <summary>
        /// 增加任务积分
        /// </summary>
        /// <param name="id"></param>
        /// <param name="extra_data"></param>
        [Command(requiresAuthority = false)]
        public void AddCurTaskScore(int score)
        {
            // 输出日志
            Log.Info("更新当前任务积分：{0}", score);
            // 获取最近一个未完成的任务，要求任务状态不能是放弃或归档
            var task = GetRecentUnCompletedTask(true, task => { task.Score += score; return task; });
            if (task == null)
            {
                Log.Warning($"未找到任何未完成的任务(总计：{m_TaskList.Count})。");
            }
        }

        /// <summary>
        /// 放弃任务
        /// </summary>
        /// <param name="id"></param>
        [Command(requiresAuthority = false)]
        public void OnGiveUp(int id)
        {
            if (ResearchStudyV4Rules.IsValid(m_TaskList)) return;
            // 输出日志
            Log.Info($"放弃任务,id={id}");
            // 根据id获取任务，要求任务状态不能是放弃或归档
            var task = GetTaskVo(id, true, task =>
            {
                task.ChangeStatus(ETaskStatus.Abandoned);
                return task;
            });
            if (task == null)
            {
                Log.Warning($"未找到任务数据,id={id}");
                return;
            }
        }

        /// <summary>
        /// 归档任务
        /// </summary>
        /// <param name="id"></param>
        [Command(requiresAuthority = false)]
        public void OnArchive(int id)
        {
            if (ResearchStudyV4Rules.IsValid(m_TaskList)) return; // Use validated per-item checkout instead.
            // 输出日志
            Log.Info($"归档任务,id={id}");
            // 根据id获取任务，要求任务状态不能是放弃或归档
            var task = GetTaskVo(id, true,
                task =>
                {
                    // 叠加原来的状态
                    task.ChangeStatus(task.Status | ETaskStatus.Archived);
                    return task;
                }
                );
            if (task == null)
            {
                Log.Warning($"未找到任务数据,id={id}");
                return;
            }
        }

        #endregion

        #region 查询

        /// <summary>
        /// 获取任务
        /// </summary>
        /// <param name="id"></param>
        /// <param name="isNoticeSync">是否通知同步</param>
        /// <param name="onFoundTaskForNoticeSync">找到匹配任务后，在这里修改任务信息（仅<paramref name="isNoticeSync"/>为true时生效）</param>
        /// <returns></returns>
        public TaskVo? GetTaskVo(int id, bool isNoticeSync = false, Func<TaskVo, TaskVo> onFoundTaskForNoticeSync = null)
        {
            for (var index = 0; index < m_TaskList.Count; index++)
            {
                var task = m_TaskList[index];
                if (task.id == id)
                {
                    if (isNoticeSync)
                    {
                        // 在这里更新任务信息
                        if (onFoundTaskForNoticeSync != null)
                        {
                            // 执行回调
                            task = onFoundTaskForNoticeSync(task);
                        }
                        // 输出日志
                        // Debug.Log($"[同步任务]id:{task.id}，progress:{task.progress}/{task.target}");
                        // 重新设置任务，触发更新同步。
                        m_TaskList[index] = task;
                    }
                    // 返回任务
                    return task;
                }
            }
            return null;
        }

        /// <summary>
        /// 获取最近未完成的任务
        /// </summary>
        /// <param name="isNoticeSync">是否通知同步</param>
        /// <param name="onFoundTaskForNoticeSync">找到匹配任务后，在这里修改任务信息（仅<paramref name="isNoticeSync"/>为true时生效）</param>
        /// <returns></returns>
        public TaskVo? GetRecentUnCompletedTask(bool isNoticeSync = false, Func<TaskVo, TaskVo> onFoundTaskForNoticeSync = null)
        {
            for (var index = 0; index < m_TaskList.Count; index++)
            {
                var task = m_TaskList[index];
                if (task.Status == ETaskStatus.UnCompleted)
                {
                    if (isNoticeSync)
                    {
                        // 在这里更新任务信息
                        if (onFoundTaskForNoticeSync != null)
                        {
                            // 执行回调
                            task = onFoundTaskForNoticeSync(task);
                        }
                        // 输出日志
                        // Debug.Log($"[同步任务]id:{task.id}，progress:{task.progress}/{task.target}");
                        // 重新设置任务，触发更新同步。
                        m_TaskList[index] = task;
                    }
                    // 返回任务
                    return task;
                }
            }
            return null;
        }

        #endregion

    }

    /// <summary>
    /// 任务状态
    /// （支持按位多选操作）
    /// </summary>
    public enum ETaskStatus : byte
    {

        /// <summary>
        /// 未完成
        /// </summary>
        UnCompleted = 1 << 0,

        /// <summary>
        /// 已完成
        /// </summary>
        Completed = 1 << 1,

        /// <summary>
        /// 已放弃
        /// </summary>
        Abandoned = 1 << 2,

        /// <summary>
        /// 已归档
        /// </summary>
        Archived = 1 << 3,

        /// <summary>
        /// Ordered research target failed because the settled/scanned product
        /// did not match the current cue.  This flag is combined with
        /// Archived, so the next Quest cue can advance without a second event.
        /// </summary>
        Failed = 1 << 4,
    }

    [Serializable]
    public struct TaskVo
    {
        /// <summary>
        /// 任务ID
        /// </summary>
        public int id;

        /// <summary>
        /// 任务组ID
        /// </summary>
        public int GroupId;

        /// <summary>
        /// 适用范围
        /// </summary>
        //public HashSet<int> ProductList;
        public string TargetScope;

        /// <summary>
        /// Match a complete comma-separated product ID, never a substring of another ID.
        /// Empty scopes retain the existing unrestricted-target behavior.
        /// Parsing spans avoids creating strings or collections for each progress event.
        /// </summary>
        public bool MatchesTarget(int targetId)
        {
            if (string.IsNullOrEmpty(TargetScope)) return true;

            int start = 0;
            while (start < TargetScope.Length)
            {
                int end = TargetScope.IndexOf(',', start);
                if (end < 0) end = TargetScope.Length;
                if (int.TryParse(TargetScope.AsSpan(start, end - start), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out int parsedId) && parsedId == targetId)
                    return true;
                start = end + 1;
            }
            return false;
        }

        /// <summary>
        /// 任务名称
        /// </summary>
        public string name;
        public string imageUrl;
        
        /// <summary>
        /// 得分
        /// </summary>
        public int Score;

        public int target;

        /// <summary>
        /// 任务状态
        /// </summary>
        public ETaskStatus Status;

        /// <summary>
        /// 改变任务状态
        /// </summary>
        public void ChangeStatus(ETaskStatus status)
        {
            Status = status;
        }

        #region 进度

        public int progress;

        public string progress_str_des => $"{progress}/{target}";

        public void UpdateProgress(int add_progress)
        {
            progress += add_progress;
            progress = Mathf.Clamp(progress, 0, target);

            // 更新状态
            if (progress >= target)
            {
                ChangeStatus(ETaskStatus.Completed);
            }
            else
            {
                // 只修改状态为完成的任务，修改其状态为未完成
                if (Status == ETaskStatus.Completed)
                {
                    ChangeStatus(ETaskStatus.UnCompleted);
                }
            }
        }

        #endregion

        /// <summary>
        /// 创建任务
        /// </summary>
        /// <param name="id"></param>
        /// <param name="name"></param>
        /// <param name="targetScope">完成目标应用的对象范围ID列表</param>
        /// <param name="imageUrl"></param>
        /// <param name="target"></param>
        /// <param name="groupId">任务组ID，可以没有组</param>
        /// <returns></returns>
        public TaskVo(int id, string name, string targetScope, string imageUrl, int target,
            int score = 0, int groupId = -1, ETaskStatus status = ETaskStatus.UnCompleted)
        {
            this.id = id;
            this.name = name;
            this.TargetScope = targetScope;
            this.imageUrl = imageUrl;
            this.target = target;
            this.progress = 0;
            this.GroupId = groupId;
            this.Status = status;
            this.Score = score;
        }

    }
}
