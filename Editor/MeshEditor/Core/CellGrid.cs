using System;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// A spatial index over vertices, laid out in four flat arrays and built without allocating
    /// anything per cell.
    ///
    /// WHAT IT REPLACES, AND WHY. Both symmetry builds used to hold their grid as a
    /// <c>Dictionary&lt;long, List&lt;int&gt;&gt;</c>. The cell size is half the average edge
    /// length, so on any real mesh nearly every occupied cell holds exactly one vertex: on the
    /// owner's 69,482-vertex Trousers that is about seventy thousand <c>List&lt;int&gt;</c>
    /// objects, each with its own backing array, allocated and collected on every build. The
    /// lookups were worse than the allocations — the candidate search probes 27 cells per vertex,
    /// which is 1.9 million dictionary lookups a build, each one an interface call into a boxed
    /// <c>IEqualityComparer&lt;long&gt;</c>.
    ///
    /// Measured on a 69,695-vertex fixture, X axis: building the dictionary grid was 10.9 ms and
    /// the candidate search that read it 51.4 ms, of a 65.1 ms build.
    ///
    /// HOW IT KEEPS THE ANSWER THE SAME. This is a count / prefix-sum / fill of the same vertices
    /// under the SAME cell keys the dictionary used — each class still computes its own keys and
    /// hands them in, so two cells that collided into one dictionary bucket still share one slot
    /// here. Within a slot the vertices stay in ascending index order, which is the order
    /// <c>List.Add</c> produced. So a candidate search walking the 27 neighbouring keys examines
    /// exactly the same vertices in exactly the same order, and a tie — two candidates at the same
    /// distance, where the first one examined wins — still breaks the way it always did. That is
    /// what makes the faster build provably the same pairing rather than probably the same one;
    /// <c>LegacySymmetryPairing</c> in the tests checks it vertex by vertex as well.
    ///
    /// The table is open-addressed with linear probing at a load factor below 0.67, and the probe
    /// start is Fibonacci hashing (one multiply, one shift, high bits) over the cell key.
    /// </summary>
    /// <summary>
    /// One slot of a <see cref="CellGrid"/>: sixteen bytes, so four share a cache line and a probe
    /// that reaches an occupied slot reads the key and the range together.
    /// </summary>
    internal struct CellSlot
    {
        /// <summary>The cell key. Meaningful only while <see cref="Count"/> is non-zero.</summary>
        public long Key;

        /// <summary>First index in <see cref="CellGrid.Entries"/> for this slot.</summary>
        public int Start;

        /// <summary>How many vertices this slot holds. Zero means the slot is free.</summary>
        public int Count;
    }

    internal struct CellGrid
    {
        /// <summary>
        /// One bit per slot: is it taken. MEASURED, not assumed. Of the 27 cells a vertex probes,
        /// most are empty, and a probe that lands on a free slot needs to know only that. This is
        /// 16 KB where the table itself is 2 MB, so the common answer comes out of L1 and the
        /// table is touched only when there is something in it.
        ///
        /// The order these were tried in is worth keeping, because the obvious move was the wrong
        /// one. Three parallel arrays (keys, starts, counts) built the X map on the 69,695-vertex
        /// fixture in 34.0 ms. Packing them into one 16-byte slot — fewer cache lines per HIT —
        /// made it 37.4 ms, because it moved the far more common MISS from a 512 KB array to a
        /// 2 MB one. The bitset is what that measurement actually pointed at.
        /// </summary>
        public ulong[] Occupied;

        /// <summary>The open-addressed table. Length is a power of two.</summary>
        public CellSlot[] Slots;

        /// <summary>Vertex indices, grouped by slot, ascending within a slot.</summary>
        public int[] Entries;

        /// <summary>Capacity minus one; the capacity is a power of two.</summary>
        public int Mask;

        /// <summary>64 minus the capacity's bit count, for the Fibonacci probe start.</summary>
        public int Shift;

        /// <summary>Knuth's multiplicative constant, 2^64 / golden ratio, rounded to odd.</summary>
        public const ulong Fibonacci = 0x9E3779B97F4A7C15UL;

        /// <summary>How much larger than needed a table <see cref="Rebuild"/> keeps may be.</summary>
        public const int RebuildKeepFactor = 16;

        /// <summary>
        /// Index <paramref name="count"/> vertices by the cell keys in <paramref name="cellKeys"/>.
        /// Vertex <c>w</c> belongs to cell <c>cellKeys[w]</c>; the caller decides what a cell is.
        /// </summary>
        public static CellGrid Build(long[] cellKeys, int count)
        {
            // Load factor under 0.67: capacity is the first power of two above count * 3 / 2.
            // Never below 64 slots, so the occupancy bitset always has at least one word.
            int bits = 6;
            long wanted = (long)count + (count >> 1) + 1;
            while ((1L << bits) < wanted) bits++;
            int capacity = 1 << bits;

            var grid = new CellGrid
            {
                Occupied = new ulong[capacity >> 6],
                Slots = new CellSlot[capacity],
                Entries = new int[count],
                Mask = capacity - 1,
                Shift = 64 - bits,
            };

            ulong[] occupied = grid.Occupied;
            CellSlot[] slots = grid.Slots;
            int mask = grid.Mask;
            int shift = grid.Shift;

            // Which slot each vertex landed in, so the fill pass does not probe a second time.
            var slotOf = new int[count];

            for (int w = 0; w < count; w++)
            {
                long key = cellKeys[w];
                int slot = (int)(((ulong)key * Fibonacci) >> shift);
                while ((occupied[slot >> 6] & (1UL << slot)) != 0UL && slots[slot].Key != key)
                    slot = (slot + 1) & mask;
                occupied[slot >> 6] |= 1UL << slot;
                slots[slot].Key = key;
                slots[slot].Count++;
                slotOf[w] = slot;
            }

            // Prefix sum into Start as EXCLUSIVE ends, then fill backwards so that decrementing
            // leaves Start holding the start and lays each slot's vertices out ascending — which
            // is the order List.Add gave the dictionary buckets, and therefore the order a tie
            // between two equally distant candidates is still decided in.
            int running = 0;
            for (int s = 0; s <= mask; s++)
            {
                int c = slots[s].Count;
                if (c == 0) continue;
                running += c;
                slots[s].Start = running;
            }

            int[] entries = grid.Entries;
            for (int w = count - 1; w >= 0; w--)
                entries[--slots[slotOf[w]].Start] = w;

            return grid;
        }

        /// <summary>
        /// The cell key the brush and proportional grids use: three 21-bit cell coordinates packed
        /// into one long (the coordinate wraps past ±2^20 cells, which only merges cells). It was
        /// written out in Erase, Spatial Smooth, the weight brush, proportional editing and the
        /// vertex groups; each copy moves here as its tool moves to the shared reach (page 21's
        /// stages 3 to 5). The symmetry builds hash their keys differently on purpose (their tie
        /// order depends on it) and keep their own.
        /// </summary>
        public static long Pack(int x, int y, int z)
            => ((long)(x & 0x1FFFFF)) | ((long)(y & 0x1FFFFF) << 21) | ((long)(z & 0x1FFFFF) << 42);

        /// <summary>The vertices of cell <paramref name="key"/>: <see cref="Entries"/>[start .. start + count).</summary>
        public bool TryGetCell(long key, out int start, out int count)
        {
            if (Slots != null)
            {
                int slot = (int)(((ulong)key * Fibonacci) >> Shift);
                while ((Occupied[slot >> 6] & (1UL << slot)) != 0UL)
                {
                    if (Slots[slot].Key == key)
                    {
                        start = Slots[slot].Start;
                        count = Slots[slot].Count;
                        return true;
                    }
                    slot = (slot + 1) & Mask;
                }
            }
            start = 0;
            count = 0;
            return false;
        }

        /// <summary>
        /// <see cref="Build"/> into <paramref name="grid"/>'s own arrays, reused when they are big
        /// enough, with the table sized for <paramref name="distinctCellsBound"/> cells rather than
        /// one per vertex. A brush-sized cell on an 80k-vertex mesh is a few thousand cells, and a
        /// table sized by vertices would be 2 MB rebuilt on every stroke. The bound must not be
        /// smaller than the number of distinct keys: the table needs a free slot to end a probe.
        /// Same keys and the same ascending entries per key as <see cref="Build"/>; a kept larger
        /// table only spreads the slots wider.
        ///
        /// A table up to <see cref="RebuildKeepFactor"/> times the size needed is kept and cleared
        /// rather than reallocated: clearing it costs a few microseconds, a new one an allocation
        /// per stroke. Past that, clearing a table sized for a much larger grid every stroke would
        /// cost more than the allocation saves, so it is replaced.
        /// </summary>
        public static void Rebuild(ref CellGrid grid, long[] cellKeys, int count, int distinctCellsBound, ref int[] slotScratch)
        {
            int bound = Math.Max(1, Math.Min(count, distinctCellsBound));
            int bits = 6;
            long wanted = (long)bound + (bound >> 1) + 1;
            while ((1L << bits) < wanted) bits++;
            int capacity = 1 << bits;

            if (grid.Slots == null || grid.Slots.Length < capacity || grid.Slots.Length > capacity * RebuildKeepFactor)
            {
                grid.Occupied = new ulong[capacity >> 6];
                grid.Slots = new CellSlot[capacity];
            }
            else
            {
                capacity = grid.Slots.Length;   // a power of two as well
                bits = 6;
                while ((1 << bits) < capacity) bits++;
                Array.Clear(grid.Occupied, 0, grid.Occupied.Length);
                Array.Clear(grid.Slots, 0, grid.Slots.Length);
            }
            if (grid.Entries == null || grid.Entries.Length < count) grid.Entries = new int[Math.Max(count, 16)];
            if (slotScratch == null || slotScratch.Length < count) slotScratch = new int[Math.Max(count, 16)];
            grid.Mask = capacity - 1;
            grid.Shift = 64 - bits;

            ulong[] occupied = grid.Occupied;
            CellSlot[] slots = grid.Slots;
            int mask = grid.Mask;
            int shift = grid.Shift;
            int used = 0;
            for (int w = 0; w < count; w++)
            {
                long key = cellKeys[w];
                int slot = (int)(((ulong)key * Fibonacci) >> shift);
                while ((occupied[slot >> 6] & (1UL << slot)) != 0UL && slots[slot].Key != key)
                    slot = (slot + 1) & mask;
                if ((occupied[slot >> 6] & (1UL << slot)) == 0UL)
                {
                    if (++used > bound)
                        throw new InvalidOperationException("CellGrid.Rebuild: more distinct cells than the bound promised.");
                    occupied[slot >> 6] |= 1UL << slot;
                    slots[slot].Key = key;
                }
                slots[slot].Count++;
                slotScratch[w] = slot;
            }

            int running = 0;
            for (int s = 0; s <= mask; s++)
            {
                int c = slots[s].Count;
                if (c == 0) continue;
                running += c;
                slots[s].Start = running;
            }
            int[] entries = grid.Entries;
            for (int w = count - 1; w >= 0; w--)
                entries[--slots[slotScratch[w]].Start] = w;
        }
    }
}
