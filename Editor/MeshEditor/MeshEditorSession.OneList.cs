using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// ONE LIST for the Bones and Masks views (Docs/50, the owner 2026-11-26): with several meshes, their groups in one
    /// list per armature, one row per bone (<see cref="OneListModel"/>). What a row does, for every mesh:
    ///
    /// | Action | Every mesh whose list holds the row | A mesh of another section | A mesh of the same section without it |
    /// |---|---|---|---|
    /// | Choose (Bones) | Paints that group | Sync groups by name on: its own group of that name, if it has exactly one; off: no group | No group: nothing paints a bone it cannot find |
    /// | Choose (Masks) | Paints that mask, and it is the tool mask | As Bones; without one, sculpting it is blocked | No mask painted; sculpting it is blocked |
    /// | Lock | Locks or unlocks that group | Sync on: its group of that name | — |
    ///
    /// A mesh with two groups for one row (AAO-merged) paints none of them. Add missing bone groups (Settings) still
    /// gives a mesh whose skin lists the very bone that group at a Draw press.
    /// </summary>
    public partial class MeshEditorSession
    {
        public const string OneGroupListPref = "BMeshEditor_OneGroupList";
        static bool? _oneGroupList;

        /// <summary>One list in the Bones and Masks views: on by default (the owner). Setting it changes this editor only; <see cref="ChooseOneGroupList"/> remembers it.</summary>
        public static bool OneGroupList
        {
            get => _oneGroupList ??= EditorPrefs.GetBool(OneGroupListPref, true);
            set => _oneGroupList = value;
        }

        /// <summary>The user's choice on the window's switch: used now and remembered.</summary>
        public static void ChooseOneGroupList(bool value)
        {
            _oneGroupList = value;
            EditorPrefs.SetBool(OneGroupListPref, value);
        }

        /// <summary>One list is in use: switched on, with two or more meshes.</summary>
        public bool UsesOneGroupList => OneGroupList && EditSet != null && EditSet.Owners.Count > 1;

        /// <summary>A tool or operations mask index that blocks the mesh: its mask is missing, so nothing passes (MaskWeight treats any index below -1 so).</summary>
        public const int BlockedMaskIndex = -2;

        // ── Sections ──

        readonly Dictionary<Renderer, (string, string, Transform, bool, bool)> _oneListSections = new Dictionary<Renderer, (string, string, Transform, bool, bool)>();
        double _oneListSectionsAt = double.MinValue;
        int _oneListSectionsCount = -1;

        /// <summary>
        /// The section of a mesh: its mesh picker heading (<see cref="MeshPickerGroup"/>) under its avatar. Read again when
        /// the meshes change, else at most once a second on a layout event (a mesh moved in the Hierarchy is seen then).
        /// </summary>
        internal (string Key, string Name, Transform Top, bool IsPrefab, bool IsAvatar) OneListSectionOf(MeshEditOwner owner)
        {
            bool layout = Event.current == null || Event.current.type == EventType.Layout;
            if (_oneListSectionsCount != EditSet.Owners.Count || (layout && EditorApplication.timeSinceStartup - _oneListSectionsAt > 1.0))
                ReadOneListSections();
            if (owner.Renderer != null && _oneListSections.TryGetValue(owner.Renderer, out var s)) return s;
            return ("\u0001other", "Other meshes", null, false, false);
        }

        void ReadOneListSections()
        {
            _oneListSections.Clear();
            _oneListSectionsAt = EditorApplication.timeSinceStartup;
            _oneListSectionsCount = EditSet.Owners.Count;
            var avatars = new Dictionary<Transform, List<MeshPickerGroup>>();
            foreach (MeshEditOwner owner in EditSet.Owners)
            {
                Renderer r = owner.Renderer;
                if (r == null) continue;
                Transform avatar = r is SkinnedMeshRenderer smr ? BoneAvatarRoot.Of(smr, out _) : TopAnimator(r.transform);
                if (avatar == null) continue;
                if (!avatars.TryGetValue(avatar, out var groups)) avatars[avatar] = groups = MeshPickerGroup.Build(avatar, null);
                MeshPickerGroup best = null;
                int bestDepth = -1;
                foreach (MeshPickerGroup g in groups)
                {
                    foreach (MeshPickerGroup.Entry e in g.Meshes)
                        if (e.Renderer == r) { best = g; bestDepth = int.MaxValue; break; }
                    if (bestDepth == int.MaxValue) break;
                    // A MeshRenderer (Simple Shape Transfer writes those): the deepest heading whose object holds it.
                    if (g.Top == null || !r.transform.IsChildOf(g.Top)) continue;
                    int depth = 0;
                    for (Transform t = g.Top; t != null; t = t.parent) depth++;
                    if (depth > bestDepth) { best = g; bestDepth = depth; }
                }
                if (best == null) continue;
                string key = avatar.GetInstanceID() + "/" + (best.Top != null ? best.Top.GetInstanceID().ToString() : best.Name);
                _oneListSections[r] = (key, best.Name, best.Top, best.IsPrefab, best.IsAvatar);
            }
        }

        static Transform TopAnimator(Transform t)
        {
            Transform found = null;
            for (Transform p = t; p != null; p = p.parent) if (p.TryGetComponent(out Animator _)) found = p;
            return found != null ? found : t.root;
        }

        // ── Rows ──

        OneListModel _oneListRows;
        long _oneListSignature;

        /// <summary>The rows of the Bones (<paramref name="masks"/> false) or Masks view, built again only when a list or a section changed.</summary>
        internal OneListModel OneListRows(bool masks, IEnumerable<MeshEditOwner> order)
        {
            long signature = masks ? 7 : 3;
            unchecked
            {
                foreach (MeshEditOwner owner in EditSet.Owners)
                {
                    signature = signature * 31 + owner.Id;
                    signature = signature * 31 + OneListSectionOf(owner).Key.GetHashCode();
                    foreach (VertexGroup g in owner.Groups.Groups)
                        signature = signature * 31 + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(g) + (g?.Name?.GetHashCode() ?? 0);
                }
            }
            if (_oneListRows == null || _oneListRows.Masks != masks || signature != _oneListSignature)
            {
                _oneListRows = OneListModel.Build(EditSet.Owners, order, masks, OneListSectionOf);
                _oneListSignature = signature;
            }
            return _oneListRows;
        }

        // ── Choosing ──

        /// <summary>The meshes the last row click left with no group: the only ones Add missing bone groups may give one (a mesh's own "No group" stays).</summary>
        readonly HashSet<int> _oneListLeftUnpainted = new HashSet<int>();

        /// <summary>Whether the last One list click left this mesh with no group (and it has not chosen one itself since).</summary>
        internal bool OneListLeftUnpainted(int ownerId) => _oneListLeftUnpainted.Contains(ownerId);

        /// <summary>A mesh chose its own painted group (its Painting menu): Add missing bone groups leaves it as it is.</summary>
        internal void OneListOwnChoice(int ownerId) => _oneListLeftUnpainted.Remove(ownerId);

        /// <summary>
        /// One list's click: the row of <paramref name="ownerId"/>'s group <paramref name="groupIndex"/> (or none, -1) for
        /// every mesh, by the table above. <paramref name="exact"/> (Pick Group Under Cursor): the clicked mesh paints that
        /// very group even when it holds another of the row (AAO-merged); the others as a click.
        /// </summary>
        public void ChooseInOneList(int ownerId, int groupIndex, bool exact = false)
        {
            if (ownerId < 0 || ownerId >= EditSet.Owners.Count) throw new ArgumentOutOfRangeException(nameof(ownerId));
            MeshEditOwner source = EditSet.Owners[ownerId];
            VertexGroup chosen = groupIndex >= 0 && groupIndex < source.Groups.Groups.Count ? source.Groups.Groups[groupIndex] : null;
            bool masks = chosen != null && chosen.Type == VertexGroupType.Mask;
            OneListModel model = OneListModel.Build(EditSet.Owners, EditSet.Owners, masks, OneListSectionOf);
            OneListModel.Row row = chosen != null ? model.RowOf(ownerId, chosen) : null;
            // The live copies of the focused mesh's masks onto the mesh first: this writes every mesh's own.
            if (!InOwnerContext) { EditSet.Owners[FocusedOwnerId].ToolMaskIndex = ToolMaskIndex; EditSet.Owners[FocusedOwnerId].WeightOperationMaskIndex = MaskGroupIndex; }
            _oneListLeftUnpainted.Clear();
            foreach (MeshEditOwner owner in EditSet.Owners)
            {
                int index = -1;
                if (row != null)
                {
                    index = exact && owner == source ? groupIndex : RowIndexOn(row, owner);
                    if (index < 0 && !row.Holds(owner.Id) && SyncActiveGroupByName)
                    {
                        int match = FindGroupByName(owner.Groups, chosen.Name, chosen.Type);
                        if (NameStandsIn(model, row, owner, match)) index = match;
                    }
                }
                owner.Groups.ActiveIndex = index;
                if (index < 0 && row != null) _oneListLeftUnpainted.Add(owner.Id);
                // Masks: the painted mask is also the tool mask; a mesh without it is not sculpted.
                if (masks) owner.ToolMaskIndex = index >= 0 ? index : BlockedMaskIndex;
            }
            // The live copy of the focused mesh's tool mask, which focusing and GetToolMaskWeights write back over the
            // mesh's own: brought in line first.
            if (!InOwnerContext) ToolMaskIndex = EditSet.Owners[FocusedOwnerId].ToolMaskIndex;
            // The weight tools wait for the focused mesh's painted group ("no painted group"): when the focused mesh paints
            // nothing now, the first mesh that does takes the focus (the clicked one first).
            if (!InOwnerContext && EditSet.Owners[FocusedOwnerId].Groups.ActiveIndex < 0)
            {
                int paints = source.Groups.ActiveIndex >= 0 ? ownerId : -1;
                for (int i = 0; paints < 0 && i < EditSet.Owners.Count; i++)
                    if (EditSet.Owners[i].Groups.ActiveIndex >= 0) paints = i;
                if (paints >= 0) FocusOwner(paints);
            }
            InvalidateToolMaskCache();
            MarkOverlayDirty();
        }

        /// <summary>The index of the row's group on this mesh: -1 when it has none, or several (AAO).</summary>
        static int RowIndexOn(OneListModel.Row row, MeshEditOwner owner)
        {
            if (row.Ambiguous.Contains(owner.Id)) return -1;
            foreach (OneListModel.Holder h in row.Holders)
                if (h.Owner == owner.Id) return owner.Groups.Groups.IndexOf(h.Group);
            return -1;
        }

        /// <summary>
        /// With Sync groups by name on: may this mesh's group of the row's name (<paramref name="match"/>) follow the row?
        /// A bone row: only a group of a bone in another armature (the outfit's own Hips), never another bone of the same
        /// armature (Sio's two "tail" bones), whatever the sections. A custom group or mask: only in a section the row is
        /// not in.
        /// </summary>
        bool NameStandsIn(OneListModel model, OneListModel.Row row, MeshEditOwner owner, int match)
        {
            if (match < 0) return false;
            VertexGroup g = owner.Groups.Groups[match];
            if (row.Bone != null && g.Type == VertexGroupType.Bone && (uint)g.BoneIndex < (uint)owner.Bones.Length && owner.Bones[g.BoneIndex] != null)
            {
                Transform root = owner.Renderer is SkinnedMeshRenderer smr ? BoneAvatarRoot.Of(smr, out _) : null;
                return MissingBoneGroups.ArmatureOf(owner.Bones[g.BoneIndex], root) != MissingBoneGroups.ArmatureOf(row.Bone, root);
            }
            string section = model.SectionOf(owner.Id)?.Key;
            foreach (OneListModel.Holder h in row.Holders)
                if (model.SectionOf(h.Owner)?.Key == section) return false;
            return true;
        }

        /// <summary>One list's lock: the row's group on every mesh that has it, and with Sync groups by name on, the group of that name where it may stand in (<see cref="NameStandsIn"/>).</summary>
        internal void SetOneListLocked(OneListModel.Row row, bool locked)
        {
            if (row == null) return;
            foreach (OneListModel.Holder h in row.Holders) h.Group.IsLocked = locked;
            if (!SyncActiveGroupByName) return;
            OneListModel model = OneListModel.Build(EditSet.Owners, EditSet.Owners, row.Kind == VertexGroupType.Mask, OneListSectionOf);
            VertexGroupType? kind = row.Kind == VertexGroupType.Mask ? VertexGroupType.Mask : (VertexGroupType?)null;
            foreach (MeshEditOwner owner in EditSet.Owners)
            {
                if (row.Holds(owner.Id)) continue;
                int match = FindGroupByNameOfKind(owner.Groups, row.Name, kind);
                if (NameStandsIn(model, row, owner, match)) owner.Groups.Groups[match].IsLocked = locked;
            }
        }

        /// <summary>
        /// A blocked mask (<see cref="BlockedMaskIndex"/>) only while a mask is chosen: once One list is off, or no mesh
        /// (of the section, for the operations mask) uses a mask any more (deleted, chosen None), the meshes it blocked get
        /// no mask again. The window calls it on each layout.
        /// </summary>
        internal void SettleBlockedMasks()
        {
            if (InOwnerContext || EditSet == null) return;
            MeshEditOwner focused = EditSet.Owners[FocusedOwnerId];
            focused.ToolMaskIndex = ToolMaskIndex;
            focused.WeightOperationMaskIndex = MaskGroupIndex;
            bool one = UsesOneGroupList, changed = false;
            bool anyTool = false;
            foreach (MeshEditOwner o in EditSet.Owners) anyTool |= one && IsMaskOf(o, o.ToolMaskIndex);
            var opsSections = new HashSet<string>();
            if (one) foreach (MeshEditOwner o in EditSet.Owners) if (IsMaskOf(o, o.WeightOperationMaskIndex)) opsSections.Add(OneListSectionOf(o).Key);
            foreach (MeshEditOwner o in EditSet.Owners)
            {
                if (o.ToolMaskIndex == BlockedMaskIndex && !anyTool) { o.ToolMaskIndex = -1; changed = true; }
                if (o.WeightOperationMaskIndex == BlockedMaskIndex && !(one && opsSections.Contains(OneListSectionOf(o).Key)))
                { o.WeightOperationMaskIndex = -1; changed = true; }
            }
            ToolMaskIndex = focused.ToolMaskIndex;
            MaskGroupIndex = focused.WeightOperationMaskIndex;
            if (changed) { InvalidateToolMaskCache(); MarkOverlayDirty(); }

            static bool IsMaskOf(MeshEditOwner o, int index) =>
                index >= 0 && index < o.Groups.Groups.Count && o.Groups.Groups[index] != null && o.Groups.Groups[index].Type == VertexGroupType.Mask;
        }

        /// <summary>No tool mask on any mesh (the status bar's Tool mask ▸ None while One list is in use).</summary>
        public void ClearToolMasks()
        {
            foreach (MeshEditOwner owner in EditSet.Owners) owner.ToolMaskIndex = -1;
            ToolMaskIndex = -1;
            InvalidateToolMaskCache();
            MarkOverlayDirty();
        }

        /// <summary>
        /// One list's operations mask for a section: each of its meshes uses its mask of that name; a mesh without it is
        /// blocked (the Weight Tools change nothing there). Null: none, on every mesh of the section.
        /// </summary>
        internal void SetOneListOperationsMask(OneListModel.Section section, string maskName)
        {
            if (section == null) return;
            // The live copy of the focused mesh's operations mask onto the mesh first, or it would be lost below.
            if (!InOwnerContext) EditSet.Owners[FocusedOwnerId].WeightOperationMaskIndex = MaskGroupIndex;
            foreach (int ownerId in section.Owners)
            {
                MeshEditOwner owner = EditSet.Owners[ownerId];
                owner.WeightOperationMaskIndex = maskName == null ? -1
                    : FindGroupByNameOfKind(owner.Groups, maskName, VertexGroupType.Mask) is int i && i >= 0 ? i : BlockedMaskIndex;
            }
            if (!InOwnerContext) MaskGroupIndex = EditSet.Owners[FocusedOwnerId].WeightOperationMaskIndex;
        }
    }
}
