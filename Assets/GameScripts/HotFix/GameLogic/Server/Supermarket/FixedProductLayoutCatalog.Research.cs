using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace GameLogic
{
    public static partial class FixedProductLayoutCatalog
    {
        // Version 3 corrects the one authored yellow-bag support pose. Version 2
        // recordings remain replayable from their stored actual placements.
        // A/B/C are counterbalanced materials, NOT an assumed difficulty gradient.
        public const int ResearchLayoutVersion = 3;
        public const int ResearchRoundsPerMaterial = 3;
        private const int ResearchInternalSwapBudget = 2;

        // Append-only order [A1,A2,B1,B2,C1,C2,A3,B3,C3; bottom-to-top row].
        // Preserve the released six row shifts AND internal-swap seeds exactly.
        // Round 2 is round 1 + 2 racks; round 3 is round 1 + 1 rack (mod 4).
        // Thus every display group occupies three different same-height cells
        // within each material. LayoutVersion 3 still denotes the same safety pose.
        private static readonly int[,] ResearchRackShifts =
        {
            { 1, 2, 3, 1, 2 }, { 3, 0, 1, 3, 0 },
            { 2, 3, 0, 2, 3 }, { 0, 1, 2, 0, 1 },
            { 3, 1, 2, 3, 1 }, { 1, 3, 0, 1, 3 },
            { 2, 3, 0, 2, 3 }, { 3, 0, 1, 3, 0 }, { 0, 2, 3, 0, 2 }
        };

        // Reviewed units cover every baseline ID once. All copies of each SKU
        // remain together, including front/back rows and vertical stacks.
        // This is placement metadata only; there is no runtime parenting/joint,
        // collider, Rigidbody, camera, shader or prefab-scale modification.
        private static readonly int[][] ResearchDisplayGroups =
        {
            new[] { 1, 2, 3, 4 }, // AdGai
            new[] { 5, 6, 7, 8 }, // Aoliao_nailao: two front/back stacks
            new[] { 9, 10, 11, 12 }, // Aoliao_shengri
            new[] { 13, 14, 15, 16 }, // Aoliao_yuanwei
            new[] { 17, 18 }, new[] { 19, 20 }, new[] { 21, 22 },
            new[] { 23, 24 }, new[] { 25, 26 }, // BaiChun flavours
            new[] { 27, 28, 29, 30 }, // Baishi
            new[] { 31, 32 }, new[] { 33, 34 }, new[] { 35, 36 },
            new[] { 37, 38 }, // Baixiang stacks
            new[] { 39, 40, 41, 42, 43, 44 }, // BingHongCha
            new[] { 45, 46, 47, 48, 49, 50 }, // BingTangXueLi
            new[] { 51, 52, 53, 54 }, new[] { 55, 56, 57, 58 },
            new[] { 59, 60, 61, 62 }, // DaJiao flavours
            new[] { 63, 64, 65, 66 }, new[] { 67, 68, 69, 70 },
            new[] { 71, 72, 73, 74 }, // DongFang flavours
            new[] { 75, 76, 77, 78 }, new[] { 79, 80, 81, 82 },
            new[] { 83, 84, 85, 86 }, new[] { 87, 88, 89, 90 },
            new[] { 91, 92 }, new[] { 93, 94 }, new[] { 95, 96 },
            new[] { 97, 98, 99, 100 }, // HongNiu
            new[] { 101, 102, 103, 104 }, new[] { 105, 106, 107, 108 },
            new[] { 109, 110, 111, 112 }, new[] { 113, 114, 115, 116 },
            new[] { 117, 118 }, new[] { 119, 120 }, new[] { 121, 122 },
            new[] { 123, 124 }, new[] { 125, 126 },
            new[] { 127, 128 }, new[] { 129, 130 }, new[] { 131, 132 },
            new[] { 133, 134, 135, 136 }, new[] { 137, 138, 139, 140 },
            new[] { 141, 142, 143, 144 },
            new[] { 145, 146 }, new[] { 147, 148 }, new[] { 149, 150 },
            new[] { 151, 152, 153, 154 }, new[] { 155, 156, 157, 158 },
            new[] { 159, 160, 161, 162 },
            new[] { 163, 164, 165, 166, 167, 168 },
            new[] { 169, 170 }, new[] { 171, 172 }, new[] { 173, 174 },
            new[] { 175, 176 },
            new[] { 177, 178 }, new[] { 179, 180 }, new[] { 181, 182 },
            new[] { 183, 184 }, // Tangdaren stacks
            new[] { 185, 186, 187, 188 },
            new[] { 189, 190, 191, 192, 193, 194 },
            new[] { 195, 196, 197, 198 }, new[] { 199, 200, 201, 202 },
            new[] { 203, 204, 205, 206 }
        };

        /// <summary>Independent copy for authoring and regression audits.</summary>
        public static int[][] GetResearchDisplayGroups()
        {
            return ResearchDisplayGroups.Select(group => (int[])group.Clone()).ToArray();
        }

        public static bool TryBuildResearch(string materialSet, int round,
            Dictionary<int, cfg.ObjBase> configs, out Snapshot snapshot, out string error)
        {
            snapshot = null;
            materialSet = (materialSet ?? string.Empty).Trim().ToUpperInvariant();
            if ((materialSet != "A" && materialSet != "B" && materialSet != "C")
                || round < 1 || round > ResearchRoundsPerMaterial)
            {
                error = "Choose material A, B or C and round 1, 2 or 3.";
                return false;
            }
            if (!TryCreateCells(configs, out Cell[] cells, out error)
                || !TryApplyResearchDisplayGroups(configs, cells, out error)) return false;

            int materialIndex = materialSet[0] - 'A';
            int layoutIndex = round == 3 ? 6 + materialIndex : materialIndex * 2 + round - 1;
            var placements = new Dictionary<int, Placement>(configs.Count);
            for (int source = 0; source < cells.Length; source++)
            {
                Cell cell = cells[source];
                int column = source / 5, row = source % 5;
                int target = ((column + ResearchRackShifts[layoutIndex, row]) % 4) * 5 + row;
                // Same candidate rule/budget for all nine layouts. Unsafe swaps
                // are skipped; safety tolerances are never relaxed to force a move.
                ApplySafeInternalSwaps(cell, 101 + layoutIndex, source, ResearchInternalSwapBudget);
                double dx = (double)ShelfAnchors[target / 5].x - ShelfAnchors[column].x;
                double dz = (double)ShelfAnchors[target / 5].z - ShelfAnchors[column].z;
                foreach (Stack group in cell.Stacks)
                {
                    int displayGroupId = group.Items.Min(item => item.Id);
                    foreach (Item item in group.Items)
                    {
                        placements.Add(item.Id, new Placement
                        {
                            Position = new Vector3((float)((double)item.Position.x + group.Shift.x + dx),
                                item.Position.y, (float)((double)item.Position.z + group.Shift.z + dz)),
                            Rotation = item.Rotation, SourceCell = source, TargetCell = target,
                            StackGroup = displayGroupId
                        });
                    }
                }
            }
            snapshot = MakeSnapshot(materialSet + round.ToString(CultureInfo.InvariantCulture),
                "research", round, configs, placements, ResearchLayoutVersion);
            error = string.Empty;
            return true;
        }

        private static bool TryApplyResearchDisplayGroups(Dictionary<int, cfg.ObjBase> configs,
            Cell[] cells, out string error)
        {
            var items = cells.SelectMany(cell => cell.Items).ToDictionary(item => item.Id);
            var seen = new HashSet<int>();
            foreach (Cell cell in cells) cell.Stacks.Clear();
            foreach (int[] ids in ResearchDisplayGroups)
            {
                if (ids.Length == 0 || ids.Any(id => !items.ContainsKey(id) || !seen.Add(id)))
                {
                    error = "Research display groups contain a missing or duplicate product.";
                    return false;
                }
                int cellIndex = CellIndex(items[ids[0]].Position);
                string prefab = configs[ids[0]].PrefabPath;
                if (ids.Any(id => CellIndex(items[id].Position) != cellIndex || configs[id].PrefabPath != prefab))
                {
                    error = "Research display group no longer matches its authored SKU and shelf.";
                    return false;
                }
                var group = new Stack();
                foreach (int id in ids) group.Items.Add(items[id]);
                // Explicit double accumulation fixes anchors across Mono/.NET.
                group.Anchor = new Vector3((float)(group.Items.Sum(item => (double)item.Position.x) / ids.Length),
                    0, (float)(group.Items.Sum(item => (double)item.Position.z) / ids.Length));
                cells[cellIndex].Stacks.Add(group);
            }
            if (seen.Count != configs.Count)
            {
                error = "Research display groups do not cover the complete inventory.";
                return false;
            }
            error = string.Empty;
            return true;
        }
    }
}
