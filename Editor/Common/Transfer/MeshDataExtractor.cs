using BaviGeometry.Common;
using BaviGeometry.ShapeTransfer;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{

    public static class MeshDataExtractor
    {
        public static TransferMeshData ExtractWorldSpace(SkinnedMeshRenderer renderer)
        {
            return ExtractWorldSpace(renderer, VertexTransformMode.RestPose);
        }

        public static TransferMeshData ExtractWorldSpace(SkinnedMeshRenderer renderer, VertexTransformMode mode)
        {
            Mesh mesh = renderer.sharedMesh;
            if (mesh == null || !mesh.isReadable)
                throw new System.InvalidOperationException(
                    $"Mesh '{(mesh != null ? mesh.name : "null")}' is not readable.");

            Vector3[] localVerts = mesh.vertices;
            Vector3[] localNormals = mesh.normals;
            int[] tris = mesh.triangles;

            Matrix4x4 meshToWorld = MeshToWorld(renderer, mode);

            Matrix4x4 worldToMesh = meshToWorld.inverse;

            var data = new TransferMeshData
            {
                VertexCount = localVerts.Length,
                TriangleCount = tris.Length / 3,
                Triangles = tris,
                LocalToWorld = meshToWorld,
                WorldToLocal = worldToMesh,
                Vertices = new Vector3[localVerts.Length],
                Normals = new Vector3[localVerts.Length]
            };

            for (int i = 0; i < localVerts.Length; i++)
            {
                data.Vertices[i] = meshToWorld.MultiplyPoint3x4(localVerts[i]);
                data.Normals[i] = meshToWorld.MultiplyVector(localNormals[i]).normalized;
            }

            return data;
        }

        /// <summary>
        /// The matrix from a renderer's mesh to the space the transfers work in (2.0.107: one place; it was written out
        /// in both extractors).
        ///
        /// | Mode | Matrix | Where it is right |
        /// |---|---|---|
        /// | RestPose | none: the mesh's own vertices | Only where the renderer sat at the origin, unrotated and unscaled, when the mesh was bound. Mesh space is the renderer's local space at bind time (each bind pose is the bone's inverse world matrix times the renderer's world matrix, both taken then), not world space. |
        /// | RendererTransform | renderer.transform | Only where the renderer object still stands where its bones bound it; the skinning ignores this transform. |
        /// | BindPose (the default) | one bone's skin frame, bone.localToWorld × its bind pose | Where the mesh is drawn, whenever every bone of the mesh carries the same transform since binding (no pose, no merged parts bound in other frames). |
        ///
        /// Measured on the owner's scene (2026-11-08, 129 body-clothing pairs): Bind Pose matched every pair as drawn;
        /// Renderer Transform misplaced 25 and Rest Pose 88.
        ///
        /// BindPose takes the renderer's root bone when it is in the bone list, else the first bone that exists (2.1.0,
        /// as the Mesh Editor places a mesh). It took bones[0], whatever bone that was: on the owner's Liloumois the body
        /// and most clothing list a hair bone first (SideHair_R_05), so a moved hair strand would have moved the whole mesh.
        /// </summary>
        public static Matrix4x4 MeshToWorld(SkinnedMeshRenderer renderer, VertexTransformMode mode)
        {
            if (mode == VertexTransformMode.RestPose) return Matrix4x4.identity;
            if (mode == VertexTransformMode.BindPose)
            {
                int frame = FrameBone(renderer);
                if (frame >= 0) return renderer.bones[frame].localToWorldMatrix * renderer.sharedMesh.bindposes[frame];
            }
            return renderer.transform.localToWorldMatrix;
        }

        /// <summary>The bone whose skin frame places the mesh in Bind Pose: the root bone if listed, else the first that exists; -1 when none can.</summary>
        internal static int FrameBone(SkinnedMeshRenderer renderer)
        {
            Mesh mesh = renderer != null ? renderer.sharedMesh : null;
            Transform[] bones = renderer != null ? renderer.bones : null;
            Matrix4x4[] bindposes = mesh != null ? mesh.bindposes : null;
            int usable = bones != null && bindposes != null ? Mathf.Min(bones.Length, bindposes.Length) : 0;
            Transform root = renderer != null ? renderer.rootBone : null;
            if (root != null)
                for (int i = 0; i < usable; i++)
                    if (bones[i] == root) return i;
            for (int i = 0; i < usable; i++)
                if (bones[i] != null) return i;
            return -1;
        }

        /// <summary>
        /// The renderer's vertices where the Scene view draws them: skinned in its current pose with the shape weights
        /// set in its Inspector, in world space. One place for every caller (2.1.0).
        /// </summary>
        /// <remarks>
        /// <c>BakeMesh(mesh)</c> bakes without the renderer's scale (its <c>useScale</c> is false by default), so
        /// <c>TransformPoint</c> after it applied the scale a second time. Every bake that was then placed with the
        /// renderer's transform was wrong by its scale: measured on the owner's scene, 0.48 m on Milltina (scale 1.3) and
        /// 0.15 m on Lime's outfit scaled 1.116. With <c>useScale</c> the bake is in the renderer's full local space,
        /// which <c>TransformPoint</c> undoes exactly.
        /// </remarks>
        public static Vector3[] BakedWorld(SkinnedMeshRenderer renderer)
        {
            var baked = new Mesh();
            try
            {
                renderer.BakeMesh(baked, true);
                Vector3[] verts = baked.vertices;
                Matrix4x4 toWorld = renderer.transform.localToWorldMatrix;
                for (int i = 0; i < verts.Length; i++) verts[i] = toWorld.MultiplyPoint3x4(verts[i]);
                return verts;
            }
            finally
            {
                Object.DestroyImmediate(baked);
            }
        }

        /// <summary>
        /// The mesh's vertices in mesh space with <paramref name="held"/> applied at their weights (2.1.0: a transfer's
        /// source with shapes held). Each shape's last frame, scaled by weight over that frame's weight, as
        /// <see cref="ExtractWorldSpaceWithBlendShapes(SkinnedMeshRenderer, List{BlendShapeActivation}, VertexTransformMode)"/>
        /// reads it. Null or empty <paramref name="held"/>: the mesh's own vertices.
        /// </summary>
        public static Vector3[] LocalVertices(Mesh mesh, IReadOnlyList<BlendShapeActivation> held)
        {
            Vector3[] verts = mesh.vertices;
            // Each name once at 0..100 (a review: the viewer summed a name listed twice where the transfer took the last).
            held = BlendShapeActivation.Active(mesh, held);
            if (held == null || held.Count == 0) return verts;
            int n = verts.Length;
            var delta = new Vector3[n];
            foreach (BlendShapeActivation activation in held)
            {
                if (activation == null || activation.Weight == 0f || string.IsNullOrEmpty(activation.Name)) continue;
                int shape = mesh.GetBlendShapeIndex(activation.Name);
                if (shape < 0) continue;
                int frames = mesh.GetBlendShapeFrameCount(shape);
                if (frames == 0) continue;
                float frameWeight = mesh.GetBlendShapeFrameWeight(shape, frames - 1);
                if (frameWeight == 0f) continue;
                mesh.GetBlendShapeFrameVertices(shape, frames - 1, delta, null, null);
                float scale = activation.Weight / frameWeight;
                for (int i = 0; i < n; i++) verts[i] += delta[i] * scale;
            }
            return verts;
        }

        public static TransferMeshData ExtractWorldSpaceWithBlendShapes(
            SkinnedMeshRenderer renderer,
            List<BlendShapeActivation> blendshapeActivations)
        {
            return ExtractWorldSpaceWithBlendShapes(renderer, blendshapeActivations, VertexTransformMode.RestPose);
        }

        public static TransferMeshData ExtractWorldSpaceWithBlendShapes(
            SkinnedMeshRenderer renderer,
            List<BlendShapeActivation> blendshapeActivations,
            VertexTransformMode mode)
        {
            if (blendshapeActivations == null || blendshapeActivations.Count == 0)
                return ExtractWorldSpace(renderer, mode);

            Mesh mesh = renderer.sharedMesh;
            if (mesh == null || !mesh.isReadable)
                throw new System.InvalidOperationException(
                    $"Mesh '{(mesh != null ? mesh.name : "null")}' is not readable.");

            Matrix4x4 meshToWorld = MeshToWorld(renderer, mode);
            Matrix4x4 worldToMesh = meshToWorld.inverse;
            Vector3[] localVerts = mesh.vertices;
            Vector3[] localNormals = mesh.normals;
            int[] tris = mesh.triangles;
            int vertCount = localVerts.Length;

            var deformedVerts = new Vector3[vertCount];
            var deformedNormals = new Vector3[vertCount];
            System.Array.Copy(localVerts, deformedVerts, vertCount);
            System.Array.Copy(localNormals, deformedNormals, vertCount);

            var deltaVerts = new Vector3[vertCount];
            var deltaNormals = new Vector3[vertCount];
            var deltaTangents = new Vector3[vertCount];

            foreach (var activation in blendshapeActivations)
            {
                if (activation.Weight <= 0f) continue;
                int shapeIdx = mesh.GetBlendShapeIndex(activation.Name);
                if (shapeIdx < 0) continue;
                int frameCount = mesh.GetBlendShapeFrameCount(shapeIdx);
                if (frameCount == 0) continue;

                int frameIdx = frameCount - 1;
                float frameWeight = mesh.GetBlendShapeFrameWeight(shapeIdx, frameIdx);
                mesh.GetBlendShapeFrameVertices(shapeIdx, frameIdx, deltaVerts, deltaNormals, deltaTangents);

                float scale = (activation.Weight / 100f) * (100f / frameWeight);
                for (int i = 0; i < vertCount; i++)
                {
                    deformedVerts[i] += deltaVerts[i] * scale;
                    deformedNormals[i] += deltaNormals[i] * scale;
                }
            }

            var data = new TransferMeshData
            {
                VertexCount = vertCount,
                TriangleCount = tris.Length / 3,
                Triangles = tris,
                LocalToWorld = meshToWorld,
                WorldToLocal = worldToMesh,
                Vertices = new Vector3[vertCount],
                Normals = new Vector3[vertCount]
            };

            for (int i = 0; i < vertCount; i++)
            {
                data.Vertices[i] = meshToWorld.MultiplyPoint3x4(deformedVerts[i]);
                data.Normals[i] = meshToWorld.MultiplyVector(deformedNormals[i]).normalized;
            }

            return data;
        }

        public static TransferMeshData ExtractLocalSpace(Mesh mesh)
        {
            return new TransferMeshData
            {
                VertexCount = mesh.vertexCount,
                TriangleCount = mesh.triangles.Length / 3,
                Triangles = mesh.triangles,
                Vertices = mesh.vertices,
                Normals = mesh.normals,
                LocalToWorld = Matrix4x4.identity,
                WorldToLocal = Matrix4x4.identity
            };
        }

        public static BlendShapeData[] ExtractBlendShapes(Mesh mesh)
        {
            int count = mesh.blendShapeCount;
            var shapes = new BlendShapeData[count];

            for (int i = 0; i < count; i++)
            {
                int frameCount = mesh.GetBlendShapeFrameCount(i);
                int frameIdx = frameCount - 1;

                var deltaVerts = new Vector3[mesh.vertexCount];
                var deltaNormals = new Vector3[mesh.vertexCount];
                var deltaTangents = new Vector3[mesh.vertexCount];

                mesh.GetBlendShapeFrameVertices(i, frameIdx, deltaVerts, deltaNormals, deltaTangents);

                shapes[i] = new BlendShapeData
                {
                    Name = mesh.GetBlendShapeName(i),
                    Weight = mesh.GetBlendShapeFrameWeight(i, frameIdx),
                    DeltaVertices = deltaVerts,
                    DeltaNormals = deltaNormals,
                    DeltaTangents = deltaTangents
                };
            }

            return shapes;
        }

        public static BlendShapeData ExtractBlendShape(Mesh mesh, int shapeIndex)
        {
            int frameCount = mesh.GetBlendShapeFrameCount(shapeIndex);
            int frameIdx = frameCount - 1;

            var deltaVerts = new Vector3[mesh.vertexCount];
            var deltaNormals = new Vector3[mesh.vertexCount];
            var deltaTangents = new Vector3[mesh.vertexCount];

            mesh.GetBlendShapeFrameVertices(shapeIndex, frameIdx, deltaVerts, deltaNormals, deltaTangents);

            return new BlendShapeData
            {
                Name = mesh.GetBlendShapeName(shapeIndex),
                Weight = mesh.GetBlendShapeFrameWeight(shapeIndex, frameIdx),
                DeltaVertices = deltaVerts,
                DeltaNormals = deltaNormals,
                DeltaTangents = deltaTangents
            };
        }

        public static double[] VerticesToDoubleArray(Vector3[] verts)
        {
            var arr = new double[verts.Length * 3];
            for (int i = 0; i < verts.Length; i++)
            {
                arr[i * 3]     = verts[i].x;
                arr[i * 3 + 1] = verts[i].y;
                arr[i * 3 + 2] = verts[i].z;
            }
            return arr;
        }

        public static WeldMap ComputeWeldMap(Vector3[] vertices, float epsilon = 1e-5f)
        {
            int n = vertices.Length;
            // Weld split vertices Off passes 0: nothing is welded, each vertex is its own (2.1.0, a test: the grid below
            // divided by 0, put every vertex in one cell and compared all with all, 17.5 s at 50,000 vertices).
            if (!(epsilon > 0f) || float.IsInfinity(epsilon))
            {
                var identity = new int[n];
                var groupsOfOne = new int[n][];
                for (int i = 0; i < n; i++) { identity[i] = i; groupsOfOne[i] = new[] { i }; }
                return new WeldMap { OriginalToWelded = identity, WeldedToOriginal = groupsOfOne, WeldedCount = n };
            }
            var originalToWelded = new int[n];
            float epsSq = epsilon * epsilon;
            float invCell = 1f / epsilon;

            var cellToReps = new Dictionary<long, List<int>>(n, new LongKeyComparer());
            var allGroups = new List<List<int>>();

            for (int i = 0; i < n; i++)
            {
                Vector3 v = vertices[i];
                long hx = (long)Mathf.FloorToInt(v.x * invCell);
                long hy = (long)Mathf.FloorToInt(v.y * invCell);
                long hz = (long)Mathf.FloorToInt(v.z * invCell);

                int matchedGroup = -1;
                for (int dx = -1; dx <= 1 && matchedGroup < 0; dx++)
                for (int dy = -1; dy <= 1 && matchedGroup < 0; dy++)
                for (int dz = -1; dz <= 1 && matchedGroup < 0; dz++)
                {
                    long key = (hx + dx) * 73856093L ^ (hy + dy) * 19349663L ^ (hz + dz) * 83492791L;
                    if (!cellToReps.TryGetValue(key, out var reps)) continue;

                    foreach (int rep in reps)
                    {
                        if ((vertices[rep] - v).sqrMagnitude < epsSq)
                        {
                            matchedGroup = originalToWelded[rep];
                            break;
                        }
                    }
                }

                if (matchedGroup >= 0)
                {
                    originalToWelded[i] = matchedGroup;
                    allGroups[matchedGroup].Add(i);
                }
                else
                {
                    int groupIdx = allGroups.Count;
                    originalToWelded[i] = groupIdx;
                    allGroups.Add(new List<int> { i });

                    long cellKey = hx * 73856093L ^ hy * 19349663L ^ hz * 83492791L;
                    if (!cellToReps.TryGetValue(cellKey, out var cellList))
                    {
                        cellList = new List<int>();
                        cellToReps[cellKey] = cellList;
                    }
                    cellList.Add(i);
                }
            }

            var weldedToOriginal = new int[allGroups.Count][];
            for (int i = 0; i < allGroups.Count; i++)
                weldedToOriginal[i] = allGroups[i].ToArray();

            return new WeldMap
            {
                OriginalToWelded = originalToWelded,
                WeldedToOriginal = weldedToOriginal,
                WeldedCount = allGroups.Count
            };
        }

        public static TransferMeshData CreateWeldedMeshData(TransferMeshData original, WeldMap weldMap)
        {
            int wn = weldMap.WeldedCount;
            var weldedVerts = new Vector3[wn];
            var weldedNormals = new Vector3[wn];

            for (int wi = 0; wi < wn; wi++)
            {
                int[] originals = weldMap.WeldedToOriginal[wi];
                Vector3 posSum = Vector3.zero;
                Vector3 normSum = Vector3.zero;
                foreach (int oi in originals)
                {
                    posSum += original.Vertices[oi];
                    normSum += original.Normals[oi];
                }
                weldedVerts[wi] = posSum / originals.Length;
                weldedNormals[wi] = normSum.normalized;
            }

            var weldedTris = new int[original.Triangles.Length];
            for (int i = 0; i < original.Triangles.Length; i++)
                weldedTris[i] = weldMap.OriginalToWelded[original.Triangles[i]];

            return new TransferMeshData
            {
                Vertices = weldedVerts,
                Normals = weldedNormals,
                Triangles = weldedTris,
                VertexCount = wn,
                TriangleCount = original.TriangleCount,
                LocalToWorld = original.LocalToWorld,
                WorldToLocal = original.WorldToLocal
            };
        }

        public static SpatialMapping UnweldSpatialMapping(
            SpatialMapping weldedMapping, WeldMap weldMap, int originalVertexCount)
        {
            var isMatched = new bool[originalVertexCount];
            var matchedIndices = new List<int>();
            var matchedTris = new List<int>();
            var matchedBarys = new List<Vector3>();
            var matchedDists = new List<float>();

            var weldedMatchData = new Dictionary<int, (int triIdx, Vector3 bary, float dist)>();
            for (int i = 0; i < weldedMapping.MatchedCount; i++)
            {
                int weldedIdx = weldedMapping.MatchedTargetIndices[i];
                weldedMatchData[weldedIdx] = (
                    weldedMapping.SourceTriangleIndices[i],
                    weldedMapping.BarycentricCoords[i],
                    weldedMapping.Distances[i]);
            }

            for (int wi = 0; wi < weldMap.WeldedCount; wi++)
            {
                if (!weldedMapping.IsMatched[wi]) continue;
                if (!weldedMatchData.TryGetValue(wi, out var data)) continue;

                foreach (int origIdx in weldMap.WeldedToOriginal[wi])
                {
                    isMatched[origIdx] = true;
                    matchedIndices.Add(origIdx);
                    matchedTris.Add(data.triIdx);
                    matchedBarys.Add(data.bary);
                    matchedDists.Add(data.dist);
                }
            }

            return new SpatialMapping
            {
                TargetVertexCount = originalVertexCount,
                IsMatched = isMatched,
                MatchedTargetIndices = matchedIndices.ToArray(),
                SourceTriangleIndices = matchedTris.ToArray(),
                BarycentricCoords = matchedBarys.ToArray(),
                Distances = matchedDists.ToArray(),
                MatchedCount = matchedIndices.Count,
                UnmatchedCount = originalVertexCount - matchedIndices.Count
            };
        }
    }
}
