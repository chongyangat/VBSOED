using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace GameLogic
{
    /// <summary>
    /// Versioned supermarket pilot conditions. All decisions run on the PC once,
    /// against the authored baseline; clients receive the resulting placements.
    /// This class never accesses or changes a Rigidbody, Collider, camera or scale.
    /// S/M/H describe spatial rearrangement, not validated psychometric difficulty.
    /// </summary>
    public static partial class FixedProductLayoutCatalog
    {
        public const int LayoutVersion = 1;
        public const int LayoutsPerDifficulty = 3;
        private const float StackTolerance = 0.01f;
        private const float ContactTolerance = 0.0001f;

        public sealed class Placement
        {
            public Vector3 Position;
            public Vector3 Rotation;
            public int SourceCell;
            public int TargetCell;
            public int StackGroup;
        }

        public sealed class Snapshot
        {
            public string LayoutId;
            public string Difficulty;
            public int LayoutNumber;
            public int LayoutVersion;
            public string BaselineSignature;
            public string LayoutHash;
            public Dictionary<int, Placement> Placements;
        }

        private sealed class Item
        {
            public int Id;
            public Vector3 Position;
            public Vector3 Rotation;
            public Vector3 Min;
            public Vector3 Max;
        }

        private sealed class Stack
        {
            public readonly List<Item> Items = new List<Item>();
            public Vector3 Anchor;
            public Vector3 Shift;
        }

        private sealed class Cell
        {
            public readonly List<Stack> Stacks = new List<Stack>();
            public readonly List<Item> Items = new List<Item>();
            public Vector3 Min;
            public Vector3 Max;
            public Vector3 SupportMin;
            public Vector3 SupportMax;
        }

        public static bool TryBuild(string difficulty, int number,
            Dictionary<int, cfg.ObjBase> configs, out Snapshot snapshot, out string error)
        {
            snapshot = null;
            difficulty = (difficulty ?? string.Empty).Trim().ToUpperInvariant();
            if ((difficulty != "S" && difficulty != "M" && difficulty != "H")
                || number < 1 || number > LayoutsPerDifficulty)
            {
                error = "Choose S, M or H and layout number 1, 2 or 3.";
                return false;
            }
            if (!TryCreateCells(configs, out Cell[] cells, out error)) return false;

            var placements = new Dictionary<int, Placement>(configs.Count);
            for (int source = 0; source < cells.Length; source++)
            {
                Cell cell = cells[source];
                int column = source / 5;
                int row = source % 5;
                // S retains all cells; M rotates all four racks together; H uses
                // independent row permutations. None changes the support height.
                int shift = difficulty == "S" ? 0 : difficulty == "M" ? number : (number + row) % 4;
                int target = ((column + shift) % 4) * 5 + row;
                int swapBudget = difficulty == "S" ? 1 : difficulty == "M" ? 2 : 5;
                ApplySafeInternalSwaps(cell, number, source, swapBudget);
                // The authored rack spacings are 0.709/0.701/0.703 m, with
                // millimetre depth offsets. Use measured board centers, not a
                // rounded 0.7 m grid, so edge products retain their support.
                double dx = (double)ShelfAnchors[target / 5].x - ShelfAnchors[column].x;
                double dz = (double)ShelfAnchors[target / 5].z - ShelfAnchors[column].z;
                for (int stackIndex = 0; stackIndex < cell.Stacks.Count; stackIndex++)
                {
                    Stack stack = cell.Stacks[stackIndex];
                    foreach (Item item in stack.Items)
                    {
                        placements.Add(item.Id, new Placement
                        {
                            // Explicitly preserve each source pivot's Y. Averaging
                            // source/target pivots made bags float and stacks sink.
                            // Mono and modern .NET may retain a different float
                            // intermediate for a three-term sum. Compute in
                            // explicit double, then round once when storing the
                            // final Vector3; Y/rotation remain their original bits.
                            Position = new Vector3((float)((double)item.Position.x + stack.Shift.x + dx),
                                item.Position.y, (float)((double)item.Position.z + stack.Shift.z + dz)),
                            Rotation = item.Rotation,
                            SourceCell = source,
                            TargetCell = target,
                            StackGroup = stackIndex
                        });
                    }
                }
            }
            snapshot = MakeSnapshot(difficulty + number.ToString(CultureInfo.InvariantCulture),
                difficulty, number, configs, placements);
            error = string.Empty;
            return true;
        }

        public static bool TryBuildOriginal(Dictionary<int, cfg.ObjBase> configs,
            out Snapshot snapshot, out string error)
        {
            snapshot = null;
            if (configs == null || configs.Count == 0)
            {
                error = "The active scene has no product configuration.";
                return false;
            }
            var placements = new Dictionary<int, Placement>(configs.Count);
            foreach (var pair in configs.OrderBy(entry => entry.Key))
            {
                if (pair.Value == null || !IsFinite(ToVector(pair.Value.Position))
                    || !IsFinite(ToVector(pair.Value.Rotation)))
                {
                    error = "The original product configuration contains an invalid transform.";
                    return false;
                }
                Vector3 position = ToVector(pair.Value.Position);
                int cell = CellIndex(position);
                placements.Add(pair.Key, new Placement
                {
                    Position = position, Rotation = ToVector(pair.Value.Rotation),
                    SourceCell = cell, TargetCell = cell, StackGroup = -1
                });
            }
            snapshot = MakeSnapshot("ORIGINAL", string.Empty, 0, configs, placements);
            error = string.Empty;
            return true;
        }

        private static bool TryCreateCells(Dictionary<int, cfg.ObjBase> configs,
            out Cell[] cells, out string error)
        {
            cells = null;
            if (configs == null || configs.Count != GeometryRows.GetLength(0)
                || ComputeBaselineSignature(configs) != ReviewedBaselineSignature)
            {
                error = "Product configuration differs from the reviewed layout baseline. Re-author and validate the catalog before loading.";
                return false;
            }
            cells = Enumerable.Range(0, 20).Select(_ => new Cell()).ToArray();
            for (int index = 0; index < GeometryRows.GetLength(0); index++)
            {
                int id = (int)GeometryRows[index, 0];
                cfg.ObjBase config = configs[id];
                var item = new Item
                {
                    Id = id, Position = ToVector(config.Position), Rotation = ToVector(config.Rotation),
                    Min = new Vector3(GeometryRows[index, 1], GeometryRows[index, 2], GeometryRows[index, 3]),
                    Max = new Vector3(GeometryRows[index, 4], GeometryRows[index, 5], GeometryRows[index, 6])
                };
                Cell cell = cells[CellIndex(item.Position)];
                cell.Items.Add(item);
                Stack stack = cell.Stacks.FirstOrDefault(group =>
                    Math.Abs(group.Anchor.x - item.Position.x) <= StackTolerance
                    && Math.Abs(group.Anchor.z - item.Position.z) <= StackTolerance);
                if (stack == null)
                {
                    stack = new Stack { Anchor = item.Position };
                    cell.Stacks.Add(stack);
                }
                stack.Items.Add(item);
            }
            for (int index = 0; index < cells.Length; index++)
            {
                Cell cell = cells[index];
                if (cell.Items.Count == 0)
                {
                    error = "Fixed layouts require four racks with five nonempty cells each.";
                    return false;
                }
                cell.Min = new Vector3(cell.Items.Min(p => p.Position.x + p.Min.x),
                    cell.Items.Min(p => p.Position.y + p.Min.y), cell.Items.Min(p => p.Position.z + p.Min.z));
                cell.Max = new Vector3(cell.Items.Max(p => p.Position.x + p.Max.x),
                    cell.Items.Max(p => p.Position.y + p.Max.y), cell.Items.Max(p => p.Position.z + p.Max.z));
                cell.SupportMin = new Vector3(SupportRows[index, 0], 0, SupportRows[index, 1]);
                cell.SupportMax = new Vector3(SupportRows[index, 2], 0, SupportRows[index, 3]);
            }
            error = string.Empty;
            return true;
        }

        private static void ApplySafeInternalSwaps(Cell cell, int number, int cellIndex, int budget)
        {
            // Explicit integer ranking avoids System.Random/version/platform drift.
            var candidates = new List<Tuple<int, int, uint>>();
            for (int a = 0; a < cell.Stacks.Count; a++)
                for (int b = a + 1; b < cell.Stacks.Count; b++)
                    candidates.Add(Tuple.Create(a, b, Rank(a, b, number, cellIndex)));
            candidates.Sort((a, b) => a.Item3 != b.Item3 ? a.Item3.CompareTo(b.Item3)
                : a.Item1 != b.Item1 ? a.Item1.CompareTo(b.Item1) : a.Item2.CompareTo(b.Item2));
            var used = new HashSet<int>();
            foreach (var candidate in candidates)
            {
                if (used.Contains(candidate.Item1) || used.Contains(candidate.Item2)) continue;
                Stack a = cell.Stacks[candidate.Item1], b = cell.Stacks[candidate.Item2];
                Vector3 delta = new Vector3(b.Anchor.x - a.Anchor.x, 0, b.Anchor.z - a.Anchor.z);
                a.Shift = delta;
                b.Shift = new Vector3(-delta.x, 0, -delta.z);
                if (!IsCellSafe(cell))
                {
                    a.Shift = b.Shift = new Vector3();
                    continue;
                }
                used.Add(candidate.Item1); used.Add(candidate.Item2);
                if (--budget == 0) break;
            }
        }

        private static uint Rank(int a, int b, int number, int cell)
        {
            unchecked
            {
                uint value = (uint)((a + 1) * 73856093 ^ (b + 1) * 19349663 ^ number * 83492791 ^ cell * 486187739);
                value ^= value >> 16; value *= 0x7feb352d; value ^= value >> 15;
                value *= 0x846ca68b; return value ^ (value >> 16);
            }
        }

        private static bool IsCellSafe(Cell cell)
        {
            var shifts = new Dictionary<int, Vector3>();
            foreach (Stack stack in cell.Stacks)
                foreach (Item item in stack.Items) shifts.Add(item.Id, stack.Shift);
            foreach (Item item in cell.Items)
            {
                Vector3 shift = shifts[item.Id];
                if (item.Position.x + item.Min.x + shift.x < cell.Min.x - ContactTolerance
                    || item.Position.x + item.Max.x + shift.x > cell.Max.x + ContactTolerance
                    || item.Position.z + item.Min.z + shift.z < cell.Min.z - ContactTolerance
                    || item.Position.z + item.Max.z + shift.z > cell.Max.z + ContactTolerance) return false;
                // Do not increase any item's authored overhang beyond a board
                // edge. Some original meshes already overhang by millimetres.
                if (item.Position.x + item.Min.x + shift.x < Math.Min(cell.SupportMin.x, item.Position.x + item.Min.x) - ContactTolerance
                    || item.Position.x + item.Max.x + shift.x > Math.Max(cell.SupportMax.x, item.Position.x + item.Max.x) + ContactTolerance
                    || item.Position.z + item.Min.z + shift.z < Math.Min(cell.SupportMin.z, item.Position.z + item.Min.z) - ContactTolerance
                    || item.Position.z + item.Max.z + shift.z > Math.Max(cell.SupportMax.z, item.Position.z + item.Max.z) + ContactTolerance) return false;
            }
            for (int a = 0; a < cell.Items.Count; a++)
            {
                for (int b = a + 1; b < cell.Items.Count; b++)
                {
                    Item left = cell.Items[a], right = cell.Items[b];
                    Vector3 l = shifts[left.Id], r = shifts[right.Id];
                    if (Math.Abs(l.x - r.x) < ContactTolerance && Math.Abs(l.z - r.z) < ContactTolerance) continue;
                    // Existing touching/overlapping bounds (e.g. stack contact)
                    // may remain, but no pair may gain new AABB penetration.
                    float before = OverlapVolume(left, right, new Vector3(), new Vector3());
                    float after = OverlapVolume(left, right, l, r);
                    if (after > before + 0.000000001f) return false;
                }
            }
            return true;
        }

        private static float OverlapVolume(Item a, Item b, Vector3 da, Vector3 db)
        {
            float x = Math.Min(a.Position.x + a.Max.x + da.x, b.Position.x + b.Max.x + db.x)
                - Math.Max(a.Position.x + a.Min.x + da.x, b.Position.x + b.Min.x + db.x);
            float y = Math.Min(a.Position.y + a.Max.y, b.Position.y + b.Max.y)
                - Math.Max(a.Position.y + a.Min.y, b.Position.y + b.Min.y);
            float z = Math.Min(a.Position.z + a.Max.z + da.z, b.Position.z + b.Max.z + db.z)
                - Math.Max(a.Position.z + a.Min.z + da.z, b.Position.z + b.Min.z + db.z);
            return Math.Max(0, x - ContactTolerance) * Math.Max(0, y - ContactTolerance) * Math.Max(0, z - ContactTolerance);
        }

        private static Snapshot MakeSnapshot(string id, string difficulty, int number,
            Dictionary<int, cfg.ObjBase> configs, Dictionary<int, Placement> placements)
        {
            return new Snapshot { LayoutId = id, Difficulty = difficulty, LayoutNumber = number,
                LayoutVersion = LayoutVersion, BaselineSignature = ComputeBaselineSignature(configs),
                LayoutHash = ComputeLayoutHash(placements), Placements = placements };
        }

        public static string ComputeBaselineSignature(Dictionary<int, cfg.ObjBase> configs)
        {
            if (configs == null || configs.Any(pair => pair.Value == null)) return string.Empty;
            var text = new StringBuilder();
            foreach (var pair in configs.OrderBy(entry => entry.Key))
            {
                text.Append(pair.Key.ToString(CultureInfo.InvariantCulture)).Append('|')
                    .Append(pair.Value.Name).Append('|').Append(pair.Value.PrefabPath).Append('|');
                AppendVector(text, ToVector(pair.Value.Position)); text.Append('|');
                AppendVector(text, ToVector(pair.Value.Rotation)); text.Append('\n');
            }
            return Hash(text.ToString());
        }

        public static string ComputeLayoutHash(Dictionary<int, Placement> placements)
        {
            var text = new StringBuilder();
            foreach (var pair in placements.OrderBy(entry => entry.Key))
            {
                text.Append(pair.Key.ToString(CultureInfo.InvariantCulture)).Append('|');
                AppendVector(text, pair.Value.Position); text.Append('|');
                AppendVector(text, pair.Value.Rotation); text.Append('\n');
            }
            return Hash(text.ToString());
        }

        private static void AppendVector(StringBuilder text, Vector3 value)
        {
            text.Append(FloatBits(value.x)).Append('|').Append(FloatBits(value.y)).Append('|').Append(FloatBits(value.z));
        }
        private static string FloatBits(float value) => BitConverter.ToInt32(BitConverter.GetBytes(value), 0).ToString("x8", CultureInfo.InvariantCulture);
        private static string Hash(string text)
        {
            using (var sha = SHA256.Create())
                return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(text)).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        }
        private static Vector3 ToVector(cfg.vector3 value) => new Vector3(value.X, value.Y, value.Z);
        private static bool IsFinite(Vector3 value) => !float.IsNaN(value.x) && !float.IsInfinity(value.x)
            && !float.IsNaN(value.y) && !float.IsInfinity(value.y) && !float.IsNaN(value.z) && !float.IsInfinity(value.z);
        private static int CellIndex(Vector3 p)
        {
            int column = p.x < -0.7f ? 0 : p.x < 0 ? 1 : p.x < 0.7f ? 2 : 3;
            int row = p.y < 0.3f ? 0 : p.y < 0.7f ? 1 : p.y < 1 ? 2 : p.y < 1.4f ? 3 : 4;
            return column * 5 + row;
        }

        // BEGIN REVIEWED GEOMETRY: generated by Tools/FixedProductLayoutSmoke.
        public const string ReviewedBaselineSignature = "7ccee762b8e418d23e98cade197f1b91c31abecf5a4321055678d8d75f1e3df0";
        public const string ReviewedGeometrySignature = "3f27bc7c43f1396ccb1fa2176738fb777985e3b2b003ef28bb07d17aed5fa5b2";
        private static readonly float[,] GeometryRows =
        {
            { 1, -0.0297258981f, -0.00111747219f, -0.0297254249f, 0.0297250506f, 0.167959228f, 0.0297254398f },
            { 2, -0.0292622484f, -0.00111747219f, -0.0292617809f, 0.0292613991f, 0.167959228f, 0.0292617809f },
            { 3, -0.0292622484f, -0.00111747219f, -0.0292617809f, 0.0292613991f, 0.167959228f, 0.0292617809f },
            { 4, -0.0292622484f, -0.00111747219f, -0.0292617809f, 0.0292613991f, 0.167959228f, 0.0292617809f },
            { 5, -0.0978452191f, 0.000305527006f, -0.0234391242f, 0.097845152f, 0.0471182726f, 0.0235159695f },
            { 6, -0.0978452191f, 0.000305527006f, -0.0234391242f, 0.097845152f, 0.0471182726f, 0.0235159695f },
            { 7, -0.0978452191f, 0.000305527006f, -0.0234391242f, 0.097845152f, 0.0471182726f, 0.0235159695f },
            { 8, -0.0978452191f, 0.000305527006f, -0.0234391242f, 0.097845152f, 0.0471182726f, 0.0235159695f },
            { 9, -0.0978452191f, 0.000305527006f, -0.0234391242f, 0.097845152f, 0.0471182726f, 0.0235159695f },
            { 10, -0.0978452191f, 0.000305527006f, -0.0234391242f, 0.097845152f, 0.0471182726f, 0.0235159695f },
            { 11, -0.0978452191f, 0.000305527006f, -0.0234391242f, 0.097845152f, 0.0471182726f, 0.0235159695f },
            { 12, -0.0978452191f, 0.000305527006f, -0.0234391242f, 0.097845152f, 0.0471182726f, 0.0235159695f },
            { 13, -0.0978452191f, 0.000305527006f, -0.0234391242f, 0.097845152f, 0.0471182726f, 0.0235159695f },
            { 14, -0.0978452191f, 0.000305527006f, -0.0234391242f, 0.097845152f, 0.0471182726f, 0.0235159695f },
            { 15, -0.0978452191f, 0.000305527006f, -0.0234391242f, 0.097845152f, 0.0471182726f, 0.0235159695f },
            { 16, -0.0978452191f, 0.000305527006f, -0.0234391242f, 0.097845152f, 0.0471182726f, 0.0235159695f },
            { 17, -0.0477251261f, 0.000509815989f, -0.0131529095f, 0.0477251485f, 0.154309198f, 0.0131529095f },
            { 18, -0.0477251261f, 0.000509815989f, -0.0131529095f, 0.0477251485f, 0.154309198f, 0.0131529095f },
            { 19, -0.0477251261f, 0.000509815989f, -0.0131529095f, 0.0477251485f, 0.154309198f, 0.0131529095f },
            { 20, -0.0477251261f, 0.000509815989f, -0.0131529095f, 0.0477251485f, 0.154309198f, 0.0131529095f },
            { 21, -0.0477251261f, 0.000509815989f, -0.0131529095f, 0.0477251485f, 0.154309198f, 0.0131529095f },
            { 22, -0.0477251261f, 0.000509815989f, -0.0131529095f, 0.0477251485f, 0.154309198f, 0.0131529095f },
            { 23, -0.0477251261f, 0.000509815989f, -0.0131529095f, 0.0477251485f, 0.154309198f, 0.0131529095f },
            { 24, -0.0477251261f, 0.000509815989f, -0.0131529095f, 0.0477251485f, 0.154309198f, 0.0131529095f },
            { 25, -0.0477251261f, 0.000509815989f, -0.0131529095f, 0.0477251485f, 0.154309198f, 0.0131529095f },
            { 26, -0.0477251261f, 0.000509815989f, -0.0131529095f, 0.0477251485f, 0.154309198f, 0.0131529095f },
            { 27, -0.0262241121f, 7.67403035e-05f, -0.0262241196f, 0.0258047692f, 0.146595851f, 0.0262237974f },
            { 28, -0.0262241121f, 7.67403035e-05f, -0.0262241196f, 0.0258047692f, 0.146595851f, 0.0262237974f },
            { 29, -0.0262241121f, 7.67403035e-05f, -0.0262241196f, 0.0258047692f, 0.146595851f, 0.0262237974f },
            { 30, -0.0262241121f, 7.67403035e-05f, -0.0262241196f, 0.0258047692f, 0.146595851f, 0.0262237974f },
            { 31, -0.0659593865f, 0.000261689391f, -0.0659931526f, 0.0701971874f, 0.104769573f, 0.0662398785f },
            { 32, -0.0659593865f, 0.000261689391f, -0.0659931526f, 0.0701971874f, 0.104769573f, 0.0662398785f },
            { 33, -0.0659593865f, 0.000261689391f, -0.0659931526f, 0.0701971874f, 0.104769573f, 0.0662398785f },
            { 34, -0.0659593865f, 0.000261689391f, -0.0659931526f, 0.0701971874f, 0.104769573f, 0.0662398785f },
            { 35, -0.0659593865f, 0.000261689391f, -0.0659931526f, 0.0701971874f, 0.104769573f, 0.0662398785f },
            { 36, -0.0659593865f, 0.000261689391f, -0.0659931526f, 0.0701971874f, 0.104769573f, 0.0662398785f },
            { 37, -0.0659593865f, 0.000261689391f, -0.0659931526f, 0.0701971874f, 0.104769573f, 0.0662398785f },
            { 38, -0.0659593865f, 0.000261689391f, -0.0659931526f, 0.0701971874f, 0.104769573f, 0.0662398785f },
            { 39, -0.0325183459f, -4.73406071e-05f, -0.0219612457f, 0.0325183459f, 0.153666794f, 0.0219612457f },
            { 40, -0.0325183459f, -4.73406071e-05f, -0.0219612457f, 0.0325183459f, 0.153666794f, 0.0219612457f },
            { 41, -0.0325183459f, -4.73406071e-05f, -0.0219612457f, 0.0325183459f, 0.153666794f, 0.0219612457f },
            { 42, -0.0325183459f, -4.73406071e-05f, -0.0219612457f, 0.0325183459f, 0.153666794f, 0.0219612457f },
            { 43, -0.0325183459f, -4.73406071e-05f, -0.0219612457f, 0.0325183459f, 0.153666794f, 0.0219612457f },
            { 44, -0.0325183459f, -4.73406071e-05f, -0.0219612457f, 0.0325183459f, 0.153666794f, 0.0219612457f },
            { 45, -0.0325183459f, -4.73406071e-05f, -0.0219612457f, 0.0325183459f, 0.153666794f, 0.0219612457f },
            { 46, -0.0325183459f, -4.73406071e-05f, -0.0219612457f, 0.0325183459f, 0.153666794f, 0.0219612457f },
            { 47, -0.0325183459f, -4.73406071e-05f, -0.0219612457f, 0.0325183459f, 0.153666794f, 0.0219612457f },
            { 48, -0.0325183459f, -4.73406071e-05f, -0.0219612457f, 0.0325183459f, 0.153666794f, 0.0219612457f },
            { 49, -0.0325183459f, -4.73406071e-05f, -0.0219612457f, 0.0325183459f, 0.153666794f, 0.0219612457f },
            { 50, -0.0325183459f, -4.73406071e-05f, -0.0219612457f, 0.0325183459f, 0.153666794f, 0.0219612457f },
            { 51, -0.0358661041f, 0.000367160013f, -0.0358393863f, 0.03635782f, 0.297802061f, 0.0358397439f },
            { 52, -0.0358661041f, 0.000367160013f, -0.0358393863f, 0.03635782f, 0.297802061f, 0.0358397439f },
            { 53, -0.0358661041f, 0.000367160013f, -0.0358393863f, 0.03635782f, 0.297802061f, 0.0358397439f },
            { 54, -0.0358661041f, 0.000367160013f, -0.0358393863f, 0.03635782f, 0.297802061f, 0.0358397439f },
            { 55, -0.0384996943f, 0.000367160013f, -0.0384751037f, 0.0389899388f, 0.297802061f, 0.0385130905f },
            { 56, -0.0384996943f, 0.000367160013f, -0.0384751037f, 0.0389899388f, 0.297802061f, 0.0385130905f },
            { 57, -0.0384996943f, 0.000367160013f, -0.0384751037f, 0.0389899388f, 0.297802061f, 0.0385130905f },
            { 58, -0.0384996943f, 0.000367160013f, -0.0384751037f, 0.0389899388f, 0.297802061f, 0.0385130905f },
            { 59, -0.037247058f, 0.000367160013f, -0.0372214131f, 0.0377383791f, 0.297802061f, 0.0372411273f },
            { 60, -0.037247058f, 0.000367160013f, -0.0372214131f, 0.0377383791f, 0.297802061f, 0.0372411273f },
            { 61, -0.037247058f, 0.000367160013f, -0.0372214131f, 0.0377383791f, 0.297802061f, 0.0372411273f },
            { 62, -0.037247058f, 0.000367160013f, -0.0372214131f, 0.0377383791f, 0.297802061f, 0.0372411273f },
            { 63, -0.0281285848f, 0.000201029994f, -0.0286857113f, 0.0281376895f, 0.218700171f, 0.0287857708f },
            { 64, -0.0281285848f, 0.000201029994f, -0.0286857113f, 0.0281376895f, 0.218700171f, 0.0287857708f },
            { 65, -0.0281285848f, 0.000201029994f, -0.0286857113f, 0.0281376895f, 0.218700171f, 0.0287857708f },
            { 66, -0.0281285848f, 0.000201029994f, -0.0286857113f, 0.0281376895f, 0.218700171f, 0.0287857708f },
            { 67, -0.0276385993f, 0.000201029994f, -0.0282056183f, 0.0276459474f, 0.218700171f, 0.028305823f },
            { 68, -0.0276385993f, 0.000201029994f, -0.0282056183f, 0.0276459474f, 0.218700171f, 0.028305823f },
            { 69, -0.0276385993f, 0.000201029994f, -0.0282056183f, 0.0276459474f, 0.218700171f, 0.028305823f },
            { 70, -0.0276385993f, 0.000201029994f, -0.0282056183f, 0.0276459474f, 0.218700171f, 0.028305823f },
            { 71, -0.0276385993f, 0.000201029994f, -0.0282056183f, 0.0276459474f, 0.218700171f, 0.028305823f },
            { 72, -0.0276385993f, 0.000201029994f, -0.0282056183f, 0.0276459474f, 0.218700171f, 0.028305823f },
            { 73, -0.0276385993f, 0.000201029994f, -0.0282056183f, 0.0276459474f, 0.218700171f, 0.028305823f },
            { 74, -0.0276385993f, 0.000201029994f, -0.0282056183f, 0.0276459474f, 0.218700171f, 0.028305823f },
            { 75, -0.038572602f, 0.000153440007f, -0.0391467474f, 0.0385669582f, 0.215312257f, 0.0388126634f },
            { 76, -0.038572602f, 0.000153440007f, -0.0391467474f, 0.0385669582f, 0.215312257f, 0.0388126634f },
            { 77, -0.038572602f, 0.000153440007f, -0.0391467474f, 0.0385669582f, 0.215312257f, 0.0388126634f },
            { 78, -0.038572602f, 0.000153440007f, -0.0391467474f, 0.0385669582f, 0.215312257f, 0.0388126634f },
            { 79, -0.0277835224f, -0.000311343494f, -0.0280769262f, 0.0281972364f, 0.230459109f, 0.0278978907f },
            { 80, -0.0277835224f, -0.000311343494f, -0.0280769262f, 0.0281972364f, 0.230459109f, 0.0278978907f },
            { 81, -0.0277835224f, -0.000311343494f, -0.0280769262f, 0.0281972364f, 0.230459109f, 0.0278978907f },
            { 82, -0.0277835224f, -0.000311343494f, -0.0280769262f, 0.0281972364f, 0.230459109f, 0.0278978907f },
            { 83, -0.0261259675f, 7.67403035e-05f, -0.0261047892f, 0.0259978026f, 0.146595851f, 0.0261046849f },
            { 84, -0.0261259675f, 7.67403035e-05f, -0.0261047892f, 0.0259978026f, 0.146595851f, 0.0261046849f },
            { 85, -0.0261259675f, 7.67403035e-05f, -0.0261047892f, 0.0259978026f, 0.146595851f, 0.0261046849f },
            { 86, -0.0261259675f, 7.67403035e-05f, -0.0261047892f, 0.0259978026f, 0.146595851f, 0.0261046849f },
            { 87, -0.0376692861f, 3.14999997e-05f, -0.0378185287f, 0.0376691483f, 0.299218446f, 0.0371041074f },
            { 88, -0.0376692861f, 3.14999997e-05f, -0.0378185287f, 0.0376691483f, 0.299218446f, 0.0371041074f },
            { 89, -0.0376692861f, 3.14999997e-05f, -0.0378185287f, 0.0376691483f, 0.299218446f, 0.0371041074f },
            { 90, -0.0376692861f, 3.14999997e-05f, -0.0378185287f, 0.0376691483f, 0.299218446f, 0.0371041074f },
            { 91, -0.0626829639f, -0.000339501392f, -0.0322790183f, 0.062682949f, 0.255349517f, 0.0322790183f },
            { 92, -0.0626829639f, -0.000339501392f, -0.0322790183f, 0.062682949f, 0.255349517f, 0.0322790183f },
            { 93, -0.0626829639f, -0.000339501392f, -0.0322790183f, 0.062682949f, 0.255349517f, 0.0322790183f },
            { 94, -0.0626829639f, -0.000339501392f, -0.0322790183f, 0.062682949f, 0.255349517f, 0.0322790183f },
            { 95, -0.0626829639f, -0.000339501392f, -0.0322790183f, 0.062682949f, 0.255349517f, 0.0322790183f },
            { 96, -0.0626829639f, -0.000339501392f, -0.0322790183f, 0.062682949f, 0.255349517f, 0.0322790183f },
            { 97, -0.0367287435f, 0.000226364005f, -0.0369068459f, 0.0367153436f, 0.101909205f, 0.0367151871f },
            { 98, -0.0367287435f, 0.000226364005f, -0.0369068459f, 0.0367153436f, 0.101909205f, 0.0367151871f },
            { 99, -0.0367287435f, 0.000226364005f, -0.0369068459f, 0.0367153436f, 0.101909205f, 0.0367151871f },
            { 100, -0.0367287435f, 0.000226364005f, -0.0369068459f, 0.0367153436f, 0.101909205f, 0.0367151871f },
            { 101, -0.0259660911f, 7.67403035e-05f, -0.025966119f, 0.0260077715f, 0.146595851f, 0.0259301942f },
            { 102, -0.0259660911f, 7.67403035e-05f, -0.025966119f, 0.0260077715f, 0.146595851f, 0.0259301942f },
            { 103, -0.0259660911f, 7.67403035e-05f, -0.025966119f, 0.0260077715f, 0.146595851f, 0.0259301942f },
            { 104, -0.0259660911f, 7.67403035e-05f, -0.025966119f, 0.0260077715f, 0.146595851f, 0.0259301942f },
            { 105, -0.0334378369f, 0.000759967021f, -0.0332378969f, 0.0329520814f, 0.175964847f, 0.033417549f },
            { 106, -0.0334378369f, 0.000759967021f, -0.0332378969f, 0.0329520814f, 0.175964847f, 0.033417549f },
            { 107, -0.0334378369f, 0.000759967021f, -0.0332378969f, 0.0329520814f, 0.175964847f, 0.033417549f },
            { 108, -0.0334378369f, 0.000759967021f, -0.0332378969f, 0.0329520814f, 0.175964847f, 0.033417549f },
            { 109, -0.033125896f, -0.000122400001f, -0.0330411084f, 0.0330440439f, 0.231645644f, 0.0331240892f },
            { 110, -0.033125896f, -0.000122400001f, -0.0330411084f, 0.0330440439f, 0.231645644f, 0.0331240892f },
            { 111, -0.033125896f, -0.000122400001f, -0.0330411084f, 0.0330440439f, 0.231645644f, 0.0331240892f },
            { 112, -0.033125896f, -0.000122400001f, -0.0330411084f, 0.0330440439f, 0.231645644f, 0.0331240892f },
            { 113, -0.0392338596f, 2.7344e-05f, -0.0392472558f, 0.0392473377f, 0.251404554f, 0.0392467901f },
            { 114, -0.0392338596f, 2.7344e-05f, -0.0392472558f, 0.0392473377f, 0.251404554f, 0.0392467901f },
            { 115, -0.0392338596f, 2.7344e-05f, -0.0392472558f, 0.0392473377f, 0.251404554f, 0.0392467901f },
            { 116, -0.0392338596f, 2.7344e-05f, -0.0392472558f, 0.0392473377f, 0.251404554f, 0.0392467901f },
            { 117, -0.0499323979f, 0.000100184079f, -0.0485966578f, 0.0511385202f, 0.240286112f, 0.0545323156f },
            { 118, -0.0499323979f, 0.000100184079f, -0.0485966578f, 0.0511385202f, 0.240286112f, 0.0545323156f },
            { 119, -0.0499323979f, 0.000100184079f, -0.0485966578f, 0.0511385202f, 0.240286112f, 0.0545323156f },
            { 120, -0.0499323979f, 0.000100184079f, -0.0485966578f, 0.0511385202f, 0.240286112f, 0.0545323156f },
            { 121, -0.0499323979f, 0.000100184079f, -0.0485966578f, 0.0511385202f, 0.240286112f, 0.0545323156f },
            { 122, -0.0499323979f, 0.000100184079f, -0.0485966578f, 0.0511385202f, 0.240286112f, 0.0545323156f },
            { 123, -0.0499323979f, 0.000100184079f, -0.0485966578f, 0.0511385202f, 0.240286112f, 0.0545323156f },
            { 124, -0.0499323979f, 0.000100184079f, -0.0485966578f, 0.0511385202f, 0.240286112f, 0.0545323156f },
            { 125, -0.0499323979f, 0.000100184079f, -0.0485966578f, 0.0511385202f, 0.240286112f, 0.0545323156f },
            { 126, -0.0499323979f, 0.000100184079f, -0.0485966578f, 0.0511385202f, 0.240286112f, 0.0545323156f },
            { 127, -0.0854112133f, -6.57469282e-05f, -0.0358540826f, 0.0854104236f, 0.233721256f, 0.0358535014f },
            { 128, -0.0854068473f, -0.0200823247f, -0.160321444f, 0.0854069963f, 0.213857308f, 0.0297605451f },
            { 129, -0.0838629305f, -6.44095489e-05f, -0.034839537f, 0.0838624015f, 0.229911029f, 0.0348392129f },
            { 130, -0.088062942f, -0.0168756209f, -0.149999321f, 0.0838487819f, 0.213217765f, 0.0305779241f },
            { 131, -0.0826258808f, -6.33307209e-05f, -0.0347024836f, 0.0826250017f, 0.226078704f, 0.0347022153f },
            { 132, -0.0826143399f, -0.0120286252f, -0.110588476f, 0.0826132819f, 0.224147677f, 0.0325599052f },
            { 133, -0.0557091348f, -8.37900006e-05f, -0.0557091311f, 0.0557663403f, 0.177399457f, 0.0557479821f },
            { 134, -0.0557091348f, -8.37900006e-05f, -0.0557091311f, 0.0557663403f, 0.177399457f, 0.0557479821f },
            { 135, -0.0557091348f, -8.37900006e-05f, -0.0557091311f, 0.0557663403f, 0.177399457f, 0.0557479821f },
            { 136, -0.0557091348f, -8.37900006e-05f, -0.0557091311f, 0.0557663403f, 0.177399457f, 0.0557479821f },
            { 137, -0.0569371842f, 7.58699971e-05f, -0.0570972636f, 0.0570972785f, 0.26531145f, 0.0568090789f },
            { 138, -0.0569371842f, 7.58699971e-05f, -0.0570972636f, 0.0570972785f, 0.26531145f, 0.0568090789f },
            { 139, -0.0569371842f, 7.58699971e-05f, -0.0570972636f, 0.0570972785f, 0.26531145f, 0.0568090789f },
            { 140, -0.0569371842f, 7.58699971e-05f, -0.0570972636f, 0.0570972785f, 0.26531145f, 0.0568090789f },
            { 141, -0.032778997f, 0.000767645019f, -0.0325409174f, 0.0327745862f, 0.211509243f, 0.032545317f },
            { 142, -0.032778997f, 0.000767645019f, -0.0325409174f, 0.0327745862f, 0.211509243f, 0.032545317f },
            { 143, -0.032778997f, 0.000767645019f, -0.0325409174f, 0.0327745862f, 0.211509243f, 0.032545317f },
            { 144, -0.032778997f, 0.000767645019f, -0.0325409174f, 0.0327745862f, 0.211509243f, 0.032545317f },
            { 145, -0.0625021979f, -0.000338401325f, -0.0322190933f, 0.0625022054f, 0.254518569f, 0.0322190933f },
            { 146, -0.0625021979f, -0.000338401325f, -0.0322190933f, 0.0625022054f, 0.254518569f, 0.0322190933f },
            { 147, -0.0625021979f, -0.000338401325f, -0.0322190933f, 0.0625022054f, 0.254518569f, 0.0322190933f },
            { 148, -0.0625021979f, -0.000338401325f, -0.0322190933f, 0.0625022054f, 0.254518569f, 0.0322190933f },
            { 149, -0.0625021979f, -0.000338401325f, -0.0322190933f, 0.0625022054f, 0.254518569f, 0.0322190933f },
            { 150, -0.0625021979f, -0.000338401325f, -0.0322190933f, 0.0625022054f, 0.254518569f, 0.0322190933f },
            { 151, -0.0318265855f, 0.000533699989f, -0.0317098871f, 0.0316341966f, 0.241016403f, 0.0317110792f },
            { 152, -0.0318265855f, 0.000533699989f, -0.0317098871f, 0.0316341966f, 0.241016403f, 0.0317110792f },
            { 153, -0.0318265855f, 0.000533699989f, -0.0317098871f, 0.0316341966f, 0.241016403f, 0.0317110792f },
            { 154, -0.0318265855f, 0.000533699989f, -0.0317098871f, 0.0316341966f, 0.241016403f, 0.0317110792f },
            { 155, -0.0355681516f, 7.67403035e-05f, -0.0356713608f, 0.0353765674f, 0.146595851f, 0.0353758819f },
            { 156, -0.0355681516f, 7.67403035e-05f, -0.0356713608f, 0.0353765674f, 0.146595851f, 0.0353758819f },
            { 157, -0.0355681516f, 7.67403035e-05f, -0.0356713608f, 0.0353765674f, 0.146595851f, 0.0353758819f },
            { 158, -0.0355681516f, 7.67403035e-05f, -0.0356713608f, 0.0353765674f, 0.146595851f, 0.0353758819f },
            { 159, -0.0341942795f, 5.64440015e-05f, -0.0341171026f, 0.033920709f, 0.204686403f, 0.0338204913f },
            { 160, -0.0341942795f, 5.64440015e-05f, -0.0341171026f, 0.033920709f, 0.204686403f, 0.0338204913f },
            { 161, -0.0341942795f, 5.64440015e-05f, -0.0341171026f, 0.033920709f, 0.204686403f, 0.0338204913f },
            { 162, -0.0341942795f, 5.64440015e-05f, -0.0341171026f, 0.033920709f, 0.204686403f, 0.0338204913f },
            { 163, -0.0325183459f, -9.70520559e-05f, -0.0219612457f, 0.0325183459f, 0.153617084f, 0.0219612457f },
            { 164, -0.0325183459f, -9.70520559e-05f, -0.0219612457f, 0.0325183459f, 0.153617084f, 0.0219612457f },
            { 165, -0.0325183459f, -9.70520559e-05f, -0.0219612457f, 0.0325183459f, 0.153617084f, 0.0219612457f },
            { 166, -0.0325183459f, -9.70520559e-05f, -0.0219612457f, 0.0325183459f, 0.153617084f, 0.0219612457f },
            { 167, -0.0325183459f, -9.70520559e-05f, -0.0219612457f, 0.0325183459f, 0.153617084f, 0.0219612457f },
            { 168, -0.0325183459f, -9.70520559e-05f, -0.0219612457f, 0.0325183459f, 0.153617084f, 0.0219612457f },
            { 169, -0.140290663f, -0.000296038052f, -0.0524039157f, 0.14029035f, 0.17010875f, 0.0523949005f },
            { 170, -0.140290663f, -0.000296038052f, -0.0524039157f, 0.14029035f, 0.17010875f, 0.0523949005f },
            { 171, -0.139016718f, -0.000293349789f, -0.0519280471f, 0.13901639f, 0.168564022f, 0.0519191101f },
            { 172, -0.139016718f, -0.000293349789f, -0.0519280471f, 0.13901639f, 0.168564022f, 0.0519191101f },
            { 173, -0.139016718f, -0.000293349789f, -0.0519280471f, 0.13901639f, 0.168564022f, 0.0519191101f },
            { 174, -0.139016718f, -0.000293349789f, -0.0519280471f, 0.13901639f, 0.168564022f, 0.0519191101f },
            { 175, -0.140290663f, -0.000296038052f, -0.0524039157f, 0.14029035f, 0.17010875f, 0.0523949005f },
            { 176, -0.140290663f, -0.000296038052f, -0.0524039157f, 0.14029035f, 0.17010875f, 0.0523949005f },
            { 177, -0.0582765229f, -3.58100006e-05f, -0.0582726113f, 0.0582725629f, 0.128380612f, 0.0636648983f },
            { 178, -0.0582765229f, -3.58100006e-05f, -0.0582726113f, 0.0582725629f, 0.128380612f, 0.0636648983f },
            { 179, -0.0582765229f, -3.58100006e-05f, -0.0582726113f, 0.0582725629f, 0.128380612f, 0.0636648983f },
            { 180, -0.0582765229f, -3.58100006e-05f, -0.0582726113f, 0.0582725629f, 0.128380612f, 0.0636648983f },
            { 181, -0.0582765229f, -3.58100006e-05f, -0.0582726113f, 0.0582725629f, 0.128380612f, 0.0636648983f },
            { 182, -0.0582765229f, -3.58100006e-05f, -0.0582726113f, 0.0582725629f, 0.128380612f, 0.0636648983f },
            { 183, -0.0582765229f, -3.58100006e-05f, -0.0582726113f, 0.0582725629f, 0.128380612f, 0.0636648983f },
            { 184, -0.0582765229f, -3.58100006e-05f, -0.0582726113f, 0.0582725629f, 0.128380612f, 0.0636648983f },
            { 185, -0.0352017656f, 5.88000003e-05f, -0.0355726071f, 0.0355726108f, 0.214527488f, 0.0351249725f },
            { 186, -0.0352017656f, 5.88000003e-05f, -0.0355726071f, 0.0355726108f, 0.214527488f, 0.0351249725f },
            { 187, -0.0352017656f, 5.88000003e-05f, -0.0355726071f, 0.0355726108f, 0.214527488f, 0.0351249725f },
            { 188, -0.0352017656f, 5.88000003e-05f, -0.0355726071f, 0.0355726108f, 0.214527488f, 0.0351249725f },
            { 189, -0.0325183421f, -4.73406071e-05f, -0.021961242f, 0.0325183459f, 0.153666794f, 0.0219612457f },
            { 190, -0.0325183421f, -4.73406071e-05f, -0.021961242f, 0.0325183459f, 0.153666794f, 0.0219612457f },
            { 191, -0.0325183421f, -4.73406071e-05f, -0.021961242f, 0.0325183459f, 0.153666794f, 0.0219612457f },
            { 192, -0.0325183421f, -4.73406071e-05f, -0.021961242f, 0.0325183459f, 0.153666794f, 0.0219612457f },
            { 193, -0.0325183421f, -4.73406071e-05f, -0.021961242f, 0.0325183459f, 0.153666794f, 0.0219612457f },
            { 194, -0.0325183421f, -4.73406071e-05f, -0.021961242f, 0.0325183459f, 0.153666794f, 0.0219612457f },
            { 195, -0.0258951448f, 7.67403035e-05f, -0.0262068436f, 0.025879601f, 0.146595851f, 0.0258550346f },
            { 196, -0.0258951448f, 7.67403035e-05f, -0.0262068436f, 0.025879601f, 0.146595851f, 0.0258550346f },
            { 197, -0.0258951448f, 7.67403035e-05f, -0.0262068436f, 0.025879601f, 0.146595851f, 0.0258550346f },
            { 198, -0.0258951448f, 7.67403035e-05f, -0.0262068436f, 0.025879601f, 0.146595851f, 0.0258550346f },
            { 199, -0.0396683887f, 3.14999997e-05f, -0.0396452732f, 0.0401531309f, 0.298316598f, 0.0397047997f },
            { 200, -0.0396683887f, 3.14999997e-05f, -0.0396452732f, 0.0401531309f, 0.298316598f, 0.0397047997f },
            { 201, -0.0396683887f, 3.14999997e-05f, -0.0396452732f, 0.0401531309f, 0.298316598f, 0.0397047997f },
            { 202, -0.0396683887f, 3.14999997e-05f, -0.0396452732f, 0.0401531309f, 0.298316598f, 0.0397047997f },
            { 203, -0.0391136296f, -3.39030012e-05f, -0.0394958109f, 0.0389820263f, 0.236808911f, 0.039495714f },
            { 204, -0.0391136296f, -3.39030012e-05f, -0.0394958109f, 0.0389820263f, 0.236808911f, 0.039495714f },
            { 205, -0.0391136296f, -3.39030012e-05f, -0.0394958109f, 0.0389820263f, 0.236808911f, 0.039495714f },
            { 206, -0.0391136296f, -3.39030012e-05f, -0.0394958109f, 0.0389820263f, 0.236808911f, 0.039495714f },
        };
        private static readonly Vector3[] ShelfAnchors =
        {
            new Vector3(-1.07601714f, 0.0809377879f, -1.86150813f),
            new Vector3(-0.367016464f, 0.0809377879f, -1.86130929f),
            new Vector3(0.333982915f, 0.0809377879f, -1.86150813f),
            new Vector3(1.03698301f, 0.0809377879f, -1.8605082f),
        };
        private static readonly float[,] SupportRows =
        {
            { -1.40483785f, -2.07996941f, -0.747196496f, -1.64304698f },
            { -1.40477908f, -2.08023858f, -0.747196257f, -1.72368848f },
            { -1.40477824f, -2.08023858f, -0.747196257f, -1.72484326f },
            { -1.40477991f, -2.0802393f, -0.747196257f, -1.72253442f },
            { -1.40477908f, -2.08023858f, -0.747196257f, -1.72368848f },
            { -0.69583714f, -2.07977033f, -0.0381957702f, -1.64284813f },
            { -0.69577837f, -2.0800395f, -0.0381955728f, -1.72348952f },
            { -0.695777535f, -2.0800395f, -0.0381955728f, -1.7246443f },
            { -0.695779204f, -2.08004045f, -0.0381955691f, -1.72233546f },
            { -0.69577837f, -2.0800395f, -0.0381955728f, -1.72348952f },
            { 0.00516223395f, -2.07996941f, 0.66280359f, -1.64304698f },
            { 0.00522099342f, -2.08023858f, 0.662803829f, -1.72368848f },
            { 0.00522183487f, -2.08023858f, 0.662803829f, -1.72484326f },
            { 0.0052201543f, -2.0802393f, 0.662803829f, -1.72253442f },
            { 0.00522099342f, -2.08023858f, 0.662803829f, -1.72368848f },
            { 0.708162248f, -2.07896924f, 1.3658036f, -1.64204705f },
            { 0.708221018f, -2.07923841f, 1.36580384f, -1.72268844f },
            { 0.708221853f, -2.07923841f, 1.36580384f, -1.72384322f },
            { 0.708220184f, -2.07923937f, 1.36580384f, -1.72153437f },
            { 0.708221018f, -2.07923841f, 1.36580384f, -1.72268844f },
        };
        // END REVIEWED GEOMETRY
    }
}
