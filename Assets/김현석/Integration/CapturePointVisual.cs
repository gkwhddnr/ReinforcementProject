using Reinforce.Training;
using UnityEngine;
using UnityEngine.Rendering;

namespace Reinforce.LearningIntegration
{
    [RequireComponent(typeof(LineRenderer))]
    public sealed class CapturePointVisual : MonoBehaviour
    {
        public const int Segments = 96;
        private static readonly Color BoundaryColor = new Color(1f, 0.8f, 0.05f);
        private Material material;

        public void Configure(Transform flag, TerrainCollider ground)
        {
            var line = GetComponent<LineRenderer>();
            line.useWorldSpace = true;
            line.loop = true;
            line.positionCount = Segments;
            line.widthMultiplier = 0.25f;
            line.startColor = line.endColor = BoundaryColor;
            line.shadowCastingMode = ShadowCastingMode.Off;
            line.receiveShadows = false;
            var shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
            if (shader && !material)
            {
                material = new Material(shader) { name = "Capture Boundary Runtime", color = BoundaryColor };
                line.sharedMaterial = material;
            }
            for (int i = 0; i < Segments; i++) line.SetPosition(i, BoundaryPoint(flag.position, i, ground));
        }

        public static Vector3 BoundaryPoint(Vector3 center, int index, TerrainCollider ground)
        {
            float angle = index * 2f * Mathf.PI / Segments;
            Vector3 point = center + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * CapturePointRound.Radius;
            // Sample only the arena terrain so covers and characters cannot raise the boundary.
            if (ground && ground.enabled && ground.gameObject.activeInHierarchy)
            {
                Bounds bounds = ground.bounds;
                var ray = new Ray(new Vector3(point.x, bounds.max.y + 1f, point.z), Vector3.down);
                if (ground.Raycast(ray, out var hit, bounds.size.y + 2f)) point.y = hit.point.y;
            }
            point.y += 0.15f;
            return point;
        }

        public static void DrawGizmo(Transform flag, TerrainCollider ground)
        {
            Color previousColor = Gizmos.color;
            Gizmos.color = BoundaryColor;
            Vector3 first = BoundaryPoint(flag.position, 0, ground), previous = first;
            for (int i = 1; i <= Segments; i++)
            {
                Vector3 point = i == Segments ? first : BoundaryPoint(flag.position, i, ground);
                Gizmos.DrawLine(previous, point);
                previous = point;
            }
            Gizmos.color = previousColor;
        }

        private void OnDestroy()
        {
            if (material) Destroy(material);
        }
    }
}
