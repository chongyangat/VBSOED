#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Codex.Editor
{
    /// <summary>Checks imported render meshes and prefab references without entering Play Mode.</summary>
    public static class CodexProductVisualMeshValidation
    {
        [Serializable]
        private sealed class Manifest
        {
            public Entry[] entries;
        }

        [Serializable]
        private sealed class Entry
        {
            public string prefab_path;
            public string prefab_guid;
            public long mesh_filter_file_id;
            public string mesh_path;
            public string new_guid;
        }

        [Serializable]
        private sealed class MeshResult
        {
            public string prefab;
            public string mesh;
            public int vertices;
            public long indices;
            public Vector3 boundsMin;
            public Vector3 boundsMax;
        }

        [Serializable]
        private sealed class Report
        {
            public bool passed;
            public string utc;
            public string target;
            public MeshResult[] meshes;
        }

        [MenuItem("Tools/Codex/Validate Product Visual Meshes")]
        public static void Validate()
        {
            const string manifestPath = "Tools/ProductVisualMeshImport/manifest.json";
            Require(File.Exists(manifestPath), "Missing product visual mesh manifest.");
            var manifest = JsonUtility.FromJson<Manifest>(File.ReadAllText(manifestPath));
            Require(manifest?.entries != null && manifest.entries.Length == 65,
                "The reviewed update must include all 65 product prefabs.");
            Require(manifest.entries.Select(e => e.prefab_path).Distinct().Count() == 65,
                "Duplicate prefab in product visual mesh manifest.");
            Require(manifest.entries.Select(e => e.new_guid).Distinct().Count() == 65,
                "Duplicate visual mesh GUID in product visual mesh manifest.");

            var results = new List<MeshResult>();
            foreach (Entry entry in manifest.entries)
            {
                Require(AssetDatabase.AssetPathToGUID(entry.mesh_path) == entry.new_guid,
                    "Visual mesh GUID/path mismatch: " + entry.mesh_path);
                Mesh mesh = AssetDatabase.LoadAssetAtPath<Mesh>(entry.mesh_path);
                Require(mesh != null && mesh.vertexCount > 0 && mesh.subMeshCount > 0,
                    "Cannot import a nonempty visual mesh: " + entry.mesh_path);
                Require(AssetDatabase.AssetPathToGUID(entry.prefab_path) == entry.prefab_guid,
                    "Product prefab identity changed: " + entry.prefab_path);
                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(entry.prefab_path);
                Require(prefab != null, "Cannot load product prefab: " + entry.prefab_path);
                MeshFilter filter = prefab.GetComponentsInChildren<MeshFilter>(true).SingleOrDefault(candidate =>
                    AssetDatabase.TryGetGUIDAndLocalFileIdentifier(candidate, out string _, out long id)
                    && id == entry.mesh_filter_file_id);
                Require(filter != null && filter.sharedMesh == mesh,
                    "Product render reference does not resolve to the reviewed mesh: " + entry.prefab_path);
                Require(!prefab.GetComponentsInChildren<MeshCollider>(true)
                    .Any(collider => collider.sharedMesh == mesh),
                    "A new visual mesh was also assigned to a collider: " + entry.prefab_path);

                Bounds bounds = mesh.bounds;
                Require(Finite(bounds.min) && Finite(bounds.max) && bounds.size.sqrMagnitude > 0f,
                    "Invalid imported visual bounds: " + entry.mesh_path);
                long indices = 0;
                for (int submesh = 0; submesh < mesh.subMeshCount; submesh++)
                    indices += mesh.GetIndexCount(submesh);
                Require(indices > 0, "Visual mesh has no indices: " + entry.mesh_path);
                results.Add(new MeshResult
                {
                    prefab = entry.prefab_path,
                    mesh = entry.mesh_path,
                    vertices = mesh.vertexCount,
                    indices = indices,
                    boundsMin = bounds.min,
                    boundsMax = bounds.max
                });
            }

            string directory = "Build/ProductVisualMeshImport";
            Directory.CreateDirectory(directory);
            string output = Path.Combine(directory,
                "unity-validation-" + EditorUserBuildSettings.activeBuildTarget + ".json");
            File.WriteAllText(output, JsonUtility.ToJson(new Report
            {
                passed = true,
                utc = DateTime.UtcNow.ToString("O"),
                target = EditorUserBuildSettings.activeBuildTarget.ToString(),
                meshes = results.ToArray()
            }, true));
            Debug.Log("[ProductVisualMeshValidation] PASS: 65 imported meshes and prefab render references; "
                + "new visual meshes are not used by product MeshColliders. " + output);
        }

        private static bool Finite(Vector3 value)
        {
            return !(float.IsNaN(value.x) || float.IsNaN(value.y) || float.IsNaN(value.z)
                || float.IsInfinity(value.x) || float.IsInfinity(value.y) || float.IsInfinity(value.z));
        }

        private static void Require(bool valid, string message)
        {
            if (!valid) throw new InvalidOperationException(message);
        }
    }
}
#endif
