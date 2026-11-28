using BaviGeometry.MeshEditor.Core;

namespace BaviGeometry.MeshEditor.SculptTools
{
    /// <summary>
    /// ONE MESH'S SHARE OF A WEIGHT STROKE'S TICK (<see cref="WeightBrushReach.PartsOf"/>): the
    /// direct part, and the part carried across each live mirror plane, each cut to this mesh and
    /// numbered in its own welded indices (a slice, Core/FootprintSlices.cs). A brush walks them
    /// inside the mesh's own view, where only that mesh's indices exist.
    ///
    /// | Member | Holds | Null when |
    /// |---|---|---|
    /// | <see cref="Direct"/> | The vertices inside the ring, with their falloff weights | No reach is measured (the reach is not live) |
    /// | <see cref="Carried"/>(axis) | The vertices that take a direct weight across that plane, each with its driver as Source | That axis is not live this stroke, or no reach is measured |
    ///
    /// Side Lock X has already dropped the far side from every part. The parts are the reach's
    /// own buffers, refilled on every tick: read them during the tick, never keep them.
    ///
    /// A struct of four references, so handing one out on every tick allocates nothing. The
    /// default value (every part null) is "nothing measured": <see cref="IsEmpty"/> is true and a
    /// brush paints nothing, which is how a brush fails closed.
    /// </summary>
    internal readonly struct WeightParts
    {
        /// <summary>The vertices inside the ring, in this mesh's welded indices; Source -1. Null when nothing is measured.</summary>
        internal readonly Footprint Direct;

        readonly Footprint _x, _y, _z;

        /// <summary>
        /// Parts as given. The reach builds these from its slices; a test hands in footprints of
        /// its own (the old brush's balls, to prove the new walk paints what the old one did).
        /// </summary>
        internal WeightParts(Footprint direct, Footprint carriedX, Footprint carriedY, Footprint carriedZ)
        {
            Direct = direct;
            _x = carriedX;
            _y = carriedY;
            _z = carriedZ;
        }

        /// <summary>The part carried across <paramref name="axis"/> (0 X, 1 Y, 2 Z), or null when that axis is not live.</summary>
        internal Footprint Carried(int axis) => axis == 0 ? _x : axis == 1 ? _y : axis == 2 ? _z : null;

        /// <summary>
        /// True when no part has an entry: the tick reaches no vertex of this mesh. A mesh whose
        /// parts stay empty for a whole stroke was not reached, so its stroke end must not mark
        /// it unsaved or rebuild its skin.
        /// </summary>
        internal bool IsEmpty => !Has(Direct) && !Has(_x) && !Has(_y) && !Has(_z);

        static bool Has(Footprint part) => part != null && part.Count > 0;
    }
}
