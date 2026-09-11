using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using GameLogic;
using GameMain;
using UnityEngine;

internal static class Program
{
    private static readonly List<object> Results = new List<object>();
    private static string Output;
    private static int Main()
    {
        Output = Path.Combine(Directory.GetCurrentDirectory(), "Tools", "EyeTrackingValidationSmoke", "results",
            DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ", CultureInfo.InvariantCulture) + "_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Output);
        var tests = new (string Name, Action Run)[] {
            ("known angular bias, SDK confidence 0.5 and independent origins", Bias),
            ("known noise precision and linear quantiles", Noise),
            ("symmetric errors distinguish angular accuracy, vector bias, sample SD and spherical RMS", SymmetricBias),
            ("directions across the azimuth branch retain spherical metrics but not a false local SD", CircularBranch),
            ("oblique directions use exact spherical S2S and retain legacy planar S2S", SphericalPair),
            ("moving eye origins fixating a fixed target do not manufacture target-relative noise", MovingOrigins),
            ("opposing directions have no invented vector mean or spherical spread", UndefinedVectorMean),
            ("new aggregates omit undefined metrics independently instead of averaging placeholder zero", MetricAvailabilityAggregation),
            ("timestamp reversal breaks S2S without discarding valid angular observations", TimeReversal),
            ("v2 metric CSV traces method and flags while leaving unavailable values blank", NewMetricCsv),
            ("invalid samples break RMS continuity", InvalidBreak),
            ("explicit SDK repeated sample breaks RMS continuity", RepeatedBreak),
            ("actual duplicate expression timestamp breaks RMS continuity", TimestampRepeatBreak),
            ("large expression and application gaps break RMS continuity", GapBreak),
            ("stage and trial boundaries never form RMS pairs", BoundaryBreak),
            ("untimed geometry is counted but not treated as independent samples", Untimed),
            ("invalid one eye does not discard the other eye", EyeIndependence),
            ("target ray uses eye origin and ignores physics hit", EyeOriginAndHit),
            ("within-trial and across-target means do not favor densely sampled trials", EqualWeight),
            ("39 sufficient trials complete all 13 targets", Complete),
            ("aborted full recording and missing targets stay insufficient", Incomplete),
            ("empty recording and invalid geometry do not manufacture zero error", Missing),
            ("changed target within trial invalidates its quality", Identity),
            ("out of range trial identity and duplicated repetitions do not complete", TrialIdentity),
            ("head motion metadata is descriptive and does not reject accurate rays", HeadMotion),
            ("13 point layout and shuffle preserve complete reproducible coverage", Protocol),
            ("CSV uses invariant decimals and blank unavailable metrics", Csv),
            ("writer keeps every invalid/repeated row and columns under invariant culture", WriterRows),
            ("writer drains accepted rows, closes files, stops admission and preserves value copies", WriterDrain),
            ("writer CreateNew never overwrites an existing session file", WriterNoOverwrite),
            ("writer complete 39-trial session and cancelled session remain distinct", WriterCompletion),
            ("writer closes events after data Flush and Dispose both fail", () => WriterCleanupFault(true, false)),
            ("writer closes events after data Dispose fails with successful Flush", () => WriterCleanupFault(false, false)),
            ("writer independently attempts both failing closes and retains both errors", () => WriterCleanupFault(true, true)),
            ("production types come from real Unity and Mirror assemblies", ActualAssemblies)
        };
        int failed = 0;
        foreach (var test in tests)
        {
            try { test.Run(); Results.Add(new { test.Name, Passed = true }); Console.WriteLine("PASS " + test.Name); }
            catch (Exception ex) { failed++; Results.Add(new { test.Name, Passed = false, Error = ex.ToString() }); Console.WriteLine("FAIL " + test.Name + " " + ex); }
        }
        File.WriteAllText(Path.Combine(Output, "results.json"), JsonSerializer.Serialize(new {
            Tests = tests.Length, Passed = tests.Length - failed, Failed = failed,
            Framework = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            UnityAssembly = typeof(Vector3).Assembly.Location,
            MirrorAssembly = typeof(Mirror.NetworkMessage).Assembly.Location,
            SourceSha256 = SourceHashes(),
            ValidationScope = "Actual production metric/protocol/payload sources compiled against real UnityEngine.CoreModule and Mirror assemblies; no Unity scene, headset, rendering, display exposure or hardware precision validation.", Results
        }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine((tests.Length - failed) + "/" + tests.Length + " passed. " + Output);
        return failed == 0 ? 0 : 1;
    }

    private static EyeTrackingValidationSample Sample(double time, double degrees = 2, int trial = 0, int target = 0, int repetition = 0)
    {
        float x = (float)Math.Sin(degrees * Math.PI / 180), z = (float)Math.Cos(degrees * Math.PI / 180);
        return new EyeTrackingValidationSample {
            Session = 7, Sequence = (ulong)(time * 10000), Stage = EyeTrackingValidationStage.Measuring,
            TrialIndex = trial, TargetIndex = target, Repetition = repetition, TrialElapsed = 1 + (time % 4),
            Capture = new EyeMotionCalibrationSample {
                TargetPosition = new Vector3(0, 0, 1), TargetRotation = new Quaternion(0, 0, 0, 1),
                HeadRender = new RigidPoseValue { Valid = true, Qw = 1 },
                Eye = new EyeGeometrySample {
                    Flags = EyeGeometryFlags.SdkRead | EyeGeometryFlags.WorldTransform | EyeGeometryFlags.Timing |
                        EyeGeometryFlags.LeftSdkValid | EyeGeometryFlags.RightSdkValid | EyeGeometryFlags.LeftRay |
                        EyeGeometryFlags.RightRay | EyeGeometryFlags.CombinedRay,
                    ReadOvrSeconds = time + 0.005, PoseOvrSeconds = time,
                    LeftConfidence = 0.5f, RightConfidence = 0.5f,
                    LeftDirection = new Vector3(x, 0, z), RightDirection = new Vector3(x, 0, z), CombinedDirection = new Vector3(x, 0, z)
                }
            }
        };
    }
    private static EyeTrackingValidationEyeMetrics Eye(EyeTrackingValidationMetrics m) => m.BuildReport(39, false).Trials[0].Combined;
    private static void Observe(EyeTrackingValidationMetrics m, int trial, int target, int repetition, double degrees, int count = 121)
    { for (int i = 0; i < count; i++) m.Observe(Sample(100 + trial * 10 + i * 2.4 / (count - 1), degrees, trial, target, repetition)); }
    private static void Bias()
    {
        var m = new EyeTrackingValidationMetrics(); Observe(m, 0, 0, 0, 7);
        var e = Eye(m); Near(e.AccuracyMeanDegrees, 7, 1e-5); Near(e.PrecisionSdDegrees, 0); Near(e.PrecisionRmsS2SDegrees, 0);
        Check(e.QualitySufficient && e.ValidSamples == 121 && e.UniqueTimedSamples == 121, "confidence 0.5 remains valid");
        Near(e.Coverage, 1); Near(e.ValidContinuousSeconds, 2.4); Near(e.TimeIntervalMeanMs, 20);
    }
    private static void Noise()
    {
        var m = new EyeTrackingValidationMetrics(); m.Observe(Sample(100, 1)); m.Observe(Sample(100.02, 3)); m.Observe(Sample(100.04, 1));
        var e = Eye(m); Near(e.AccuracyMeanDegrees, 5.0 / 3, 1e-5); Near(e.AccuracyMedianDegrees, 1, 1e-5);
        Near(e.AccuracyP95Degrees, 2.8, 1e-5); Near(e.PrecisionSdDegrees, Math.Sqrt(4.0 / 3), 1e-5); Near(e.PrecisionRmsS2SDegrees, 2, 1e-5);
    }
    private static EyeTrackingValidationSample AngularSample(double time, double horizontal, double vertical = 0,
        int trial = 0, int target = 0, int repetition = 0)
    {
        var s = Sample(time, 0, trial, target, repetition);
        double h = horizontal * Math.PI / 180, v = vertical * Math.PI / 180;
        var direction = new Vector3((float)(Math.Sin(h) * Math.Cos(v)), (float)Math.Sin(v), (float)(Math.Cos(h) * Math.Cos(v)));
        s.Capture.Eye.LeftDirection = s.Capture.Eye.RightDirection = s.Capture.Eye.CombinedDirection = direction;
        return s;
    }
    private static void SymmetricBias()
    {
        var m = new EyeTrackingValidationMetrics(); m.Observe(AngularSample(100, -1)); m.Observe(AngularSample(100.02, 1));
        var e = Eye(m);
        Check(e.HasBias && e.HasSphericalSpread && e.HasPrecision && e.HasRms, "metric availability");
        Near(e.AccuracyMeanDegrees, 1, 1e-5); Near(e.BiasMagnitudeDegrees, 0); Near(e.HorizontalBiasDegrees, 0);
        Near(e.PrecisionSphericalRmsDegrees, 1, 1e-5); Near(e.PrecisionSdDegrees, Math.Sqrt(2), 1e-5);
        Near(e.PrecisionRmsS2SDegrees, 2, 1e-5); Near(e.PrecisionPlanarRmsS2SDegrees, 2, 1e-5);
    }
    private static void CircularBranch()
    {
        var m = new EyeTrackingValidationMetrics(); m.Observe(AngularSample(100, 179)); m.Observe(AngularSample(100.02, -179));
        var e = Eye(m);
        Check(e.PrecisionCoordinateAmbiguous && !e.HasPrecision && e.HasBias && e.HasSphericalSpread, "branch disables only local SD");
        Near(e.AccuracyMeanDegrees, 179, 1e-5); Near(e.BiasMagnitudeDegrees, 180); Near(Math.Abs(e.HorizontalBiasDegrees), 180);
        Near(e.PrecisionSphericalRmsDegrees, 1, 1e-5); Near(e.PrecisionRmsS2SDegrees, 2, 1e-5);
        Near(e.PrecisionPlanarRmsS2SDegrees, 2, 1e-5);
    }
    private static void SphericalPair()
    {
        var m = new EyeTrackingValidationMetrics(); m.Observe(AngularSample(100, -1, 60)); m.Observe(AngularSample(100.02, 1, 60));
        var e = Eye(m);
        double expected = Math.Acos(.75 + .25 * Math.Cos(2 * Math.PI / 180)) * 180 / Math.PI;
        Near(e.PrecisionRmsS2SDegrees, expected, 1e-5); Near(e.PrecisionPlanarRmsS2SDegrees, 2, 1e-5);
        Check(e.PrecisionRmsS2SDegrees < e.PrecisionPlanarRmsS2SDegrees * .51, "spherical geometry, not coordinate subtraction");
    }
    private static void MovingOrigins()
    {
        var m = new EyeTrackingValidationMetrics();
        for (int i = 0; i < 121; i++)
        {
            var s = Sample(100 + i * .02);
            var origin = new Vector3(-.3f + i * .005f, (float)(.05 * Math.Sin(i * .1)), .1f);
            var direction = new Vector3(-origin.x, -origin.y, 1 - origin.z);
            s.Capture.Eye.LeftOrigin = s.Capture.Eye.RightOrigin = s.Capture.Eye.CombinedOrigin = origin;
            s.Capture.Eye.LeftDirection = s.Capture.Eye.RightDirection = s.Capture.Eye.CombinedDirection = direction;
            s.Capture.HeadRender.Px = origin.x; s.Capture.HeadRender.Py = origin.y;
            m.Observe(s);
        }
        var t = m.BuildReport(39, false).Trials[0]; var e = t.Combined;
        Check(e.QualitySufficient && t.HeadMaxDisplacementTrackingMeters > .59, "head motion remains descriptive");
        Near(e.AccuracyMeanDegrees, 0, 1e-5); Near(e.BiasMagnitudeDegrees, 0, 1e-5);
        Near(e.PrecisionSphericalRmsDegrees, 0, 1e-5); Near(e.PrecisionRmsS2SDegrees, 0, 1e-5);
    }
    private static void UndefinedVectorMean()
    {
        var m = new EyeTrackingValidationMetrics(); m.Observe(AngularSample(100, -90)); m.Observe(AngularSample(100.02, 90));
        var e = Eye(m);
        Check(e.HasMetrics && e.HasRms && !e.HasBias && !e.HasSphericalSpread, "opposed vectors have no stable direction centroid");
        Near(e.AccuracyMeanDegrees, 90); Near(e.PrecisionRmsS2SDegrees, 180);
        m = new EyeTrackingValidationMetrics(); m.Observe(AngularSample(100, 0));
        Check(Eye(m).HasBias && !Eye(m).HasSphericalSpread && !Eye(m).HasRms, "one sample has direction but no dispersion estimate");
    }
    private static void MetricAvailabilityAggregation()
    {
        var m = new EyeTrackingValidationMetrics();
        Observe(m, 0, 0, 0, 3, 122); Observe(m, 1, 1, 0, 7, 122);
        for (int i = 0; i < 122; i++) m.Observe(AngularSample(230 + i * .02, i % 2 == 0 ? -90 : 90, 0, 13, 0, 1));
        var r = m.BuildReport(39, false); var target = r.Targets[0].Combined; var total = r.Eyes[2];
        Check(r.Trials[2].Combined.QualitySufficient && !r.Trials[2].Combined.HasBias, "data sufficiency independent from undefined vector mean");
        Near(target.AccuracyMeanDegrees, 46.5, 1e-5); Near(target.BiasMagnitudeDegrees, 3, 1e-5);
        Near(total.AccuracyMeanDegrees, 26.75, 1e-5); Near(total.BiasMagnitudeDegrees, 5, 1e-5);
        Check(target.ContributingTrials == 2 && target.BiasContributingTrials == 1 && target.SphericalContributingTrials == 1, "target denominators separate");
        Check(total.ContributingTrials == 3 && total.BiasContributingTrials == 2 && total.BiasContributingTargets == 2 &&
            total.SphericalContributingTrials == 2 && total.SphericalContributingTargets == 2, "overall denominators separate");
        m = new EyeTrackingValidationMetrics();
        for (int i = 0; i < 122; i++) m.Observe(AngularSample(100 + i * .02, i % 2 == 0 ? 179 : -179));
        total = m.BuildReport(39, false).Eyes[2];
        Check(total.HasMetrics && total.HasBias && total.HasSphericalSpread && !total.HasPrecision && total.PrecisionContributingTrials == 0,
            "undefined local SD not presented as an available zero aggregate");
    }
    private static void TimeReversal()
    {
        var m = new EyeTrackingValidationMetrics(); m.Observe(Sample(100, 1));
        var reversed = Sample(99.9, 80); reversed.Capture.Eye.ReadOvrSeconds = 100.025; m.Observe(reversed);
        var next = Sample(99.92, 81); next.Capture.Eye.ReadOvrSeconds = 100.045; m.Observe(next);
        var e = Eye(m);
        Check(e.NonMonotonicTimestampCount == 1 && e.AdjacentPairs == 1 && e.UniqueTimedSamples == 3, "reversal is a discontinuity, not a gaze-error filter");
        Near(e.PrecisionRmsS2SDegrees, 1, 1e-5); Near(e.AccuracyMeanDegrees, 54, 1e-5);
    }
    private static void NewMetricCsv()
    {
        var m = new EyeTrackingValidationMetrics(); m.Observe(AngularSample(100, -90)); m.Observe(AngularSample(100.02, 90));
        var report = m.BuildReport(39, false); var rows = ParseCsv(EyeTrackingValidationMetrics.ToCsv(report));
        Check(report.Version == 2 && report.MetricMethodId == EyeTrackingValidationMetrics.MethodId, "versioned method");
        var header = rows[0]; var row = rows[3];
        Check(row[header.IndexOf("MetricMethodId")] == EyeTrackingValidationMetrics.MethodId && row[header.IndexOf("HasBias")] == "False", "CSV flags/method");
        foreach (string field in new[] { "BiasMagnitudeDegrees", "HorizontalBiasDegrees", "VerticalBiasDegrees", "PrecisionSphericalRmsDegrees" })
            Check(row[header.IndexOf(field)] == "", "undefined " + field + " blank");
        m = new EyeTrackingValidationMetrics(); m.Observe(AngularSample(100, 179)); m.Observe(AngularSample(100.02, -179));
        rows = ParseCsv(EyeTrackingValidationMetrics.ToCsv(m.BuildReport(39, false))); row = rows[3];
        Check(row[header.IndexOf("HasPrecision")] == "False" && row[header.IndexOf("PrecisionCoordinateAmbiguous")] == "True" &&
            row[header.IndexOf("PrecisionSdDegrees")] == "", "ambiguous SD not serialized as zero or huge variance");
        Check(rows.All(r => r.Count == header.Count), "extended CSV shape");
    }
    private static void InvalidBreak()
    {
        var m = new EyeTrackingValidationMetrics(); m.Observe(Sample(100, 1)); var invalid = Sample(100.02, 80);
        invalid.Capture.Eye.Flags &= ~EyeGeometryFlags.CombinedRay; m.Observe(invalid); m.Observe(Sample(100.04, 3)); m.Observe(Sample(100.06, 4));
        var e = Eye(m); Check(e.AdjacentPairs == 1 && e.InvalidSamples == 1 && e.ValidSamples == 3, "invalid continuity"); Near(e.PrecisionRmsS2SDegrees, 1, 1e-5);
    }
    private static void RepeatedBreak()
    {
        var m = new EyeTrackingValidationMetrics(); m.Observe(Sample(100, 1)); var repeated = Sample(100.02, 80);
        repeated.Capture.EyeSourceRepeated = true; m.Observe(repeated); m.Observe(Sample(100.04, 3));
        var e = Eye(m); Check(e.AdjacentPairs == 0 && e.DuplicateSamples == 1 && e.UniqueTimedSamples == 2, "explicit repeat excluded and breaks pairs"); Near(e.AccuracyMeanDegrees, 2, 1e-5);
    }
    private static void TimestampRepeatBreak()
    {
        var m = new EyeTrackingValidationMetrics(); m.Observe(Sample(100, 1)); m.Observe(Sample(100, 80)); m.Observe(Sample(100.04, 3));
        var e = Eye(m); Check(e.AdjacentPairs == 0 && e.DuplicateSamples == 1 && e.UniqueTimedSamples == 2, "same timestamp repeat");
    }
    private static void GapBreak()
    {
        var m = new EyeTrackingValidationMetrics(); m.Observe(Sample(100, 1)); m.Observe(Sample(100.10, 50)); m.Observe(Sample(100.12, 51));
        var e = Eye(m); Check(e.AdjacentPairs == 1, "expression gap"); Near(e.PrecisionRmsS2SDegrees, 1, 1e-5);
        Check(e.IntervalCount == 2 && e.LargeGapCount == 1, "large intervals retained for quality"); Near(e.TimeIntervalMaxMs, 100);
        m = new EyeTrackingValidationMetrics(); m.Observe(Sample(100, 1)); var delayed = Sample(100.02, 50);
        delayed.Capture.Eye.ReadOvrSeconds += 0.1; m.Observe(delayed); Check(Eye(m).AdjacentPairs == 0, "application gap"); Near(Eye(m).ApplicationIntervalMaxMs, 120);
    }
    private static void BoundaryBreak()
    {
        var m = new EyeTrackingValidationMetrics(); m.Observe(Sample(100, 1)); var settle = Sample(100.01, 80);
        settle.Stage = EyeTrackingValidationStage.Settling; m.Observe(settle); m.Observe(Sample(100.02, 50)); m.Observe(Sample(100.04, 80, 1, 1));
        var r = m.BuildReport(39, false); Check(r.AllRows == 4 && r.MeasuringRows == 3, "stage counters");
        Check(r.Trials.All(t => t.Combined.AdjacentPairs == 0), "stage/target pair boundary");
    }
    private static void Untimed()
    {
        var m = new EyeTrackingValidationMetrics(); var s = Sample(100);
        s.Capture.Eye.Flags &= ~EyeGeometryFlags.Timing; m.Observe(s);
        var e = Eye(m); Check(e.ValidSamples == 1 && e.UntimedSamples == 1 && !e.HasMetrics && !e.QualitySufficient, "untimed not independent");
    }
    private static void EyeIndependence()
    {
        var m = new EyeTrackingValidationMetrics(); var s = Sample(100);
        s.Capture.Eye.Flags &= ~EyeGeometryFlags.LeftSdkValid; m.Observe(s);
        var t = m.BuildReport(39, false).Trials[0]; Check(!t.Left.HasMetrics && t.Right.HasMetrics && !t.Combined.HasMetrics, "per-eye availability");
    }
    private static void EyeOriginAndHit()
    {
        var m = new EyeTrackingValidationMetrics(); var s = Sample(100);
        s.Capture.Eye.LeftOrigin = new Vector3(1, 0, 0); s.Capture.Eye.LeftDirection = new Vector3(-1, 0, 1);
        s.Capture.Eye.RightOrigin = new Vector3(-1, 0, 0); s.Capture.Eye.RightDirection = new Vector3(1, 0, 1);
        s.Capture.Eye.CombinedDirection = new Vector3(0, 0, 1); s.Capture.Eye.HitPoint = new Vector3(10000, 3000, -1);
        s.Capture.Eye.MinimumHitConfidence = 0.99f; m.Observe(s);
        var t = m.BuildReport(39, false).Trials[0]; Near(t.Left.AccuracyMeanDegrees, 0, 1e-5); Near(t.Right.AccuracyMeanDegrees, 0, 1e-5); Near(t.Combined.AccuracyMeanDegrees, 0, 1e-5);
    }
    private static void EqualWeight()
    {
        var m = new EyeTrackingValidationMetrics(); Observe(m, 0, 0, 0, 1, 121); Observe(m, 13, 0, 1, 9, 481); Observe(m, 1, 1, 0, 10, 61);
        var r = m.BuildReport(39, false); Near(r.Targets[0].Combined.AccuracyMeanDegrees, 5, 1e-5); Near(r.Eyes[2].AccuracyMeanDegrees, 7.5, 1e-5);
        Check(r.Eyes[2].ContributingTargets == 2 && !r.QualitySufficient, "partial aggregate explicit");
    }
    private static void Complete()
    {
        var m = new EyeTrackingValidationMetrics(); for (int t = 0; t < 39; t++) Observe(m, t, t % 13, t / 13, 2);
        var r = m.BuildReport(39, true); Check(r.QualitySufficient && r.ObservedTrials == 39 && r.Eyes[2].ContributingTargets == 13, "complete/sufficient");
        Near(r.Eyes[2].AccuracyMeanDegrees, 2, 1e-5);
        File.WriteAllText(Path.Combine(Output, "synthetic-complete-report.json"), JsonSerializer.Serialize(r, new JsonSerializerOptions { IncludeFields = true, WriteIndented = true }));
        File.WriteAllText(Path.Combine(Output, "synthetic-complete-trials.csv"), EyeTrackingValidationMetrics.ToCsv(r));
        Check(!m.BuildReport(39, false).QualitySufficient, "aborted never complete");
    }
    private static void Incomplete()
    {
        var m = new EyeTrackingValidationMetrics(); Observe(m, 0, 0, 0, 2);
        var r = m.BuildReport(39, true); Check(!r.QualitySufficient && r.MissingTrials == 38 && !r.Targets[12].Combined.HasMetrics, "missing trials/target");
        Check(!r.Eyes[2].QualitySufficient && r.Eyes[2].HasMetrics, "available estimates preliminary");
    }
    private static void Missing()
    {
        var m = new EyeTrackingValidationMetrics(); var r = m.BuildReport(39, true); Check(!r.QualitySufficient && r.Eyes.All(e => !e.HasMetrics), "empty cannot pass");
        var s = Sample(100); s.Capture.Eye.CombinedDirection = new Vector3(float.NaN, 0, 0); m.Observe(s);
        Check(!Eye(m).HasMetrics && Eye(m).InvalidSamples == 1, "non-finite direction");
        m = new EyeTrackingValidationMetrics(); s = Sample(100); s.Capture.TargetPosition = new Vector3(0, 0, 0); m.Observe(s);
        Check(!Eye(m).HasMetrics, "zero target direction");
    }
    private static void Identity()
    {
        var m = new EyeTrackingValidationMetrics(); Observe(m, 0, 0, 0, 2);
        var changed = Sample(104, 2); changed.TargetIndex = 1; m.Observe(changed);
        var t = m.BuildReport(39, true).Trials[0]; Check(!t.IdentityConsistent && !t.Combined.QualitySufficient, "target mutation");
    }
    private static void TrialIdentity()
    {
        var m = new EyeTrackingValidationMetrics(); for (int t = 0; t < 39; t++) Observe(m, t + 1, t % 13, t / 13, 2);
        Check(!m.BuildReport(39, true).QualitySufficient, "out-of-range/absent first trial");
        m = new EyeTrackingValidationMetrics(); for (int t = 0; t < 39; t++) Observe(m, t, t % 13, 0, 2);
        Check(!m.BuildReport(39, true).QualitySufficient, "same repetition mislabeled");
    }
    private static void HeadMotion()
    {
        var m = new EyeTrackingValidationMetrics(); for (int i = 0; i < 121; i++) { var s = Sample(100 + i * .02); s.Capture.HeadRender.Px = i / 120f; m.Observe(s); }
        var t = m.BuildReport(39, true).Trials[0]; Near(t.HeadMaxDisplacementTrackingMeters, 1); Check(t.HeadRenderSamples == 121 && t.Combined.QualitySufficient, "head motion descriptive");
    }
    private static void Protocol()
    {
        var a = EyeTrackingValidationProtocol.BuildTrialOrder(13013); var b = EyeTrackingValidationProtocol.BuildTrialOrder(13013);
        Check(a.SequenceEqual(b) && a.Length == 39, "stable deterministic order");
        for (int r = 0; r < 3; r++) Check(a.Skip(r * 13).Take(13).Distinct().Count() == 13, "without-replacement repetition");
        Check(!a.SequenceEqual(EyeTrackingValidationProtocol.BuildTrialOrder(13)), "seed changes order");
        for (int i = 0; i < 13; i++) { var d = EyeTrackingValidationProtocol.TargetDirection(i); Near(Math.Sqrt(d.x * (double)d.x + d.y * (double)d.y + d.z * (double)d.z), 1, 1e-6); }
        double elapsed; int trial; Check(EyeTrackingValidationProtocol.StageAt(10, 3, out elapsed, out trial) == EyeTrackingValidationStage.Settling && trial == 0, "settling boundary");
        Check(EyeTrackingValidationProtocol.StageAt(11, 3, out elapsed, out trial) == EyeTrackingValidationStage.Measuring, "measuring boundary");
        Check(EyeTrackingValidationProtocol.StageAt(205, 3, out elapsed, out trial) == EyeTrackingValidationStage.Completed, "completion boundary");
    }
    private static void Csv()
    {
        var previous = CultureInfo.CurrentCulture; try {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var m = new EyeTrackingValidationMetrics(); var s = Sample(100, 1.5); s.Capture.Eye.Flags &= ~EyeGeometryFlags.CombinedRay; m.Observe(s);
            string[] rows = EyeTrackingValidationMetrics.ToCsv(m.BuildReport(39, false)).Trim().Split('\n');
            int width = rows[0].Split(',').Length; Check(rows.All(row => row.Split(',').Length == width), "column width under comma decimal culture");
            string[] combined = rows[3].Split(','); Check(combined[14] == "" && combined[19] == "" && combined[20] == "", "missing metrics blank");
        } finally { CultureInfo.CurrentCulture = previous; }
    }
    private static void ActualAssemblies()
    {
        Check(typeof(Vector3).Assembly.GetName().Name == "UnityEngine.CoreModule", "real Vector3");
        Check(typeof(Mirror.NetworkMessage).Assembly.GetName().Name == "Mirror", "real Mirror marker");
        Check(typeof(EyeTrackingValidationMetrics).Assembly == typeof(Program).Assembly, "production source compiled into test");
    }
    private static string WriterFolder(string name)
    { string path = Path.Combine(Output, name); Directory.CreateDirectory(path); return path; }
    private static void WriterRows()
    {
        var previous = CultureInfo.CurrentCulture; try {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            string folder = WriterFolder("writer-rows");
            using (var writer = new EyeTrackingValidationWriter(folder, 7, 39))
            {
                var good = Sample(100, 1.5); good.Elapsed = 12.345;
                Check(writer.Enqueue(good, 42, 1700000000123.25), "good row");
                var invalid = Sample(100.02); invalid.Capture.Eye.Flags &= ~EyeGeometryFlags.CombinedRay;
                Check(writer.Enqueue(invalid, 42, 1700000000124.25), "invalid row retained");
                var repeated = Sample(100.04); repeated.Capture.EyeSourceRepeated = true;
                Check(writer.Enqueue(repeated, 42, 1700000000125.25), "repeat row retained");
                string reason = "quoted \"instruction\", pause\r\nsecond line";
                Check(writer.EnqueueEvent("State, change", reason, 1700000000126.25, 3), "event with delimiters");
                Check(writer.Stop("Cancelled", false), "drained stop");
                var e = writer.Report.Trials[0].Combined;
                Check(writer.WrittenSampleCount == 3 && e.SampleCount == 3 && e.InvalidSamples == 1 && e.DuplicateSamples == 1 && e.UniqueTimedSamples == 1, "writer/metrics admission distinction");
                Check(!writer.Report.Completed && !writer.Report.QualitySufficient, "cancelled metadata");
                string[] rows = File.ReadAllLines(Path.Combine(folder, EyeTrackingValidationProtocol.FileName));
                int width = EyeTrackingValidationWriter.Header.Split(',').Length;
                Check(rows.Length == 4 && rows.All(row => row.Split(',').Length == width), "every row matches " + width + " header columns");
                Check(rows[1].Contains(",12.345,") && rows[1].Contains(",1700000000123.25,"), "invariant numeric fields");
                var events = ParseCsv(File.ReadAllText(Path.Combine(folder, "events.csv")));
                Check(events.Count == 3 && events.All(row => row.Count == 6), "event and End widths");
                Check(events[1][4] == "State, change" && events[1][5] == reason && events[2][4] == "End", "quoted event roundtrip/End");
            }
        } finally { CultureInfo.CurrentCulture = previous; }
    }
    private static void WriterDrain()
    {
        string folder = WriterFolder("writer-drain"); var writer = new EyeTrackingValidationWriter(folder, 7, 39);
        var sample = Sample(100); Check(writer.Enqueue(sample, 9, 1), "copy accepted"); sample.TargetIndex = 12;
        var foreign = Sample(100.01); foreign.Session = 8; Check(!writer.Enqueue(foreign, 9, 2), "foreign session rejected");
        for (int i = 1; i < 1000; i++) Check(writer.Enqueue(Sample(100 + i * .01), 9, 3), "queued sample");
        Check(writer.Stop("Stopped", false), "drain completes");
        Check(writer.WrittenSampleCount == 1000 && writer.Report.Trials[0].TargetIndex == 0 && writer.Report.Trials[0].IdentityConsistent, "value-copy/drain");
        Check(!writer.Enqueue(Sample(111), 9, 4) && !writer.EnqueueEvent("Late", "", 4, 1001), "no admission after Stop");
        Check(writer.Stop("Repeated", true) && !writer.Report.Completed, "repeat Stop cannot upgrade cancellation");
        writer.Dispose(); writer.Dispose();
        using (new FileStream(Path.Combine(folder, EyeTrackingValidationProtocol.FileName), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        using (new FileStream(Path.Combine(folder, "events.csv"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        Check(File.ReadAllLines(Path.Combine(folder, EyeTrackingValidationProtocol.FileName)).Length == 1001, "CSV fully closed/flushed");
    }
    private static void WriterNoOverwrite()
    {
        string folder = WriterFolder("writer-existing"); string path = Path.Combine(folder, EyeTrackingValidationProtocol.FileName);
        const string sentinel = "original-session-bytes\n"; File.WriteAllText(path, sentinel); bool threw = false;
        try { using (new EyeTrackingValidationWriter(folder, 7, 39)) { } } catch (IOException) { threw = true; }
        Check(threw && File.ReadAllText(path) == sentinel, "existing data protected");
        Check(!File.Exists(Path.Combine(folder, "events.csv")), "no second file on first-file collision");
    }
    private static void WriterCompletion()
    {
        foreach (bool completed in new[] { true, false })
        {
            string folder = WriterFolder(completed ? "writer-complete" : "writer-cancelled");
            using (var writer = new EyeTrackingValidationWriter(folder, 7, 39))
            {
                for (int t = 0; t < 39; t++)
                    for (int i = 0; i < 121; i++)
                        Check(writer.Enqueue(Sample(100 + t * 10 + i * .02, 2, t, t % 13, t / 13), 1, 1000), "full session queue");
                Check(writer.Stop(completed ? "Completed" : "Cancelled", completed), "normal writer termination");
                Check(writer.Report.Completed == completed && writer.Report.QualitySufficient == completed && writer.Report.ObservedTrials == 39,
                    "completed versus cancelled report");
                Check(writer.WrittenSampleCount == 4719 && writer.DroppedCount == 0, "39 full trials retained");
            }
        }
    }
    private static void WriterCleanupFault(bool failDataFlush, bool failEventsDispose)
    {
        string folder = WriterFolder("writer-fault-" + failDataFlush + "-" + failEventsDispose);
        using (var writer = new EyeTrackingValidationWriter(folder, 7, 39))
        {
            // No sample/event has been queued. The worker can only wait or take
            // m_Gate to inspect the empty queue; it cannot access the writers.
            // Swap under that same gate before Stop publishes the finish flag.
            object gate = Field("m_Gate").GetValue(writer);
            ThrowingCloseWriter dataFault, eventFault = null;
            lock (gate)
            {
                Check(writer.WrittenSampleCount == 0, "fault installed before any admission");
                var oldData = (StreamWriter)Field("m_Data").GetValue(writer);
                oldData.Dispose();
                dataFault = new ThrowingCloseWriter(Path.Combine(folder, EyeTrackingValidationProtocol.FileName),
                    "data", failDataFlush, true);
                Field("m_Data").SetValue(writer, dataFault);
                if (failEventsDispose)
                {
                    var oldEvents = (StreamWriter)Field("m_Events").GetValue(writer);
                    oldEvents.Dispose();
                    eventFault = new ThrowingCloseWriter(Path.Combine(folder, "events.csv"), "events", false, true);
                    Field("m_Events").SetValue(writer, eventFault);
                }
            }
            Check(!writer.Stop("Completed but injected I/O failure", true), "Stop must fail on file closure fault");
            Check(writer.Report == null || (!writer.Report.Completed && !writer.Report.QualitySufficient), "no successful report after I/O fault");
            Check(writer.Error != null && writer.Error.Contains("Synthetic data dispose"), "data close error preserved");
            if (failDataFlush) Check(writer.Error.Contains("Synthetic data flush"), "initiating flush error preserved");
            Check(dataFault.DisposeCalls > 0, "data cleanup attempted");
            if (eventFault != null)
                Check(eventFault.DisposeCalls > 0 && writer.Error.Contains("Synthetic events dispose"), "second failing close still attempted and logged");
            Check(Field("m_Data").GetValue(writer) == null && Field("m_Events").GetValue(writer) == null, "file ownership cleared independently");
            Check(!writer.Enqueue(Sample(100), 1, 1), "admission closed after fault");
            // The original events StreamWriter (first two cases) is checked via
            // actual Windows file sharing, not a replacement dispose flag.
            using (new FileStream(Path.Combine(folder, "events.csv"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            using (new FileStream(Path.Combine(folder, EyeTrackingValidationProtocol.FileName), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            var events = ParseCsv(File.ReadAllText(Path.Combine(folder, "events.csv")));
            Check(events.Count == 2 && events[1][4] == "End", "event End record flushed despite data failure");
        }
    }
    private static FieldInfo Field(string name) => typeof(EyeTrackingValidationWriter).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new Exception("Writer fault-injection field unavailable: " + name);
    private sealed class ThrowingCloseWriter : StreamWriter
    {
        private readonly string m_Label;
        private readonly bool m_FailFlush, m_FailDispose;
        public int DisposeCalls { get; private set; }
        public ThrowingCloseWriter(string path, string label, bool failFlush, bool failDispose)
            : base(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read), new System.Text.UTF8Encoding(false))
        { m_Label = label; m_FailFlush = failFlush; m_FailDispose = failDispose; }
        public override void Flush()
        { if (m_FailFlush) throw new IOException("Synthetic " + m_Label + " flush failure"); base.Flush(); }
        protected override void Dispose(bool disposing)
        {
            DisposeCalls++;
            // Release this test's own handle even when injecting a disposal
            // error, so a failing old implementation leaves only its sibling
            // events handle as the independently observable leaked resource.
            try { base.Dispose(disposing); }
            finally { if (disposing && m_FailDispose) throw new IOException("Synthetic " + m_Label + " dispose failure"); }
        }
    }
    private static List<List<string>> ParseCsv(string text)
    {
        var rows = new List<List<string>>(); var row = new List<string>(); var field = new System.Text.StringBuilder(); bool quoted = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '"') { if (quoted && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; } else quoted = !quoted; }
            else if (!quoted && c == ',') { row.Add(field.ToString()); field.Clear(); }
            else if (!quoted && (c == '\r' || c == '\n'))
            { if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++; row.Add(field.ToString()); field.Clear(); rows.Add(row); row = new List<string>(); }
            else field.Append(c);
        }
        if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add(row); }
        Check(!quoted, "CSV quotes balanced"); return rows;
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static Dictionary<string, string> SourceHashes()
    {
        string[] files = {
            "Assets/GameScripts/Runtime/Recording/EyeTrackingValidationMetrics.cs",
            "Assets/GameScripts/Runtime/Recording/EyeTrackingValidationWriter.cs",
            "Assets/GameScripts/Runtime/Recording/EyeTrackingValidationProtocol.cs",
            "Assets/GameScripts/Runtime/Recording/EyeMotionCalibrationProtocol.cs",
            "Assets/GameScripts/Runtime/OVR/Gaze/EyeGeometrySample.cs",
            "Assets/GameScripts/Runtime/OVR/Hand/HandRigidPoseSample.cs",
            "Tools/EyeTrackingValidationSmoke/Program.cs", "Tools/EyeTrackingValidationSmoke/EyeTrackingValidationSmoke.csproj"
        };
        var result = new Dictionary<string, string>();
        foreach (string path in files) result[path] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        return result;
    }
    private static void Near(double actual, double expected, double tolerance = 1e-8)
    { Check(!double.IsNaN(actual) && Math.Abs(actual - expected) <= tolerance, "expected " + expected.ToString("G17", CultureInfo.InvariantCulture) + ", got " + actual.ToString("G17", CultureInfo.InvariantCulture)); }
}
