using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using GameLogic;
using UnityEngine;

internal static class Program
{
    private sealed class Geometry
    {
        public int id { get; set; }
        public string name { get; set; }
        public string prefab { get; set; }
        public float[] position { get; set; }
        public float[] rotation { get; set; }
        public float[] minOffset { get; set; }
        public float[] maxOffset { get; set; }
    }
    private sealed class Board { public float[] min { get; set; } public float[] max { get; set; } }
    private sealed class Input { public Geometry[] products { get; set; } public Board[][] shelves { get; set; } }
    private static int checks;
    private static void Check(bool value, string reason) { checks++; if (!value) throw new Exception(reason); }
    private static int Cell(float[] p) => (p[0] < -.7f ? 0 : p[0] < 0 ? 1 : p[0] < .7f ? 2 : 3) * 5
        + (p[1] < .3f ? 0 : p[1] < .7f ? 1 : p[1] < 1 ? 2 : p[1] < 1.4f ? 3 : 4);
    private static float[] V(Vector3 p) => new[] { p.x, p.y, p.z };
    private static float Volume(Geometry a, Geometry b, float[] pa, float[] pb)
    {
        float volume = 1;
        for (int axis = 0; axis < 3; axis++)
            volume *= Math.Max(0, Math.Min(pa[axis] + a.maxOffset[axis], pb[axis] + b.maxOffset[axis])
                - Math.Max(pa[axis] + a.minOffset[axis], pb[axis] + b.minOffset[axis]) - 0.0001f);
        return volume;
    }
    private static void Main(string[] args)
    {
        string directory = args.Length > 0 ? args[0] : Directory.GetCurrentDirectory();
        Input input = JsonSerializer.Deserialize<Input>(File.ReadAllText(Path.Combine(directory, "geometry-input.json")));
        Geometry[] items = input.products;
        Dictionary<int, cfg.ObjBase> configs = items.ToDictionary(p => p.id, p => new cfg.ObjBase(p.name, p.prefab, p.position, p.rotation));
        Check(items.Length == 206, "Test must use the real 206-product baseline");
        Check(FixedProductLayoutCatalog.TryBuildOriginal(configs, out var original, out string error), error);
        Check(original.LayoutId == "ORIGINAL" && original.Placements.Count == 206, "Original metadata");
        foreach (Geometry item in items)
            Check(V(original.Placements[item.id].Position).SequenceEqual(item.position), "Original positions changed");
        var snapshots = new Dictionary<string, FixedProductLayoutCatalog.Snapshot>();
        var hashes = new HashSet<string>();
        var timer = Stopwatch.StartNew();
        foreach (string difficulty in new[] { "S", "M", "H" })
        {
            for (int number = 1; number <= 3; number++)
            {
                Check(FixedProductLayoutCatalog.TryBuild(difficulty, number, configs, out var snapshot, out error), error);
                snapshots.Add(snapshot.LayoutId, snapshot);
                Check(hashes.Add(snapshot.LayoutHash), "Two layout IDs produce identical layouts");
                Check(snapshot.Placements.Keys.OrderBy(id => id).SequenceEqual(configs.Keys.OrderBy(id => id)), "Product identity changed");
                Check(snapshot.BaselineSignature == original.BaselineSignature, "Baseline signature changed");
                var mapping = new Dictionary<int, int>();
                int internallyMoved = 0;
                foreach (Geometry item in items)
                {
                    var placement = snapshot.Placements[item.id];
                    int source = Cell(item.position);
                    int target = Cell(V(placement.Position));
                    Check(placement.SourceCell == source && placement.TargetCell == target, "Cell metadata does not match actual position");
                    if (mapping.TryGetValue(source, out int existing)) Check(existing == target, "A source cell was split across racks");
                    else mapping.Add(source, target);
                    Check(source % 5 == target % 5, "Unreviewed shelf height change");
                    Check(placement.Position.y == item.position[1], "Per-product pivot/support height changed");
                    Check(V(placement.Rotation).SequenceEqual(item.rotation), "Authored rotation changed");
                    Board sourceBoard = input.shelves[source / 5][source % 5], targetBoard = input.shelves[target / 5][target % 5];
                    float shiftX = (targetBoard.min[0] + targetBoard.max[0] - sourceBoard.min[0] - sourceBoard.max[0]) / 2;
                    float shiftZ = (targetBoard.min[2] + targetBoard.max[2] - sourceBoard.min[2] - sourceBoard.max[2]) / 2;
                    if (Math.Abs(placement.Position.x - item.position[0] - shiftX) > .001f
                        || Math.Abs(placement.Position.z - item.position[2] - shiftZ) > .001f) internallyMoved++;
                    var cellItems = items.Where(x => Cell(x.position) == source).ToArray();
                    foreach (int axis in new[] { 0, 2 })
                    {
                        float p = axis == 0 ? placement.Position.x - shiftX : placement.Position.z - shiftZ;
                        float min = cellItems.Min(x => x.position[axis] + x.minOffset[axis]);
                        float max = cellItems.Max(x => x.position[axis] + x.maxOffset[axis]);
                        Check(p + item.minOffset[axis] >= min - .00011f && p + item.maxOffset[axis] <= max + .00011f,
                            "Collider extends beyond the reviewed source cell envelope: " + item.id);
                        float originalLowOverhang = Math.Max(0, sourceBoard.min[axis] - item.position[axis] - item.minOffset[axis]);
                        float originalHighOverhang = Math.Max(0, item.position[axis] + item.maxOffset[axis] - sourceBoard.max[axis]);
                        float movedPosition = axis == 0 ? placement.Position.x : placement.Position.z;
                        Check(Math.Max(0, targetBoard.min[axis] - movedPosition - item.minOffset[axis]) <= originalLowOverhang + .00011f
                            && Math.Max(0, movedPosition + item.maxOffset[axis] - targetBoard.max[axis]) <= originalHighOverhang + .00011f,
                            "Product gained unsupported overhang at a shelf edge: " + item.id);
                    }
                }
                Check(mapping.Count == 20 && mapping.Values.Distinct().Count() == 20, "Cell permutation is not bijective");
                Check(internallyMoved > 0, "Condition did not rearrange any internal positions");
                if (difficulty == "S") Check(mapping.All(p => p.Key == p.Value), "S changes source cells");
                else Check(mapping.Any(p => p.Key != p.Value), "M/H did not change cells");
                for (int a = 0; a < items.Length; a++)
                {
                    for (int b = a + 1; b < items.Length; b++)
                    {
                        Geometry left = items[a], right = items[b];
                        float[] lp = V(snapshot.Placements[left.id].Position), rp = V(snapshot.Placements[right.id].Position);
                        // Whole-cell float translations can shift AABB arithmetic
                        // by a few ULPs even when relative geometry is unchanged.
                        Check(Volume(left, right, lp, rp) <= Volume(left, right, left.position, right.position) + 0.00000001f,
                            "New collider overlap between " + left.id + " and " + right.id + ": "
                            + Volume(left, right, left.position, right.position) + " -> " + Volume(left, right, lp, rp));
                        if (Cell(left.position) != Cell(right.position)
                            || Math.Abs(left.position[0] - right.position[0]) > .01f
                            || Math.Abs(left.position[2] - right.position[2]) > .01f) continue;
                        for (int axis = 0; axis < 3; axis++)
                            Check(Math.Abs((lp[axis] - rp[axis]) - (left.position[axis] - right.position[axis])) < .000001f,
                                "Stack relative offset/order changed");
                    }
                }
                var reversed = configs.Reverse().ToDictionary(p => p.Key, p => p.Value);
                CultureInfo previousCulture = CultureInfo.CurrentCulture;
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
                Check(FixedProductLayoutCatalog.TryBuild(difficulty, number, reversed, out var repeated, out error), error);
                CultureInfo.CurrentCulture = previousCulture;
                Check(repeated.LayoutHash == snapshot.LayoutHash, "Order/culture-dependent layout");
                Console.WriteLine(snapshot.LayoutId + ": " + snapshot.LayoutHash + ", internally moved=" + internallyMoved);
            }
        }
        timer.Stop();
        Check(!FixedProductLayoutCatalog.TryBuild("X", 1, configs, out _, out _), "Invalid difficulty accepted");
        Check(!FixedProductLayoutCatalog.TryBuild("S", 4, configs, out _, out _), "Invalid number accepted");
        var changed = configs.ToDictionary(p => p.Key, p => p.Value);
        Geometry first = items[0]; float[] altered = (float[])first.position.Clone(); altered[1] += .0001f;
        changed[first.id] = new cfg.ObjBase(first.name, first.prefab, altered, first.rotation);
        Check(!FixedProductLayoutCatalog.TryBuild("S", 1, changed, out _, out _), "Changed support height accepted");
        changed = configs.ToDictionary(p => p.Key, p => p.Value); changed.Remove(first.id);
        Check(!FixedProductLayoutCatalog.TryBuild("S", 1, changed, out _, out _), "Missing product accepted");
        string goldenPath = Path.Combine(directory, "expected-hashes.json");
        var actualHashes = snapshots.ToDictionary(p => p.Key, p => p.Value.LayoutHash);
        if (args.Contains("--write-golden")) File.WriteAllText(goldenPath, JsonSerializer.Serialize(actualHashes, new JsonSerializerOptions { WriteIndented = true }) + "\n");
        var goldenHashes = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(goldenPath));
        Check(actualHashes.Count == goldenHashes.Count && actualHashes.All(p => goldenHashes[p.Key] == p.Value), "Version 1 layout changed; intentionally version the catalog before changing fixed conditions");
        Directory.CreateDirectory(Path.Combine(directory, "output"));
        File.WriteAllText(Path.Combine(directory, "output", "placements.json"), JsonSerializer.Serialize(snapshots,
            new JsonSerializerOptions { WriteIndented = true, IncludeFields = true }));
        Console.WriteLine("PASS: " + checks + " assertions; real 206-product geometry; 9 distinct fixed conditions; " + timer.ElapsedMilliseconds + " ms including exhaustive pairwise verification.");
    }
}
