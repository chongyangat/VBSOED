using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace GameLogic
{
    /// <summary>
    /// Discovers recording artifacts that were actually created in a session
    /// directory. A scheme must never advertise an expected path whose recorder
    /// failed to start or whose optional output was never produced.
    /// </summary>
    public static class ExperimentSchemeDataFileCatalog
    {
        public const string EyesTrackingType = "EyesTracking";
        public const string GazeTrackingType = "GazeTracking";
        public const string QuestPoseType = "QuestPose";
        public const string HandPalmWristType = "HandPalmWrist";
        public const string HandPalmWristSummaryType = "HandPalmWristSummary";
        public const string ProductMovementType = "ProductMovement";
        public const string ProductLayoutEventsType = "ProductLayoutEvents";
        public const string NetworkPerformanceType = "NetworkPerformance";
        public const string EyeHitCollidersType = "EyeHitColliders";
        public const string StudyTaskEventsType = "StudyTaskEvents";

        private sealed class ArtifactDefinition
        {
            public ArtifactDefinition(
                string type,
                string searchPattern,
                string description,
                int order)
            {
                Type = type;
                SearchPattern = searchPattern;
                Description = description;
                Order = order;
            }

            public string Type { get; }
            public string SearchPattern { get; }
            public string Description { get; }
            public int Order { get; }
        }

        private static readonly ArtifactDefinition[] s_Definitions =
        {
            new ArtifactDefinition(
                EyesTrackingType,
                "EyesTracking_*.csv",
                "眼动追踪原始数据文件",
                0),
            new ArtifactDefinition(
                GazeTrackingType,
                "GazeTracking_*.csv",
                "凝视与注视指标数据文件",
                1),
            new ArtifactDefinition(
                QuestPoseType,
                "QuestPose_*.csv",
                "Quest 头显 TrackingSpace 与 Unity 世界位姿数据文件",
                2),
            new ArtifactDefinition(
                HandPalmWristType,
                "HandPalmWrist_*.csv",
                "Quest 左右手 Palm/Wrist TrackingSpace 位姿数据文件",
                3),
            new ArtifactDefinition(
                HandPalmWristSummaryType,
                "HandPalmWrist_*.summary.json",
                "Quest Palm/Wrist 录制完整性与坐标约定摘要",
                4),
            new ArtifactDefinition(
                ProductMovementType,
                "ProductMovement_*.csv",
                "商品 Unity 世界坐标运动数据文件",
                5),
            new ArtifactDefinition(
                ProductLayoutEventsType,
                "ProductLayoutEvents_*.jsonl",
                "商品布局快照与逐件提示、抓取和手掌菜单事件",
                6),
            new ArtifactDefinition(StudyTaskEventsType, "StudyTaskEvents_*.csv",
                "逐件结算结果与 Quest 搜索至拿起、拿起至入篮时间", 7),
            new ArtifactDefinition(EyeHitCollidersType, "EyeHitColliders.csv",
                "Quest 眼动射线碰撞体身份与生效帧区间", 8),
            new ArtifactDefinition(NetworkPerformanceType, "NetworkPerformance_*.csv",
                "本次实验网络性能诊断数据", 9)
        };

        /// <summary>
        /// Returns known artifacts that currently exist in the session folder.
        /// Paths stored in the manifest are file names relative to that folder.
        /// </summary>
        public static List<DataFileInfo> CollectExisting(string folderPath)
        {
            var result = new List<DataFileInfo>();
            if (string.IsNullOrWhiteSpace(folderPath) ||
                !Directory.Exists(folderPath))
            {
                return result;
            }

            foreach (ArtifactDefinition definition in s_Definitions)
            {
                string[] matches;
                try
                {
                    matches = Directory.GetFiles(
                        folderPath,
                        definition.SearchPattern,
                        SearchOption.TopDirectoryOnly);
                }
                catch (IOException)
                {
                    continue;
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }

                Array.Sort(matches, StringComparer.OrdinalIgnoreCase);
                foreach (string fullPath in matches)
                {
                    if (!File.Exists(fullPath))
                    {
                        continue;
                    }

                    result.Add(new DataFileInfo(
                        definition.Type,
                        Path.GetFileName(fullPath),
                        definition.Description));
                }
            }

            return result;
        }

        /// <summary>
        /// Reconciles a scheme with the files on disk. Existing custom file
        /// types are preserved when their targets still exist; stale entries are
        /// removed and known recorder artifacts are discovered deterministically.
        /// </summary>
        public static bool ReconcileExisting(
            ExperimentSchemeData schemeData,
            string folderPath)
        {
            if (schemeData == null)
            {
                throw new ArgumentNullException(nameof(schemeData));
            }

            var reconciled = new List<DataFileInfo>();
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Known artifacts are authoritative for their type and description.
            foreach (DataFileInfo discovered in CollectExisting(folderPath))
            {
                if (seenPaths.Add(discovered.Path))
                {
                    reconciled.Add(discovered);
                }
            }

            if (schemeData.DataFiles != null)
            {
                foreach (DataFileInfo existing in schemeData.DataFiles)
                {
                    if (existing == null || !existing.IsValid())
                    {
                        continue;
                    }

                    string fullPath = existing.GetFullPath(folderPath);
                    if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath))
                    {
                        continue;
                    }

                    string manifestPath = ToManifestPath(fullPath, folderPath);
                    if (seenPaths.Add(manifestPath))
                    {
                        reconciled.Add(new DataFileInfo(
                            existing.Type,
                            manifestPath,
                            existing.Description));
                    }
                }
            }

            reconciled = reconciled
                .OrderBy(file => GetTypeOrder(file.Type))
                .ThenBy(file => file.Type, StringComparer.OrdinalIgnoreCase)
                .ThenBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
                .ToList();

            bool changed = !AreEquivalent(schemeData.DataFiles, reconciled);
            schemeData.DataFiles = reconciled;
            return changed;
        }

        private static string ToManifestPath(
            string fullPath,
            string folderPath)
        {
            string normalizedFullPath = Path.GetFullPath(fullPath);
            string normalizedFolder = Path.GetFullPath(folderPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string folderPrefix = normalizedFolder + Path.DirectorySeparatorChar;
            if (normalizedFullPath.StartsWith(
                    folderPrefix,
                    StringComparison.OrdinalIgnoreCase))
            {
                return normalizedFullPath.Substring(folderPrefix.Length);
            }

            return normalizedFullPath;
        }

        private static int GetTypeOrder(string type)
        {
            ArtifactDefinition definition = s_Definitions.FirstOrDefault(
                item => string.Equals(
                    item.Type,
                    type,
                    StringComparison.OrdinalIgnoreCase));
            return definition?.Order ?? int.MaxValue;
        }

        private static bool AreEquivalent(
            IList<DataFileInfo> left,
            IList<DataFileInfo> right)
        {
            if (ReferenceEquals(left, right))
            {
                return true;
            }

            if (left == null || right == null || left.Count != right.Count)
            {
                return false;
            }

            for (int index = 0; index < left.Count; index++)
            {
                DataFileInfo leftItem = left[index];
                DataFileInfo rightItem = right[index];
                if (leftItem == null || rightItem == null ||
                    !string.Equals(
                        leftItem.Type,
                        rightItem.Type,
                        StringComparison.Ordinal) ||
                    !string.Equals(
                        leftItem.Path,
                        rightItem.Path,
                        StringComparison.Ordinal) ||
                    !string.Equals(
                        leftItem.Description,
                        rightItem.Description,
                        StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
