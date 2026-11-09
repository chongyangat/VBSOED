using System;

namespace GameLogic
{
    public enum QuestTrialMarker : byte { CuePresented, StableGrab, MenuOpened, MenuClosed, MenuBaseline, GrabSelect, GrabEndedBeforeConfirmation }

    public struct QuestTrialObservation
    {
        public QuestTrialMarker Kind;
        public QuestTrialStamp Stamp;
        public int ProductId;
        public string Hand;
        public long GrabStartUs;
        public bool MenuOpen, InitialDisplay;
    }

    // Transmitted by Mirror on the reliable ordered task channel. Durations
    // use only the Quest monotonic clock, never the optional PC time estimate.
    public struct QuestTrialStamp
    {
        private static readonly string ProcessClockId = Guid.NewGuid().ToString("N");
        public string ClockId;
        public long QuestUs;
        public long AlignedPcMs;

        public bool IsValid => QuestUs >= 0 && !string.IsNullOrEmpty(ClockId);
        public static long Microseconds(double questSeconds) => (long)Math.Round(questSeconds * 1000000d);

        public static QuestTrialStamp Capture(double questSeconds)
        {
            long observed = Microseconds(questSeconds);
            long aligned = 0;
            if (GameMain.SystemClockSync.IsSynced)
            {
                double now = UnityEngine.Time.realtimeSinceStartupAsDouble;
                aligned = (long)Math.Round(GameMain.SystemClockSync.GetServerSystemTimeMsD()
                    - (now - questSeconds) * 1000d);
            }
            return new QuestTrialStamp
            {
                ClockId = ProcessClockId,
                QuestUs = observed,
                AlignedPcMs = aligned
            };
        }
    }
}
