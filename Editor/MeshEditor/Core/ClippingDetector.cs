using BaviGeometry.Common;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// Detects mesh-mesh clipping/intersection between the active mesh and context meshes.
    /// Uses ray-cast parity (odd intersections = inside) to identify penetrating vertices.
    /// </summary>
    public class ClippingDetector
    {
        public struct ClippingVertex
        {
            public int WeldedIndex;
            public Vector3 PushDirection; // suggested direction to resolve (surface normal at closest point)
            public float Depth;           // penetration depth
        }

        /// <summary>Set of welded vertex indices that are clipping through context meshes.</summary>
        public HashSet<int> ClippingVertices { get; private set; } = new HashSet<int>();

        /// <summary>Detailed clipping info per vertex (direction + depth for guided fixing).</summary>
        public List<ClippingVertex> ClippingDetails { get; private set; } = new List<ClippingVertex>();

        /// <summary>Set of original triangle indices that have at least one clipping vertex.</summary>
        public HashSet<int> ClippingTriangles { get; private set; } = new HashSet<int>();

        public bool HasClipping => ClippingVertices.Count > 0;

        /// <summary>Bumped by every detection and clear, so a reader knows the sets changed (the overlay).</summary>
        public int Version { get; private set; }

        /// <summary>
        /// Detect which vertices of the active mesh are inside any context mesh.
        /// Context meshes must have their BVH trees pre-built.
        /// </summary>
        public void Detect(EditableMeshData activeMesh, List<ContextMeshData> contextMeshes)
        {
            Version++;
            ClippingVertices.Clear();
            ClippingDetails.Clear();
            ClippingTriangles.Clear();

            if (contextMeshes == null || contextMeshes.Count == 0) return;

            for (int w = 0; w < activeMesh.Weld.WeldedCount; w++)
            {
                Vector3 worldPos = activeMesh.GetWorldPosition(w);

                foreach (var ctx in contextMeshes)
                {
                    if (!ctx.WorldBounds.Contains(worldPos)) continue;

                    // Transform to context mesh's local space
                    Vector3 localPos = ctx.WorldToLocal.MultiplyPoint3x4(worldPos);

                    // Ray-cast parity test: cast along +Y in local space
                    Ray testRay = new Ray(localPos, Vector3.up);
                    int intersections = ctx.BVH.CountRayIntersections(testRay);

                    if (intersections % 2 == 1) // odd = inside
                    {
                        ClippingVertices.Add(w);

                        // Find closest surface point for push direction
                        BVHHit closest = ctx.BVH.FindClosest(localPos);
                        if (closest.Valid)
                        {
                            Vector3 pushLocal = (localPos - closest.ClosestPoint).normalized;
                            Vector3 pushWorld = ctx.LocalToWorld.MultiplyVector(pushLocal).normalized;
                            float depth = closest.Distance;

                            ClippingDetails.Add(new ClippingVertex
                            {
                                WeldedIndex = w,
                                PushDirection = pushWorld,
                                Depth = depth
                            });
                        }
                        break; // found clipping in one context mesh, no need to check others
                    }
                }
            }

            // Build clipping triangle set
            for (int t = 0; t < activeMesh.Triangles.Length; t += 3)
            {
                int w0 = activeMesh.Weld.OriginalToWelded[activeMesh.Triangles[t]];
                int w1 = activeMesh.Weld.OriginalToWelded[activeMesh.Triangles[t + 1]];
                int w2 = activeMesh.Weld.OriginalToWelded[activeMesh.Triangles[t + 2]];

                if (ClippingVertices.Contains(w0) || ClippingVertices.Contains(w1) || ClippingVertices.Contains(w2))
                    ClippingTriangles.Add(t / 3);
            }
        }

        public void Clear()
        {
            Version++;
            ClippingVertices.Clear();
            ClippingDetails.Clear();
            ClippingTriangles.Clear();
        }
    }

    /// <summary>
    /// Pre-processed context mesh data for clipping detection.
    /// Built once per context mesh when entering edit mode.
    /// </summary>
    public class ContextMeshData
    {
        public Mesh Mesh;
        public Transform Transform;
        public Matrix4x4 LocalToWorld;
        public Matrix4x4 WorldToLocal;
        public Bounds WorldBounds;
        public BVHTree BVH;

        public static ContextMeshData Build(Renderer renderer)
        {
            Mesh mesh = null;
            Transform transform = renderer.transform;

            if (renderer is SkinnedMeshRenderer smr)
            {
                // Bake the current posed mesh for accurate clipping detection. With the renderer's scale (2.1.0): the
                // test below goes through the full worldToLocalMatrix, and a bake without the scale was compared at
                // p / scale against a full-size body, so clipping was missed or reported falsely on a scaled mesh.
                mesh = new Mesh();
                smr.BakeMesh(mesh, true);
            }
            else if (renderer is MeshRenderer mr)
            {
                var mf = renderer.GetComponent<MeshFilter>();
                if (mf != null) mesh = mf.sharedMesh;
            }

            if (mesh == null || mesh.vertexCount == 0) return null;

            var data = new ContextMeshData
            {
                Mesh = mesh,
                Transform = transform,
                LocalToWorld = transform.localToWorldMatrix,
                WorldToLocal = transform.worldToLocalMatrix,
                WorldBounds = renderer.bounds,
                BVH = new BVHTree(mesh.vertices, mesh.triangles)
            };

            return data;
        }
    }
}
