using BaviGeometry.Native;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using BaviGeometry.Common;
using Debug = UnityEngine.Debug;

namespace BaviGeometry.WeightTransfer
{
    public class WeightTransferTargetResult
    {
        public SkinnedMeshRenderer Renderer;
        public Mesh OriginalMesh;
        public Mesh GeneratedMesh;
        public string AssetPath;
        public int MappedBones;
        public int UnmappedBones;
        public int PreservedBoneCount;
        public int MatchedVertices;
        public int TotalVertices;

        // ── What Generate keeps for the viewer and for Apply (2.1.0, fourteenth round) ──

        /// <summary>The solved weights, vertex-major (<c>v * BoneCount + b</c>), as <see cref="BoneWeightWriter"/> writes them.</summary>
        public float[] FullWeights;
        /// <summary>The target's bone count (its renderer's bones).</summary>
        public int BoneCount;
        /// <summary>The target's bones whose weights were kept as they were (preserved bones).</summary>
        public HashSet<int> LockedBones;
        /// <summary>The vertices the transfer kept as they were (masked out, or on preserved bones only); null if none.</summary>
        public bool[] KeptVertices;
        /// <summary>The vertices whose weight is all on bones Matching ▸ Lock keeps (2.1.0); null without a Lock or when none is.</summary>
        public bool[] LockedVertices;
        /// <summary>The target's positions as the transfer measured them (world space, in the transfer's pose).</summary>
        public Vector3[] MeasuredPositions;
        /// <summary>The per-vertex distances, anchor confidences and anchored state of this run (<see cref="VisualizationData"/>).</summary>
        public VisualizationData Measures;
        /// <summary>What each step after matching changed per vertex, and the mask as used (<see cref="WeightStepRecord"/>; Generate only).</summary>
        public WeightStepRecord Steps;
    }
}
