using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace GameLogic
{
    /// <summary>
    /// Versioned study contract for the paper "商品位置稳定性与自然取物中的视觉搜索和眼头手协同".
    ///
    /// This contract is intentionally separate from ResearchShoppingRoundRules (the
    /// released five-item/A1-C3 protocol).  A V4 round contains the same eight target
    /// families, one item per family, and the participant may acquire them in any order.
    /// Layout and list hashes are independent so a layout transition cannot silently
    /// change the shopping definition.
    /// </summary>
    public static class ResearchStudyV4Rules
    {
        public const int ProtocolVersion = 4;
        public const int CatalogVersion = 4;
        public const int GroupId = 10004;
        public const int LegacyGroupId = ResearchShoppingRoundRules.GroupId;
        public const int TaskIdBase = 500;
        public const int TaskCount = 8;
        public const int RoundCount = 4;
        public const int StartConfigCount = 4;

        public sealed class TargetDefinition
        {
            public readonly string Code;
            public readonly string Name;
            public readonly string Icon;
            public readonly int[] ProductIds;

            public TargetDefinition(string code, string name, string icon, params int[] productIds)
            {
                Code = code;
                Name = name;
                Icon = "Assets/AssetRaw/Actor/Products/Icons/" + icon + ".png";
                ProductIds = productIds ?? Array.Empty<int>();
            }

            public string Scope => string.Join(",", ProductIds);
        }

        // Keep this order append-only. It is also the order used in the analysis
        // manifest and therefore participates in the shopping-list definition hash.
        private static readonly TargetDefinition[] Definitions =
        {
            new TargetDefinition("E01", "奥利奥原味", "Aoliao_yuanwei", 13, 14, 15, 16),
            new TargetDefinition("E02", "AD钙", "AdGai", 1, 2, 3, 4),
            new TargetDefinition("E03", "百事可乐", "Baishi", 27, 28, 29, 30),
            new TargetDefinition("E04", "好丽友原味派", "haoliyou_yuanwei", 95, 96),
            new TargetDefinition("E05", "Q蒂草莓味", "Qdi_caomei", 145, 146),
            new TargetDefinition("E06", "东方树叶白茶", "DongFangBaicha", 63, 64, 65, 66),
            new TargetDefinition("E07", "汤达人日式豚骨", "Tangdaren_rishi", 183, 184),
            new TargetDefinition("E08", "太平葱香味", "TaiPing_congxiang", 169, 170)
        };

        public static IReadOnlyList<TargetDefinition> TargetDefinitions => Definitions;

        public static string NormalizeGroup(string group)
        {
            group = (group ?? string.Empty).Trim().ToUpperInvariant();
            return group == "F" || group == "G" ? group : string.Empty;
        }

        public static bool IsKnownLayout(string layoutId)
        {
            if (string.IsNullOrEmpty(layoutId) || layoutId.Length != 2 || layoutId[0] != 'L') return false;
            return layoutId[1] >= '1' && layoutId[1] <= '4';
        }

        public static string GetLayoutId(string group, int startConfig, int roundIndex)
        {
            group = NormalizeGroup(group);
            if (group.Length == 0 || startConfig < 1 || startConfig > StartConfigCount
                || roundIndex < 1 || roundIndex > RoundCount) return string.Empty;
            int layoutIndex = group == "F"
                ? startConfig - 1
                : (startConfig - 1 + roundIndex - 1) % StartConfigCount;
            return "L" + (layoutIndex + 1).ToString(CultureInfo.InvariantCulture);
        }

        public static int GetTargetTaskId(int definitionIndex) => TaskIdBase + definitionIndex;

        public static int GetTargetDefinitionIndex(int taskId)
        {
            int index = taskId - TaskIdBase;
            return index >= 0 && index < TaskCount ? index : -1;
        }

        public static int GetTargetTaskId(IEnumerable<TaskVo> activeTasks, int productId)
        {
            if (activeTasks == null) return -1;
            foreach (TaskVo task in activeTasks)
            {
                if (task.GroupId == GroupId && task.target == 1 && task.MatchesTarget(productId)
                    && GetTargetDefinitionIndex(task.id) >= 0) return task.id;
            }
            return -1;
        }

        public static List<TaskVo> CreateForRound()
        {
            var result = new List<TaskVo>(TaskCount);
            for (int i = 0; i < Definitions.Length; i++)
            {
                TargetDefinition definition = Definitions[i];
                result.Add(new TaskVo(GetTargetTaskId(i), definition.Name, definition.Scope,
                    definition.Icon, 1, 0, GroupId, ETaskStatus.UnCompleted));
            }
            return result;
        }

        public static bool IsValid(IEnumerable<TaskVo> tasks)
        {
            if (tasks == null) return false;
            int mask = 0;
            int count = 0;
            foreach (TaskVo task in tasks)
            {
                int index = GetTargetDefinitionIndex(task.id);
                if (index < 0 || task.GroupId != GroupId || task.target != 1) return false;
                if ((mask & (1 << index)) != 0 || !HasExactScope(task.TargetScope, Definitions[index].ProductIds)) return false;
                mask |= 1 << index;
                if (++count > TaskCount) return false;
            }
            return count == TaskCount && mask == (1 << TaskCount) - 1;
        }

        public static List<TaskVo> ResetProgress(IEnumerable<TaskVo> tasks)
        {
            if (!IsValid(tasks)) throw new ArgumentException("Expected the eight V4 one-item research tasks.", nameof(tasks));
            var result = new List<TaskVo>(TaskCount);
            foreach (TaskVo source in tasks)
            {
                TaskVo task = source;
                task.progress = 0;
                task.Score = 0;
                task.Status = ETaskStatus.UnCompleted;
                result.Add(task);
            }
            result.Sort((left, right) => left.id.CompareTo(right.id));
            return result;
        }

        public static string ComputeDefinitionHash(IEnumerable<TaskVo> tasks)
        {
            if (!IsValid(tasks)) return string.Empty;
            var ordered = new List<TaskVo>(tasks);
            ordered.Sort((left, right) => left.id.CompareTo(right.id));
            using (var stream = new MemoryStream())
            {
                using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
                {
                    writer.Write(ProtocolVersion);
                    writer.Write(CatalogVersion);
                    writer.Write(ordered.Count);
                    foreach (TaskVo task in ordered)
                    {
                        writer.Write(task.id);
                        writer.Write(task.GroupId);
                        writer.Write(task.TargetScope ?? string.Empty);
                        writer.Write(task.target);
                        writer.Write(task.name ?? string.Empty);
                        writer.Write(task.imageUrl ?? string.Empty);
                    }
                }
                using (SHA256 sha = SHA256.Create())
                    return BitConverter.ToString(sha.ComputeHash(stream.ToArray())).Replace("-", string.Empty).ToLowerInvariant();
            }
        }

        /// <summary>
        /// Full synchronized-list proof used after the PC resets progress. The
        /// definition hash intentionally excludes progress; this hash includes
        /// current progress/status/score so Quest can acknowledge the exact
        /// round state before interaction is released.
        /// </summary>
        public static string ComputeFullHash(IEnumerable<TaskVo> tasks)
        {
            if (!IsValid(tasks)) return string.Empty;
            var ordered = new List<TaskVo>(tasks);
            ordered.Sort((left, right) => left.id.CompareTo(right.id));
            using (var stream = new MemoryStream())
            {
                using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
                {
                    writer.Write(ProtocolVersion);
                    writer.Write(CatalogVersion);
                    writer.Write(ordered.Count);
                    foreach (TaskVo task in ordered)
                    {
                        writer.Write(task.id);
                        writer.Write(task.GroupId);
                        writer.Write(task.TargetScope ?? string.Empty);
                        writer.Write(task.target);
                        writer.Write(task.name ?? string.Empty);
                        writer.Write(task.imageUrl ?? string.Empty);
                        writer.Write(task.progress);
                        writer.Write((byte)task.Status);
                        writer.Write(task.Score);
                    }
                }
                using (SHA256 sha = SHA256.Create())
                    return BitConverter.ToString(sha.ComputeHash(stream.ToArray())).Replace("-", string.Empty).ToLowerInvariant();
            }
        }

        private static bool HasExactScope(string scope, int[] expected)
        {
            if (string.IsNullOrEmpty(scope) || expected == null || expected.Length == 0) return false;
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
    }
}
