using BaviGeometry.Common;
using System.Collections.Generic;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.SculptTools
{
    struct WeightPaintSymmetrySpec
    {
        public int Axis;
        public SymmetryMap Map;
        public SpatialSymmetryMap SpatialFallbackMap;
        public float SourceSign;
    }
}
