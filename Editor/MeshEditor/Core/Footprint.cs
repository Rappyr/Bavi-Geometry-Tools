using System;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// A FOOTPRINT: which vertices a stroke or a proportional field reaches, how far each is from
    /// what reached it, and how strongly — measured in the picture (Docs/21-two-spaces.md). It is
    /// geometry only: no tool mask, no eligibility. A tool applies those where its write lands,
    /// so a direct weight and a carried mirror weight are masked by the same expression and a
    /// centre vertex's two parts still cancel exactly.
    ///
    /// Parallel arrays, reused stroke after stroke: a footprint is filled on every press and on
    /// every tick of the tick brushes, and reallocating it there would allocate per mouse-move.
    ///
    /// Entries keep the order they were added in, and that order is not always ascending index:
    ///
    /// | Filled by | Order |
    /// |---|---|
    /// | FootprintMeasure.Ball and FootprintMeasure.FromSources | Ascending welded index |
    /// | FootprintMeasure.Walk | Pop order: nearest first |
    /// | FootprintMeasure.WalkAcrossFaces | Nearest first, ties by ascending index |
    /// | PointGrid.Ball (the tick brushes) | Cell by cell, each cell in ascending index: the order the old per-tool dictionary grids were read in |
    /// | MirrorCarry.Carry | The direct part's order; each direct entry's receivers ascending |
    ///
    /// Whatever filters, weighs or cuts a footprint keeps that order (Weigh,
    /// SculptAxisLock.KeepOnBrushSide, FootprintSlices.Split), because a tool that sums in entry
    /// order (weight Average) would otherwise sum in a different order and change the last bits.
    /// </summary>
    internal sealed class Footprint
    {
        /// <summary>How many entries are valid; the arrays may be longer.</summary>
        internal int Count;

        /// <summary>Welded vertex index of each entry (aggregate indices in a multi-mesh session).</summary>
        internal int[] Welded = new int[256];

        /// <summary>World-space distance to what reached it: the brush centre, or the nearest source.</summary>
        internal float[] DistanceWorld = new float[256];

        /// <summary>The falloff weight, 0..1, once <see cref="Weigh"/> has run (or as carried).</summary>
        internal float[] Weight = new float[256];

        /// <summary>
        /// What reached the entry: -1 for a brush centre, the nearest source vertex for
        /// <see cref="FootprintMeasure.FromSources"/> and a walk, and the vertex whose direct
        /// weight it carries for <see cref="MirrorCarry"/> (the vertex that drives it).
        /// </summary>
        internal int[] Source = new int[256];

        internal void Clear() => Count = 0;

        /// <summary>
        /// Back to a new footprint's size, for a holder that outlives the session (page 22,
        /// "Lifecycle"): Clear keeps the arrays as long as the largest reach so far.
        /// </summary>
        internal void Drop()
        {
            Count = 0;
            Welded = new int[256];
            DistanceWorld = new float[256];
            Weight = new float[256];
            Source = new int[256];
        }

        internal void Add(int welded, float distanceWorld, int source)
        {
            if (Count == Welded.Length) Grow(Count * 2);
            Welded[Count] = welded;
            DistanceWorld[Count] = distanceWorld;
            Weight[Count] = 0f;
            Source[Count] = source;
            Count++;
        }

        /// <summary>Add an entry whose weight is already known (a carried mirror weight).</summary>
        internal void Add(int welded, float distanceWorld, float weight, int source)
        {
            Add(welded, distanceWorld, source);
            Weight[Count - 1] = weight;
        }

        /// <summary>
        /// The falloff of every entry at <paramref name="radius"/> (world metres), then drop the
        /// entries past the radius or at or below <see cref="FootprintMeasure.MinFalloff"/>,
        /// keeping the order. The radius cut is not implied by the falloff: Constant is 1 at
        /// every distance, and a footprint re-weighed at a smaller radius than it was measured at
        /// must still end at that radius.
        /// </summary>
        internal void Weigh(float radius, FalloffType type, float easeFrom = 1f, bool soft = false)
        {
            float inv = radius > 0f ? 1f / radius : 0f;
            int kept = 0;
            for (int i = 0; i < Count; i++)
            {
                if (!WeightAt(DistanceWorld[i], radius, inv, type, easeFrom, soft, out float f)) continue;
                Welded[kept] = Welded[i];
                DistanceWorld[kept] = DistanceWorld[i];
                Weight[kept] = f;
                Source[kept] = Source[i];
                kept++;
            }
            Count = kept;
        }

        /// <summary>
        /// Connected Only (2.0.89): drop the entries whose vertex is not on piece <paramref name="keep"/>
        /// (<paramref name="piece"/>: EditableMeshData.WeldedPiece), keeping the order.
        /// </summary>
        internal void KeepPiece(int[] piece, int keep)
        {
            int kept = 0;
            for (int i = 0; i < Count; i++)
            {
                if (piece[Welded[i]] != keep) continue;
                Welded[kept] = Welded[i];
                DistanceWorld[kept] = DistanceWorld[i];
                Weight[kept] = Weight[i];
                Source[kept] = Source[i];
                kept++;
            }
            Count = kept;
        }

        /// <summary>
        /// Into ascending welded index, for a footprint gathered piece by piece (Connected Only with
        /// a selection on several pieces), so it reads in the order one pass over the vertices gives.
        /// Each vertex must be listed once.
        /// </summary>
        internal void SortByWelded()
        {
            var order = new int[Count];
            var keys = new int[Count];
            for (int i = 0; i < Count; i++) { order[i] = i; keys[i] = Welded[i]; }
            Array.Sort(keys, order);
            var distance = new float[Count];
            var weight = new float[Count];
            var source = new int[Count];
            for (int i = 0; i < Count; i++)
            {
                distance[i] = DistanceWorld[order[i]];
                weight[i] = Weight[order[i]];
                source[i] = Source[order[i]];
            }
            Array.Copy(keys, Welded, Count);
            Array.Copy(distance, DistanceWorld, Count);
            Array.Copy(weight, Weight, Count);
            Array.Copy(source, Source, Count);
        }

        /// <summary>
        /// Append <paramref name="measured"/>'s entries weighed at <paramref name="radius"/>, by
        /// the same rule as <see cref="Weigh"/>, leaving <paramref name="measured"/> as it is.
        /// Proportional editing keeps its measured distances and re-weighs them when only the
        /// radius or the falloff changes.
        /// </summary>
        internal void AppendWeighed(Footprint measured, float radius, FalloffType type, bool soft = false)
        {
            float inv = radius > 0f ? 1f / radius : 0f;
            for (int i = 0; i < measured.Count; i++)
            {
                if (!WeightAt(measured.DistanceWorld[i], radius, inv, type, 1f, soft, out float f)) continue;
                Add(measured.Welded[i], measured.DistanceWorld[i], f, measured.Source[i]);
            }
        }

        /// <summary>
        /// The one weighing rule: past the radius, or at or below <see cref="FootprintMeasure.MinFalloff"/>,
        /// is no reach. The mirror images are weighed by it too (ImagePlacement), so an image and a
        /// vertex at the same distance get the same weight to the bit.
        /// </summary>
        internal static bool WeightAt(float distance, float radius, float inv, FalloffType type, out float weight)
            => WeightAt(distance, radius, inv, type, 1f, out weight);

        /// <summary>
        /// The same, with the curve eased to zero from <paramref name="easeFrom"/> of the radius
        /// (<see cref="Falloff.Evaluate(float, FalloffType, float)"/>; Elastic Grab). 1 is the curve itself.
        /// </summary>
        internal static bool WeightAt(float distance, float radius, float inv, FalloffType type, float easeFrom, out float weight)
            => WeightAt(distance, radius, inv, type, easeFrom, false, out weight);

        /// <summary>
        /// The same, with the curve's ends made soft when <paramref name="soft"/> is set (Soft Ends,
        /// the geometry tools' setting, 2.0.89; <see cref="Falloff.Soft"/>).
        /// </summary>
        internal static bool WeightAt(float distance, float radius, float inv, FalloffType type, float easeFrom, bool soft, out float weight)
        {
            weight = 0f;
            if (distance > radius) return false;
            weight = Falloff.Evaluate(distance * inv, type, easeFrom, soft);
            return weight > FootprintMeasure.MinFalloff;
        }

        void Grow(int capacity)
        {
            Array.Resize(ref Welded, capacity);
            Array.Resize(ref DistanceWorld, capacity);
            Array.Resize(ref Weight, capacity);
            Array.Resize(ref Source, capacity);
        }
    }
}
