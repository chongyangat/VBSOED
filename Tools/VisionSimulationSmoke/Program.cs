using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using GameMain;

internal static class Program
{
    private static readonly List<object> Checks = new List<object>();
    private static int failures;
    private static void Main()
    {
        Check("default profile is disabled and has no effect", () =>
        {
            var p = new VisionSimulationProfile();
            Assert(!p.Enabled && !p.HasEffect); Valid(p);
            Assert(VisionSimulationProtocol.Version == 2 && p.Version == 2);
            Assert(p.PerformancePolicy == "ManualContinuous");
        });
        foreach (VisionSimulationPreset preset in Enum.GetValues(typeof(VisionSimulationPreset)))
        {
            Check("preset valid and independent eyes: " + preset, () =>
            {
                var p = VisionSimulationProtocol.CreatePreset(preset); Valid(p);
                Assert(p.HasEffect == (preset != VisionSimulationPreset.Normal));
                Assert(!ReferenceEquals(p.Left, p.Right));
                float r = p.Right.RadiusDegrees; p.Left.RadiusDegrees = r + 1; Assert(p.Right.RadiusDegrees == r);
            });
        }
        Check("disabled eye cannot activate render", () =>
        {
            var p = new VisionSimulationProfile { Enabled = true };
            p.Left.BlurDegrees = 1; p.Left.Enabled = false; Assert(!p.HasEffect);
            p.Right.WarpDegrees = -1; Assert(p.HasEffect);
        });
        Check("null/version/name/quality/gaze age validation", () =>
        {
            Invalid(null);
            var p = new VisionSimulationProfile { Version = -1 }; Invalid(p);
            p.Version = VisionSimulationProtocol.Version; p.Name = " "; Invalid(p);
            p.Name = new string('x', 81); Invalid(p);
            p.Name = new string('x', 80); Valid(p);
            p.Quality = (VisionSimulationQuality)99; Invalid(p); p.Quality = VisionSimulationQuality.Economy;
            foreach (float v in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, 49.99f, 200.01f })
            { p.MaxGazeAgeMs = v; Invalid(p); }
            p.MaxGazeAgeMs = 50; Valid(p); p.MaxGazeAgeMs = 200; Valid(p);
        });
        Check("missing either eye is rejected", () =>
        {
            var p = new VisionSimulationProfile { Left = null }; Invalid(p);
            p.Left = new VisionSimulationEye(); p.Right = null; Invalid(p);
        });
        Check("unknown region rejected", () =>
        {
            var p = new VisionSimulationProfile(); p.Left.Region = (VisionSimulationRegion)99; Invalid(p);
        });
        var bounds = new (string field, float minimum, float maximum)[]
        {
            ("RadiusDegrees",2,45), ("FeatherDegrees",.5f,20), ("CenterYawDegrees",-30,30),
            ("CenterPitchDegrees",-30,30), ("BlurDegrees",0,3), ("LowFrequencyLoss",0,1),
            ("MidFrequencyLoss",0,1), ("HighFrequencyLoss",0,1), ("FillStrength",0,1), ("WarpDegrees",-3,3)
        };
        foreach (var b in bounds)
        {
            Check("finite and inclusive bounds for both eyes: " + b.field, () =>
            {
                foreach (bool left in new[] { true, false })
                {
                    var p = new VisionSimulationProfile(); var eye = left ? p.Left : p.Right;
                    eye.Region = VisionSimulationRegion.Central;
                    FieldInfo field = typeof(VisionSimulationEye).GetField(b.field);
                    foreach (float v in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, b.minimum - .01f, b.maximum + .01f })
                    { field.SetValue(eye, v); Invalid(p); }
                    field.SetValue(eye, b.minimum); Valid(p); field.SetValue(eye, b.maximum); Valid(p);
                }
            });
        }
        Check("full field filling rejected but local filling accepted", () =>
        {
            var p = new VisionSimulationProfile(); p.Left.FillStrength = .1f; Invalid(p);
            p.Left.Region = VisionSimulationRegion.Central; Valid(p);
            p.Left.Region = VisionSimulationRegion.Peripheral; Valid(p);
        });
        Check("deep clone and profile hash", () =>
        {
            var p = VisionSimulationProtocol.CreatePreset(VisionSimulationPreset.DiffuseBlur);
            var q = VisionSimulationProtocol.Clone(p); Assert(!ReferenceEquals(p, q)); Assert(!ReferenceEquals(p.Left, q.Left));
            Assert(VisionSimulationProtocol.Hash(p) == VisionSimulationProtocol.Hash(q));
            q.Left.BlurDegrees = 1.2f; Assert(p.Left.BlurDegrees == .7f);
            Assert(VisionSimulationProtocol.Hash(p) != VisionSimulationProtocol.Hash(q));
            Assert(VisionSimulationProtocol.Hash(q).Length == 64);
            Assert(q.PerformancePolicy == p.PerformancePolicy);
            q.PerformancePolicy = "AutomaticBudget";
            Assert(VisionSimulationProtocol.Hash(p) != VisionSimulationProtocol.Hash(q)); Invalid(q);
        });
        Check("performance policy is explicit and part of the auditable hash", () =>
        {
            var p = VisionSimulationProtocol.CreatePreset(VisionSimulationPreset.CentralLoss);
            var q = VisionSimulationProtocol.Clone(p);
            string hash = VisionSimulationProtocol.Hash(p);
            foreach (string policy in new[] { null, "", "manualcontinuous", "AutomaticBudget" })
            { q.PerformancePolicy = policy; Invalid(q); Assert(VisionSimulationProtocol.Hash(q) != hash); }
            q.PerformancePolicy = "ManualContinuous"; Valid(q); Assert(VisionSimulationProtocol.Hash(q) == hash);
            string json = UnityEngine.JsonUtility.ToJson(p);
            Assert(json.Contains("\"PerformancePolicy\":\"ManualContinuous\""));
            foreach (string old in new[] {
                json.Replace("\"Version\":2", "\"Version\":1"),
                json.Replace("\"PerformancePolicy\":\"ManualContinuous\",", ""),
                json.Replace("\"ManualContinuous\"", "null"),
                json.Replace("\"ManualContinuous\"", "17"),
                json.Replace("\"ManualContinuous\"", "\"AutomaticBudget\"") })
            { Assert(old != json); Assert(!VisionSimulationProtocol.TryParse(old, out var rejected, out var reason)); Assert(rejected == null && !string.IsNullOrWhiteSpace(reason)); }
        });
        Check("control and status retain their existing Mirror field order and types", () =>
        {
            Assert(WireFields(typeof(VisionSimulationControl)) == "Int32:Version,UInt32:Session,UInt32:Revision,VisionSimulationCommand:Command,String:ProfileJson");
            Assert(WireFields(typeof(VisionSimulationStatus)) == "Int32:Version,UInt32:Session,UInt32:Revision,Boolean:Accepted,Boolean:Enabled,Boolean:Rendering,Boolean:Suspended,Boolean:BudgetSuspended,Boolean:LeftRendering,Boolean:RightRendering,VisionSimulationQuality:EffectiveQuality,String:Reason,String:ProfileHash,String:LeftReason,String:RightReason,Single:Fps,Single:CpuFrameMs,Single:GpuFrameMs,Int32:RenderPassCount,Int32:RenderWidth,Int32:RenderHeight,Int32:LastRenderedFrame,Double:QuestUnixMs,Double:SdkTime,UInt32:GazeSequence");
        });
        Check("parse rejects empty, oversized, malformed and invalid version", () =>
        {
            foreach (string json in new[] { null, "", " ", new string('x', VisionSimulationProtocol.MaximumJsonLength + 1), "{", "[]", "null", "{}", "{\"other\":1}", "{\"Version\":99}", "{\"Version\":1}", "{\"Version\":1,\"Left\":{}}", "{\"Version\":1,\"Right\":{}}" })
            { Assert(!VisionSimulationProtocol.TryParse(json, out var p, out var reason)); Assert(p == null); Assert(!string.IsNullOrWhiteSpace(reason)); }
            string good = UnityEngine.JsonUtility.ToJson(VisionSimulationProtocol.CreatePreset(VisionSimulationPreset.CentralLoss));
            Assert(VisionSimulationProtocol.TryParse(good, out var parsed, out var why)); Assert(why == null); Valid(parsed);
        });
        Check("full field warp rejected but local warp accepted", () =>
        {
            var p = new VisionSimulationProfile(); p.Left.WarpDegrees = 1; Invalid(p);
            p.Left.Region = VisionSimulationRegion.Central; Valid(p);
            p.Left.Region = VisionSimulationRegion.Peripheral; Valid(p);
        });
        Check("actual JSON tokens reject duplicate, trailing root, depth and wrong envelope types", () =>
        {
            string good = UnityEngine.JsonUtility.ToJson(VisionSimulationProtocol.CreatePreset(VisionSimulationPreset.CentralLoss));
            Assert(VisionSimulationProtocol.TryParse(good, out _, out _));
            foreach (string json in new[] {
                good.Replace("\"Version\":2", "\"Version\":2,\"Version\":2"),
                good + " {}",
                good.Substring(0, good.Length - 1) + ",\"extra\":[[[[[[[[[0]]]]]]]]]}",
                good.Replace("\"Version\":2", "\"Version\":2.0"),
                "{\"Version\":2,\"PerformancePolicy\":\"ManualContinuous\",\"Left\":null,\"Right\":{}}",
                "{\"Version\":2,\"PerformancePolicy\":\"ManualContinuous\",\"Left\":{},\"Right\":[]}",
                good.Replace("\"PerformancePolicy\":\"ManualContinuous\"", "\"PerformancePolicy\":\"ManualContinuous\",\"PerformancePolicy\":\"ManualContinuous\"")})
            { Assert(!VisionSimulationProtocol.TryParse(json,out var p,out var reason)); Assert(p==null); Assert(!string.IsNullOrWhiteSpace(reason)); }
        });
        Check("unknown preset throws", () =>
        {
            try { VisionSimulationProtocol.CreatePreset((VisionSimulationPreset)255); throw new Exception("No exception"); }
            catch (ArgumentOutOfRangeException) { }
        });
        Check("manual Begin enables immediately at both selected quality tiers", () =>
        {
            foreach (VisionSimulationQuality quality in Enum.GetValues(typeof(VisionSimulationQuality)))
            { var b = new VisionSimulationBudgetGuard(); b.Begin(quality); Assert(!b.Baselining && !b.Suspended && b.EffectiveQuality == quality); }
        });
        Check("warning thresholds are explicit without becoming enable gates", () =>
        {
            Assert(VisionSimulationBudgetGuard.ClassifyWarning(72,3) == VisionSimulationPerformanceWarning.None);
            Assert(VisionSimulationBudgetGuard.ClassifyWarning(70,13.299) == VisionSimulationPerformanceWarning.None);
            Assert(VisionSimulationBudgetGuard.ClassifyWarning(69.99,3) == VisionSimulationPerformanceWarning.High);
            Assert(VisionSimulationBudgetGuard.ClassifyWarning(72,13.3) == VisionSimulationPerformanceWarning.High);
            Assert(VisionSimulationBudgetGuard.ClassifyWarning(60,15.999) == VisionSimulationPerformanceWarning.High);
            Assert(VisionSimulationBudgetGuard.ClassifyWarning(59.99,3) == VisionSimulationPerformanceWarning.Severe);
            Assert(VisionSimulationBudgetGuard.ClassifyWarning(72,16) == VisionSimulationPerformanceWarning.Severe);
            Assert(VisionSimulationBudgetGuard.ClassifyWarning(36,25) == VisionSimulationPerformanceWarning.Severe);
        });
        Check("invalid or ineligible observations do not change monitoring evidence", () =>
        {
            var b = Active(VisionSimulationQuality.Balanced); string reason = b.Reason;
            b.Observe(2,1,100,false); b.Observe(double.NaN,72,3,true); b.Observe(0,72,3,true);
            b.Observe(double.PositiveInfinity,72,3,true); b.Observe(-1,72,3,true); b.Observe(1,0,3,true);
            Assert(!b.Baselining && !b.Suspended && b.EffectiveQuality == VisionSimulationQuality.Balanced && b.Reason == reason);
        });
        Check("missing GPU values do not prevent immediate or continued rendering", () =>
        {
            var b = Active(VisionSimulationQuality.Economy);
            foreach (double gpu in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, 0, -1 })
            { b.Observe(.5,36,gpu,true); Assert(!b.Suspended && !b.Baselining && b.EffectiveQuality == VisionSimulationQuality.Economy); }
        });
        Check("severe startup and sustained FPS/GPU pressure never suspends or changes selected quality", () =>
        {
            foreach (VisionSimulationQuality quality in Enum.GetValues(typeof(VisionSimulationQuality)))
                foreach (var sample in new[] { (frames:18,gpu:25d), (frames:36,gpu:25d), (frames:33,gpu:14d), (frames:1,gpu:100d) })
                {
                    var b = Active(quality); string normal = b.Reason;
                    for (int i = 0; i < 30; i++)
                    { b.Observe(.5,sample.frames,sample.gpu,true); Assert(!b.Suspended && !b.Baselining && b.EffectiveQuality == quality); }
                    Assert(!string.IsNullOrWhiteSpace(b.Reason) && b.Reason != normal);
                    Assert(b.Warning != VisionSimulationPerformanceWarning.None);
                }
        });
        Check("healthy observation clears a performance warning without changing quality", () =>
        {
            var b = Active(VisionSimulationQuality.Balanced);
            b.Observe(.5,36,3,true); string healthy = b.Reason;
            b.Observe(.5,18,25,true); Assert(b.Reason != healthy && !b.Suspended);
            b.Observe(.5,36,3,true); Assert(b.Reason == healthy && !b.Suspended && b.EffectiveQuality == VisionSimulationQuality.Balanced
                && b.Warning == VisionSimulationPerformanceWarning.None);
        });
        Check("Stop is sticky and new Begin resets all evidence", () =>
        {
            var b = Active(VisionSimulationQuality.Balanced); b.Observe(.5,18,25,true); b.Stop("test disconnect");
            b.Observe(5,360,3,true); Assert(b.Suspended && b.Reason == "test disconnect");
            b.Begin(VisionSimulationQuality.Economy);
            Assert(!b.Suspended && !b.Baselining && b.EffectiveQuality == VisionSimulationQuality.Economy);
            b.Observe(.5,18,25,true); Assert(!b.Suspended && b.EffectiveQuality == VisionSimulationQuality.Economy);
        });

        string project = null;
        foreach (var value in Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>())
            if (value.Key == "CaptureProject") project = value.Value;
        string source = Path.GetFullPath(Path.Combine(project,"Assets/GameScripts/Runtime/VisionSimulation/VisionSimulationProtocol.cs"));
        string budget = Path.GetFullPath(Path.Combine(project,"Assets/GameScripts/Runtime/VisionSimulation/VisionSimulationBudgetGuard.cs"));
        var report = new { total = Checks.Count, failed = failures, checks = Checks,
            sourcePath = source, sourceSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source))),
            budgetPath = budget, budgetSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(budget))),
            scope = "Production protocol linked. Mirror NetworkMessage marker and JsonUtility substituted in host; not native Unity serialization, Mirror transport or headset verification." };
        string output = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "results.json"), output);
        Console.WriteLine(output);
        Environment.ExitCode = failures == 0 ? 0 : 1;
    }
    private static VisionSimulationBudgetGuard Active(VisionSimulationQuality quality)
    { var b = new VisionSimulationBudgetGuard(); b.Begin(quality); Assert(!b.Baselining && !b.Suspended); return b; }
    private static string WireFields(Type type) => string.Join(",", type.GetFields(BindingFlags.Instance | BindingFlags.Public)
        .OrderBy(field => field.MetadataToken).Select(field => field.FieldType.Name + ":" + field.Name));
    private static void Valid(VisionSimulationProfile p) { Assert(VisionSimulationProtocol.TryValidate(p, out var reason), reason); }
    private static void Invalid(VisionSimulationProfile p) { Assert(!VisionSimulationProtocol.TryValidate(p, out var reason)); Assert(!string.IsNullOrWhiteSpace(reason)); }
    private static void Assert(bool truth, string message = "Assertion failed") { if (!truth) throw new Exception(message); }
    private static void Check(string name, Action body)
    { try { body(); Checks.Add(new { name, passed = true }); } catch (Exception e) { failures++; Checks.Add(new { name, passed = false, error = e.ToString() }); } }
}
