using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// ADD MISSING BONE GROUPS (the owner, 2026-11-25: "could be implemented without any problem ... a optional feature
    /// people can switch off"). With several meshes and the painted group synced by name, a Draw stroke over a mesh that
    /// has no group for the painted bone used to skip that mesh. With this on, the press gives such a mesh the group, so
    /// the stroke paints it too.
    ///
    /// | Rule | Why |
    /// |---|---|
    /// | Only when the mesh's skin already lists the bone: the same bone, else exactly one bone of that name | A bone the skin does not list would change the mesh's bones and bind poses, not only add a group. Several bones of one name (a mesh merged by AAO) cannot say which one is meant |
    /// | Only bone groups, only Draw, only with the painted group synced by name | Masks and custom groups have no bone to find; Smooth, Average and Restore cannot raise a group from zero; unsynced meshes each paint their own choice |
    /// | With Symmetry X on, the painted bone's partner too, where its group is missing | Otherwise the mirrored half paints nothing (page 49) |
    /// | Added at the press, before its undo step | The step holds the new group at zero, so Ctrl+Z takes the stroke's weights back off it |
    /// | Removed again at the release when the stroke left it empty | The brush only passed near the mesh, or never reached it: no empty rows left behind |
    /// | A new group takes the lock of its namesakes on the other meshes | A partner locked on the body stays locked on the shirt (the sync's lock rule, 2026-11-23) |
    ///
    /// A preference (EditorPrefs <see cref="Pref"/>), on by default; never stored in the project.
    /// </summary>
    internal static class MissingBoneGroups
    {
        internal const string Pref = "BMeshEditor_AddMissingBoneGroups";
        static bool? _enabled;

        /// <summary>The setting in force. Setting it changes this editor only (tests set it); <see cref="Choose"/> remembers the user's choice.</summary>
        internal static bool Enabled
        {
            get => _enabled ??= EditorPrefs.GetBool(Pref, true);
            set => _enabled = value;
        }

        /// <summary>The user's choice in Mesh Editor Settings: used now and remembered.</summary>
        internal static void Choose(bool value)
        {
            _enabled = value;
            EditorPrefs.SetBool(Pref, value);
        }

        static MeshEditorSession _session;
        static readonly List<(int Owner, VertexGroup Group)> Added = new List<(int, VertexGroup)>();

        /// <summary>Groups this press added and the stroke has not yet ended on.</summary>
        internal static bool Pending => Added.Count > 0;

        /// <summary>
        /// At a Draw press: give each mesh in reach that has no group for the painted bone that group, and with Symmetry X
        /// on, its partner's group where missing. <paramref name="onlyOwner"/> is the one mesh a press may start on ("Paint
        /// across meshes" off), or -1 for every mesh. Returns how many groups were added.
        /// </summary>
        internal static int AddAtPress(MeshEditorSession session, int onlyOwner)
        {
            Added.Clear();
            _session = null;   // held only while groups are pending, so an ended session is never kept (SessionEndReleaseTests)
            // One list paints a bone on every mesh that has it with or without sync (Docs/50); without One list the meshes
            // only follow the painted group when synced by name.
            bool oneList = session != null && session.UsesOneGroupList;
            if (!Enabled || session == null || !(session.SyncActiveGroupByName || oneList) || session.ActiveTool != EditorTool.WeightPaintDraw) return 0;
            if (!PaintedBone(session, out MeshEditOwner source, out VertexGroup painted)) return 0;
            Transform bone = source.Bones[painted.BoneIndex];
            // A bone of that name in another armature (the outfit's own Hips) only when the meshes follow by name.
            bool byName = session.SyncActiveGroupByName;

            foreach (MeshEditOwner owner in session.EditSet.Owners)
            {
                if (!owner.Editable || !owner.Visible || !(owner.Renderer is SkinnedMeshRenderer smr)) continue;
                if (onlyOwner >= 0 && owner.Id != onlyOwner) continue;
                // One list: only a mesh the last row click left with no group, never one that chose "No group" itself.
                if (owner.Groups.ActiveIndex < 0 && MeshEditorSession.FindGroupByNameOfKind(owner.Groups, painted.Name, null) < 0
                    && !HasGroupOfName(owner.Groups, painted.Name) && (!oneList || session.OneListLeftUnpainted(owner.Id)))
                {
                    VertexGroup group = Bind(session, owner, BoneIndexFor(owner, bone, painted.Name, byName));
                    if (group == null) continue;
                    owner.Groups.ActiveIndex = owner.Groups.Groups.IndexOf(group);
                }
                VertexGroup active = owner.Groups.ActiveGroup;
                if (active == null || active.Type != VertexGroupType.Bone || !session.SymmetryXEnabled) continue;
                if ((uint)active.BoneIndex >= (uint)owner.Bones.Length) continue;
                Transform partner = BonePairs.Cached(smr)?.Partner(owner.Bones[active.BoneIndex]);
                if (partner == null || partner == owner.Bones[active.BoneIndex]) continue;
                if (HasGroupOfName(owner.Groups, partner.name)) continue;
                Bind(session, owner, BoneIndexFor(owner, partner, partner.name, byName: false));
            }
            if (Added.Count > 0)
            {
                _session = session;
                session.MarkOverlayDirty();
            }
            return Added.Count;
        }

        /// <summary>
        /// The stroke ended (or was cancelled, or never started): take back the added groups it left empty, and say which
        /// stayed.
        /// </summary>
        internal static void AfterStroke(MeshEditorSession session)
        {
            if (Added.Count == 0) return;
            var kept = new List<string>();
            if (ReferenceEquals(session, _session) && session != null && session.EditSet != null)
            {
                foreach (var (ownerId, group) in Added)
                {
                    if ((uint)ownerId >= (uint)session.EditSet.Owners.Count) continue;
                    MeshEditOwner owner = session.EditSet.Owners[ownerId];
                    int index = owner.Groups.Groups.IndexOf(group);
                    if (index < 0) continue;
                    if (!owner.Groups.RemoveEmptyBoneGroup(index)) kept.Add($"{group.Name} on {owner.Renderer.name}");
                }
                session.MarkOverlayDirty();
                if (kept.Count > 0)
                    session.ReportSelectStatus(kept.Count == 1
                        ? $"Added the bone group {kept[0]}."
                        : $"Added {kept.Count} bone groups: {string.Join(", ", kept)}.");
            }
            Added.Clear();
            _session = null;
        }

        /// <summary>The painted bone: the focused mesh's painted group if it is an unlocked bone, else the first mesh's that is.</summary>
        static bool PaintedBone(MeshEditorSession session, out MeshEditOwner source, out VertexGroup painted)
        {
            source = null;
            painted = null;
            IReadOnlyList<MeshEditOwner> owners = session.EditSet.Owners;
            int focused = session.FocusedOwnerId;
            if ((uint)focused < (uint)owners.Count && IsPaintedBone(owners[focused])) source = owners[focused];
            for (int i = 0; source == null && i < owners.Count; i++)
                if (IsPaintedBone(owners[i])) source = owners[i];
            if (source == null) return false;
            painted = source.Groups.ActiveGroup;
            return true;

            static bool IsPaintedBone(MeshEditOwner owner)
            {
                VertexGroup g = owner.Groups?.ActiveGroup;
                return g != null && g.Type == VertexGroupType.Bone && !g.IsLocked
                    && (uint)g.BoneIndex < (uint)owner.Bones.Length && owner.Bones[g.BoneIndex] != null;
            }
        }

        /// <summary>
        /// The skin slot of <paramref name="bone"/> on this mesh: the same bone; else, with <paramref name="byName"/>, the
        /// one bone named <paramref name="name"/> in another armature (an outfit's own Hips for the avatar's Hips). -1 when
        /// neither, when several different bones share the name, and for a same-named bone of the same armature (Sio's two
        /// "tail" bones are two bones: measured 2026-11-26, Docs/50).
        /// </summary>
        internal static int BoneIndexFor(MeshEditOwner owner, Transform bone, string name, bool byName = true)
        {
            Transform[] bones = owner.Bones;
            int slots = Math.Min(bones.Length, owner.BindPoses.Length);
            for (int i = 0; i < slots; i++)
                if (bones[i] != null && bones[i] == bone) return i;
            if (!byName) return -1;
            int found = -1;
            for (int i = 0; i < slots; i++)
            {
                if (bones[i] == null || !string.Equals(bones[i].name, name, StringComparison.Ordinal)) continue;
                if (found >= 0 && bones[found] != bones[i]) return -1;
                if (found < 0) found = i;
            }
            if (found >= 0 && bone != null && owner.Renderer is SkinnedMeshRenderer smr)
            {
                Transform root = BoneAvatarRoot.Of(smr, out _);
                if (ArmatureOf(bones[found], root) == ArmatureOf(bone, root)) return -1;
            }
            return found;
        }

        /// <summary>The object directly under the avatar's root that holds <paramref name="t"/>: its armature, or an outfit placed under the avatar.</summary>
        internal static Transform ArmatureOf(Transform t, Transform root)
        {
            if (t == null) return null;
            while (t.parent != null && t.parent != root) t = t.parent;
            return t;
        }

        /// <summary>Whether the mesh has any bone or custom group of that exact name: one it has, ambiguous or not, is never added again.</summary>
        static bool HasGroupOfName(VertexGroupCollection groups, string name)
        {
            foreach (VertexGroup g in groups.Groups)
                if (g != null && g.Type != VertexGroupType.Mask && string.Equals(g.Name, name, StringComparison.Ordinal)) return true;
            return false;
        }

        static VertexGroup Bind(MeshEditorSession session, MeshEditOwner owner, int boneIndex)
        {
            if (boneIndex < 0) return null;
            // A group the mesh already has for that slot (under another name) is never added, so never taken back.
            foreach (VertexGroup existing in owner.Groups.Groups)
                if (existing.Type == VertexGroupType.Bone && existing.BoneIndex == boneIndex) return existing;
            VertexGroup group = session.EditSet.ResolveGroup(session.EditSet.BindBone(owner.Id, boneIndex));
            if (group == null) return null;
            group.IsLocked = NamesakeLocked(session, owner.Id, group.Name);
            Added.Add((owner.Id, group));
            return group;
        }

        static bool NamesakeLocked(MeshEditorSession session, int ownerId, string name)
        {
            foreach (MeshEditOwner other in session.EditSet.Owners)
            {
                if (other.Id == ownerId) continue;
                int match = MeshEditorSession.FindGroupByNameOfKind(other.Groups, name, null);
                if (match >= 0 && other.Groups.Groups[match].IsLocked) return true;
            }
            return false;
        }
    }
}
