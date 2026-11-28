using System;
using BaviGeometry.Common;

namespace BaviGeometry.Shapes
{
    /// <summary>
    /// THE SHAPE MODEL THROUGH A TOPOLOGY OPERATION (Docs/24, "What is carried", rows 1 and 2). A
    /// Delete, Split, Separate or Join builds new meshes and starts a new session on them; the
    /// session's unsaved shape work crosses over through these pure functions, keyed by the
    /// operation's maps: for each new split vertex the vertex it comes from, and for each new
    /// welded vertex the welded vertex it comes from.
    ///
    /// | What | How | Why |
    /// |---|---|---|
    /// | Channel ids, names, order, <c>FrameVersion</c>, <c>Dirty</c>, the basis version, the id counter, the cursor | Kept as they are | The change log compares ids and counters, not values (<see cref="ShapeChangeLog"/>), so the review reads exactly as it did |
    /// | Basis positions and normals; materialized frames | Gathered by the split map | Bit for bit: every value is the source value at the map |
    /// | Working deltas (the basis's and each channel's) | Gathered by the welded map | The same |
    /// | Lazy channels | Stay lazy: the source mesh, the shape index and a composed map; nothing is read now | Copying 100 frames into a mesh costs 0.3 to 2.4 s at 80k (Unity's frame add slows with every frame); reading them through the map costs 47 to 64 ms, and only when something asks |
    ///
    /// A null map is the identity: the result is a copy that shares nothing writable with the input.
    /// </summary>
    public static class ShapeGather
    {
        /// <summary>The document over the new topology. <paramref name="weld"/> is the new mesh's weld.</summary>
        public static ShapeDocument Document(ShapeDocument source, int[] splitMap, int[] weldedMap, WeldMap weld)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (weld == null) throw new ArgumentNullException(nameof(weld));
            CheckMap(splitMap, source.SplitCount, "split");
            CheckMap(weldedMap, source.WeldedCount, "welded");
            int splitCount = splitMap?.Length ?? source.SplitCount;
            int weldedCount = weldedMap?.Length ?? source.WeldedCount;
            if (weld.OriginalToWelded.Length != splitCount || weld.WeldedCount != weldedCount)
                throw new ArgumentException($"The weld covers {weld.OriginalToWelded.Length} split and {weld.WeldedCount} welded vertices; " +
                    $"the maps give {splitCount} and {weldedCount}.", nameof(weld));
            return source.Gathered(splitMap, weldedMap, weld);
        }

        /// <summary>The baseline over the new topology.</summary>
        public static ShapeSnapshot Snapshot(ShapeSnapshot source, int[] splitMap)
        {
            if (source == null) return null;
            CheckMap(splitMap, source.BasisPositionsSplit.Length, "split");
            return source.Gathered(splitMap);
        }

        /// <summary>The values at the map (a copy when the map is null); null stays null.</summary>
        internal static T[] Values<T>(T[] source, int[] map)
        {
            if (source == null) return null;
            if (map == null) return (T[])source.Clone();
            var result = new T[map.Length];
            for (int i = 0; i < map.Length; i++) result[i] = source[map[i]];
            return result;
        }

        /// <summary>The map of the two in turn: <paramref name="next"/> then <paramref name="first"/>. Null is the identity.</summary>
        internal static int[] Compose(int[] first, int[] next)
        {
            if (next == null) return first;
            if (first == null) return next;
            var composed = new int[next.Length];
            for (int i = 0; i < next.Length; i++) composed[i] = first[next[i]];
            return composed;
        }

        static void CheckMap(int[] map, int sourceCount, string what)
        {
            if (map == null) return;
            for (int i = 0; i < map.Length; i++)
                if ((uint)map[i] >= (uint)sourceCount)
                    throw new ArgumentException($"The {what} map sends vertex {i} to {map[i]}; the source has {sourceCount}.");
        }
    }
}
