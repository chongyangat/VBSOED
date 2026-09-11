using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using GameMain;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Project.Test
{
    public class EyeTrackingValidationViewTests
    {
        private readonly List<GameObject> m_Objects = new List<GameObject>();

        [TearDown]
        public void Cleanup()
        {
            for (int i = m_Objects.Count - 1; i >= 0; i--)
                if (m_Objects[i] != null) Object.DestroyImmediate(m_Objects[i]);
            m_Objects.Clear();
        }

        [Test]
        public void PreparationShowsInstructionsAndMeasurementShowsOnlyTarget()
        {
            EyeTrackingValidationView view = Create(Vector3.zero, Quaternion.identity, 1f);
            Transform instructions = view.transform.Find("Instructions");
            Transform target = view.transform.Find("ValidationTarget");
            Assert.IsTrue(instructions.gameObject.activeSelf);
            Assert.IsFalse(target.gameObject.activeSelf);
            foreach (EyeTrackingValidationStage stage in new[] {
                EyeTrackingValidationStage.Settling, EyeTrackingValidationStage.Measuring })
            {
                view.ShowPresentation(stage, new Vector3(0.2f, 0.1f, 1f), Quaternion.identity, 0d);
                Assert.IsFalse(instructions.gameObject.activeSelf);
                Assert.IsTrue(target.gameObject.activeSelf);
                Graphic[] graphics = view.GetComponentsInChildren<Graphic>();
                Assert.AreEqual(1, graphics.Length, "Measurement contains one cached cross/ring/dot mesh, with no gaze feedback or countdown.");
                Assert.IsInstanceOf<EyeTrackingValidationTargetGraphic>(graphics[0]);
                Assert.AreEqual(Color.white, graphics[0].color);
                Assert.IsFalse(graphics[0].raycastTarget);
                Assert.AreSame(graphics[0].defaultMaterial, graphics[0].material,
                    "Use Unity's unlit UI material, not a scene-lighting or custom shader.");
                Assert.AreSame(Texture2D.whiteTexture, graphics[0].mainTexture);
                Assert.AreEqual(0, view.GetComponentsInChildren<TMP_Text>().Length);
            }
            foreach (EyeTrackingValidationStage stage in new[] {
                EyeTrackingValidationStage.Completed, EyeTrackingValidationStage.Cancelled, EyeTrackingValidationStage.Failed })
            {
                view.ShowPresentation(stage, default, Quaternion.identity, 0d);
                Assert.IsFalse(instructions.gameObject.activeSelf);
                Assert.IsFalse(target.gameObject.activeSelf);
            }
        }

        [Test]
        public void InstructionsAskForTheCentralDotAndCloseImmediatelyHidesTheWholeView()
        {
            EyeTrackingValidationView view = Create(Vector3.zero, Quaternion.identity, 1f);
            TMP_Text instruction = view.transform.Find("Instructions/InstructionsText").GetComponent<TMP_Text>();
            Assert.IsTrue(instruction.text.Contains("中心的白色小点") || instruction.text.Contains("CENTRAL DOT"));
            view.ShowPresentation(EyeTrackingValidationStage.Measuring, Vector3.forward, Quaternion.identity, 0d);
            view.Close();
            Assert.IsFalse(view.gameObject.activeSelf, "No additional visible frame should survive cancellation/close.");
        }

        [Test]
        public void GraphicAwakeIsWhiteNonInteractiveAndDoesNotGenerateUnconfiguredGeometry()
        {
            var host = new GameObject("Unconfigured fixation", typeof(RectTransform), typeof(CanvasRenderer));
            m_Objects.Add(host);
            var graphic = host.AddComponent<EyeTrackingValidationTargetGraphic>();
            Assert.AreEqual(Color.white, graphic.color);
            Assert.IsFalse(graphic.raycastTarget);
            Mesh mesh = ReadMesh(graphic);
            try { Assert.AreEqual(0, mesh.vertexCount); }
            finally { Object.DestroyImmediate(mesh); }
            Assert.Throws<ArgumentOutOfRangeException>(() => graphic.Configure(float.NaN));
        }

        [Test]
        public void MovingTheTargetDoesNotDirtyItsCachedMesh()
        {
            EyeTrackingValidationView view = Create(Vector3.zero, Quaternion.identity, 1f);
            view.ShowPresentation(EyeTrackingValidationStage.Settling, Vector3.forward, Quaternion.identity, 0d);
            var graphic = view.GetComponentInChildren<EyeTrackingValidationTargetGraphic>();
            Canvas.ForceUpdateCanvases();
            int dirtyCalls = 0;
            UnityEngine.Events.UnityAction callback = () => dirtyCalls++;
            graphic.RegisterDirtyVerticesCallback(callback);
            try
            {
                for (int i = 0; i < EyeTrackingValidationProtocol.TargetCount; i++)
                {
                    Vector3 direction = EyeTrackingValidationProtocol.TargetDirection(i);
                    view.ShowPresentation(EyeTrackingValidationStage.Measuring, direction,
                        Quaternion.LookRotation(direction, Vector3.up), 0d);
                }
                Assert.AreEqual(0, dirtyCalls, "World target pose updates must not reconstruct or recolour the fixation mesh.");
            }
            finally { graphic.UnregisterDirtyVerticesCallback(callback); }
        }

        [TestCase(0.5f)]
        [TestCase(1f)]
        [TestCase(2f)]
        [TestCase(4f)]
        public void AllThirteenTargetsRetainTheRequestedSphereRadiusAndAngularSize(float distance)
        {
            Vector3 reference = new Vector3(3.4f, 1.7f, -2.2f);
            Quaternion rotation = Quaternion.Euler(12f, 34f, -8f);
            EyeTrackingValidationView view = Create(reference, rotation, distance);
            RectTransform target = (RectTransform)view.transform.Find("ValidationTarget");
            float diameter = 2f * distance * Mathf.Tan(EyeTrackingValidationProtocol.TargetDiameterDegrees * Mathf.Deg2Rad * 0.5f);
            Assert.AreEqual(diameter, target.sizeDelta.x, 0.000001f);
            Assert.AreEqual(diameter, target.sizeDelta.y, 0.000001f);
            var seen = new HashSet<Vector3>();
            for (int point = 0; point < EyeTrackingValidationProtocol.TargetCount; point++)
            {
                Vector3 position = reference + rotation * EyeTrackingValidationProtocol.TargetDirection(point) * distance;
                Quaternion facing = Quaternion.LookRotation(position - reference, rotation * Vector3.up);
                view.ShowPresentation(EyeTrackingValidationStage.Measuring, position, facing, 0d);
                Assert.AreEqual(distance, Vector3.Distance(reference, target.position), 0.00001f);
                Assert.Less(Quaternion.Angle(facing, target.rotation), 0.001f);
                Assert.IsNull(target.parent.parent, "World target must not become a moving HMD child.");
                seen.Add(target.position);
            }
            Assert.AreEqual(13, seen.Count);
            var graphic = target.GetComponentInChildren<EyeTrackingValidationTargetGraphic>();
            Mesh mesh = ReadMesh(graphic);
            try
            {
                Assert.AreEqual(diameter, mesh.bounds.size.x, 0.000001f);
                Assert.AreEqual(diameter, mesh.bounds.size.y, 0.000001f);
                Assert.Less(mesh.vertexCount, 300, "The task uses only a small static UGUI mesh.");
                foreach (Color32 color in mesh.colors32) Assert.AreEqual(new Color32(255, 255, 255, 255), color);
                float stroke = Metres(EyeTrackingValidationProtocol.TargetStrokeDegrees, distance);
                float dotRadius = Metres(EyeTrackingValidationProtocol.TargetCenterDiameterDegrees, distance) * 0.5f;
                float gapRadius = Metres(EyeTrackingValidationProtocol.TargetCenterGapDiameterDegrees, distance) * 0.5f;
                float ringRadius = Metres(EyeTrackingValidationProtocol.TargetRingDiameterDegrees, distance) * 0.5f;
                float ringStroke = Metres(EyeTrackingValidationProtocol.TargetRingStrokeDegrees, distance);
                Assert.IsTrue(Covers(mesh, Vector2.zero), "The fixation centre is a white dot.");
                Assert.IsFalse(Covers(mesh, new Vector2((dotRadius + gapRadius) * 0.5f, 0f)),
                    "Transparent space separates the precise centre from the cross arms.");
                float diagonal = (ringRadius - ringStroke * 0.5f) / Mathf.Sqrt(2f);
                Assert.IsTrue(Covers(mesh, new Vector2(diagonal, diagonal)), "The annulus must remain visible between arms.");
                float arm = diameter * 0.46f;
                Assert.IsTrue(Covers(mesh, new Vector2(arm, stroke * 0.45f)));
                Assert.IsFalse(Covers(mesh, new Vector2(arm, stroke * 0.6f)), "Cross line width has its own angular specification.");
            }
            finally { Object.DestroyImmediate(mesh); }
        }

#if UNITY_EDITOR
        [Test]
        public void TargetRendersOpaqueWhiteDotRingAndArmsWithBlackCentreGap()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("Requires a real Unity graphics device, not -nographics.");
            EyeTrackingValidationView view = Create(Vector3.zero, Quaternion.identity, 1f);
            view.ShowPresentation(EyeTrackingValidationStage.Measuring, Vector3.forward, Quaternion.identity, 0d);
            var cameraObject = new GameObject("Validation stimulus screenshot camera");
            m_Objects.Add(cameraObject);
            Camera camera = cameraObject.AddComponent<Camera>();
            camera.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            camera.orthographic = true;
            float diameter = Metres(EyeTrackingValidationProtocol.TargetDiameterDegrees, 1f);
            camera.orthographicSize = diameter * 0.75f;
            camera.aspect = 1f;
            camera.nearClipPlane = 0.1f; camera.farClipPlane = 2f;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            camera.allowHDR = false; camera.allowMSAA = false;
            camera.stereoTargetEye = StereoTargetEyeMask.None;
            var target = new RenderTexture(768, 768, 24, RenderTextureFormat.ARGB32);
            target.Create();
            var png = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
            RenderTexture previous = RenderTexture.active;
            try
            {
                Canvas.ForceUpdateCanvases();
                camera.targetTexture = target;
                camera.Render();
                RenderTexture.active = target;
                png.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
                png.Apply();
                Assert.Greater(PixelAt(png, camera, Vector2.zero).r, 0.95f, "The central fixation dot must be opaque white.");
                float dotRadius = Metres(EyeTrackingValidationProtocol.TargetCenterDiameterDegrees, 1f) * 0.5f;
                float gapRadius = Metres(EyeTrackingValidationProtocol.TargetCenterGapDiameterDegrees, 1f) * 0.5f;
                Assert.Less(PixelAt(png, camera, new Vector2((dotRadius + gapRadius) * 0.5f, 0f)).r, 0.02f,
                    "The centre separation must render black, rather than an indistinct filled cross.");
                Assert.Greater(PixelAt(png, camera, new Vector2(diameter * 0.46f, 0f)).r, 0.95f);
                float ringRadius = Metres(EyeTrackingValidationProtocol.TargetRingDiameterDegrees, 1f) * 0.5f;
                float ringStroke = Metres(EyeTrackingValidationProtocol.TargetRingStrokeDegrees, 1f);
                float diagonal = (ringRadius - ringStroke * 0.5f) / Mathf.Sqrt(2f);
                Assert.Greater(PixelAt(png, camera, new Vector2(diagonal, diagonal)).r, 0.95f);
                Assert.Less(png.GetPixel(0, 0).r, 0.02f);
                int lightPixels = 0;
                foreach (Color32 pixel in png.GetPixels32())
                    if (pixel.r > 240 && pixel.g > 240 && pixel.b > 240) lightPixels++;
                Assert.Greater(lightPixels, 50000, "Cross/ring/dot should be fully rasterized, not a blank frame or only a tiny point.");
                string directory = Environment.GetEnvironmentVariable("MOSAIC_EYE_VALIDATION_TEST_ARTIFACTS");
                if (string.IsNullOrWhiteSpace(directory)) directory = Path.Combine(Application.dataPath, "../Temp");
                Directory.CreateDirectory(directory);
                string output = Path.Combine(directory, "EyeTrackingValidationTargetPreview.png");
                File.WriteAllBytes(output, png.EncodeToPNG());
                Debug.Log("[EyeTrackingValidationTest] Target screenshot (magnified geometry QA; not headset angular scale): " + Path.GetFullPath(output));
            }
            finally
            {
                camera.targetTexture = null; RenderTexture.active = previous;
                target.Release(); Object.DestroyImmediate(target); Object.DestroyImmediate(png);
            }
        }

        private static Color PixelAt(Texture2D image, Camera camera, Vector2 worldPoint)
        {
            Vector3 point = camera.WorldToViewportPoint(new Vector3(worldPoint.x, worldPoint.y, 1f));
            return image.GetPixel(Mathf.Clamp((int)(point.x * image.width), 0, image.width - 1),
                Mathf.Clamp((int)(point.y * image.height), 0, image.height - 1));
        }
#endif

        private static float Metres(float degrees, float distance) => 2f * distance * Mathf.Tan(degrees * Mathf.Deg2Rad * 0.5f);

        private static Mesh ReadMesh(EyeTrackingValidationTargetGraphic graphic)
        {
            using (var helper = new VertexHelper())
            {
                typeof(EyeTrackingValidationTargetGraphic).GetMethod("OnPopulateMesh", BindingFlags.Instance | BindingFlags.NonPublic,
                    null, new[] { typeof(VertexHelper) }, null)
                    .Invoke(graphic, new object[] { helper });
                var mesh = new Mesh(); helper.FillMesh(mesh); mesh.RecalculateBounds(); return mesh;
            }
        }

        private static bool Covers(Mesh mesh, Vector2 point)
        {
            Vector3[] vertices = mesh.vertices;
            int[] triangles = mesh.triangles;
            for (int i = 0; i < triangles.Length; i += 3)
            {
                Vector2 a = vertices[triangles[i]], b = vertices[triangles[i + 1]], c = vertices[triangles[i + 2]];
                float x = Cross(b - a, point - a), y = Cross(c - b, point - b), z = Cross(a - c, point - c);
                if ((x >= 0f && y >= 0f && z >= 0f) || (x <= 0f && y <= 0f && z <= 0f)) return true;
            }
            return false;
        }

        private static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

        private EyeTrackingValidationView Create(Vector3 reference, Quaternion rotation, float distance)
        {
            EyeTrackingValidationView view = EyeTrackingValidationView.Create(null, reference, rotation, distance);
            m_Objects.Add(view.gameObject);
            return view;
        }
    }
}
