using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Codex.Editor
{
    /// <summary>
    /// Offline authoring only: render the exact shelf mesh, package texture and UVs as an unlit
    /// shopping-list cue. Preview shading is intentionally independent of the XR render pipeline.
    /// </summary>
    public static class CodexShoppingTeaIconTools
    {
        private const string PrefabDirectory = "Assets/AssetRaw/Actor/Products/Products(1)/Prefabs/";
        private const string IconDirectory = "Assets/AssetRaw/Actor/Products/Icons/";
        private const string OutputDirectory = "Build/ResearchShoppingTeaIcons";
        private const int Size = 768;

        private readonly struct TeaCue
        {
            public readonly string Prefab, Icon, Texture;
            public TeaCue(string prefab, string icon, string texture)
            { Prefab = prefab; Icon = icon; Texture = texture; }
        }

        private static readonly TeaCue[] Teas =
        {
            new TeaCue("DongFangBaicha", "DongFangBaicha", "baicha_base color.png"),
            new TeaCue("DongFangPuer", "DongFangPuer", "puer_base color.png"),
            new TeaCue("DongFangWulong", "DongFangBlackOolong", "heiwulong_base color.png")
        };

        // Actual shelf variants introduced by shopping catalog 2. All source
        // materials are read from the prefab; no runtime material is modified.
        private static readonly TeaCue[] AdditionalProducts =
        {
            new TeaCue("BaiChun_caomei", "BaiChun_caomei", "baichun_caomei_base color.png"),
            new TeaCue("BaiChun_qiaokeli", "BaiChun_qiaokeli", "baichun_qiaokeli_base color.png"),
            new TeaCue("Baishi", "Baishi", "baishi_base color.png"),
            new TeaCue("Xuebi", "Xuebi", "xuebi_base color.png"),
            new TeaCue("LeShiD_huanggua", "LeShiD_huanggua", "LeshiD_huanggua_base color.png"),
            new TeaCue("LeShiD_qingning", "LeShiD_qingning", "LeshiD_qingning_base color.png"),
            new TeaCue("Qdi_moka", "Qdi_moka", "Qdi_moka_base color.png"),
            new TeaCue("Qdi_zhenzi", "Qdi_zhenzi", "Qdi_zhenzi_base color.png")
        };

        public static void ExportResearchProductCandidates()
        {
            Directory.CreateDirectory(OutputDirectory);
            foreach (TeaCue cue in AdditionalProducts)
                foreach (int yaw in new[] { 0, 90, 180, 270 })
                    Render(cue, Path.Combine(OutputDirectory, cue.Icon + "-yaw" + yaw + ".png"), yaw);
        }

        public static void ExportResearchProductIcons()
        {
            // All eight yaw-0 fronts were checked against the four-view contact
            // sheet; retain actual package artwork rather than synthesizing it.
            foreach (TeaCue cue in AdditionalProducts) ExportIcon(cue, 0);
        }

        [MenuItem("Tools/Codex/Export Layout Shopping Tea Icons")]
        public static void ExportResearchTeaIcons()
        {
            // All three shelf models share the same front-facing mesh and UVs.
            // Inspect the exported packaging labels before deploying the cues.
            foreach (TeaCue tea in Teas) ExportIcon(tea, 0);
        }

        [MenuItem("Tools/Codex/Preview Shopping White Tea Icon")]
        public static void ExportCandidates()
        {
            Directory.CreateDirectory(OutputDirectory);
            foreach (int yaw in new[] { 0, 90, 180, 270 })
                Render(Teas[0], Path.Combine(OutputDirectory, "DongFangBaicha-yaw" + yaw + ".png"), yaw);
            Debug.Log("[ShoppingTeaIcon] Four views exported to " + OutputDirectory + ". Inspect the label before choosing a view.");
        }

        /// <summary>Use -codexTeaIconYaw after checking ExportCandidates; no default front view is assumed.</summary>
        public static void ExportConfirmedIcon()
        {
            string[] args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, "-codexTeaIconYaw");
            if (index < 0 || index + 1 >= args.Length || !int.TryParse(args[index + 1], out int yaw)
                || (yaw != 0 && yaw != 90 && yaw != 180 && yaw != 270))
                throw new ArgumentException("Choose an inspected view using -codexTeaIconYaw 0|90|180|270.");
            ExportIcon(Teas[0], yaw);
        }

        private static void ExportIcon(TeaCue tea, int yaw)
        {
            string iconPath = IconDirectory + tea.Icon + ".png";
            Render(tea, iconPath, yaw);
            AssetDatabase.ImportAsset(iconPath, ImportAssetOptions.ForceSynchronousImport);
            var importer = (TextureImporter)AssetImporter.GetAtPath(iconPath);
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.mipmapEnabled = false;
            importer.alphaIsTransparency = true;
            importer.sRGBTexture = true;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.filterMode = FilterMode.Bilinear;
            importer.maxTextureSize = 1024;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.SaveAndReimport();
            if (AssetDatabase.LoadAssetAtPath<Sprite>(iconPath) == null)
                throw new InvalidOperationException("Exported shopping cue was not imported as a Sprite: " + iconPath);
            Debug.Log("[ShoppingTeaIcon] Exported " + iconPath + " from the shelf prefab, yaw=" + yaw);
        }

        private static void Render(TeaCue tea, string path, int yaw)
        {
            string prefabPath = PrefabDirectory + tea.Prefab + ".prefab";
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            if (prefab == null) throw new FileNotFoundException("Tea shelf prefab missing", prefabPath);
            var filters = prefab.GetComponentsInChildren<MeshFilter>(true);
            bool found = false;
            var bounds = new Bounds();
            foreach (var filter in filters)
            {
                if (filter.sharedMesh == null || filter.GetComponent<MeshRenderer>() == null) continue;
                Matrix4x4 matrix = prefab.transform.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                Bounds meshBounds = filter.sharedMesh.bounds;
                for (int corner = 0; corner < 8; corner++)
                {
                    var point = matrix.MultiplyPoint3x4(meshBounds.center + Vector3.Scale(meshBounds.extents,
                        new Vector3((corner & 1) == 0 ? -1 : 1, (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1)));
                    if (found) bounds.Encapsulate(point);
                    else { bounds = new Bounds(point, Vector3.zero); found = true; }
                }
            }
            if (!found || bounds.size.y <= 0f) throw new InvalidOperationException("White-tea prefab has no renderable mesh.");

            // Draw the authored mesh/texture using temporary built-in Unlit/Texture materials.
            // Imported XR/URP material shaders may not render in PreviewRenderUtility. Do not
            // change those shared materials or instantiate physics/grab/network components.
            var preview = new PreviewRenderUtility();
            var previewMaterials = new Dictionary<Material, Material>();
            Texture2D result = null;
            bool previewOpen = false;
            try
            {
                preview.camera.orthographic = true;
                Vector3 direction = Quaternion.Euler(0, yaw, 0) * Vector3.forward;
                float projectedWidth = Mathf.Abs(direction.z) * bounds.size.x + Mathf.Abs(direction.x) * bounds.size.z;
                preview.camera.orthographicSize = Mathf.Max(bounds.size.y, projectedWidth) * 0.56f;
                preview.camera.nearClipPlane = 0.01f;
                preview.camera.farClipPlane = 10f;
                preview.camera.clearFlags = CameraClearFlags.SolidColor;
                preview.camera.backgroundColor = Color.clear;
                preview.camera.allowHDR = false;
                preview.camera.allowMSAA = false;
                preview.camera.transform.position = bounds.center + direction * 1f;
                preview.camera.transform.LookAt(bounds.center, Vector3.up);
                preview.lights[0].intensity = 0.9f;
                preview.lights[0].transform.rotation = Quaternion.Euler(25, yaw + 180 - 25, 0);
                preview.lights[1].intensity = 0.6f;
                preview.lights[1].transform.rotation = Quaternion.Euler(0, yaw + 180 + 45, 0);
                preview.ambientColor = new Color(0.65f, 0.65f, 0.65f, 1f);
                preview.BeginPreview(new Rect(0, 0, Size, Size), GUIStyle.none);
                previewOpen = true;
                foreach (var filter in filters)
                {
                    Mesh mesh = filter.sharedMesh;
                    var renderer = filter.GetComponent<MeshRenderer>();
                    if (mesh == null || renderer == null) continue;
                    Matrix4x4 matrix = prefab.transform.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                    Material[] materials = renderer.sharedMaterials;
                    if (materials.Length < mesh.subMeshCount) throw new InvalidOperationException("Missing shelf-model material.");
                    for (int submesh = 0; submesh < mesh.subMeshCount; submesh++)
                    {
                        Material source = materials[submesh];
                        if (source == null) throw new InvalidOperationException("Missing shelf-model material.");
                        if (!previewMaterials.TryGetValue(source, out Material cueMaterial))
                        {
                            cueMaterial = CreateCueMaterial(source, tea.Texture);
                            previewMaterials.Add(source, cueMaterial);
                        }
                        preview.DrawMesh(mesh, matrix, cueMaterial, submesh);
                    }
                }
                preview.Render();
                var rendered = preview.EndPreview() as RenderTexture;
                previewOpen = false;
                if (rendered == null) throw new InvalidOperationException("Unity preview render returned no texture; run with graphics enabled.");
                RenderTexture previous = RenderTexture.active;
                try
                {
                    RenderTexture.active = rendered;
                    // EndStaticPreview discards transparency. BeginPreview can allocate a
                    // larger target on high-DPI Windows displays: read the entire target,
                    // rather than cropping its lower-left Size x Size logical pixels.
                    result = new Texture2D(rendered.width, rendered.height, TextureFormat.RGBA32, false);
                    result.ReadPixels(new Rect(0, 0, rendered.width, rendered.height), 0, 0);
                    result.Apply();
                }
                finally { RenderTexture.active = previous; }
                ValidateRenderedImage(result);
                Texture2D cropped = CropTransparentPadding(result);
                UnityEngine.Object.DestroyImmediate(result);
                result = cropped;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(path, result.EncodeToPNG());
            }
            finally
            {
                if (result != null) UnityEngine.Object.DestroyImmediate(result);
                if (previewOpen) preview.EndPreview();
                preview.Cleanup();
                foreach (var material in previewMaterials.Values) UnityEngine.Object.DestroyImmediate(material);
            }
        }

        private static Material CreateCueMaterial(Material source, string expectedTexture)
        {
            Shader shader = Shader.Find("Unlit/Texture");
            if (shader == null || !shader.isSupported || ShaderUtil.ShaderHasError(shader))
                throw new InvalidOperationException("Built-in Unlit/Texture preview shader is unavailable/unsupported; run with a working graphics device.");

            // Use the actual material binding, not an independently selected image. Both URP and
            // built-in imports are supported; the texture's identity is logged for visual audit.
            string textureProperty = null;
            Texture texture = null;
            Vector2 textureScale = Vector2.one, textureOffset = Vector2.zero;
            foreach (string property in new[] { "_BaseMap", "_MainTex", "_BaseColorMap" })
            {
                if (!source.HasProperty(property)) continue;
                Texture candidate = source.GetTexture(property);
                if (candidate == null) continue;
                textureProperty = property;
                texture = candidate;
                textureScale = source.GetTextureScale(property);
                textureOffset = source.GetTextureOffset(property);
                break;
            }
            // A model's original shader may be missing in the preview pipeline. Its saved
            // texture bindings still exist even when Material.HasProperty returns false.
            if (texture == null)
            {
                var serialized = new SerializedObject(source);
                SerializedProperty bindings = serialized.FindProperty("m_SavedProperties.m_TexEnvs");
                if (bindings != null)
                    for (int i = 0; i < bindings.arraySize; ++i)
                    {
                        SerializedProperty binding = bindings.GetArrayElementAtIndex(i);
                        SerializedProperty value = binding.FindPropertyRelative("second");
                        Texture candidate = value.FindPropertyRelative("m_Texture").objectReferenceValue as Texture;
                        string path = AssetDatabase.GetAssetPath(candidate).Replace('\\', '/');
                        string property = binding.FindPropertyRelative("first").stringValue;
                        bool packageBinding = property == "_BaseMap" || property == "_MainTex" || property == "_BaseColorMap";
                        if (candidate == null || (string.IsNullOrEmpty(expectedTexture) ? !packageBinding
                            : !path.EndsWith("/" + expectedTexture, StringComparison.OrdinalIgnoreCase))) continue;
                        textureProperty = property;
                        texture = candidate;
                        textureScale = value.FindPropertyRelative("m_Scale").vector2Value;
                        textureOffset = value.FindPropertyRelative("m_Offset").vector2Value;
                        break;
                    }
            }
            if (texture == null || texture.width <= 1 || texture.height <= 1)
                throw new InvalidOperationException("Shelf material '" + source.name + "' has no usable package texture in _BaseMap/_MainTex/_BaseColorMap.");

            string texturePath = AssetDatabase.GetAssetPath(texture);
            if (string.IsNullOrEmpty(texturePath)
                || (!string.IsNullOrEmpty(expectedTexture)
                && !texturePath.Replace('\\', '/').EndsWith("/" + expectedTexture, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Expected the actual shelf tea package texture " + expectedTexture + ", but material binds: " + texturePath);
            var material = new Material(shader) { name = "ShoppingCue_" + source.name, hideFlags = HideFlags.HideAndDontSave };
            material.SetTexture("_MainTex", texture);
            material.SetTextureScale("_MainTex", textureScale);
            material.SetTextureOffset("_MainTex", textureOffset);
            Debug.Log("[ShoppingTeaIcon] Cue shading=Unlit/Texture; source shader=" + (source.shader != null ? source.shader.name : "missing")
                + "; source property=" + textureProperty + "; package texture=" + texturePath);
            return material;
        }

        private static Texture2D CropTransparentPadding(Texture2D source)
        {
            // Tight, upright sprite: preserve the bottle proportions but let the existing
            // preserveAspect UI use the full card height instead of fitting a padded square.
            Color32[] pixels = source.GetPixels32();
            int left = source.width, right = -1, bottom = source.height, top = -1;
            for (int y = 0; y < source.height; ++y)
                for (int x = 0; x < source.width; ++x)
                    if (pixels[y * source.width + x].a > 16)
                    { left = Math.Min(left, x); right = Math.Max(right, x); bottom = Math.Min(bottom, y); top = Math.Max(top, y); }
            int margin = Math.Max(4, Mathf.RoundToInt((top - bottom + 1) * .012f));
            left = Math.Max(0, left - margin); bottom = Math.Max(0, bottom - margin);
            right = Math.Min(source.width - 1, right + margin); top = Math.Min(source.height - 1, top + margin);
            var cropped = new Texture2D(right - left + 1, top - bottom + 1, TextureFormat.RGBA32, false);
            cropped.SetPixels(source.GetPixels(left, bottom, cropped.width, cropped.height));
            cropped.Apply();
            ValidateRenderedImage(cropped);
            return cropped;
        }

        private static void ValidateRenderedImage(Texture2D result)
        {
            Color32[] pixels = result.GetPixels32();
            int visible = 0, magenta = 0;
            foreach (Color32 pixel in pixels)
            {
                if (pixel.a <= 16) continue;
                visible++;
                if (pixel.r >= 220 && pixel.g <= 40 && pixel.b >= 220) magenta++;
            }
            if (visible < 1024) throw new InvalidOperationException("Shopping cue render is empty; refusing to export.");
            if (magenta > 1024 && magenta > pixels.Length / 100)
                throw new InvalidOperationException("Shopping cue contains Unity error-shader magenta; refusing to export.");
            for (int x = 0; x < result.width; ++x)
                if (pixels[x].a > 16 || pixels[(result.height - 1) * result.width + x].a > 16)
                    throw new InvalidOperationException("Shopping cue touches the top/bottom border; refusing a cropped or opaque export.");
            for (int y = 0; y < result.height; ++y)
                if (pixels[y * result.width].a > 16 || pixels[y * result.width + result.width - 1].a > 16)
                    throw new InvalidOperationException("Shopping cue touches a side border; refusing a cropped or opaque export.");
        }
    }
}
