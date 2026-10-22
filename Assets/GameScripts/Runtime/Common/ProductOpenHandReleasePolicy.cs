using System;

namespace GameMain
{
    /// <summary>Conservative, allocation-free evidence gate for recovering a stuck product grab.</summary>
    public sealed class ProductOpenHandReleasePolicy
    {
        public const double OpenDurationSeconds = 0.25;
        public const double MaximumSampleGapSeconds = 0.1;
        public const int MinimumOpenSamples = 4;

        private bool m_HasVersion;
        private int m_LastVersion;
        private double m_LastFreshTime;
        private double m_OpenSince;
        private int m_OpenSamples;
        private bool m_Requested;

        public void Reset()
        {
            m_HasVersion = false;
            m_LastVersion = 0;
            m_LastFreshTime = 0;
            m_OpenSince = 0;
            m_OpenSamples = 0;
            m_Requested = false;
        }

        /// <summary>Returns true once per selection, after consecutive fresh, valid open-hand evidence.</summary>
        public bool Observe(int dataVersion, double now, bool valid, bool fullyOpen)
        {
            if (m_Requested) return false;
            if (double.IsNaN(now) || double.IsInfinity(now))
            {
                m_OpenSamples = 0;
                return false;
            }
            if (!valid)
            {
                // A provider can restart its version counter after tracking loss.
                // Require a complete new run of increasing, valid samples afterwards.
                m_HasVersion = false;
                m_OpenSamples = 0;
                return false;
            }

            if (m_HasVersion && unchecked(dataVersion - m_LastVersion) <= 0)
            {
                // Replayed poses must never accumulate time or votes. A long stall
                // also breaks continuity even if the provider raises duplicate events.
                if (!fullyOpen || now < m_LastFreshTime
                    || now - m_LastFreshTime > MaximumSampleGapSeconds)
                    m_OpenSamples = 0;
                return false;
            }

            bool continuous = m_HasVersion && now >= m_LastFreshTime
                && now - m_LastFreshTime <= MaximumSampleGapSeconds;
            m_HasVersion = true;
            m_LastVersion = dataVersion;
            m_LastFreshTime = now;
            if (!fullyOpen)
            {
                m_OpenSamples = 0;
                return false;
            }

            if (!continuous || m_OpenSamples == 0)
            {
                m_OpenSince = now;
                m_OpenSamples = 1;
            }
            else ++m_OpenSamples;

            if (m_OpenSamples < MinimumOpenSamples || now - m_OpenSince < OpenDurationSeconds)
                return false;
            m_Requested = true;
            return true;
        }

        public struct Point
        {
            public float X, Y, Z;
            public Point(float x, float y, float z) { X = x; Y = y; Z = z; }
            public static Point operator -(Point a, Point b) => new Point(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
            public double LengthSquared => (double)X * X + (double)Y * Y + (double)Z * Z;
            public bool IsFinite => Finite(X) && Finite(Y) && Finite(Z);
            private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        }

        public struct Finger
        {
            public Point Proximal, Intermediate, Distal, Tip;
            public Finger(Point proximal, Point intermediate, Point distal, Point tip)
            { Proximal = proximal; Intermediate = intermediate; Distal = distal; Tip = tip; }
        }

        public struct HandPose
        {
            public Point Wrist, ThumbProximal, ThumbDistal, ThumbTip;
            public Finger Index, Middle, Ring, Pinky;
        }

        /// <summary>
        /// All four fingers must be extended at MCP/PIP/DIP, with an extended,
        /// separated thumb. Angles and palm-relative distances are scale-independent.
        /// Absence of a pinch alone is deliberately insufficient for a wide-object grip.
        /// </summary>
        public static bool IsFullyOpen(HandPose pose)
        {
            if (!pose.Wrist.IsFinite || !pose.ThumbProximal.IsFinite
                || !pose.ThumbDistal.IsFinite || !pose.ThumbTip.IsFinite
                || !Extended(pose.Wrist, pose.Index) || !Extended(pose.Wrist, pose.Middle)
                || !Extended(pose.Wrist, pose.Ring) || !Extended(pose.Wrist, pose.Pinky))
                return false;

            // 35 degrees at the thumb interphalangeal joint.
            if (!Aligned(pose.ThumbDistal - pose.ThumbProximal,
                    pose.ThumbTip - pose.ThumbDistal, 0.8191520443)) return false;

            double palmWidthSquared = (pose.Index.Proximal - pose.Pinky.Proximal).LengthSquared;
            if (palmWidthSquared < 0.0001 || palmWidthSquared > 0.04) return false;
            double minimumSeparationSquared = palmWidthSquared * 0.36; // 60% of palm width
            return (pose.ThumbTip - pose.Index.Proximal).LengthSquared >= minimumSeparationSquared
                && (pose.ThumbTip - pose.Index.Tip).LengthSquared >= minimumSeparationSquared
                && (pose.ThumbTip - pose.Middle.Tip).LengthSquared >= minimumSeparationSquared
                && (pose.ThumbTip - pose.Ring.Tip).LengthSquared >= minimumSeparationSquared
                && (pose.ThumbTip - pose.Pinky.Tip).LengthSquared >= minimumSeparationSquared;
        }

        private static bool Extended(Point wrist, Finger finger)
        {
            if (!finger.Proximal.IsFinite || !finger.Intermediate.IsFinite
                || !finger.Distal.IsFinite || !finger.Tip.IsFinite) return false;
            Point proximal = finger.Intermediate - finger.Proximal;
            Point middle = finger.Distal - finger.Intermediate;
            Point distal = finger.Tip - finger.Distal;
            // 55 degrees relative to the wrist-to-knuckle ray permits finger spread,
            // while rejecting straight fingers folded at the MCP around a package.
            return Aligned(finger.Proximal - wrist, proximal, 0.5735764364)
                && Aligned(proximal, middle, 0.9063077870) // PIP <= 25 degrees
                && Aligned(middle, distal, 0.9063077870); // DIP <= 25 degrees
        }

        private static bool Aligned(Point a, Point b, double minimumCosine)
        {
            double lengths = a.LengthSquared * b.LengthSquared;
            if (a.LengthSquared < 1e-10 || b.LengthSquared < 1e-10) return false;
            double dot = (double)a.X * b.X + (double)a.Y * b.Y + (double)a.Z * b.Z;
            return dot > 0 && dot * dot >= minimumCosine * minimumCosine * lengths;
        }
    }
}
