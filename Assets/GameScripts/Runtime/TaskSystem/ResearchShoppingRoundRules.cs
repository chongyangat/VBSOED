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
        public const int CatalogVersion = 1;
        public const int ProtocolVersion = 3;
        public const int FullHashVersion = 2;

        private sealed class TeaDefinition
        {
            public readonly int[] Ids;
            public readonly string Name;
            public readonly string Image;
            public TeaDefinition(int firstId, string name, string image)
            {
                Ids = new[] { firstId, firstId + 1, firstId + 2, firstId + 3 };
                Name = name;
                Image = "Assets/AssetRaw/Actor/Products/Icons/" + image + ".png";
            }
        }

        private static readonly TeaDefinition WhiteTea = new TeaDefinition(63, "东方树叶陈皮白茶", "DongFangBaicha");
        private static readonly TeaDefinition PuerTea = new TeaDefinition(67, "东方树叶青柑普洱", "DongFangPuer");
        private static readonly TeaDefinition BlackOolong = new TeaDefinition(71, "东方树叶黑乌龙", "DongFangBlackOolong");

        private static TeaDefinition GetTea(string layoutId)
        {
            switch (layoutId)
            {
                case "ORIGINAL": case "A1": case "C2": return WhiteTea;
                case "A2": case "B1": return PuerTea;
                case "B2": case "C1": return BlackOolong;
                default: return null;
            }
        }

        public static bool IsKnownLayout(string layoutId) => GetTea(layoutId) != null;

        private static readonly int[][] ExpectedProductIds =
        {
            new[] { 25, 26 },
            new[] { 97, 98, 99, 100 },
            new[] { 131, 132 },
            new[] { 145, 146 }
        };

        /// <summary>Only the currently synchronized list defines a target. Other tea variants remain distractors.</summary>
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
            TeaDefinition tea = GetTea(layoutId);
            if (tea == null || !IsValid(tasks)) return false;
            foreach (TaskVo task in tasks)
                if (task.id == 9)
                    // The initial ORIGINAL table derives its name from the inventory prefab.
                    // Preserve that existing metadata until an explicit layout reset.
                    return HasExactScope(task.TargetScope, tea.Ids) && task.imageUrl == tea.Image
                        && (layoutId == "ORIGINAL" ? !string.IsNullOrEmpty(task.name) : task.name == tea.Name);
            return false;
        }

        /// <summary>Retain four existing targets and select the fifth from the immutable layout catalog.</summary>
        public static List<TaskVo> CreateForLayout(string layoutId, IEnumerable<TaskVo> templateTasks)
        {
            TeaDefinition tea = GetTea(layoutId);
            if (tea == null) throw new ArgumentException("Unknown shopping layout: " + layoutId, nameof(layoutId));
            var result = CreateFresh(templateTasks);
            for (int i = 0; i < result.Count; i++)
            {
                TaskVo task = result[i];
                if (task.id != 9) continue;
                task.name = tea.Name;
                task.imageUrl = tea.Image;
                task.TargetScope = string.Join(",", tea.Ids);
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
                bool validScope = index == 4
                    ? HasExactScope(task.TargetScope, WhiteTea.Ids) || HasExactScope(task.TargetScope, PuerTea.Ids)
                        || HasExactScope(task.TargetScope, BlackOolong.Ids)
                    : HasExactScope(task.TargetScope, ExpectedProductIds[index]);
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
