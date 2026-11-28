using BaviGeometry.Common;
using System.Collections.Generic;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;
using BaviGeometry.MeshEditor;

namespace BaviGeometry.MeshEditor.TransformTools
{
    /// <summary>
    /// Per-vertex data cached at drag start. Stores original position and weight
    /// so transforms can be computed as absolute positions from start data,
    /// eliminating drift from incremental deltas (Blender-style).
    /// </summary>
    struct CachedVertex
    {
        public int WeldedIndex;
        /// <summary>The written vertex's slot in DragCache's averaged sums: one per vertex, shared by its parts.</summary>
        public int Slot;
        /// <summary>
        /// The driver's world-to-edit frame as an index into DragCache's flat frame table (Docs/34,
        /// S3 fix 5), -1 for the cache's own <c>WorldToLocal</c>: every part with one mesh, and with
        /// several a part whose driver has no frame of its own. Set by the build only while
        /// <c>SpeedPaths.IndexedDriverFrames</c> is on; read only then.
        /// </summary>
        public int Frame;
        public float Weight;
        /// <summary>
        /// This part's say in its vertex's average (DragCache's averaged path): its weight under Centre
        /// Blend Soft, as always; its CentreBlendRule vote under Narrow Band and Clip at Plane (2.0.78).
        /// </summary>
        public float Vote;
        public Vector3 StartLocalPos;
        public Vector3 StartWorldPos; // cached once at drag start (bone-aware)
        public SymmetryAxis? MirrorAxis; // null = original transform contribution

        // ── THE MIRROR RULE ────────────────────────────────────────────────
        //
        // A mirrored write is the bind-space mirror of the DRIVEN vertex's delta:
        //     d_v = A^-1 D,   d_v' = R d_v,   with A taken from the driven side.
        // It is NEVER a second conversion of the world drag through the partner's own frame.
        // Doing that satisfies neither the shape mirror nor the view mirror, and on a posed rig
        // it roughly doubles the visible error — finding 24, Docs/20-editing-a-posed-mesh.md.
        //
        // These three fields are what makes the rule expressible: the vertex this write mirrors,
        // and where that vertex started. For a direct (unmirrored) contribution they are this
        // vertex's own, so every formula below reads the same on both sides and single-mesh
        // sessions — where one frame serves the whole drag — come out bit for bit unchanged.

        /// <summary>The DRIVEN vertex whose delta this write mirrors. Equals <see cref="WeldedIndex"/> when nothing is mirrored.</summary>
        public int SourceWeldedIndex;
        /// <summary>The driven vertex's drag-start position, bind-pose local.</summary>
        public Vector3 SourceStartLocalPos;
        /// <summary>The driven vertex's drag-start position in world, through the driven vertex's own skin frame.</summary>
        public Vector3 SourceStartWorldPos;
    }
}
