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
    /// families, one item per family, presented sequentially in the S1 round order.
    /// Layout and list hashes are independent so a layout transition cannot silently
    /// change the shopping definition.
    /// </summary>
    public static class ResearchStudyV4Rules
    {
        public const int ProtocolVersion = 4;
        // Catalog 7 settles every scanned basket attempt, including wrong SKUs,
        // exactly once. Both peers must support the task-bound submission API.
        public const int CatalogVersion = 7;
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

        // Keep this definition order append-only. Round-specific queue order is
        // declared separately below so the stable E-code/TaskId mapping remains
        // independent from the order shown to the participant.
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

        // The queue is the order shown one card at a time on Quest. PC keeps
        // the complete list, but both endpoints receive this same ordered
        // SyncList so the analysis side can reconstruct the presented queue.
        private static readonly int[][] RoundDefinitionQueues =
        {
            new[] { 0, 1, 7, 2, 6, 3, 5, 4 },
            new[] { 1, 2, 0, 3, 7, 4, 6, 5 },
            new[] { 2, 3, 1, 4, 0, 5, 7, 6 },
            new[] { 3, 4, 2, 5, 1, 6, 0, 7 }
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

        public static List<TaskVo> CreateForRound(int roundIndex = 1)
        {
            if (roundIndex < 1 || roundIndex > RoundCount)
                roundIndex = 1;
            var result = new List<TaskVo>(TaskCount);
            int[] queue = RoundDefinitionQueues[roundIndex - 1];
            for (int queueIndex = 0; queueIndex < queue.Length; queueIndex++)
            {
                int i = queue[queueIndex];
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

        /// <summary>V4 basket attempts atomically archive success or failure and advance this queue.</summary>
        public static bool TryGetCurrentTarget(IEnumerable<TaskVo> tasks, out TaskVo current)
        {
            current = default;
            if (!IsValid(tasks)) return false;
            foreach (TaskVo task in tasks)
                if ((task.Status & ETaskStatus.Archived) == 0)
                {
                    current = task;
                    return true;
                }
            return false;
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
            return result;
        }

        public static string ComputeDefinitionHash(IEnumerable<TaskVo> tasks)
        {
            if (!IsValid(tasks)) return string.Empty;
            // Preserve SyncList order: it is the participant-facing queue and
            // must be covered by the PC/Quest handshake hash.
            var ordered = new List<TaskVo>(tasks);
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
