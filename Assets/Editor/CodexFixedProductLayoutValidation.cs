#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Build.Player;
using UnityEditor.Compilation;
using UnityEngine;

namespace Codex.Editor
{
    /// <summary>Asset-backed audit without entering Play Mode or changing a scene.</summary>
    public static class CodexFixedProductLayoutValidation
    {
        /// <summary>
        /// Start Unity with -buildTarget Android or Win64, then execute this entry
        /// point. Native player compilation must report and create all required
        /// assemblies; a wrapper's unconditional "compile finish" is insufficient.
        /// </summary>
        public static void ValidateAndCompileActiveTarget()
        {
            Validate();
            BuildTarget target = EditorUserBuildSettings.activeBuildTarget;
            Require(target == BuildTarget.Android || target == BuildTarget.StandaloneWindows64,
                "Start Unity with -buildTarget Android or Win64 for this validation.");
            string output = Path.GetFullPath("Build/FixedLayouts/PlayerCompile-" + target);
            Directory.CreateDirectory(output);
            var errors = new List<string>();
            Action<string, CompilerMessage[]> onAssembly = (path, messages) =>
            {
                foreach (CompilerMessage message in messages)
                    if (message.type == CompilerMessageType.Error) errors.Add(path + ": " + message.message);
            };
            Application.LogCallback onLog = (message, trace, type) =>
            {
                if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) errors.Add(message);
            };
            ScriptCompilationResult result;
            CompilationPipeline.assemblyCompilationFinished += onAssembly;
            Application.logMessageReceived += onLog;
            try
            {
                result = PlayerBuildInterface.CompilePlayerScripts(new ScriptCompilationSettings
                {
                    target = target,
                    group = BuildPipeline.GetBuildTargetGroup(target),
                    options = ScriptCompilationOptions.DevelopmentBuild
                }, output);
            }
            finally
            {
                CompilationPipeline.assemblyCompilationFinished -= onAssembly;
                Application.logMessageReceived -= onLog;
                EditorUtility.ClearProgressBar();
            }
            Require(errors.Count == 0, "Player compilation reported errors: " + string.Join(" | ", errors));
            Require(result.assemblies != null, "Native player compiler returned no assemblies.");
            string[] names = result.assemblies.Select(Path.GetFileNameWithoutExtension).ToArray();
            foreach (string name in new[] { "GameLogic", "GameMain.Runtime", "GameProto" })
            {
                Require(names.Contains(name), "Native player result is missing " + name);
                string file = Path.Combine(output, name + ".dll");
                Require(File.Exists(file) && new FileInfo(file).Length > 0, "Native player output missing or empty: " + file);
                Debug.Log("[FixedProductLayoutValidation] " + target + " " + name + ".dll SHA256=" + Hash(File.ReadAllBytes(file)));
            }
            File.WriteAllLines(Path.Combine(output, "validation.txt"), new[]
            {
                "PASS: native player compilation with no errors",
                "Target: " + target,
                "UTC: " + DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                "Assemblies: " + string.Join(", ", names.OrderBy(name => name))
            });
            Debug.Log("[FixedProductLayoutValidation] PLAYER COMPILE PASS: " + target + ", " + names.Length + " assemblies; " + output);
        }

        [MenuItem("Tools/Codex/Validate Fixed Product Layouts")]
        public static void Validate()
        {
            CodexProductVisualMeshValidation.Validate();
            Type catalog = FindType("GameLogic.FixedProductLayoutCatalog");
            Type objBase = FindType("cfg.ObjBase");
            object buffer = Activator.CreateInstance(FindType("Luban.ByteBuf"),
                new object[] { File.ReadAllBytes("Assets/AssetRaw/Configs/bytes/tbproductslist.bytes") });
            object table = Activator.CreateInstance(FindType("cfg.TbProductsList"), new[] { buffer });
            var products = (IDictionary)table.GetType().GetProperty("DataMap").GetValue(table);
            var configs = (IDictionary)Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(typeof(int), objBase));
            foreach (DictionaryEntry entry in products)
                configs.Add(entry.Key, entry.Value.GetType().GetField("Obj").GetValue(entry.Value));

            object[] originalArguments = { configs, null, null, true };
            Require((bool)catalog.GetMethod("TryBuildOriginal").Invoke(null, originalArguments), "Original layout validation failed.");
            var originalPlacements = (IDictionary)originalArguments[1].GetType().GetField("Placements").GetValue(originalArguments[1]);

            var expectedRows = (float[,])catalog.GetField("GeometryRows", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
            var dependencies = new SortedDictionary<string, string>(StringComparer.Ordinal);
            int count = 0;
            for (int index = 0; index < expectedRows.GetLength(0); index++)
            {
                int id = (int)expectedRows[index, 0];
                object config = configs[id];
                string path = (string)objBase.GetField("PrefabPath").GetValue(config);
                AddDependency(dependencies, path);
                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                Require(prefab != null, "Cannot load product prefab: " + path);
                // Audit actual collision geometry at the reviewed safety pose,
                // not the retired tilted pose still present in the input table.
                Vector3 rotation = (Vector3)originalPlacements[id].GetType().GetField("Rotation").GetValue(originalPlacements[id]);
                Matrix4x4 root = Matrix4x4.TRS(Vector3.zero, Quaternion.Euler(rotation), prefab.transform.localScale);
                bool initialized = false;
                Bounds result = default;
                foreach (Collider collider in prefab.GetComponentsInChildren<Collider>(true))
                {
                    if (!collider.enabled || collider.isTrigger) continue;
                    Bounds local;
                    if (collider is MeshCollider mesh)
                    {
                        Require(mesh.sharedMesh != null, "Missing collision mesh: " + path);
                        local = mesh.sharedMesh.bounds;
                        AddDependency(dependencies, AssetDatabase.GetAssetPath(mesh.sharedMesh));
                    }
                    else if (collider is BoxCollider box) local = new Bounds(box.center, box.size);
                    else throw new InvalidOperationException("Unreviewed collider type: " + collider.GetType().Name + " in " + path);
                    Matrix4x4 relative = root * prefab.transform.worldToLocalMatrix * collider.transform.localToWorldMatrix;
                    for (int x = -1; x <= 1; x += 2)
                    for (int y = -1; y <= 1; y += 2)
                    for (int z = -1; z <= 1; z += 2)
                    {
                        Vector3 point = relative.MultiplyPoint3x4(local.center + Vector3.Scale(local.extents, new Vector3(x, y, z)));
                        if (!initialized) { result = new Bounds(point, Vector3.zero); initialized = true; }
                        else result.Encapsulate(point);
                    }
                }
                Require(initialized, "No solid collider: " + path);
                var expectedMin = new Vector3(expectedRows[index, 1], expectedRows[index, 2], expectedRows[index, 3]);
                var expectedMax = new Vector3(expectedRows[index, 4], expectedRows[index, 5], expectedRows[index, 6]);
                Require((result.min - expectedMin).sqrMagnitude < 0.000000001f
                    && (result.max - expectedMax).sqrMagnitude < 0.000000001f,
                    "Product collider geometry differs from the reviewed catalog: " + id + " / " + path);
                count++;
            }
            AddDependency(dependencies, "Assets/AssetRaw/Scenes/Supermarket/SupermarketForZBLib2.unity");
            AddDependency(dependencies, "Assets/AssetRaw/Scenes/Supermarket/Prefabs/Furniture/Shelf_kicg9f.prefab");
            // Match Python json.dumps(sort_keys=True, ensure_ascii=True).
            // A dozen reviewed mesh paths contain Chinese characters, so raw
            // Unicode interpolation produces a different hash for identical files.
            string canonical = "{" + string.Join(", ", dependencies.Select(pair =>
                QuoteCanonicalJson(pair.Key) + ": " + QuoteCanonicalJson(pair.Value))) + "}";
            string expectedDependencies = (string)catalog.GetField("ReviewedGeometrySignature").GetRawConstantValue();
            string actualDependencies = Hash(Encoding.UTF8.GetBytes(canonical));
            Directory.CreateDirectory("Build/FixedLayouts");
            File.WriteAllText("Build/FixedLayouts/unity-geometry-dependencies.json", canonical);
            Require(actualDependencies == expectedDependencies,
                "Prefab, collider mesh or shelf scene changed since the geometry was reviewed. Actual="
                + actualDependencies + ", expected=" + expectedDependencies + ", files=" + dependencies.Count);

            string golden = File.ReadAllText("Tools/FixedProductLayoutSmoke/expected-research-hashes.json");
            var seen = new HashSet<string>();
            foreach (string material in new[] { "A", "B", "C" })
            for (int number = 1; number <= 2; number++)
            {
                object[] arguments = { material, number, configs, null, null };
                bool success = (bool)catalog.GetMethod("TryBuildResearch").Invoke(null, arguments);
                Require(success, "Cannot generate " + material + number + ": " + arguments[4]);
                object snapshot = arguments[3];
                string id = (string)snapshot.GetType().GetField("LayoutId").GetValue(snapshot);
                string hash = (string)snapshot.GetType().GetField("LayoutHash").GetValue(snapshot);
                var placements = (IDictionary)snapshot.GetType().GetField("Placements").GetValue(snapshot);
                ValidateResearchMetadata(catalog, snapshot, placements, originalPlacements);
                var rows = new SortedDictionary<int, string>();
                foreach (DictionaryEntry entry in placements)
                {
                    Vector3 p = (Vector3)entry.Value.GetType().GetField("Position").GetValue(entry.Value);
                    Vector3 r = (Vector3)entry.Value.GetType().GetField("Rotation").GetValue(entry.Value);
                    rows[(int)entry.Key] = entry.Key + "|" + VectorBits(p) + "|" + VectorBits(r);
                }
                File.WriteAllText("Build/FixedLayouts/unity-" + id + "-floatbits.txt", string.Join("\n", rows.Values) + "\n");
                string expectedHash = Regex.Match(golden, "\"" + id + "\"\\s*:\\s*\"([a-f0-9]+)\"").Groups[1].Value;
                Require(hash == expectedHash && seen.Add(hash), "Catalog output differs from its versioned golden layout: " + id
                    + ", actual=" + hash + ", expected=" + expectedHash);
                Debug.Log("[FixedProductLayoutValidation] " + id + " " + hash);
            }
            Debug.Log("[FixedProductLayoutValidation] PASS: " + count + " actual prefab collider bounds, "
                + dependencies.Count + " dependency hashes, 6 research golden layouts, original restore. No scene or physics state modified.");
        }

        private static void ValidateResearchMetadata(Type catalog, object snapshot, IDictionary placements, IDictionary baseline)
        {
            Require((int)snapshot.GetType().GetField("LayoutVersion").GetValue(snapshot) == 3,
                "Research catalog version changed without an updated validation.");
            Require((string)snapshot.GetType().GetField("Difficulty").GetValue(snapshot) == "research",
                "Research materials must not claim S/M/H difficulty.");
            int[][] groups = (int[][])catalog.GetMethod("GetResearchDisplayGroups").Invoke(null, null);
            var seen = new HashSet<int>();
            foreach (int[] ids in groups)
            {
                Vector3 firstOriginal = (Vector3)baseline[ids[0]].GetType().GetField("Position").GetValue(baseline[ids[0]]);
                Vector3 firstActual = (Vector3)placements[ids[0]].GetType().GetField("Position").GetValue(placements[ids[0]]);
                foreach (int id in ids)
                {
                    Require(seen.Add(id), "Duplicate research display-group product: " + id);
                    Vector3 before = (Vector3)baseline[id].GetType().GetField("Position").GetValue(baseline[id]);
                    Vector3 after = (Vector3)placements[id].GetType().GetField("Position").GetValue(placements[id]);
                    Require(after.y == before.y && ((after - firstActual) - (before - firstOriginal)).sqrMagnitude < 0.000000000001f,
                        "Research display group split or support height changed: " + id);
                }
            }
            Require(groups.Length == 65 && seen.Count == baseline.Count && placements.Count == baseline.Count,
                "Research display-group coverage changed.");
        }

        private static Type FindType(string name)
        {
            foreach (System.Reflection.Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type type = assembly.GetType(name, false);
                if (type != null) return type;
            }
            throw new InvalidOperationException("Compile the project before validation; type is not loaded: " + name);
        }
        private static Vector3 ConfigVector(object value)
        {
            Type type = value.GetType();
            return new Vector3((float)type.GetField("X").GetValue(value), (float)type.GetField("Y").GetValue(value), (float)type.GetField("Z").GetValue(value));
        }
        private static void Require(bool condition, string error)
        {
            if (!condition) throw new InvalidOperationException("[FixedProductLayoutValidation] " + error);
        }
        private static void AddDependency(IDictionary<string, string> dependencies, string path)
        {
            Require(!string.IsNullOrEmpty(path) && File.Exists(path), "Missing geometry dependency: " + path);
            dependencies[path.Replace('\\', '/')] = Hash(File.ReadAllBytes(path));
        }
        private static string QuoteCanonicalJson(string value)
        {
            var result = new StringBuilder("\"");
            foreach (char character in value)
            {
                switch (character)
                {
                    case '"': result.Append("\\\""); break;
                    case '\\': result.Append("\\\\"); break;
                    case '\b': result.Append("\\b"); break;
                    case '\f': result.Append("\\f"); break;
                    case '\n': result.Append("\\n"); break;
                    case '\r': result.Append("\\r"); break;
                    case '\t': result.Append("\\t"); break;
                    default:
                        if (character < 0x20 || character > 0x7f)
                            result.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                        else result.Append(character);
                        break;
                }
            }
            return result.Append('"').ToString();
        }
        private static string VectorBits(Vector3 value)
        {
            return string.Join("|", new[] { value.x, value.y, value.z }.Select(number =>
                BitConverter.ToInt32(BitConverter.GetBytes(number), 0).ToString("x8", CultureInfo.InvariantCulture)));
        }
        private static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create())
                return string.Concat(sha.ComputeHash(bytes).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        }
    }
}
#endif
