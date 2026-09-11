using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using GameLogic;
using UnityEngine;

namespace GameMain
{
    [Serializable]
    public sealed class EyeTrackingValidationEyeMetrics
    {
        public string Eye;
        public int SampleCount, ValidSamples, InvalidSamples, DuplicateSamples, UntimedSamples, UniqueTimedSamples;
        public double Coverage, ValidContinuousSeconds;
        public bool HasMetrics, HasBias, HasPrecision, HasRms, HasSphericalSpread, QualitySufficient;
        public bool PrecisionCoordinateAmbiguous;
        public double AccuracyMeanDegrees, AccuracyMedianDegrees, AccuracyP95Degrees;
        public double HorizontalBiasDegrees, VerticalBiasDegrees, PrecisionSdDegrees, PrecisionRmsS2SDegrees;
        public double BiasMagnitudeDegrees, PrecisionSphericalRmsDegrees, PrecisionPlanarRmsS2SDegrees;
        public int AdjacentPairs;
        public int IntervalCount, LargeGapCount, NonMonotonicTimestampCount;
        public double TimeIntervalMeanMs, TimeIntervalMedianMs, TimeIntervalP95Ms, TimeIntervalMaxMs;
        public double ApplicationIntervalMaxMs;
    }

    [Serializable]
    public sealed class EyeTrackingValidationTrialReport
    {
        public int TrialIndex, TargetIndex, Repetition;
        public bool IdentityConsistent;
        public double TargetX, TargetY, TargetZ;
        public int HeadRenderSamples;
        public double HeadMaxDisplacementTrackingMeters, HeadMaxRotationDegrees;
        public EyeTrackingValidationEyeMetrics Left, Right, Combined;
    }

    [Serializable]
    public sealed class EyeTrackingValidationEyeAggregate
    {
        public string Eye;
        public bool HasMetrics, HasBias, HasPrecision, HasRms, HasSphericalSpread, QualitySufficient;
        public int ContributingTrials, ContributingTargets;
        public int BiasContributingTrials, BiasContributingTargets, PrecisionContributingTrials, PrecisionContributingTargets;
        public int RmsContributingTrials, RmsContributingTargets, SphericalContributingTrials, SphericalContributingTargets;
        // Trial medians and P95 values are averaged, never presented as pooled quantiles.
        public double AccuracyMeanDegrees, MeanTrialMedianDegrees, MeanTrialP95Degrees;
        public double PrecisionSdDegrees, PrecisionRmsS2SDegrees;
        public double BiasMagnitudeDegrees, PrecisionSphericalRmsDegrees, PrecisionPlanarRmsS2SDegrees;
    }

    [Serializable]
    public sealed class EyeTrackingValidationTargetReport
    {
        public int TargetIndex, ObservedTrials, ExpectedTrials;
        public EyeTrackingValidationEyeAggregate Left, Right, Combined;
    }

    [Serializable]
    public sealed class EyeTrackingValidationReport
    {
        public int Version = 2;
        public bool Completed, QualitySufficient;
        public int ExpectedTrials, ObservedTrials, MissingTrials, AllRows, MeasuringRows;
        public string MetricMethodId, QualityRule, MetricDefinition, Aggregation, MissingValueConvention;
        public EyeTrackingValidationTrialReport[] Trials;
        public EyeTrackingValidationTargetReport[] Targets;
        public EyeTrackingValidationEyeAggregate[] Eyes;
    }

    /// <summary>
    /// One ordered session accumulator, called on the CSV writer worker. No filtering,
    /// confidence cutoff, raycast hit, interpolation, or gaze-contingent admission.
    /// Distinct SDK expression timestamps are not a claim of independent sensor frames.
    /// </summary>
    public sealed class EyeTrackingValidationMetrics
    {
        public const string MethodId = "MOSAIC-target-relative-spherical-metrics-v2";
        public const double MaximumPairGapSeconds = 0.050;
        public const double MinimumValidSeconds = 2;
        public const int MinimumUniqueTimes = 20;
        public const double MinimumCoverage = 0.5;
        private const int TargetCount = 13;
        private const double Degrees = 180.0 / Math.PI;
        private readonly SortedDictionary<int, Trial> m_Trials = new SortedDictionary<int, Trial>();
        private readonly HashSet<double> m_ExpressionTimes = new HashSet<double>();
        private Trial m_PreviousTrial;
        private int m_AllRows, m_MeasuringRows;

        public void Observe(EyeTrackingValidationSample sample)
        {
            m_AllRows++;
            EyeGeometrySample eye = sample.Capture.Eye;
            bool timed = eye.Has(EyeGeometryFlags.Timing) && Finite(eye.PoseOvrSeconds) && eye.PoseOvrSeconds > 0 &&
                Finite(eye.ReadOvrSeconds) && eye.ReadOvrSeconds > 0;
            bool duplicate = sample.Capture.EyeSourceRepeated;
            if (timed && !m_ExpressionTimes.Add(eye.PoseOvrSeconds)) duplicate = true;
            if (sample.Stage != EyeTrackingValidationStage.Measuring || sample.TrialIndex < 0 ||
                sample.TargetIndex < 0 || sample.TargetIndex >= TargetCount)
            {
                if (m_PreviousTrial != null) m_PreviousTrial.BreakContinuity();
                m_PreviousTrial = null;
                return;
            }
            m_MeasuringRows++;
            Trial trial;
            if (!m_Trials.TryGetValue(sample.TrialIndex, out trial))
            {
                trial = new Trial(sample);
                m_Trials.Add(sample.TrialIndex, trial);
            }
            if (m_PreviousTrial != trial)
            {
                if (m_PreviousTrial != null) m_PreviousTrial.BreakContinuity();
                trial.BreakContinuity();
                m_PreviousTrial = trial;
            }
            trial.Observe(sample, timed, duplicate);
        }

        public EyeTrackingValidationReport BuildReport(int expectedTrials, bool completed)
        {
            expectedTrials = Math.Max(0, expectedTrials);
            var trials = new List<EyeTrackingValidationTrialReport>();
            foreach (Trial trial in m_Trials.Values) trials.Add(trial.Report());
            var targets = new EyeTrackingValidationTargetReport[TargetCount];
            bool expectedLayout = expectedTrials > 0 && expectedTrials % TargetCount == 0;
            foreach (var trial in trials)
                if (trial.TrialIndex < 0 || trial.TrialIndex >= expectedTrials || trial.Repetition < 0 ||
                    (expectedLayout && trial.Repetition >= expectedTrials / TargetCount)) expectedLayout = false;
            for (int target = 0; target < TargetCount; target++)
            {
                var matching = trials.FindAll(t => t.TargetIndex == target);
                int expected = expectedLayout ? expectedTrials / TargetCount : 0;
                targets[target] = new EyeTrackingValidationTargetReport {
                    TargetIndex = target, ObservedTrials = matching.Count, ExpectedTrials = expected,
                    Left = AggregateTrials(matching, 0, expected), Right = AggregateTrials(matching, 1, expected),
                    Combined = AggregateTrials(matching, 2, expected)
                };
            }
            var eyes = new EyeTrackingValidationEyeAggregate[3];
            for (int eye = 0; eye < 3; eye++) eyes[eye] = AggregateTargets(targets, eye,
                completed && expectedLayout && trials.Count == expectedTrials);
            return new EyeTrackingValidationReport {
                MetricMethodId = MethodId,
                Completed = completed, ExpectedTrials = expectedTrials, ObservedTrials = trials.Count,
                MissingTrials = Math.Max(0, expectedTrials - trials.Count), AllRows = m_AllRows, MeasuringRows = m_MeasuringRows,
                QualitySufficient = eyes[0].QualitySufficient && eyes[1].QualitySufficient && eyes[2].QualitySufficient,
                QualityRule = "Software data sufficiency, not hardware certification: each trial/eye needs >=20 distinct SDK expression timestamps, >=2 s summed consecutive valid intervals (0<dt<=50 ms), and unique timed valid samples / measurement rows >=0.5. All 13 targets and all expected trials must be sufficient; session must complete.",
                MetricDefinition = "Measuring stage only; SDK/world/ray validity required; confidence is not an accuracy probability and is not thresholded. Duplicate expression timestamps/explicit repeats and untimed rows do not enter metrics. Accuracy is the per-sample 3D angle between normalized gaze and normalized(target-eyeOrigin), computed with atan2(cross length,dot), then mean/median/P95. Target-relative unit directions use right=normalize(worldUp cross targetDirection), up=targetDirection cross right, and forward=targetDirection. BiasMagnitude is the angle of their normalized vector mean from forward, NOT mean angular error; HorizontalBias/VerticalBias describe this same vector mean. A mean resultant length <=1e-6 is directionally undefined. PrecisionSphericalRms=sqrt(mean(angle(sample,normalized vector mean)^2)) with denominator n; it is spherical RMS dispersion, NOT conventional sample SD. PrecisionRmsS2S=sqrt(mean(angle(consecutive target-relative unit directions)^2)); PrecisionPlanarRmsS2S retains the legacy wrapped azimuth/elevation difference RMS for comparison. Only consecutive valid unique timed samples with both SDK and read intervals in (0,50 ms] form pairs. PrecisionSd is the legacy local sqrt(sampleVar(azimuth)+sampleVar(elevation)), denominator n-1; unavailable when horizontal coordinates span more than 180 degrees (PrecisionCoordinateAmbiguous), not silently unwrapped or filtered. These are target-relative gaze quality metrics, including eye/head tracking, not isolated eye-camera noise. Head render movement is reported in Quest TrackingSpace, not as synchronized eye exposure, and is not automatically rejected. SDK output may already be smoothed; distinct expression times are not independent sensor frames.",
                Aggregation = "Only sufficient, identity-consistent trials contribute to target means; repetitions are equally weighted. Overall estimates equally weight available targets, not sample counts. Every metric uses its own availability flag and contributing trial/target counts; an unavailable metric never contributes zero. Missing targets make overall QualitySufficient false; this is data sufficiency, not proof that all metric coordinate representations are defined. MeanTrialMedian/P95 are means of trial quantiles, not pooled quantiles; aggregated spherical spread and RMS are means of trial estimates, not pooled RMS.",
                MissingValueConvention = "HasMetrics/HasBias/HasPrecision/HasRms/HasSphericalSpread=false means unavailable; numeric defaults are not measurements. CSV metrics are blank when unavailable. PrecisionCoordinateAmbiguous marks an unusable local angular SD; spherical metrics can still be available. Read partial aggregates with QualitySufficient and each metric's contributing counts.",
                Trials = trials.ToArray(), Targets = targets, Eyes = eyes
            };
        }

        public static string Summary(EyeTrackingValidationReport report)
        {
            if (report == null) return "尚无评估结果";
            var combined = report.Eyes == null || report.Eyes.Length < 3 ? null : report.Eyes[2];
            string prefix = !report.Completed ? "任务未完成；" : report.QualitySufficient ? "评估完成；" : "评估完成，部分数据不足；";
            if (combined == null || !combined.HasMetrics) return prefix + "尚无足够的融合眼测量数据";
            return prefix + string.Format(CultureInfo.InvariantCulture,
                "融合眼平均角误差 {0:F2}°，球面散布 {1}，RMS-S2S {2}（{3}/13 点）",
                combined.AccuracyMeanDegrees, DisplayDegrees(combined.PrecisionSphericalRmsDegrees, combined.HasSphericalSpread),
                DisplayDegrees(combined.PrecisionRmsS2SDegrees, combined.HasRms),
                combined.ContributingTargets);
        }

        private static string DisplayDegrees(double value, bool available) =>
            available ? value.ToString("F2", CultureInfo.InvariantCulture) + "°" : "不可用";

        public static string ToCsv(EyeTrackingValidationReport report)
        {
            var b = new StringBuilder("TrialIndex,TargetIndex,Repetition,Eye,IdentityConsistent,QualitySufficient,SampleCount,ValidSamples,InvalidSamples,DuplicateSamples,UntimedSamples,UniqueTimedSamples,Coverage,ValidContinuousSeconds,AccuracyMeanDegrees,AccuracyMedianDegrees,AccuracyP95Degrees,HorizontalBiasDegrees,VerticalBiasDegrees,PrecisionSdDegrees,PrecisionRmsS2SDegrees,AdjacentPairs,TimeIntervalMeanMs,TimeIntervalMedianMs,TimeIntervalP95Ms,TimeIntervalMaxMs,HeadRenderSamples,HeadMaxDisplacementTrackingMeters,HeadMaxRotationDegrees,IntervalCount,LargeGapCount,NonMonotonicTimestampCount,ApplicationIntervalMaxMs,MetricMethodId,HasMetrics,HasBias,HasPrecision,HasRms,HasSphericalSpread,PrecisionCoordinateAmbiguous,BiasMagnitudeDegrees,PrecisionSphericalRmsDegrees,PrecisionPlanarRmsS2SDegrees\n");
            if (report == null || report.Trials == null) return b.ToString();
            foreach (var t in report.Trials)
            foreach (var e in new[] { t.Left, t.Right, t.Combined })
            {
                b.Append(t.TrialIndex).Append(',').Append(t.TargetIndex).Append(',').Append(t.Repetition).Append(',').Append(e.Eye)
                    .Append(',').Append(t.IdentityConsistent).Append(',').Append(e.QualitySufficient)
                    .Append(',').Append(e.SampleCount).Append(',').Append(e.ValidSamples).Append(',').Append(e.InvalidSamples)
                    .Append(',').Append(e.DuplicateSamples).Append(',').Append(e.UntimedSamples).Append(',').Append(e.UniqueTimedSamples);
                Append(b, e.Coverage); Append(b, e.ValidContinuousSeconds);
                Append(b, e.AccuracyMeanDegrees, e.HasMetrics); Append(b, e.AccuracyMedianDegrees, e.HasMetrics);
                Append(b, e.AccuracyP95Degrees, e.HasMetrics); Append(b, e.HorizontalBiasDegrees, e.HasBias);
                Append(b, e.VerticalBiasDegrees, e.HasBias); Append(b, e.PrecisionSdDegrees, e.HasPrecision);
                Append(b, e.PrecisionRmsS2SDegrees, e.HasRms); b.Append(',').Append(e.AdjacentPairs);
                Append(b, e.TimeIntervalMeanMs, e.IntervalCount > 0); Append(b, e.TimeIntervalMedianMs, e.IntervalCount > 0);
                Append(b, e.TimeIntervalP95Ms, e.IntervalCount > 0); Append(b, e.TimeIntervalMaxMs, e.IntervalCount > 0);
                b.Append(',').Append(t.HeadRenderSamples);
                Append(b, t.HeadMaxDisplacementTrackingMeters, t.HeadRenderSamples > 0);
                Append(b, t.HeadMaxRotationDegrees, t.HeadRenderSamples > 0);
                b.Append(',').Append(e.IntervalCount).Append(',').Append(e.LargeGapCount).Append(',').Append(e.NonMonotonicTimestampCount);
                Append(b, e.ApplicationIntervalMaxMs, e.IntervalCount > 0);
                b.Append(',').Append(MethodId).Append(',').Append(e.HasMetrics).Append(',').Append(e.HasBias)
                    .Append(',').Append(e.HasPrecision).Append(',').Append(e.HasRms).Append(',').Append(e.HasSphericalSpread)
                    .Append(',').Append(e.PrecisionCoordinateAmbiguous);
                Append(b, e.BiasMagnitudeDegrees, e.HasBias); Append(b, e.PrecisionSphericalRmsDegrees, e.HasSphericalSpread);
                Append(b, e.PrecisionPlanarRmsS2SDegrees, e.HasRms);
                b.Append('\n');
            }
            return b.ToString();
        }

        private static void Append(StringBuilder b, double value, bool available = true)
        { b.Append(','); if (available && Finite(value)) b.Append(value.ToString("G17", CultureInfo.InvariantCulture)); }

        private sealed class Trial
        {
            public readonly int Index, Target, Repetition;
            public readonly Vector3 TargetPosition;
            private bool m_Consistent = true;
            private readonly Eye[] m_Eyes = { new Eye("Left"), new Eye("Right"), new Eye("Combined") };
            private int m_HeadSamples;
            private V m_FirstHead;
            private double[] m_FirstRotation;
            private double m_HeadDistance, m_HeadAngle;
            public Trial(EyeTrackingValidationSample s)
            { Index = s.TrialIndex; Target = s.TargetIndex; Repetition = s.Repetition; TargetPosition = s.Capture.TargetPosition; }
            public void BreakContinuity() { foreach (var eye in m_Eyes) eye.BreakAllContinuity(); }
            public void Observe(EyeTrackingValidationSample s, bool timed, bool duplicate)
            {
                bool sameTarget = Target == s.TargetIndex && Repetition == s.Repetition &&
                    (new V(TargetPosition) - new V(s.Capture.TargetPosition)).Length < 0.000001;
                if (!sameTarget) { m_Consistent = false; BreakContinuity(); }
                for (int i = 0; i < 3; i++) m_Eyes[i].Observe(s.Capture, i, timed, duplicate, sameTarget);
                var h = s.Capture.HeadRender;
                var p = new V(h.Px, h.Py, h.Pz);
                double n = Math.Sqrt(h.Qx * (double)h.Qx + h.Qy * (double)h.Qy + h.Qz * (double)h.Qz + h.Qw * (double)h.Qw);
                if (!h.Valid || !p.IsFinite || !Finite(n) || n < 0.000001) return;
                double[] q = { h.Qx / n, h.Qy / n, h.Qz / n, h.Qw / n };
                if (m_HeadSamples++ == 0) { m_FirstHead = p; m_FirstRotation = q; }
                m_HeadDistance = Math.Max(m_HeadDistance, (p - m_FirstHead).Length);
                double dot = 0; for (int i = 0; i < 4; i++) dot += q[i] * m_FirstRotation[i];
                m_HeadAngle = Math.Max(m_HeadAngle, 2 * Math.Acos(Clamp(Math.Abs(dot), 0, 1)) * Degrees);
            }
            public EyeTrackingValidationTrialReport Report() => new EyeTrackingValidationTrialReport {
                TrialIndex = Index, TargetIndex = Target, Repetition = Repetition, IdentityConsistent = m_Consistent,
                TargetX = TargetPosition.x, TargetY = TargetPosition.y, TargetZ = TargetPosition.z,
                HeadRenderSamples = m_HeadSamples, HeadMaxDisplacementTrackingMeters = m_HeadDistance,
                HeadMaxRotationDegrees = m_HeadAngle,
                Left = m_Eyes[0].Report(m_Consistent), Right = m_Eyes[1].Report(m_Consistent), Combined = m_Eyes[2].Report(m_Consistent)
            };
        }

        private sealed class Eye
        {
            private readonly string m_Name;
            private readonly List<double> m_Angles = new List<double>(), m_Intervals = new List<double>();
            private readonly List<V> m_Directions = new List<V>();
            private V m_DirectionSum, m_PreviousDirection;
            private int m_Rows, m_Valid, m_Invalid, m_Duplicates, m_Untimed;
            private int m_Pairs, m_LargeGaps, m_NonMonotonic;
            private double m_HorizontalMean, m_VerticalMean, m_HorizontalM2, m_VerticalM2, m_PairSquared, m_PlanarPairSquared, m_Duration;
            private double m_MinHorizontal = double.PositiveInfinity, m_MaxHorizontal = double.NegativeInfinity;
            private bool m_HavePrevious;
            private double m_PreviousTime, m_PreviousReadTime, m_PreviousH, m_PreviousV;
            private bool m_HaveReturnTime;
            private double m_ReturnTime, m_ReturnReadTime, m_MaxReadInterval;
            public Eye(string name) { m_Name = name; }
            public void BreakContinuity() { m_HavePrevious = false; }
            public void BreakAllContinuity() { BreakContinuity(); m_HaveReturnTime = false; }
            public void Observe(EyeMotionCalibrationSample sample, int eyeIndex, bool timed, bool duplicate, bool sameTarget)
            {
                m_Rows++;
                if (duplicate) m_Duplicates++;
                if (!timed) m_Untimed++;
                EyeGeometrySample s = sample.Eye;
                if (timed && !duplicate)
                {
                    if (m_HaveReturnTime)
                    {
                        double returnedDt = s.PoseOvrSeconds - m_ReturnTime;
                        double returnedReadDt = s.ReadOvrSeconds - m_ReturnReadTime;
                        if (returnedDt > 0)
                        {
                            m_Intervals.Add(returnedDt * 1000);
                            if (returnedDt > MaximumPairGapSeconds + 1e-9) m_LargeGaps++;
                        }
                        if (returnedDt <= 0 || returnedReadDt <= 0) { m_NonMonotonic++; BreakContinuity(); }
                        if (returnedReadDt > 0) m_MaxReadInterval = Math.Max(m_MaxReadInterval, returnedReadDt * 1000);
                    }
                    m_HaveReturnTime = true; m_ReturnTime = s.PoseOvrSeconds; m_ReturnReadTime = s.ReadOvrSeconds;
                }
                else if (!timed) m_HaveReturnTime = false;
                V origin, gaze;
                bool valid = Ray(s, eyeIndex, out origin, out gaze);
                V direction = new V(sample.TargetPosition) - origin;
                double length = direction.Length;
                valid = valid && direction.IsFinite && length > 0.000001 && sameTarget;
                if (!valid) { m_Invalid++; BreakContinuity(); return; }
                m_Valid++;
                if (!timed || duplicate) { BreakContinuity(); return; }
                direction = direction / length;
                V right = V.Cross(new V(0, 1, 0), direction);
                if (right.Length < 0.000001) right = V.Cross(new V(0, 0, 1), direction);
                right = right / right.Length;
                V up = V.Cross(direction, right);
                double forward = V.Dot(gaze, direction), horizontal = V.Dot(gaze, right), vertical = V.Dot(gaze, up);
                double h = Math.Atan2(horizontal, forward) * Degrees;
                double v = Math.Atan2(vertical, Math.Sqrt(horizontal * horizontal + forward * forward)) * Degrees;
                V relative = new V(horizontal, vertical, forward);
                relative = relative / relative.Length;
                m_Angles.Add(Angle(relative, new V(0, 0, 1)));
                m_Directions.Add(relative); m_DirectionSum += relative;
                m_MinHorizontal = Math.Min(m_MinHorizontal, h); m_MaxHorizontal = Math.Max(m_MaxHorizontal, h);
                int n = m_Angles.Count;
                double dh = h - m_HorizontalMean, dv = v - m_VerticalMean;
                m_HorizontalMean += dh / n; m_VerticalMean += dv / n;
                m_HorizontalM2 += dh * (h - m_HorizontalMean); m_VerticalM2 += dv * (v - m_VerticalMean);
                double dt = s.PoseOvrSeconds - m_PreviousTime, readDt = s.ReadOvrSeconds - m_PreviousReadTime;
                if (m_HavePrevious && dt > 0 && dt <= MaximumPairGapSeconds + 1e-9 &&
                    readDt > 0 && readDt <= MaximumPairGapSeconds + 1e-9)
                {
                    // Signed angle wrap: +179 to -179 is a 2-degree step.
                    double stepH = Wrap(h - m_PreviousH), stepV = Wrap(v - m_PreviousV);
                    m_PlanarPairSquared += stepH * stepH + stepV * stepV;
                    double sphericalStep = Angle(relative, m_PreviousDirection);
                    m_PairSquared += sphericalStep * sphericalStep;
                    m_Duration += Math.Min(dt, readDt);
                    m_Pairs++;
                }
                m_PreviousTime = s.PoseOvrSeconds; m_PreviousReadTime = s.ReadOvrSeconds;
                m_PreviousH = h; m_PreviousV = v; m_PreviousDirection = relative; m_HavePrevious = true;
            }
            public EyeTrackingValidationEyeMetrics Report(bool consistent)
            {
                int n = m_Angles.Count;
                double coverage = m_Rows > 0 ? n / (double)m_Rows : 0;
                double sumLength = m_DirectionSum.Length;
                bool hasBias = n > 0 && Finite(sumLength) && sumLength / n > 0.000001;
                bool coordinateAmbiguous = n > 1 && m_MaxHorizontal - m_MinHorizontal > 180;
                V center = hasBias ? m_DirectionSum / sumLength : default;
                double sphericalSquared = 0;
                if (hasBias && n > 1)
                    foreach (V value in m_Directions) { double angle = Angle(value, center); sphericalSquared += angle * angle; }
                return new EyeTrackingValidationEyeMetrics {
                    Eye = m_Name, SampleCount = m_Rows, ValidSamples = m_Valid, InvalidSamples = m_Invalid,
                    DuplicateSamples = m_Duplicates, UntimedSamples = m_Untimed, UniqueTimedSamples = n,
                    Coverage = coverage, ValidContinuousSeconds = m_Duration,
                    HasMetrics = n > 0, HasBias = hasBias, HasPrecision = n > 1 && !coordinateAmbiguous,
                    HasRms = m_Pairs > 0, HasSphericalSpread = hasBias && n > 1,
                    PrecisionCoordinateAmbiguous = coordinateAmbiguous,
                    QualitySufficient = consistent && n >= MinimumUniqueTimes && m_Duration + 1e-9 >= MinimumValidSeconds && coverage >= MinimumCoverage,
                    AccuracyMeanDegrees = Mean(m_Angles), AccuracyMedianDegrees = Quantile(m_Angles, 0.5), AccuracyP95Degrees = Quantile(m_Angles, 0.95),
                    HorizontalBiasDegrees = hasBias ? Math.Atan2(center.X, center.Z) * Degrees : 0,
                    VerticalBiasDegrees = hasBias ? Math.Atan2(center.Y, Math.Sqrt(center.X * center.X + center.Z * center.Z)) * Degrees : 0,
                    BiasMagnitudeDegrees = hasBias ? Angle(center, new V(0, 0, 1)) : 0,
                    PrecisionSphericalRmsDegrees = hasBias && n > 1 ? Math.Sqrt(sphericalSquared / n) : 0,
                    PrecisionSdDegrees = n > 1 && !coordinateAmbiguous ? Math.Sqrt(Math.Max(0, (m_HorizontalM2 + m_VerticalM2) / (n - 1))) : 0,
                    PrecisionRmsS2SDegrees = m_Pairs > 0 ? Math.Sqrt(m_PairSquared / m_Pairs) : 0,
                    PrecisionPlanarRmsS2SDegrees = m_Pairs > 0 ? Math.Sqrt(m_PlanarPairSquared / m_Pairs) : 0,
                    AdjacentPairs = m_Pairs, IntervalCount = m_Intervals.Count, LargeGapCount = m_LargeGaps,
                    NonMonotonicTimestampCount = m_NonMonotonic, ApplicationIntervalMaxMs = m_MaxReadInterval,
                    TimeIntervalMeanMs = Mean(m_Intervals),
                    TimeIntervalMedianMs = Quantile(m_Intervals, 0.5), TimeIntervalP95Ms = Quantile(m_Intervals, 0.95),
                    TimeIntervalMaxMs = Quantile(m_Intervals, 1)
                };
            }
        }

        private static EyeTrackingValidationEyeAggregate AggregateTrials(List<EyeTrackingValidationTrialReport> trials, int eye, int expected)
        {
            var result = new EyeTrackingValidationEyeAggregate { Eye = EyeName(eye) };
            var repetitions = new HashSet<int>();
            bool uniqueRepetitions = true;
            foreach (var trial in trials)
            {
                if (!repetitions.Add(trial.Repetition)) uniqueRepetitions = false;
                var value = eye == 0 ? trial.Left : eye == 1 ? trial.Right : trial.Combined;
                if (!trial.IdentityConsistent || !value.QualitySufficient) continue;
                result.ContributingTrials++;
                result.AccuracyMeanDegrees += value.AccuracyMeanDegrees;
                result.MeanTrialMedianDegrees += value.AccuracyMedianDegrees;
                result.MeanTrialP95Degrees += value.AccuracyP95Degrees;
                if (value.HasBias) { result.BiasMagnitudeDegrees += value.BiasMagnitudeDegrees; result.BiasContributingTrials++; }
                if (value.HasPrecision) { result.PrecisionSdDegrees += value.PrecisionSdDegrees; result.PrecisionContributingTrials++; }
                if (value.HasSphericalSpread) { result.PrecisionSphericalRmsDegrees += value.PrecisionSphericalRmsDegrees; result.SphericalContributingTrials++; }
                if (value.HasRms)
                {
                    result.PrecisionRmsS2SDegrees += value.PrecisionRmsS2SDegrees;
                    result.PrecisionPlanarRmsS2SDegrees += value.PrecisionPlanarRmsS2SDegrees;
                    result.RmsContributingTrials++;
                }
            }
            result.HasMetrics = result.ContributingTrials > 0;
            result.ContributingTargets = result.HasMetrics ? 1 : 0;
            result.HasBias = result.BiasContributingTrials > 0; result.BiasContributingTargets = result.HasBias ? 1 : 0;
            result.HasPrecision = result.PrecisionContributingTrials > 0; result.PrecisionContributingTargets = result.HasPrecision ? 1 : 0;
            result.HasRms = result.RmsContributingTrials > 0; result.RmsContributingTargets = result.HasRms ? 1 : 0;
            result.HasSphericalSpread = result.SphericalContributingTrials > 0; result.SphericalContributingTargets = result.HasSphericalSpread ? 1 : 0;
            Divide(result, result.ContributingTrials, result.BiasContributingTrials, result.PrecisionContributingTrials,
                result.RmsContributingTrials, result.SphericalContributingTrials);
            result.QualitySufficient = uniqueRepetitions && expected > 0 && trials.Count == expected && result.ContributingTrials == expected;
            return result;
        }
        private static EyeTrackingValidationEyeAggregate AggregateTargets(EyeTrackingValidationTargetReport[] targets, int eye, bool completed)
        {
            var result = new EyeTrackingValidationEyeAggregate { Eye = EyeName(eye), QualitySufficient = completed };
            foreach (var target in targets)
            {
                var value = eye == 0 ? target.Left : eye == 1 ? target.Right : target.Combined;
                result.QualitySufficient &= value.QualitySufficient;
                if (!value.HasMetrics) continue;
                result.ContributingTargets++; result.ContributingTrials += value.ContributingTrials;
                result.AccuracyMeanDegrees += value.AccuracyMeanDegrees;
                result.MeanTrialMedianDegrees += value.MeanTrialMedianDegrees;
                result.MeanTrialP95Degrees += value.MeanTrialP95Degrees;
                if (value.HasBias)
                {
                    result.BiasMagnitudeDegrees += value.BiasMagnitudeDegrees; result.BiasContributingTargets++;
                    result.BiasContributingTrials += value.BiasContributingTrials;
                }
                if (value.HasPrecision)
                {
                    result.PrecisionSdDegrees += value.PrecisionSdDegrees; result.PrecisionContributingTargets++;
                    result.PrecisionContributingTrials += value.PrecisionContributingTrials;
                }
                if (value.HasSphericalSpread)
                {
                    result.PrecisionSphericalRmsDegrees += value.PrecisionSphericalRmsDegrees; result.SphericalContributingTargets++;
                    result.SphericalContributingTrials += value.SphericalContributingTrials;
                }
                if (value.HasRms)
                {
                    result.PrecisionRmsS2SDegrees += value.PrecisionRmsS2SDegrees;
                    result.PrecisionPlanarRmsS2SDegrees += value.PrecisionPlanarRmsS2SDegrees; result.RmsContributingTargets++;
                    result.RmsContributingTrials += value.RmsContributingTrials;
                }
            }
            result.HasMetrics = result.ContributingTargets > 0;
            result.HasBias = result.BiasContributingTargets > 0; result.HasPrecision = result.PrecisionContributingTargets > 0;
            result.HasRms = result.RmsContributingTargets > 0; result.HasSphericalSpread = result.SphericalContributingTargets > 0;
            Divide(result, result.ContributingTargets, result.BiasContributingTargets, result.PrecisionContributingTargets,
                result.RmsContributingTargets, result.SphericalContributingTargets);
            return result;
        }
        private static void Divide(EyeTrackingValidationEyeAggregate value, int count, int biasCount, int sdCount, int rmsCount, int sphericalCount)
        {
            if (count > 0) { value.AccuracyMeanDegrees /= count; value.MeanTrialMedianDegrees /= count; value.MeanTrialP95Degrees /= count; }
            if (biasCount > 0) value.BiasMagnitudeDegrees /= biasCount;
            if (sdCount > 0) value.PrecisionSdDegrees /= sdCount;
            if (rmsCount > 0) { value.PrecisionRmsS2SDegrees /= rmsCount; value.PrecisionPlanarRmsS2SDegrees /= rmsCount; }
            if (sphericalCount > 0) value.PrecisionSphericalRmsDegrees /= sphericalCount;
        }
        private static string EyeName(int eye) => eye == 0 ? "Left" : eye == 1 ? "Right" : "Combined";
        private static bool Ray(EyeGeometrySample s, int eye, out V origin, out V direction)
        {
            EyeGeometryFlags flags = EyeGeometryFlags.SdkRead | EyeGeometryFlags.WorldTransform;
            if (eye == 0) { origin = new V(s.LeftOrigin); direction = new V(s.LeftDirection); flags |= EyeGeometryFlags.LeftSdkValid | EyeGeometryFlags.LeftRay; }
            else if (eye == 1) { origin = new V(s.RightOrigin); direction = new V(s.RightDirection); flags |= EyeGeometryFlags.RightSdkValid | EyeGeometryFlags.RightRay; }
            else { origin = new V(s.CombinedOrigin); direction = new V(s.CombinedDirection); flags |= EyeGeometryFlags.CombinedRay | EyeGeometryFlags.LeftSdkValid | EyeGeometryFlags.RightSdkValid | EyeGeometryFlags.LeftRay | EyeGeometryFlags.RightRay; }
            double n = direction.Length;
            bool valid = (s.Flags & flags) == flags && origin.IsFinite && direction.IsFinite && n > 0.000001;
            if (valid) direction = direction / n;
            return valid;
        }
        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
        private static double Clamp(double value, double min, double max) => Math.Max(min, Math.Min(max, value));
        private static double Angle(V a, V b) => Math.Atan2(V.Cross(a, b).Length, Clamp(V.Dot(a, b), -1, 1)) * Degrees;
        private static double Wrap(double angle) { while (angle > 180) angle -= 360; while (angle < -180) angle += 360; return angle; }
        private static double Mean(List<double> values) { double sum = 0; foreach (double v in values) sum += v; return values.Count == 0 ? 0 : sum / values.Count; }
        private static double Quantile(List<double> values, double p)
        {
            if (values.Count == 0) return 0;
            double[] sorted = values.ToArray(); Array.Sort(sorted);
            double index = (sorted.Length - 1) * p; int lower = (int)Math.Floor(index), upper = (int)Math.Ceiling(index);
            return sorted[lower] + (sorted[upper] - sorted[lower]) * (index - lower);
        }
        // Arithmetic stays in double precision and does not call Unity native APIs.
        private struct V
        {
            public double X, Y, Z;
            public V(double x, double y, double z) { X = x; Y = y; Z = z; }
            public V(Vector3 v) : this(v.x, v.y, v.z) { }
            public bool IsFinite => Finite(X) && Finite(Y) && Finite(Z);
            public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
            public static V operator +(V a, V b) => new V(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
            public static V operator -(V a, V b) => new V(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
            public static V operator /(V a, double b) => new V(a.X / b, a.Y / b, a.Z / b);
            public static double Dot(V a, V b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
            public static V Cross(V a, V b) => new V(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        }
    }
}
