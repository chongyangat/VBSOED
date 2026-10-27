#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Codex.Editor
{
    /// <summary>Native uGUI draw/raycast check; no scene assets, Quest commands or recording changes.</summary>
    public static class CodexOperatorPanelFocusValidation
    {
        public static void ValidateNineRoundShoppingUpdate()
        {
            CodexShoppingTeaIconTools.ExportResearchProductIcons();
            ValidateNineRoundState();
        }

        public static void ValidateNineRoundState()
        {
            CodexFixedProductLayoutValidation.Validate();
            CodexShoppingRecordingValidation.Validate();
            Validate();
        }

        public static void ValidateLayoutShoppingUpdate()
        {
            CodexShoppingTeaIconTools.ExportResearchTeaIcons();
            CodexShoppingRecordingValidation.Validate();
            Validate();
        }

        public static void ValidateWithConfirmedTeaIcon()
        {
            CodexShoppingTeaIconTools.ExportConfirmedIcon();
            Validate();
        }

        [MenuItem("Tools/Codex/Validate Operator Panel Focus")]
        public static void Validate()
        {
#if MANAGER_SERVER
            Require(SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null,
                "Run with a graphics device (omit -nographics) for native uGUI raycast validation.");
            Require(!EditorApplication.isPlaying, "Run outside Play Mode.");
            string output = Path.GetFullPath("Build/OperatorPanelFocus/validation.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            var report = new StringBuilder();
            GameObject form = null, cameraObject = null, eventObject = null;
            RenderTexture target = null;
            EventSystem previousEvents = EventSystem.current;
            bool registeredEditorEvents = false;
            try
            {
                foreach (string name in new[] { "EyeMotionCalibrationManager", "EyeTrackingValidationManager" })
                {
                    Type type = FindType("GameMain." + name);
                    object manager = type.GetProperty("Instance").GetValue(null);
                    Require(manager == null || !(bool)type.GetProperty("IsRunning").GetValue(manager),
                        "An existing calibration/assessment is running; leave it untouched.");
                }
                form = new GameObject("[Validation] Operator Panels", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
                form.layer = 31;
                ((RectTransform)form.transform).sizeDelta = new Vector2(1920f, 1080f);
                Canvas canvas = form.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.WorldSpace;
                cameraObject = new GameObject("[Validation] Operator Camera", typeof(Camera));
                Camera camera = cameraObject.GetComponent<Camera>();
                camera.enabled = false;
                camera.transform.position = new Vector3(0f, 0f, -10f);
                camera.orthographic = true;
                camera.orthographicSize = 540f;
                camera.aspect = 1920f / 1080f;
                camera.nearClipPlane = 0.1f;
                camera.farClipPlane = 20f;
                camera.cullingMask = 1 << 31;
                camera.stereoTargetEye = StereoTargetEyeMask.None;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(.025f, .055f, .09f);
                target = new RenderTexture(1920, 1080, 24, RenderTextureFormat.ARGB32);
                target.Create();
                camera.targetTexture = target;
                canvas.worldCamera = camera;
                eventObject = new GameObject("[Validation] Event System", typeof(EventSystem));
                EventSystem events = eventObject.GetComponent<EventSystem>();
                // EventSystem has no ExecuteAlways, so edit-mode fixtures do not
                // receive OnEnable automatically. Its current setter only reorders
                // registered systems; it cannot register this temporary instance.
                if (!IsRegistered(events))
                {
                    InvokeEventLifecycle(events, "OnEnable");
                    registeredEditorEvents = true;
                }
                EventSystem.current = events;
                GraphicRaycaster raycaster = form.GetComponent<GraphicRaycaster>();
                TMP_FontAsset font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>("Assets/Arts/Fonts/AlibabaPuHuiTi-2-45-Light SDF.asset");
                Require(font != null, "The production operator font must load.");

                // Never activate prefab business scripts: their teardown expects the live game resource manager.
                form.SetActive(false);
                GameObject shopping = CreateShoppingList(form.transform, font);
                form.SetActive(true);
                Component head = Add(form, "ManagerEyeMotionCalibrationPanel");
                Invoke(head, "Open", font, (Func<string>)(() => null), (Func<bool>)(() => false));
                Component validation = Add(form, "ManagerEyeTrackingValidationPanel");
                Invoke(validation, "Open", font, (Func<string>)(() => null), (Func<bool>)(() => false), head);
                Component vision = Add(form, "ManagerVisionSimulationPanel");
                Invoke(vision, "Open", font, (Func<string>)(() => null));
                Component system = Add(form, "ManagerQuestSystemEyeCalibrationPanel");
                Invoke(system, "Open", font, (Func<string>)(() => "Validation only"), head, validation, vision, null);
                GameObject validationRoot = Field<GameObject>(validation, "m_Root");
                GameObject headRoot = Field<GameObject>(head, "m_Root");
                GameObject launcher = Field<GameObject>(vision, "m_Launcher");
                GameObject window = Field<GameObject>(vision, "m_Window");
                GameObject validationLauncher = Field<GameObject>(validation, "m_Launcher");
                GameObject headLauncher = Field<GameObject>(head, "m_Launcher");
                GameObject systemLauncher = Field<GameObject>(system, "m_Launcher");
                Button validationStart = Field<Button>(validation, "m_Start");
                Button headStart = Field<Button>(head, "m_Start");

                GameObject systemRoot = Field<GameObject>(system, "m_Root");
                GameObject[] panels = { headRoot, validationRoot, window, systemRoot };
                GameObject[] launchers = { systemLauncher, launcher, validationLauncher, headLauncher };
                // Include the reference-space sizes produced by CanvasScaler Expand
                // at 1600x800 and 1280x1024, not only 16:9 fixture canvases.
                foreach (Vector2Int size in new[] { new Vector2Int(1920, 1080), new Vector2Int(1600, 900),
                    new Vector2Int(1280, 720), new Vector2Int(2160, 1080), new Vector2Int(1920, 1536) })
                {
                    ((RectTransform)form.transform).sizeDelta = size;
                    camera.orthographicSize = size.y / 2f;
                    camera.aspect = (float)size.x / size.y;
                    camera.targetTexture = null;
                    target.Release(); Object.DestroyImmediate(target);
                    target = new RenderTexture(size.x, size.y, 24, RenderTextureFormat.ARGB32);
                    target.Create(); camera.targetTexture = target;
                    Invoke(head, "Collapse"); Invoke(validation, "Collapse"); Invoke(vision, "Collapse");
                    if (Field<bool>(system, "m_ShowDetails")) Invoke(system, "ToggleDetails");
                    Invoke(head, "Refresh"); Invoke(validation, "Refresh"); Invoke(system, "Refresh");
                    Canvas.ForceUpdateCanvases();
                    RequireClearShoppingColumn(form.transform, shopping, panels, size);
                    RequireHit(headLauncher, raycaster, camera, events);
                    RequireHit(validationLauncher, raycaster, camera, events);
                    RequireHit(launcher.transform.Find("Configure").gameObject, raycaster, camera, events);
                    RequireHit(launcher.transform.Find("Stop").gameObject, raycaster, camera, events);
                    RequireHit(systemLauncher.transform.Find("ToggleSystemEyeCalibrationDetails").gameObject, raycaster, camera, events);
                    RequireToolbarRow(form.transform, launchers, size);
                    SavePreview(camera, target, "operator-collapsed-" + size.x + "x" + size.y + ".png");

                    Click(validationLauncher, raycaster, camera, events);
                    Invoke(system, "Refresh"); Invoke(vision, "Refresh");
                    RequireHit(validationStart.gameObject, raycaster, camera, events);
                    Require(validationRoot.transform.GetSiblingIndex() == form.transform.childCount - 1,
                        "Background refresh must not steal assessment focus.");
                    RequireClearShoppingColumn(form.transform, shopping, panels, size);
                    report.AppendLine("PASS " + size + ": assessment Start receives native raycast; refresh preserves focus.");

                    Invoke(vision, "Expand", true);
                    RequireClearShoppingColumn(form.transform, shopping, panels, size);
                    RequireHit(headLauncher, raycaster, camera, events);
                    RequireHit(validationLauncher, raycaster, camera, events);
                    Click(headLauncher, raycaster, camera, events);
                    Invoke(validation, "Refresh"); Invoke(system, "Refresh");
                    Require(!validationRoot.activeSelf, "Retain the exclusive head/13-point expanded-space rule.");
                    RequireHit(headStart.gameObject, raycaster, camera, events);
                    RequireClearShoppingColumn(form.transform, shopping, panels, size);

                    Invoke(vision, "Expand", true);
                    Require(!headRoot.activeSelf && !validationRoot.activeSelf,
                        "Switching tools must collapse previous windows without hiding toolbar entrances.");
                    RequireToolbarRow(form.transform, launchers, size);
                    window.transform.SetAsFirstSibling();
                    TMP_InputField input = window.transform.Find("RightValue5").GetComponent<TMP_InputField>();
                    events.SetSelectedGameObject(input.gameObject);
                    RequireHit(input.gameObject, raycaster, camera, events);
                    Require(events.currentSelectedGameObject == input.gameObject,
                        "Panel focus must preserve actual text-field selection.");
                    events.SetSelectedGameObject(null);
                    // Preview the selected tool alone after the overlap/focus check.
                    Invoke(head, "Collapse"); Invoke(validation, "Collapse");
                    Invoke(vision, "Expand", true); Invoke(system, "Refresh");
                    RequireClearShoppingColumn(form.transform, shopping, panels, size);
                    SavePreview(camera, target, "operator-vision-" + size.x + "x" + size.y + ".png");

                    // Restore the competing expanded panel to exercise the F10 switch.
                    Invoke(head, "SetExpanded", true); Invoke(validation, "Refresh");
                    // The null directory callback prevents launching any device task.
                    Invoke(validation, "ToggleTask"); Invoke(vision, "Refresh");
                    RequireHit(validationStart.gameObject, raycaster, camera, events);
                    Require(!(bool)head.GetType().GetProperty("IsExpanded").GetValue(head),
                        "F10 must switch away from expanded head-motion controls.");
                    RequireClearShoppingColumn(form.transform, shopping, panels, size);
                    Invoke(system, "ShowBlocked");
                    RequireHit(systemLauncher.transform.Find("ToggleSystemEyeCalibrationDetails").gameObject,
                        raycaster, camera, events);
                    RequireClearShoppingColumn(form.transform, shopping, panels, size);
                    RequireToolbarRow(form.transform, launchers, size);
                    report.AppendLine("PASS " + size + ": horizontal toolbar ordered system/vision/assessment/head-motion; all panel states leave actual Shopping List column clear and stay within lower 68%; head/vision input/F10/system controls are reachable.");
                }
                report.AppendLine("PASS production prefabs/font used; no recording or Quest task was started.");
                File.WriteAllText(output, report.ToString());
                Debug.Log("[OperatorPanelFocusValidation] " + report + "Output: " + output);
            }
            catch (Exception error)
            {
                File.WriteAllText(output, report + "FAIL: " + error);
                throw;
            }
            finally
            {
                if (eventObject != null)
                {
                    EventSystem events = eventObject.GetComponent<EventSystem>();
                    if (registeredEditorEvents && IsRegistered(events))
                        InvokeEventLifecycle(events, "OnDisable");
                    Object.DestroyImmediate(eventObject);
                }
                // null is not accepted by the uGUI current setter. Removing the
                // temporary system already reveals the previous registered system.
                if (previousEvents != null && IsRegistered(previousEvents) && EventSystem.current != previousEvents)
                    EventSystem.current = previousEvents;
                if (form != null) Object.DestroyImmediate(form);
                if (cameraObject != null) Object.DestroyImmediate(cameraObject);
                if (target != null) { target.Release(); Object.DestroyImmediate(target); }
            }
#else
            throw new InvalidOperationException("Operator panel validation requires MANAGER_SERVER (PC target).");
#endif
        }

        private static GameObject CreateShoppingList(Transform parent, TMP_FontAsset font)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(
                "Assets/AssetRaw/UI/Server/TaskS/SupermarketTasksListForm.prefab");
            Require(prefab != null, "Production Shopping List prefab must load.");
            GameObject shopping = Object.Instantiate(prefab, parent, false);
            Component controller = shopping.GetComponent(FindType("GameLogic.Supermarket.TaskListForm"));
            Require(controller != null, "Production shopping controller must exist.");
            Transform content = (Transform)controller.GetType().GetField("content").GetValue(controller);
            GameObject itemPrefab = (GameObject)controller.GetType().GetField("taskShowerPrefab").GetValue(controller);
            // Populate only visual prefab fields: never invoke OnOpen, network requests or resource loading.
            foreach (string icon in new[] { "BaiChun_zhenren", "HongNiu", "LeShi_YuanWei", "Qdi_caomei", "DongFangBaicha" })
            {
                GameObject item = Object.Instantiate(itemPrefab, content, false);
                Component shower = item.GetComponent(FindType("GameLogic.Supermarket.TaskShowerController"));
                Image product = (Image)shower.GetType().GetField("m_ProductImgShower").GetValue(shower);
                Sprite sprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/AssetRaw/Actor/Products/Icons/" + icon + ".png");
                Require(sprite != null, "Production shopping icon must load: " + icon);
                product.sprite = sprite;
                TextMeshProUGUI progress = (TextMeshProUGUI)shower.GetType().GetField("m_CurrentProgressShower").GetValue(shower);
                progress.text = "0/ 1";
                Object.DestroyImmediate(shower);
            }
            Object.DestroyImmediate(controller);
            foreach (Transform child in shopping.GetComponentsInChildren<Transform>(true)) child.gameObject.layer = 31;
            foreach (TMP_Text label in shopping.GetComponentsInChildren<TMP_Text>(true)) label.font = font;
            return shopping;
        }

        private static Rect BoundsIn(Transform parent, RectTransform rect)
        {
            var corners = new Vector3[4]; rect.GetWorldCorners(corners);
            Vector2 minimum = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
            Vector2 maximum = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
            foreach (Vector3 corner in corners)
            {
                Vector2 local = parent.InverseTransformPoint(corner);
                minimum = Vector2.Min(minimum, local); maximum = Vector2.Max(maximum, local);
            }
            return Rect.MinMaxRect(minimum.x, minimum.y, maximum.x, maximum.y);
        }

        private static void RequireToolbarRow(Transform parent, GameObject[] launchers, Vector2Int size)
        {
            float previousRight = -size.x / 2f;
            float baseline = float.NaN;
            foreach (GameObject launcher in launchers)
            {
                Require(launcher.activeInHierarchy, "Every toolbar entrance must remain visible while another window is open: " + launcher.name);
                Rect bounds = BoundsIn(parent, (RectTransform)launcher.transform);
                Require(bounds.xMin >= previousRight - .1f && bounds.xMax <= size.x / 2f + .1f,
                    "Bottom toolbar must be nonoverlapping and ordered left-to-right at " + size);
                Require(bounds.yMin >= -size.y / 2f && bounds.yMax <= -size.y / 2f + 59f,
                    "Collapsed controls must occupy only the bottom toolbar row at " + size);
                if (!float.IsNaN(baseline)) Require(Mathf.Abs(bounds.yMin - baseline) < .1f,
                    "Toolbar entries must share a common baseline.");
                baseline = bounds.yMin; previousRight = bounds.xMax;
            }
        }

        private static void RequireClearShoppingColumn(Transform parent, GameObject shopping, GameObject[] panels, Vector2Int size)
        {
            Canvas.ForceUpdateCanvases();
            // Include children because the authored shopping Content extends below its root rect.
            float shoppingLeft = float.PositiveInfinity;
            foreach (RectTransform child in shopping.GetComponentsInChildren<RectTransform>(false))
                shoppingLeft = Mathf.Min(shoppingLeft, BoundsIn(parent, child).xMin);
            foreach (GameObject panel in panels)
            {
                if (!panel.activeInHierarchy) continue;
                Rect bounds = BoundsIn(parent, (RectTransform)panel.transform);
                Require(bounds.xMax + 1f < shoppingLeft, panel.name + " overlaps the actual Shopping List column at " + size);
                Require(bounds.xMin >= -size.x / 2f - .5f && bounds.yMin >= -size.y / 2f - .5f,
                    panel.name + " extends outside the viewport at " + size);
                Require(bounds.yMax <= -size.y / 2f + size.y * .68f + .5f,
                    panel.name + " overlaps the upper recording-control region at " + size);
            }
        }

        private static void SavePreview(Camera camera, RenderTexture target, string name)
        {
            Canvas.ForceUpdateCanvases(); camera.Render();
            RenderTexture previous = RenderTexture.active;
            Texture2D image = null;
            try
            {
                RenderTexture.active = target;
                image = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
                image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0); image.Apply();
                File.WriteAllBytes(Path.Combine("Build/OperatorPanelFocus", name), image.EncodeToPNG());
            }
            finally { RenderTexture.active = previous; if (image != null) Object.DestroyImmediate(image); }
        }

        private static bool IsRegistered(EventSystem events)
        {
            var systems = (List<EventSystem>)typeof(EventSystem).GetField("m_EventSystems",
                BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            return events != null && systems.Contains(events);
        }

        private static void InvokeEventLifecycle(EventSystem events, string method) =>
            typeof(EventSystem).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(events, null);

        private static Component Add(GameObject form, string name) => form.AddComponent(FindType("GameLogic." + name));
        private static T Field<T>(object owner, string name) => (T)owner.GetType()
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(owner);
        private static void Invoke(object owner, string name, params object[] args) => owner.GetType()
            .GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Invoke(owner, args);
        private static Type FindType(string name)
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type type = assembly.GetType(name, false);
                if (type != null) return type;
            }
            throw new InvalidOperationException("Type not loaded: " + name);
        }
        private static Vector2 Center(GameObject control, Camera camera) =>
            RectTransformUtility.WorldToScreenPoint(camera,
                control.transform.TransformPoint(((RectTransform)control.transform).rect.center));
        private static GameObject Hit(GameObject control, GraphicRaycaster raycaster, Camera camera, EventSystem events)
        {
            Canvas.ForceUpdateCanvases();
            camera.Render();
            var hits = new List<RaycastResult>();
            raycaster.Raycast(new PointerEventData(events) { position = Center(control, camera) }, hits);
            return hits.Count == 0 ? null : hits[0].gameObject;
        }
        private static void RequireHit(GameObject control, GraphicRaycaster raycaster, Camera camera, EventSystem events)
        {
            GameObject hit = Hit(control, raycaster, camera, events);
            Require(hit == control, control.name + " must receive the raycast; actual: " + (hit == null ? "none" : hit.name));
        }
        private static void Click(GameObject control, GraphicRaycaster raycaster, Camera camera, EventSystem events)
        {
            RequireHit(control, raycaster, camera, events);
            var pointer = new PointerEventData(events) { position = Center(control, camera), button = PointerEventData.InputButton.Left };
            ExecuteEvents.Execute(control, pointer, ExecuteEvents.pointerDownHandler);
            ExecuteEvents.Execute(control, pointer, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.Execute(control, pointer, ExecuteEvents.pointerClickHandler);
            Require(!pointer.used, "Panel focus must not consume the button pointer event.");
        }
        private static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException(message); }
    }
}
#endif
