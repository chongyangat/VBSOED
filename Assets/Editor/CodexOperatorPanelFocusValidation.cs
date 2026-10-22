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
                target = new RenderTexture(1920, 1080, 24, RenderTextureFormat.ARGB32);
                target.Create();
                camera.targetTexture = target;
                canvas.worldCamera = camera;
                eventObject = new GameObject("[Validation] Event System", typeof(EventSystem));
                EventSystem events = eventObject.GetComponent<EventSystem>();
                EventSystem.current = events;
                GraphicRaycaster raycaster = form.GetComponent<GraphicRaycaster>();
                TMP_FontAsset font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>("Assets/Arts/Fonts/AlibabaPuHuiTi-2-45-Light SDF.asset");
                Require(font != null, "The production operator font must load.");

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
                Button validationStart = Field<Button>(validation, "m_Start");
                Button headStart = Field<Button>(head, "m_Start");

                Click(validationRoot.transform.Find("Expand").gameObject, raycaster, camera, events);
                Invoke(system, "Refresh");
                // Reproduce the old ordering at the exact start-button position,
                // then restore focus through the production expansion path.
                validationRoot.transform.SetAsFirstSibling();
                GameObject oldHit = Hit(validationStart.gameObject, raycaster, camera, events);
                Require(oldHit != null && oldHit.transform.IsChildOf(launcher.transform),
                    "The test must reproduce the Vision launcher intercepting the 13-point start button.");
                report.AppendLine("PASS old overlap reproduced: 13-point Start is covered by " + oldHit.name);
                Invoke(validation, "SetExpanded", true);
                Invoke(vision, "Refresh");
                RequireHit(validationStart.gameObject, raycaster, camera, events);
                report.AppendLine("PASS expanding 13-point assessment exposes its real Start button; refresh does not steal focus.");

                Invoke(vision, "Expand", true);
                Click(headRoot.transform.Find("Expand").gameObject, raycaster, camera, events);
                Invoke(validation, "Refresh");
                Invoke(system, "Refresh");
                Require(!validationRoot.activeSelf, "Retain the exclusive head/13-point expanded-space rule.");
                RequireHit(headStart.gameObject, raycaster, camera, events);
                report.AppendLine("PASS head-motion expansion raises its Start button above the expanded Vision window.");

                TMP_InputField input = window.transform.Find("RightValue5").GetComponent<TMP_InputField>();
                events.SetSelectedGameObject(input.gameObject);
                RequireHit(input.gameObject, raycaster, camera, events);
                Require(events.currentSelectedGameObject == input.gameObject,
                    "Panel focus must preserve the actual text-field selection.");
                report.AppendLine("PASS selecting a Vision parameter raises its whole panel and keeps text entry selected.");
                events.SetSelectedGameObject(null);

                // Update maps F10 to this handler. The null directory callback
                // guarantees this check cannot start a device task even if a Quest is ready.
                Invoke(validation, "ToggleTask");
                Invoke(vision, "Refresh");
                RequireHit(validationStart.gameObject, raycaster, camera, events);
                Require(!(bool)head.GetType().GetProperty("IsExpanded").GetValue(head),
                    "F10 must switch away from the expanded head-motion panel.");
                report.AppendLine("PASS F10 dispatch handler raises 13-point controls and collapses head-motion controls.");

                Invoke(system, "ShowBlocked");
                GameObject systemRoot = Field<GameObject>(system, "m_Root");
                RequireHit(systemRoot.transform.Find("ToggleSystemEyeCalibrationDetails").gameObject,
                    raycaster, camera, events);
                report.AppendLine("PASS system-calibration status opens in front; no task was started.");
                report.AppendLine("PASS native Unity Canvas/GraphicRaycaster validation at 1920x1080.");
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
                if (eventObject != null) Object.DestroyImmediate(eventObject);
                EventSystem.current = previousEvents;
                if (form != null) Object.DestroyImmediate(form);
                if (cameraObject != null) Object.DestroyImmediate(cameraObject);
                if (target != null) { target.Release(); Object.DestroyImmediate(target); }
            }
#else
            throw new InvalidOperationException("Operator panel validation requires MANAGER_SERVER (PC target).");
#endif
        }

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
