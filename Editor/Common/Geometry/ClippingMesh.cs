using System.Collections.Generic;
using BaviGeometry.ShapeTransfer;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// ONE CLOTHING MESH OF A CLIPPING CHECK (2.0.107, Docs/38): welded rest positions, its own copy of the body's shape
    /// when it has one (after a transfer, or shipped with it), each vertex's body bone, its edges (for the areas), and the
    /// weld (to colour the split vertices).
    /// </summary>
    public sealed class ClippingMesh
    {
        public readonly Vector3[] Rest;
        /// <summary>Its own shape of the body's shape's name, or null: it lacks it.</summary>
        public readonly BlendShapeOffsets OwnShape;
        /// <summary>Each welded vertex's bone, as the body's bone index, or −1 (measured against the whole body).</summary>
        public readonly int[] Bone;
        /// <summary>Welded edges, as pairs.</summary>
        public readonly int[] Edges;
        /// <summary>Welded triangles (the front of each by its winding: <see cref="ClippingFilters.BackFacesOnly"/>).</summary>
        public readonly int[] Triangles;

        // Each welded vertex's triangles (their first index in Triangles), made on first use and shared by the copies at other positions.
        sealed class Corners { public int[][] OfVertex; }
        readonly Corners _corners;

        /// <summary>The triangles (their first index in <see cref="Triangles"/>) round each welded vertex.</summary>
        internal int[][] TrianglesOfVertex
        {
            get
            {
                if (_corners.OfVertex != null) return _corners.OfVertex;
                var lists = new List<int>[Rest.Length];
                for (int t = 0; t + 2 < Triangles.Length; t += 3)
                    for (int k = 0; k < 3; k++)
                    {
                        int v = Triangles[t + k];
                        if (v >= 0 && v < lists.Length) (lists[v] ??= new List<int>(6)).Add(t);
                    }
                var of = new int[lists.Length][];
                for (int v = 0; v < of.Length; v++) of[v] = lists[v]?.ToArray() ?? System.Array.Empty<int>();
                return _corners.OfVertex = of;
            }
        }
        /// <summary>The weld of the split mesh, or null when the arrays are not welded from one.</summary>
        public readonly WeldMap Weld;

        public int VertexCount => Rest.Length;

        public ClippingMesh(Vector3[] restWelded, int[] trianglesWelded, int[] bone, BlendShapeOffsets ownShape, WeldMap weld = null)
        {
            Rest = restWelded;
            OwnShape = ownShape;
            Bone = bone ?? Filled(restWelded.Length, -1);
            Weld = weld;
            Triangles = trianglesWelded;
            _corners = new Corners();
            // 2.1.0, fourteenth round: a mixing comparer (a long's own hash XORs its halves, and edge keys collide).
            var edges = new HashSet<long>(new LongKeyComparer());
            var list = new List<int>();
            for (int i = 0; i + 2 < trianglesWelded.Length; i += 3)
                for (int k = 0; k < 3; k++)
                {
                    int a = trianglesWelded[i + k], b = trianglesWelded[i + (k + 1) % 3];
                    if (a == b) continue;
                    long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                    if (!edges.Add(key)) continue;
                    list.Add(a); list.Add(b);
                }
            Edges = list.ToArray();
        }

        /// <summary>
        /// Each welded vertex's bone in the body's terms (<paramref name="parts"/>): its strongest bone by name, or the
        /// nearest parent the body has (an outfit's own skirt or breast physics bone); −1 when none. Null without bone
        /// weights. The transfer calls it with its own weld of the target (Correct penetration, page 38's V-6).
        /// </summary>
        public static int[] BonesFor(SkinnedMeshRenderer renderer, WeldMap weld, ClippingParts parts)
        {
            Mesh mesh = renderer != null ? renderer.sharedMesh : null;
            if (mesh == null || parts == null || weld == null) return null;
            BoneWeight[] weights = mesh.boneWeights;
            Transform[] bones = renderer.bones;
            if (weights == null || weights.Length != weld.OriginalToWelded.Length || bones == null || bones.Length == 0) return null;
            var mapped = new int[bones.Length];
            for (int b = 0; b < bones.Length; b++)
            {
                mapped[b] = -1;
                for (Transform t = bones[b]; t != null && mapped[b] < 0; t = t.parent) mapped[b] = parts.BoneId(t.name);
            }
            var bone = new int[weld.WeldedCount];
            for (int w = 0; w < bone.Length; w++)
            {
                int bi = weights[weld.WeldedToOriginal[w][0]].boneIndex0;
                bone[w] = bi >= 0 && bi < mapped.Length ? mapped[bi] : -1;
            }
            return bone;
        }

        /// <summary>
        /// The same mesh at other rest positions (2.1.0: an Active shapes weight changed): the weld, bones, edges and own
        /// shape are kept, so only the positions are read again. The weld is the one made at the first positions: split
        /// vertices that share a place share their shape offsets as well, so they stay together.
        /// </summary>
        public ClippingMesh WithRest(Vector3[] restWelded) => new ClippingMesh(this, OwnShape, restWelded);

        /// <summary>
        /// A renderer's welded rest positions through an existing <paramref name="weld"/>, with <paramref name="active"/>
        /// on, in the space of <paramref name="mode"/>: what <see cref="From"/> reads, without welding again (2.1.0).
        /// </summary>
        public static Vector3[] WeldedRest(SkinnedMeshRenderer renderer, VertexTransformMode mode, WeldMap weld,
            IReadOnlyList<BlendShapeActivation> active)
        {
            Mesh mesh = renderer.sharedMesh;
            Matrix4x4 m = MeshDataExtractor.MeshToWorld(renderer, mode);
            Vector3[] local = MeshDataExtractor.LocalVertices(mesh, active);
            var rest = new Vector3[weld.WeldedCount];
            for (int w = 0; w < rest.Length; w++) rest[w] = m.MultiplyPoint3x4(local[weld.WeldedToOriginal[w][0]]);
            return rest;
        }

        ClippingMesh(ClippingMesh from, BlendShapeOffsets ownShape, Vector3[] rest = null)
        {
            Rest = rest ?? from.Rest;
            Bone = from.Bone;
            Edges = from.Edges;
            Triangles = from.Triangles;
            _corners = from._corners;
            Weld = from.Weld;
            OwnShape = ownShape;
        }

        /// <summary>The same mesh with another shape of its own (null: none); the arrays are shared.</summary>
        public ClippingMesh WithShape(BlendShapeOffsets ownShape) => new ClippingMesh(this, ownShape);

        static int[] Filled(int n, int value)
        {
            var a = new int[n];
            for (int i = 0; i < n; i++) a[i] = value;
            return a;
        }

        /// <summary>
        /// A renderer's mesh in the space of <paramref name="mode"/>, welded at <paramref name="weldDistance"/>, its bones
        /// named in the body's terms (a bone the body does not have takes its nearest parent the body has), and its own
        /// shape named <paramref name="shapeName"/> if it has one. Null with <paramref name="problem"/> when its mesh
        /// cannot be read.
        /// </summary>
        public static ClippingMesh From(SkinnedMeshRenderer renderer, VertexTransformMode mode, float weldDistance,
            ClippingBody body, string shapeName, out string problem, IReadOnlyList<BlendShapeActivation> active = null)
        {
            problem = null;
            Mesh mesh = renderer != null ? renderer.sharedMesh : null;
            if (mesh == null) { problem = "has no mesh"; return null; }
            if (!mesh.isReadable) { problem = "cannot be read (Read/Write is off in its import settings)"; return null; }
            Matrix4x4 m = MeshDataExtractor.MeshToWorld(renderer, mode);
            // 2.1.0: its active shapes on (Active shapes), as the transfer measures it.
            Vector3[] local = MeshDataExtractor.LocalVertices(mesh, active);
            var split = new Vector3[local.Length];
            for (int i = 0; i < local.Length; i++) split[i] = m.MultiplyPoint3x4(local[i]);
            WeldMap weld = MeshDataExtractor.ComputeWeldMap(split, Mathf.Max(weldDistance, 1e-7f));
            var rest = new Vector3[weld.WeldedCount];
            for (int w = 0; w < rest.Length; w++) rest[w] = split[weld.WeldedToOriginal[w][0]];
            int[] tris = mesh.triangles;
            var trisWelded = new int[tris.Length];
            for (int i = 0; i < tris.Length; i++) trisWelded[i] = weld.OriginalToWelded[tris[i]];

            int shapeIndex = string.IsNullOrEmpty(shapeName) ? -1 : mesh.GetBlendShapeIndex(shapeName);
            BlendShapeOffsets own = shapeIndex >= 0 ? BlendShapeOffsets.Read(mesh, shapeIndex, m, weld) : null;

            int[] bone = body != null ? BonesFor(renderer, weld, body.Parts) : null;
            return new ClippingMesh(rest, trisWelded, bone, own, weld);
        }
    }
}
