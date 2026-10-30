using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace GameLogic
{
    public static partial class FixedProductLayoutCatalog
    {
        /// <summary>
        /// Frozen four-layout catalogue for the V4 study.  The existing A/B/C
        /// catalogue remains available for Legacy recordings.  V4 deliberately
        /// does not call ApplySafeInternalSwaps: only whole display groups move
        /// between equivalent cells at the same height.
        /// </summary>
        public const int StudyLayoutVersion = 4;
        public const int StudyRoundCount = 4;

        // Rows are bottom-to-top (the Cell index is column * 5 + row).  A value
        // is a same-height rack shift and is applied equally to every source rack.
        // Each row is therefore a bijection of the four equivalent racks.
        private static readonly int[,] StudyRackShifts =
        {
            { 0, 0, 0, 0, 0 },
            { 1, 2, 3, 1, 2 },
            { 2, 3, 0, 2, 3 },
            { 3, 1, 2, 3, 1 }
        };

        public static bool IsKnownStudyLayout(string layoutId)
        {
            return ResearchStudyV4Rules.IsKnownLayout(layoutId);
        }

        public static bool TryBuildStudyV4(string group, int startConfig, int round,
            Dictionary<int, cfg.ObjBase> configs, out Snapshot snapshot, out string error)
        {
            snapshot = null;
            string layoutId = ResearchStudyV4Rules.GetLayoutId(group, startConfig, round);
            if (string.IsNullOrEmpty(layoutId))
            {
                error = "Choose group F/G, start configuration 1-4 and round 1-4.";
                return false;
            }
            if (configs == null || configs.Count == 0)
            {
                error = "The active scene has no product configuration.";
                return false;
            }
            if (!TryCreateCells(configs, out Cell[] cells, out error)
                || !TryApplyResearchDisplayGroups(configs, cells, out error)) return false;

            int layoutIndex = layoutId[1] - '1';
            var placements = new Dictionary<int, Placement>(configs.Count);
            for (int source = 0; source < cells.Length; source++)
            {
                Cell cell = cells[source];
                int column = source / 5;
                int row = source % 5;
                int target = ((column + StudyRackShifts[layoutIndex, row]) % 4) * 5 + row;
                double dx = (double)ShelfAnchors[target / 5].x - ShelfAnchors[column].x;
                double dz = (double)ShelfAnchors[target / 5].z - ShelfAnchors[column].z;
                foreach (Stack groupItems in cell.Stacks)
                {
                    int displayGroupId = groupItems.Items.Min(item => item.Id);
                    foreach (Item item in groupItems.Items)
                    {
                        placements.Add(item.Id, new Placement
                        {
                            Position = new Vector3((float)((double)item.Position.x + groupItems.Shift.x + dx),
                                item.Position.y,
                                (float)((double)item.Position.z + groupItems.Shift.z + dz)),
                            Rotation = item.Rotation,
                            SourceCell = source,
                            TargetCell = target,
                            StackGroup = displayGroupId
                        });
                    }
                }
            }

            snapshot = MakeSnapshot(layoutId, "study-v4-" + ResearchStudyV4Rules.NormalizeGroup(group),
                round, configs, placements, StudyLayoutVersion);
            error = string.Empty;
            return true;
        }

        /// <summary>Convenience overload for callers that already resolved L1-L4.</summary>
        public static bool TryBuildStudyV4(string layoutId, Dictionary<int, cfg.ObjBase> configs,
            out Snapshot snapshot, out string error)
        {
            snapshot = null;
            if (!ResearchStudyV4Rules.IsKnownLayout(layoutId))
            {
                error = "Unknown V4 study layout: " + layoutId;
                return false;
            }
            int layoutIndex = layoutId[1] - '1';
            if (configs == null || configs.Count == 0)
            {
                error = "The active scene has no product configuration.";
                return false;
            }
            if (!TryCreateCells(configs, out Cell[] cells, out error)
                || !TryApplyResearchDisplayGroups(configs, cells, out error)) return false;

            var placements = new Dictionary<int, Placement>(configs.Count);
            for (int source = 0; source < cells.Length; source++)
            {
                Cell cell = cells[source];
                int column = source / 5;
                int row = source % 5;
                int target = ((column + StudyRackShifts[layoutIndex, row]) % 4) * 5 + row;
                double dx = (double)ShelfAnchors[target / 5].x - ShelfAnchors[column].x;
                double dz = (double)ShelfAnchors[target / 5].z - ShelfAnchors[column].z;
                foreach (Stack groupItems in cell.Stacks)
                {
                    int displayGroupId = groupItems.Items.Min(item => item.Id);
                    foreach (Item item in groupItems.Items)
                    {
                        placements.Add(item.Id, new Placement
                        {
                            Position = new Vector3((float)((double)item.Position.x + groupItems.Shift.x + dx),
                                item.Position.y,
                                (float)((double)item.Position.z + groupItems.Shift.z + dz)),
                            Rotation = item.Rotation,
                            SourceCell = source,
                            TargetCell = target,
                            StackGroup = displayGroupId
                        });
                    }
                }
            }
            snapshot = MakeSnapshot(layoutId, "study-v4", layoutIndex + 1, configs, placements,
                StudyLayoutVersion);
            error = string.Empty;
            return true;
        }
    }
}
