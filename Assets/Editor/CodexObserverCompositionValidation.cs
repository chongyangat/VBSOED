#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using System.Text;
using GameMain;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
using UnityGameFramework.Runtime;
using Object = UnityEngine.Object;

namespace Codex.Editor
{
    /// <summary>Render the real PC forms in both asynchronous load orders with an opaque observer image.</summary>
    public static class CodexObserverCompositionValidation
    {
        public static void Validate()
        {
#if MANAGER_SERVER
            Require(!EditorApplication.isPlaying, "Run outside Play Mode.");
            Require(SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null, "A graphics device is required.");
            const string output = "Build/ObserverComposition";
            Directory.CreateDirectory(output);
            GameObject root = null, cameraHost = null, observerHost = null;
            RenderTexture target = null, source = null;
            var report = new StringBuilder();
            try
            {
                root = new GameObject("[Validation] Operator Canvas", typeof(RectTransform), typeof(Canvas));
                root.SetActive(false);
                root.layer = 31;
                var canvas = root.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.WorldSpace;
                canvas.overrideSorting = true;
                canvas.sortingOrder = 0;
                var rootRect = (RectTransform)root.transform;
                rootRect.sizeDelta = new Vector2(1920, 1080);
                cameraHost = new GameObject("[Validation] Observer Composition Camera", typeof(Camera));
                var camera = cameraHost.GetComponent<Camera>();
                camera.enabled = false;
                camera.transform.position = new Vector3(0, 0, -10);
                camera.orthographic = true;
                camera.orthographicSize = 540;
                camera.aspect = 1920f / 1080;
                camera.nearClipPlane = .1f;
                camera.farClipPlane = 20;
                camera.cullingMask = 1 << 31;
                camera.stereoTargetEye = StereoTargetEyeMask.None;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.black;
                canvas.worldCamera = camera;

                var groupHost = new GameObject("UI Group - UI", typeof(RectTransform), typeof(Canvas), typeof(DefaultXRUIGroupHelper));
                groupHost.layer = 31;
                groupHost.transform.SetParent(root.transform, false);
                var groupHelper = groupHost.GetComponent<DefaultXRUIGroupHelper>();
                var groupCanvas = groupHost.GetComponent<Canvas>();
                groupCanvas.worldCamera = camera;
                var layout = PCManagerCanvasLayout.Install(root.transform);
                GameObject shopping = CloneVisual("Assets/AssetRaw/UI/Server/TaskS/SupermarketTasksListForm.prefab", groupHost.transform);
                GameObject config = CloneVisual("Assets/AssetRaw/UI/Server/ManagerLightSettingForm.prefab", groupHost.transform);
                GameObject main = CloneVisual("Assets/AssetRaw/UI/Server/ManagerMainForm.prefab", groupHost.transform);
                RectTransform frame = (RectTransform)main.transform.Find("Main/Frame");
                Require(frame != null, "Production frame must exist.");
                // Opaque probes at positions actually inside the observer rectangle.
                Image shopProbe = Probe(shopping.transform, new Vector2(-180, -110), Color.green);
                Image configProbe = Probe(config.transform, new Vector2(-70, -30), Color.blue);
                root.SetActive(true);
                // Complete lifecycle after Canvas activation, as in a player. Native
                // activation resets a previously inactive nested canvas's sorting state.
                Invoke(groupHelper, "Awake");
                groupHelper.SetDepth(2); // Launcher.unity's actual PC "UI" group.
                Invoke(groupHelper, "Start");
                layout.ApplyReferenceGroups();

                observerHost = new GameObject("[Validation] Observer");
                observerHost.SetActive(false);
                var observer = observerHost.AddComponent<QuestFirstPersonObserver>();
                source = new RenderTexture(640, 360, 0, RenderTextureFormat.ARGB32);
                source.Create();
                RenderTexture previous = RenderTexture.active;
                RenderTexture.active = source;
                GL.Clear(false, true, Color.red);
                RenderTexture.active = previous;
                Set(observer, "m_DisplayFrame", frame);
                Set(observer, "m_OutputTexture", source);
                Set(observer, "m_IsObserving", true);
                Set(observer, "m_HasReceivedPose", true);
                Invoke(observer, "EnsureOutputSurface");
                var surface = Get<RawImage>(observer, "m_OutputSurface");
                Require(!surface.raycastTarget, "Observer must not intercept menu input.");
                Require(surface.GetComponent<GraphicRaycaster>() == null, "Observer canvas must have no raycaster.");

                foreach (Vector2Int pixels in new[] { new Vector2Int(1920, 1080), new Vector2Int(1600, 800), new Vector2Int(1280, 1024) })
                {
                    // Match the production CanvasScaler Expand reference-space calculation.
                    float scale = Mathf.Min(pixels.x / 1920f, pixels.y / 1080f);
                    rootRect.sizeDelta = new Vector2(pixels.x / scale, pixels.y / scale);
                    layout.ApplyReferenceGroups();
                    Require(((RectTransform)groupHost.transform).rect.size == PCManagerCanvasLayout.ReferenceSize,
                        "Authored forms must share the fixed reference rectangle after resize.");
                    camera.orthographicSize = rootRect.rect.height / 2f;
                    camera.aspect = (float)pixels.x / pixels.y;
                    if (target != null) { camera.targetTexture = null; target.Release(); Object.DestroyImmediate(target); }
                    target = new RenderTexture(pixels.x, pixels.y, 24, RenderTextureFormat.ARGB32);
                    target.Create(); camera.targetTexture = target;
                    foreach (bool managerLast in new[] { true, false })
                    {
                        if (managerLast) main.transform.SetAsLastSibling();
                        else { shopping.transform.SetAsLastSibling(); config.transform.SetAsLastSibling(); }
                        Invoke(observer, "EnsureOutputSurface");
                        Canvas.ForceUpdateCanvases();
                        var outputCanvas = surface.GetComponent<Canvas>();
                        Require(groupCanvas.overrideSorting && groupCanvas.sortingOrder == DefaultXRUIGroupHelper.DepthFactor + 2,
                            "Fixture must reproduce the active production UI group sorting.");
                        Require(outputCanvas.overrideSorting && outputCanvas.sortingOrder == groupCanvas.sortingOrder - 1,
                            "Observer must sort below operator forms independent of load order.");
                        camera.Render();
                        Texture2D image = Capture(target);
                        try
                        {
                            string name = pixels.x + "x" + pixels.y + (managerLast ? "-manager-last" : "-menus-last");
                            File.WriteAllBytes(Path.Combine(output, name + ".png"), image.EncodeToPNG());
                            Debug.Log("[ObserverComposition] " + name + ": canvas=" + rootRect.rect
                                + "; main=" + ((RectTransform)main.transform).rect + "; frame=" + frame.rect
                                + "; camera pixelRect=" + camera.pixelRect + "; screen=" + Screen.width + "x" + Screen.height
                                + "; sorting root/group/observer=" + canvas.sortingOrder + "/"
                                + groupCanvas.sortingOrder + "/" + outputCanvas.sortingOrder);
                            RequireColor(image, camera, shopProbe.rectTransform, Color.green, "Shopping List");
                            RequireColor(image, camera, configProbe.rectTransform, Color.blue, "Config");
                            RequireColor(image, camera, frame, Color.red, "Observer opening");
                            report.AppendLine("PASS " + name + ": Shopping List and Config remain visible; observer visible through background opening; no observer raycast.");
                        }
                        finally { Object.DestroyImmediate(image); }

                        // The usual 3P view draws directly behind uGUI, without an observer surface.
                        // Its opening must stay clear too, including the letterboxed aspect ratios.
                        surface.gameObject.SetActive(false);
                        camera.backgroundColor = Color.cyan;
                        camera.Render();
                        Texture2D ordinary = Capture(target);
                        try
                        {
                            RequireColor(ordinary, camera, frame, Color.cyan, "Ordinary scene opening");
                            report.AppendLine("PASS " + pixels + ": ordinary scene opening stays transparent.");
                        }
                        finally
                        {
                            Object.DestroyImmediate(ordinary);
                            camera.backgroundColor = Color.black;
                            surface.gameObject.SetActive(true);
                        }
                    }
                }
                File.WriteAllText(Path.Combine(output, "validation.txt"), report.ToString());
                Debug.Log(report.ToString());
            }
            finally
            {
                if (observerHost != null)
                {
                    var observer = observerHost.GetComponent<QuestFirstPersonObserver>();
                    var surface = Get<RectTransform>(observer, "m_OutputSurfaceTransform");
                    if (surface != null) Object.DestroyImmediate(surface.gameObject);
                    Set(observer, "m_OutputSurfaceTransform", null);
                    Set(observer, "m_OutputSurface", null);
                    Set(observer, "m_OutputTexture", null);
                    Object.DestroyImmediate(observerHost);
                }
                if (root != null) Object.DestroyImmediate(root);
                if (cameraHost != null) Object.DestroyImmediate(cameraHost);
                if (source != null) { source.Release(); Object.DestroyImmediate(source); }
                if (target != null) { target.Release(); Object.DestroyImmediate(target); }
            }
#else
            throw new InvalidOperationException("PC MANAGER_SERVER target required.");
#endif
        }

        private static GameObject CloneVisual(string path, Transform parent)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Require(prefab != null, "Prefab missing: " + path);
            var clone = Object.Instantiate(prefab, parent, false);
            // Parent is inactive. Remove business controllers before any UI activation.
            foreach (MonoBehaviour component in clone.GetComponentsInChildren<MonoBehaviour>(true))
                if (component != null && !(component is UnityEngine.EventSystems.UIBehaviour)) Object.DestroyImmediate(component);
            foreach (Transform child in clone.GetComponentsInChildren<Transform>(true)) child.gameObject.layer = 31;
            return clone;
        }

        private static Image Probe(Transform parent, Vector2 topRightOffset, Color color)
        {
            var host = new GameObject("Visibility probe", typeof(RectTransform), typeof(Image));
            host.layer = 31;
            host.transform.SetParent(parent, false);
            var image = host.GetComponent<Image>();
            image.color = color;
            image.rectTransform.anchorMin = image.rectTransform.anchorMax = new Vector2(1, 1);
            image.rectTransform.anchoredPosition = topRightOffset;
            image.rectTransform.sizeDelta = new Vector2(16, 16);
            return image;
        }

        private static Texture2D Capture(RenderTexture target)
        {
            var previous = RenderTexture.active;
            RenderTexture.active = target;
            var image = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
            image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0); image.Apply();
            RenderTexture.active = previous;
            return image;
        }

        private static void RequireColor(Texture2D image, Camera camera, RectTransform rect, Color expected, string label)
        {
            Vector2 point = RectTransformUtility.WorldToScreenPoint(camera, rect.TransformPoint(rect.rect.center));
            Debug.Log("[ObserverComposition] " + label + " screen sample=" + point + "; world="
                + rect.TransformPoint(rect.rect.center));
            Require(point.x >= 0 && point.y >= 0 && point.x < image.width && point.y < image.height, label + " must fit viewport.");
            Color actual = image.GetPixel((int)point.x, (int)point.y);
            Require(Mathf.Abs(actual.r - expected.r) + Mathf.Abs(actual.g - expected.g) + Mathf.Abs(actual.b - expected.b) < .12f,
                label + " is covered or missing: " + actual + "; expected " + expected);
        }
        private static void Set(object owner, string name, object value) => owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(owner, value);
        private static T Get<T>(object owner, string name) => (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(owner);
        private static void Invoke(object owner, string name) => owner.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(owner, null);
        private static void Require(bool condition, string reason) { if (!condition) throw new InvalidOperationException(reason); }
    }
}
#endif
