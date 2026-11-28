namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// Reason a mesh save is happening. Every reason writes a new version through the safe writer
    /// (<see cref="BaviGeometry.Common.SafeMeshWriter"/>); the reason only names the Undo step of a
    /// renderer repoint.
    /// </summary>
    public enum MeshSaveReason
    {
        /// <summary>
        /// Editor auto-save triggered by the session exit / save flow. Writes a
        /// new version of the currently-edited mesh, marks the saved mesh on the session.
        /// </summary>
        EditorAutoSave,

        /// <summary>
        /// BlendShape Mixer bake — produces a new version containing a combined
        /// blendshape.
        /// </summary>
        MixerBake,

        /// <summary>
        /// Mirror blendshape bake — writes a new version with a mirrored shape.
        /// </summary>
        MirrorBake,

        /// <summary>
        /// Merge L+R bake — writes a new version with merged L/R shapes.
        /// </summary>
        MergeBake,

        /// <summary>
        /// Apply-to-Basis bake — rewrites the basis with the selected shape
        /// applied. Produces a new version.
        /// </summary>
        ApplyToBasisBake,

        /// <summary>
        /// Split L+R bake — writes a new version with the shape split into
        /// L and R halves.
        /// </summary>
        SplitBake,

        // ManualSaveAs (an explicit path, written over whatever was there) was removed in 2.0.30
        // with the overwrite path: a version is never written over another file (Docs/24, rule 7).
    }
}
