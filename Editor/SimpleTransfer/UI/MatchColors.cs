using UnityEngine;

namespace BaviGeometry.SimpleTransfer.UI
{
    /// <summary>
    /// The viewer's colours. Colour means state here, and since 2.1.0 only four states: matched, filled in, unmatched,
    /// excluded. Before, every way of matching had a colour of its own (eleven, and an orange "to check"); the owner
    /// found them confusing and of little use, so how a vertex was matched is no longer drawn.
    /// </summary>
    internal static class MatchColors
    {
        // Chosen so that every pair that can appear in one view is tellable apart: the smallest distance between any two
        // of them is CIE76 ΔE 25. MatchColorsTests measures it, because the eye does not.
        public static readonly Color32 Matched = new Color32(50, 171, 59, 255);
        public static readonly Color32 FilledIn = new Color32(214, 178, 62, 255);
        /// <summary>No source: magenta, the colour an editor uses for "missing".</summary>
        public static readonly Color32 Unmatched = new Color32(222, 61, 190, 255);
        public static readonly Color32 Excluded = new Color32(54, 54, 54, 255);
        /// <summary>A vertex pair's marker.</summary>
        public static readonly Color32 Manual = new Color32(252, 252, 252, 255);
        public static readonly Color32 SourceUnused = new Color32(114, 114, 114, 255);
        public static readonly Color32 Neutral = new Color32(150, 150, 150, 255);
        public static readonly Color32 Highlight = new Color32(255, 255, 255, 255);
        public static readonly Color32 Pending = new Color32(255, 220, 90, 255);

        /// <summary>The four states the viewer draws.</summary>
        public enum State { Matched, FilledIn, Unmatched, Excluded }

        public static State StateOf(MatchKind kind)
        {
            switch (kind)
            {
                case MatchKind.Filled:
                case MatchKind.FilledNearby: return State.FilledIn;
                case MatchKind.Unmatched: return State.Unmatched;
                case MatchKind.Excluded: return State.Excluded;
                default: return State.Matched;
            }
        }

        public static Color32 Of(State state)
        {
            switch (state)
            {
                case State.Matched: return Matched;
                case State.FilledIn: return FilledIn;
                case State.Excluded: return Excluded;
                default: return Unmatched;
            }
        }

        public static Color32 Of(MatchKind kind) => Of(StateOf(kind));

        public static string Label(State state)
        {
            switch (state)
            {
                case State.Matched: return "Matched";
                case State.FilledIn: return "Filled in";
                case State.Excluded: return "Excluded";
                default: return "Unmatched";
            }
        }

        public static string Explain(State state)
        {
            switch (state)
            {
                case State.Matched: return "Has a source vertex: it moves as its source moves.";
                case State.FilledIn: return "No source vertex: it moves with the matched vertices around it.";
                case State.Excluded: return "Excluded by you: it does not move.";
                default: return "No source and nothing to follow: it does not move.";
            }
        }

        /// <summary>
        /// The one name for each kind, used by the No UV partner rows (the steps' names) and the review. The viewer shows
        /// only the four states.
        /// </summary>
        public static string Label(MatchKind kind)
        {
            switch (kind)
            {
                case MatchKind.SameOrder: return "Vertex order";
                case MatchKind.UniqueUv: return "Unstacked UV";
                case MatchKind.Winding: return "UV winding";
                case MatchKind.Neighbours: return "Neighbor vote";
                case MatchKind.PieceVote: return "Piece pair";
                case MatchKind.Position: return "Nearest surface";
                case MatchKind.UvInside: return "Inside a UV triangle";
                case MatchKind.Filled: return "Fill along edges";
                case MatchKind.FilledNearby: return "Fill from nearby";
                case MatchKind.Manual: return "Fixed by hand";
                case MatchKind.Excluded: return "Excluded";
                default: return "Unmatched";
            }
        }

        /// <summary>What a No UV partner step does, for its row's tooltip.</summary>
        public static string Explain(MatchKind kind)
        {
            switch (kind)
            {
                case MatchKind.Position: return "Match to the closest point on the source surface, if it is within the distance.";
                case MatchKind.UvInside: return "Blend the three corners of the source UV triangle its UV falls inside. Added edge and face points land here.";
                case MatchKind.Filled: return "Move with the matched vertices it is joined to by edges.";
                case MatchKind.FilledNearby: return "Move with the matched vertices nearest it in space, when nothing matched is joined to it.";
                case MatchKind.Unmatched: return Explain(State.Unmatched);
                default: return Explain(StateOf(kind));
            }
        }

        /// <summary>
        /// A stable, distinct colour per piece number (golden-ratio hues). The magenta end of the
        /// wheel is left out, because that is what a vertex with no source is drawn in.
        /// </summary>
        public static Color32 Piece(int piece)
        {
            if (piece < 0) return SourceUnused;
            const float reserved = 0.82f;
            float hue = (piece * 0.618034f) % 1f * reserved;
            float value = 0.72f + 0.18f * ((piece * 7) % 3) / 2f;
            return Color.HSVToRGB(hue, 0.5f, value);
        }

        public static Color32 Brighten(Color32 c, float amount) => Color32.Lerp(c, Highlight, amount);
    }
}
