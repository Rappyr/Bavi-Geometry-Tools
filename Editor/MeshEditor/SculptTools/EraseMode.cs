using BaviGeometry.Common;
using System.Collections.Generic;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.MeshEditor.TransformTools;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.SculptTools
{
    public enum EraseMode
    {
        /// <summary>Revert sculpt edits → lerp toward CleanPositions (base + blendshape, before sculpting).</summary>
        Changes,
        /// <summary>Zero out blendshape → lerp toward original base mesh (before blendshape deltas). Only in ModifyBlendShape mode.</summary>
        Blendshape,
    }
}
