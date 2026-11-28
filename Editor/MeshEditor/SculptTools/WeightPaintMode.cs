using BaviGeometry.Common;
using System.Collections.Generic;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.SculptTools
{
    /// <summary>
    /// Weight paint brush tools for painting vertex group weights directly on the mesh.
    /// Draw mode lerps toward TargetWeight (Ctrl-hold lerps toward 0).
    /// Smooth mode averages with neighbors.
    /// AverageAll (Average pressed with Shift, 2026-11-22) moves every unlocked bone group toward its own average under
    /// the brush. Not stored: new values go at the end all the same.
    /// </summary>
    public enum WeightPaintMode
    {
        Smooth,
        Draw,
        Average,
        SmoothAll,
        Restore,
        AverageAll
    }
}
