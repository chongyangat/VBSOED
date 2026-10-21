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
        foreach (string difficulty in new[] { "S", "M", "H", "A", "B", "C" })
        {
            for (int number = 1; number <= (difficulty[0] < 'D' ? 2 : 3); number++)
            {
                Check(TryBuildCondition(difficulty, number, configs, out var snapshot, out error), error);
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
                else Check(mapping.Any(p => p.Key != p.Value), "Layout did not change cells");
                if (difficulty[0] < 'D') ValidateResearchGroups(snapshot, items);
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
                Check(TryBuildCondition(difficulty, number, reversed, out var repeated, out error), error);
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
        var actualHashes = snapshots.Where(p => p.Key[0] >= 'D').ToDictionary(p => p.Key, p => p.Value.LayoutHash);
        if (args.Contains("--write-golden")) File.WriteAllText(goldenPath, JsonSerializer.Serialize(actualHashes, new JsonSerializerOptions { WriteIndented = true }) + "\n");
        var goldenHashes = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(goldenPath));
        Check(actualHashes.Count == goldenHashes.Count && actualHashes.All(p => goldenHashes[p.Key] == p.Value), "Version 1 layout changed; intentionally version the catalog before changing fixed conditions");
        ValidateResearchCatalog(snapshots, configs, items, directory, args);
        Directory.CreateDirectory(Path.Combine(directory, "output"));
        File.WriteAllText(Path.Combine(directory, "output", "placements.json"), JsonSerializer.Serialize(snapshots,
            new JsonSerializerOptions { WriteIndented = true, IncludeFields = true }));
        Console.WriteLine("PASS: " + checks + " assertions; real 206-product geometry; 9 unchanged legacy conditions + 6 research layouts; " + timer.ElapsedMilliseconds + " ms including exhaustive pairwise verification.");
    }
    private static bool TryBuildCondition(string label, int number, Dictionary<int, cfg.ObjBase> configs,
        out FixedProductLayoutCatalog.Snapshot snapshot, out string error)
    {
        return label[0] < 'D'
            ? FixedProductLayoutCatalog.TryBuildResearch(label, number, configs, out snapshot, out error)
            : FixedProductLayoutCatalog.TryBuild(label, number, configs, out snapshot, out error);
    }

    private static void ValidateResearchGroups(FixedProductLayoutCatalog.Snapshot snapshot, Geometry[] items)
    {
        Check(snapshot.LayoutVersion == 2 && snapshot.Difficulty == "research", "Research catalog metadata");
        var groups = FixedProductLayoutCatalog.GetResearchDisplayGroups();
        Check(groups.Length == 65, "Reviewed merchandising group count changed");
        Check(groups.SelectMany(ids => ids).OrderBy(id => id).SequenceEqual(items.Select(x => x.id).OrderBy(id => id)),
            "Research group coverage or duplicate ID");
        var byId = items.ToDictionary(item => item.id);
        foreach (int[] ids in groups)
        {
            var first = byId[ids[0]];
            Check(ids.Select(id => byId[id].prefab).Distinct().Count() == 1, "Mixed SKU merchandising group");
            Check(items.Where(item => item.prefab == first.prefab).Select(item => item.id).OrderBy(id => id).SequenceEqual(ids.OrderBy(id => id)),
                "SKU copies were split into independent display groups");
            foreach (int id in ids)
            {
                Check(snapshot.Placements[id].StackGroup == ids.Min(), "Unstable display group ID");
                float[] actual = V(snapshot.Placements[id].Position), origin = V(snapshot.Placements[first.id].Position);
                for (int axis = 0; axis < 3; axis++)
                    Check(Math.Abs((actual[axis] - origin[axis]) - (byId[id].position[axis] - first.position[axis])) < .000001f,
                        "Display group shape/stack/front-back order changed: " + id);
            }
        }
        // Mutation by a caller must not alter the catalog's explicit grouping.
        groups[0][0] = -1;
        Check(FixedProductLayoutCatalog.GetResearchDisplayGroups()[0][0] == 1, "Group metadata leaked mutable catalog arrays");
    }

    private static void ValidateResearchCatalog(Dictionary<string, FixedProductLayoutCatalog.Snapshot> snapshots,
        Dictionary<int, cfg.ObjBase> configs, Geometry[] items, string directory, string[] args)
    {
        var targets = new[] { new[] { 25, 26 }, new[] { 97, 98, 99, 100 }, new[] { 131, 132 },
            new[] { 145, 146 }, new[] { 71, 72, 73, 74 } };
        var byId = items.ToDictionary(item => item.id);
        foreach (string material in new[] { "A", "B", "C" })
        {
            var first = snapshots[material + "1"];
            var second = snapshots[material + "2"];
            foreach (var group in targets)
            {
                Check(group.All(id => first.Placements[id].TargetCell / 5 != second.Placements[id].TargetCell / 5),
                    "A repeated target kept its rack: " + material + " / " + group[0]);
                // Compare SKU position sets, not instance hash: relabeling identical cans is not a new layout.
                var firstPositions = group.Select(id => string.Join("|", V(first.Placements[id].Position).Select(x => x.ToString("R", CultureInfo.InvariantCulture)))).OrderBy(x => x);
                var secondPositions = group.Select(id => string.Join("|", V(second.Placements[id].Position).Select(x => x.ToString("R", CultureInfo.InvariantCulture)))).OrderBy(x => x);
                Check(!firstPositions.SequenceEqual(secondPositions), "Target only relabeled identical instances");
            }
        }
        Check(!FixedProductLayoutCatalog.TryBuildResearch("S", 1, configs, out _, out _), "Legacy label accepted as research material");
        Check(!FixedProductLayoutCatalog.TryBuildResearch("A", 3, configs, out _, out _), "Invalid research round accepted");
        Check(!FixedProductLayoutCatalog.TryBuildResearch(null, 1, configs, out _, out _), "Null research label accepted");
        var changed = configs.ToDictionary(x => x.Key, x => x.Value);
        changed.Remove(206);
        Check(!FixedProductLayoutCatalog.TryBuildResearch("A", 1, changed, out _, out _), "Changed inventory accepted in research");
        string goldenPath = Path.Combine(directory, "expected-research-hashes.json");
        var hashes = snapshots.Where(x => x.Key[0] < 'D').ToDictionary(x => x.Key, x => x.Value.LayoutHash);
        if (args.Contains("--write-research-golden"))
            File.WriteAllText(goldenPath, JsonSerializer.Serialize(hashes, new JsonSerializerOptions { WriteIndented = true }) + "\n");
        var golden = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(goldenPath));
        Check(hashes.Count == 6 && golden.Count == hashes.Count && hashes.All(x => golden[x.Key] == x.Value),
            "Released research layout changed; intentionally version before changing fixed materials");

        var report = new System.Text.StringBuilder();
        report.AppendLine("# Research materials: geometric review, catalog version 2");
        report.AppendLine();
        report.AppendLine("Generated from the production catalog and real 206-product/20-cell geometry. A/B/C are material identifiers, not validated difficulty levels. Every row below summarizes all acceptable identical copies of one target SKU. Rack and shelf indices are one-based; coordinates are the authored scene's metres.");
        report.AppendLine();
        report.AppendLine("| Layout | SKU (instance IDs) | Rack | Shelf | Copies | Mean X | Mean Y | Mean Z | X span | Z span |");
        report.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |");
        foreach (var pair in snapshots.Where(x => x.Key[0] < 'D'))
        foreach (int[] group in targets)
        {
            var values = group.Select(id => pair.Value.Placements[id]).ToArray();
            string sku = Path.GetFileNameWithoutExtension(byId[group[0]].prefab);
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "| {0} | {1} ({2}) | {3} | {4} | {5} | {6:F4} | {7:F4} | {8:F4} | {9:F4} | {10:F4} |",
                pair.Key, sku, string.Join(",", group), values[0].TargetCell / 5 + 1, values[0].TargetCell % 5 + 1,
                group.Length, values.Average(x => x.Position.x), values.Average(x => x.Position.y), values.Average(x => x.Position.z),
                values.Max(x => x.Position.x) - values.Min(x => x.Position.x), values.Max(x => x.Position.z) - values.Min(x => x.Position.z)));
        }
        report.AppendLine();
        report.AppendLine("## Pair-level material summaries");
        report.AppendLine();
        report.AppendLine("Each target occurrence contributes equally (10 occurrences per material), regardless of its number of copies. Absolute X is measured relative to scene X=0; it is not walking distance or an eye eccentricity measure.");
        report.AppendLine();
        report.AppendLine("| Material | Target occurrences on racks 1 / 2 / 3 / 4 | Mean target X | Mean absolute target X | Mean target Y | Mean target Z |");
        report.AppendLine("| --- | --- | --- | --- | --- | --- |");
        foreach (string material in new[] { "A", "B", "C" })
        {
            var occurrences = new[] { 1, 2 }.SelectMany(round => targets.Select(group => new
            {
                Rack = snapshots[material + round].Placements[group[0]].TargetCell / 5,
                X = group.Average(id => (double)snapshots[material + round].Placements[id].Position.x),
                Y = group.Average(id => (double)snapshots[material + round].Placements[id].Position.y),
                Z = group.Average(id => (double)snapshots[material + round].Placements[id].Position.z)
            })).ToArray();
            report.AppendLine(string.Format(CultureInfo.InvariantCulture, "| {0} | {1} | {2:F4} | {3:F4} | {4:F4} | {5:F4} |",
                material, string.Join(" / ", Enumerable.Range(0, 4).Select(rack => occurrences.Count(x => x.Rack == rack))),
                occurrences.Average(x => x.X), occurrences.Average(x => Math.Abs(x.X)), occurrences.Average(x => x.Y), occurrences.Average(x => x.Z)));
        }
        report.AppendLine();
        report.AppendLine("Matched by construction: target identities/counts, original per-item Y/rotation, SKU display shape, same-height cell movement, identical internal-swap budget and safety tests. Every target changes rack between rounds 1 and 2. Four racks cannot provide six unique racks per target, so some cross-material positions can recur.");
        report.AppendLine();
        report.AppendLine("Not established by this report: equal perceptual difficulty, path length from the actual participant start, eccentricity from calibrated eyes, visual occlusion/salience, or dynamic headset interaction safety. X/rack differences remain and must be counterbalanced across visual conditions; this report must not be presented as an equivalence test. Record actual start/body position and pretest all six layouts before formal collection. No floor placement, collider disable, physics freezing, scaling, or camera/projection changes are part of the catalog.");
        Directory.CreateDirectory(Path.Combine(directory, "output"));
        File.WriteAllText(Path.Combine(directory, "output", "research-geometry-review.md"), report.ToString());
        if (args.Contains("--write-research-review")) File.WriteAllText(Path.Combine(directory, "research-geometry-review.md"), report.ToString());
    }

}
