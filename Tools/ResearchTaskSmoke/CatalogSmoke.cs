using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GameLogic;

internal static class CatalogSmoke
{
    private sealed class ExpectedSku
    {
        public readonly int First, Count, Layer;
        public readonly string Name, Prefab, Icon;
        public ExpectedSku(int first, int count, int layer, string name, string prefab, string icon = null)
        { First = first; Count = count; Layer = layer; Name = name; Prefab = prefab; Icon = icon ?? prefab; }
        public int[] Ids => Enumerable.Range(First, Count).ToArray();
        public string Image => "Assets/AssetRaw/Actor/Products/Icons/" + Icon + ".png";
    }

    // Reviewed against the real product table and package textures. These
    // expectations do not query the production catalog being tested.
    private static readonly ExpectedSku[] Skus =
    {
        new(25, 2, 3, "百醇榛仁巧克力味", "BaiChun_zhenren"),
        new(17, 2, 3, "百醇草莓香草味", "BaiChun_caomei"),
        new(21, 2, 3, "百醇巧克力味", "BaiChun_qiaokeli"),
        new(97, 4, 4, "红牛", "HongNiu"), new(27, 4, 4, "百事可乐", "Baishi"), new(195, 4, 4, "雪碧", "Xuebi"),
        new(131, 2, 4, "乐事原味薯片", "LeShiD_yuanwei", "LeShi_YuanWei"),
        new(127, 2, 4, "乐事黄瓜味薯片", "LeShiD_huanggua"), new(129, 2, 4, "乐事青柠味薯片", "LeShiD_qingning"),
        new(145, 2, 2, "Q蒂红丝绒莓莓味", "Qdi_caomei"), new(147, 2, 2, "Q蒂摩卡巧克力味", "Qdi_moka"),
        new(149, 2, 2, "Q蒂榛子巧克力味", "Qdi_zhenzi"),
        new(63, 4, 3, "东方树叶陈皮白茶", "DongFangBaicha"), new(67, 4, 3, "东方树叶青柑普洱", "DongFangPuer"),
        new(71, 4, 3, "东方树叶黑乌龙", "DongFangWulong", "DongFangBlackOolong")
    };

    public static readonly string[] Layouts = { "A1", "A2", "A3", "B1", "B2", "B3", "C1", "C2", "C3" };
    private static readonly int[][] ExpectedFirstIds =
    {
        new[] { 25, 97, 131, 145, 63 }, new[] { 17, 27, 127, 147, 67 }, new[] { 21, 195, 129, 149, 71 },
        new[] { 25, 27, 129, 145, 67 }, new[] { 17, 195, 131, 147, 71 }, new[] { 21, 97, 127, 149, 63 },
        new[] { 25, 195, 127, 147, 71 }, new[] { 17, 97, 129, 149, 63 }, new[] { 21, 27, 131, 145, 67 }
    };

    public static void Run(Action<bool, string> check, string root, List<TaskVo> original)
    {
        var inventory = new cfg.TbProductsList(new Luban.ByteBuf(File.ReadAllBytes(Path.Combine(root,
            "Assets/AssetRaw/Configs/bytes/tbproductslist.bytes"))));
        check(ResearchShoppingRoundRules.CatalogVersion == 2 && ResearchShoppingRoundRules.ProtocolVersion == 3
            && ResearchShoppingRoundRules.FullHashVersion == 2, "Catalog changes version without changing protocol or hash encoding");
        check(ResearchShoppingRoundRules.IsValidForLayout("ORIGINAL", original), "Initial table with inventory-derived names is valid before any layout load");
        check(inventory.DataList.Count(row => row.GroupId == 10002) == 206, "Reviewed research inventory has 206 real instances");
        check(inventory.DataList.Where(row => row.GroupId == 10002).Select(row => row.Obj.PrefabPath).Distinct().Count() == 65,
            "Reviewed research inventory has 65 distinct display groups");
        foreach (ExpectedSku sku in Skus)
        {
            string prefab = "Assets/AssetRaw/Actor/Products/Products(1)/Prefabs/" + sku.Prefab + ".prefab";
            int[] allCopies = inventory.DataList.Where(row => row.GroupId == 10002 && row.Obj.PrefabPath == prefab)
                .Select(row => row.Id).OrderBy(id => id).ToArray();
            check(allCopies.SequenceEqual(sku.Ids), "Full real inventory scope matches SKU " + sku.Prefab);
            check(File.Exists(Path.Combine(root, prefab)), "Shelf prefab exists for " + sku.Prefab);
            foreach (int id in sku.Ids)
            {
                float y = inventory.Get(id).Obj.Position.Y;
                int layer = new[] { .3f, .7f, 1f, 1.4f }.Count(boundary => y >= boundary);
                check(layer == sku.Layer, "All selected family variants preserve the target shelf level: " + id);
            }
        }

        var combinations = new HashSet<string>();
        var definitions = new List<TaskVo>[Layouts.Length];
        var current = original;
        for (int i = 0; i < Layouts.Length; i++)
        {
            string layout = Layouts[i];
            string sourceHash = ResearchShoppingRoundRules.ComputeFullHash(current);
            List<TaskVo> fresh = ResearchShoppingRoundRules.CreateForLayout(layout, current);
            definitions[i] = fresh;
            check(ResearchShoppingRoundRules.ComputeFullHash(current) == sourceHash, "Catalog creation leaves the source snapshot unchanged: " + layout);
            check(ResearchShoppingRoundRules.IsValid(fresh) && ResearchShoppingRoundRules.IsValidForLayout(layout, fresh), "Layout-bound catalog validates " + layout);
            check(fresh.All(task => task.progress == 0 && task.target == 1 && task.Score == 0 && task.Status == ETaskStatus.UnCompleted),
                "Every layout starts five fresh one-item tasks: " + layout);
            check(combinations.Add(string.Join(";", fresh.OrderBy(task => task.id).Select(task => task.TargetScope))), "All nine whole-list combinations are distinct: " + layout);
            for (int slot = 0; slot < 5; slot++)
            {
                TaskVo item = fresh.Single(task => task.id == slot + 5);
                ExpectedSku sku = Skus.Single(candidate => candidate.First == ExpectedFirstIds[i][slot]);
                check(item.GroupId == 10002 && item.TargetScope == string.Join(",", sku.Ids), "Exact reviewed scope for " + layout + " slot " + slot);
                check(item.imageUrl == sku.Image && item.name == sku.Name, "Exact reviewed icon and label for " + layout + " slot " + slot);
                for (int productId = 1; productId <= 206; productId++)
                {
                    if (sku.Ids.Contains(productId))
                        check(ResearchShoppingRoundRules.GetTargetTaskId(fresh, productId) == item.id, "Every equivalent copy maps to its active family task");
                }
                foreach (string mismatch in new[] { "icon", "name", "scope" })
                {
                    var changed = new List<TaskVo>(fresh);
                    TaskVo broken = changed[slot];
                    if (mismatch == "icon") broken.imageUrl = "old.png";
                    if (mismatch == "name") broken.name = "previous round label";
                    if (mismatch == "scope") broken.TargetScope = string.Join(",", Skus[slot * 3 + ((Array.IndexOf(Skus, sku) % 3 + 1) % 3)].Ids);
                    changed[slot] = broken;
                    check(!ResearchShoppingRoundRules.IsValidForLayout(layout, changed), "No stale " + mismatch + " can acknowledge " + layout + " slot " + slot);
                    check(ResearchShoppingRoundRules.ComputeFullHash(changed) != ResearchShoppingRoundRules.ComputeFullHash(fresh), "Full hash detects changed " + mismatch);
                    check(ResearchShoppingRoundRules.ComputeDefinitionHash(changed) != ResearchShoppingRoundRules.ComputeDefinitionHash(fresh), "Prepare proof detects changed " + mismatch);
                    if (mismatch != "scope")
                        check(ResearchShoppingRoundRules.ComputeHash(changed) == ResearchShoppingRoundRules.ComputeHash(fresh), "Legacy hash retains its historical encoding");
                }
            }
            int[] activeIds = fresh.SelectMany(task => task.TargetScope.Split(',').Select(int.Parse)).ToArray();
            foreach (int id in Enumerable.Range(1, 206).Except(activeIds))
                check(ResearchShoppingRoundRules.GetTargetTaskId(fresh, id) == -1, "Inactive flavors and unrelated products are distractors in " + layout);
            current = fresh.Select(task => { task.progress = 1; task.Score = 7; task.Status = ETaskStatus.Completed; return task; }).ToList();
            check(ResearchShoppingRoundRules.ComputeDefinitionHash(current) == ResearchShoppingRoundRules.ComputeDefinitionHash(fresh), "Prepare proof ignores prior progress");
            check(ResearchShoppingRoundRules.ComputeFullHash(current) != ResearchShoppingRoundRules.ComputeFullHash(fresh), "Full acknowledgement includes progress reset");
            check(ResearchShoppingRoundRules.ComputeFullHash(ResearchShoppingRoundRules.CreateForLayout(layout, current)) == ResearchShoppingRoundRules.ComputeFullHash(fresh),
                "Restore Current reproduces the exact fixed list " + layout);
            var restored = ResearchShoppingRoundRules.CreateForLayout("ORIGINAL", current);
            check(ResearchShoppingRoundRules.IsValidForLayout("ORIGINAL", restored), "Every layout can restore the baseline list");
            for (int slot = 0; slot < 5; slot++)
            {
                TaskVo item = restored.Single(task => task.id == slot + 5);
                ExpectedSku sku = Skus[slot * 3];
                check(item.TargetScope == string.Join(",", sku.Ids) && item.imageUrl == sku.Image && item.name == inventory.Get(sku.First).Obj.Name,
                    "Original restoration restores scope, actual inventory name and image for slot " + slot);
                var wrongOriginal = new List<TaskVo>(restored); TaskVo wrong = wrongOriginal[slot]; wrong.imageUrl = "wrong.png"; wrongOriginal[slot] = wrong;
                check(!ResearchShoppingRoundRules.IsValidForLayout("ORIGINAL", wrongOriginal), "Original rejects an incorrect baseline image in every slot");
            }
        }

        for (int material = 0; material < 3; material++)
        {
            TaskVo[] tasks = definitions.Skip(material * 3).Take(3).SelectMany(list => list).ToArray();
            int[] firstIds = tasks.Select(task => int.Parse(task.TargetScope.Split(',')[0])).OrderBy(id => id).ToArray();
            check(firstIds.SequenceEqual(Skus.Select(sku => sku.First).OrderBy(id => id)), "Each material uses the same 15 different SKUs exactly once");
            for (int slot = 5; slot <= 9; slot++)
                check(tasks.Where(task => task.id == slot).Select(task => task.TargetScope).Distinct().Count() == 3,
                    "Every family changes variety in all three rounds within a material");
        }
        for (int i = 0; i < Layouts.Length; i++)
            for (int j = 0; j < Layouts.Length; j++)
                check(ResearchShoppingRoundRules.IsValidForLayout(Layouts[i], definitions[j]) == (i == j), "Wrong-layout shopping definitions cannot acknowledge another layout");
        var shuffled = original.AsEnumerable().Reverse().ToList();
        for (int i = 0; i < shuffled.Count; i++) { TaskVo item = shuffled[i]; item.name = "stale"; item.imageUrl = "stale.png"; shuffled[i] = item; }
        check(ResearchShoppingRoundRules.IsValid(shuffled), "Template compatibility requires valid slots/scopes, not stale display metadata");
        check(ResearchShoppingRoundRules.ComputeFullHash(ResearchShoppingRoundRules.CreateForLayout("C3", shuffled)) == ResearchShoppingRoundRules.ComputeFullHash(definitions[8]),
            "Catalog assignment follows task identity rather than incoming enumeration order or previous presentation");
        foreach (string unknown in new[] { null, "", "A0", "A4", "B4", "C4", "H1", "a1", "D1", "A01" })
        {
            check(!ResearchShoppingRoundRules.IsKnownLayout(unknown) && !ResearchShoppingRoundRules.IsValidForLayout(unknown, original), "Unknown layout rejected");
            bool threw = false;
            try { ResearchShoppingRoundRules.CreateForLayout(unknown, original); } catch (ArgumentException) { threw = true; }
            check(threw, "Unknown layout cannot silently fall back to a wrong list");
        }
        check(ResearchShoppingRoundRules.GetTargetTaskId(null, 63) == -1, "No active list never accepts a target");
        foreach (ExpectedSku sku in Skus)
            check(File.Exists(Path.Combine(root, sku.Image)) && File.Exists(Path.Combine(root, sku.Image + ".meta")),
                "Every catalog cue and Unity import metadata exist: " + sku.Icon);
    }
}
