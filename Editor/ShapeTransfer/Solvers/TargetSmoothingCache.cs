using BaviGeometry.Common;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// Per-target cache of nearest-source-vertex distances/indices and the rest-pose
    /// penetration BVH. Built once per target before the per-shape loop and reused by
    /// every call to SpatialSmoothByDistance, AttenuateBySourceDistance, ClampToNearestSource,
    /// and CorrectPenetration — avoids the O(N×M) brute-force scans those methods would
    /// otherwise repeat for every blendshape.
    /// </summary>
    public class TargetSmoothingCache
    {
        /// <summary>Squared distance from each target welded vertex to its nearest source welded vertex (world-space).</summary>
        public float[] NearestSrcDistSq;
        /// <summary>Index of the nearest source welded vertex for each target welded vertex.</summary>
        public int[] NearestSrcIdx;
        /// <summary>
        /// Squared distance from each target welded vertex to the source's surface (its closest point on a triangle), for Smooth
        /// far from the source's experimental Distance to the surface (2.1.0). Null when that is off.
        /// </summary>
        public float[] NearestSrcSurfaceDistSq;
        /// <summary>
        /// The target's welded positions where they really are, when the transfer works by place in another pose (Legs spread,
        /// 2.1.0): the clipping test and Correct penetration read these. Null: the same as the positions the transfer works with.
        /// </summary>
        public Vector3[] TargetRealPos;


        // ── Penetration correction rest-pose data (Smart mode only) ──
        /// <summary>Source local verts transformed to world space (rest pose). Set only if penetration correction is enabled.</summary>
        public Vector3[] RestSrcWorld;
        /// <summary>Per-source-vertex normals in world space (rest pose).</summary>
        public Vector3[] RestSrcNormals;
        /// <summary>BVH over the rest-pose displaced source mesh.</summary>
        public BVHTree RestBvh;
        /// <summary>True for target verts already clipping the rest-pose source (Smart mode skips these).</summary>
        public bool[] WasClipping;
        /// <summary>True when the rest-pose penetration data above has been populated.</summary>
        public bool HasRestPenetrationData;

        // ── The part-aware test (2.0.107, Docs/38 V-6): the viewer's test, so the two never disagree ──
        /// <summary>The source's parts by bone (shared by every target and shape of a run); null: the old whole-body test.</summary>
        public ClippingParts Parts;
        /// <summary>Each target welded vertex's bone in the source's terms (aligned with the transfer's target weld).</summary>
        public int[] TargetBones;
    }
}
