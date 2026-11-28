using BaviGeometry.Common;
using BaviGeometry.ShapeTransfer;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// Result of geometric correspondence matching.
    /// </summary>
    public class CorrespondenceResult
    {
        public int[] MatchedTargetIndices;
        public Vector3[] MatchedDisplacements;
        public float[] MatchedDistances;
        public bool[] IsMatched;
        public int MatchedCount;
        public int UnmatchedCount;
    }
}
