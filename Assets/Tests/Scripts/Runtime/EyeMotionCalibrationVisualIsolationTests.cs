using System;
using System.Collections.Generic;
using System.Reflection;
using GameMain;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Project.Test
{
    public class EyeMotionCalibrationVisualIsolationTests
    {
        private readonly List<GameObject> m_Objects = new List<GameObject>();
        private EyeMotionCalibrationVisualIsolation m_Scope;

        [TearDown]
        public void TearDown()
        {
            m_Scope?.Dispose();
            m_Scope = null;
            for (int index = m_Objects.Count - 1; index >= 0; index--)
                if (m_Objects[index] != null) Object.DestroyImmediate(m_Objects[index]);
            m_Objects.Clear();
        }

        [Test]
        public void Begin_IsolatesRenderingAndDisposeRestoresExactPreviousFlags()
        {
            Camera eye = MakeObject("Test eye camera").AddComponent<Camera>();
            eye.clearFlags = CameraClearFlags.Depth;
            eye.backgroundColor = new Color(0.2f, 0.3f, 0.4f, 0.1f);
            eye.cullingMask = 0x12345;
            eye.rect = new Rect(0.1f, 0.2f, 0.7f, 0.6f);
            eye.allowHDR = true;
            eye.useOcclusionCulling = true;
            Camera other = MakeObject("Test other camera").AddComponent<Camera>();
            Canvas visibleCanvas = MakeObject("Test visible overlay").AddComponent<Canvas>();
            Canvas disabledCanvas = MakeObject("Test disabled overlay").AddComponent<Canvas>();
            disabledCanvas.enabled = false;
            GameObject view = MakeTaskView();
            GameObject child = MakeObject("Test inactive task child");
            child.transform.SetParent(view.transform);
            child.layer = 5;
            child.SetActive(false);

            m_Scope = BeginForCameras(new[] { eye }, view);
            Assert.AreEqual(CameraClearFlags.SolidColor, eye.clearFlags);
            Assert.AreEqual(new Color(0f, 0f, 0f, 1f), eye.backgroundColor);
            Assert.AreEqual(1 << view.layer, eye.cullingMask);
            Assert.AreEqual(view.layer, child.layer);
            Assert.AreEqual(string.Empty, LayerMask.LayerToName(view.layer));
            Assert.IsFalse(other.enabled);
            Assert.IsFalse(visibleCanvas.enabled);
            Assert.IsFalse(disabledCanvas.enabled);
            Assert.IsTrue(view.GetComponent<Canvas>().enabled);

            // Reapply only cached render flags if a normal camera/UI update
            // attempts to re-enable itself while calibration is running.
            other.enabled = true;
            visibleCanvas.enabled = true;
            eye.clearFlags = CameraClearFlags.Skybox;
            m_Scope.Maintain();
            Assert.IsFalse(other.enabled);
            Assert.IsFalse(visibleCanvas.enabled);
            Assert.AreEqual(CameraClearFlags.SolidColor, eye.clearFlags);

            m_Scope.Dispose();
            m_Scope.Dispose(); // Cleanup can be reached from several end paths.
            Assert.AreEqual(CameraClearFlags.Depth, eye.clearFlags);
            Assert.AreEqual(new Color(0.2f, 0.3f, 0.4f, 0.1f), eye.backgroundColor);
            Assert.AreEqual(0x12345, eye.cullingMask);
            Assert.AreEqual(new Rect(0.1f, 0.2f, 0.7f, 0.6f), eye.rect);
            Assert.IsTrue(eye.allowHDR);
            Assert.IsTrue(eye.useOcclusionCulling);
            Assert.IsTrue(other.enabled);
            Assert.IsTrue(visibleCanvas.enabled);
            Assert.IsFalse(disabledCanvas.enabled);
            Assert.AreEqual(0, view.layer);
            Assert.AreEqual(5, child.layer);
            Assert.IsFalse(child.activeSelf);
        }

        [Test]
        public void TaskView_AlternatesInstructionsAndCrossWithoutMovingWorldTarget()
        {
            GameObject parent = MakeObject("Test task parent");
            MethodInfo create = typeof(EyeMotionCalibrationView).GetMethod("Create", BindingFlags.Public | BindingFlags.Static);
            var view = (EyeMotionCalibrationView)create.Invoke(null, new object[] { parent.transform, true, null });
            Vector3 fixedPosition = new Vector3(3f, 1.6f, 4f);
            Quaternion fixedRotation = Quaternion.Euler(0f, 35f, 0f);
            view.SetTargetPose(fixedPosition, fixedRotation);
            foreach (EyeMotionCalibrationStage stage in new[] {
                EyeMotionCalibrationStage.Preparing, EyeMotionCalibrationStage.Baseline,
                EyeMotionCalibrationStage.YawInstruction, EyeMotionCalibrationStage.Yaw,
                EyeMotionCalibrationStage.PitchInstruction, EyeMotionCalibrationStage.Pitch,
                EyeMotionCalibrationStage.ValidationInstruction, EyeMotionCalibrationStage.Validation })
            {
                view.ShowStatus(new EyeMotionCalibrationStatus { Stage = stage });
                bool instruction = EyeMotionCalibrationProtocol.IsInstruction(stage);
                Assert.AreEqual(instruction, view.transform.Find("Instruction").gameObject.activeSelf);
                Assert.AreEqual(instruction, view.transform.Find("Stage").gameObject.activeSelf);
                Assert.AreEqual(!instruction, view.transform.Find("TargetHorizontal").gameObject.activeSelf);
                Assert.AreEqual(!instruction, view.transform.Find("TargetVertical").gameObject.activeSelf);
                Assert.IsFalse(view.transform.Find("Quality").gameObject.activeSelf);
                Assert.IsFalse(view.transform.Find("CombinedEyes").gameObject.activeSelf);
                Assert.AreEqual(fixedPosition, view.transform.position);
                Assert.Less(Quaternion.Angle(fixedRotation, view.transform.rotation), 0.001f);
            }
            // A later caption must not recenter or head-lock the target.
            view.SetTargetPose(Vector3.zero, Quaternion.identity);
            Assert.AreEqual(fixedPosition, view.transform.position);
        }

        [Test]
        public void Begin_NoUnusedLayerFailsWithoutChangingExistingRenderState()
        {
            Camera eye = MakeObject("Test eye camera").AddComponent<Camera>();
            eye.clearFlags = CameraClearFlags.Skybox;
            eye.backgroundColor = Color.red;
            Canvas other = MakeObject("Test other canvas").AddComponent<Canvas>();
            GameObject view = MakeTaskView();
            for (int layer = 8; layer < 32; layer++)
                if (string.IsNullOrEmpty(LayerMask.LayerToName(layer)))
                {
                    GameObject occupied = MakeObject("Test occupied unnamed layer " + layer);
                    occupied.layer = layer;
                    occupied.SetActive(false); // Inactive objects also reserve layers.
                }

            Assert.Throws<InvalidOperationException>(() => BeginForCameras(new[] { eye }, view));
            Assert.AreEqual(CameraClearFlags.Skybox, eye.clearFlags);
            Assert.AreEqual(Color.red, eye.backgroundColor);
            Assert.IsTrue(other.enabled);
            Assert.AreEqual(0, view.layer);
        }

        [Test]
        public void Dispose_AfterTaskOrCameraDestructionStillRestoresOtherObjects()
        {
            Camera eye = MakeObject("Test eye camera").AddComponent<Camera>();
            Camera other = MakeObject("Test other camera").AddComponent<Camera>();
            Canvas otherCanvas = MakeObject("Test other canvas").AddComponent<Canvas>();
            GameObject view = MakeTaskView();
            m_Scope = BeginForCameras(new[] { eye }, view);
            Object.DestroyImmediate(view);
            Object.DestroyImmediate(eye.gameObject);

            Assert.Throws<InvalidOperationException>(() => m_Scope.Maintain());
            Assert.DoesNotThrow(() => m_Scope.Dispose());
            Assert.IsTrue(other.enabled);
            Assert.IsTrue(otherCanvas.enabled);
        }

        [Test]
        public void Begin_RejectsOverlappingScopesWithoutRestoringTheActiveOne()
        {
            Camera eye = MakeObject("Test eye camera").AddComponent<Camera>();
            GameObject view = MakeTaskView();
            m_Scope = BeginForCameras(new[] { eye }, view);
            int taskMask = eye.cullingMask;
            Assert.Throws<InvalidOperationException>(() => BeginForCameras(new[] { eye }, view));
            Assert.AreEqual(taskMask, eye.cullingMask);
            Assert.DoesNotThrow(() => m_Scope.Maintain());
        }

        [Test]
        public void Dispose_RestoresUrpOverlayTypePostProcessingAndHiddenStackOrder()
        {
            if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline == null)
                Assert.Ignore("This test requires the project's configured URP renderer.");
            Type dataType = Type.GetType(
                "UnityEngine.Rendering.Universal.UniversalAdditionalCameraData, Unity.RenderPipelines.Universal.Runtime");
            Assert.IsNotNull(dataType);
            Camera eye = MakeObject("Test URP eye camera").AddComponent<Camera>();
            Component data = eye.gameObject.AddComponent(dataType);
            var stack = (List<Camera>)GetProperty(data, "cameraStack");
            if (stack == null) Assert.Ignore("The configured renderer does not support camera stacking.");
            Camera firstOverlay = MakeObject("Test first stacked overlay").AddComponent<Camera>();
            Camera secondOverlay = MakeObject("Test second stacked overlay").AddComponent<Camera>();
            secondOverlay.enabled = false;
            stack.Add(firstOverlay);
            stack.Add(secondOverlay);
            SetEnumProperty(data, "renderType", "Overlay");
            SetProperty(data, "renderPostProcessing", true);
            SetProperty(data, "renderShadows", true);
            SetProperty(data, "dithering", true);
            SetProperty(data, "volumeLayerMask", (LayerMask)257);
            SetEnumProperty(data, "antialiasing", "FastApproximateAntialiasing");

            m_Scope = BeginForCameras(new[] { eye }, MakeTaskView());
            Assert.AreEqual("Base", GetProperty(data, "renderType").ToString());
            Assert.AreEqual(false, GetProperty(data, "renderPostProcessing"));
            Assert.AreEqual(false, GetProperty(data, "dithering"));
            Assert.AreEqual(0, ((LayerMask)GetProperty(data, "volumeLayerMask")).value);
            Assert.IsEmpty(stack);

            m_Scope.Dispose();
            Assert.AreEqual("Overlay", GetProperty(data, "renderType").ToString());
            Assert.AreEqual(true, GetProperty(data, "renderPostProcessing"));
            Assert.AreEqual(true, GetProperty(data, "renderShadows"));
            Assert.AreEqual(true, GetProperty(data, "dithering"));
            Assert.AreEqual(257, ((LayerMask)GetProperty(data, "volumeLayerMask")).value);
            Assert.AreEqual("FastApproximateAntialiasing", GetProperty(data, "antialiasing").ToString());
            CollectionAssert.AreEqual(new[] { firstOverlay, secondOverlay }, stack);
            Assert.IsTrue(firstOverlay.enabled);
            Assert.IsFalse(secondOverlay.enabled);
        }

        private static object GetProperty(Component data, string property)
            => data.GetType().GetProperty(property).GetValue(data);

        private static void SetProperty(Component data, string property, object value)
            => data.GetType().GetProperty(property).SetValue(data, value);

        private static void SetEnumProperty(Component data, string property, string value)
        {
            PropertyInfo info = data.GetType().GetProperty(property);
            info.SetValue(data, Enum.Parse(info.PropertyType, value));
        }

        private GameObject MakeObject(string name)
        {
            var result = new GameObject(name);
            m_Objects.Add(result);
            return result;
        }

        private GameObject MakeTaskView()
        {
            GameObject view = MakeObject("Test calibration world canvas");
            view.AddComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            return view;
        }

        private static EyeMotionCalibrationVisualIsolation BeginForCameras(Camera[] cameras, GameObject view)
        {
            // Exercise the production render scope without creating OVRCameraRig,
            // starting an XR device, or adding vendor dependencies to test asmdef.
            MethodInfo begin = typeof(EyeMotionCalibrationVisualIsolation).GetMethod(
                "BeginForCameras", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(begin);
            try { return (EyeMotionCalibrationVisualIsolation)begin.Invoke(null, new object[] { cameras, view }); }
            catch (TargetInvocationException exception) when (exception.InnerException != null)
            { throw exception.InnerException; }
        }
    }
}
