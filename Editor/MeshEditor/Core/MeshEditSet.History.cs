using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BaviGeometry.Shapes;
using Unity.Collections;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    public sealed partial class MeshEditSet
    {
        public MeshEditSnapshot CaptureSnapshot(bool includeWeights = true) => CaptureSnapshot(includeWeights, null, null);

        /// <summary>The last entry's shrinking (MeshEditSnapshot.Compact): the next one runs after it.</summary>
        Task _lastCompaction;

        /// <summary>
        /// The set as it is now, copied whole (a memory copy: the cheapest a press can do), then shrunk on a
        /// worker (MeshEditSnapshot.Compact): the groups to their non-zero weights, and every array that
        /// equals <paramref name="positionsFrom"/>'s positions or <paramref name="weightsFrom"/>'s weights,
        /// skin and skin streams replaced by that entry's. Either may be null, or an entry of another set.
        /// </summary>
        internal MeshEditSnapshot CaptureSnapshot(bool includeWeights, MeshEditSnapshot positionsFrom, MeshEditSnapshot weightsFrom)
        {
            if (includeWeights) FlushSkinSync();
            if (positionsFrom != null && !ReferenceEquals(positionsFrom.Set, this)) positionsFrom = null;
            if (weightsFrom != null && (!ReferenceEquals(weightsFrom.Set, this) || !weightsFrom.IncludesWeights)) weightsFrom = null;
            var snapshot = new MeshEditSnapshot
            {
                Set = this,
                PositionsWelded = (Vector3[])Data.WeldedPositions.Clone(),
                Cursors = new ShapeCursor[_owners.Count]
            };
            if (includeWeights)
            {
                snapshot.GroupWeights = new Dictionary<OwnerGroupReference, MeshEditSnapshot.GroupCopy>();
                snapshot.BonesPerVertex = new byte[_owners.Count][];
                snapshot.SkinWeights = new BoneWeight1[_owners.Count][];
                snapshot.SkinDirty = new bool[_owners.Count];
                snapshot.SkinStreams = new SkinStreamCopy[_owners.Count];
            }
            foreach (var owner in _owners)
            {
                snapshot.Cursors[owner.Id] = owner.Shapes.Cursor;
                if (!includeWeights) continue;
                foreach (var group in owner.Groups.Groups)
                    snapshot.GroupWeights[GetGroupReference(owner.Id, group)] = MeshEditSnapshot.GroupCopy.Copy(group.Weights);
                using (var counts = owner.WorkingMesh.GetBonesPerVertex()) snapshot.BonesPerVertex[owner.Id] = counts.ToArray();
                using (var weights = owner.WorkingMesh.GetAllBoneWeights()) snapshot.SkinWeights[owner.Id] = weights.ToArray();
                snapshot.SkinDirty[owner.Id] = owner.SkinWeightsDirty;
                snapshot.SkinStreams[owner.Id] = SkinStreamCopy.Capture(owner.WorkingMesh);
            }
            _lastCompaction = snapshot.Compact(_lastCompaction, positionsFrom, weightsFrom);
            return snapshot;
        }

        public bool CanRestoreSnapshot(MeshEditSnapshot snapshot)
        {
            if (snapshot == null || !ReferenceEquals(snapshot.Set, this) || Data == null ||
                snapshot.PositionsWelded.Length != Data.Weld.WeldedCount || snapshot.Cursors.Length != _owners.Count) return false;
            foreach (var owner in _owners)
                if (snapshot.Cursors[owner.Id].IsChannel && owner.Shapes.FindById(snapshot.Cursors[owner.Id].Id) == null) return false;
            return true;
        }

        /// <summary>Switch to all recorded destinations before capturing the inverse history entry.</summary>
        public void PrepareSnapshotRestore(MeshEditSnapshot snapshot)
        {
            if (!CanRestoreSnapshot(snapshot)) throw new InvalidOperationException("The history destinations no longer exist in this editing set.");
            CaptureAllCursors();
            foreach (var owner in _owners)
            {
                if (owner.Shapes.Cursor != snapshot.Cursors[owner.Id])
                {
                    owner.Shapes.Cursor = snapshot.Cursors[owner.Id];
                    LoadCursor(owner.Id);
                }
                // The per-mesh edit box is a view setting, not an edit: undo leaves it alone.
            }
        }

        /// <summary>Restore positions and weights, without changing shape/group structure or previews.</summary>
        public void RestoreSnapshot(MeshEditSnapshot snapshot)
        {
            PrepareSnapshotRestore(snapshot);
            Array.Copy(snapshot.PositionsWelded, Data.WeldedPositions, snapshot.PositionsWelded.Length);
            Data.ApplyToMeshRaw(null);
            Data.MarkBVHDirty();
            CaptureAllCursors();
            if (!snapshot.IncludesWeights) return;
            foreach (var item in snapshot.GroupWeights)
            {
                var group = ResolveGroup(item.Key);
                if (group == null || group.Weights.Length != item.Value.Length) continue;
                item.Value.WriteTo(group.Weights);
                _owners[item.Key.OwnerId].Groups.IsDirty = true;
            }
            foreach (var owner in _owners)
            {
                // Preserve the exact skin payload, including >4 influences. Weight undo must
                // not re-project an untouched mesh through the editor's top-four paint policy.
                if (!SkinPayloadMatches(owner.WorkingMesh, snapshot.BonesPerVertex[owner.Id], snapshot.SkinWeights[owner.Id]))
                {
                    byte[] restoredCounts = snapshot.BonesPerVertex[owner.Id].Length == 0
                        ? new byte[owner.WorkingMesh.vertexCount] : snapshot.BonesPerVertex[owner.Id];
                    // Unity 2022 can report an unsupported vertex-format conversion when a
                    // legacy four-weight read precedes restoring a wider influence layout.
                    // Rebuild this projection from its source layout, retaining the working
                    // mesh's instance identity for renderers, locks and existing tool handles.
                    Mesh restored = UnityEngine.Object.Instantiate(owner.SourceMesh);
                    try
                    {
                        using (var counts = new NativeArray<byte>(restoredCounts, Allocator.Temp))
                        using (var weights = new NativeArray<BoneWeight1>(snapshot.SkinWeights[owner.Id], Allocator.Temp))
                            restored.SetBoneWeights(counts, weights);
                        ShapeMeshProjection.ApplyBasis(owner.Shapes, restored);
                        ShapeMeshProjection.SyncFrames(owner.Shapes, restored);
                        restored.name = owner.WorkingMesh.name;
                        EditorUtility.CopySerialized(restored, owner.WorkingMesh);
                        owner.CompositeOnMesh = false;   // the restored mesh holds plain positions
                        owner.ForgetUpload();            // S3: and not the scatter's last upload
                    }
                    finally { UnityEngine.Object.DestroyImmediate(restored); }
                }
                // SetBoneWeights renormalises a four-influence skin by an ulp (Docs/24's spike): where
                // the skin streams were kept as bytes, they go back as they were, bit for bit.
                snapshot.SkinStreams?[owner.Id]?.TryRestore(owner.WorkingMesh);
                owner.SkinWeightsDirty = snapshot.SkinDirty[owner.Id];
                if (_displayProviders.TryGetValue(owner.Id, out var provider)) provider.InvalidateBoneWeights();
            }
            Data.ApplyToMeshRaw(null);
        }

        static bool SkinPayloadMatches(Mesh mesh, byte[] expectedCounts, BoneWeight1[] expectedWeights)
        {
            using (var counts = mesh.GetBonesPerVertex())
            using (var weights = mesh.GetAllBoneWeights())
            {
                if (counts.Length != expectedCounts.Length || weights.Length != expectedWeights.Length) return false;
                for (int i = 0; i < counts.Length; i++) if (counts[i] != expectedCounts[i]) return false;
                for (int i = 0; i < weights.Length; i++)
                    if (weights[i].boneIndex != expectedWeights[i].boneIndex || weights[i].weight != expectedWeights[i].weight) return false;
                return true;
            }
        }

        /// <summary>
        /// The bone-weight revert of the exit review: the working mesh's skin as last written. Reads
        /// the saved version in the session's topology when an operation followed the save
        /// (<see cref="MeshEditOwner.SavedPayload"/>), else the saved version, else the topology
        /// base: never a mesh with other triangles, which would bring deleted faces back.
        /// </summary>
        internal void RestoreSavedSkinPayload(int ownerId)
        {
            var owner = _owners[ownerId];
            Mesh payload = owner.SavedPayload != null ? owner.SavedPayload : owner.SavedMesh != null ? owner.SavedMesh : owner.SourceMesh;
            Mesh restored = UnityEngine.Object.Instantiate(payload);
            try
            {
                ShapeMeshProjection.ApplyBasis(owner.Shapes, restored);
                ShapeMeshProjection.SyncFrames(owner.Shapes, restored);
                restored.name = owner.WorkingMesh.name;
                EditorUtility.CopySerialized(restored, owner.WorkingMesh);
                owner.CompositeOnMesh = false;   // the restored mesh holds plain positions
                owner.ForgetUpload();            // S3: and not the scatter's last upload
            }
            finally { UnityEngine.Object.DestroyImmediate(restored); }
            owner.SkinWeightsDirty = false;
            if (_displayProviders.TryGetValue(ownerId, out var provider)) provider.InvalidateBoneWeights();
        }
    }
}
