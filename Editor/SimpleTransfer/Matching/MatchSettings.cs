namespace BaviGeometry.SimpleTransfer
{
    /// <summary>The user's matching choices. Plain values so the run log can list them.</summary>
    public sealed class MatchSettings
    {
        public MatchMethod Method = MatchMethod.Auto;

        /// <summary>UV distance within which source vertices count as candidates.</summary>
        public float UvRadius = 0.001f;

        /// <summary>In UV matching, give vertices without a UV partner the closest source surface point.</summary>
        public bool PositionFallback;

        /// <summary>
        /// Largest distance for a position match, as a share of the source size (0.02 = 2 %).
        /// Further vertices stay unmatched.
        /// </summary>
        public float MaxPositionDistance = 0.02f;

        /// <summary>
        /// Give target vertices that are still without a source the weighted average of their
        /// matched mesh neighbours, instead of leaving them still. Excluded vertices are never filled.
        /// </summary>
        public bool FillFromNeighbours = true;

        /// <summary>
        /// Last step: vertices that even the neighbour fill could not reach (a piece joined to
        /// nothing matched) take a blend of the matched vertices nearest them in space. Off by
        /// default, because a loose part then moves with whatever happens to lie beside it.
        /// </summary>
        public bool FillFromNearby;

        /// <summary>
        /// How far <see cref="FillFromNearby"/> may take a value from, as a share of the target
        /// size (0.1 = 10 %). Vertices with nothing matched within it stay still.
        /// </summary>
        public float NearbyReach = 0.1f;

        public MatchSettings Clone() => (MatchSettings)MemberwiseClone();
    }
}
