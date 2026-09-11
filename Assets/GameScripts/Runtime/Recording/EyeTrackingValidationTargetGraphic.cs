using System;
using UnityEngine;
using UnityEngine.UI;

namespace GameMain
{
    /// <summary>
    /// Project-defined cross/ring/dot, inspired by the bull's-eye-cross fixation
    /// concept, not an exact reproduction of a published stimulus. UGUI retains
    /// this small mesh between target moves: no texture, shader or per-frame work.
    /// The transparent central gap exposes the task's isolated black background.
    /// </summary>
    public sealed class EyeTrackingValidationTargetGraphic : Graphic
    {
        private const int CircleSegments = 64;
        private float m_Diameter, m_Stroke, m_RingDiameter, m_RingStroke, m_CenterDiameter, m_GapDiameter;

        public void Configure(float distanceMeters)
        {
            if (!EyeTrackingValidationProtocol.IsSupportedDistance(distanceMeters))
                throw new ArgumentOutOfRangeException(nameof(distanceMeters));
            // Each angular dimension is independently expressed in metres at the
            // original eye reference. Stroke widths are not diameter percentages.
            m_Diameter = Metres(EyeTrackingValidationProtocol.TargetDiameterDegrees, distanceMeters);
            m_Stroke = Metres(EyeTrackingValidationProtocol.TargetStrokeDegrees, distanceMeters);
            m_RingDiameter = Metres(EyeTrackingValidationProtocol.TargetRingDiameterDegrees, distanceMeters);
            m_RingStroke = Metres(EyeTrackingValidationProtocol.TargetRingStrokeDegrees, distanceMeters);
            m_CenterDiameter = Metres(EyeTrackingValidationProtocol.TargetCenterDiameterDegrees, distanceMeters);
            m_GapDiameter = Metres(EyeTrackingValidationProtocol.TargetCenterGapDiameterDegrees, distanceMeters);
            color = Color.white;
            raycastTarget = false;
            SetVerticesDirty();
        }

        protected override void Awake()
        {
            base.Awake();
            color = Color.white;
            raycastTarget = false;
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            if (m_Diameter <= 0f) return;
            Rect rect = rectTransform.rect;
            float scale = Mathf.Min(rect.width, rect.height) / m_Diameter;
            if (scale <= 0f) return;
            Vector2 centre = rect.center;
            float radius = m_Diameter * 0.5f * scale;
            float halfStroke = m_Stroke * 0.5f * scale;
            float gapRadius = m_GapDiameter * 0.5f * scale;
            Color32 vertexColor = color;
            AddQuad(mesh, centre, -radius, -halfStroke, -gapRadius, halfStroke, vertexColor);
            AddQuad(mesh, centre, gapRadius, -halfStroke, radius, halfStroke, vertexColor);
            AddQuad(mesh, centre, -halfStroke, gapRadius, halfStroke, radius, vertexColor);
            AddQuad(mesh, centre, -halfStroke, -radius, halfStroke, -gapRadius, vertexColor);

            float ringOuter = m_RingDiameter * 0.5f * scale;
            float ringInner = ringOuter - m_RingStroke * scale;
            int ringStart = mesh.currentVertCount;
            for (int i = 0; i < CircleSegments; i++)
            {
                float angle = i * (2f * Mathf.PI / CircleSegments);
                var direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                mesh.AddVert(centre + direction * ringOuter, vertexColor, Vector2.zero);
                mesh.AddVert(centre + direction * ringInner, vertexColor, Vector2.zero);
            }
            for (int i = 0; i < CircleSegments; i++)
            {
                int a = ringStart + i * 2;
                int b = ringStart + ((i + 1) % CircleSegments) * 2;
                mesh.AddTriangle(a, a + 1, b);
                mesh.AddTriangle(b, a + 1, b + 1);
            }

            int dotStart = mesh.currentVertCount;
            mesh.AddVert(centre, vertexColor, Vector2.zero);
            float dotRadius = m_CenterDiameter * 0.5f * scale;
            for (int i = 0; i < CircleSegments; i++)
            {
                float angle = i * (2f * Mathf.PI / CircleSegments);
                mesh.AddVert(centre + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * dotRadius,
                    vertexColor, Vector2.zero);
            }
            for (int i = 0; i < CircleSegments; i++)
                mesh.AddTriangle(dotStart, dotStart + 1 + (i + 1) % CircleSegments, dotStart + 1 + i);
        }

        private static float Metres(float degrees, float distance) =>
            2f * distance * Mathf.Tan(degrees * Mathf.Deg2Rad * 0.5f);

        private static void AddQuad(VertexHelper mesh, Vector2 centre, float left, float bottom,
            float right, float top, Color32 color)
        {
            int start = mesh.currentVertCount;
            mesh.AddVert(centre + new Vector2(left, bottom), color, Vector2.zero);
            mesh.AddVert(centre + new Vector2(left, top), color, Vector2.zero);
            mesh.AddVert(centre + new Vector2(right, top), color, Vector2.zero);
            mesh.AddVert(centre + new Vector2(right, bottom), color, Vector2.zero);
            mesh.AddTriangle(start, start + 1, start + 2);
            mesh.AddTriangle(start, start + 2, start + 3);
        }
    }
}
