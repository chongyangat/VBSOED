using System;
using System.Collections.Generic;
using System.IO;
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
            foreach (string json in new[] {
                "{\"Version\":1,\"Version\":1,\"Left\":{},\"Right\":{}}",
                "{\"Version\":1,\"Left\":{},\"Right\":{}} {}",
                "{\"Version\":1,\"Left\":{},\"Right\":{},\"extra\":[[[[[[[[[0]]]]]]]]]}",
                "{\"Version\":1.0,\"Left\":{},\"Right\":{}}",
                "{\"Version\":1,\"Left\":null,\"Right\":{}}",
                "{\"Version\":1,\"Left\":{},\"Right\":[]}"})
            { Assert(!VisionSimulationProtocol.TryParse(json,out var p,out var reason)); Assert(p==null); Assert(!string.IsNullOrWhiteSpace(reason)); }
        });
        Check("unknown preset throws", () =>
        {
            try { VisionSimulationProtocol.CreatePreset((VisionSimulationPreset)255); throw new Exception("No exception"); }
            catch (ArgumentOutOfRangeException) { }
        });
        Check("budget baseline ignores invalid or ineligible observations", () =>
        {
            var b = new VisionSimulationBudgetGuard(); b.Begin(VisionSimulationQuality.Economy);
            b.Observe(2,144,3,false); b.Observe(double.NaN,72,3,true); b.Observe(0,72,3,true);
            b.Observe(double.PositiveInfinity,72,3,true); b.Observe(-1,72,3,true); b.Observe(1,0,3,true);
            Assert(b.Baselining && b.BaselineFps == 0);
            b.Observe(.5,36,3,true); Assert(b.Baselining);
            b.Observe(.5,36,5,true); Assert(!b.Baselining && !b.Suspended);
            Assert(b.BaselineFps == 72 && b.BaselineGpuMs == 4);
        });
        Check("budget refuses insufficient FPS or GPU headroom", () =>
        {
            var slow = new VisionSimulationBudgetGuard(); slow.Begin(VisionSimulationQuality.Balanced);
            slow.Observe(1,69,3,true); Assert(slow.Suspended && !slow.Baselining);
            var gpu = new VisionSimulationBudgetGuard(); gpu.Begin(VisionSimulationQuality.Economy);
            gpu.Observe(1,72,13.3,true); Assert(gpu.Suspended);
        });
        Check("budget accepts missing GPU values without reporting zero as a measured baseline", () =>
        {
            var b = new VisionSimulationBudgetGuard(); b.Begin(VisionSimulationQuality.Economy);
            b.Observe(.5,36,double.NaN,true); b.Observe(.5,36,0,true);
            Assert(!b.Baselining && !b.Suspended && b.BaselineGpuMs == 0);
        });
        Check("warmup permits moderate pressure before sustained pressure is evaluated", () =>
        {
            var b = Baseline(VisionSimulationQuality.Economy);
            b.Observe(.5,33,14,true); Assert(!b.Suspended);
            b.Observe(.5,33,14,true); Assert(!b.Suspended);
            b.Observe(.5,33,14,true); Assert(b.Suspended);
        });
        Check("severe FPS pressure bypasses warmup and both quality tiers in the first eligible window", () =>
        {
            foreach (VisionSimulationQuality quality in Enum.GetValues(typeof(VisionSimulationQuality)))
            {
                var b = Baseline(quality);
                b.Observe(.5,29,3,true);
                Assert(b.Suspended && b.EffectiveQuality == quality);
                Assert(b.Reason.Contains("立即暂停"));
                b.Observe(.5,36,3,true); Assert(b.Suspended);
            }
        });
        Check("severe GPU pressure bypasses warmup even when FPS still reads 72", () =>
        {
            foreach (VisionSimulationQuality quality in Enum.GetValues(typeof(VisionSimulationQuality)))
            {
                var b = Baseline(quality);
                b.Observe(.5,36,16,true);
                Assert(b.Suspended && b.EffectiveQuality == quality);
            }
        });
        Check("severe thresholds are below 60 FPS and inclusive 16 ms; ineligible evidence never suspends", () =>
        {
            var boundary = Baseline(VisionSimulationQuality.Balanced);
            boundary.Observe(.5,30,15.999,true); Assert(!boundary.Suspended);
            var below = Baseline(VisionSimulationQuality.Balanced);
            below.Observe(.500001,30,double.NaN,true); Assert(below.Suspended);
            var ineligible = Baseline(VisionSimulationQuality.Balanced);
            ineligible.Observe(.5,1,100,false); Assert(!ineligible.Suspended);
            ineligible.Observe(.5,36,16,true); Assert(ineligible.Suspended);
        });
        Check("severe pressure also bypasses warmup after a Balanced to Economy downgrade", () =>
        {
            var b = Baseline(VisionSimulationQuality.Balanced);
            b.Observe(.5,36,3,true);
            b.Observe(.5,33,6,true); b.Observe(.5,33,6,true);
            Assert(!b.Suspended && b.EffectiveQuality == VisionSimulationQuality.Economy);
            b.Observe(.5,36,16,true); Assert(b.Suspended);
        });
        Check("balanced sustained pressure downgrades only effect then economy suspends", () =>
        {
            var b = Baseline(VisionSimulationQuality.Balanced);
            b.Observe(.5,36,3,true);
            b.Observe(.5,33,6,true); b.Observe(.5,33,6,true);
            Assert(!b.Suspended && b.EffectiveQuality == VisionSimulationQuality.Economy);
            b.Observe(.5,33,6,true); Assert(!b.Suspended);
            b.Observe(.5,33,6,true); b.Observe(.5,33,6,true); Assert(b.Suspended);
        });
        Check("good window resets pressure duration and ineligible windows never accumulate", () =>
        {
            var b = Baseline(VisionSimulationQuality.Economy); b.Observe(.5,36,3,true);
            b.Observe(.5,30,6,true); b.Observe(100,100,20,false); Assert(!b.Suspended);
            b.Observe(.5,36,3,true); b.Observe(.5,30,6,true); Assert(!b.Suspended);
        });
        Check("GPU regression triggers protection even with refresh-rate-limited FPS", () =>
        {
            var b = Baseline(VisionSimulationQuality.Economy); b.Observe(.5,36,3,true);
            b.Observe(.5,36,5.01,true); b.Observe(.5,36,5.01,true); Assert(b.Suspended);
        });
        Check("Stop is sticky and new Begin resets all evidence", () =>
        {
            var b = Baseline(VisionSimulationQuality.Balanced); b.Stop("test disconnect");
            b.Observe(5,360,3,true); Assert(b.Suspended && b.Reason == "test disconnect");
            b.Begin(VisionSimulationQuality.Economy);
            Assert(!b.Suspended && b.Baselining && b.BaselineFps == 0 && b.BaselineGpuMs == 0);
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
    private static VisionSimulationBudgetGuard Baseline(VisionSimulationQuality quality)
    { var b = new VisionSimulationBudgetGuard(); b.Begin(quality); b.Observe(1,72,3,true); Assert(!b.Baselining && !b.Suspended); return b; }
    private static void Valid(VisionSimulationProfile p) { Assert(VisionSimulationProtocol.TryValidate(p, out var reason), reason); }
    private static void Invalid(VisionSimulationProfile p) { Assert(!VisionSimulationProtocol.TryValidate(p, out var reason)); Assert(!string.IsNullOrWhiteSpace(reason)); }
    private static void Assert(bool truth, string message = "Assertion failed") { if (!truth) throw new Exception(message); }
    private static void Check(string name, Action body)
    { try { body(); Checks.Add(new { name, passed = true }); } catch (Exception e) { failures++; Checks.Add(new { name, passed = false, error = e.ToString() }); } }
}
