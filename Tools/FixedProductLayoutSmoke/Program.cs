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
        public float[] authoredPosition { get; set; }
        public float[] authoredRotation { get; set; }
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
        Dictionary<int, cfg.ObjBase> configs = items.ToDictionary(p => p.id, p => new cfg.ObjBase(p.name, p.prefab, p.authoredPosition, p.authoredRotation));
        Check(items.Length == 206, "Test must use the real 206-product baseline");
        Check(FixedProductLayoutCatalog.TryBuildOriginal(configs, out var original, out string error), error);
        Check(original.LayoutId == "ORIGINAL" && original.Placements.Count == 206 && original.LayoutVersion == 3, "Original safety baseline metadata");
        foreach (Geometry item in items)
        {
            Check(V(original.Placements[item.id].Position).SequenceEqual(item.position), "Reviewed original positions changed");
            Check(V(original.Placements[item.id].Rotation).SequenceEqual(item.rotation), "Reviewed original rotations changed");
            if (item.id != 132)
                Check(item.position.SequenceEqual(item.authoredPosition) && item.rotation.SequenceEqual(item.authoredRotation),
                    "Safety repair changed an unrelated product");
        }
        ValidateYellowSupport(original, input);
        Geometry yellowBack = items.Single(item => item.id == 132);
        Check(original.Placements[132].Position.x == yellowBack.authoredPosition[0]
            && original.Placements[132].Position.z == yellowBack.authoredPosition[2], "Safety repair changed the authored back-row slot");
        var unrelated = new Dictionary<int, cfg.ObjBase> { { 132, configs[132] } };
        Check(FixedProductLayoutCatalog.TryBuildOriginal(unrelated, out var unrelatedOriginal, out error), error);
        Check(unrelatedOriginal.LayoutVersion == 1
            && V(unrelatedOriginal.Placements[132].Position).SequenceEqual(yellowBack.authoredPosition)
            && V(unrelatedOriginal.Placements[132].Rotation).SequenceEqual(yellowBack.authoredRotation),
            "Safety repair leaked into an unreviewed inventory/scene");
        Check(FixedProductLayoutCatalog.TryBuildOriginal(configs, out var otherSceneOriginal, out error, false), error);
        Check(otherSceneOriginal.LayoutVersion == 1
            && V(otherSceneOriginal.Placements[132].Position).SequenceEqual(yellowBack.authoredPosition)
            && V(otherSceneOriginal.Placements[132].Rotation).SequenceEqual(yellowBack.authoredRotation),
            "Safety repair leaked into another scene using the same inventory");
        var snapshots = new Dictionary<string, FixedProductLayoutCatalog.Snapshot>();
        var hashes = new HashSet<string>();
        var timer = Stopwatch.StartNew();
        foreach (string material in new[] { "A", "B", "C" })
        {
            for (int number = 1; number <= FixedProductLayoutCatalog.ResearchRoundsPerMaterial; number++)
            {
                Check(FixedProductLayoutCatalog.TryBuildResearch(material, number, configs, out var snapshot, out error), error);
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
                Check(mapping.Any(p => p.Key != p.Value), "Layout did not change cells");
                ValidateResearchGroups(snapshot, items);
                ValidateYellowSupport(snapshot, input);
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
                Check(FixedProductLayoutCatalog.TryBuildResearch(material, number, reversed, out var repeated, out error), error);
                CultureInfo.CurrentCulture = previousCulture;
                Check(repeated.LayoutHash == snapshot.LayoutHash, "Order/culture-dependent layout");
                Console.WriteLine(snapshot.LayoutId + ": " + snapshot.LayoutHash + ", internally moved=" + internallyMoved);
            }
        }
        timer.Stop();
        Check(!FixedProductLayoutCatalog.TryBuildResearch("X", 1, configs, out _, out _), "Invalid material accepted");
        Check(!FixedProductLayoutCatalog.TryBuildResearch("A", 0, configs, out _, out _), "Invalid round accepted");
        var changed = configs.ToDictionary(p => p.Key, p => p.Value);
        Geometry first = items[0]; float[] altered = (float[])first.position.Clone(); altered[1] += .0001f;
        changed[first.id] = new cfg.ObjBase(first.name, first.prefab, altered, first.rotation);
        Check(!FixedProductLayoutCatalog.TryBuildResearch("A", 1, changed, out _, out _), "Changed support height accepted");
        changed = configs.ToDictionary(p => p.Key, p => p.Value); changed.Remove(first.id);
        Check(!FixedProductLayoutCatalog.TryBuildResearch("A", 1, changed, out _, out _), "Missing product accepted");
        ValidateResearchCatalog(snapshots, configs, items, directory, args);
        Directory.CreateDirectory(Path.Combine(directory, "output"));
        File.WriteAllText(Path.Combine(directory, "output", "placements.json"), JsonSerializer.Serialize(snapshots,
            new JsonSerializerOptions { WriteIndented = true, IncludeFields = true }));
        Console.WriteLine("PASS: " + checks + " assertions; real 206-product geometry; 6 version-3 research layouts and safe original restoration; " + timer.ElapsedMilliseconds + " ms including exhaustive pairwise verification.");
    }

    private static void ValidateYellowSupport(FixedProductLayoutCatalog.Snapshot snapshot, Input input)
    {
        foreach (int id in new[] { 131, 132 })
        {
            Geometry item = input.products.Single(p => p.id == id);
            var placement = snapshot.Placements[id];
            float[] position = V(placement.Position);
            int cell = Cell(position);
            Check(cell % 5 == 4, "Yellow bag moved off the top shelf");
            Board support = input.shelves[cell / 5][4];
            float clearance = position[1] + item.minOffset[1] - support.max[1];
            Check(clearance >= .0005f && clearance <= .0015f,
                "Yellow bag must have a sub-1.5mm supported clearance, without penetration or suspension: " + id);
            foreach (int axis in new[] { 0, 2 })
                Check(position[axis] + item.minOffset[axis] >= support.min[axis]
                    && position[axis] + item.maxOffset[axis] <= support.max[axis], "Yellow support footprint overhang: " + id);
        }
        Check(snapshot.Placements[131].Position.y == snapshot.Placements[132].Position.y
            && V(snapshot.Placements[131].Rotation).SequenceEqual(V(snapshot.Placements[132].Rotation)),
            "Yellow front/back copies must share the reviewed upright baseline");
    }

    private static void ValidateResearchGroups(FixedProductLayoutCatalog.Snapshot snapshot, Geometry[] items)
    {
        Check(snapshot.LayoutVersion == 3 && snapshot.Difficulty == "research", "Research catalog metadata");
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
            new[] { 145, 146 }, new[] { 63, 64, 65, 66 }, new[] { 67, 68, 69, 70 }, new[] { 71, 72, 73, 74 } };
        // Independent expectation for shopping catalog v1; task smoke separately
        // checks the production mapping and active-list scoring rules.
        int[][] TargetsForLayout(string id)
        {
            int tea = id == "A1" || id == "C2" ? 4 : id == "A2" || id == "B1" ? 5 : 6;
            return targets.Take(4).Concat(new[] { targets[tea] }).ToArray();
        }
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
        foreach (string retired in new[] { "S", "M", "H" })
            Check(!FixedProductLayoutCatalog.TryBuildResearch(retired, 1, configs, out _, out _), "Retired label accepted as research material");
        Check(!FixedProductLayoutCatalog.TryBuildResearch("A", 3, configs, out _, out _), "Invalid research round accepted");
        Check(!FixedProductLayoutCatalog.TryBuildResearch(null, 1, configs, out _, out _), "Null research label accepted");
        var changed = configs.ToDictionary(x => x.Key, x => x.Value);
        changed.Remove(206);
        Check(!FixedProductLayoutCatalog.TryBuildResearch("A", 1, changed, out _, out _), "Changed inventory accepted in research");
        string goldenPath = Path.Combine(directory, "expected-research-hashes.json");
        var hashes = snapshots.ToDictionary(x => x.Key, x => x.Value.LayoutHash);
        if (args.Contains("--write-research-golden"))
            File.WriteAllText(goldenPath, JsonSerializer.Serialize(hashes, new JsonSerializerOptions { WriteIndented = true }) + "\n");
        var golden = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(goldenPath));
        Check(hashes.Count == 6 && golden.Count == hashes.Count && hashes.All(x => golden[x.Key] == x.Value),
            "Released research layout changed; intentionally version before changing fixed materials");
        var legacyHashes = JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(Path.Combine(directory, "expected-research-v2-hashes.json")));
        foreach (var pair in snapshots)
        {
            var legacy = pair.Value.Placements.ToDictionary(entry => entry.Key, entry => new FixedProductLayoutCatalog.Placement
            {
                Position = entry.Value.Position, Rotation = entry.Value.Rotation
            });
            Geometry back = byId[132];
            legacy[132].Position.y = back.authoredPosition[1];
            legacy[132].Rotation = new Vector3(back.authoredRotation[0], back.authoredRotation[1], back.authoredRotation[2]);
            Check(FixedProductLayoutCatalog.ComputeLayoutHash(legacy) == legacyHashes[pair.Key],
                "Version-3 safety fix changed another product or a yellow-bag X/Z slot: " + pair.Key);
            Check(pair.Value.LayoutHash != legacyHashes[pair.Key], "New baseline reused its legacy layout hash");
        }

        var report = new System.Text.StringBuilder();
        report.AppendLine("# Research materials: geometric review, catalog version 3");
        report.AppendLine();
        report.AppendLine("Generated from the production catalog and real 206-product/20-cell geometry. A/B/C are material identifiers, not validated difficulty levels. Every row below summarizes all acceptable identical copies of one target SKU. Rack and shelf indices are one-based; coordinates are the authored scene's metres.");
        report.AppendLine("Version 3 corrects only instance 132's authored tilt/height to match upright instance 131. Original restoration and all six layouts use the same supported baseline (about 0.94 mm collider-to-board clearance). All other product poses and all X/Z slots are unchanged from version 2; historical recordings retain their stored poses.");
        report.AppendLine();
        report.AppendLine("| Layout | SKU (instance IDs) | Rack | Shelf | Copies | Mean X | Mean Y | Mean Z | X span | Z span |");
        report.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |");
        foreach (var pair in snapshots)
        foreach (int[] group in TargetsForLayout(pair.Key))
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
            var occurrences = new[] { 1, 2 }.SelectMany(round => TargetsForLayout(material + round).Select(group => new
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
        report.AppendLine("Shopping catalog v1: first four targets stay fixed; fifth target is Chenpi white tea in A1/C2, Qinggan Pu'er in A2/B1, black oolong in B2/C1. Each round requires five items, one each. A pair of rounds no longer repeats all five SKU identities. All three tea groups retain their four copies and original shelf height. Layout positions, safety tests and six pose hashes are unchanged. For repeated SKUs, all copies change rack between paired rounds; cross-material positions can recur.");
        report.AppendLine();
        report.AppendLine("Not established by this report: equal perceptual difficulty, path length from the actual participant start, eccentricity from calibrated eyes, visual occlusion/salience, or dynamic headset interaction safety. X/rack differences remain and must be counterbalanced across visual conditions; this report must not be presented as an equivalence test. Record actual start/body position and pretest all six layouts before formal collection. No floor placement, collider disable, physics freezing, scaling, or camera/projection changes are part of the catalog.");
        Directory.CreateDirectory(Path.Combine(directory, "output"));
        File.WriteAllText(Path.Combine(directory, "output", "research-geometry-review.md"), report.ToString());
        if (args.Contains("--write-research-review")) File.WriteAllText(Path.Combine(directory, "research-geometry-review.md"), report.ToString());
    }

}
