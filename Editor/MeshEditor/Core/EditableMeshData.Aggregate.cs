using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    public partial class EditableMeshData
    {
        /// <summary>Aggregate index to owner index. Null for the original single-mesh buffer.</summary>
        public int[] SplitOwners { get; private set; }
        public int[] WeldedOwners { get; private set; }
        public int[] TriangleOwners { get; private set; }
        public int[] OwnerSplitOffsets { get; private set; }
        public int[] OwnerWeldedOffsets { get; private set; }
        public int[] OwnerTriangleOffsets { get; private set; }

        /// <summary>
        /// Concatenate independently welded meshes into one editing index space. This never
        /// welds across owners, even when their positions overlap exactly. Input buffers stay local.
        /// </summary>
        public static EditableMeshData CreateAggregate(
            IReadOnlyList<EditableMeshData> parts, IReadOnlyList<Matrix4x4> localToEdit,
            Matrix4x4 editToWorld)
            => CreateAggregate(parts, localToEdit, editToWorld, null);

        /// <summary>
        /// As above; with <paramref name="reuse"/> (a re-entry after a topology operation, Docs/24)
        /// the meshes the operation did not touch keep their slice of the previous aggregate's
        /// adjacency and cotangent weights, and the average edge length is the frozen one.
        /// </summary>
        internal static EditableMeshData CreateAggregate(
            IReadOnlyList<EditableMeshData> parts, IReadOnlyList<Matrix4x4> localToEdit,
            Matrix4x4 editToWorld, AggregateReuse reuse)
        {
            if (parts == null) throw new ArgumentNullException(nameof(parts));
            if (localToEdit == null || localToEdit.Count != parts.Count)
                throw new ArgumentException("Every owner requires its own coordinate conversion.", nameof(localToEdit));
            if (parts.Count == 0) throw new ArgumentException("The edit set is empty.", nameof(parts));

            var data = new EditableMeshData
            {
                LocalToWorld = editToWorld,
                WorldToLocal = editToWorld.inverse,
                OwnerSplitOffsets = new int[parts.Count + 1],
                OwnerWeldedOffsets = new int[parts.Count + 1],
                OwnerTriangleOffsets = new int[parts.Count + 1]
            };
            for (int owner = 0; owner < parts.Count; owner++)
            {
                var part = parts[owner];
                if (part?.Weld == null || part.Positions == null || part.WeldedPositions == null || part.Triangles == null)
                    throw new ArgumentException($"Owner {owner} has incomplete geometry.", nameof(parts));
                if (part.Triangles.Length % 3 != 0 || part.Weld.OriginalToWelded.Length != part.Positions.Length ||
                    part.WeldedPositions.Length != part.Weld.WeldedCount)
                    throw new ArgumentException($"Owner {owner} has inconsistent geometry lengths.", nameof(parts));
                checked
                {
                    data.OwnerSplitOffsets[owner + 1] = data.OwnerSplitOffsets[owner] + part.Positions.Length;
                    data.OwnerWeldedOffsets[owner + 1] = data.OwnerWeldedOffsets[owner] + part.Weld.WeldedCount;
                    data.OwnerTriangleOffsets[owner + 1] = data.OwnerTriangleOffsets[owner] + part.Triangles.Length / 3;
                }
            }
            data.VertexCount = data.OwnerSplitOffsets[parts.Count];
            data.TriangleCount = data.OwnerTriangleOffsets[parts.Count];
            int weldedCount = data.OwnerWeldedOffsets[parts.Count];
            data.Positions = new Vector3[data.VertexCount];
            data.Normals = new Vector3[data.VertexCount];
            data.WeldedPositions = new Vector3[weldedCount];
            data.Triangles = new int[checked(data.TriangleCount * 3)];
            data.SplitOwners = new int[data.VertexCount];
            data.WeldedOwners = new int[weldedCount];
            data.TriangleOwners = new int[data.TriangleCount];
            data.Weld = new WeldMap
            {
                WeldedCount = weldedCount,
                OriginalToWelded = new int[data.VertexCount],
                WeldedToOriginal = new int[weldedCount][]
            };

            for (int owner = 0; owner < parts.Count; owner++)
            {
                var part = parts[owner];
                int splitOffset = data.OwnerSplitOffsets[owner];
                int weldedOffset = data.OwnerWeldedOffsets[owner];
                int triangleOffset = data.OwnerTriangleOffsets[owner];
                Matrix4x4 matrix = localToEdit[owner];
                Matrix4x4 normalMatrix = matrix.inverse.transpose;
                for (int i = 0; i < part.Positions.Length; i++)
                {
                    data.Positions[splitOffset + i] = matrix.MultiplyPoint3x4(part.Positions[i]);
                    if (part.Normals != null && i < part.Normals.Length)
                        data.Normals[splitOffset + i] = normalMatrix.MultiplyVector(part.Normals[i]).normalized;
                    data.SplitOwners[splitOffset + i] = owner;
                    data.Weld.OriginalToWelded[splitOffset + i] = weldedOffset + part.Weld.OriginalToWelded[i];
                }
                for (int w = 0; w < part.Weld.WeldedCount; w++)
                {
                    data.WeldedPositions[weldedOffset + w] = matrix.MultiplyPoint3x4(part.WeldedPositions[w]);
                    data.WeldedOwners[weldedOffset + w] = owner;
                    int[] originalCopies = part.Weld.WeldedToOriginal[w];
                    var copies = new int[originalCopies.Length];
                    for (int c = 0; c < copies.Length; c++) copies[c] = splitOffset + originalCopies[c];
                    data.Weld.WeldedToOriginal[weldedOffset + w] = copies;
                }
                for (int t = 0; t < part.Triangles.Length; t++)
                {
                    int vertex = part.Triangles[t];
                    if ((uint)vertex >= (uint)part.Positions.Length)
                        throw new ArgumentException($"Owner {owner} has an out-of-range triangle index.", nameof(parts));
                    data.Triangles[triangleOffset * 3 + t] = splitOffset + vertex;
                }
                for (int t = 0; t < part.Triangles.Length / 3; t++) data.TriangleOwners[triangleOffset + t] = owner;
            }
            data.ConcatenateAdjacency(parts, reuse);
            return data;
        }

        /// <summary>Read a mesh's current aggregate edit slice in that mesh's original local space.</summary>
        public Vector3[] ExtractOwnerWelded(int owner, Matrix4x4 editToLocal)
        {
            if (OwnerWeldedOffsets == null || owner < 0 || owner >= OwnerWeldedOffsets.Length - 1)
                throw new ArgumentOutOfRangeException(nameof(owner));
            int start = OwnerWeldedOffsets[owner];
            var positions = new Vector3[OwnerWeldedOffsets[owner + 1] - start];
            for (int w = 0; w < positions.Length; w++)
                positions[w] = editToLocal.MultiplyPoint3x4(WeldedPositions[start + w]);
            return positions;
        }

        /// <summary>Load only one owner's cursor projection, preserving every other owner's edits.</summary>
        public void LoadOwnerWelded(int owner, Vector3[] positionsLocal, Matrix4x4 localToEdit)
        {
            if (OwnerWeldedOffsets == null || owner < 0 || owner >= OwnerWeldedOffsets.Length - 1)
                throw new ArgumentOutOfRangeException(nameof(owner));
            int start = OwnerWeldedOffsets[owner];
            if (positionsLocal == null || positionsLocal.Length != OwnerWeldedOffsets[owner + 1] - start)
                throw new ArgumentException("The cursor projection must match its owner's welded count.", nameof(positionsLocal));
            for (int w = 0; w < positionsLocal.Length; w++)
            {
                Vector3 position = localToEdit.MultiplyPoint3x4(positionsLocal[w]);
                WeldedPositions[start + w] = position;
                foreach (int split in Weld.WeldedToOriginal[start + w]) Positions[split] = position;
                MarkDisplayVertexDirty(start + w);
            }
            // A position write, so the change counter that ProportionalEdit, the skinned
            // display and the GPU renderer already watch has to move with it.
            BumpMeshVersion();
            MarkBVHDirty();
        }
    }
}
