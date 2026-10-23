using System;
using System.IO;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using GameLogic;

internal static class Program
{
    private static int checks;

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        checks++;
    }

    private static TaskVo Target(string scope) => new TaskVo(1, "test", scope, "", 1);

    private static void Main(string[] args)
    {
        string root = Path.GetFullPath(args.Length == 0 ? "." : args[0]);
        byte[] bytes = File.ReadAllBytes(Path.Combine(root, "Assets/AssetRaw/Configs/bytes/tbsupermakettasks.bytes"));
        var reader = new Luban.ByteBuf(bytes);
        var table = new cfg.TbSupermaketTasks(reader);
        Check(reader.ReaderIndex == bytes.Length, "Production Luban reader consumes the complete file");
        var targets = table.DataList.Where(row => row.GroupId == 10002).OrderBy(row => row.Id).ToArray();
        Check(targets.Length == 5, "Research scene still has five shopping tasks");
        Check(targets.Select(row => row.Id).SequenceEqual(new[] { 5, 6, 7, 8, 9 }), "Task identity is unchanged");
        Check(targets.All(row => row.RequiredCounts == 1), "All five required counts are one");
        var originalTasks = targets.Select(row => new TaskVo(row.Id, "Product " + row.Id,
            string.Join(",", row.ProductIdsList), row.ProImgPath, row.RequiredCounts, 0, row.GroupId)).ToList();
        int[][] expectedIds = { new[] { 25, 26 }, new[] { 97, 98, 99, 100 }, new[] { 131, 132 }, new[] { 145, 146 }, new[] { 63, 64, 65, 66 } };
        for (int i = 0; i < targets.Length; i++)
        {
            Check(targets[i].ProductIdsList.OrderBy(id => id).SequenceEqual(expectedIds[i]), "All matching product copies remain allowed");
            foreach (int productId in expectedIds[i])
                Check(ResearchShoppingRoundRules.GetTargetTaskId(originalTasks, productId) == i + 5, "Each equivalent product instance maps to its research shopping task");
        }
        foreach (int productId in new[] { int.MinValue, -1, 0, 1, 24, 27, 62, 67, 70, 71, 72, 73, 74, 75, 96, 101, 130, 133, 144, 147, int.MaxValue })
            Check(ResearchShoppingRoundRules.GetTargetTaskId(originalTasks, productId) == -1, "Non-target product never maps to a research task");

        CheckTeaTarget(root, targets[4]);

        CheckRoundRules(targets.Select(row => new TaskVo(row.Id, "Product " + row.Id,
            string.Join(",", row.ProductIdsList), row.ProImgPath, row.RequiredCounts, 0, row.GroupId)).ToList());

        CheckLayoutLists(root, originalTasks);

        var others = table.DataList.Where(row => row.GroupId != 10002).Select(row => new
        {
            id = row.Id,
            group = row.GroupId,
            productIds = row.ProductIdsList.ToArray(),
            image = row.ProImgPath,
            required = row.RequiredCounts
        }).ToArray();
        using var expected = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "Tools/ResearchTaskSmoke/expected-other-groups.json")));
        using var actual = JsonDocument.Parse(JsonSerializer.Serialize(others));
        Check(JsonSerializer.Serialize(expected.RootElement) == JsonSerializer.Serialize(actual.RootElement), "All unrelated task rows remain unchanged");

        Check(!Target("101").MatchesTarget(1), "1 never matches 101");
        Check(!Target("10,101,210").MatchesTarget(1), "No substring match anywhere in a list");
        Check(!Target("1").MatchesTarget(101), "101 never matches 1");
        Check(Target("101,1,210").MatchesTarget(1), "A complete middle ID matches");
        Check(Target("1,101").MatchesTarget(1), "First ID matches");
        Check(Target("101,1").MatchesTarget(1), "Last ID matches");
        Check(Target("97,98,99,100").MatchesTarget(100), "All equivalent product instances remain selectable");
        Check(Target(null).MatchesTarget(1) && Target("").MatchesTarget(1), "Empty scope retains unrestricted behavior");
        Check(Target(" 1 , 101 ").MatchesTarget(1), "Whitespace around complete IDs is accepted");
        Check(!Target("foo,2147483648,1x").MatchesTarget(1), "Malformed and overflowing tokens never match");
        Check(!Target(",,").MatchesTarget(0), "Empty tokens do not imply a zero ID");

        var list = new TaskList();
        list.Add(Target("101"));
        list.UpdateTaskProgressByTargetObj(1, 1);
        Check(list.m_TaskList[0].progress == 0, "Wrong product does not advance the real task update path");
        list.UpdateTaskProgressByTargetObj(101, 1);
        Check(list.m_TaskList[0].progress == 1 && list.m_TaskList[0].Status == ETaskStatus.Completed, "Correct product completes one-item task");
        list.UpdateTaskProgressByTargetObj(101, -1);
        Check(list.m_TaskList[0].progress == 0 && list.m_TaskList[0].Status == ETaskStatus.UnCompleted, "Removing the correct product reverses completion as before");

        var scope = Target("25,26,97,98,99,100,131,132,145,146,63,64,65,66");
        for (int i = 0; i < 1000; i++) scope.MatchesTarget(66);
        long before = GC.GetAllocatedBytesForCurrentThread();
        int matches = 0;
        for (int i = 0; i < 10000; i++) if (scope.MatchesTarget(66)) matches++;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(matches == 10000 && allocated == 0, $"Matching has no managed allocation after warmup (observed {allocated} bytes)");
        BasketSmoke.Run(Check, targets.Select(row => new TaskVo(row.Id, "Product " + row.Id,
            string.Join(",", row.ProductIdsList), row.ProImgPath, row.RequiredCounts, 0, row.GroupId)).ToList());
        IconLoadSmoke.Run(Check).GetAwaiter().GetResult();
        Console.WriteLine($"PASS: {checks} checks. Production task rules, configuration, exact ID matching, and Quest-side shopping-basket accounting. No Unity physics, networking or headset execution is simulated.");
    }

    private static void CheckLayoutLists(string root, List<TaskVo> original)
    {
        string[] layouts = { "A1", "A2", "B1", "B2", "C1", "C2", "ORIGINAL" };
        int[] starts = { 63, 67, 67, 71, 71, 63, 63 };
        string[] icons = { "DongFangBaicha", "DongFangPuer", "DongFangPuer", "DongFangBlackOolong", "DongFangBlackOolong", "DongFangBaicha", "DongFangBaicha" };
        var inventory = new cfg.TbProductsList(new Luban.ByteBuf(File.ReadAllBytes(Path.Combine(root, "Assets/AssetRaw/Configs/bytes/tbproductslist.bytes"))));
        Check(ResearchShoppingRoundRules.IsValidForLayout("ORIGINAL", original), "Initial original list with inventory-derived name is recordable without a layout load");
        var current = original;
        for (int i = 0; i < layouts.Length; i++)
        {
            var fresh = ResearchShoppingRoundRules.CreateForLayout(layouts[i], current);
            Check(ResearchShoppingRoundRules.IsValid(fresh) && ResearchShoppingRoundRules.IsValidForLayout(layouts[i], fresh), "Layout-bound catalog validates " + layouts[i]);
            Check(fresh.All(task => task.progress == 0 && task.target == 1 && task.Score == 0 && task.Status == ETaskStatus.UnCompleted), "Each layout starts five fresh one-item tasks");
            TaskVo tea = fresh.Single(task => task.id == 9);
            Check(tea.TargetScope == string.Join(",", Enumerable.Range(starts[i], 4)), "Exact tea copies for " + layouts[i]);
            Check(tea.imageUrl == "Assets/AssetRaw/Actor/Products/Icons/" + icons[i] + ".png", "Correct actual shelf icon for " + layouts[i]);
            Check(File.Exists(Path.Combine(root, tea.imageUrl)) && File.Exists(Path.Combine(root, tea.imageUrl + ".meta")),
                "Every layout-bound cue and Unity import metadata exist: " + layouts[i]);
            string sourcePrefab = starts[i] == 63 ? "DongFangBaicha" : starts[i] == 67 ? "DongFangPuer" : "DongFangWulong";
            foreach (int productId in Enumerable.Range(starts[i], 4))
                Check(inventory.Get(productId).Obj.PrefabPath == "Assets/AssetRaw/Actor/Products/Products(1)/Prefabs/" + sourcePrefab + ".prefab", "Every tea target resolves to its real shelf prefab in " + layouts[i]);
            for (int productId = 63; productId <= 74; productId++)
                Check(ResearchShoppingRoundRules.GetTargetTaskId(fresh, productId) == (productId >= starts[i] && productId < starts[i] + 4 ? 9 : -1), "Only the active tea variant counts in " + layouts[i]);
            var changed = new List<TaskVo>(fresh);
            TaskVo broken = changed[4]; broken.imageUrl = "old.png"; changed[4] = broken;
            Check(!ResearchShoppingRoundRules.IsValidForLayout(layouts[i], changed), "Wrong icon cannot acknowledge layout " + layouts[i]);
            Check(ResearchShoppingRoundRules.ComputeFullHash(changed) != ResearchShoppingRoundRules.ComputeFullHash(fresh), "Full hash detects presentation mismatch");
            Check(ResearchShoppingRoundRules.ComputeHash(changed) == ResearchShoppingRoundRules.ComputeHash(fresh), "Legacy hash remains backward compatible");
            broken = fresh[4]; broken.name = "wrong tea"; changed[4] = broken;
            Check(ResearchShoppingRoundRules.IsValidForLayout(layouts[i], changed) == (layouts[i] == "ORIGINAL"), "Research layout requires catalog name; original inventory name remains compatible");
            Check(ResearchShoppingRoundRules.ComputeDefinitionHash(changed) != ResearchShoppingRoundRules.ComputeDefinitionHash(fresh), "Definition proof includes target name");
            current = new List<TaskVo>(fresh);
            for (int t = 0; t < current.Count; t++)
            {
                TaskVo done = current[t]; done.progress = 1; done.Score = 7; done.Status = ETaskStatus.Completed; current[t] = done;
            }
            Check(ResearchShoppingRoundRules.ComputeDefinitionHash(current) == ResearchShoppingRoundRules.ComputeDefinitionHash(fresh), "Prepare proof ignores prior progress");
            Check(ResearchShoppingRoundRules.ComputeFullHash(current) != ResearchShoppingRoundRules.ComputeFullHash(fresh), "Full ACK requires progress reset");
            var restored = ResearchShoppingRoundRules.CreateForLayout(layouts[i], current);
            Check(ResearchShoppingRoundRules.ComputeFullHash(restored) == ResearchShoppingRoundRules.ComputeFullHash(fresh), "Restore Current reproduces the same fixed list");
            for (int t = 0; t < 4; t++)
                Check(fresh[t].name == original[t].name && fresh[t].imageUrl == original[t].imageUrl && fresh[t].TargetScope == original[t].TargetScope, "Four common target definitions stay unchanged");
        }
        Check(!ResearchShoppingRoundRules.IsValidForLayout("A2", ResearchShoppingRoundRules.CreateForLayout("A1", original)), "Correct list for another layout cannot satisfy this layout");
        foreach (string unknown in new[] { "", "A3", "H1", "a1", "D1" })
        {
            Check(!ResearchShoppingRoundRules.IsKnownLayout(unknown) && !ResearchShoppingRoundRules.IsValidForLayout(unknown, original), "Unknown layout rejected");
            bool threw = false;
            try { ResearchShoppingRoundRules.CreateForLayout(unknown, original); } catch (ArgumentException) { threw = true; }
            Check(threw, "Unknown layout cannot silently fall back to a wrong list");
        }
        Check(ResearchShoppingRoundRules.GetTargetTaskId(null, 63) == -1, "No active list never accepts a target");
    }

    private static void CheckTeaTarget(string root, cfg.SupermaketTasks tea)
    {
        var inventoryBytes = File.ReadAllBytes(Path.Combine(root, "Assets/AssetRaw/Configs/bytes/tbproductslist.bytes"));
        var reader = new Luban.ByteBuf(inventoryBytes);
        var inventory = new cfg.TbProductsList(reader);
        Check(reader.ReaderIndex == inventoryBytes.Length, "Production product table consumes the complete inventory");
        const string prefab = "Assets/AssetRaw/Actor/Products/Products(1)/Prefabs/DongFangBaicha.prefab";
        const string icon = "Assets/AssetRaw/Actor/Products/Icons/DongFangBaicha.png";
        Check(tea.ProImgPath == icon, "White-tea task uses the matching new icon rather than the old ordinary-oolong photo");
        foreach (int id in tea.ProductIdsList)
        {
            var product = inventory.Get(id);
            Check(product.Obj.PrefabPath == prefab && product.Obj.Name.StartsWith("DongFangBaicha", StringComparison.Ordinal),
                "Each allowed tea ID resolves to the actual shelf white-tea prefab");
        }
        Check(File.Exists(Path.Combine(root, prefab)), "Target prefab exists");
        Check(File.Exists(Path.Combine(root, icon)), "Target icon exists");
        var tasks = new List<TaskVo> { new TaskVo(tea.Id, "tea", string.Join(",", tea.ProductIdsList), tea.ProImgPath, 1, 0, tea.GroupId) };
        var list = new TaskList(); list.AddList(tasks);
        list.UpdateTaskProgressByTargetObj(71, 1);
        Check(list.m_TaskList[0].progress == 0, "Old black-oolong instances no longer complete the white-tea task");
        list.UpdateTaskProgressByTargetObj(66, 1);
        Check(list.m_TaskList[0].progress == 1, "Any allowed white-tea copy completes the replacement task");
    }

    private static void CheckRoundRules(List<TaskVo> tasks)
    {
        Check(ResearchShoppingRoundRules.IsValid(tasks), "Production five-item list passes research validation");
        Check(!ResearchShoppingRoundRules.IsValid(null) && !ResearchShoppingRoundRules.IsValid(Array.Empty<TaskVo>()), "Missing list is invalid");
        Check(!ResearchShoppingRoundRules.IsValid(tasks.Take(4)), "Partial network snapshot is invalid");
        Check(!ResearchShoppingRoundRules.IsValid(tasks.Concat(new[] { tasks[0] })), "Duplicate extra task is invalid");
        var duplicate = new List<TaskVo>(tasks); duplicate[4] = duplicate[0];
        Check(!ResearchShoppingRoundRules.IsValid(duplicate), "Five entries with a duplicated ID are invalid");
        foreach (string kind in new[] { "group", "target", "unknown-id", "scope-empty", "scope-other-sku", "scope-missing", "scope-extra", "scope-duplicate", "scope-malformed" })
        {
            var invalid = new List<TaskVo>(tasks);
            TaskVo item = invalid[0];
            switch (kind)
            {
                case "group": item.GroupId++; break;
                case "target": item.target = 2; break;
                case "unknown-id": item.id = 500; break;
                case "scope-empty": item.TargetScope = ""; break;
                case "scope-other-sku": item.TargetScope = "131,132"; break;
                case "scope-missing": item.TargetScope = "25"; break;
                case "scope-extra": item.TargetScope = "25,26,101"; break;
                case "scope-duplicate": item.TargetScope = "25,26,26"; break;
                case "scope-malformed": item.TargetScope = "25,26x"; break;
            }
            invalid[0] = item;
            Check(!ResearchShoppingRoundRules.IsValid(invalid), "Research validation rejects " + kind);
            bool threw = false;
            try { ResearchShoppingRoundRules.CreateFresh(invalid); } catch (ArgumentException) { threw = true; }
            Check(threw, "Fresh-list creation fails closed for " + kind);
        }
        var completed = new List<TaskVo>(tasks);
        for (int i = 0; i < completed.Count; i++)
        {
            TaskVo item = completed[i];
            item.progress = 1; item.Score = 12;
            item.Status = ETaskStatus.Completed | ETaskStatus.Archived;
            completed[i] = item;
        }
        Check(ResearchShoppingRoundRules.IsValid(completed), "Completed or archived state does not change the task definition");
        List<TaskVo> fresh = ResearchShoppingRoundRules.CreateFresh(completed);
        for (int i = 0; i < fresh.Count; i++)
        {
            Check(fresh[i].id == completed[i].id && fresh[i].GroupId == completed[i].GroupId && fresh[i].name == completed[i].name
                && fresh[i].imageUrl == completed[i].imageUrl && fresh[i].TargetScope == completed[i].TargetScope && fresh[i].target == completed[i].target,
                "Fresh task preserves identity and display/target metadata");
            Check(fresh[i].progress == 0 && fresh[i].Score == 0 && fresh[i].Status == ETaskStatus.UnCompleted, "Fresh task clears progress, status and score");
        }
        Check(completed.All(task => task.progress == 1 && task.Score == 12 && (task.Status & ETaskStatus.Archived) != 0), "Fresh creation does not mutate the source snapshot");
        string hash = ResearchShoppingRoundRules.ComputeHash(fresh);
        Check(hash.Length == 64 && hash.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')), "Hash is SHA-256 lowercase hex");
        Check(ResearchShoppingRoundRules.ComputeHash(fresh.AsEnumerable().Reverse()) == hash, "Hash ignores list enumeration order");
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ar-SA");
            Check(ResearchShoppingRoundRules.ComputeHash(fresh) == hash, "Hash is independent of current culture");
        }
        finally { CultureInfo.CurrentCulture = original; }
        Check(ResearchShoppingRoundRules.ComputeHash(null) == "" && ResearchShoppingRoundRules.ComputeHash(Array.Empty<TaskVo>()) == "", "Empty snapshot has no ready hash");
        Check(ResearchShoppingRoundRules.ComputeHash(fresh.Take(4)) != hash, "Partial snapshot cannot acknowledge the full task list");
        foreach (string kind in new[] { "progress", "status", "score", "target", "group", "id", "scope" })
        {
            var changed = new List<TaskVo>(fresh); TaskVo item = changed[0];
            switch (kind)
            {
                case "progress": item.progress = 1; break;
                case "status": item.Status = ETaskStatus.Completed; break;
                case "score": item.Score = 1; break;
                case "target": item.target = 2; break;
                case "group": item.GroupId++; break;
                case "id": item.id++; break;
                case "scope": item.TargetScope = "25"; break;
            }
            changed[0] = item;
            Check(ResearchShoppingRoundRules.ComputeHash(changed) != hash, "Hash detects a different " + kind);
        }
    }
}
