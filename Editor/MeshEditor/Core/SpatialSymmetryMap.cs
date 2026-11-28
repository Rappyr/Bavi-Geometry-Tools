// ─────────────────────────────────────────────────────────────────────────────
// PROTOTYPE — Blender-style spatial mirror (KDTree / nearest-mirrored-position).
//
// This is a clean-room reimplementation of the pairing step from Blender's
// Mirror Modifier (BKE_mesh_remap "mirror" path). It is intentionally simple
// and ISOLATED from the production SymmetryMap so behaviour can be compared
// side-by-side with a visual debug overlay.
//
// Algorithm (default, Blender-style DIRECTIONAL LOOKUP):
//   1. Classify each vertex by its signed coordinate along the axis
//      (Negative / Positive / Center — where |axis| <= centerTol).
//   2. Build a spatial grid over all positions.
//   3. For every vertex v, mirror its position across the axis plane, then
//      query the grid for the nearest vertex on the *opposite* side
//      (center counts as compatible with everything) within `tolerance`.
//      Many-to-one is ALLOWED — the same partner may be the best match for
//      several source vertices. This matches Blender's behaviour and avoids
//      stranding vertices when welding is asymmetric between sides.
//
// Optional strict-bijection mode (each vertex used at most once):
//   Accept mutual-best pairs first, then greedy ordered by distance. Useful
//   for A/B comparing against the old 1:1 behaviour.
//
// Split-vertex mode (`BuildFromSplit`):
//   Pair using raw pre-weld positions. If welded-mode leaves unmatched
//   vertices but split-mode does not, welding is the culprit.
// ─────────────────────────────────────────────────────────────────────────────

using BaviGeometry.Common;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// Prototype spatial symmetry map. Pairs welded vertices by nearest
    /// mirrored position within a tolerance (Blender mirror-modifier style).
    /// </summary>
    public class SpatialSymmetryMap
    {
        /// <summary>
        /// Primary partner for each vertex (self for center, -1 for unmatched).
        /// In default (non-strict) mode the map is NOT necessarily bijective:
        /// multiple source vertices may share the same partner.
        /// </summary>
        public int[] MirrorPairs;

        /// <summary>Per-vertex side label (positional).</summary>
        public VertexSide[] SideLabels;

        /// <summary>Squared distance from mirrored(v) to its chosen partner. +inf if unmatched.</summary>
        public float[] PairSqDistance;

        public SymmetryAxis Axis;
        public float ToleranceUsed;
        public float CenterToleranceUsed;
        public bool StrictBijectionUsed;
        public bool SplitMode;         // true when BuildFromSplit was used
        public int VertexCount;        // length of MirrorPairs (welded or split)
        public int CenterCount;
        public int PairedCount;        // counts each vertex individually
        public int UnmatchedCount;
        public int ManyToOneSources;   // # source verts sharing a partner with another (0 when strict)
        public int SharedPartners;     // # distinct partners referenced by >1 source
        public float MaxPairDistance;
        public double BuildMilliseconds;

        /// <summary>
        /// What this build found, ready to print. Build fills it and prints nothing itself; see
        /// <see cref="SymmetryMap.BuildSummary"/> for why.
        /// </summary>
        public string BuildSummary;

        /// <summary>Build on welded vertices (default, matches production SymmetryMap input).</summary>
        /// <param name="tolerance">Max distance between mirror(v) and partner. &lt;=0 → auto (0.5 × avgEdge).</param>
        /// <param name="strictBijection">If true, each vertex is used at most once (legacy 1:1 mode).</param>
        public static SpatialSymmetryMap Build(
            EditableMeshData data, SymmetryAxis axis,
            float tolerance = 0f, bool strictBijection = false)
        {
            return BuildCore(
                data.WeldedPositions, data.Weld.WeldedCount,
                data.AverageEdgeLength,
                axis, tolerance, strictBijection,
                splitMode: false, owners: data.WeldedOwners);
        }

        /// <summary>
        /// Build on raw (pre-weld) split vertices. Use to diagnose whether
        /// welding is stranding pairs — if the welded build has unmatched but
        /// the split build does not, welding is the culprit.
        /// </summary>
        public static SpatialSymmetryMap BuildFromSplit(
            EditableMeshData data, SymmetryAxis axis,
            float tolerance = 0f, bool strictBijection = false)
        {
            return BuildCore(
                data.Positions, data.Positions.Length,
                data.AverageEdgeLength,
                axis, tolerance, strictBijection,
                splitMode: true, owners: data.SplitOwners);
        }

        static SpatialSymmetryMap BuildCore(
            Vector3[] positions, int vertCount, float avgEdgeHint,
            SymmetryAxis axis, float tolerance, bool strictBijection, bool splitMode, int[] owners = null)
        {
            var sw = Stopwatch.StartNew();
            var map = new SpatialSymmetryMap
            {
                Axis = axis,
                StrictBijectionUsed = strictBijection,
                SplitMode = splitMode,
                VertexCount = vertCount,
            };

            int axisIdx = (int)axis;

            // -- Tolerances -----------------------------------------------------
            float avgEdge = avgEdgeHint > 0f ? avgEdgeHint : 0.001f;
            float tol = tolerance > 0f ? tolerance : avgEdge * 0.5f;
            float centerTol = Mathf.Max(avgEdge * 0.25f, tol * 0.5f, 1e-5f);
            map.ToleranceUsed = tol;
            map.CenterToleranceUsed = centerTol;

            // -- Side labels ----------------------------------------------------
            map.SideLabels = new VertexSide[vertCount];
            for (int w = 0; w < vertCount; w++)
            {
                float c = positions[w][axisIdx];
                if (c < -centerTol) map.SideLabels[w] = VertexSide.Negative;
                else if (c > centerTol) map.SideLabels[w] = VertexSide.Positive;
                else map.SideLabels[w] = VertexSide.Center;
            }

            // -- Outputs --------------------------------------------------------
            map.MirrorPairs = new int[vertCount];
            map.PairSqDistance = new float[vertCount];
            for (int i = 0; i < vertCount; i++)
            {
                map.MirrorPairs[i] = -1;
                map.PairSqDistance[i] = float.PositiveInfinity;
            }

            // -- Spatial grid ---------------------------------------------------
            float cellSize = Mathf.Max(tol, 1e-5f);
            float invCell = 1f / cellSize;
            CellGrid grid = BuildGrid(positions, vertCount, invCell);

            float tolSq = tol * tol;

            // -- Pass 1: each vertex independently finds its nearest opposite ---
            int[] best = new int[vertCount];
            float[] bestSq = new float[vertCount];
            for (int i = 0; i < vertCount; i++) { best[i] = -1; bestSq[i] = float.PositiveInfinity; }

            for (int w = 0; w < vertCount; w++)
            {
                if (map.SideLabels[w] == VertexSide.Center)
                {
                    // Center vertices map to themselves.
                    best[w] = w;
                    float c = positions[w][axisIdx];
                    bestSq[w] = c * c;
                    continue;
                }

                Vector3 mirrored = positions[w];
                mirrored[axisIdx] = -mirrored[axisIdx];

                int cand = FindNearestOnOppositeSide(
                    mirrored, w, map.SideLabels, positions,
                    in grid, invCell, tolSq, out float candSq, owners);

                best[w] = cand;
                bestSq[w] = candSq;
            }

            if (!strictBijection)
            {
                // -- Directional lookup (Blender-style): keep every vertex's best pick.
                // Many-to-one is allowed; no vertex is stranded by a rival claim.
                for (int w = 0; w < vertCount; w++)
                {
                    map.MirrorPairs[w] = best[w];
                    map.PairSqDistance[w] = bestSq[w];
                }
            }
            else
            {
                // -- Strict bijection (legacy 1:1). Kept for A/B comparison.
                for (int w = 0; w < vertCount; w++)
                {
                    if (map.SideLabels[w] != VertexSide.Center) continue;
                    map.MirrorPairs[w] = w;
                    map.PairSqDistance[w] = bestSq[w];
                }

                // Mutual-best pairs.
                for (int w = 0; w < vertCount; w++)
                {
                    int cand = best[w];
                    if (cand < 0 || cand == w) continue;
                    if (map.MirrorPairs[w] >= 0 || map.MirrorPairs[cand] >= 0) continue;
                    if (best[cand] == w)
                    {
                        map.MirrorPairs[w] = cand;
                        map.MirrorPairs[cand] = w;
                        map.PairSqDistance[w] = bestSq[w];
                        map.PairSqDistance[cand] = bestSq[w];
                    }
                }

                // Greedy fallback, tighter pairs first.
                var ordered = new List<int>(vertCount);
                for (int w = 0; w < vertCount; w++)
                    if (map.MirrorPairs[w] < 0 && best[w] >= 0) ordered.Add(w);
                ordered.Sort((a, b) => bestSq[a].CompareTo(bestSq[b]));

                for (int k = 0; k < ordered.Count; k++)
                {
                    int w = ordered[k];
                    int cand = best[w];
                    if (map.MirrorPairs[w] >= 0 || map.MirrorPairs[cand] >= 0) continue;

                    map.MirrorPairs[w] = cand;
                    map.MirrorPairs[cand] = w;
                    map.PairSqDistance[w] = bestSq[w];
                    map.PairSqDistance[cand] = bestSq[w];
                }
            }

            // -- Stats ----------------------------------------------------------
            float maxD = 0f;
            var partnerRefCount = new Dictionary<int, int>(vertCount / 2);
            for (int w = 0; w < vertCount; w++)
            {
                int m = map.MirrorPairs[w];
                if (m < 0) { map.UnmatchedCount++; continue; }
                map.PairedCount++;
                if (map.SideLabels[w] == VertexSide.Center) { map.CenterCount++; continue; }

                float d = map.PairSqDistance[w];
                if (d > maxD) maxD = d;

                partnerRefCount.TryGetValue(m, out int rc);
                partnerRefCount[m] = rc + 1;
            }
            foreach (var kv in partnerRefCount)
            {
                if (kv.Value > 1)
                {
                    map.SharedPartners++;
                    map.ManyToOneSources += kv.Value;
                }
            }
            map.MaxPairDistance = Mathf.Sqrt(maxD);

            sw.Stop();
            map.BuildMilliseconds = sw.Elapsed.TotalMilliseconds;

            // FINDING 3, the same reasoning as SymmetryMap.Build. These maps are dropped and
            // rebuilt whenever the pairing they are derived from is, so since 2.0.23 this line
            // would print during ordinary editing. Build records the summary; the caller decides
            // whether anyone asked for it. (The symmetry prototype's overlay printed it; the
            // prototype was removed in 2.0.91 and is kept in _backup/2026-10-18_symmetry-prototype.)
            string mode = (splitMode ? "split" : "welded") + (strictBijection ? "/strict" : "/lookup");
            map.BuildSummary =
                $"[SpatialSymmetryMap {axis} {mode}] verts={vertCount} tol={tol:F5} centerTol={centerTol:F5}\n" +
                $"  center={map.CenterCount} paired={map.PairedCount} unmatched={map.UnmatchedCount} " +
                $"shared-partners={map.SharedPartners} ({map.ManyToOneSources} sources) " +
                $"maxDist={map.MaxPairDistance:F5} time={map.BuildMilliseconds:F1}ms";

            return map;
        }

        /// <summary>Return mirror(pos) across the current axis plane.</summary>
        public Vector3 MirrorPoint(Vector3 p)
        {
            int a = (int)Axis;
            p[a] = -p[a];
            return p;
        }

        // ── Spatial grid ──────────────────────────────────────────────────────

        /// <summary>
        /// The same <see cref="CellGrid"/> the production <see cref="SymmetryMap"/> build uses,
        /// keyed by this class's own <see cref="CellKey"/>. It replaces a
        /// <c>Dictionary&lt;long, List&lt;int&gt;&gt;</c> that allocated one list per occupied
        /// cell — tens of thousands of them per build at avatar scale, since the cell size is half
        /// the average edge and almost every occupied cell holds one vertex.
        ///
        /// The cells and their contents are unchanged, so the pairing is too: these maps are
        /// compared against the production one in the debug overlay, and a different grid layout
        /// there would have been a different comparison.
        /// </summary>
        static CellGrid BuildGrid(Vector3[] positions, int count, float invCell)
        {
            var keys = new long[count];
            for (int i = 0; i < count; i++)
            {
                Vector3 p = positions[i];
                keys[i] = CellKey(
                    Mathf.FloorToInt(p.x * invCell),
                    Mathf.FloorToInt(p.y * invCell),
                    Mathf.FloorToInt(p.z * invCell));
            }
            return CellGrid.Build(keys, count);
        }

        static int FindNearestOnOppositeSide(
            Vector3 target, int self, VertexSide[] sides, Vector3[] positions,
            in CellGrid grid, float invCell, float maxSq, out float bestSq, int[] owners = null)
        {
            int best = -1;
            bestSq = maxSq;

            int cx = Mathf.FloorToInt(target.x * invCell);
            int cy = Mathf.FloorToInt(target.y * invCell);
            int cz = Mathf.FloorToInt(target.z * invCell);

            VertexSide mySide = sides[self];
            bool myNotCenter = mySide != VertexSide.Center;
            bool byOwner = owners != null;
            int myOwner = byOwner ? owners[self] : 0;

            float tx = target.x, ty = target.y, tz = target.z;

            ulong[] occupied = grid.Occupied;
            CellSlot[] slots = grid.Slots;
            int[] entries = grid.Entries;
            int mask = grid.Mask;
            int shift = grid.Shift;

            for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            for (int dz = -1; dz <= 1; dz++)
            {
                long key = CellKey(cx + dx, cy + dy, cz + dz);

                int slot = (int)(((ulong)key * CellGrid.Fibonacci) >> shift);
                bool occupiedSlot = false;
                while ((occupied[slot >> 6] & (1UL << slot)) != 0UL)
                {
                    if (slots[slot].Key == key) { occupiedSlot = true; break; }
                    slot = (slot + 1) & mask;
                }
                if (!occupiedSlot) continue;

                int start = slots[slot].Start;
                int end = start + slots[slot].Count;
                for (int i = start; i < end; i++)
                {
                    int j = entries[i];
                    if (j == self) continue;
                    if (byOwner && owners[j] != myOwner) continue;

                    // Opposite-side filter. Center is compatible with anything.
                    VertexSide oSide = sides[j];
                    if (myNotCenter && oSide != VertexSide.Center && mySide == oSide)
                        continue;

                    Vector3 p = positions[j];
                    float ddx = p.x - tx, ddy = p.y - ty, ddz = p.z - tz;
                    float sq = ddx * ddx + ddy * ddy + ddz * ddz;
                    if (sq < bestSq)
                    {
                        bestSq = sq;
                        best = j;
                    }
                }
            }

            return best;
        }

        static long CellKey(int x, int y, int z)
        {
            // 21 bits per coord, signed-biased. NOT the same function as SymmetryMap.HashCell,
            // whatever the comment here used to say: that one xors three products and so lets
            // different cells collide, this one packs the three coordinates side by side and does
            // not (inside +/- 2^20 cells, which at half an average edge is any mesh anyone owns).
            // Both are kept exactly as they are, because each class's candidate order — and
            // therefore which of two equally distant vertices it pairs with — follows from its own
            // key function.
            const long bias = 1L << 20;
            long lx = (x + bias) & 0x1FFFFF;
            long ly = (y + bias) & 0x1FFFFF;
            long lz = (z + bias) & 0x1FFFFF;
            return (lx << 42) | (ly << 21) | lz;
        }
    }
}
