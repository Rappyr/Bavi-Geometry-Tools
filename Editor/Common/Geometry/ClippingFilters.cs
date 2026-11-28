namespace BaviGeometry.Common
{
    /// <summary>
    /// WHAT A CLIPPING CHECK LEAVES OUT (2026-11-18, the owner's problems with the old count in Weight Transfer's viewer; each
    /// filter is its own toggle there, all off by default). <see cref="ClippingCheck.Run(ClippingBody, ClippingMesh, float,
    /// ref UnityEngine.Vector3[], ClippingFilters)"/> still finds every vertex inside the body; a filter only decides whether
    /// one counts, and <see cref="ClippingResult.LeftOut"/> says why one does not.
    ///
    /// | Filter | A vertex inside the body is left out when | Why |
    /// |---|---|---|
    /// | <see cref="StillSigned"/> (Leave Out Clipping of the Matching Pose) | It is less than <see cref="StillTolerance"/> deeper than it was in the matching pose | Straps and accessories that already touch or cross the body as the outfit was made are not the weights' doing; only what the pose pushes further in is |
    /// | <see cref="BackFacesOnly"/> (Count Only Clipping Through Back Faces) | Along the mesh's front (its faces' normal there) the body's surface is farther than behind it: the body it is in lies in front of the face, and the surface just behind it is the mesh's own skin, so the body came in through the front, from outside | A leg raised into the belly, the thigh pressed on a calf's tights: the body presses on the outside of the clothing, which cannot be seen. Skin coming out through clothing comes from behind its back faces, and the way out of it is in front |
    ///
    /// Measured against cameras on mock knees and a thigh swung into a torso (`Tests/Editor/Research/ClippingFilterProbe`,
    /// 2026-11-18): it keeps 97% of the marks a camera can see and leaves out every mark of the thigh in the torso. A first
    /// build compared the normal of the body at its closest point instead; it kept 7% of those and was dropped.
    ///
    /// A vertex whose faces point both ways (a doubled shell welded into one vertex, a fold) has no front to judge by and is
    /// never left out by <see cref="BackFacesOnly"/>. A thick mesh's inner layer, or faces wound the wrong way, can still
    /// be counted or left out wrongly: the filter trusts the mesh's winding. It is not a test of what can be seen: tights
    /// inside their own skin deep in a knee's crease came through their back faces there, and stay counted.
    /// </summary>
    public sealed class ClippingFilters
    {
        /// <summary>
        /// How much deeper than in the matching pose a vertex must go to count when <see cref="StillSigned"/> is set (metres):
        /// 1 mm, so a strap that touches the body and moves a little with it is left out, and clothing clear of the body
        /// counts as soon as it is inside (its gap is more than 1 mm).
        /// </summary>
        public const float StillTolerance = 1e-3f;

        /// <summary>
        /// Below this share of agreement between a vertex's faces (the length of their angle-weighted normals' sum over the
        /// sum of their weights), the vertex has no single front and <see cref="BackFacesOnly"/> does not judge it.
        /// </summary>
        public const float OneSidedAtLeast = 0.5f;

        /// <summary>Each welded vertex's signed distance to the body in the matching pose (below zero: inside); null: not used.</summary>
        public float[] StillSigned;

        /// <summary>Count only where the body came through the mesh's back faces.</summary>
        public bool BackFacesOnly;

        /// <summary>Keep every vertex's signed distance in <see cref="ClippingResult.Signed"/> (the matching pose's check, for <see cref="StillSigned"/> later).</summary>
        public bool KeepSigned;

        /// <summary>
        /// Not a filter: the vertices that moved as one piece with the body round them since the matching pose (Weight Transfer's
        /// Check Only Where the Pose Bends). Each takes <see cref="Still"/>'s signed distance and its side, unmeasured: the same
        /// answer a measure would give, faster. Null: every vertex is measured.
        /// </summary>
        public bool[] Unbent;

        /// <summary>The matching pose's check of the same mesh, with its signed distances and the same <see cref="BackFacesOnly"/>, for <see cref="Unbent"/>.</summary>
        public ClippingResult Still;

        /// <summary>
        /// Count Only Clipping That Can Be Seen (2026-11-18, the owner's yes to the knee's crease, STATE C-2): the body and every
        /// mesh shown at this moment (<see cref="ClippingCheck.Occluders"/>), made only when a vertex is to be looked at (a tree of
        /// every mesh was a tenth of a Check's time); null: not used. A vertex inside the body counts only
        /// where the skin over it (its closest body point, out along the way out) can be seen: of the <see cref="SeenDirections"/>
        /// directions within about 78° of the skin's normal, at least <see cref="SeenAtLeast"/> meet nothing. Tights pressed into
        /// the skin deep in a knee's crease, or under another mesh, are left out.
        /// </summary>
        public System.Lazy<BVHTree> Occluders;

        /// <summary>The directions round the whole sphere the skin is looked at from (those within about 78° of its normal are used).</summary>
        public const int SeenDirections = 64;

        /// <summary>How many of them must meet nothing (the probes' truth: seen by 2 or more cameras).</summary>
        public const int SeenAtLeast = 2;

        /// <summary>Whether any filter is on.</summary>
        public bool Any => StillSigned != null || BackFacesOnly || Occluders != null;
    }
}
