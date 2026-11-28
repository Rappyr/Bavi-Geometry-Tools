using System;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.Shapes;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    public partial class MeshEditorSession
    {
        /// <summary>
        /// When set, choosing an edit target on one mesh moves every other mesh to its
        /// same-named shape. A mesh without that name keeps the target it already had.
        /// </summary>
        public bool SyncShapeSelectionByName;

        public const string SyncShapesWithinHeadingPref = "BMeshEditor_SyncShapesWithinHeading";
        static bool? _syncShapesWithinHeading;

        /// <summary>
        /// With <see cref="SyncShapeSelectionByName"/>: only the meshes under the same heading (the avatar, an outfit:
        /// <see cref="OneListSectionOf"/>) follow, so the body's <c>breast_big</c> leaves an outfit's own alone (the owner's
        /// pick S-8, 2026-11-26). Off by default. Setting it changes this editor only; <see cref="ChooseSyncShapesWithinHeading"/> remembers it.
        /// </summary>
        public static bool SyncShapesWithinHeading
        {
            get => _syncShapesWithinHeading ??= EditorPrefs.GetBool(SyncShapesWithinHeadingPref, false);
            set => _syncShapesWithinHeading = value;
        }

        public static void ChooseSyncShapesWithinHeading(bool value)
        {
            _syncShapesWithinHeading = value;
            EditorPrefs.SetBool(SyncShapesWithinHeadingPref, value);
        }

        // A panel view holds owner-local buffers, so a cross-owner switch cannot run inside
        // one. Requests made there are replayed when the view closes.
        int _pendingSyncOwner = -1;
        ShapeCursor _pendingSyncCursor;

        public void SwitchOwnerCursor(int ownerId, ShapeCursor cursor)
        {
            if (ownerId < 0 || ownerId >= EditSet.Owners.Count) throw new ArgumentOutOfRangeException(nameof(ownerId));
            if (EditSet.Owners.Count == 1) { SwitchTo(cursor); return; }
            EditSet.SwitchCursor(ownerId, cursor);
            RefreshOwnerCursorBaseline(ownerId);
            Proportional.MarkDirty();
            RebuildDisplayComposite();
            OnMeshModified?.Invoke();
            RequestCursorSync(ownerId, EditSet.Owners[ownerId].Shapes.Cursor);
        }

        /// <summary>Queue or run the by-name sync for a target the user just chose.</summary>
        internal void RequestCursorSync(int ownerId, ShapeCursor cursor)
        {
            if (!SyncShapeSelectionByName || EditSet.Owners.Count < 2) return;
            if (InOwnerContext) { _pendingSyncOwner = ownerId; _pendingSyncCursor = cursor; return; }
            SyncOwnerCursorsByName(ownerId, cursor);
        }

        internal void FlushPendingCursorSync()
        {
            if (_pendingSyncOwner < 0 || InOwnerContext) return;
            int ownerId = _pendingSyncOwner;
            ShapeCursor cursor = _pendingSyncCursor;
            _pendingSyncOwner = -1;
            if (ownerId < EditSet.Owners.Count) SyncOwnerCursorsByName(ownerId, cursor);
        }

        /// <summary>
        /// Point every other mesh at the shape named like <paramref name="cursor"/>, or at the
        /// basis when the source is on the basis. Meshes without a matching name are left as
        /// they are. One display rebuild for the whole set. Returns how many meshes moved.
        /// </summary>
        public int SyncOwnerCursorsByName(int sourceOwnerId, ShapeCursor cursor)
        {
            if (sourceOwnerId < 0 || sourceOwnerId >= EditSet.Owners.Count) throw new ArgumentOutOfRangeException(nameof(sourceOwnerId));
            if (InOwnerContext) throw new InvalidOperationException("Finish the current mesh panel view before syncing edit targets.");
            string name = null;
            if (cursor.IsChannel)
            {
                ShapeChannel source = EditSet.Owners[sourceOwnerId].Shapes.FindById(cursor.Id);
                if (source == null) return 0;
                name = source.Name;
            }
            int moved = 0;
            string heading = SyncShapesWithinHeading ? OneListSectionOf(EditSet.Owners[sourceOwnerId]).Key : null;
            foreach (var owner in EditSet.Owners)
            {
                if (owner.Id == sourceOwnerId) continue;
                if (heading != null && OneListSectionOf(owner).Key != heading) continue;
                ShapeCursor target;
                if (name == null) target = ShapeCursor.Basis;
                else
                {
                    ShapeChannel match = FindChannelByName(owner, name);
                    if (match == null) continue;
                    target = ShapeCursor.Channel(match.Id);
                }
                if (owner.Shapes.Cursor == target) continue;
                EditSet.SwitchCursor(owner.Id, target);
                RefreshOwnerCursorBaseline(owner.Id);
                moved++;
            }
            if (moved > 0)
            {
                Proportional.MarkDirty();
                RebuildDisplayComposite();
                OnMeshModified?.Invoke();
            }
            return moved;
        }

        /// <summary>Exact name wins; a case-only difference is accepted as a fallback.</summary>
        /// <summary>
        /// Whether a group's row shows the no-pair mark (its tooltip: a mirrored stroke paints nothing on the other side).
        /// Only on a mesh that reaches across the X plane: a mirror never crosses from one mesh to another (Docs/04), so on
        /// a mesh with nothing across (the LawlessLocker's <c>leg_belt_L</c>, the owner 2026-11-26) a mirrored stroke has
        /// nothing to paint whatever its groups, and the mark would say nothing true.
        /// </summary>
        internal bool ShowsNoPairMark(MeshEditOwner owner, int groupIndex)
        {
            if (owner?.Groups == null) return false;
            return owner.Groups.LacksPartner(groupIndex) && ReachesAcrossX(owner);
        }

        readonly System.Collections.Generic.Dictionary<MeshEditOwner, (Core.EditableMeshData data, int count, double at, bool across)> _reachesAcross
            = new System.Collections.Generic.Dictionary<MeshEditOwner, (Core.EditableMeshData, int, double, bool)>();

        /// <summary>
        /// The mesh has vertices on both sides of the X plane, by the symmetry map's own side rule (a vertex within a quarter
        /// of the average edge of the plane is on it). Read again when the mesh changes size, else at most once a second.
        /// </summary>
        internal bool ReachesAcrossX(MeshEditOwner owner)
        {
            Core.EditableMeshData data = owner?.LocalData;
            Vector3[] positions = data?.WeldedPositions;
            if (positions == null) return false;
            int count = Mathf.Min(positions.Length, data.Weld != null ? data.Weld.WeldedCount : positions.Length);
            double now = EditorApplication.timeSinceStartup;
            if (_reachesAcross.TryGetValue(owner, out var cached) && cached.data == data && cached.count == count && now - cached.at < 1.0)
                return cached.across;
            float avgEdge = data.AverageEdgeLength > 0f ? data.AverageEdgeLength : 0.001f;
            float centerTol = Mathf.Max(avgEdge * 0.25f, 1e-5f);
            bool negative = false, positive = false;
            for (int w = 0; w < count && !(negative && positive); w++)
            {
                float x = positions[w].x;
                if (x < -centerTol) negative = true;
                else if (x > centerTol) positive = true;
            }
            _reachesAcross[owner] = (data, count, now, negative && positive);
            return negative && positive;
        }

        internal static ShapeChannel FindChannelByName(MeshEditOwner owner, string name)
        {
            if (owner == null || string.IsNullOrEmpty(name)) return null;
            ShapeChannel insensitive = null;
            foreach (ShapeChannel channel in owner.Shapes.Channels)
            {
                if (string.Equals(channel.Name, name, StringComparison.Ordinal)) return channel;
                if (insensitive == null && string.Equals(channel.Name, name, StringComparison.OrdinalIgnoreCase))
                    insensitive = channel;
            }
            return insensitive;
        }

        // ── Active group sync ──

        public const string SyncActiveGroupPref = "BMeshEditor_SyncActiveGroupByName";

        /// <summary>The remembered setting new sessions start with. On by default.</summary>
        public static bool SyncActiveGroupByNameDefault
        {
            get => EditorPrefs.GetBool(SyncActiveGroupPref, true);
            set => EditorPrefs.SetBool(SyncActiveGroupPref, value);
        }

        /// <summary>
        /// When set, choosing a group on one mesh chooses the same-named group on every other
        /// mesh. A mesh without that group is left with no active group, so a brush that
        /// reaches it never paints an unrelated group there.
        /// </summary>
        public bool SyncActiveGroupByName;

        /// <summary>Set by Pick Group Under Cursor: the window opens the Bones list at its next layout, then clears it.</summary>
        public bool RequestBonesView;

        /// <summary>
        /// The last request to show a mesh in the window's list (<see cref="RequestReveal"/>): its id, whether its painted
        /// row too (D), and a count that rises with each request. Never cleared: every open window acts once per count, so a
        /// second, hidden window cannot take the request from the one in view.
        /// </summary>
        public int RevealOwnerId { get; private set; } = -1;
        public bool RevealPaintedRow { get; private set; }
        public int RevealSerial { get; private set; }

        /// <summary>
        /// Show Mesh in List (Shift+D) and Pick Group Under Cursor (D, <paramref name="paintedRow"/>): the window opens
        /// that mesh's heading and list and scrolls to it (and to its painted row).
        /// </summary>
        public void RequestReveal(int ownerId, bool paintedRow)
        {
            RevealOwnerId = ownerId;
            RevealPaintedRow = paintedRow;
            RevealSerial++;
        }

        /// <summary>Choose a mesh's active group, and follow it on the other meshes when synced.</summary>
        public void SetActiveGroup(int ownerId, int groupIndex)
        {
            if (ownerId < 0 || ownerId >= EditSet.Owners.Count) throw new ArgumentOutOfRangeException(nameof(ownerId));
            var groups = EditSet.Owners[ownerId].Groups;
            groups.ActiveIndex = groupIndex >= 0 && groupIndex < groups.Groups.Count ? groupIndex : -1;
            if (SyncActiveGroupByName) SyncActiveGroupsByName(ownerId);
            MarkOverlayDirty();
        }

        /// <summary>
        /// Give every other mesh the group named like the source mesh's active group, or none.
        /// Returns how many meshes changed.
        /// </summary>
        public int SyncActiveGroupsByName(int sourceOwnerId)
        {
            if (sourceOwnerId < 0 || sourceOwnerId >= EditSet.Owners.Count) throw new ArgumentOutOfRangeException(nameof(sourceOwnerId));
            VertexGroup source = EditSet.Owners[sourceOwnerId].Groups.ActiveGroup;
            int changed = 0;
            foreach (var owner in EditSet.Owners)
            {
                if (owner.Id == sourceOwnerId) continue;
                int match = source == null ? -1 : FindGroupByName(owner.Groups, source.Name, source.Type);
                if (owner.Groups.ActiveIndex == match) continue;
                owner.Groups.ActiveIndex = match;
                changed++;
            }
            if (changed > 0) MarkOverlayDirty();
            return changed;
        }

        /// <summary>
        /// Lock or unlock one mesh's group. With <see cref="SyncActiveGroupByName"/> on, every other mesh's group of the
        /// same name and kind takes the same lock (the owner, 2026-11-23: "when we have sync on in multi-edit it
        /// locks/unlocks matching groups/bones"). Bone and custom groups match each other, as the Bones view lists them
        /// together; masks match masks only, so locking a bone never locks a mask that shares its name. Every mesh of the
        /// session follows, as the painted group does, whether or not edits reach it. Locks stay outside the history, as
        /// the row's padlock always was. Returns how many other meshes changed.
        /// </summary>
        public int SetGroupLocked(int ownerId, int groupIndex, bool locked)
        {
            if (ownerId < 0 || ownerId >= EditSet.Owners.Count) throw new ArgumentOutOfRangeException(nameof(ownerId));
            VertexGroupCollection groups = EditSet.Owners[ownerId].Groups;
            if (groups == null || groupIndex < 0 || groupIndex >= groups.Groups.Count) return 0;
            VertexGroup group = groups.Groups[groupIndex];
            if (group == null) return 0;
            group.IsLocked = locked;
            if (!SyncActiveGroupByName) return 0;

            VertexGroupType? kind = group.Type == VertexGroupType.Mask ? VertexGroupType.Mask : (VertexGroupType?)null;
            int changed = 0;
            foreach (var owner in EditSet.Owners)
            {
                if (owner.Id == ownerId) continue;
                int match = FindGroupByNameOfKind(owner.Groups, group.Name, kind);
                if (match < 0) continue;
                VertexGroup other = owner.Groups.Groups[match];
                if (other.IsLocked == locked) continue;
                other.IsLocked = locked;
                changed++;
            }
            return changed;
        }

        /// <summary>
        /// The group of <paramref name="name"/> among the groups of <paramref name="kind"/> (null: bone and custom; Mask:
        /// masks): the exact name first, then a case-only difference. -1 when the mesh has none, and when it has several
        /// (an AAO-merged mesh's two "Hips"): never the first of them (2026-11-26, the owner's strict rule).
        /// </summary>
        internal static int FindGroupByNameOfKind(VertexGroupCollection groups, string name, VertexGroupType? kind)
        {
            if (groups == null || string.IsNullOrEmpty(name)) return -1;
            var exact = new Only();
            var insensitive = new Only();
            for (int i = 0; i < groups.Groups.Count; i++)
            {
                VertexGroup group = groups.Groups[i];
                if (group == null || !VertexGroupCollection.IsOfKind(group, kind)) continue;
                if (string.Equals(group.Name, name, StringComparison.Ordinal)) exact.Add(i);
                else if (string.Equals(group.Name, name, StringComparison.OrdinalIgnoreCase)) insensitive.Add(i);
            }
            return exact.Count > 0 ? exact.Index : insensitive.Index;
        }

        /// <summary>
        /// The group named <paramref name="name"/> of the same kind as <paramref name="type"/>: bone and custom groups
        /// match each other (the Bones view lists them together), masks only masks, so a bone never selects a mask of
        /// the same name on another mesh (2026-11-25). The exact name of the same type first, then of the same kind,
        /// then a case-only difference. -1 when the mesh has no such group, and when the first step that finds one finds
        /// several (2026-11-26: never the first of an AAO-merged mesh's two "Hips").
        /// </summary>
        internal static int FindGroupByName(VertexGroupCollection groups, string name, VertexGroupType type)
        {
            if (groups == null || string.IsNullOrEmpty(name)) return -1;
            bool mask = type == VertexGroupType.Mask;
            var sameType = new Only();
            var sameKind = new Only();
            var insensitive = new Only();
            for (int i = 0; i < groups.Groups.Count; i++)
            {
                VertexGroup group = groups.Groups[i];
                if (group == null || (group.Type == VertexGroupType.Mask) != mask) continue;
                if (string.Equals(group.Name, name, StringComparison.Ordinal))
                {
                    if (group.Type == type) sameType.Add(i);
                    else sameKind.Add(i);
                }
                else if (string.Equals(group.Name, name, StringComparison.OrdinalIgnoreCase))
                    insensitive.Add(i);
            }
            if (sameType.Count > 0) return sameType.Index;
            if (sameKind.Count > 0) return sameKind.Index;
            return insensitive.Index;
        }

        /// <summary>One index if exactly one was added, else -1.</summary>
        struct Only
        {
            public int Count;
            int _index;
            public void Add(int i) { if (Count++ == 0) _index = i; }
            public int Index => Count == 1 ? _index : -1;
        }

        public T RunOwnerShapeCommand<T>(int ownerId, Func<ShapeDocument, T> command, bool reloadCursor = true)
        {
            if (ownerId == FocusedOwnerId) return RunShapeCommand(() => command(Shapes), reloadCursor);
            T result = EditSet.RunShapeCommand(ownerId, command, reloadCursor);
            if (reloadCursor) RefreshOwnerCursorBaseline(ownerId);
            PruneHistory();
            Proportional.MarkDirty();
            RebuildDisplayComposite();
            OnMeshModified?.Invoke();
            return result;
        }

        void RefreshOwnerCursorBaseline(int ownerId)
        {
            int start = EditData.OwnerSplitOffsets[ownerId];
            int count = EditData.OwnerSplitOffsets[ownerId + 1] - start;
            Array.Copy(EditData.Positions, start, _cleanPositions, start, count);
            NoteCleanWritten();
        }
    }
}
