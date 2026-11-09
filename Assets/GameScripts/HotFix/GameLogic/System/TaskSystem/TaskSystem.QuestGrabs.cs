#if !MANAGER_SERVER
using System.Collections.Generic;
using GameMain;
using UnityEngine;

namespace GameLogic
{
    public partial class TaskSystem
    {
        // tG is the first confirmation of a continuous 100 ms Meta selection.
        // Capture the task at Select so holding through a cue change cannot
        // assign a previous target's interaction to the newly presented one.
        private const double StableSelectionSeconds = 0.100;
        private readonly List<(ProductDisplayPhysics.Selection selection, string token, int taskId)>
            m_StudyGrabs = new List<(ProductDisplayPhysics.Selection, string, int)>(2);

        private void OnStudySelectionStarted(ProductDisplayPhysics.Selection selection)
        {
            if (!MainLogicSystem.ResearchProductLayoutActive
                || !TryGetStudyAttemptContext(out string token, out int taskId)
                || !TryGetCurrentStudyTarget(out TaskVo target) || !target.MatchesTarget(selection.Product.ProductId))
                return;
            foreach (var candidate in m_StudyGrabs)
                if (candidate.selection.Product == selection.Product && candidate.selection.PointerId == selection.PointerId)
                    return;
            m_StudyGrabs.Add((selection, token, taskId));
            ReportQuestGrabCandidate(token, taskId, selection.Product.ProductId, selection.Hand, selection.SelectedAt, false);
        }

        private void OnStudySelectionEnded(ProductDisplayPhysics product, int? pointerId, double? releasedAt)
        {
            for (int i = m_StudyGrabs.Count - 1; i >= 0; i--)
            {
                var candidate = m_StudyGrabs[i];
                var selection = candidate.selection;
                if (selection.Product != product || (pointerId.HasValue && selection.PointerId != pointerId.Value)) continue;
                m_StudyGrabs.RemoveAt(i);
                // A normal release can precede the next frame's observation.
                // Its paired Select/Unselect still proves the continuous dwell.
                if (releasedAt.HasValue && product.isActiveAndEnabled
                    && releasedAt.Value - selection.SelectedAt >= StableSelectionSeconds)
                    ReportQuestStableGrab(candidate.token, candidate.taskId, product.ProductId, selection.Hand,
                        selection.SelectedAt, releasedAt.Value);
                else
                    ReportQuestGrabCandidate(candidate.token, candidate.taskId, product.ProductId, selection.Hand, selection.SelectedAt, true);
            }
        }

        private void ConfirmStableStudyGrabs(double observedAt)
        {
            // Selections are appended in time order. Two overlapping selections
            // of different target copies qualify independently.
            while (m_StudyGrabs.Count > 0)
            {
                var candidate = m_StudyGrabs[0];
                var selection = candidate.selection;
                if (observedAt - selection.SelectedAt < StableSelectionSeconds) break;
                m_StudyGrabs.RemoveAt(0);
                if (selection.IsActive())
                    ReportQuestStableGrab(candidate.token, candidate.taskId, selection.Product.ProductId,
                        selection.Hand, selection.SelectedAt, observedAt);
                else if (selection.Product != null)
                    ReportQuestGrabCandidate(candidate.token, candidate.taskId, selection.Product.ProductId,
                        selection.Hand, selection.SelectedAt, true);
            }
        }

        public override void OnApplicationPause(bool pause)
        {
            if (!pause) return;
            foreach (var candidate in m_StudyGrabs)
            {
                var selection = candidate.selection;
                if (selection.Product != null)
                    ReportQuestGrabCandidate(candidate.token, candidate.taskId, selection.Product.ProductId,
                        selection.Hand, selection.SelectedAt, true);
            }
            m_StudyGrabs.Clear();
        }
    }
}
#endif
