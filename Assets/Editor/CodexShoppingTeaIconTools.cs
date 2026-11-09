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
            public readonly int IconYaw;
            public TeaCue(string prefab, string icon, string texture, int iconYaw = 0)
            { Prefab = prefab; Icon = icon; Texture = texture; IconYaw = iconYaw; }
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
            new TeaCue("BaiChun_zhenren", "BaiChun_zhenren", "baichun_zhenren_base color.png"),
            new TeaCue("HongNiu", "HongNiu", "HongNiu_MTL_base color.png"),
            new TeaCue("LeShiD_yuanwei", "LeShi_YuanWei", "LeshiD_yuanwei_base color.png"),
            new TeaCue("Qdi_caomei", "Qdi_caomei", "Qdi_caomei_base color.png"),
            // V4 eight-target protocol uses these five shelf products in
            // addition to the legacy five-item catalog.  Keep the cues in the
            // same preview/export path so both PC and Quest can load a real
            // Sprite instead of an empty artwork placeholder.
            new TeaCue("Aoliao_yuanwei", "Aoliao_yuanwei", "Aoliao_yuanwei_base color.png"),
            new TeaCue("AdGai", "AdGai", "AD_MTL_base color.png"),
            // Instances 95/96 face local -Z towards the aisle. The print on that face is sideways on the standing box.
            new TeaCue("haoliyou_yuanwei", "haoliyou_yuanwei", "Haoliyou_yuanwei_base color.png", 180),
            new TeaCue("Tangdaren_rishi", "Tangdaren_rishi", "TangDa_rishi_base color.png", 45),
            new TeaCue("TaiPing_congxiang", "TaiPing_congxiang", "taiping_xiangcong_base color.png"),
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

        // Review every target used by V4 R1-R4 and the legacy A1-C3 catalog.
        // This renders the actual mesh/UVs, never the unfolded package atlas.
        public static void ExportAllShoppingCandidates()
        {
            ValidatePreviewColorRoundTrip();
            Directory.CreateDirectory(OutputDirectory);
            foreach (TeaCue cue in Teas)
                foreach (int yaw in new[] { 0, 90, 180, 270 })
                    Render(cue, Path.Combine(OutputDirectory, cue.Icon + "-yaw" + yaw + ".png"), yaw);
            ExportResearchProductCandidates();
        }

        public static void ExportCupFineAngleCandidates()
        {
            TeaCue cup = Array.Find(AdditionalProducts, cue => cue.Icon == "Tangdaren_rishi");
            for (int yaw = 0; yaw < 360; yaw += 15)
                Render(cup, Path.Combine(OutputDirectory, "cup-fine-" + yaw + ".png"), yaw);
        }

        public static void ExportResearchProductIcons()
        {
            foreach (TeaCue cue in AdditionalProducts) ExportIcon(cue, cue.IconYaw);
        }

        [MenuItem("Tools/Codex/Export Color Correct Shopping Icons")]
        public static void ExportColorCorrectShoppingIcons()
        {
            ValidatePreviewColorRoundTrip();
            ExportResearchTeaIcons();
            ExportResearchProductIcons();
        }

        public static void ExportAndValidateStudyCues()
        {
            ExportColorCorrectShoppingIcons();
            CodexShoppingCueValidation.RunAndCompile();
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
            // Existing card regions are much smaller than this. Cap runtime
            // memory while retaining a high-resolution PNG for offline review.
            importer.maxTextureSize = 512;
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
                // Keep linear precision until the one explicit sRGB conversion for PNG output.
                preview.camera.allowHDR = true;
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
                result = ReadPreviewAsSrgb(rendered);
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

        private static Texture2D ReadPreviewAsSrgb(RenderTexture rendered)
        {
            RenderTexture previous = RenderTexture.active;
            Texture2D raw = null;
            try
            {
                RenderTexture.active = rendered;
                // Unity 2022.3 PreviewRenderUtility returns a linear UNorm/float target.
                // ReadPixels does not perform the display conversion used by EndStaticPreview.
                // Preserve the entire high-DPI target and alpha, and encode RGB exactly once.
                raw = new Texture2D(rendered.width, rendered.height, TextureFormat.RGBAFloat, false, true);
                raw.ReadPixels(new Rect(0, 0, rendered.width, rendered.height), 0, 0);
                raw.Apply();
                Color[] colors = raw.GetPixels();
                bool encodeSrgb = QualitySettings.activeColorSpace == ColorSpace.Linear && !rendered.sRGB;
                var bytes = new Color32[colors.Length];
                for (int i = 0; i < colors.Length; ++i)
                {
                    Color color = colors[i];
                    if (encodeSrgb)
                    {
                        color.r = Mathf.LinearToGammaSpace(color.r);
                        color.g = Mathf.LinearToGammaSpace(color.g);
                        color.b = Mathf.LinearToGammaSpace(color.b);
                    }
                    bytes[i] = color;
                }
                var result = new Texture2D(rendered.width, rendered.height, TextureFormat.RGBA32, false, false);
                result.SetPixels32(bytes);
                result.Apply();
                Debug.Log("[ShoppingTeaIcon] PNG RGB encoding: " + (encodeSrgb ? "linear to sRGB" : "already sRGB/gamma")
                    + "; alpha preserved; source format=" + rendered.graphicsFormat);
                return result;
            }
            finally
            {
                RenderTexture.active = previous;
                if (raw != null) UnityEngine.Object.DestroyImmediate(raw);
            }
        }

        public static void ValidatePreviewColorRoundTrip()
        {
            var expected = new[] { new Color32(128, 128, 128, 255), new Color32(34, 101, 207, 255),
                new Color32(223, 55, 89, 255), new Color32(41, 182, 67, 255) };
            var texture = new Texture2D(4, 1, TextureFormat.RGBA32, false, false) { filterMode = FilterMode.Point };
            texture.SetPixels32(expected);
            texture.Apply();
            var material = new Material(Shader.Find("Unlit/Texture")) { mainTexture = texture };
            var mesh = new Mesh();
            mesh.vertices = new[] { new Vector3(-1, -0.5f, 0), new Vector3(-1, 0.5f, 0),
                new Vector3(1, 0.5f, 0), new Vector3(1, -0.5f, 0) };
            mesh.uv = new[] { new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0) };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3, 2, 1, 0, 3, 2, 0 };
            mesh.RecalculateBounds();
            var preview = new PreviewRenderUtility();
            Texture2D image = null, decoded = null;
            bool open = false;
            try
            {
                preview.camera.orthographic = true;
                preview.camera.orthographicSize = 0.75f;
                preview.camera.nearClipPlane = 0.01f;
                preview.camera.farClipPlane = 10f;
                preview.camera.allowHDR = true;
                preview.camera.allowMSAA = false;
                preview.camera.backgroundColor = Color.clear;
                preview.camera.clearFlags = CameraClearFlags.SolidColor;
                preview.camera.transform.position = new Vector3(0, 0, 2);
                preview.camera.transform.LookAt(Vector3.zero);
                preview.BeginPreview(new Rect(0, 0, 512, 256), GUIStyle.none); open = true;
                preview.DrawMesh(mesh, Matrix4x4.identity, material, 0);
                preview.Render();
                var rendered = preview.EndPreview() as RenderTexture; open = false;
                if (rendered == null) throw new InvalidOperationException("Color validation needs a graphics device.");
                image = ReadPreviewAsSrgb(rendered);
                byte[] png = image.EncodeToPNG();
                decoded = new Texture2D(2, 2);
                if (!decoded.LoadImage(png)) throw new InvalidOperationException("PNG color validation decode failed.");
                for (int i = 0; i < expected.Length; ++i)
                {
                    Vector3 screen = preview.camera.WorldToViewportPoint(new Vector3(-0.75f + i * 0.5f, 0, 0));
                    Color32 actual = decoded.GetPixel(Mathf.RoundToInt(screen.x * (decoded.width - 1)),
                        Mathf.RoundToInt(screen.y * (decoded.height - 1)));
                    Color32 wanted = expected[i];
                    if (Math.Abs(actual.r - wanted.r) > 3 || Math.Abs(actual.g - wanted.g) > 3
                        || Math.Abs(actual.b - wanted.b) > 3 || actual.a != 255)
                        throw new InvalidOperationException("Shopping PNG color round trip failed: swatch " + i
                            + " expected=" + wanted + " actual=" + actual);
                }
                if (((Color32)decoded.GetPixel(0, 0)).a != 0)
                    throw new InvalidOperationException("Shopping PNG transparency was lost.");
                Directory.CreateDirectory(OutputDirectory);
                File.WriteAllBytes(Path.Combine(OutputDirectory, "color-roundtrip.png"), png);
                File.WriteAllText(Path.Combine(OutputDirectory, "color-roundtrip.txt"),
                    "PASS: four sRGB source swatches survive preview -> PNG -> decode within 3/255 per channel; alpha preserved.\n");
                Debug.Log("[ShoppingTeaIcon] PASS source texture / preview / PNG sRGB color round trip, alpha preserved.");
            }
            finally
            {
                if (open) preview.EndPreview();
                preview.Cleanup();
                if (image != null) UnityEngine.Object.DestroyImmediate(image);
                if (decoded != null) UnityEngine.Object.DestroyImmediate(decoded);
                UnityEngine.Object.DestroyImmediate(mesh);
                UnityEngine.Object.DestroyImmediate(material);
                UnityEngine.Object.DestroyImmediate(texture);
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
