using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace GameLogic
{
    /// <summary>
    /// Shared PC/Quest definition of one research round: the complete five-item list,
    /// one of each SKU, in any picking order. No Unity, networking or physics effects.
    /// </summary>
    public static class ResearchShoppingRoundRules
    {
        public const int GroupId = 10002;
        public const int TaskCount = 5;
        public const int CatalogVersion = 2;
        public const int ProtocolVersion = 3;
        public const int FullHashVersion = 2;

        private sealed class ProductDefinition
        {
            public readonly int[] Ids;
            public readonly string Name;
            public readonly string Image;
            public ProductDefinition(int firstId, int count, string name, string image)
            {
                Ids = new int[count];
                for (int i = 0; i < count; i++) Ids[i] = firstId + i;
                Name = name;
                Image = "Assets/AssetRaw/Actor/Products/Icons/" + image + ".png";
            }
        }

        // Slots 5..9 retain the five established product families. Each family
        // contains three real shelf SKUs; all equivalent copies remain selectable.
        private static readonly ProductDefinition[][] Products =
        {
            new[]
            {
                new ProductDefinition(25, 2, "百醇榛仁巧克力味", "BaiChun_zhenren"),
                new ProductDefinition(17, 2, "百醇草莓香草味", "BaiChun_caomei"),
                new ProductDefinition(21, 2, "百醇巧克力味", "BaiChun_qiaokeli")
            },
            new[]
            {
                new ProductDefinition(97, 4, "红牛", "HongNiu"),
                new ProductDefinition(27, 4, "百事可乐", "Baishi"),
                new ProductDefinition(195, 4, "雪碧", "Xuebi")
            },
            new[]
            {
                new ProductDefinition(131, 2, "乐事原味薯片", "LeShi_YuanWei"),
                new ProductDefinition(127, 2, "乐事黄瓜味薯片", "LeShiD_huanggua"),
                new ProductDefinition(129, 2, "乐事青柠味薯片", "LeShiD_qingning")
            },
            new[]
            {
                new ProductDefinition(145, 2, "Q蒂红丝绒莓莓味", "Qdi_caomei"),
                new ProductDefinition(147, 2, "Q蒂摩卡巧克力味", "Qdi_moka"),
                new ProductDefinition(149, 2, "Q蒂榛子巧克力味", "Qdi_zhenzi")
            },
            new[]
            {
                new ProductDefinition(63, 4, "东方树叶陈皮白茶", "DongFangBaicha"),
                new ProductDefinition(67, 4, "东方树叶青柑普洱", "DongFangPuer"),
                new ProductDefinition(71, 4, "东方树叶黑乌龙", "DongFangBlackOolong")
            }
        };

        // A1,A2,A3,B1,B2,B3,C1,C2,C3: each material uses the same 15 SKUs
        // once, with nine distinct five-item combinations. Selection is fixed,
        // never rerolled on restore, reconnect, or recording restart.
        private static readonly int[][] LayoutVariants =
        {
            new[] { 0, 0, 0, 0, 0 }, new[] { 1, 1, 1, 1, 1 }, new[] { 2, 2, 2, 2, 2 },
            new[] { 0, 1, 2, 0, 1 }, new[] { 1, 2, 0, 1, 2 }, new[] { 2, 0, 1, 2, 0 },
            new[] { 0, 2, 1, 1, 2 }, new[] { 1, 0, 2, 2, 0 }, new[] { 2, 1, 0, 0, 1 }
        };

        // InitTasks derives these baseline names from the first inventory copy.
        // Restoring ORIGINAL must not inherit another SKU's presentation.
        private static readonly string[] OriginalNames =
        {
            "BaiChun_zhenren (1)", "HongNiu (1)", "LeShiD_yuanwei (1)",
            "Qdi_caomei (1)", "DongFangBaicha (1)"
        };

        private static int GetLayoutIndex(string layoutId)
        {
            if (layoutId == null || layoutId.Length != 2 || layoutId[0] < 'A' || layoutId[0] > 'C'
                || layoutId[1] < '1' || layoutId[1] > '3') return -1;
            return (layoutId[0] - 'A') * 3 + layoutId[1] - '1';
        }

        public static bool IsKnownLayout(string layoutId) => layoutId == "ORIGINAL" || GetLayoutIndex(layoutId) >= 0;

        /// <summary>Only the currently synchronized list defines a target. Other variants remain distractors.</summary>
        public static int GetTargetTaskId(IEnumerable<TaskVo> activeTasks, int productId)
        {
            if (activeTasks == null) return -1;
            foreach (TaskVo task in activeTasks)
                if (task.GroupId == GroupId && task.id >= 5 && task.id < 5 + TaskCount
                    && task.target == 1 && !string.IsNullOrEmpty(task.TargetScope) && task.MatchesTarget(productId))
                    return task.id;
            return -1;
        }

        /// <summary>Check the layout-bound scope and presentation, independent of current progress.</summary>
        public static bool IsValidForLayout(string layoutId, IEnumerable<TaskVo> tasks)
        {
            int layoutIndex = GetLayoutIndex(layoutId);
            bool original = layoutId == "ORIGINAL";
            if ((!original && layoutIndex < 0) || !IsValid(tasks)) return false;
            foreach (TaskVo task in tasks)
            {
                int slot = task.id - 5;
                ProductDefinition product = Products[slot][original ? 0 : LayoutVariants[layoutIndex][slot]];
                if (!HasExactScope(task.TargetScope, product.Ids) || task.imageUrl != product.Image
                    || (original ? string.IsNullOrEmpty(task.name) : task.name != product.Name)) return false;
            }
            return true;
        }

        /// <summary>Select all five targets from the immutable layout catalog and clear round progress.</summary>
        public static List<TaskVo> CreateForLayout(string layoutId, IEnumerable<TaskVo> templateTasks)
        {
            int layoutIndex = GetLayoutIndex(layoutId);
            bool original = layoutId == "ORIGINAL";
            if (!original && layoutIndex < 0) throw new ArgumentException("Unknown shopping layout: " + layoutId, nameof(layoutId));
            var result = CreateFresh(templateTasks);
            for (int i = 0; i < result.Count; i++)
            {
                TaskVo task = result[i];
                int slot = task.id - 5;
                ProductDefinition product = Products[slot][original ? 0 : LayoutVariants[layoutIndex][slot]];
                task.name = original ? OriginalNames[slot] : product.Name;
                task.imageUrl = product.Image;
                task.TargetScope = string.Join(",", product.Ids);
                result[i] = task;
            }
            return result;
        }

        /// <summary>Validate task definitions; existing progress/status may be from a completed round.</summary>
        public static bool IsValid(IEnumerable<TaskVo> tasks)
        {
            if (tasks == null) return false;
            int mask = 0;
            int count = 0;
            foreach (TaskVo task in tasks)
            {
                int index = task.id - 5;
                if (index < 0 || index >= TaskCount || task.GroupId != GroupId || task.target != 1)
                    return false;
                int bit = 1 << index;
                bool validScope = false;
                foreach (ProductDefinition product in Products[index])
                    if (HasExactScope(task.TargetScope, product.Ids)) { validScope = true; break; }
                if ((mask & bit) != 0 || !validScope)
                    return false;
                mask |= bit;
                if (++count > TaskCount) return false;
            }
            return count == TaskCount && mask == (1 << TaskCount) - 1;
        }

        private static bool HasExactScope(string scope, int[] expected)
        {
            if (string.IsNullOrEmpty(scope)) return false;
            int mask = 0;
            int start = 0;
            while (start < scope.Length)
            {
                int end = scope.IndexOf(',', start);
                if (end < 0) end = scope.Length;
                if (!int.TryParse(scope.AsSpan(start, end - start), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out int id)) return false;
                int index = Array.IndexOf(expected, id);
                if (index < 0 || (mask & (1 << index)) != 0) return false;
                mask |= 1 << index;
                start = end + 1;
            }
            return scope[scope.Length - 1] != ',' && mask == (1 << expected.Length) - 1;
        }

        /// <summary>Copy a validated list and reset only progress, score and status.</summary>
        public static List<TaskVo> CreateFresh(IEnumerable<TaskVo> tasks)
        {
            if (tasks == null) throw new ArgumentNullException(nameof(tasks));
            var result = new List<TaskVo>(tasks);
            if (!IsValid(result)) throw new ArgumentException("Expected the five one-item research tasks in group 10002.", nameof(tasks));
            for (int i = 0; i < result.Count; i++)
            {
                TaskVo task = result[i];
                task.progress = 0;
                task.Score = 0;
                task.Status = ETaskStatus.UnCompleted;
                result[i] = task;
            }
            return result;
        }

        /// <summary>
        /// Hash a full task snapshot, including current state. Used only at round transitions.
        /// Length-prefixed UTF-8 and fixed-width integers make encoding culture-independent.
        /// An incomplete list has a different hash; callers must also require IsValid.
        /// </summary>
        public static string ComputeHash(IEnumerable<TaskVo> tasks) => ComputeHashCore(tasks, false, false);

        /// <summary>Version 3 handshake: metadata and current state must both match.</summary>
        public static string ComputeFullHash(IEnumerable<TaskVo> tasks) => ComputeHashCore(tasks, true, false);

        /// <summary>Prepare-time catalog proof; progress may differ until the reset is committed.</summary>
        public static string ComputeDefinitionHash(IEnumerable<TaskVo> tasks) => ComputeHashCore(tasks, true, true);

        private static string ComputeHashCore(IEnumerable<TaskVo> tasks, bool includePresentation, bool definitionOnly)
        {
            if (tasks == null) return string.Empty;
            var ordered = new List<TaskVo>(tasks);
            if (ordered.Count == 0) return string.Empty;
            ordered.Sort(CompareTasks);
            using (var stream = new MemoryStream())
            {
                using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
                {
                    writer.Write(ordered.Count);
                    foreach (TaskVo task in ordered)
                    {
                        writer.Write(task.id);
                        writer.Write(task.GroupId);
                        writer.Write(task.TargetScope ?? string.Empty);
                        writer.Write(task.target);
                        if (includePresentation)
                        {
                            writer.Write(task.name ?? string.Empty);
                            writer.Write(task.imageUrl ?? string.Empty);
                        }
                        if (!definitionOnly)
                        {
                            writer.Write(task.progress);
                            writer.Write((byte)task.Status);
                            writer.Write(task.Score);
                        }
                    }
                }
                using (SHA256 sha = SHA256.Create())
                    return BitConverter.ToString(sha.ComputeHash(stream.ToArray())).Replace("-", string.Empty).ToLowerInvariant();
            }
        }

        private static int CompareTasks(TaskVo left, TaskVo right)
        {
            int result = left.id.CompareTo(right.id);
            if (result == 0) result = left.GroupId.CompareTo(right.GroupId);
            if (result == 0) result = string.CompareOrdinal(left.TargetScope, right.TargetScope);
            if (result == 0) result = left.target.CompareTo(right.target);
            if (result == 0) result = left.progress.CompareTo(right.progress);
            if (result == 0) result = ((byte)left.Status).CompareTo((byte)right.Status);
            if (result == 0) result = left.Score.CompareTo(right.Score);
            return result;
        }
    }
}
