using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// The one test the editor applies before it inverts a SKIN FRAME — a vertex's blended bone
    /// matrix, <c>A_v = SUM_i w_i (bones[i].localToWorldMatrix * bindposes[i])</c>, which is what
    /// turns a bind-space delta into the movement the user sees (Docs/20-editing-a-posed-mesh.md).
    ///
    /// Why it is needed: a vertex with no weight, or a vertex on a bone scaled to zero, blends to
    /// a matrix with no 3x3 part. <see cref="Matrix4x4.inverse"/> returns the ZERO matrix for it
    /// rather than throwing, so every drag that goes through that frame multiplies by zero: the
    /// mesh does not move, nothing is drawn, and nothing is logged. Silence is worse than wrong,
    /// and in <c>DragCache</c> one such vertex supplies the frame for the whole drag, so it
    /// freezes every healthy vertex with it. Finding 25 on Docs/20.
    /// </summary>
    public static class SkinFrameGuard
    {
        /// <summary>
        /// How flat a frame may get before it stops being usable, as a ratio and not a length.
        ///
        /// The test is <c>|det(A)| / max(|column|)^3</c>, which is 1 for a rotation and k for a
        /// frame squashed by k in one direction, whatever the avatar's scale. So this is not a
        /// tolerance anyone has to tune against a drag distance or a unit: 1e-6 means "flattened
        /// by a factor of a million in some direction", which no rig does on purpose and no
        /// arithmetic reaches by accident. A bone at 1/100 scale reads 1e-2 and passes.
        /// </summary>
        public const float MinConditioning = 1e-6f;

        /// <summary>True when the frame's 3x3 part can be inverted and the result trusted.</summary>
        public static bool IsInvertible(Matrix4x4 frame)
        {
            Vector3 c0 = frame.GetColumn(0);
            Vector3 c1 = frame.GetColumn(1);
            Vector3 c2 = frame.GetColumn(2);
            float scale = Mathf.Max(c0.magnitude, Mathf.Max(c1.magnitude, c2.magnitude));
            if (!(scale > 0f) || float.IsInfinity(scale)) return false;      // catches NaN as well
            float determinant = Vector3.Dot(Vector3.Cross(c0, c1), c2);
            if (float.IsNaN(determinant) || float.IsInfinity(determinant)) return false;
            return Mathf.Abs(determinant) > MinConditioning * scale * scale * scale;
        }

        /// <summary>
        /// The frame if it is usable, otherwise <paramref name="fallback"/> — the frame of the
        /// vertex's own mesh (the edit frame with one mesh), which is what every unposed path
        /// already uses, so the drag carries on in a space that exists instead of stopping dead.
        /// The editor's one caller is MeshEditorSession.UsableEditToWorldOfSplit, which passes
        /// that frame; with several meshes the session's edit frame is another mesh's, so it is
        /// never the fallback (finding 43).
        /// </summary>
        /// <param name="reported">
        /// Per-drag flag owned by the caller. One line per drag: a line per vertex would be its
        /// own bug on a 60k-vertex stroke. A caller that must stay quiet passes it already set.
        /// </param>
        /// <param name="what">The tool saying it, for the Console line.</param>
        public static Matrix4x4 UsableOr(Matrix4x4 frame, Matrix4x4 fallback, ref bool reported, string what)
        {
            if (IsInvertible(frame)) return frame;
            if (!reported)
            {
                reported = true;
                Debug.Log($"[Mesh Editor] {what}: a vertex's skin frame cannot be inverted — a bone "
                    + "scaled to zero, or a vertex with no bone weight. Using the frame of the vertex's "
                    + "own mesh for this drag, so the edit still follows the cursor.");
            }
            return fallback;
        }
    }
}
