using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace GameLogic
{
    public partial class ProductMovementRecorder
    {
        private const string TrialTimingHeader = "trialId,t0QuestUs,tGQuestUs,tBQuestUs,grabProductId,searchToGrabMs,grabToBasketMs,timingStatus,basketAttemptQuestUs,pcConfirmedUnixMs,grabHand,grabStartQuestUs,questClockId";
        private static readonly string[] EmptyTrialTimingFields = new string[TrialTimingHeader.Split(',').Length];
        private readonly Dictionary<string, TrialTiming> _trialTimings = new Dictionary<string, TrialTiming>();

        private sealed class TrialTiming
        {
            public QuestTrialStamp Cue, Grab;
            public int GrabProduct;
            public long GrabStartUs;
            public string Hand;
            public bool Settled;
        }

        private TrialTiming GetTrial(string id)
        {
            if (!_trialTimings.TryGetValue(id, out var timing))
                _trialTimings.Add(id, timing = new TrialTiming());
            return timing;
        }

        private static string TrialId(string token, int sequence) =>
            token + ":" + sequence.ToString(CultureInfo.InvariantCulture);

        // A recording owns only the marks received in its own start/stop interval.
        // Write raw stages immediately so an interrupted trial also survives.
        public void RecordQuestTrialMark(string token, TaskVo task, int sequence, int productId,
            QuestTrialStamp stamp, bool grab, string group, int startConfig, int roundIndex,
            string hand = "", long grabStartUs = -1)
        {
            if (!_isRecording || !stamp.IsValid || string.IsNullOrEmpty(token) || sequence < 1) return;
            var trial = GetTrial(TrialId(token, sequence));
            if (trial.Settled) return;
            if (grab)
            {
                if (trial.Grab.IsValid || !task.MatchesTarget(productId) || grabStartUs < 0 || grabStartUs > stamp.QuestUs) return;
                trial.Grab = stamp;
                trial.GrabProduct = productId;
                trial.GrabStartUs = grabStartUs;
                trial.Hand = hand;
            }
            else
            {
                if (trial.Cue.IsValid) return;
                trial.Cue = stamp;
            }
            WriteQuestEvent(grab ? "QuestStableGrab" : "QuestCuePresented", token, task, sequence, stamp,
                group, startConfig, roundIndex, productId, hand, grab ? grabStartUs : -1);
        }

        public void RecordQuestMenu(string token, TaskVo task, int sequence, QuestTrialObservation mark,
            string group, int startConfig, int roundIndex)
        {
            if (!_isRecording || !mark.Stamp.IsValid || string.IsNullOrEmpty(token) || sequence < 1) return;
            string kind;
            switch (mark.Kind)
            {
                case QuestTrialMarker.MenuOpened: kind = "MenuOpened"; break;
                case QuestTrialMarker.MenuClosed: kind = "MenuClosed"; break;
                case QuestTrialMarker.MenuBaseline: kind = "MenuStateAtTrialStart"; break;
                default: return;
            }
            WriteQuestEvent(kind, token, task, sequence, mark.Stamp, group, startConfig, roundIndex,
                menuOpen: mark.MenuOpen, initialDisplay: mark.InitialDisplay);
        }

        public void RecordQuestGrabCandidate(string token, TaskVo task, int sequence, QuestTrialObservation mark,
            string group, int startConfig, int roundIndex)
        {
            if (!_isRecording || !mark.Stamp.IsValid || !task.MatchesTarget(mark.ProductId)) return;
            string kind = mark.Kind == QuestTrialMarker.GrabSelect ? "QuestGrabSelect" : "QuestGrabEndedBeforeConfirmation";
            WriteQuestEvent(kind, token, task, sequence, mark.Stamp, group, startConfig, roundIndex,
                mark.ProductId, mark.Hand, mark.GrabStartUs);
        }

        public void RecordQuestTrialSettlement(string token, TaskVo task, int sequence, int productId,
            QuestTrialStamp attempt, bool success, string reason, string group, int startConfig, int roundIndex,
            long confirmed)
        {
            if (!_isRecording || string.IsNullOrEmpty(token) || sequence < 1) return;
            string id = TrialId(token, sequence);
            var trial = GetTrial(id);
            if (trial.Settled) return;
            trial.Settled = true;
            if (attempt.IsValid)
                WriteQuestEvent(success ? "QuestBasketAccepted" : "QuestWrongBasketAttempt", token, task,
                    sequence, attempt, group, startConfig, roundIndex, productId, confirmedPcMs: confirmed);

            QuestTrialStamp basket = success ? attempt : default;
            bool changedCopy = success && trial.Grab.IsValid && trial.GrabProduct != productId;
            string search = ElapsedMs(trial.Cue, trial.Grab);
            string carry = changedCopy ? "" : ElapsedMs(trial.Grab, basket);
            string status;
            if (!success) status = "wrong_product";
            else if (changedCopy) status = "different_grab_instance";
            else if (!trial.Cue.IsValid) status = "missing_cue";
            else if (!trial.Grab.IsValid) status = "missing_grab";
            else if (!basket.IsValid) status = "missing_basket";
            else if (search.Length == 0 || carry.Length == 0) status = "clock_or_order_mismatch";
            else status = "complete";

            string clock = attempt.ClockId ?? trial.Grab.ClockId ?? trial.Cue.ClockId;
            if ((trial.Cue.IsValid && clock != trial.Cue.ClockId) || (trial.Grab.IsValid && clock != trial.Grab.ClockId)) clock = "";
            string[] fields = { CsvEscape(id), StampUs(trial.Cue), StampUs(trial.Grab), StampUs(basket),
                trial.Grab.IsValid ? Number(trial.GrabProduct) : "", search, carry, status, StampUs(attempt),
                Number(confirmed), CsvEscape(trial.Hand), trial.Grab.IsValid ? Number(trial.GrabStartUs) : "", CsvEscape(clock) };
            WriteSettlement(roundIndex, startConfig, group, sequence, task.id, task.TargetScope,
                productId, success, success ? "success" : "failed", reason, confirmed, fields);
        }

        private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
        private static string StampUs(QuestTrialStamp stamp) => stamp.IsValid ? Number(stamp.QuestUs) : "";
        private static string ElapsedMs(QuestTrialStamp start, QuestTrialStamp end) =>
            start.IsValid && end.IsValid && start.ClockId == end.ClockId && end.QuestUs >= start.QuestUs
                ? ((end.QuestUs - start.QuestUs) / 1000m).ToString("0.###", CultureInfo.InvariantCulture) : "";

        private void WriteQuestEvent(string kind, string token, TaskVo task, int sequence, QuestTrialStamp stamp,
            string group, int startConfig, int roundIndex, int productId = -1, string hand = "",
            long grabStartUs = -1, bool? menuOpen = null, bool initialDisplay = false, long confirmedPcMs = 0)
        {
            lock (_layoutEventLock)
            {
                if (_layoutEventWriter == null) return;
                var json = new StringBuilder(512);
                json.Append('{');
                AppendJsonNumber(json, "schemaVersion", 2);
                AppendJsonNumber(json, "eventSequence", ++_layoutEventSequence);
                AppendJsonString(json, "sessionId", _layoutEventSessionId);
                AppendJsonString(json, "eventType", kind);
                AppendJsonString(json, "trialId", TrialId(token, sequence));
                AppendJsonString(json, "roundToken", token);
                AppendJsonNumber(json, "taskSequence", sequence);
                AppendJsonNumber(json, "taskId", task.id);
                AppendJsonString(json, "targetScope", task.TargetScope);
                AppendJsonString(json, "group", group);
                AppendJsonNumber(json, "startConfig", startConfig);
                AppendJsonNumber(json, "roundIndex", roundIndex);
                AppendJsonString(json, "layoutId", _latestLayoutSnapshot?.LayoutId);
                AppendJsonNumber(json, "layoutRevision", _latestLayoutSnapshot?.LayoutRevision ?? 0);
                AppendJsonNumber(json, "sceneId", _latestLayoutSnapshot?.SceneId ?? 0);
                AppendJsonNumber(json, "timePcMs", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                AppendJsonNumber(json, "questUs", stamp.QuestUs);
                AppendJsonString(json, "questClockId", stamp.ClockId);
                AppendOptionalTime(json, "alignedPcMs", stamp.AlignedPcMs);
                AppendOptionalTime(json, "pcConfirmedUnixMs", confirmedPcMs);
                if (productId >= 0) AppendJsonNumber(json, "productId", productId);
                if (grabStartUs >= 0)
                {
                    AppendJsonNumber(json, "grabStartQuestUs", grabStartUs);
                    AppendJsonString(json, "grabHand", hand);
                }
                if (menuOpen.HasValue)
                {
                    AppendJsonBool(json, "menuOpen", menuOpen.Value);
                    AppendJsonBool(json, "initialDisplay", initialDisplay);
                }
                json.Append('}');
                EnqueueLayoutEventLine(json.ToString());
            }
        }
    }
}
