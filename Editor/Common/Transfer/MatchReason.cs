namespace BaviGeometry.Common
{
    /// <summary>
    /// Why a target vertex is or is not an anchor in Weight Transfer's Surface Projection (2.1.0, eighteenth round; the
    /// owner: name each reason after the setting that decided it). Kept per vertex in <see cref="VisualizationData.MatchReasons"/>
    /// for the viewer's Anchors view; it only records.
    /// </summary>
    public enum MatchReason : byte
    {
        /// <summary>Within the anchor distance and passed every check: it copies the source's weights at its closest point.</summary>
        Anchor = 0,
        /// <summary>Farther than the anchor distance: filled in.</summary>
        AnchorDistance = 1,
        /// <summary>Visibility filtering: its closest source point is behind other source geometry; filled in.</summary>
        VisibilityFiltering = 2,
        /// <summary>The mask leaves it out.</summary>
        Mask = 3,
        /// <summary>Matching ▸ Surface Projection ▸ Normal check: the surfaces face too far apart; filled in.</summary>
        NormalCheck = 4,
        /// <summary>Matching ▸ Surface Projection ▸ Tear check: its closest points tear apart from its neighbours'; filled in.</summary>
        TearCheck = 5,
        /// <summary>A loose part with no anchor at all: its weights come from the nearest anchors of every target mesh.</summary>
        NoAnchorOnPart = 6,
    }
}
