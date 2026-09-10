using System.Collections.Generic;
using GameMain;
using NUnit.Framework;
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
                Image[] graphics = view.GetComponentsInChildren<Image>();
                Assert.AreEqual(2, graphics.Length, "Measurement contains only the two white cross strokes, with no gaze feedback or countdown.");
                foreach (Image graphic in graphics) Assert.AreEqual(Color.white, graphic.color);
            }
            foreach (EyeTrackingValidationStage stage in new[] {
                EyeTrackingValidationStage.Completed, EyeTrackingValidationStage.Cancelled, EyeTrackingValidationStage.Failed })
            {
                view.ShowPresentation(stage, default, Quaternion.identity, 0d);
                Assert.IsFalse(instructions.gameObject.activeSelf);
                Assert.IsFalse(target.gameObject.activeSelf);
            }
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
        }

        private EyeTrackingValidationView Create(Vector3 reference, Quaternion rotation, float distance)
        {
            EyeTrackingValidationView view = EyeTrackingValidationView.Create(null, reference, rotation, distance);
            m_Objects.Add(view.gameObject);
            return view;
        }
    }
}
