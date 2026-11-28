namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// HOW FAR BEHIND THE EDITED MESHES' SURFACE A POINT MAY LIE AND STILL COUNT AS SEEN: one
    /// rule for picking (a click, a box, a circle: <see cref="VertexSelection"/>,
    /// MeshEditorSession.Seen) and for the overlay's session depth test (the wire, the dots and
    /// the selected faces, MeshEditorOverlay.shader), so what is drawn is what can be picked
    /// (the owner's decision of 2026-10-09).
    ///
    /// 0.1 mm, or 0.02% of the distance from the camera, whichever is larger. Until 2.0.61 it was
    /// 1 mm (or 0.2%), which let the inside of a thin shell, under a millimetre behind its outside
    /// (a shoe's rubber, a strap), show its wire and dots through and be box-selected (the owner's
    /// report: "wireframes overlapping on top of each other"); in 2.0.61 and 2.0.62, 0.05%, which
    /// at half a metre is 0.25 mm (the owner: still too much shows through from there). The overlay
    /// adds about half a pixel of the surface's slope for an edge or a dot (it lies that far from
    /// where the surface is sampled); a ray cast at a vertex needs no such term. Faces use only
    /// rounding (OverlayRenderer.DepthRule).
    /// </summary>
    internal static class OcclusionTolerance
    {
        internal const float Absolute = 0.0001f;
        internal const float Relative = 0.0002f;

        /// <summary>The tolerance at <paramref name="distance"/> metres from the camera.</summary>
        internal static float At(float distance) => System.Math.Max(Absolute, Relative * distance);
    }
}
