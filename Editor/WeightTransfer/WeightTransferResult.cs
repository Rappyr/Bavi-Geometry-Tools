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
    public class WeightTransferResult
    {
        public List<WeightTransferTargetResult> Results = new List<WeightTransferTargetResult>();
        public List<WeightMeshAssetMapping> AssetMappings = new List<WeightMeshAssetMapping>();
        public bool Success = true;
        public long ElapsedMs;

        /// <summary>Generate only (2.1.0, fourteenth round): nothing was written; <see cref="WeightTransferService.Apply"/> writes it.</summary>
        public bool PreviewOnly;
        /// <summary>The source's positions and triangles as the transfer measured them (world space, in the transfer's pose).</summary>
        public Vector3[] SourcePositions;
        public int[] SourceTriangles;
    }
}
