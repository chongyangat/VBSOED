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

        private static readonly int[][] ExpectedProductIds =
        {
            new[] { 25, 26 },
            new[] { 97, 98, 99, 100 },
            new[] { 131, 132 },
            new[] { 145, 146 },
            new[] { 63, 64, 65, 66 } // DongFangBaicha: the shelf's Chenpi white tea, matching its task icon.
        };

        /// <summary>Return the shopping-task ID for any permitted instance of a research SKU.</summary>
        public static int GetTargetTaskId(int productId)
        {
            for (int i = 0; i < ExpectedProductIds.Length; i++)
                if (Array.IndexOf(ExpectedProductIds[i], productId) >= 0) return i + 5;
            return -1;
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
                if ((mask & bit) != 0 || !HasExactScope(task.TargetScope, ExpectedProductIds[index]))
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
        public static string ComputeHash(IEnumerable<TaskVo> tasks)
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
                        writer.Write(task.progress);
                        writer.Write((byte)task.Status);
                        writer.Write(task.Score);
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
