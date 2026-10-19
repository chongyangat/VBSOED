// ===================================================
// Copyright 2025. All rights reserved.
// Author: Aovis Vision
// Description: LOD批量处理工具 - 查找场景中特定Tag对象，生成LOD并应用到预置体
// ===================================================

#if UNITY_EDITOR
using System.IO;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEditor;
using AutoLOD.MeshDecimator;

namespace GameScripts.Editor
{
    public class LODBatchProcessorWindow : EditorWindow
    {
        private string targetTag = "Untagged";
        private int lodLevel = 1;
        private float reductionRate = 2f;
        private MeshDecimatorBackend backend = MeshDecimatorBackend.Fast;
        private int lodLevelsToGenerate = 4;
        private Vector2 scrollPosition;
        private string lastResultLog = "";

        // 批量切换LOD层级功能参数
        private string switchTag = "Untagged";
        private int targetLodLevel = 1;
        private Vector2 switchScrollPosition;
        private string lastSwitchResultLog = "";

        [MenuItem("Tools/VBSOED/LOD批量处理工具")]
        public static void ShowWindow()
        {
            var window = GetWindow<LODBatchProcessorWindow>("LOD批量处理");
            window.minSize = new Vector2(450, 500);
        }

        private void OnGUI()
        {
            EditorGUILayout.Space(10);
            GUILayout.Label("LOD批量处理工具", EditorStyles.boldLabel);
            EditorGUILayout.Space(5);

            // 使用Tab切换两个功能
            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(5);

            // ========== 功能1: 生成LOD并应用 ==========
            EditorGUILayout.LabelField("功能一: 生成LOD并应用", EditorStyles.boldLabel);
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);

            // Tag输入
            targetTag = EditorGUILayout.TextField("目标 Tag", targetTag);

            // LOD层数生成设置
            lodLevelsToGenerate = EditorGUILayout.IntSlider("生成LOD层数", lodLevelsToGenerate, 1, 8);

            // 要应用的LOD层
            lodLevel = EditorGUILayout.IntSlider("应用LOD层", lodLevel, 0, lodLevelsToGenerate - 1);

            // 简化比例
            reductionRate = EditorGUILayout.Slider("简化比例", reductionRate, 1.1f, 6f);

            // 后端选择
            backend = (MeshDecimatorBackend)EditorGUILayout.EnumPopup("简化算法", backend);

            EditorGUILayout.EndVertical();

            EditorGUILayout.HelpBox(
                $"将扫描场景中所有 Tag = \"{targetTag}\" 的对象。\n" +
                $"对未使用LOD的对象生成 {lodLevelsToGenerate} 层LOD网格，\n" +
                $"并将 LOD{lodLevel} 应用到 MeshFilter 和 MeshCollider 上。",
                MessageType.Info);

            GUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("执行LOD处理", GUILayout.Height(36), GUILayout.Width(180)))
            {
                ExecuteGenerate();
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();

            if (!string.IsNullOrEmpty(lastResultLog))
            {
                EditorGUILayout.LabelField("上次执行结果:", EditorStyles.boldLabel);
                scrollPosition = EditorGUILayout.BeginScrollView(scrollPosition, EditorStyles.helpBox, GUILayout.Height(80));
                EditorGUILayout.LabelField(lastResultLog, EditorStyles.wordWrappedLabel);
                EditorGUILayout.EndScrollView();
            }

            EditorGUILayout.Space(15);
            EditorGUILayout.LabelField("", GUI.skin.horizontalSlider);
            EditorGUILayout.Space(10);

            // ========== 功能2: 批量切换LOD层级 ==========
            EditorGUILayout.LabelField("功能二: 批量切换LOD层级", EditorStyles.boldLabel);
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);

            // Tag输入
            switchTag = EditorGUILayout.TextField("目标 Tag", switchTag);

            // 目标LOD层
            targetLodLevel = EditorGUILayout.IntSlider("目标LOD层", targetLodLevel, 0, 8);

            EditorGUILayout.EndVertical();

            EditorGUILayout.HelpBox(
                $"将扫描场景中所有 Tag = \"{switchTag}\" 且已使用LOD的对象。\n" +
                $"将它们当前使用的LOD网格批量切换为 LOD{targetLodLevel}。\n" +
                $"例如: 当前使用 LOD2 的对象将被切换为使用 LOD{targetLodLevel}。",
                MessageType.Info);

            GUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("执行LOD层级切换", GUILayout.Height(36), GUILayout.Width(180)))
            {
                ExecuteSwitch();
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();

            if (!string.IsNullOrEmpty(lastSwitchResultLog))
            {
                EditorGUILayout.LabelField("上次执行结果:", EditorStyles.boldLabel);
                switchScrollPosition = EditorGUILayout.BeginScrollView(switchScrollPosition, EditorStyles.helpBox, GUILayout.Height(80));
                EditorGUILayout.LabelField(lastSwitchResultLog, EditorStyles.wordWrappedLabel);
                EditorGUILayout.EndScrollView();
            }

            EditorGUILayout.Space(10);
        }

        private void ExecuteGenerate()
        {
            lastResultLog = LODBatchProcessor.ExecuteGenerate(targetTag, lodLevel, lodLevelsToGenerate, reductionRate, backend);
        }

        private void ExecuteSwitch()
        {
            lastSwitchResultLog = LODBatchProcessor.ExecuteSwitchLODLevel(switchTag, targetLodLevel);
        }
    }

    public static class LODBatchProcessor
    {
        // ============================================================
        // 功能一: 生成LOD并应用
        // ============================================================
        public static string ExecuteGenerate(string tag, int lodLevel, int lodLevelsToGenerate, float reductionRate, MeshDecimatorBackend backend)
        {
            if (string.IsNullOrWhiteSpace(tag))
            {
                Debug.LogWarning("[LODBatchProcessor] Tag不能为空");
                return "错误: Tag不能为空";
            }

            if (lodLevel < 0 || lodLevel >= lodLevelsToGenerate)
            {
                Debug.LogWarning($"[LODBatchProcessor] 无效的LOD层: {lodLevel}，必须在 0 ~ {lodLevelsToGenerate - 1} 之间");
                return $"错误: 无效的LOD层: {lodLevel}";
            }

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("LODBatchProcessor Generate");

            GameObject[] targets = FindObjectsByTag(tag);
            if (targets == null || targets.Length == 0)
            {
                Debug.LogWarning($"[LODBatchProcessor] 场景中没有找到Tag为 \"{tag}\" 的对象");
                return $"未找到Tag为 \"{tag}\" 的对象";
            }

            int processedCount = 0;
            int skippedCount = 0;
            int warningCount = 0;
            int errorCount = 0;
            List<string> processedNames = new List<string>();
            List<string> skippedNames = new List<string>();
            List<string> warningNames = new List<string>();

            Debug.Log($"########## LOD批量处理开始（Tag: {tag}，目标LOD层: {lodLevel}）##########");
            Debug.Log($"找到 {targets.Length} 个目标对象");

            for (int i = 0; i < targets.Length; i++)
            {
                GameObject go = targets[i];
                if (go == null) continue;

                Debug.Log($"---------正在处理: {go.name} ({i + 1}/{targets.Length})---------");

                MeshFilter meshFilter = go.GetComponent<MeshFilter>();
                MeshRenderer meshRenderer = go.GetComponent<MeshRenderer>();

                if (meshFilter == null)
                {
                    Debug.LogWarning($"[LODBatchProcessor] {go.name}: 没有MeshFilter，跳过");
                    skippedCount++;
                    skippedNames.Add($"{go.name} (无MeshFilter)");
                    continue;
                }

                if (meshRenderer == null)
                {
                    Debug.LogWarning($"[LODBatchProcessor] {go.name}: 没有MeshRenderer，跳过");
                    skippedCount++;
                    skippedNames.Add($"{go.name} (无MeshRenderer)");
                    continue;
                }

                if (meshFilter.sharedMesh == null)
                {
                    Debug.LogWarning($"[LODBatchProcessor] {go.name}: MeshFilter.sharedMesh为空，跳过");
                    skippedCount++;
                    skippedNames.Add($"{go.name} (Mesh为空)");
                    continue;
                }

                // 判定是否已使用LOD
                if (IsUsingLOD(meshFilter))
                {
                    Debug.Log($"[LODBatchProcessor] {go.name}: 已使用LOD ({meshFilter.sharedMesh.name})，跳过");
                    skippedCount++;
                    skippedNames.Add($"{go.name} (已使用LOD)");
                    continue;
                }

                // 获取原始Mesh路径
                string meshAssetPath = AssetDatabase.GetAssetPath(meshFilter.sharedMesh);
                if (string.IsNullOrEmpty(meshAssetPath))
                {
                    Debug.LogError($"[LODBatchProcessor] {go.name}: 无法获取Mesh资源路径，跳过");
                    errorCount++;
                    continue;
                }

                string meshDirectory = Path.GetDirectoryName(meshAssetPath).Replace('\\', '/');
                string meshName = meshFilter.sharedMesh.name;

                try
                {
                    // 生成LOD网格
                    Mesh[] lodMeshes = GenerateLODMeshes(
                        meshFilter.sharedMesh,
                        meshName,
                        meshDirectory,
                        lodLevelsToGenerate,
                        reductionRate,
                        backend);

                    if (lodMeshes == null || lodMeshes.Length <= lodLevel)
                    {
                        Debug.LogError($"[LODBatchProcessor] {go.name}: LOD生成失败或层级不足，跳过");
                        errorCount++;
                        continue;
                    }

                    Mesh targetLodMesh = lodMeshes[lodLevel];
                    if (targetLodMesh == null)
                    {
                        Debug.LogError($"[LODBatchProcessor] {go.name}: 目标LOD{lodLevel}网格为空，跳过");
                        errorCount++;
                        continue;
                    }

                    // 应用LOD到MeshFilter和MeshCollider
                    Undo.RecordObject(meshFilter, "Apply LOD MeshFilter");
                    meshFilter.sharedMesh = targetLodMesh;

                    MeshCollider meshCollider = go.GetComponent<MeshCollider>();
                    if (meshCollider != null)
                    {
                        Undo.RecordObject(meshCollider, "Apply LOD MeshCollider");
                        meshCollider.sharedMesh = targetLodMesh;
                    }
                    else
                    {
                        Debug.LogWarning($"[LODBatchProcessor] {go.name}: 没有MeshCollider，仅修改了MeshFilter");
                        warningCount++;
                        warningNames.Add($"{go.name} (无MeshCollider)");
                    }

                    // 应用修改到预置体
                    ApplyToPrefab(go);

                    processedCount++;
                    processedNames.Add($"{go.name} → {targetLodMesh.name}");
                    Debug.Log($"[LODBatchProcessor] {go.name}: 成功应用 {targetLodMesh.name}");
                }
                catch (System.Exception ex)
                {
                    Debug.LogError($"[LODBatchProcessor] {go.name}: 处理异常 - {ex.Message}\n{ex.StackTrace}");
                    errorCount++;
                }
            }

            EditorUtility.ClearProgressBar();

            // 输出统计
            string result = $"LOD批量处理完成:\n" +
                $"成功: {processedCount}\n" +
                $"跳过: {skippedCount}\n" +
                $"警告: {warningCount}\n" +
                $"错误: {errorCount}\n" +
                $"总计: {targets.Length}";

            Debug.Log($"########## {result.Replace("\n", " ")} ##########");

            if (processedNames.Count > 0)
            {
                Debug.Log("<color=#00ff00>成功列表:</color>");
                foreach (var name in processedNames) Debug.Log($"  - {name}");
            }
            if (skippedNames.Count > 0)
            {
                Debug.Log("<color=#ffff00>跳过列表:</color>");
                foreach (var name in skippedNames) Debug.Log($"  - {name}");
            }
            if (warningNames.Count > 0)
            {
                Debug.Log("<color=#ffaa00>警告列表:</color>");
                foreach (var name in warningNames) Debug.Log($"  - {name}");
            }

            return result;
        }

        // ============================================================
        // 功能二: 批量切换LOD层级
        // ============================================================
        public static string ExecuteSwitchLODLevel(string tag, int targetLodLevel)
        {
            if (string.IsNullOrWhiteSpace(tag))
            {
                Debug.LogWarning("[LODBatchProcessor] Tag不能为空");
                return "错误: Tag不能为空";
            }

            if (targetLodLevel < 0)
            {
                Debug.LogWarning($"[LODBatchProcessor] 无效的LOD层: {targetLodLevel}");
                return $"错误: 无效的LOD层: {targetLodLevel}";
            }

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("LODBatchProcessor Switch LOD");

            GameObject[] targets = FindObjectsByTag(tag);
            if (targets == null || targets.Length == 0)
            {
                Debug.LogWarning($"[LODBatchProcessor] 场景中没有找到Tag为 \"{tag}\" 的对象");
                return $"未找到Tag为 \"{tag}\" 的对象";
            }

            int processedCount = 0;
            int skippedCount = 0;
            int warningCount = 0;
            int errorCount = 0;
            List<string> processedNames = new List<string>();
            List<string> skippedNames = new List<string>();
            List<string> warningNames = new List<string>();
            List<string> errorNames = new List<string>();

            Debug.Log($"########## LOD层级切换开始（Tag: {tag}，目标LOD层: {targetLodLevel}）##########");
            Debug.Log($"找到 {targets.Length} 个目标对象");

            for (int i = 0; i < targets.Length; i++)
            {
                GameObject go = targets[i];
                if (go == null) continue;

                Debug.Log($"---------正在处理: {go.name} ({i + 1}/{targets.Length})---------");

                MeshFilter meshFilter = go.GetComponent<MeshFilter>();
                if (meshFilter == null)
                {
                    Debug.LogWarning($"[LODBatchProcessor] {go.name}: 没有MeshFilter，跳过");
                    skippedCount++;
                    skippedNames.Add($"{go.name} (无MeshFilter)");
                    continue;
                }

                if (meshFilter.sharedMesh == null)
                {
                    Debug.LogWarning($"[LODBatchProcessor] {go.name}: MeshFilter.sharedMesh为空，跳过");
                    skippedCount++;
                    skippedNames.Add($"{go.name} (Mesh为空)");
                    continue;
                }

                // 判定是否已使用LOD
                if (!IsUsingLOD(meshFilter))
                {
                    Debug.Log($"[LODBatchProcessor] {go.name}: 未使用LOD ({meshFilter.sharedMesh.name})，跳过");
                    skippedCount++;
                    skippedNames.Add($"{go.name} (未使用LOD)");
                    continue;
                }

                // 获取当前Mesh路径和名称
                string currentMeshAssetPath = AssetDatabase.GetAssetPath(meshFilter.sharedMesh);
                if (string.IsNullOrEmpty(currentMeshAssetPath))
                {
                    Debug.LogError($"[LODBatchProcessor] {go.name}: 无法获取当前Mesh资源路径，跳过");
                    errorCount++;
                    errorNames.Add($"{go.name} (无法获取Mesh路径)");
                    continue;
                }

                string meshDirectory = Path.GetDirectoryName(currentMeshAssetPath).Replace('\\', '/');
                string currentMeshName = meshFilter.sharedMesh.name;

                // 提取基础Mesh名称（去掉 _LOD数字 后缀）
                string baseMeshName = Regex.Replace(currentMeshName, @"_LOD\d+$", "");

                // 构建目标LOD Mesh名称
                string targetMeshName = targetLodLevel == 0 ? baseMeshName : $"{baseMeshName}_LOD{targetLodLevel}";

                try
                {
                    // 在同目录下查找目标LOD Mesh
                    Mesh targetLodMesh = FindLODMeshInDirectory(meshDirectory, targetMeshName);

                    if (targetLodMesh == null)
                    {
                        Debug.LogError($"[LODBatchProcessor] {go.name}: 在目录 {meshDirectory} 下未找到目标LOD网格 \"{targetMeshName}\"，跳过");
                        errorCount++;
                        errorNames.Add($"{go.name} (未找到{targetMeshName})");
                        continue;
                    }

                    // 应用LOD到MeshFilter和MeshCollider
                    Undo.RecordObject(meshFilter, "Switch LOD MeshFilter");
                    meshFilter.sharedMesh = targetLodMesh;

                    MeshCollider meshCollider = go.GetComponent<MeshCollider>();
                    if (meshCollider != null)
                    {
                        Undo.RecordObject(meshCollider, "Switch LOD MeshCollider");
                        meshCollider.sharedMesh = targetLodMesh;
                    }
                    else
                    {
                        Debug.LogWarning($"[LODBatchProcessor] {go.name}: 没有MeshCollider，仅修改了MeshFilter");
                        warningCount++;
                        warningNames.Add($"{go.name} (无MeshCollider)");
                    }

                    // 应用修改到预置体
                    ApplyToPrefab(go);

                    processedCount++;
                    processedNames.Add($"{go.name}: {currentMeshName} → {targetLodMesh.name}");
                    Debug.Log($"[LODBatchProcessor] {go.name}: 成功从 {currentMeshName} 切换为 {targetLodMesh.name}");
                }
                catch (System.Exception ex)
                {
                    Debug.LogError($"[LODBatchProcessor] {go.name}: 处理异常 - {ex.Message}\n{ex.StackTrace}");
                    errorCount++;
                    errorNames.Add($"{go.name} (异常)");
                }
            }

            EditorUtility.ClearProgressBar();

            // 输出统计
            string result = $"LOD层级切换完成:\n" +
                $"成功: {processedCount}\n" +
                $"跳过: {skippedCount}\n" +
                $"警告: {warningCount}\n" +
                $"错误: {errorCount}\n" +
                $"总计: {targets.Length}";

            Debug.Log($"########## {result.Replace("\n", " ")} ##########");

            if (processedNames.Count > 0)
            {
                Debug.Log("<color=#00ff00>成功切换列表:</color>");
                foreach (var name in processedNames) Debug.Log($"  - {name}");
            }
            if (skippedNames.Count > 0)
            {
                Debug.Log("<color=#ffff00>跳过列表:</color>");
                foreach (var name in skippedNames) Debug.Log($"  - {name}");
            }
            if (warningNames.Count > 0)
            {
                Debug.Log("<color=#ffaa00>警告列表:</color>");
                foreach (var name in warningNames) Debug.Log($"  - {name}");
            }
            if (errorNames.Count > 0)
            {
                Debug.Log("<color=#ff0000>错误列表:</color>");
                foreach (var name in errorNames) Debug.Log($"  - {name}");
            }

            return result;
        }

        // 在指定目录下查找LOD Mesh
        private static Mesh FindLODMeshInDirectory(string directory, string meshName)
        {
            // 先尝试精确匹配
            string[] guids = AssetDatabase.FindAssets($"t:Mesh {meshName}", new[] { directory });
            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                Mesh mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                if (mesh != null && mesh.name == meshName)
                {
                    return mesh;
                }
            }

            // 如果没有精确匹配，尝试加载目录下所有Mesh资源
            string[] allMeshGuids = AssetDatabase.FindAssets("t:Mesh", new[] { directory });
            foreach (string guid in allMeshGuids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                Mesh mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                if (mesh != null && mesh.name == meshName)
                {
                    return mesh;
                }
            }

            return null;
        }

        public static GameObject[] FindObjectsByTag(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag) || tag == "Untagged")
            {
                // 对于Untagged，需要遍历所有场景对象
                List<GameObject> result = new List<GameObject>();
                var allObjects = Object.FindObjectsOfType<GameObject>();
                foreach (var go in allObjects)
                {
                    if (go.CompareTag("Untagged") && go.scene.IsValid())
                        result.Add(go);
                }
                return result.ToArray();
            }
            return GameObject.FindGameObjectsWithTag(tag);
        }

        public static bool IsUsingLOD(MeshFilter meshFilter)
        {
            if (meshFilter == null || meshFilter.sharedMesh == null)
                return false;
            return Regex.IsMatch(meshFilter.sharedMesh.name, @"_LOD\d+$");
        }

        public static Mesh[] GenerateLODMeshes(Mesh sourceMesh, string meshName,
            string saveDirectory, int lodLevels, float reductionRate, MeshDecimatorBackend backend)
        {
            if (sourceMesh == null || lodLevels <= 0)
                return null;

            Mesh[] result = new Mesh[lodLevels];

            // LOD0 = 原模型（引用，不生成新资源）
            result[0] = sourceMesh;

            if (lodLevels <= 1)
                return result;

            // 创建简化器
            IMeshDecimator meshDecimator;
            switch (backend)
            {
                case MeshDecimatorBackend.HighQuality:
                    meshDecimator = new CQualityMeshDecimator();
                    break;
                case MeshDecimatorBackend.Fast:
                default:
                    meshDecimator = new CFastMeshDecimator();
                    break;
            }
            meshDecimator.Initialize();

            Mesh currentMesh = sourceMesh;

            for (int l = 1; l < lodLevels; l++)
            {
                int triangleTargetCount = Mathf.Max(1, Mathf.RoundToInt(currentMesh.triangles.Length / (3 * reductionRate)));
                Mesh decimatedMesh = meshDecimator.DecimateMesh(currentMesh, triangleTargetCount, false);

                if (decimatedMesh == null)
                {
                    Debug.LogError($"[LODBatchProcessor] LOD{l} 生成失败");
                    break;
                }

                decimatedMesh.name = $"{meshName}_LOD{l}";

                // 保存到同目录
                string assetPath = AssetDatabase.GenerateUniqueAssetPath($"{saveDirectory}/{meshName}_LOD{l}.asset");
                AssetDatabase.CreateAsset(decimatedMesh, assetPath);

                result[l] = decimatedMesh;
                currentMesh = decimatedMesh;
            }

            AssetDatabase.SaveAssets();
            return result;
        }

        public static void ApplyToPrefab(GameObject sceneInstance)
        {
            if (sceneInstance == null)
                return;

            PrefabInstanceStatus prefabStatus = PrefabUtility.GetPrefabInstanceStatus(sceneInstance);
            if (prefabStatus == PrefabInstanceStatus.Connected)
            {
                PrefabUtility.ApplyPrefabInstance(sceneInstance, InteractionMode.UserAction);
                Debug.Log($"[LODBatchProcessor] {sceneInstance.name}: 修改已应用回预置体");
            }
            else if (prefabStatus == PrefabInstanceStatus.NotAPrefab)
            {
                Debug.Log($"[LODBatchProcessor] {sceneInstance.name}: 不是预置体实例，仅修改场景对象");
            }
        }
    }
}
#endif
