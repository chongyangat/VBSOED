using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
using cfg;

namespace GameLogic
{
    /// <summary>
    /// Immutable, reviewed condition snapshots for the supermarket experiment.
    /// Layouts are loaded from Resources and never generated with a runtime RNG.
    /// </summary>
    public static class FixedProductLayoutLibrary
    {
        public const int CurrentSchemaVersion = 1;
        public const int CurrentLayoutVersion = 1;
        private const string ResourceFolder = "ProductLayouts/";

        [Serializable]
        public sealed class Snapshot
        {
            public int schemaVersion;
            public int layoutVersion;
            public string layoutId;
            public string difficulty;
            public int layoutNumber;
            public int sceneId;
            public string scenePath;
            public int taskSetId;
            public string baselineSignature;
            public string layoutHash;
            public FixedProductLayoutPlacement[] placements;

            // PascalCase aliases keep the host-side integration independent from
            // Unity's lower-case JsonUtility field convention.
            public string Difficulty => difficulty;
            public int LayoutNumber => layoutNumber;
            public string LayoutId => layoutId;
            public string LayoutHash => layoutHash;
            public int LayoutVersion => layoutVersion;
            public int TaskSetId => taskSetId;
            public string BaselineSignature => baselineSignature;
            public FixedProductLayoutPlacement[] Placements => placements;
        }

        [Serializable]
        public sealed class FixedProductLayoutPlacement
        {
            public int productId;
            public string productName;
            public Vector3 position;
            public Vector3 rotation;
            // Metadata is useful in ProductLayoutEvents and harmless for old clients.
            public string sourceCell;
            public string targetCell;
            public int stackGroup;
        }

        /// <summary>
        /// Loads and validates one of S1..S3, M1..M3, H1..H3.
        /// expectedTaskSetId may be zero to skip that optional check.
        /// </summary>
        public static bool TryLoad(
            string difficulty,
            int layoutNumber,
            int sceneId,
            string scenePath,
            int expectedTaskSetId,
            Dictionary<int, ObjBase> productConfigs,
            out Snapshot snapshot,
            out string error)
        {
            snapshot = null;
            error = string.Empty;
            string normalizedDifficulty = (difficulty ?? string.Empty).Trim().ToUpperInvariant();
            if (normalizedDifficulty != "S" && normalizedDifficulty != "M" && normalizedDifficulty != "H")
            {
                error = "difficulty must be S, M, or H";
                return false;
            }
            if (layoutNumber < 1 || layoutNumber > 3)
            {
                error = "layout number must be 1, 2, or 3";
                return false;
            }
            if (productConfigs == null || productConfigs.Count == 0)
            {
                error = "product configuration is empty";
                return false;
            }

            string layoutId = normalizedDifficulty + layoutNumber.ToString(CultureInfo.InvariantCulture);
            TextAsset asset = Resources.Load<TextAsset>(ResourceFolder + layoutId);
            if (asset == null)
            {
                error = "fixed layout resource not found: " + layoutId;
                return false;
            }
            try
            {
                snapshot = JsonUtility.FromJson<Snapshot>(asset.text);
            }
            catch (Exception exception)
            {
                error = "fixed layout JSON is invalid: " + exception.Message;
                return false;
            }
            if (snapshot == null)
            {
                error = "fixed layout JSON is empty: " + layoutId;
                return false;
            }

            if (!string.Equals(snapshot.layoutId, layoutId, StringComparison.Ordinal)
                || !string.Equals(snapshot.difficulty, normalizedDifficulty, StringComparison.Ordinal)
                || snapshot.layoutNumber != layoutNumber
                || snapshot.schemaVersion != CurrentSchemaVersion
                || snapshot.layoutVersion != CurrentLayoutVersion)
            {
                error = "fixed layout metadata does not match requested condition: " + layoutId;
                snapshot = null;
                return false;
            }
            if (snapshot.sceneId != sceneId
                || !string.Equals(snapshot.scenePath, scenePath, StringComparison.Ordinal))
            {
                error = "fixed layout belongs to another scene";
                snapshot = null;
                return false;
            }
            if (expectedTaskSetId != 0 && snapshot.taskSetId != expectedTaskSetId)
            {
                error = "fixed layout belongs to another task set";
                snapshot = null;
                return false;
            }
            if (!ValidateSnapshot(snapshot, productConfigs, out error))
            {
                snapshot = null;
                return false;
            }
            return true;
        }

        /// <summary>Compatibility overload used by older host code.</summary>
        public static bool TryLoad(
            string difficulty,
            int layoutNumber,
            int sceneId,
            string scenePath,
            Dictionary<int, ObjBase> productConfigs,
            out Snapshot snapshot,
            out string error)
        {
            return TryLoad(difficulty, layoutNumber, sceneId, scenePath, 0,
                productConfigs, out snapshot, out error);
        }

        public static bool ValidateSnapshot(
            Snapshot snapshot,
            Dictionary<int, ObjBase> productConfigs,
            out string error)
        {
            error = string.Empty;
            if (snapshot == null || snapshot.placements == null)
            {
                error = "fixed layout has no placements";
                return false;
            }
            if (snapshot.placements.Length != productConfigs.Count)
            {
                error = "fixed layout product count does not match the scene configuration";
                return false;
            }
            HashSet<int> seen = new HashSet<int>();
            foreach (FixedProductLayoutPlacement placement in snapshot.placements)
            {
                if (!seen.Add(placement.productId))
                {
                    error = "fixed layout contains duplicate product id " + placement.productId;
                    return false;
                }
                if (!productConfigs.TryGetValue(placement.productId, out ObjBase config))
                {
                    error = "fixed layout contains unknown product id " + placement.productId;
                    return false;
                }
                if (!IsFinite(placement.position) || !IsFinite(placement.rotation))
                {
                    error = "fixed layout contains a non-finite transform for product " + placement.productId;
                    return false;
                }
                Vector3 originalRotation = ToVector3(config.Rotation);
                if (Vector3.Distance(placement.rotation, originalRotation) > 0.0001f)
                {
                    error = "fixed layout changes rotation for product " + placement.productId;
                    return false;
                }
            }
            if (seen.Count != productConfigs.Count)
            {
                error = "fixed layout is missing one or more configured products";
                return false;
            }
            string expectedBaseline = ComputeBaselineSignature(productConfigs);
            if (!string.Equals(snapshot.baselineSignature, expectedBaseline, StringComparison.OrdinalIgnoreCase))
            {
                error = "fixed layout baseline signature does not match product configuration";
                return false;
            }
            string expectedLayoutHash = ComputeLayoutHash(snapshot.placements);
            if (!string.Equals(snapshot.layoutHash, expectedLayoutHash, StringComparison.OrdinalIgnoreCase))
            {
                error = "fixed layout hash is invalid";
                return false;
            }
            return true;
        }

        public static Dictionary<int, FixedProductLayoutPlacement> ToPlacementMap(
            Snapshot snapshot)
        {
            if (snapshot == null || snapshot.placements == null)
            {
                return new Dictionary<int, FixedProductLayoutPlacement>();
            }
            return snapshot.placements.ToDictionary(placement => placement.productId);
        }

        public static string ComputeBaselineSignature(Dictionary<int, ObjBase> productConfigs)
        {
            StringBuilder builder = new StringBuilder();
            foreach (KeyValuePair<int, ObjBase> entry in productConfigs.OrderBy(pair => pair.Key))
            {
                ObjBase config = entry.Value;
                builder.Append(entry.Key.ToString(CultureInfo.InvariantCulture)).Append('|')
                    .Append(config.Name ?? string.Empty).Append('|')
                    .Append(config.PrefabPath ?? string.Empty).Append('|')
                    .Append(Format(config.Position.X)).Append('|').Append(Format(config.Position.Y)).Append('|')
                    .Append(Format(config.Position.Z)).Append('|')
                    .Append(Format(config.Rotation.X)).Append('|').Append(Format(config.Rotation.Y)).Append('|')
                    .Append(Format(config.Rotation.Z)).Append('\n');
            }
            return Sha256(builder.ToString().TrimEnd('\n'));
        }

        public static string ComputeLayoutHash(IEnumerable<FixedProductLayoutPlacement> placements)
        {
            StringBuilder builder = new StringBuilder();
            foreach (FixedProductLayoutPlacement placement in placements.OrderBy(item => item.productId))
            {
                builder.Append(placement.productId.ToString(CultureInfo.InvariantCulture)).Append('|')
                    .Append(Format(placement.position.x)).Append('|').Append(Format(placement.position.y)).Append('|')
                    .Append(Format(placement.position.z)).Append('|')
                    .Append(Format(placement.rotation.x)).Append('|').Append(Format(placement.rotation.y)).Append('|')
                    .Append(Format(placement.rotation.z)).Append('\n');
            }
            return Sha256(builder.ToString().TrimEnd('\n'));
        }

        private static Vector3 ToVector3(vector3 value)
        {
            return new Vector3(value.X, value.Y, value.Z);
        }

        private static bool IsFinite(Vector3 value)
        {
            return !float.IsNaN(value.x) && !float.IsInfinity(value.x)
                && !float.IsNaN(value.y) && !float.IsInfinity(value.y)
                && !float.IsNaN(value.z) && !float.IsInfinity(value.z);
        }

        private static string Format(float value)
        {
            return value.ToString("F6", CultureInfo.InvariantCulture);
        }

        private static string Sha256(string value)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(value));
                return string.Concat(hash.Select(valueByte => valueByte.ToString("x2", CultureInfo.InvariantCulture)));
            }
        }
    }
}
