#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Codex.Editor
{
    /// <summary>Offline audit of actual catalog assets and TaskItem geometry; does not open a live task form.</summary>
    public static class CodexShoppingCueValidation
    {
        private const string CardPath = "Assets/AssetRaw/UI/Task/TaskItem.prefab";
        private const string OutputDirectory = "Build/ShoppingCueValidation";

        public static void RunAndCompile()
        {
            Run();
            CodexStudyQueueValidation.RunAndCompile();
        }

        [MenuItem("Tools/Codex/Validate All Shopping Cues")]
        public static void Run()
        {
            Require(!EditorApplication.isPlaying, "Run the isolated shopping cue audit outside Play Mode.");
            Directory.CreateDirectory(OutputDirectory);
            string target = EditorUserBuildSettings.activeBuildTarget.ToString();
            var report = new StringBuilder();
            try
            {
                Type rules = FindType("GameLogic.ResearchStudyV4Rules");
                Type legacy = FindType("GameLogic.ResearchShoppingRoundRules");
                var icons = new HashSet<string>(StringComparer.Ordinal);
                foreach (object definition in (IEnumerable)rules.GetProperty("TargetDefinitions").GetValue(null))
                    icons.Add((string)definition.GetType().GetField("Icon").GetValue(definition));
                Require(icons.Count == 8, "The current V4 study must reference eight distinct cues.");
                int v4Count = icons.Count;
                var legacyIcons = new HashSet<string>(StringComparer.Ordinal);
                foreach (IEnumerable family in (IEnumerable)legacy.GetField("Products", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null))
                    foreach (object product in family)
                        legacyIcons.Add((string)product.GetType().GetField("Image").GetValue(product));
                Require(legacyIcons.Count == 15, "The legacy nine-round catalog must reference fifteen distinct cues.");
                icons.UnionWith(legacyIcons);
                Require(icons.Count == 20, "Expected 20 distinct target cues across the current four and legacy nine rounds.");
                foreach (string icon in icons.OrderBy(path => path, StringComparer.Ordinal))
                    ValidateIcon(icon, report);
                report.AppendLine("PASS catalog coverage: V4=" + v4Count + ", legacy=" + legacyIcons.Count + ", union=" + icons.Count);
                ValidateCards(rules, report);
                report.AppendLine("Scope: real source PNGs/import settings and production TaskItem prefab; no live Quest/network/rendered headset claim.");
                File.WriteAllText(Path.Combine(OutputDirectory, "validation-" + target + ".txt"), report.ToString());
                Debug.Log("[ShoppingCueValidation] PASS " + target + "\n" + report);
            }
            catch (Exception error)
            {
                File.WriteAllText(Path.Combine(OutputDirectory, "validation-" + target + ".txt"), report + "FAIL: " + error);
                throw;
            }
        }

        private static void ValidateIcon(string path, StringBuilder report)
        {
            Require(File.Exists(path), "Missing cue PNG: " + path);
            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            Require(importer != null && importer.textureType == TextureImporterType.Sprite
                && importer.spriteImportMode == SpriteImportMode.Single, "Cue is not a single Sprite: " + path);
            Require(importer.maxTextureSize <= 512 && !importer.mipmapEnabled && importer.alphaIsTransparency
                && importer.alphaSource == TextureImporterAlphaSource.FromInput, "Cue import memory/alpha contract failed: " + path);
            foreach (string platform in new[] { "Android", "Standalone" })
            {
                TextureImporterPlatformSettings settings = importer.GetPlatformTextureSettings(platform);
                Require(!settings.overridden || settings.maxTextureSize <= 512, "Platform cue size exceeds 512: " + platform + ": " + path);
            }
            Sprite sprite = AssetDatabase.LoadAssetAtPath<Sprite>(path);
            Require(sprite != null && Mathf.Max(sprite.rect.width, sprite.rect.height) >= 256f
                && Mathf.Min(sprite.rect.width, sprite.rect.height) >= 32f, "Cue sprite is empty or too small: " + path);
            Texture2D decoded = null;
            try
            {
                decoded = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
                Require(decoded.LoadImage(File.ReadAllBytes(path)), "PNG decode failed: " + path);
                Color32[] pixels = decoded.GetPixels32();
                int visible = 0, transparent = 0;
                foreach (Color32 pixel in pixels)
                {
                    if (pixel.a > 16) ++visible;
                    if (pixel.a == 0) ++transparent;
                }
                Require(visible > 1024 && transparent > 0, "Cue must contain a complete opaque product and a transparent background: " + path);
                for (int x = 0; x < decoded.width; ++x)
                    Require(pixels[x].a <= 16 && pixels[(decoded.height - 1) * decoded.width + x].a <= 16,
                        "Cue touches its top/bottom edge or has an opaque background: " + path);
                for (int y = 0; y < decoded.height; ++y)
                    Require(pixels[y * decoded.width].a <= 16 && pixels[y * decoded.width + decoded.width - 1].a <= 16,
                        "Cue touches its side edge or has an opaque background: " + path);
                report.AppendLine("PASS " + Path.GetFileName(path) + ": source=" + decoded.width + "x" + decoded.height
                    + ", Sprite=" + sprite.rect.width + "x" + sprite.rect.height + ", transparent="
                    + (100.0 * transparent / pixels.Length).ToString("F2", CultureInfo.InvariantCulture) + "%, alpha border clear, max=512, no mipmaps.");
            }
            finally { if (decoded != null) Object.DestroyImmediate(decoded); }
        }

        private static void ValidateCards(Type rules, StringBuilder report)
        {
            Type controllerType = FindType("GameLogic.Supermarket.TaskShowerController");
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(CardPath);
            Require(prefab != null, "Missing production TaskItem prefab.");
            Scene previewScene = EditorSceneManager.NewPreviewScene();
            GameObject canvasObject = null, cameraObject = null;
            var fontCopies = new List<Object>();
            RenderTexture render = null;
            RenderTexture previous = RenderTexture.active;
            try
            {
                canvasObject = new GameObject("ShoppingCueValidationCanvas", typeof(RectTransform), typeof(Canvas));
                SceneManager.MoveGameObjectToScene(canvasObject, previewScene);
                var canvasRect = (RectTransform)canvasObject.transform;
                canvasRect.sizeDelta = new Vector2(332f, 476f);
                Canvas canvas = canvasObject.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.WorldSpace;
                canvas.sortingOrder = 32000;
                // No original font/material is mutated or saved by this fixture.
                foreach (Vector2 size in new[] { new Vector2(145f, 106f), new Vector2(175f, 220f), new Vector2(175f, 160f) })
                {
                    GameObject card = CreateCard(prefab, canvasObject.transform, controllerType, size, 500, null, fontCopies);
                    Component controller = card.GetComponent(controllerType);
                    Call(controller, "SetProgress", 0, 1);
                    Call(controller, "SetCompletedStatus", false);
                    VerifyGeometry(controller, size, report);
                    Require(!(bool)controllerType.GetProperty("IsCompleted").GetValue(controller), "New card incorrectly starts checked.");
                    Call(controller, "SetProgress", 1, 1);
                    Call(controller, "SetCompletedStatus", true);
                    Require((bool)controllerType.GetProperty("IsCompleted").GetValue(controller), "Completed card does not retain its checkmark state.");
                    var toggle = (Toggle)controllerType.GetField("m_CompletedStatus", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(controller);
                    Require(toggle.isOn, "The actual completion Toggle did not turn on.");
                    Object.DestroyImmediate(card);
                }
#if MANAGER_SERVER
                cameraObject = new GameObject("ShoppingCueValidationCamera", typeof(Camera));
                SceneManager.MoveGameObjectToScene(cameraObject, previewScene);
                Camera camera = cameraObject.GetComponent<Camera>();
                camera.enabled = false;
                camera.scene = previewScene;
                camera.transform.position = new Vector3(0f, 0f, -10f);
                camera.orthographic = true;
                camera.orthographicSize = 238f;
                camera.aspect = 332f / 476f;
                camera.nearClipPlane = .1f;
                camera.farClipPlane = 20f;
                camera.stereoTargetEye = StereoTargetEyeMask.None;
                camera.cullingMask = 1 << 31;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(.16f, .18f, .22f, 1f);
                render = new RenderTexture(996, 1428, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                render.Create();
                camera.targetTexture = render;
                canvas.worldCamera = camera;
                for (int round = 1; round <= 4; ++round)
                {
                    int index = 0;
                    foreach (object task in (IEnumerable)rules.GetMethod("CreateForRound").Invoke(null, new object[] { round }))
                    {
                        Type taskType = task.GetType();
                        int id = (int)taskType.GetField("id").GetValue(task);
                        string icon = (string)taskType.GetField("imageUrl").GetValue(task);
                        GameObject card = CreateCard(prefab, canvasObject.transform, controllerType, new Vector2(145f, 106f), id,
                            AssetDatabase.LoadAssetAtPath<Sprite>(icon), fontCopies);
                        ((RectTransform)card.transform).anchoredPosition = new Vector2((index % 2 == 0 ? -77f : 77f), 168f - (index / 2) * 112f);
                        ++index;
                    }
                    Require(index == 8, "Each round gallery must contain the actual eight catalog targets.");
                    SetLayer(canvasObject, 31);
                    Canvas.ForceUpdateCanvases();
                    camera.Render();
                    RenderTexture.active = render;
                    var image = new Texture2D(render.width, render.height, TextureFormat.RGBA32, false, false);
                    try
                    {
                        image.ReadPixels(new Rect(0, 0, render.width, render.height), 0, 0);
                        image.Apply();
                        File.WriteAllBytes(Path.Combine(OutputDirectory, "R" + round + "-PC-TaskItem-preview.png"), image.EncodeToPNG());
                    }
                    finally { Object.DestroyImmediate(image); }
                    while (canvasObject.transform.childCount > 0) Object.DestroyImmediate(canvasObject.transform.GetChild(0).gameObject);
                }
                report.AppendLine("PASS R1-R4 real TaskItem prefab contact sheets exported; these are isolated card previews, not live application screenshots.");
#else
                ValidateQuestSingleCard(prefab, controllerType, canvasObject.transform, previewScene, fontCopies, report);
#endif
            }
            finally
            {
                RenderTexture.active = previous;
                if (cameraObject != null) Object.DestroyImmediate(cameraObject);
                if (canvasObject != null) Object.DestroyImmediate(canvasObject);
                foreach (Object copy in fontCopies) if (copy != null) Object.DestroyImmediate(copy);
                if (render != null) { render.Release(); Object.DestroyImmediate(render); }
                EditorSceneManager.ClosePreviewScene(previewScene);
            }
        }

#if !MANAGER_SERVER
        private static void ValidateQuestSingleCard(GameObject cardPrefab, Type controllerType, Transform parent,
            Scene previewScene, List<Object> fontCopies, StringBuilder report)
        {
            Type formType = FindType("GameLogic.Supermarket.TaskListForm");
            GameObject source = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/AssetRaw/UI/Client/TaskC/SupermarketTasksListForm.prefab");
            Require(source != null, "Missing actual Quest task form prefab.");
            var sourceContent = (RectTransform)formType.GetField("content").GetValue(source.GetComponent(formType));
            var sourceViewport = (RectTransform)sourceContent.parent;
            Vector2 available = sourceViewport.rect.size;
            Require(Vector2.Distance(available, new Vector2(370.6364f, 683.08f)) < 1f,
                "Re-audit the Quest fixture: its actual viewport dimensions changed: " + available);
            GameObject fixture = null, viewportObject = null, cameraObject = null;
            RenderTexture render = null;
            RenderTexture previous = RenderTexture.active;
            try
            {
                // Inactive component-only fixture: no UIForm OnOpen, task service,
                // network, original font or original scene is involved.
                fixture = new GameObject("QuestCueFormFixture");
                fixture.SetActive(false);
                SceneManager.MoveGameObjectToScene(fixture, previewScene);
                Component form = fixture.AddComponent(formType);
                viewportObject = new GameObject("QuestCueViewport", typeof(RectTransform));
                viewportObject.transform.SetParent(parent, false);
                var viewport = (RectTransform)viewportObject.transform;
                viewport.sizeDelta = available;
                var contentObject = new GameObject("QuestCueContent", typeof(RectTransform), typeof(GridLayoutGroup));
                contentObject.transform.SetParent(viewport, false);
                var content = (RectTransform)contentObject.transform;
                content.anchorMin = content.anchorMax = content.pivot = new Vector2(0f, 1f);
                content.anchoredPosition = Vector2.zero;
                content.sizeDelta = sourceContent.sizeDelta;
                var grid = contentObject.GetComponent<GridLayoutGroup>();
                GridLayoutGroup originalGrid = sourceContent.GetComponent<GridLayoutGroup>();
                grid.cellSize = originalGrid.cellSize;
                grid.spacing = originalGrid.spacing;
                grid.padding = new RectOffset(originalGrid.padding.left, originalGrid.padding.right, originalGrid.padding.top, originalGrid.padding.bottom);
                grid.childAlignment = originalGrid.childAlignment;
                grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
                grid.constraintCount = 2;
                formType.GetField("content").SetValue(form, content);
                Vector2 originalSize = content.sizeDelta;
                RectOffset originalPadding = grid.padding;
                MethodInfo apply = formType.GetMethod("ConfigureQuestSingleCardLayout", BindingFlags.NonPublic | BindingFlags.Instance);
                MethodInfo restore = formType.GetMethod("RestoreQuestSingleCardLayout", BindingFlags.NonPublic | BindingFlags.Instance);
                Require(apply != null && restore != null, "Quest single-card layout entry points are missing.");
                apply.Invoke(form, new object[] { grid });
                Vector2 expanded = available - new Vector2(16f, 16f);
                Require(Vector2.Distance(grid.cellSize, expanded) < .01f && grid.constraintCount == 1,
                    "Quest single card must fill its own viewport with 8 px outer padding.");
                Require(Vector2.Distance(content.rect.size, available) < .01f, "Quest content escapes the viewport.");
                restore.Invoke(form, new object[] { grid });
                Require(grid.cellSize == originalGrid.cellSize && grid.spacing == originalGrid.spacing
                    && grid.padding == originalPadding && grid.childAlignment == originalGrid.childAlignment
                    && grid.constraintCount == 2 && content.sizeDelta == originalSize,
                    "Returning to the original/multi-item list left enlarged Quest layout state.");
                apply.Invoke(form, new object[] { grid });
                Require(Vector2.Distance(grid.cellSize, expanded) < .01f, "Repeated single-card layout accumulated size changes.");

                cameraObject = new GameObject("QuestCuePreviewCamera", typeof(Camera));
                SceneManager.MoveGameObjectToScene(cameraObject, previewScene);
                Camera camera = cameraObject.GetComponent<Camera>();
                camera.enabled = false;
                camera.scene = previewScene;
                camera.transform.position = new Vector3(0f, 0f, -10f);
                camera.orthographic = true;
                camera.orthographicSize = available.y * .5f;
                camera.aspect = available.x / available.y;
                camera.nearClipPlane = .1f;
                camera.farClipPlane = 20f;
                camera.stereoTargetEye = StereoTargetEyeMask.None;
                camera.cullingMask = 1 << 31;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(.16f, .18f, .22f, 1f);
                render = new RenderTexture(Mathf.RoundToInt(available.x * 2f), Mathf.RoundToInt(available.y * 2f), 24,
                    RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                render.Create();
                camera.targetTexture = render;
                ((RectTransform)parent).sizeDelta = available;
                parent.GetComponent<Canvas>().worldCamera = camera;
                foreach (string icon in new[] { "AdGai", "Aoliao_yuanwei" })
                {
                    GameObject card = CreateCard(cardPrefab, content, controllerType, expanded, 500,
                        AssetDatabase.LoadAssetAtPath<Sprite>("Assets/AssetRaw/Actor/Products/Icons/" + icon + ".png"), fontCopies);
                    Component controller = card.GetComponent(controllerType);
                    VerifyGeometry(controller, expanded, report);
                    var picture = (Image)controllerType.GetField("m_ProductImgShower").GetValue(controller);
                    var toggle = (Toggle)controllerType.GetField("m_CompletedStatus", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(controller);
                    Rect pictureBounds = BoundsIn(picture.rectTransform, card.transform);
                    Rect toggleBounds = BoundsIn((RectTransform)toggle.transform, card.transform);
                    Require(toggleBounds.yMin - pictureBounds.yMax >= 4f, "Quest product overlaps the upper completion mark.");
                    Require(Mathf.Abs(pictureBounds.width - (expanded.x - 16f)) < .01f, "Quest picture does not use the widened card.");
                    Rect cardBounds = BoundsIn((RectTransform)card.transform, viewport);
                    Require(cardBounds.xMin >= viewport.rect.xMin + 7.9f && cardBounds.xMax <= viewport.rect.xMax - 7.9f
                        && cardBounds.yMin >= viewport.rect.yMin + 7.9f && cardBounds.yMax <= viewport.rect.yMax - 7.9f,
                        "Quest card falls outside the original viewport or its safe border.");
                    // Use a numeric label in this isolated geometry preview;
                    // its static font copy does not initialize runtime CJK fonts.
                    ((TMP_Text)controllerType.GetField("m_CurrentProgressShower").GetValue(controller)).text = "0/1";
                    // Unity culls the Canvas by its own layer, not only its
                    // descendant Graphics. Match the working PC fixture.
                    SetLayer(parent.gameObject, 31);
                    Canvas.ForceUpdateCanvases();
                    SavePreview(camera, render, "Quest-single-" + icon + "-preview.png");
                    Object.DestroyImmediate(card);
                }
                report.AppendLine("PASS Quest actual-prefab viewport=" + available + ", single card=" + expanded
                    + "; full image width, status/top-Toggle separation, restore/reapply geometry, isolated bottle/wide-package previews.");
            }
            finally
            {
                RenderTexture.active = previous;
                if (cameraObject != null) Object.DestroyImmediate(cameraObject);
                if (viewportObject != null) Object.DestroyImmediate(viewportObject);
                if (fixture != null) Object.DestroyImmediate(fixture);
                if (render != null) { render.Release(); Object.DestroyImmediate(render); }
            }
        }

        private static Rect BoundsIn(RectTransform item, Transform root)
        {
            var corners = new Vector3[4];
            item.GetWorldCorners(corners);
            Vector3[] local = corners.Select(root.InverseTransformPoint).ToArray();
            return Rect.MinMaxRect(local.Min(p => p.x), local.Min(p => p.y), local.Max(p => p.x), local.Max(p => p.y));
        }

        private static void SavePreview(Camera camera, RenderTexture render, string name)
        {
            camera.Render();
            RenderTexture.active = render;
            var image = new Texture2D(render.width, render.height, TextureFormat.RGBA32, false, false);
            try
            {
                image.ReadPixels(new Rect(0, 0, render.width, render.height), 0, 0);
                image.Apply();
                Color32[] pixels = image.GetPixels32();
                Color32 background = pixels[0];
                int drawnPixels = pixels.Count(pixel => Mathf.Abs(pixel.r - background.r)
                    + Mathf.Abs(pixel.g - background.g) + Mathf.Abs(pixel.b - background.b) > 12);
                Require(drawnPixels > 1024, "Quest card preview is blank; inspect Canvas layer/camera visibility: " + name);
                File.WriteAllBytes(Path.Combine(OutputDirectory, name), image.EncodeToPNG());
            }
            finally { Object.DestroyImmediate(image); }
        }
#endif

        private static GameObject CreateCard(GameObject prefab, Transform parent, Type controllerType, Vector2 size, int id, Sprite icon, List<Object> fontCopies)
        {
            GameObject card = Object.Instantiate(prefab, parent, false);
            RectTransform rect = (RectTransform)card.transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(.5f, .5f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = size;
            foreach (TMP_Text text in card.GetComponentsInChildren<TMP_Text>(true))
            {
                if (text.font == null) continue;
                TMP_FontAsset font = Object.Instantiate(text.font);
                font.atlasPopulationMode = AtlasPopulationMode.Static;
                fontCopies.Add(font);
                Material material = Object.Instantiate(text.fontSharedMaterial);
                fontCopies.Add(material);
                text.font = font;
                text.fontSharedMaterial = material;
            }
            Component controller = card.GetComponent(controllerType);
            Require(controller != null, "Production TaskItem has no TaskShowerController.");
            controllerType.GetProperty("m_TaskID").SetValue(controller, id);
            var picture = (Image)controllerType.GetField("m_ProductImgShower").GetValue(controller);
            picture.sprite = icon;
            Call(controller, "SetProgress", 0, 1);
            Call(controller, "SetCompletedStatus", false);
            Canvas.ForceUpdateCanvases();
            return card;
        }

        private static void VerifyGeometry(Component controller, Vector2 size, StringBuilder report)
        {
            Type type = controller.GetType();
            var picture = (Image)type.GetField("m_ProductImgShower").GetValue(controller);
            var text = (TMP_Text)type.GetField("m_CurrentProgressShower").GetValue(controller);
            Canvas.ForceUpdateCanvases();
            var imageCorners = new Vector3[4];
            var textCorners = new Vector3[4];
            picture.rectTransform.GetWorldCorners(imageCorners);
            text.rectTransform.GetWorldCorners(textCorners);
            Transform root = controller.transform;
            float imageBottom = imageCorners.Min(point => root.InverseTransformPoint(point).y);
            float textTop = textCorners.Max(point => root.InverseTransformPoint(point).y);
            Require(imageBottom - textTop >= 3.99f, "Picture/progress overlap at card size " + size + "; gap=" + (imageBottom - textTop));
            Require(picture.preserveAspect && picture.rectTransform.rect.height > 0f, "Cue aspect or positive picture area not preserved.");
            report.AppendLine("PASS card " + size.x + "x" + size.y + ": image/progress gap="
                + (imageBottom - textTop).ToString("F2", CultureInfo.InvariantCulture) + ", preserveAspect, 0/1 and completed Toggle.");
        }

        private static void SetLayer(GameObject root, int layer)
        {
            root.layer = layer;
            foreach (Transform child in root.transform) SetLayer(child.gameObject, layer);
        }

        private static Type FindType(string name) => AppDomain.CurrentDomain.GetAssemblies()
            .Select(assembly => assembly.GetType(name, false)).FirstOrDefault(type => type != null)
            ?? throw new InvalidOperationException("Missing production type " + name);

        private static object Call(object target, string name, params object[] arguments) => target.GetType().GetMethod(name).Invoke(target, arguments);
        private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    }
}
#endif
