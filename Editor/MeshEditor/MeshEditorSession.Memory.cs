using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.Shapes;
using UnityEngine;
using UnityEngine.Profiling;

namespace BaviGeometry.MeshEditor
{
    public partial class MeshEditorSession
    {
        /// <summary>
        /// About how much memory this session holds, its history included: what the topology stack's
        /// budget counts for a suspended session (Docs/24, decision D3). Every large array the session
        /// reaches is counted once (positions, weld, adjacency, documents and their materialized frames,
        /// baselines, vertex groups and their baselines, the history's snapshots, the surface topology),
        /// and every mesh it holds by Unity's own count (working meshes, in-memory topology bases).
        /// Arrays two sessions share (the adjacency of a mesh an operation did not touch) are counted in
        /// each, so the budget errs on the safe side. Cost: one pass over the sessions' array headers,
        /// well under a millisecond, plus Unity's count per mesh.
        /// </summary>
        internal long EstimateBytes()
        {
            SettleHistory(wait: false);
            var counter = new ByteCounter();
            if (EditSet != null)
            {
                counter.Data(EditSet.Data);
                foreach (MeshEditOwner owner in EditSet.Owners)
                {
                    counter.Data(owner.LocalData);
                    counter.Document(owner.Shapes);
                    counter.Snapshot(owner.Baseline);
                    counter.Groups(owner.Groups);
                    counter.Array(owner.TriangleMaterialSlots, 4);
                    if (owner.WeldedMaterialSlots != null)
                        foreach (int[] slots in owner.WeldedMaterialSlots) counter.Array(slots, 4);
                    counter.Mesh(owner.WorkingMesh);
                    if (owner.HoldsSourceMesh) counter.Mesh(owner.SourceMesh);
                    counter.Mesh(owner.SavedPayload);
                    if (owner.Polygons != null)
                    {
                        counter.Array(owner.Polygons.TrianglePolygon, 4);
                        counter.Array(owner.Polygons.CornerSlot, 4);
                        counter.Array(owner.Polygons.PolygonStart, 4);
                        counter.Array(owner.Polygons.PolygonPoints, 4);
                    }
                }
                SurfaceTopology topology = EditSet.Data != null ? EditSet.Topology : null;
                if (topology != null)
                {
                    counter.Array(topology.CornerVertex, 4);
                    counter.Array(topology.Twin, 4);
                    counter.Array(topology.CornerEdge, 4);
                    counter.Array(topology.EdgeV0, 4);
                    counter.Array(topology.EdgeV1, 4);
                    counter.Array(topology.EdgeCorner, 4);
                    counter.Array(topology.EdgeFlags, 2);
                }
            }
            counter.Array(_cleanPositions, 12);
            foreach (OwnerPanelState panel in _ownerPanels.Values)
            {
                if (panel.Baseline != null) foreach (var entry in panel.Baseline.Entries.Values) counter.Array(entry.Weights, 4);
                if (panel.Restore != null) foreach (float[] weights in panel.Restore.Values) counter.Array(weights, 4);
                counter.Array(panel.Reference, 12);
                counter.Array(panel.LocalClean, 12);
            }
            if (_vertexGroupSnapshot != null) foreach (var entry in _vertexGroupSnapshot.Entries.Values) counter.Array(entry.Weights, 4);
            foreach (UndoEntry entry in _undoStack) counter.Snapshot(entry.Snapshot);
            foreach (UndoEntry entry in _redoStack) counter.Snapshot(entry.Snapshot);
            if (Selection != null) counter.Add(Selection.Count * 16L);
            return counter.Bytes;
        }

        /// <summary>What the undo and redo entries hold, each shared array once: what <see cref="HistoryBudgetBytes"/> limits.</summary>
        internal long EstimateHistoryBytes()
        {
            SettleHistory(wait: false);
            var counter = new ByteCounter();
            foreach (UndoEntry entry in _undoStack) counter.Snapshot(entry.Snapshot);
            foreach (UndoEntry entry in _redoStack) counter.Snapshot(entry.Snapshot);
            return counter.Bytes;
        }

        /// <summary>Adds up array sizes once each (by reference) and Unity's count for each mesh.</summary>
        sealed class ByteCounter
        {
            readonly HashSet<object> _seen = new HashSet<object>(ByReference.Instance);
            public long Bytes;

            public void Add(long bytes) => Bytes += bytes;

            public void Array(Array array, int elementSize)
            {
                if (array == null || !_seen.Add(array)) return;
                Bytes += 32 + (long)array.Length * elementSize;
            }

            public void Mesh(Mesh mesh)
            {
                if (mesh == null || !_seen.Add(mesh)) return;
                Bytes += Profiler.GetRuntimeMemorySizeLong(mesh);
            }

            public void Data(EditableMeshData data)
            {
                if (data == null) return;
                Array(data.Positions, 12);
                Array(data.Normals, 12);
                Array(data.WeldedPositions, 12);
                Array(data.Triangles, 4);
                Array(data.DisplayPositions, 12);
                Array(data.DisplayWeldedPositions, 12);
                Array(data.PositionsOverride, 12);
                Array(data.WeldedPositionsOverride, 12);
                Array(data.AdjOffsets, 4);
                Array(data.AdjNeighbors, 4);
                Array(data.AdjCotWeights, 4);
                if (data.Weld != null)
                {
                    Array(data.Weld.OriginalToWelded, 4);
                    if (data.Weld.WeldedToOriginal != null && _seen.Add(data.Weld.WeldedToOriginal))
                        foreach (int[] copies in data.Weld.WeldedToOriginal) Bytes += 32 + (copies?.Length ?? 0) * 4L;
                }
                if (data.WeldedAdjacency != null && _seen.Add(data.WeldedAdjacency))
                    foreach (List<int> list in data.WeldedAdjacency) Bytes += 64 + (list?.Capacity ?? 0) * 4L;
            }

            public void Document(ShapeDocument document)
            {
                if (document == null) return;
                Array(document.Basis.PositionsSplit, 12);
                Array(document.Basis.NormalsSplit, 12);
                Array(document.Basis.WorkingWeldedDelta, 12);
                foreach (ShapeChannel channel in document.Channels)
                {
                    Array(channel.WorkingWeldedDelta, 12);
                    Channel(channel);
                }
            }

            public void Snapshot(ShapeSnapshot snapshot)
            {
                if (snapshot == null) return;
                Array(snapshot.BasisPositionsSplit, 12);
                Array(snapshot.BasisNormalsSplit, 12);
                foreach (ShapeSnapshot.Entry entry in snapshot.Entries) Channel(entry.Frames);
            }

            /// <summary>Materialized frames only: a lazy channel holds a map at most, its frames stay in the source.</summary>
            void Channel(ShapeChannel channel)
            {
                if (channel == null) return;
                Array(channel.LazyMap, 4);
                if (!channel.IsMaterialized) return;
                for (int f = 0; f < channel.FrameCount; f++)
                {
                    ShapeFrame frame = channel.GetFrame(f);
                    if (frame == null) continue;
                    Array(frame.DeltaVertices, 12);
                    Array(frame.DeltaNormals, 12);
                    Array(frame.DeltaTangents, 12);
                }
            }

            public void Groups(VertexGroupCollection groups)
            {
                if (groups == null) return;
                foreach (VertexGroup group in groups.Groups) if (group != null) Array(group.Weights, 4);
            }

            public void Snapshot(MeshEditSnapshot snapshot)
            {
                if (snapshot == null) return;
                // Entries share the arrays a step did not change (MeshEditSnapshot): each is counted once.
                Array(snapshot.PositionsWelded, 12);
                if (snapshot.GroupWeights != null)
                    foreach (MeshEditSnapshot.GroupCopy copy in snapshot.GroupWeights.Values)
                    {
                        Array(copy.Indices, 4);
                        Array(copy.Values, 4);
                    }
                if (snapshot.SkinWeights != null) foreach (BoneWeight1[] weights in snapshot.SkinWeights) Array(weights, 8);
                if (snapshot.BonesPerVertex != null) foreach (byte[] counts in snapshot.BonesPerVertex) Array(counts, 1);
                if (snapshot.SkinStreams != null) foreach (SkinStreamCopy skin in snapshot.SkinStreams) if (skin != null && _seen.Add(skin)) Bytes += skin.Bytes;
            }
        }

        sealed class ByReference : IEqualityComparer<object>
        {
            public static readonly ByReference Instance = new ByReference();
            public new bool Equals(object a, object b) => ReferenceEquals(a, b);
            public int GetHashCode(object o) => RuntimeHelpers.GetHashCode(o);
        }
    }
}
