#if MANAGER_SERVER
using System;
using System.Collections.Generic;
using System.Reflection;
using GameLogic;
using GameMain;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Project.Test
{
    public class EyeMotionCalibrationFirstPersonPreviewTests
    {
        private readonly List<GameObject> m_Objects = new List<GameObject>();
        private EyeMotionCalibrationFirstPersonPreview m_Preview;

        [TearDown]
        public void Cleanup()
        {
            if (m_Preview != null) m_Preview.StopPreview();
            for (int i = m_Objects.Count - 1; i >= 0; i--)
                if (m_Objects[i] != null) Object.DestroyImmediate(m_Objects[i]);
            m_Objects.Clear();
        }

        [Test]
        public void MainSurfaceStartsHiddenAndStopKeepsOrdinaryFrameAlive()
        {
            GameObject frame = CreatePreview();
            GameObject main = Field<GameObject>(m_Preview, "m_MainSurface");
            Assert.IsNotNull(main);
            Assert.IsFalse(main.activeSelf);
            main.SetActive(true);
            m_Preview.StopPreview();
            Assert.IsFalse(main.activeSelf);
            Assert.IsTrue(frame.activeSelf);
            Assert.IsNull(Field<Camera>(m_Preview, "m_Camera"));
            m_Preview.StopPreview();
        }

        [Test]
        public void RenderScopeOwnsRootCanvasAndRestoresOnlyItsCameraMaskBit()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("RenderTexture test requires a Unity graphics device.");
            CreatePreview();
            Camera ordinary = Make("Ordinary camera").AddComponent<Camera>();
            ordinary.cullingMask = -1;
            Invoke(m_Preview, "BuildRenderer");
            int layer = Field<int>(m_Preview, "m_Layer");
            int bit = 1 << layer;
            Camera camera = Field<Camera>(m_Preview, "m_Camera");
            EyeMotionCalibrationView task = Field<EyeMotionCalibrationView>(m_Preview, "m_TaskView");
            Assert.IsNull(task.transform.parent, "World canvas must not nest under the PC overlay canvas");
            Assert.IsNull(camera.transform.parent);
            Assert.AreEqual(bit, camera.cullingMask);
            Assert.AreEqual(StereoTargetEyeMask.None, camera.stereoTargetEye);
            Assert.AreEqual(0, ordinary.cullingMask & bit);
            ordinary.cullingMask &= ~1; // another feature changes a different bit
            m_Preview.StopPreview();
            Assert.AreNotEqual(0, ordinary.cullingMask & bit);
            Assert.AreEqual(0, ordinary.cullingMask & 1, "Do not overwrite unrelated runtime camera changes");
            Assert.IsNull(Field<RenderTexture>(m_Preview, "m_Texture"));
        }

        [Test]
        public void OperatorDotsUseReceiveCadenceFreshnessNotLatestSamplesRepeatedFlag()
        {
            MethodInfo create = typeof(EyeMotionCalibrationView).GetMethod("CreateOperatorReconstruction");
            var view = (EyeMotionCalibrationView)create.Invoke(null, new object[] { null, null });
            m_Objects.Add(view.gameObject);
            var sample = Sample();
            view.SetTargetPose(sample.TargetPosition, sample.TargetRotation);
            view.ShowStatus(new EyeMotionCalibrationStatus { Stage = sample.Stage });
            // The latest sample repeats an SDK source that arrived between the
            // panel's two polls. It is still fresh and must remain visible.
            view.ShowOperatorSample(sample, Time.realtimeSinceStartupAsDouble);
            Assert.IsTrue(view.transform.Find("CombinedEyes").gameObject.activeSelf);
            sample.Sequence++;
            view.ShowOperatorSample(sample, Time.realtimeSinceStartupAsDouble - 1d);
            Assert.IsFalse(view.transform.Find("CombinedEyes").gameObject.activeSelf);
            view.ShowStatus(new EyeMotionCalibrationStatus { Stage = EyeMotionCalibrationStage.Completed });
            Assert.IsFalse(view.transform.Find("CombinedEyes").gameObject.activeSelf);
        }

        [Test]
        public void ResolutionChangeReusesSceneAndSharesOneTextureWithoutRepeatedAllocation()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("RenderTexture test requires a Unity graphics device.");
            CreatePreview();
            SetField(m_Preview, "m_TextureWidthLimit", 960);
            Invoke(m_Preview, "BuildRenderer");
            Invoke(m_Preview, "SetVisible", true);
            Camera camera = Field<Camera>(m_Preview, "m_Camera");
            EyeMotionCalibrationView task = Field<EyeMotionCalibrationView>(m_Preview, "m_TaskView");
            RenderTexture oldTexture = Field<RenderTexture>(m_Preview, "m_Texture");
            Assert.AreEqual(960, oldTexture.width);
            SetField(m_Preview, "m_HasSequence", true);
            SetField(m_Preview, "m_TextureWidthLimit", 2560);
            double due = Field<double>(m_Preview, "m_NextSizeCheck");
            Invoke(m_Preview, "UpdateTextureSize", due);
            RenderTexture texture = Field<RenderTexture>(m_Preview, "m_Texture");
            Assert.AreNotSame(oldTexture, texture);
            Assert.AreEqual(1280, texture.width, "No canvas uses the bounded 720p fallback");
            Assert.AreEqual(720, texture.height);
            Assert.IsFalse(oldTexture.IsCreated(), "Retired GPU storage must be released");
            Assert.AreSame(camera, Field<Camera>(m_Preview, "m_Camera"));
            Assert.AreSame(task, Field<EyeMotionCalibrationView>(m_Preview, "m_TaskView"));
            Assert.AreSame(texture, camera.targetTexture);
            foreach (var surface in Field<List<UnityEngine.UI.RawImage>>(m_Preview, "m_Surfaces"))
                Assert.AreSame(texture, surface.texture);
            Assert.IsFalse(Field<bool>(m_Preview, "m_HasSequence"), "The fresh texture must repaint even on a repeated sample");
            Assert.LessOrEqual(texture.antiAliasing, 2);
            Assert.IsFalse(texture.useMipMap);

            // A resize arriving before the next check must not churn allocations.
            SetField(m_Preview, "m_TextureWidthLimit", 960);
            Invoke(m_Preview, "UpdateTextureSize", due + 0.5d);
            Assert.AreSame(texture, Field<RenderTexture>(m_Preview, "m_Texture"));
            Invoke(m_Preview, "UpdateTextureSize", due + 1d);
            Assert.AreEqual(960, Field<RenderTexture>(m_Preview, "m_Texture").width);
            m_Preview.StopPreview();
            Assert.AreEqual(2560, Field<int>(m_Preview, "m_TextureWidthLimit"));
        }

        private GameObject CreatePreview()
        {
            GameObject form = Make("ManagerMainForm", true);
            GameObject frame = Make("Frame", true);
            frame.transform.SetParent(form.transform, false);
            ((RectTransform)frame.transform).sizeDelta = new Vector2(1200f, 650f);
            GameObject thumbnail = Make("Thumbnail", true);
            thumbnail.transform.SetParent(form.transform, false);
            ((RectTransform)thumbnail.transform).sizeDelta = new Vector2(724f, 286f);
            m_Preview = (EyeMotionCalibrationFirstPersonPreview)typeof(EyeMotionCalibrationFirstPersonPreview)
                .GetMethod("Create").Invoke(null, new object[] { form.transform, thumbnail.transform, null });
            return frame;
        }

        private static EyeMotionCalibrationSample Sample() => new EyeMotionCalibrationSample {
            Session = 42, Sequence = 1, Stage = EyeMotionCalibrationStage.Yaw, EyeSourceRepeated = true,
            TargetPosition = new Vector3(0f, 0f, 1.5f), TargetRotation = Quaternion.identity,
            Eye = new EyeGeometrySample {
                Flags = EyeGeometryFlags.SdkRead | EyeGeometryFlags.WorldTransform | EyeGeometryFlags.LeftSdkValid
                    | EyeGeometryFlags.RightSdkValid | EyeGeometryFlags.LeftRay | EyeGeometryFlags.RightRay | EyeGeometryFlags.CombinedRay,
                LeftConfidence = 1f, RightConfidence = 1f, MinimumHitConfidence = 0.5f,
                LeftDirection = Vector3.forward, RightDirection = Vector3.forward, CombinedDirection = Vector3.forward } };

        private GameObject Make(string name, bool rect = false)
        {
            var result = rect ? new GameObject(name, typeof(RectTransform)) : new GameObject(name);
            m_Objects.Add(result);
            return result;
        }
        private static T Field<T>(object instance, string name) =>
            (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(instance);
        private static void SetField(object instance, string name, object value) =>
            instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(instance, value);
        private static void Invoke(object instance, string name, params object[] arguments) =>
            instance.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(instance, arguments);
    }
}
#endif
