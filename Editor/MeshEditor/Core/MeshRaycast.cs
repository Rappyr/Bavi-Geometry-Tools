using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// Screen-space to mesh-space raycasting and vertex picking using BVH.
    /// </summary>
    public static class MeshRaycast
    {
        /// <summary>
        /// A world ray into the mesh: against the drawn (display) surface when
        /// <paramref name="useDisplay"/> and the mesh has one, else against the edit buffer
        /// through the edit frame. The hit's ClosestPoint is in effective edit space either way;
        /// DisplayWorldPoint is the drawn point on the display path. The editor reaches it through
        /// MeshEditorSession.RaycastPicture, which owns the one rule for <paramref name="useDisplay"/>.
        /// </summary>
        internal static BVHHit RaycastWorld(EditableMeshData data, Ray worldRay, bool useDisplay)
        {
            if (!useDisplay || !data.HasDisplayPositions)
            {
                Ray localRay = new Ray(
                    data.WorldToLocal.MultiplyPoint3x4(worldRay.origin),
                    data.WorldToLocal.MultiplyVector(worldRay.direction).normalized
                );
                return data.GetBVH().Raycast(localRay, data.TriangleHidden);
            }

            // Raycast against display BVH (world-space, identity transform)
            var displayHit = data.GetDisplayBVH().Raycast(worldRay, data.TriangleHidden);
            if (!displayHit.Valid) return displayHit;

            // Reconstruct mesh-local position via barycentric interpolation.
            // Use EffectivePositions (composite override when present) so the hit
            // point lives in the same coordinate space as the displayed surface;
            // sculpt brush distance/falloff is then comparable to EffectiveWeldedPositions.
            // NOTE: despite the legacy ClosestPoint field name, this value is in
            // EFFECTIVE local space (composite-override-aware), not bind-pose.
            int ti = displayHit.TriangleIndex * 3;
            int i0 = data.Triangles[ti];
            int i1 = data.Triangles[ti + 1];
            int i2 = data.Triangles[ti + 2];
            Vector3 bary = displayHit.Barycentric;
            var src = data.EffectivePositions;
            Vector3 effectiveLocal = src[i0] * bary.x
                                   + src[i1] * bary.y
                                   + src[i2] * bary.z;

            return new BVHHit
            {
                Valid = true,
                ClosestPoint = effectiveLocal,
                Distance = displayHit.Distance,
                TriangleIndex = displayHit.TriangleIndex,
                Barycentric = displayHit.Barycentric,
                NearestVertexOriginal = displayHit.NearestVertexOriginal,
                DisplayWorldPoint = displayHit.ClosestPoint // actual posed world position
            };
        }

        /// <summary>
        /// Find the closest welded vertex to a screen position within a pixel threshold.
        /// Returns -1 if nothing is within range.
        /// </summary>
        public static int PickVertex(Vector2 guiMousePos, EditableMeshData data, Camera cam,
            float pixelThreshold = 20f, bool xRay = true, bool useDisplay = false)
        {
            float bestDistSq = pixelThreshold * pixelThreshold;
            int bestWelded = -1;
            bool useDisp = useDisplay && data.HasDisplayPositions;

            for (int w = 0; w < data.Weld.WeldedCount; w++)
            {
                if (data.VertexHidden != null && data.VertexHidden(w)) continue;
                Vector3 worldPos = useDisp
                    ? data.GetDisplayWorldPosition(w)
                    : data.GetWorldPosition(w);
                Vector2 guiPos = HandleUtility.WorldToGUIPoint(worldPos);
                Vector3 screenCheck = cam.WorldToScreenPoint(worldPos);
                if (screenCheck.z <= 0) continue; // behind camera

                float dx = guiPos.x - guiMousePos.x;
                float dy = guiPos.y - guiMousePos.y;
                float dSq = dx * dx + dy * dy;

                if (dSq < bestDistSq)
                {
                    if (!xRay && (useDisp ? IsOccludedDisplay(worldPos, cam, data) : IsOccluded(worldPos, cam, data)))
                        continue;
                    bestDistSq = dSq;
                    bestWelded = w;
                }
            }

            return bestWelded;
        }

        static bool IsOccluded(Vector3 worldPos, Camera cam, EditableMeshData data)
        {
            Vector3 camPos = cam.transform.position;
            Vector3 toVertex = worldPos - camPos;
            float vertexDist = toVertex.magnitude;
            if (vertexDist < 1e-5f) return false;

            Ray worldRay = new Ray(camPos, toVertex / vertexDist);
            Ray localRay = new Ray(
                data.WorldToLocal.MultiplyPoint3x4(worldRay.origin),
                data.WorldToLocal.MultiplyVector(worldRay.direction).normalized
            );

            var hit = data.GetBVH().Raycast(localRay, data.TriangleHidden);
            if (!hit.Valid) return false;

            Vector3 hitWorld = data.LocalToWorld.MultiplyPoint3x4(hit.ClosestPoint);
            float hitDist = Vector3.Distance(camPos, hitWorld);

            return hitDist < vertexDist - OcclusionTolerance.At(vertexDist);
        }

        /// <summary>
        /// Pick the nearest welded vertex from a BVH raycast hit.
        /// </summary>
        public static int PickVertexFromHit(BVHHit hit, EditableMeshData data)
        {
            if (!hit.Valid) return -1;
            return data.Weld.OriginalToWelded[hit.NearestVertexOriginal];
        }

        // ──────────────────────────────────────────────
        // Skinned Display overloads
        // ──────────────────────────────────────────────

        /// <summary>
        /// Pick vertex using display (posed) positions for screen projection.
        /// Returns the welded vertex index (same indices as bind-pose).
        /// </summary>
        public static int PickVertexDisplay(Vector2 guiMousePos, EditableMeshData data, Camera cam,
            float pixelThreshold = 20f, bool xRay = true)
        {
            if (!data.HasDisplayPositions)
                return PickVertex(guiMousePos, data, cam, pixelThreshold, xRay);

            float bestDistSq = pixelThreshold * pixelThreshold;
            int bestWelded = -1;

            for (int w = 0; w < data.Weld.WeldedCount; w++)
            {
                if (data.VertexHidden != null && data.VertexHidden(w)) continue;
                Vector3 worldPos = data.GetDisplayWorldPosition(w);
                Vector2 guiPos = HandleUtility.WorldToGUIPoint(worldPos);
                Vector3 screenCheck = cam.WorldToScreenPoint(worldPos);
                if (screenCheck.z <= 0) continue;

                float dx = guiPos.x - guiMousePos.x;
                float dy = guiPos.y - guiMousePos.y;
                float dSq = dx * dx + dy * dy;

                if (dSq < bestDistSq)
                {
                    if (!xRay && IsOccludedDisplay(worldPos, cam, data))
                        continue;
                    bestDistSq = dSq;
                    bestWelded = w;
                }
            }

            return bestWelded;
        }

        static bool IsOccludedDisplay(Vector3 worldPos, Camera cam, EditableMeshData data)
        {
            Vector3 camPos = cam.transform.position;
            Vector3 toVertex = worldPos - camPos;
            float vertexDist = toVertex.magnitude;
            if (vertexDist < 1e-5f) return false;

            Ray worldRay = new Ray(camPos, toVertex / vertexDist);
            // Display BVH is in world space (identity transform)
            var hit = data.GetDisplayBVH().Raycast(worldRay, data.TriangleHidden);
            if (!hit.Valid) return false;

            float hitDist = Vector3.Distance(camPos, hit.ClosestPoint);
            return hitDist < vertexDist - OcclusionTolerance.At(vertexDist);
        }
    }
}
