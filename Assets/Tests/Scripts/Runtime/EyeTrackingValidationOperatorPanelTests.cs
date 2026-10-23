#if MANAGER_SERVER
using System;
using System.Collections.Generic;
using System.Reflection;
using System.IO;
using GameLogic;
using GameMain;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Project.Test
{
    public class EyeTrackingValidationOperatorPanelTests
    {
        private readonly List<GameObject> m_Objects = new List<GameObject>();

        [TearDown]
        public void Cleanup()
        {
            // Clear simulated activity before destroying a manager, so teardown
            // cannot send a cancellation to an unrelated running editor network.
            foreach (GameObject item in m_Objects)
            {
                if (item == null) continue;
                var validation = item.GetComponent<EyeTrackingValidationManager>();
                var headMotion = item.GetComponent<EyeMotionCalibrationManager>();
                if (validation != null) SetProperty(validation, "IsRunning", false);
                if (headMotion != null) SetProperty(headMotion, "IsRunning", false);
            }
            for (int i = m_Objects.Count - 1; i >= 0; i--)
                if (m_Objects[i] != null) Object.DestroyImmediate(m_Objects[i]);
            m_Objects.Clear();
        }

        [Test]
        public void OpeningAndExpandingNeverAllocateARecordingFolderOrStartTask()
        {
            if (EyeTrackingValidationManager.Instance != null) Assert.Ignore("Requires no existing validation manager.");
            int directories = 0;
            ManagerEyeTrackingValidationPanel panel = Create(() => { directories++; return "not-used"; });
            Assert.IsFalse(Field<GameObject>(panel, "m_Details").activeSelf);
            Field<GameObject>(panel, "m_Launcher").GetComponent<Button>().onClick.Invoke();
            Assert.IsTrue(Field<GameObject>(panel, "m_Details").activeSelf);
            Assert.AreEqual(0, directories);
            Assert.IsNull(EyeTrackingValidationManager.Instance);
            Assert.That(Field<TextMeshProUGUI>(panel, "m_ToggleLabel").text, Does.Contain("13点眼动评估 [F10]"));
            panel.Close();
            Assert.IsFalse(Field<GameObject>(panel, "m_Root").activeSelf);
            Assert.IsNull(Field<Func<string>>(panel, "m_ResolveDirectory"));
        }

        [Test]
        public void RunningHeadTaskRejectsValidationBeforeResolvingDirectory()
        {
            if (EyeMotionCalibrationManager.Instance != null || EyeTrackingValidationManager.Instance != null)
                Assert.Ignore("Requires no existing short-task managers.");
            EyeMotionCalibrationManager head = Make("Head manager").AddComponent<EyeMotionCalibrationManager>();
            SetProperty(head, "IsRunning", true);
            int directories = 0;
            ManagerEyeTrackingValidationPanel panel = Create(() => { directories++; return "not-used"; });
            Invoke(panel, "ToggleTask");
            Assert.AreEqual(0, directories);
            Assert.IsNull(EyeTrackingValidationManager.Instance);
            Assert.IsTrue(head.IsRunning, "Refusing the new task must not cancel the old one.");
            Assert.That(Field<TextMeshProUGUI>(panel, "m_Status").text, Does.Contain("头动标定任务正在进行"));
            Assert.IsFalse(Field<Button>(panel, "m_Start").interactable);
        }

        [Test]
        public void RunningStatusShowsActualRoundPointTimingAndSampleCount()
        {
            if (EyeTrackingValidationManager.Instance != null) Assert.Ignore("Requires no existing validation manager.");
            EyeTrackingValidationManager manager = Make("Validation manager").AddComponent<EyeTrackingValidationManager>();
            SetProperty(manager, "IsRunning", true);
            SetProperty(manager, "ReceivedSampleCount", (ulong)123);
            SetProperty(manager, "Status", new EyeTrackingValidationStatus {
                Stage = EyeTrackingValidationStage.Measuring, Elapsed = 83, TrialElapsed = 3,
                TrialIndex = 14, TargetIndex = 8, Repetition = 1 });
            SetProperty(manager, "OutputPath", "C:/example/session/EyeTrackingValidation.csv");
            ManagerEyeTrackingValidationPanel panel = Create(() => "not-used");
            Invoke(panel, "SetExpanded", true);
            Invoke(panel, "Refresh");
            string status = Field<TextMeshProUGUI>(panel, "m_Status").text;
            Assert.That(status, Does.Contain("测量期").And.Contain("123").And.Contain("122 秒"));
            Assert.That(status, Does.Contain("第 2/3 轮").And.Contain("第 2/13 点").And.Contain("目标ID 8").And.Contain("2.0 秒"));
            Assert.That(Field<TextMeshProUGUI>(panel, "m_Output").text, Does.Contain(manager.OutputPath));
            Assert.IsTrue(Field<Button>(panel, "m_Start").interactable, "Cancellation stays enabled even if Quest readiness is lost.");
            Assert.That(Field<TextMeshProUGUI>(panel, "m_StartLabel").text, Does.Contain("取消评估"));
        }

        [Test]
        public void ValidationPanelAndOldTaskUseExclusiveExpandedSpace()
        {
            GameObject form = Make("ManagerMainForm", true);
            ((RectTransform)form.transform).sizeDelta = new Vector2(1920f, 1080f);
            ManagerEyeMotionCalibrationPanel old = form.AddComponent<ManagerEyeMotionCalibrationPanel>();
            old.Open(null, () => null, () => false);
            ManagerEyeTrackingValidationPanel panel = form.AddComponent<ManagerEyeTrackingValidationPanel>();
            panel.Open(null, () => null, () => false, old);
            Invoke(old, "SetExpanded", true);
            Invoke(panel, "Refresh");
            Assert.IsFalse(Field<GameObject>(panel, "m_Root").activeSelf);
            Invoke(panel, "SetExpanded", true);
            Invoke(panel, "Refresh");
            Assert.IsFalse(old.IsExpanded);
            Assert.IsTrue(Field<GameObject>(panel, "m_Root").activeSelf);
            RectTransform rect = Field<RectTransform>(panel, "m_RootRect");
            Assert.GreaterOrEqual(rect.anchoredPosition.y,
                ManagerOperatorPanelLayout.PopupBottom((RectTransform)form.transform),
                "Expanded controls must open above the permanent bottom toolbar.");
            Assert.IsTrue(Field<GameObject>(old, "m_Launcher").activeSelf);
            Assert.IsTrue(Field<GameObject>(panel, "m_Launcher").activeSelf);
            Assert.LessOrEqual(rect.anchoredPosition.y + rect.rect.height * rect.localScale.y, 1080f * 0.68f,
                "The Record controls in the upper third stay clear.");
            Assert.LessOrEqual(rect.anchoredPosition.x + rect.rect.width * rect.localScale.x,
                1920f - ManagerOperatorPanelLayout.ShoppingListColumn + .1f,
                "Expanded controls must leave the complete Shopping List column unobstructed.");
        }

        [Test]
        public void ExpandingCalibrationPanelsRaisesThemAboveTheLaterCreatedVisionLauncher()
        {
            GameObject form = Make("ManagerMainForm", true);
            ((RectTransform)form.transform).sizeDelta = new Vector2(1920f, 1080f);
            ManagerEyeMotionCalibrationPanel head = form.AddComponent<ManagerEyeMotionCalibrationPanel>();
            head.Open(null, () => null, () => false);
            ManagerEyeTrackingValidationPanel validation = form.AddComponent<ManagerEyeTrackingValidationPanel>();
            validation.Open(null, () => null, () => false, head);
            ManagerVisionSimulationPanel vision = form.AddComponent<ManagerVisionSimulationPanel>();
            vision.Open(null, () => null);
            GameObject launcher = Field<GameObject>(vision, "m_Launcher");
            GameObject validationRoot = Field<GameObject>(validation, "m_Root");
            GameObject headRoot = Field<GameObject>(head, "m_Root");
            Assert.Greater(launcher.transform.GetSiblingIndex(), validationRoot.transform.GetSiblingIndex(),
                "Reproduce the production creation order that used to cover the 13-point controls.");

            Field<GameObject>(validation, "m_Launcher").GetComponent<Button>().onClick.Invoke();
            Assert.AreEqual(form.transform.childCount - 1, validationRoot.transform.GetSiblingIndex());
            Invoke(vision, "Refresh");
            Assert.AreEqual(form.transform.childCount - 1, validationRoot.transform.GetSiblingIndex(),
                "A background status refresh must not take focus away from the operator.");

            Field<GameObject>(head, "m_Launcher").GetComponent<Button>().onClick.Invoke();
            Assert.AreEqual(form.transform.childCount - 1, headRoot.transform.GetSiblingIndex());
            Invoke(validation, "Refresh");
            Assert.IsFalse(validationRoot.activeSelf, "Retain the existing shared-space rule.");
            validation.ShowRecordingBlocked("test warning");
            Assert.IsTrue(validationRoot.activeSelf);
            Assert.IsFalse(head.IsExpanded);
            Assert.AreEqual(form.transform.childCount - 1, validationRoot.transform.GetSiblingIndex(),
                "Programmatic expansion (also used by F10) must raise the warning and task controls.");
        }

        [TestCase(1920, 1080)]
        [TestCase(1600, 900)]
        [TestCase(1280, 720)]
        public void FourOperatorEntrancesStayInOneBottomRow(int width, int height)
        {
            GameObject form = Make("ManagerMainForm", true);
            ((RectTransform)form.transform).sizeDelta = new Vector2(width, height);
            var head = form.AddComponent<ManagerEyeMotionCalibrationPanel>();
            head.Open(null, () => null, () => false);
            var assessment = form.AddComponent<ManagerEyeTrackingValidationPanel>();
            assessment.Open(null, () => null, () => false, head);
            var vision = form.AddComponent<ManagerVisionSimulationPanel>();
            vision.Open(null, () => null);
            var system = form.AddComponent<ManagerQuestSystemEyeCalibrationPanel>();
            system.Open(null, () => "Validation only", head, assessment, vision);
            Component[] panels = { system, vision, assessment, head };
            float previousRight = 0f;
            foreach (Component panel in panels)
            {
                RectTransform entrance = (RectTransform)Field<GameObject>(panel, "m_Launcher").transform;
                Assert.That(entrance.anchoredPosition.x, Is.GreaterThanOrEqualTo(previousRight));
                Assert.That(entrance.anchoredPosition.y, Is.EqualTo(ManagerOperatorPanelLayout.ToolbarBottom));
                Assert.That(entrance.rect.height * entrance.localScale.y, Is.LessThanOrEqualTo(48f));
                previousRight = entrance.anchoredPosition.x + entrance.rect.width * entrance.localScale.x;
                Assert.That(previousRight, Is.LessThanOrEqualTo(width));
            }
            Invoke(vision, "Expand", true);
            foreach (Component panel in panels) Assert.IsTrue(Field<GameObject>(panel, "m_Launcher").activeSelf);
            Invoke(head, "SetExpanded", true);
            Assert.IsFalse(vision.IsExpanded, "Switching the presented tool only collapses the previous window.");
            foreach (Component panel in panels) Assert.IsTrue(Field<GameObject>(panel, "m_Launcher").activeSelf);
        }

        [Test]
        public void SelectingAPanelControlRaisesItsRootWithoutConsumingThePointerEvent()
        {
            GameObject form = Make("ManagerMainForm", true);
            GameObject panel = Make("Panel", true);
            panel.transform.SetParent(form.transform, false);
            GameObject buttonObject = Make("Button", true);
            buttonObject.transform.SetParent(panel.transform, false);
            buttonObject.AddComponent<Image>();
            Button button = buttonObject.AddComponent<Button>();
            int clicks = 0;
            button.onClick.AddListener(() => ++clicks);
            ManagerOperatorPanelFocus.Bind(panel);
            GameObject coveringPanel = Make("Later panel", true);
            coveringPanel.transform.SetParent(form.transform, false);
            var pointer = new PointerEventData(null) { button = PointerEventData.InputButton.Left };

            ExecuteEvents.Execute(buttonObject, pointer, ExecuteEvents.pointerDownHandler);
            Assert.AreEqual(form.transform.childCount - 1, panel.transform.GetSiblingIndex());
            Assert.IsFalse(pointer.used, "Focusing must allow the existing Button handler to receive its click.");
            ExecuteEvents.Execute(buttonObject, pointer, ExecuteEvents.pointerClickHandler);
            Assert.AreEqual(1, clicks);

            coveringPanel.transform.SetAsLastSibling();
            buttonObject.GetComponent<ManagerOperatorPanelFocus>().OnSelect(new BaseEventData(null));
            Assert.AreEqual(form.transform.childCount - 1, panel.transform.GetSiblingIndex(),
                "Keyboard/input selection follows the same panel order as pointer interaction.");
        }

#if UNITY_EDITOR
        [Test]
        public void OperatorControlsRenderWithTheProjectChineseFont()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("Requires a real Unity graphics device.");
            TMP_FontAsset font = UnityEditor.AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(
                "Assets/Arts/Fonts/AlibabaPuHuiTi-2-45-Light SDF.asset");
            Assert.IsNotNull(font, "The actual operator font must load.");
            GameObject form = Make("Operator screenshot", true);
            ((RectTransform)form.transform).sizeDelta = new Vector2(1920f, 1080f);
            Canvas canvas = form.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            ManagerEyeMotionCalibrationPanel old = form.AddComponent<ManagerEyeMotionCalibrationPanel>();
            old.Open(font, () => null, () => false);
            ManagerEyeTrackingValidationPanel panel = form.AddComponent<ManagerEyeTrackingValidationPanel>();
            panel.Open(font, () => null, () => false, old);
            Invoke(panel, "SetExpanded", true);
            Invoke(panel, "Refresh");
            Canvas.ForceUpdateCanvases();
            foreach (TMP_Text label in form.GetComponentsInChildren<TMP_Text>()) label.ForceMeshUpdate();
            Camera camera = Make("Operator screenshot camera").AddComponent<Camera>();
            camera.transform.position = new Vector3(546f, -294f, -10f);
            camera.orthographic = true;
            camera.orthographicSize = 240f;
            camera.nearClipPlane = 0.1f;
            camera.farClipPlane = 30f;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.025f, 0.035f, 0.065f, 1f);
            camera.stereoTargetEye = StereoTargetEyeMask.None;
            var target = new RenderTexture(1600, 960, 24, RenderTextureFormat.ARGB32);
            target.Create();
            var png = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
            RenderTexture previous = RenderTexture.active;
            try
            {
                camera.targetTexture = target;
                camera.Render();
                RenderTexture.active = target;
                png.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
                png.Apply();
                int lightPixels = 0;
                foreach (Color32 pixel in png.GetPixels32())
                    if (pixel.r > 130 && pixel.g > 130 && pixel.b > 130) lightPixels++;
                Assert.Greater(lightPixels, 1500, "The native render must contain the UI text rather than a blank camera frame.");
                string directory = Environment.GetEnvironmentVariable("MOSAIC_EYE_VALIDATION_TEST_ARTIFACTS");
                if (string.IsNullOrWhiteSpace(directory)) directory = Path.Combine(Application.dataPath, "../Temp");
                Directory.CreateDirectory(directory);
                string output = Path.Combine(directory, "EyeTrackingValidationOperatorPreview.png");
                File.WriteAllBytes(output, png.EncodeToPNG());
                Debug.Log("[EyeTrackingValidationTest] Operator UI screenshot: " + Path.GetFullPath(output));
            }
            finally
            {
                camera.targetTexture = null;
                RenderTexture.active = previous;
                target.Release();
                Object.DestroyImmediate(target);
                Object.DestroyImmediate(png);
            }
        }
#endif

        private ManagerEyeTrackingValidationPanel Create(Func<string> resolve)
        {
            GameObject form = Make("ManagerMainForm", true);
            ((RectTransform)form.transform).sizeDelta = new Vector2(1920f, 1080f);
            ManagerEyeTrackingValidationPanel panel = form.AddComponent<ManagerEyeTrackingValidationPanel>();
            panel.Open(null, resolve, () => false, null);
            return panel;
        }

        private GameObject Make(string name, bool rect = false)
        {
            GameObject result = rect ? new GameObject(name, typeof(RectTransform)) : new GameObject(name);
            m_Objects.Add(result);
            return result;
        }

        private static T Field<T>(object target, string name) =>
            (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target);
        private static void SetProperty(object target, string name, object value) =>
            target.GetType().GetProperty(name).GetSetMethod(true).Invoke(target, new[] { value });
        private static void Invoke(object target, string name, params object[] arguments) =>
            target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(target, arguments);
    }
}
#endif
