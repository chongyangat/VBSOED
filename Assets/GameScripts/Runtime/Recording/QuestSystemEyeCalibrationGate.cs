namespace GameMain
{
    /// <summary>
    /// PC process-local ownership of a system eye calibration request/session.
    /// Each session uses a fresh owner token, so late callbacks cannot release a newer session.
    /// This gate does not observe the headset or change an existing task's lifecycle.
    /// </summary>
    public static class QuestSystemEyeCalibrationGate
    {
        private static readonly object s_Sync = new object();
        private static object s_Owner;

        public static bool IsBusy
        {
            get { lock (s_Sync) return s_Owner != null; }
        }

        public static bool TryAcquire(object owner)
        {
            if (owner == null) return false;
            lock (s_Sync)
            {
                if (s_Owner != null) return false;
                s_Owner = owner;
                return true;
            }
        }

        public static void Release(object owner)
        {
            lock (s_Sync)
            {
                if (ReferenceEquals(s_Owner, owner)) s_Owner = null;
            }
        }
    }
}
