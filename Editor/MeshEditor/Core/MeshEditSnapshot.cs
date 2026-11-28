using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BaviGeometry.Common;
using BaviGeometry.Shapes;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// One positional/weight history entry across the complete set. No structural undo.
    ///
    /// WHAT IT HOLDS, AND WHY IT ENDS UP SMALL (2.0.76). A capture copies everything, as before: a
    /// memory copy is the cheapest thing a press can do. Then a worker shrinks the entry
    /// (<see cref="Compact"/>): a vertex group is kept as its non-zero weights only (<see cref="GroupCopy"/>;
    /// a bone's group is zero on most of the mesh), and every array that equals the previous entry's,
    /// bit for bit, is replaced by that entry's (the positions of a weight stroke, the skin of every mesh
    /// a stroke did not touch). The main thread takes the smaller form at its next look
    /// (<see cref="Settle"/>). Every array is read only once captured, so entries share them freely and
    /// either form restores the same state. Before, the dense copy of every group stayed: 142 MB a press
    /// at the owner's scale, kept for good.
    /// </summary>
    public sealed class MeshEditSnapshot
    {
        internal MeshEditSet Set;
        internal Vector3[] PositionsWelded;
        internal ShapeCursor[] Cursors;
        internal Dictionary<OwnerGroupReference, GroupCopy> GroupWeights;
        internal byte[][] BonesPerVertex;
        internal BoneWeight1[][] SkinWeights;
        internal bool[] SkinDirty;
        /// <summary>Each mesh's skin streams as bytes, or null where they do not hold the whole skin: what makes a weight undo bit-exact.</summary>
        internal SkinStreamCopy[] SkinStreams;
        public bool IncludesWeights => GroupWeights != null;

        Task<Shrunk> _compacting;

        /// <summary>What the worker made: the same state, smaller.</summary>
        sealed class Shrunk
        {
            internal Vector3[] Positions;
            internal Dictionary<OwnerGroupReference, GroupCopy> Groups;
            internal byte[][] Counts;
            internal BoneWeight1[][] Weights;
            internal SkinStreamCopy[] Streams;
        }

        /// <summary>
        /// Shrink this entry on a worker, after <paramref name="before"/> (the last compaction started),
        /// sharing with <paramref name="positionsFrom"/> and <paramref name="weightsFrom"/> what equals
        /// theirs. Returns the task the next entry chains after, so each compares against a settled one.
        /// </summary>
        internal Task Compact(Task before, MeshEditSnapshot positionsFrom, MeshEditSnapshot weightsFrom)
        {
            Vector3[] positions = PositionsWelded;
            Dictionary<OwnerGroupReference, GroupCopy> groups = GroupWeights;
            byte[][] counts = BonesPerVertex;
            BoneWeight1[][] weights = SkinWeights;
            SkinStreamCopy[] streams = SkinStreams;
            Func<Shrunk> work = () =>
            {
                // The references as their worker left them: they were captured earlier, so their
                // compaction ran earlier in the chain and is finished.
                Shrunk posRef = positionsFrom?.ForWorker();
                Shrunk weightRef = weightsFrom?.ForWorker();
                Vector3[] positionsBefore = posRef?.Positions;
                var shrunk = new Shrunk
                {
                    Positions = positionsBefore != null && SameBits(positionsBefore, positions) ? positionsBefore : positions,
                };
                if (groups == null) return shrunk;
                Dictionary<OwnerGroupReference, GroupCopy> groupsBefore = weightRef?.Groups;
                shrunk.Groups = new Dictionary<OwnerGroupReference, GroupCopy>(groups.Count);
                foreach (var item in groups)
                {
                    float[] dense = item.Value.Dense;
                    if (dense == null) { shrunk.Groups[item.Key] = item.Value; continue; }
                    shrunk.Groups[item.Key] = groupsBefore != null && groupsBefore.TryGetValue(item.Key, out GroupCopy old) && old.Matches(dense)
                        ? old : GroupCopy.Of(dense);
                }
                byte[][] countsBefore = weightRef?.Counts;
                BoneWeight1[][] weightsBefore = weightRef?.Weights;
                SkinStreamCopy[] streamsBefore = weightRef?.Streams;
                shrunk.Counts = (byte[][])counts.Clone();
                shrunk.Weights = (BoneWeight1[][])weights.Clone();
                shrunk.Streams = streams != null ? (SkinStreamCopy[])streams.Clone() : null;
                for (int o = 0; o < counts.Length; o++)
                {
                    if (countsBefore != null && o < countsBefore.Length && SameBytes(countsBefore[o], counts[o])) shrunk.Counts[o] = countsBefore[o];
                    if (weightsBefore != null && o < weightsBefore.Length && SameSkin(weightsBefore[o], weights[o])) shrunk.Weights[o] = weightsBefore[o];
                    if (shrunk.Streams != null && streamsBefore != null && o < streamsBefore.Length
                        && shrunk.Streams[o] != null && shrunk.Streams[o].SameAs(streamsBefore[o])) shrunk.Streams[o] = streamsBefore[o];
                }
                return shrunk;
            };
            Task<Shrunk> task = before != null && !before.IsCompleted
                ? before.ContinueWith(_ => work(), TaskScheduler.Default)
                : Task.Run(work);
            Volatile.Write(ref _compacting, task);
            return task;
        }

        /// <summary>
        /// This entry's data for a later entry's worker: the worker's result when it is done, else the
        /// fields. <see cref="Settle"/> writes the fields before it drops the task, so either read is whole.
        /// </summary>
        Shrunk ForWorker()
        {
            Task<Shrunk> task = Volatile.Read(ref _compacting);
            if (task != null && task.Status == TaskStatus.RanToCompletion) return task.Result;
            return new Shrunk { Positions = PositionsWelded, Groups = GroupWeights, Counts = BonesPerVertex, Weights = SkinWeights, Streams = SkinStreams };
        }

        /// <summary>
        /// Take the worker's smaller form when it is ready (or, with <paramref name="wait"/>, once it is).
        /// Main thread only. Nothing is lost when the worker failed: the copies it was given stay.
        /// </summary>
        internal void Settle(bool wait = false)
        {
            Task<Shrunk> task = Volatile.Read(ref _compacting);
            if (task == null) return;
            if (!task.IsCompleted)
            {
                if (!wait) return;
                try { task.Wait(); } catch (AggregateException) { }
            }
            if (task.Status != TaskStatus.RanToCompletion)
            {
                Volatile.Write(ref _compacting, null);
                Debug.LogWarning("[Mesh Editor] An undo step could not be made smaller; it keeps its full copy. " + task.Exception?.GetBaseException().Message);
                return;
            }
            Shrunk s = task.Result;
            PositionsWelded = s.Positions;
            if (s.Groups != null)
            {
                GroupWeights = s.Groups;
                BonesPerVertex = s.Counts;
                SkinWeights = s.Weights;
                SkinStreams = s.Streams;
            }
            Volatile.Write(ref _compacting, null);
        }

        internal bool IsSettled => Volatile.Read(ref _compacting) == null;

        static bool SameBits(Vector3[] a, Vector3[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (VectorBits.Differ(a[i], b[i])) return false;
            return true;
        }

        static bool SameBytes(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        static bool SameSkin(BoneWeight1[] a, BoneWeight1[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i].boneIndex != b[i].boneIndex || BitConverter.SingleToInt32Bits(a[i].weight) != BitConverter.SingleToInt32Bits(b[i].weight)) return false;
            return true;
        }

        /// <summary>
        /// A vertex group's weights: as captured (<see cref="Dense"/>, a plain copy), or, once the worker
        /// has been, as its non-zero entries, bit for bit (a -0 is kept as such). Read only once made, so
        /// entries share it while the group is unchanged.
        /// </summary>
        internal sealed class GroupCopy
        {
            internal int Length;
            internal float[] Dense;
            internal int[] Indices;
            internal float[] Values;

            internal static GroupCopy Copy(float[] weights)
                => new GroupCopy { Length = weights.Length, Dense = (float[])weights.Clone() };

            internal static GroupCopy Of(float[] weights)
            {
                int count = 0;
                for (int i = 0; i < weights.Length; i++) if (BitConverter.SingleToInt32Bits(weights[i]) != 0) count++;
                var copy = new GroupCopy { Length = weights.Length, Indices = new int[count], Values = new float[count] };
                int k = 0;
                for (int i = 0; i < weights.Length && k < count; i++)
                {
                    if (BitConverter.SingleToInt32Bits(weights[i]) == 0) continue;
                    copy.Indices[k] = i;
                    copy.Values[k] = weights[i];
                    k++;
                }
                return copy;
            }

            /// <summary>Whether <paramref name="weights"/> holds exactly these weights, bit for bit.</summary>
            internal bool Matches(float[] weights)
            {
                if (weights.Length != Length) return false;
                if (Dense != null)
                {
                    for (int i = 0; i < weights.Length; i++)
                        if (BitConverter.SingleToInt32Bits(weights[i]) != BitConverter.SingleToInt32Bits(Dense[i])) return false;
                    return true;
                }
                int k = 0;
                for (int i = 0; i < weights.Length; i++)
                {
                    int bits = BitConverter.SingleToInt32Bits(weights[i]);
                    if (bits == 0) continue;
                    if (k >= Indices.Length || Indices[k] != i || BitConverter.SingleToInt32Bits(Values[k]) != bits) return false;
                    k++;
                }
                return k == Indices.Length;
            }

            /// <summary>Write these weights over <paramref name="weights"/>.</summary>
            internal void WriteTo(float[] weights)
            {
                if (Dense != null) { Array.Copy(Dense, weights, Dense.Length); return; }
                Array.Clear(weights, 0, weights.Length);
                for (int k = 0; k < Indices.Length; k++) weights[Indices[k]] = Values[k];
            }
        }
    }
}
