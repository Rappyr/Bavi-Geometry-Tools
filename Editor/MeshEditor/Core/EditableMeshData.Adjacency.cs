using System;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    public partial class EditableMeshData
    {
        /// <summary>
        /// THE AGGREGATE'S ADJACENCY, CONCATENATED (Docs/24, phase 2; the spike's finding: the
        /// aggregate used to rebuild over 400,000 vertices the adjacency every mesh had already
        /// built, 577 ms of every 5×80k entry). Each mesh's neighbour lists are copied with its
        /// offset; only the cotangent weights and the average edge length are worked out over the
        /// aggregate, in edit space, as before.
        ///
        /// The result is bit for bit the old full build's (<see cref="BuildWeldedAdjacency"/> over
        /// the aggregate; a test compares every array):
        ///
        /// | Array | Why it is the same |
        /// |---|---|
        /// | Neighbour lists, CSR offsets and neighbours | A mesh's edges only join its own vertices, and the old build met them in the same triangle order, so each list holds the same neighbours in the same order, shifted by the offset |
        /// | Cotangent weights | Summed per edge in triangle order from the same edit-space positions, starting at 0, then clamped at 0.01, as the old build did |
        /// | Average edge length | Each edge measured once, in the order the old build first met it, into the same double |
        /// | Degenerate triangles | Counted per mesh by the same weld |
        ///
        /// With <paramref name="reuse"/> (a re-entry), a mesh the operation did not touch takes its
        /// lists and its cotangent weights from its slice of the previous aggregate, so they are its
        /// entry values exactly, whatever its vertices look like now; the average edge length is the
        /// frozen one (Docs/24, "What is carried", row 12).
        /// </summary>
        void ConcatenateAdjacency(IReadOnlyList<EditableMeshData> parts, AggregateReuse reuse)
        {
            int weldedCount = Weld.WeldedCount;
            int owners = parts.Count;
            WeldedAdjacency = new List<int>[weldedCount];
            AdjOffsets = new int[weldedCount + 1];
            int degenerate = 0;
            int total = 0;
            for (int o = 0; o < owners; o++)
            {
                int start = OwnerWeldedOffsets[o], count = OwnerWeldedOffsets[o + 1] - start;
                int previous = reuse != null ? reuse.PreviousOwnerOf[o] : -1;
                List<int>[] lists;
                int from, shift;
                if (previous >= 0)
                {
                    lists = reuse.Previous.WeldedAdjacency;
                    from = reuse.Previous.OwnerWeldedOffsets[previous];
                    shift = start - from;
                }
                else
                {
                    lists = parts[o].WeldedAdjacency;
                    if (lists == null || lists.Length != count)
                        throw new ArgumentException($"Owner {o} has no adjacency of its own to concatenate.", nameof(parts));
                    from = 0;
                    shift = start;
                }
                for (int w = 0; w < count; w++)
                {
                    List<int> source = lists[from + w];
                    var list = new List<int>(source.Count);
                    for (int i = 0; i < source.Count; i++) list.Add(source[i] + shift);
                    WeldedAdjacency[start + w] = list;
                    AdjOffsets[start + w] = total;
                    total += list.Count;
                }
                degenerate += parts[o].DegenerateTriangleCount;
            }
            AdjOffsets[weldedCount] = total;
            DegenerateTriangleCount = degenerate;

            AdjNeighbors = new int[total];
            for (int v = 0; v < weldedCount; v++)
            {
                List<int> list = WeldedAdjacency[v];
                int offset = AdjOffsets[v];
                for (int n = 0; n < list.Count; n++) AdjNeighbors[offset + n] = list[n];
            }

            AdjCotWeights = new float[total];
            bool measure = reuse == null;
            bool[] measured = measure ? new bool[total] : null;
            double edgeLengthSum = 0;
            int edgeCount = 0;
            for (int o = 0; o < owners; o++)
            {
                int previous = reuse != null ? reuse.PreviousOwnerOf[o] : -1;
                int start = OwnerWeldedOffsets[o], end = OwnerWeldedOffsets[o + 1];
                if (previous >= 0)
                {
                    EditableMeshData old = reuse.Previous;
                    int oldStart = old.AdjOffsets[old.OwnerWeldedOffsets[previous]];
                    Array.Copy(old.AdjCotWeights, oldStart, AdjCotWeights, AdjOffsets[start], AdjOffsets[end] - AdjOffsets[start]);
                    continue;
                }

                // The old build's pass, over this mesh's triangles: every edge's weight is summed
                // in its canonical slot (the lower vertex's), and the edge is measured the first
                // time a triangle names it.
                int triangleStart = OwnerTriangleOffsets[o] * 3, triangleEnd = OwnerTriangleOffsets[o + 1] * 3;
                for (int t = triangleStart; t < triangleEnd; t += 3)
                {
                    int w0 = Weld.OriginalToWelded[Triangles[t]];
                    int w1 = Weld.OriginalToWelded[Triangles[t + 1]];
                    int w2 = Weld.OriginalToWelded[Triangles[t + 2]];
                    if (measure)
                    {
                        MeasureFirst(w0, w1, measured, ref edgeLengthSum, ref edgeCount);
                        MeasureFirst(w1, w2, measured, ref edgeLengthSum, ref edgeCount);
                        MeasureFirst(w2, w0, measured, ref edgeLengthSum, ref edgeCount);
                    }
                    if (w0 == w1 || w1 == w2 || w0 == w2) continue;
                    Vector3 p0 = WeldedPositions[w0], p1 = WeldedPositions[w1], p2 = WeldedPositions[w2];
                    AccumulateCotangentInSlot(w0, w1, p0, p1, p2);
                    AccumulateCotangentInSlot(w1, w2, p1, p2, p0);
                    AccumulateCotangentInSlot(w2, w0, p2, p0, p1);
                }
                // Clamp each edge once and give both directions its value.
                for (int v = start; v < end; v++)
                {
                    for (int i = AdjOffsets[v]; i < AdjOffsets[v + 1]; i++)
                    {
                        int nb = AdjNeighbors[i];
                        if (nb < v) continue;
                        float value = AdjCotWeights[i];
                        if (value < 0.01f) value = 0.01f;
                        AdjCotWeights[i] = value;
                        AdjCotWeights[CanonicalSlot(nb, v)] = value;
                    }
                }
            }

            if (measure) AverageEdgeLength = edgeCount > 0 ? (float)(edgeLengthSum / edgeCount) : 0.001f;
            else AverageEdgeLength = reuse.FrozenAverageEdgeLength;
        }

        /// <summary>The CSR slot of neighbour <paramref name="b"/> in vertex <paramref name="a"/>'s range (a short scan: about six).</summary>
        int CanonicalSlot(int a, int b)
        {
            for (int i = AdjOffsets[a], end = AdjOffsets[a + 1]; i < end; i++)
                if (AdjNeighbors[i] == b) return i;
            throw new InvalidOperationException($"The concatenated adjacency has no edge {a}-{b}; a mesh's own adjacency does not match its triangles.");
        }

        /// <summary>The old build's cotangent for edge a-b opposite <paramref name="pOpp"/>, added into the edge's slot under its lower vertex.</summary>
        void AccumulateCotangentInSlot(int a, int b, Vector3 pa, Vector3 pb, Vector3 pOpp)
        {
            Vector3 ea = pa - pOpp;
            Vector3 eb = pb - pOpp;
            float dot = Vector3.Dot(ea, eb);
            float crossMag = Vector3.Cross(ea, eb).magnitude;
            float cot = crossMag > 1e-8f ? dot / crossMag : 0f;
            int slot = a < b ? CanonicalSlot(a, b) : CanonicalSlot(b, a);
            AdjCotWeights[slot] += cot;
        }

        /// <summary>Add edge a-b's length the first time it is met, as the old build's dictionary order did.</summary>
        void MeasureFirst(int a, int b, bool[] measured, ref double sum, ref int count)
        {
            if (a == b) return;
            int lo = a < b ? a : b, hi = a < b ? b : a;
            int slot = CanonicalSlot(lo, hi);
            if (measured[slot]) return;
            measured[slot] = true;
            sum += Vector3.Distance(WeldedPositions[lo], WeldedPositions[hi]);
            count++;
        }

        /// <summary>
        /// A new buffer over the same mesh for a session that follows a topology operation which
        /// did not touch this mesh (Docs/24, phase 2's incremental re-entry): the weld, triangles,
        /// adjacency, cotangent weights, average edge length and edge list are shared (nothing
        /// writes them after they are built); the positions are copied, so the two sessions never
        /// write each other's buffers. No mesh is read and nothing is rebuilt.
        /// </summary>
        internal static EditableMeshData ShareTopology(EditableMeshData other)
        {
            if (other == null) throw new ArgumentNullException(nameof(other));
            return new EditableMeshData
            {
                Positions = (Vector3[])other.Positions.Clone(),
                Normals = (Vector3[])other.Normals?.Clone(),
                Triangles = other.Triangles,
                VertexCount = other.VertexCount,
                TriangleCount = other.TriangleCount,
                DegenerateTriangleCount = other.DegenerateTriangleCount,
                Weld = other.Weld,
                WeldedPositions = (Vector3[])other.WeldedPositions.Clone(),
                WeldedAdjacency = other.WeldedAdjacency,
                AdjOffsets = other.AdjOffsets,
                AdjNeighbors = other.AdjNeighbors,
                AdjCotWeights = other.AdjCotWeights,
                AverageEdgeLength = other.AverageEdgeLength,
                _edgeIndices = other._edgeIndices,
                LocalToWorld = other.LocalToWorld,
                WorldToLocal = other.WorldToLocal,
                BuildSummary = other.BuildSummary,
                WeldedBy = other.WeldedBy,
                WeldSplitApart = other.WeldSplitApart,
            };
        }

        /// <summary>
        /// Give back what a suspended session can rebuild cheaply on resume (Docs/24, "Undo: the
        /// topology stack"): the two raycast trees, about 37 MB each on 5×80k. They are rebuilt on
        /// the first raycast after a resume, from the positions kept here: about 65 ms on 5×80k since
        /// the picking build (BVHTree.ForPicking; the sorted build took 9 s there, the experience
        /// review of 2026-10-10).
        /// </summary>
        internal void DropRebuildableCaches()
        {
            _bvh = null;
            _bvhDirty = true;
            _displayBvh = null;
            _displayBvhDirty = true;
        }
    }
}
