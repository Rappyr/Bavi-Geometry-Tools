using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// The SOURCE FRAME: the one skin frame a stroke pulls the world drag back through, taken from
    /// the vertex the stroke is driven by — the one under the cursor — and taken ONCE, at
    /// mouse-down. Docs/20-editing-a-posed-mesh.md, Option B step 2.
    ///
    /// WHY. Linear blend skinning is affine per vertex:
    /// <c>x_v = A_v p_v + c_v</c> with <c>A_v = SUM_i w_i (bones[i].localToWorldMatrix * bindposes[i])</c>,
    /// so for any delta <c>d</c>, of any size, <c>x_v(p_v + d) - x_v(p_v) = A_v d</c> exactly. To
    /// put a vertex where the cursor went the editor must write <c>d = A_v^-1 D</c>. Writing
    /// <c>E^-1 D</c> instead — <c>E</c> the EDIT FRAME, the root bone's skin frame — is right only
    /// while <c>A_v = E</c>, which is to say only at the bind pose. On a rig posed legitimately and
    /// symmetrically, with both thighs rotated 25 degrees as proper mirrors, the old arithmetic
    /// sends the drag 0.0433 m off on a 0.1 m pull, on BOTH sides at once. It still looks
    /// symmetric, which is why it was never reported.
    ///
    /// WHICH FRAME, AND WHY IT IS NOT THE VERTEX'S OWN EVERY TIME. One frame per stroke, not one
    /// per vertex. The brushes fold the direct and mirrored footprints into one per-component
    /// composite weight applied to ONE delta, which IS the shape mirror while that one delta
    /// serves every vertex. Per-vertex frames break the fold (Docs/20, Option C, not authorised),
    /// and half a crazy-space correction is worse than none on a mirrored edit.
    ///
    /// SINCE 2.0.85 GRAB AND ELASTIC GRAB DO NOT USE IT. With one mesh they write through each
    /// vertex's own frame, as several meshes did, with the mirror rule (each mirrored part through
    /// its driver's frame, so the saved shape stays the bind-space mirror): one frame for the brush
    /// turned rim vertices skinned to another bone away from the drag near a joint (SculptTools/GrabStroke.cs).
    /// Where one frame draws every vertex (P off, or <see cref="SessionIsAtBindPose"/>) they still
    /// take the edit frame itself. <see cref="ResolveStrokeWorldToEdit"/> stays for its tests.
    ///
    /// WHICH FRAME, AND WHY SKINNED DISPLAY DECIDES IT. The drag frame must be the frame the user
    /// is looking at. With Skinned Display on the wireframe and the vertex dots sit at
    /// <c>A_v p_v</c>, so the drag belongs in <c>A_v</c>. With it off they are drawn at
    /// <c>E p_v</c>, so the drag belongs in <c>E</c> — and it already is, because
    /// <see cref="MeshEditorSession.ComputeVertexEditToWorld"/> returns the edit frame when the
    /// posed display is not live. Pressing P therefore gives a session in which every conversion
    /// in the editor is exact and the overlay agrees with it, at the cost of not showing the pose.
    /// </summary>
    public static class SourceFrame
    {
        /// <summary>
        /// How far a bone may sit from its bind placement and still count as "at bind", as a
        /// fraction of the edit frame's own size rather than a length, so it means the same on an
        /// avatar measured in metres and one measured in centimetres.
        ///
        /// Why 1e-5: the comparison exists to decide whether the answer would differ from today's,
        /// not to judge a rig. A float 4x4 product loses about 1e-7 of relative precision per
        /// multiply, so anything under a few times that is noise; 1e-5 is two orders above the
        /// noise and still far below anything visible — on the linear part it is 6e-4 degrees of
        /// rotation, a thousandth of the 0.57 degrees
        /// <see cref="MirrorFidelity.NegligibleError"/> already calls invisible, and on the
        /// translation it is a hundredth of a millimetre on a one-metre avatar.
        /// </summary>
        public const float BindPoseTolerance = 1e-5f;

        /// <summary>
        /// True when every bone of this renderer carries the mesh to the same place the edit frame
        /// does, so <c>A_v = E</c> for every vertex whatever its weights and the source-frame
        /// correction has nothing to correct.
        ///
        /// Bones are read live, and paired with bindposes only up to the shorter of the two, so
        /// this answers the question about exactly the matrices
        /// <see cref="Rendering.SkinnedDisplayProvider"/> builds. A bone the renderer has lost is
        /// skipped for the same reason: the provider gives it the edit frame, so it agrees by
        /// construction.
        /// </summary>
        public static bool RigIsAtEditFrame(SkinnedMeshRenderer renderer, Mesh mesh, Matrix4x4 editFrame)
        {
            if (renderer == null || mesh == null) return true;

            Transform[] bones = renderer.bones;
            Matrix4x4[] bindposes = mesh.bindposes;
            if (bones == null || bindposes == null) return true;

            int paired = Mathf.Min(bones.Length, bindposes.Length);
            if (paired == 0) return true;                 // nothing to skin with, nothing to bend

            float linearScale = MaxColumnMagnitude(editFrame);
            if (!(linearScale > 0f) || float.IsInfinity(linearScale)) return false;
            float linearTolerance = BindPoseTolerance * linearScale;
            float positionTolerance = BindPoseTolerance
                * Mathf.Max(linearScale, ((Vector3)editFrame.GetColumn(3)).magnitude);

            for (int i = 0; i < paired; i++)
            {
                if (bones[i] == null) continue;
                Matrix4x4 frame = bones[i].localToWorldMatrix * bindposes[i];
                if (!Matches(frame, editFrame, linearTolerance, positionTolerance)) return false;
            }
            return true;
        }

        /// <summary>
        /// True when every skinned mesh in the session is at its bind pose. Walked once per
        /// stroke, never per mouse-move and never per vertex: it is O(bones), which on a
        /// 200-bone avatar is 200 matrix products against a brush footprint pass that already
        /// costs O(vertices).
        ///
        /// A mesh with no skinning has no pose to be off, so it is skipped rather than counted
        /// as a failure — its vertices are carried by its own transform, which IS its edit frame.
        ///
        /// FINDING 9: the edit frame each rig is measured against is re-derived here, live, and is
        /// not read from <c>owner.LocalData.LocalToWorld</c>. That field is refreshed once per
        /// frame by <see cref="MeshEditSet.UpdateDisplay"/>, which the Scene view handler calls
        /// only when the session holds MORE THAN ONE mesh; in a single-mesh session nothing
        /// refreshes it after Gather. So the bones were read live and the frame was read from
        /// entry, and moving the avatar in the Hierarchy made every bone appear to leave bind at
        /// once — on a rig that had not been posed at all, because a rigid move of the whole avatar
        /// is the one change that provably cannot bend a drag (Docs/20, Part 1). The bind-pose fast
        /// path switched off silently and took the bit-for-bit guarantee with it, and the stroke
        /// then resolved a blended skin frame it did not need — the one place a healthy avatar can
        /// be told its skin frame cannot be inverted. This is page 19's finding 32, the differing
        /// refresh schedules, reaching into new code; fixing it where the value is READ is what
        /// makes this answer right whether or not that finding is ever closed at its source.
        ///
        /// The cost is two array fetches per skinned owner, once per stroke. Not per mouse-move and
        /// not per vertex, so it does not belong in the allocation budget finding 12 is about.
        /// </summary>
        public static bool SessionIsAtBindPose(MeshEditorSession session)
        {
            MeshEditSet set = session != null ? session.EditSet : null;
            if (set == null || set.Owners == null) return true;

            for (int i = 0; i < set.Owners.Count; i++)
            {
                MeshEditOwner owner = set.Owners[i];
                if (owner == null || !(owner.Renderer is SkinnedMeshRenderer smr)) continue;
                Mesh mesh = owner.WorkingMesh != null ? owner.WorkingMesh : owner.SourceMesh;
                Matrix4x4 editFrame = MeshEditorSession.ComputeMeshToWorldMatrix(smr, mesh);
                if (!RigIsAtEditFrame(smr, mesh, editFrame)) return false;
            }
            return true;
        }

        /// <summary>
        /// The world-to-bind-space matrix one stroke of a single-mesh session should use: the
        /// inverse of the skin frame of <paramref name="weldedIndex"/>, the vertex under the
        /// cursor.
        ///
        /// Three ways out give today's edit frame back, and each is a decision rather than a
        /// shortcut:
        ///   - the posed display is not live, so the overlay the user is dragging is drawn in the
        ///     edit frame and the drag belongs there too;
        ///   - every bone is at bind, so the skin frame IS the edit frame and returning it
        ///     directly keeps the result bit-identical to the code this replaced, rather than
        ///     within float noise of it;
        ///   - the skin frame cannot be inverted — a bone scaled to zero, a vertex with no weight
        ///     — which <see cref="SkinFrameGuard"/> reports once per stroke.
        /// </summary>
        /// <param name="reported">Per-stroke flag owned by the caller; see <see cref="SkinFrameGuard"/>.</param>
        /// <param name="what">The tool saying it, for the Console line.</param>
        public static Matrix4x4 ResolveStrokeWorldToEdit(MeshEditorSession session, int weldedIndex,
                                                         ref bool reported, string what)
        {
            EditableMeshData data = session != null ? session.EditData : null;
            if (data == null) return Matrix4x4.identity;
            if (weldedIndex < 0 || !session.SkinnedDisplayActive) return data.WorldToLocal;
            if (SessionIsAtBindPose(session)) return data.WorldToLocal;

            int[][] weldedToOriginal = data.Weld != null ? data.Weld.WeldedToOriginal : null;
            if (weldedToOriginal == null || weldedIndex >= weldedToOriginal.Length) return data.WorldToLocal;
            int[] copies = weldedToOriginal[weldedIndex];
            if (copies == null || copies.Length == 0) return data.WorldToLocal;

            // The one fallback rule (MeshEditorSession.UsableEditToWorldOfSplit); with one mesh
            // the vertex's own mesh frame is the edit frame.
            Matrix4x4 frame = session.UsableEditToWorldOfSplit(copies[0], ref reported, what);
            return frame.inverse;
        }

        static float MaxColumnMagnitude(Matrix4x4 m)
            => Mathf.Max(((Vector3)m.GetColumn(0)).magnitude,
                 Mathf.Max(((Vector3)m.GetColumn(1)).magnitude,
                           ((Vector3)m.GetColumn(2)).magnitude));

        /// <summary>
        /// The linear part decides whether a drag is turned; the translation decides where a
        /// rotate or a scale puts a point, because those convert a world POINT rather than a
        /// delta. Both have to agree, so both are compared, each against its own scale.
        /// </summary>
        static bool Matches(Matrix4x4 a, Matrix4x4 b, float linearTolerance, float positionTolerance)
        {
            for (int row = 0; row < 3; row++)
            {
                for (int col = 0; col < 3; col++)
                    if (!(Mathf.Abs(a[row, col] - b[row, col]) <= linearTolerance)) return false;
                if (!(Mathf.Abs(a[row, 3] - b[row, 3]) <= positionTolerance)) return false;
            }
            return true;
        }
    }
}
