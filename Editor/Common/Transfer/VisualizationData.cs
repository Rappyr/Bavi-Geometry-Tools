using BaviGeometry.Common;
using BaviGeometry.ShapeTransfer;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// Per-target diagnostic data cached after the last weight transfer: each result's <c>Measures</c>, which the Weight
    /// Transfer viewer draws (distances, anchoring, filled-in areas) without re-running the solve. The Distance Visualizer
    /// read it too, until it was removed in 2.1.0.
    /// </summary>
    public class VisualizationData
    {
        /// <summary>Per-vertex distance to source surface (meters). Length = vertexCount.</summary>
        public float[] SurfaceDistances;

        /// <summary>Per-vertex anchor confidence [0,1]. SP only; null for heat solver.</summary>
        public float[] Lambdas;

        /// <summary>Per-vertex force-anchored state. SP only; null for heat solver.</summary>
        public bool[] ForceAnchored;

        /// <summary>Per-vertex occlusion (0=visible, nonzero=occluded). SP+visibility only; null otherwise.</summary>
        public int[] Occluded;

        /// <summary>Per-vertex why it is or is not an anchor (<see cref="MatchReason"/>, as bytes). SP only; null for heat solver.</summary>
        public byte[] MatchReasons;

        /// <summary>The anchor distance threshold used (auto or manual). SP only; 0 for heat solver.</summary>
        public float AnchorDistanceThreshold;

        /// <summary>Original vertex count (unwelded) of the target mesh.</summary>
        public int VertexCount;

        // ── Static singleton cache ──

        private static readonly Dictionary<int, VisualizationData> _cache =
            new Dictionary<int, VisualizationData>();

        /// <summary>
        /// Store diagnostic data for a target renderer (keyed by instance ID).
        /// </summary>
        public static void Store(int rendererInstanceId, VisualizationData data)
        {
            _cache[rendererInstanceId] = data;
        }

        /// <summary>
        /// Try to retrieve cached data for a renderer.
        /// </summary>
        public static bool TryGet(int rendererInstanceId, out VisualizationData data)
        {
            return _cache.TryGetValue(rendererInstanceId, out data);
        }

        /// <summary>
        /// Returns true if any cached data exists.
        /// </summary>
        public static bool HasData => _cache.Count > 0;

        /// <summary>
        /// Clear all cached data.
        /// </summary>
        public static void Clear()
        {
            _cache.Clear();
        }
    }
}
