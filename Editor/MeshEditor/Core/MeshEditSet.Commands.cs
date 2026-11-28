using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.Shapes;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    public sealed partial class MeshEditSet
    {
        public OwnerGroupReference GetGroupReference(int ownerId, VertexGroup group)
        {
            var owner = _owners[ownerId];
            if (group == null || !owner.Groups.Groups.Contains(group))
                throw new ArgumentException("The group does not belong to this mesh.", nameof(group));
            if (group.Type == VertexGroupType.Bone)
                return new OwnerGroupReference(ownerId, group.BoneIndex, Guid.Empty);
            if (!owner.GroupIds.TryGetValue(group, out var id)) owner.GroupIds.Add(group, id = Guid.NewGuid());
            return new OwnerGroupReference(ownerId, -1, id);
        }

        public VertexGroup ResolveGroup(OwnerGroupReference reference)
        {
            if (!reference.IsValid || (uint)reference.OwnerId >= (uint)_owners.Count) return null;
            var owner = _owners[reference.OwnerId];
            foreach (var group in owner.Groups.Groups)
            {
                if (reference.BoneIndex >= 0)
                {
                    if (group.Type == VertexGroupType.Bone && group.BoneIndex == reference.BoneIndex) return group;
                }
                else if (group.Type != VertexGroupType.Bone && owner.GroupIds.TryGetValue(group, out var id) && id == reference.GroupId)
                    return group;
            }
            return null;
        }

        public OwnerGroupReference BindBone(int ownerId, int boneIndex)
        {
            var owner = _owners[ownerId];
            if (!(owner.Renderer is SkinnedMeshRenderer) || (uint)boneIndex >= (uint)owner.Bones.Length ||
                boneIndex >= owner.BindPoses.Length || owner.Bones[boneIndex] == null)
                throw new ArgumentException("The bone has no valid binding on this mesh.", nameof(boneIndex));
            foreach (var group in owner.Groups.Groups)
                if (group.Type == VertexGroupType.Bone && group.BoneIndex == boneIndex) return GetGroupReference(ownerId, group);
            var added = new VertexGroup(owner.Bones[boneIndex].name, VertexGroupType.Bone, owner.LocalData.Weld.WeldedCount)
                { BoneIndex = boneIndex };
            owner.Groups.Groups.Add(added);
            return GetGroupReference(ownerId, added);
        }

        public T RunShapeCommand<T>(int ownerId, Func<ShapeDocument, T> command, bool reloadCursor = true)
        {
            if (command == null) throw new ArgumentNullException(nameof(command));
            var owner = _owners[ownerId];
            CaptureCursor(ownerId);
            T result = command(owner.Shapes);
            RefreshOwnerShapes(ownerId, reloadCursor);
            return result;
        }

        public void RefreshOwnerShapes(int ownerId, bool reloadCursor = true)
        {
            var owner = _owners[ownerId];
            if (owner.Shapes.Cursor.IsChannel && owner.Shapes.FindById(owner.Shapes.Cursor.Id) == null)
                owner.Shapes.Cursor = ShapeCursor.Basis;
            ShapeMeshProjection.SyncFrames(owner.Shapes, owner.WorkingMesh);
            if (reloadCursor) LoadCursor(ownerId);
            // Remove only stale preview references. Renames/reorders keep their own slider state.
            var stale = new List<ShapeId>();
            foreach (var item in owner.Preview)
                if (owner.Shapes.FindById(item.Key) == null) stale.Add(item.Key);
            foreach (var id in stale) owner.Preview.Remove(id);
            foreach (var shape in owner.Shapes.Channels)
                if (!owner.Preview.ContainsKey(shape.Id)) owner.Preview.Add(shape.Id, new ShapePreviewState());
        }

        /// <summary>
        /// Route an aggregate selection to one explicit group binding per owner. Names never
        /// choose a destination. Masks and normalization run in each owner's local index space.
        /// </summary>
        public int AssignGroupWeights(IEnumerable<OwnerGroupReference> targets, IEnumerable<int> vertices,
            float value, bool normalize = true) => AssignGroupWeights(targets, vertices, value, normalize, out _);

        /// <summary>
        /// As above; <paramref name="kept"/> counts the vertices normalizing kept at their weight because no other unlocked
        /// bone holds weight there to take the rest (Docs/51). Only a vertex whose weight really changed is counted.
        /// </summary>
        public int AssignGroupWeights(IEnumerable<OwnerGroupReference> targets, IEnumerable<int> vertices,
            float value, bool normalize, out int kept)
        {
            kept = 0;
            if (targets == null || vertices == null) throw new ArgumentNullException();
            if (float.IsNaN(value) || float.IsInfinity(value)) throw new ArgumentException("Weight must be finite.", nameof(value));
            var bindings = new Dictionary<int, (MeshEditOwner owner, VertexGroup group)>();
            foreach (var target in targets)
            {
                var group = ResolveGroup(target);
                if (group == null) throw new ArgumentException("A weight destination no longer exists.", nameof(targets));
                if (bindings.ContainsKey(target.OwnerId)) throw new ArgumentException("Choose one weight destination per mesh.", nameof(targets));
                var owner = _owners[target.OwnerId];
                if (group.Weights == null || group.Weights.Length != owner.LocalData.Weld.WeldedCount)
                    throw new InvalidOperationException("Group length does not match its owner.");
                if (group.Type == VertexGroupType.Bone && (!(owner.Renderer is SkinnedMeshRenderer) ||
                    group.BoneIndex < 0 || group.BoneIndex >= owner.Bones.Length || group.BoneIndex >= owner.BindPoses.Length))
                    throw new InvalidOperationException("The bone destination has no valid renderer binding.");
                bindings.Add(target.OwnerId, (owner, group));
            }
            var selected = new HashSet<int>(vertices);
            foreach (int w in selected)
                if ((uint)w >= (uint)Data.Weld.WeldedCount) throw new ArgumentOutOfRangeException(nameof(vertices));
            int changed = 0;
            foreach (var binding in bindings.Values)
            {
                var owner = binding.owner;
                var group = binding.group;
                if (group.IsLocked) continue;
                var locked = new List<VertexGroup>();
                var unlocked = new List<VertexGroup>();
                if (group.Type == VertexGroupType.Bone && normalize)
                    foreach (var candidate in owner.Groups.Groups)
                        if (candidate.Type == VertexGroupType.Bone) (candidate.IsLocked ? locked : unlocked).Add(candidate);
                bool ownerChanged = false;
                foreach (int w in selected)
                {
                    if (Data.WeldedOwners[w] != owner.Id || !CanEditVertex(w)) continue;
                    int local = w - Data.OwnerWeldedOffsets[owner.Id];
                    float mask = MaskWeight(owner, owner.WeightOperationMaskIndex, local);
                    float before = group.Weights[local];
                    float weight = Mathf.Lerp(before, Mathf.Clamp01(value), mask);
                    if (weight == before) continue;
                    group.Weights[local] = weight;
                    if (group.Type == VertexGroupType.Bone && normalize
                        && VertexGroupCollection.NormalizeBoneWeightsAtVertex(local, locked, unlocked, group)
                        && group.Weights[local] == before)
                    {
                        // Back where it was, and nothing else moved: no other bone to give the weight to.
                        kept++;
                        continue;
                    }
                    changed++;
                    ownerChanged = true;
                }
                if (!ownerChanged) continue;
                owner.Groups.IsDirty = true;
                if (group.Type == VertexGroupType.Bone) MarkSkinWeightsChanged(owner.Id);
            }
            return changed;
        }
    }
}
