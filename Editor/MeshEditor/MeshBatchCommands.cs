using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.Shapes;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// What the window's command bar applies to several meshes of a session at once: a new
    /// shape, mask or bone group under one name, a new name for each mesh's selected shape, the
    /// removal of each mesh's selected mask, and a bone-weight reset.
    ///
    /// Every operation has a check that says, per mesh, why it cannot apply (null when it can),
    /// so the window can show it before anything happens. Apply runs each mesh in its own view,
    /// skips the meshes the check refuses, and returns the ids it changed. Nothing is written to
    /// disk; the exit review lists the results as it does for single-mesh edits.
    /// </summary>
    public static class MeshBatchCommands
    {
        /// <summary>Names cannot be empty or only spaces.</summary>
        public static bool IsUsableName(string name) => !string.IsNullOrWhiteSpace(name);

        // ── New shape ──

        public static string CheckNewShape(MeshEditOwner owner, string name)
        {
            if (!IsUsableName(name)) return null;
            return owner.Shapes.ContainsName(name.Trim()) ? "has this name" : null;
        }

        /// <summary>An empty shape on each mesh, which also becomes that mesh's edit target.</summary>
        public static List<int> AddShape(MeshEditorSession session, IEnumerable<int> ownerIds, string name)
        {
            var changed = new List<int>();
            if (!IsUsableName(name)) return changed;
            name = name.Trim();
            foreach (int id in ownerIds)
            {
                var owner = Owner(session, id);
                if (owner == null || CheckNewShape(owner, name) != null) continue;
                session.RunForOwner(id, () => session.CreateEmptyBlendShape(name));
                changed.Add(id);
            }
            if (changed.Count > 0) Debug.Log($"[Mesh Editor] Added shape '{name}' to {changed.Count} mesh(es).");
            return changed;
        }

        // ── New mask ──

        public static string CheckNewMask(MeshEditOwner owner, string name)
        {
            if (!IsUsableName(name)) return null;
            string trimmed = name.Trim();
            foreach (var group in owner.Groups.Groups)
                if (group.Name == trimmed) return "has this name";
            return null;
        }

        /// <summary>An empty mask on each mesh, which becomes its tool mask and painted group.</summary>
        public static List<int> AddMask(MeshEditorSession session, IEnumerable<int> ownerIds, string name)
        {
            var changed = new List<int>();
            if (!IsUsableName(name)) return changed;
            name = name.Trim();
            foreach (int id in ownerIds)
            {
                var owner = Owner(session, id);
                if (owner == null || CheckNewMask(owner, name) != null) continue;
                session.RunForOwner(id, () =>
                {
                    session.VertexGroups.AddMaskGroup(name, session.EditData.Weld.WeldedCount);
                    session.ToolMaskIndex = session.VertexGroups.Groups.Count - 1;
                });
                session.SetActiveGroup(id, owner.Groups.Groups.Count - 1);
                changed.Add(id);
            }
            if (changed.Count > 0)
            {
                session.MarkOverlayDirty();
                Debug.Log($"[Mesh Editor] Added mask '{name}' to {changed.Count} mesh(es).");
            }
            return changed;
        }

        // ── Bone group ──

        /// <summary>
        /// Bone names that at least one skinned mesh has without a group yet, in the order the
        /// meshes list them. These are the bones a new bone group can bind.
        /// </summary>
        public static List<string> UnboundBoneNames(MeshEditorSession session)
        {
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var owner in session.EditSet.Owners)
            {
                if (!(owner.Renderer is SkinnedMeshRenderer)) continue;
                for (int bone = 0; bone < owner.Bones.Length; bone++)
                {
                    if (!CanBind(owner, bone) || IsBound(owner, bone)) continue;
                    string name = owner.Bones[bone].name;
                    if (seen.Add(name)) names.Add(name);
                }
            }
            return names;
        }

        public static string CheckNewBoneGroup(MeshEditOwner owner, string boneName)
        {
            if (!(owner.Renderer is SkinnedMeshRenderer)) return "not skinned";
            if (!IsUsableName(boneName)) return null;
            bool found = false;
            for (int bone = 0; bone < owner.Bones.Length; bone++)
            {
                if (!CanBind(owner, bone) || owner.Bones[bone].name != boneName) continue;
                if (!IsBound(owner, bone)) return null;
                found = true;
            }
            return found ? "has one" : "no such bone";
        }

        /// <summary>A group for the named bone on each mesh, which becomes its painted group.</summary>
        public static List<int> AddBoneGroup(MeshEditorSession session, IEnumerable<int> ownerIds, string boneName)
        {
            var changed = new List<int>();
            if (!IsUsableName(boneName)) return changed;
            foreach (int id in ownerIds)
            {
                var owner = Owner(session, id);
                if (owner == null || CheckNewBoneGroup(owner, boneName) != null) continue;
                int bone = -1;
                for (int i = 0; i < owner.Bones.Length && bone < 0; i++)
                    if (CanBind(owner, i) && !IsBound(owner, i) && owner.Bones[i].name == boneName) bone = i;
                var group = session.EditSet.ResolveGroup(session.EditSet.BindBone(id, bone));
                session.SetActiveGroup(id, owner.Groups.Groups.IndexOf(group));
                changed.Add(id);
            }
            if (changed.Count > 0)
            {
                session.MarkOverlayDirty();
                Debug.Log($"[Mesh Editor] Added bone group '{boneName}' to {changed.Count} mesh(es).");
            }
            return changed;
        }

        static bool CanBind(MeshEditOwner owner, int bone) =>
            bone < owner.Bones.Length && bone < owner.BindPoses.Length && owner.Bones[bone] != null;

        static bool IsBound(MeshEditOwner owner, int bone)
        {
            foreach (var group in owner.Groups.Groups)
                if (group.Type == VertexGroupType.Bone && group.BoneIndex == bone) return true;
            return false;
        }

        // ── Rename selected shapes ──

        /// <summary>The name of the mesh's edit target, or null on Basis.</summary>
        public static string SelectedShapeName(MeshEditOwner owner)
        {
            ShapeCursor cursor = owner.Shapes.Cursor;
            return cursor.IsChannel ? owner.Shapes.FindById(cursor.Id)?.Name : null;
        }

        public static string CheckRenameShape(MeshEditOwner owner, string newName)
        {
            string current = SelectedShapeName(owner);
            if (current == null) return "on Basis";
            if (!IsUsableName(newName)) return null;
            string trimmed = newName.Trim();
            if (trimmed == current) return null;
            return owner.Shapes.ContainsName(trimmed) ? "name taken" : null;
        }

        /// <summary>True when the mesh's edit target already has this name, so renaming changes nothing.</summary>
        public static bool RenameKeepsName(MeshEditOwner owner, string newName) =>
            IsUsableName(newName) && SelectedShapeName(owner) == newName.Trim();

        /// <summary>Gives each mesh's edit target the new name. Unsaved sculpt stays with it.</summary>
        public static List<int> RenameSelectedShapes(MeshEditorSession session, IEnumerable<int> ownerIds, string newName)
        {
            var changed = new List<int>();
            if (!IsUsableName(newName)) return changed;
            newName = newName.Trim();
            foreach (int id in ownerIds)
            {
                var owner = Owner(session, id);
                if (owner == null || CheckRenameShape(owner, newName) != null || RenameKeepsName(owner, newName)) continue;
                ShapeId shape = owner.Shapes.Cursor.Id;
                bool renamed = false;
                session.RunForOwner(id, () => renamed = ShapeEditing.Rename(session, shape, newName));
                if (renamed) changed.Add(id);
            }
            return changed;
        }

        // ── Delete selected masks ──

        /// <summary>The mask selected in the mesh's Masks list (its tool mask), or -1.</summary>
        public static int SelectedMaskIndex(MeshEditOwner owner)
        {
            int index = owner.ToolMaskIndex;
            return index >= 0 && index < owner.Groups.Groups.Count && owner.Groups.Groups[index].Type == VertexGroupType.Mask
                ? index : -1;
        }

        public static string CheckDeleteMask(MeshEditOwner owner, string unused) =>
            SelectedMaskIndex(owner) < 0 ? "no mask selected" : null;

        public static List<int> DeleteSelectedMasks(MeshEditorSession session, IEnumerable<int> ownerIds)
        {
            var changed = new List<int>();
            foreach (int id in ownerIds)
            {
                var owner = Owner(session, id);
                if (owner == null) continue;
                int index = SelectedMaskIndex(owner);
                if (index < 0) continue;
                bool removed = false;
                session.RunForOwner(id, () => removed = RemoveMask(session, index));
                if (removed) changed.Add(id);
            }
            if (changed.Count > 0) session.MarkOverlayDirty();
            return changed;
        }

        /// <summary>
        /// Removes a mask or custom group of the mesh in view and keeps its tool, operations,
        /// mixer and preview masks pointing at the same groups.
        /// </summary>
        internal static bool RemoveMask(MeshEditorSession session, int index)
        {
            var groups = session.VertexGroups;
            if (groups == null || index < 0 || index >= groups.Groups.Count) return false;
            string name = groups.Groups[index].Name;
            if (!groups.RemoveGroup(index)) return false;
            AdjustMaskIndicesAfterRemoval(session, index);
            Debug.Log($"[Mesh Editor] Removed group '{name}' from {(session.ActiveRenderer != null ? session.ActiveRenderer.name : "a mesh")}.");
            return true;
        }

        /// <summary>
        /// After removing the group at <paramref name="removedIndex"/>, the mask roles of the mesh
        /// in view still point at the same groups, or at none when theirs was removed.
        /// </summary>
        internal static void AdjustMaskIndicesAfterRemoval(MeshEditorSession session, int removedIndex)
        {
            session.ToolMaskIndex = AdjustIndexAfterRemoval(session.ToolMaskIndex, removedIndex);
            session.MaskGroupIndex = AdjustIndexAfterRemoval(session.MaskGroupIndex, removedIndex);
            session.MixerMaskGroupIndex = AdjustIndexAfterRemoval(session.MixerMaskGroupIndex, removedIndex);
            session.SetMaskPreview(AdjustIndexAfterRemoval(session.MaskPreviewGroupIndex, removedIndex));
        }

        static int AdjustIndexAfterRemoval(int index, int removedIndex)
        {
            if (index < 0) return index;
            if (index == removedIndex) return -1;
            return index > removedIndex ? index - 1 : index;
        }

        // ── Reset bone weights ──

        public static string CheckResetBones(MeshEditOwner owner, string unused) =>
            owner.Renderer is SkinnedMeshRenderer ? null : "not skinned";

        /// <summary>
        /// Replaces each mesh's bone groups with the weights its source mesh has, as one undo
        /// step. The tool and operations masks keep their groups by name.
        /// </summary>
        public static List<int> ResetBoneWeights(MeshEditorSession session, IEnumerable<int> ownerIds)
        {
            var targets = new List<int>();
            foreach (int id in ownerIds)
            {
                var owner = Owner(session, id);
                if (owner != null && CheckResetBones(owner, null) == null) targets.Add(id);
            }
            if (targets.Count == 0) return targets;
            session.RecordUndo("Reset Bone Weights");
            foreach (int id in targets)
                session.RunForOwner(id, () => ResetBoneGroupsInView(session));
            session.FlushOwnerSkinSync();
            session.InvalidateToolMaskCache();
            session.MarkOverlayDirty();
            Debug.Log($"[Mesh Editor] Reset the bone weights of {targets.Count} mesh(es) to their source mesh.");
            return targets;
        }

        static void ResetBoneGroupsInView(MeshEditorSession session)
        {
            var groups = session.VertexGroups;
            if (!(session.ActiveRenderer is SkinnedMeshRenderer renderer) || groups == null) return;
            string toolMask = NameAt(groups, session.ToolMaskIndex);
            string operationsMask = NameAt(groups, session.MaskGroupIndex);
            // The topology base: the file's skin in the session's topology. The origin asset would
            // misalign once a topology operation changed the vertices (Docs/24).
            groups.PopulateBoneGroups(session.TopologyBase, renderer, session.EditData.Weld);
            session.CommitBoneWeightChanges();
            session.ToolMaskIndex = IndexOfName(groups, toolMask);
            session.MaskGroupIndex = IndexOfName(groups, operationsMask);
        }

        static string NameAt(VertexGroupCollection groups, int index) =>
            index >= 0 && index < groups.Groups.Count ? groups.Groups[index].Name : null;

        static int IndexOfName(VertexGroupCollection groups, string name)
        {
            if (string.IsNullOrEmpty(name)) return -1;
            for (int i = 0; i < groups.Groups.Count; i++)
                if (groups.Groups[i].Name == name) return i;
            return -1;
        }

        static MeshEditOwner Owner(MeshEditorSession session, int id) =>
            session != null && id >= 0 && id < session.EditSet.Owners.Count ? session.EditSet.Owners[id] : null;
    }
}
