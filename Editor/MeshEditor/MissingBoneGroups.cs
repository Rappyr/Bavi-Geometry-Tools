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
    /// | Only bone groups; the painted group onto other meshes only when synced by name (or with One list) | Masks and custom groups have no bone to find; unsynced meshes each paint their own choice |
    /// | Every weight tool: Draw, Smooth, Average, Smooth All, Restore, Gradient, Line and Flood Fill (2026-11-29, the owner: it "doesn't work for all of the other paint tools") | A mesh with no painted group runs no tool at all, so its mirrored half and Restore's every-bone pass were skipped too: on the LawlessLocker's leg straps (two meshes, each weighted to its own leg) every tool but Draw painted one strap only, the one holding the selected group. Smooth, Average and Restore never raise the added group from zero; it lets the mesh run, and goes again at the end |
    /// | With Symmetry X on, the painted bone's partner too, where its group is missing; on one mesh as on several (2026-11-29: one mesh never added it) | Otherwise the mirrored half paints nothing (page 49) |
    /// | Added at the press, before its undo step; that step also records the groups the stroke kept (2026-11-29, the owner: the added group "isn't recorded in Undo/Redo") | Ctrl+Z takes the stroke's weights back and removes the groups it added; Ctrl+Y adds them again with the weights (MeshEditorSession.NoteGroupsAddedByStep) |
    /// | Removed again at the end of the stroke or fill when it left them empty, without marking the mesh changed | The brush only passed near the mesh, or never reached it: no empty rows left behind, and a mesh the stroke never reached is not marked unsaved (2026-11-29: every mesh without the painted group was) |
    /// | A new group takes the lock of its namesakes on the other meshes | A partner locked on the body stays locked on the shirt (the sync's lock rule, 2026-11-23) |
    /// | Average All adds, during the stroke too, the bones the average of every mesh under the brush holds where a mesh lacks them (PooledAverages, <see cref="AddDuringStroke"/>; 2026-11-29) | A strap over the body takes the body's blend; a group added on a drag is after the undo step's snapshot, so Ctrl+Z zeroes and removes it (MeshEditorSession.ApplyHistoryEntry) |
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
        // The newest undo step before the press, and the step the stroke's own tool recorded (StepRecorded): the kept
        // groups go on that step, else on the first step after the mark.
        static long _undoMark, _stepSerial = long.MinValue;

        /// <summary>
        /// A press armed the list and its stroke has not yet ended: groups it added wait to be settled, or a group may still be
        /// added during the stroke (<see cref="AddDuringStroke"/>). Armed at every press of a weight tool, so a group first
        /// added on a drag goes on the stroke's own undo step.
        /// </summary>
        internal static bool Pending => Added.Count > 0 || _session != null;

        /// <summary>Groups this stroke added and has not settled yet.</summary>
        internal static bool HasAdded => Added.Count > 0;

        /// <summary>The tools that add a missing group at their press: every weight tool (2026-11-29; until then Draw only).</summary>
        internal static bool AddsFor(EditorTool tool) => MeshEditorSceneViewHandler.IsWeightPaintTool(tool);

        /// <summary>
        /// At the press of a weight tool: give each mesh that has no group for the painted bone that group, and with
        /// Symmetry X on, each mesh's painted bone its partner's group where missing. <paramref name="onlyOwner"/> is the one
        /// mesh a press may start on ("Paint across meshes" off), or -1 for every mesh. Returns how many groups were added.
        /// </summary>
        internal static int AddAtPress(MeshEditorSession session, int onlyOwner)
        {
            // A list still pending (a line left open when another tool was picked from the menu) is settled, never lost.
            if (Pending) AfterStroke(session);
            Added.Clear();
            _stepSerial = long.MinValue;
            _session = null;   // held only while a stroke is armed, so an ended session is never kept (SessionEndReleaseTests)
            if (!Enabled || session == null || !AddsFor(session.ActiveTool)) return 0;
            _session = session;
            _undoMark = session.LatestUndoSerial;
            // One list paints a bone on every mesh that has it with or without sync (Docs/50); without One list the meshes
            // only follow the painted group when synced by name. The partner below is each mesh's own and needs neither.
            bool oneList = session.UsesOneGroupList;
            Transform bone = null;
            VertexGroup painted = null;
            if ((session.SyncActiveGroupByName || oneList) && PaintedBone(session, out MeshEditOwner source, out painted))
                bone = source.Bones[painted.BoneIndex];
            // A bone of that name in another armature (the outfit's own Hips) only when the meshes follow by name.
            bool byName = session.SyncActiveGroupByName;

            foreach (MeshEditOwner owner in session.EditSet.Owners)
            {
                if (!owner.Editable || !owner.Visible || !(owner.Renderer is SkinnedMeshRenderer smr)) continue;
                if (onlyOwner >= 0 && owner.Id != onlyOwner) continue;
                // One list: only a mesh the last row click left with no group, never one that chose "No group" itself.
                if (bone != null && owner.Groups.ActiveIndex < 0 && MeshEditorSession.FindGroupByNameOfKind(owner.Groups, painted.Name, null) < 0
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
                // A partner locked on the other meshes is not added: added locked, the mirror would paint the painted bone
                // itself on the far side (MirrorGroupIndex's locked-partner rule); missing, it paints nothing, as before.
                if (NamesakeLocked(session, owner.Id, partner.name)) continue;
                Bind(session, owner, BoneIndexFor(owner, partner, partner.name, byName: false));
            }
            if (Added.Count > 0) session.MarkOverlayDirty();
            return Added.Count;
        }

        /// <summary>
        /// During a stroke the press armed (Average All, PooledAverages.AddMissing): give <paramref name="owner"/> the group
        /// of its skin slot <paramref name="boneIndex"/>, unless that bone's group is locked on the other meshes (a locked
        /// group is never written). Returns the group added, or null. Called by the dispatcher before the mesh views open.
        /// </summary>
        internal static VertexGroup AddDuringStroke(MeshEditorSession session, MeshEditOwner owner, int boneIndex)
        {
            if (!Enabled || session == null || owner == null || !ReferenceEquals(session, _session)) return null;
            if ((uint)boneIndex >= (uint)owner.Bones.Length || boneIndex >= owner.BindPoses.Length || owner.Bones[boneIndex] == null) return null;
            if (NamesakeLocked(session, owner.Id, owner.Bones[boneIndex].name)) return null;
            int before = Added.Count;
            VertexGroup group = Bind(session, owner, boneIndex);
            if (Added.Count == before) return null;   // the slot had a group already (under another name)
            session.MarkOverlayDirty();
            return group;
        }

        /// <summary>
        /// The stroke or fill ended (or was cancelled, or never started): take back the added groups it left empty, and say
        /// which stayed. The kept ones go on the undo step the stroke recorded, so Ctrl+Z removes them and Ctrl+Y adds them
        /// again.
        /// </summary>
        internal static void AfterStroke(MeshEditorSession session)
        {
            if (!Pending) return;
            var kept = new List<string>();
            var keptBones = new List<(int OwnerId, int BoneIndex)>();
            if (Added.Count > 0 && ReferenceEquals(session, _session) && session != null && session.EditSet != null)
            {
                foreach (var (ownerId, group) in Added)
                {
                    if ((uint)ownerId >= (uint)session.EditSet.Owners.Count) continue;
                    MeshEditOwner owner = session.EditSet.Owners[ownerId];
                    int index = owner.Groups.Groups.IndexOf(group);
                    if (index < 0) continue;
                    if (owner.Groups.RemoveEmptyBoneGroup(index, markUnsaved: false)) continue;
                    kept.Add($"{group.Name} on {owner.Renderer.name}");
                    keptBones.Add((ownerId, group.BoneIndex));
                }
                if (keptBones.Count > 0) session.NoteGroupsAddedByStep(_undoMark, _stepSerial, keptBones);
                session.MarkOverlayDirty();
                if (kept.Count > 0)
                    session.ReportSelectStatus(kept.Count == 1
                        ? $"Added the bone group {kept[0]}."
                        : $"Added {kept.Count} bone groups: {string.Join(", ", kept)}.");
            }
            Added.Clear();
            _stepSerial = long.MinValue;
            _session = null;
        }

        /// <summary>
        /// A weight tool recorded undo step <paramref name="serial"/> in its own event (several meshes: inside the
        /// dispatcher's event; one mesh: MeshEditorSceneViewHandler.InSingleMeshWeightTool). The first one after a press
        /// that added groups is the stroke's own step, where they go.
        /// </summary>
        internal static void StepRecorded(MeshEditorSession session, long serial)
        {
            if (_session != null && ReferenceEquals(session, _session) && _stepSerial == long.MinValue) _stepSerial = serial;
        }

        /// <summary>
        /// Redo of a step that added a group (<see cref="MeshEditorSession.NoteGroupsAddedByStep"/>): bone slot
        /// <paramref name="boneIndex"/> of the mesh gets its group again, before the step's weights are written. It takes its
        /// namesakes' lock, and a mesh left with no painted group paints it again when another mesh paints that name, as the
        /// stroke left it. Null when the skin no longer lists the bone.
        /// </summary>
        internal static VertexGroup AddAgain(MeshEditorSession session, int ownerId, int boneIndex)
        {
            if (session?.EditSet == null || (uint)ownerId >= (uint)session.EditSet.Owners.Count) return null;
            MeshEditOwner owner = session.EditSet.Owners[ownerId];
            if (!(owner.Renderer is SkinnedMeshRenderer) || (uint)boneIndex >= (uint)owner.Bones.Length
                || boneIndex >= owner.BindPoses.Length || owner.Bones[boneIndex] == null) return null;
            foreach (VertexGroup existing in owner.Groups.Groups)
                if (existing.Type == VertexGroupType.Bone && existing.BoneIndex == boneIndex) return existing;
            VertexGroup group = session.EditSet.ResolveGroup(session.EditSet.BindBone(ownerId, boneIndex));
            if (group == null) return null;
            group.IsLocked = NamesakeLocked(session, ownerId, group.Name);
            if (owner.Groups.ActiveIndex < 0 && (session.SyncActiveGroupByName || session.UsesOneGroupList))
                foreach (MeshEditOwner other in session.EditSet.Owners)
                    if (other.Id != ownerId && other.Groups?.ActiveGroup != null
                        && string.Equals(other.Groups.ActiveGroup.Name, group.Name, StringComparison.Ordinal))
                    {
                        owner.Groups.ActiveIndex = owner.Groups.Groups.IndexOf(group);
                        break;
                    }
            return group;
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
