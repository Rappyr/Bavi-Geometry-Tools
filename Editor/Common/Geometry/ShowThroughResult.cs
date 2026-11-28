namespace BaviGeometry.Common
{
    /// <summary>
    /// What <see cref="ShowThroughCheck"/> found, per welded source vertex: which mesh covered it in the matching pose, how
    /// much of the view around it was open then and is open now, and per mesh the source vertices it covered that now show
    /// (in the source's vertex numbers, as a <see cref="ClippingResult"/>, so the viewer counts and frames them as clipping).
    /// </summary>
    public sealed class ShowThroughResult
    {
        /// <summary>The mesh (its number in the check's list) that covered the vertex in the matching pose, or −1: seen, or hidden by the source alone.</summary>
        public int[] Cover;
        /// <summary>The share of the directions around the vertex it was seen from in the matching pose (0 to 1).</summary>
        public float[] SeenBefore;
        /// <summary>How far under the source's surface its rays start (metres): 0.05 mm plus how far it already stood out through a mesh in the matching pose.</summary>
        public float[] GiveAt;
        /// <summary>The share of the directions it is seen from in the pose on show (null until a pose is checked; 0 where the vertex was not covered).</summary>
        public float[] SeenNow;
        /// <summary>Seen more now, with the mesh that covered it now under the skin there: through the fabric (null until a pose is checked).</summary>
        public bool[] Through;
        /// <summary>Per mesh: the source vertices it covered that show now (Depth: how much more of the view is open, 0 to 1).</summary>
        public ClippingResult[] PerMesh;
        /// <summary>How long the check took, in milliseconds.</summary>
        public double Milliseconds;
    }
}
