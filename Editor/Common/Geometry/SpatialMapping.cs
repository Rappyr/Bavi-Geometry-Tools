using BaviGeometry.Common;
using BaviGeometry.ShapeTransfer;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// Precomputed spatial mapping from target vertices to source triangles.
    /// Built once per target mesh, reused across all blendshapes.
    /// </summary>
    public class SpatialMapping
    {
        public int TargetVertexCount;
        public bool[] IsMatched;
        public int[] MatchedTargetIndices;
        public int[] SourceTriangleIndices;
        public Vector3[] BarycentricCoords;
        public float[] Distances;
        public int MatchedCount;
        public int UnmatchedCount;
    }
}
