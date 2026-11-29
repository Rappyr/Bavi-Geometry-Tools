using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.Shapes;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// Positional undo/redo: welded position snapshots of the cursor target (plus vertex
    /// group weights when asked). Entries are keyed by <see cref="ShapeCursor"/>, so a
    /// renamed shape keeps its history and a deleted shape's entries are pruned.
    /// Ordering with the selection's own undo is shared through
    /// <see cref="MeshEditorHistoryCoordinator"/> serials.
    /// </summary>
    public partial class MeshEditorSession
    {
        struct UndoEntry
        {
            public long Serial;
            public int Generation;
            public string Description;
            public MeshEditSnapshot Snapshot;
            // The bone groups Add Missing Bone Groups added in this step, or null (2026-11-29).
            public AddedGroups Added;
        }

        /// <summary>
        /// The bone groups a step added (MissingBoneGroups): the snapshots hold weights only, never which groups exist, so
        /// without this Ctrl+Z left the added group behind, empty (the owner, 2026-11-29: "isn't recorded in Undo/Redo").
        /// Applying an undo entry removes them after its weights; applying its redo entry adds them first.
        /// </summary>
        sealed class AddedGroups
        {
            public List<(int OwnerId, int BoneIndex)> Bones;
            public bool AddOnApply;
            public AddedGroups Reversed() => new AddedGroups { Bones = Bones, AddOnApply = !AddOnApply };
        }

        /// <summary>
        /// The stroke that started after undo step <paramref name="since"/> added and kept these bone groups: the step its
        /// tool recorded (<paramref name="step"/>; when not known, the first after <paramref name="since"/>) takes them,
        /// so its Ctrl+Z removes them and its Ctrl+Y adds them again. Nothing when the stroke recorded no step.
        /// </summary>
        internal void NoteGroupsAddedByStep(long since, long step, List<(int OwnerId, int BoneIndex)> bones)
        {
            if (bones == null || bones.Count == 0) return;
            for (int i = 0; i < _undoStack.Count; i++)
            {
                UndoEntry entry = _undoStack[i];
                if (step != long.MinValue ? entry.Serial != step : entry.Serial <= since) continue;
                if (entry.Added == null) entry.Added = new AddedGroups { Bones = new List<(int, int)>(bones), AddOnApply = false };
                else entry.Added.Bones.AddRange(bones);
                _undoStack[i] = entry;
                return;
            }
        }

        readonly List<UndoEntry> _undoStack = new List<UndoEntry>();
        readonly List<UndoEntry> _redoStack = new List<UndoEntry>();

        bool _ownerWeightEvent, _ownerWeightUndoRecorded;
        internal bool OwnerWeightMayChange = true;
        internal void BeginOwnerWeightEvent() { _ownerWeightEvent = true; _ownerWeightUndoRecorded = false; _weightRefusalReported = false; OwnerWeightMayChange = true; }
        internal void EndOwnerWeightEvent() { _ownerWeightEvent = false; }
        public int UndoDepth => _undoStack.Count;

        public void RecordUndo(string description, bool includeWeights = true)
        {
            if (_ownerWeightEvent && _ownerWeightUndoRecorded) return;
            if (_ownerWeightEvent) _ownerWeightUndoRecorded = true;
            // Every tool calls this before its first write, and a rebuild is forbidden once a
            // stroke is live, so this is the last safe place to notice that the previous action
            // moved the geometry out from under the mirror pairing — for every axis in use, not
            // for one of them. See MeshEditorSession.EnsureSymmetryMapsBeforeAction.
            EnsureSymmetryMapsBeforeAction();
            SyncOwnerContext();
            // What the last step did not change ends up shared with its entry, not copied again
            // (MeshEditSnapshot, 2.0.76): the positions with the newest entry, the weights with the
            // newest entry that holds them.
            MeshEditSnapshot snapshot = EditSet.CaptureSnapshot(includeWeights, NewestSnapshot(false), includeWeights ? NewestSnapshot(true) : null);
            ScheduleSettle();
            long serial = MeshEditorHistoryCoordinator.RecordNewAction();
            _undoStack.Add(new UndoEntry
            {
                Serial = serial,
                Generation = MeshEditorHistoryCoordinator.CurrentGeneration,
                Description = description,
                Snapshot = snapshot
            });
            // A weight tool's own step: the groups its press added go on it (MissingBoneGroups.StepRecorded).
            if (_ownerWeightEvent || MeshEditorSceneViewHandler.InSingleMeshWeightTool) MissingBoneGroups.StepRecorded(this, serial);
            _redoStack.Clear();
            TrimHistoryToBudget();
        }

        bool _settleScheduled;

        /// <summary>Take each entry's smaller form once its worker is done (MeshEditSnapshot.Settle), on the editor's next ticks.</summary>
        void ScheduleSettle()
        {
            if (_settleScheduled) return;
            _settleScheduled = true;
            EditorApplication.update += SettleWhenReady;
        }

        void SettleWhenReady()
        {
            if (SettleHistory(wait: false)) return;
            EditorApplication.update -= SettleWhenReady;
            _settleScheduled = false;
        }

        /// <summary>Settle every entry; true while one is still being shrunk.</summary>
        internal bool SettleHistory(bool wait)
        {
            bool pending = false;
            foreach (UndoEntry entry in _undoStack) pending |= Settle(entry.Snapshot, wait);
            foreach (UndoEntry entry in _redoStack) pending |= Settle(entry.Snapshot, wait);
            return pending;

            static bool Settle(MeshEditSnapshot snapshot, bool wait)
            {
                if (snapshot == null) return false;
                snapshot.Settle(wait);
                return !snapshot.IsSettled;
            }
        }

        MeshEditSnapshot NewestSnapshot(bool withWeights)
        {
            for (int i = _undoStack.Count - 1; i >= 0; i--)
            {
                MeshEditSnapshot s = _undoStack[i].Snapshot;
                if (s != null && ReferenceEquals(s.Set, EditSet) && (!withWeights || s.IncludesWeights)) return s;
            }
            return null;
        }

        public const string UndoMemoryLimitPref = "BMeshEditor_UndoMemoryLimitGB";
        public const int DefaultUndoMemoryLimitGB = 5, MinUndoMemoryLimitGB = 1, MaxUndoMemoryLimitGB = 32;

        /// <summary>
        /// The most the undo and redo entries may hold together, in GB (Mesh Editor Settings ▸ Undo Memory
        /// Limit; a preference, 5 by default, the owner's call). Past it the oldest steps are dropped,
        /// never the newest. Each step holds only what it changed: on the AgentKrash outfit a brush
        /// stroke keeps about 2 MB, so 5 GB is a couple of thousand steps.
        /// </summary>
        public static int UndoMemoryLimitGB
        {
            get => Mathf.Clamp(EditorPrefs.GetInt(UndoMemoryLimitPref, DefaultUndoMemoryLimitGB), MinUndoMemoryLimitGB, MaxUndoMemoryLimitGB);
            set => EditorPrefs.SetInt(UndoMemoryLimitPref, Mathf.Clamp(value, MinUndoMemoryLimitGB, MaxUndoMemoryLimitGB));
        }

        /// <summary>For tests: a budget in bytes instead of the preference, or null.</summary>
        internal static long? HistoryBudgetOverride;

        internal static long HistoryBudgetBytes => HistoryBudgetOverride ?? (long)UndoMemoryLimitGB << 30;

        bool _historyTrimReported;

        void TrimHistoryToBudget()
        {
            if (_undoStack.Count <= 1) return;
            long bytes = EstimateHistoryBytes();
            if (bytes <= HistoryBudgetBytes) return;
            // Over: first let every entry finish shrinking, which is usually enough.
            SettleHistory(wait: true);
            bytes = EstimateHistoryBytes();
            if (bytes <= HistoryBudgetBytes) return;
            int dropped = 0;
            while (_undoStack.Count > 1 && bytes > HistoryBudgetBytes)
            {
                _undoStack.RemoveAt(0);
                dropped++;
                bytes = EstimateHistoryBytes();
            }
            if (!_historyTrimReported)
            {
                _historyTrimReported = true;
                Debug.Log($"[Mesh Editor] The undo history reached its limit ({HistoryBudgetBytes / (1024.0 * 1024 * 1024):0.##} GB, Mesh Editor Settings ▸ Undo Memory Limit): the oldest steps are dropped as new ones are added ({dropped} so far).");
            }
            if (Log != null && Log.IsWriting) Log.Line($"[Mesh Editor] Undo history over budget: dropped the {dropped} oldest step(s), {_undoStack.Count} kept, {bytes / (1024 * 1024)} MB.");
        }

        void ClearHistory()
        {
            _undoStack.Clear();
            _redoStack.Clear();
        }

        /// <summary>Drop entries whose channel no longer exists (after delete / revert).</summary>
        void PruneHistory()
        {
            if (Shapes == null) return;
            _undoStack.RemoveAll(e => !EditSet.CanRestoreSnapshot(e.Snapshot));
            _redoStack.RemoveAll(e => !EditSet.CanRestoreSnapshot(e.Snapshot));
        }

        void PruneStaleRedoEntries()
        {
            int currentGeneration = MeshEditorHistoryCoordinator.CurrentGeneration;
            for (int i = _redoStack.Count - 1; i >= 0; i--)
            {
                if (_redoStack[i].Generation != currentGeneration)
                    _redoStack.RemoveAt(i);
            }
        }

        public long LatestUndoSerial => _undoStack.Count > 0 ? _undoStack[_undoStack.Count - 1].Serial : long.MinValue;

        public long LatestRedoSerial
        {
            get
            {
                PruneStaleRedoEntries();
                return _redoStack.Count > 0 ? _redoStack[_redoStack.Count - 1].Serial : long.MinValue;
            }
        }

        // A selection step can carry hidden elements (Docs/30): picking and the renderers follow at
        // once, so no frame draws the mesh with its renderer still off.
        bool UndoSelectionStep() { bool done = Selection.UndoSelection(); if (done) SyncHiddenState(); return done; }
        bool RedoSelectionStep() { bool done = Selection.RedoSelection(); if (done) SyncHiddenState(); return done; }

        /// <summary>
        /// Whether Ctrl+Z has a step: a selection or mesh step of this session, or a topology operation
        /// set aside before it. The Shift+right-click menu greys Undo otherwise (2.0.69).
        /// </summary>
        internal bool CanUndo => (Selection != null && Selection.LatestUndoSerial != long.MinValue) || LatestUndoSerial != long.MinValue
                                 || MeshEditorTopologyStack.UndoCount > 0;

        /// <summary>Whether Ctrl+Y has a step, as <see cref="CanUndo"/>.</summary>
        internal bool CanRedo => (Selection != null && Selection.LatestRedoSerial != long.MinValue) || LatestRedoSerial != long.MinValue
                                 || MeshEditorTopologyStack.RedoCount > 0;

        public bool TryUndoLatestAction()
        {
            SettleAddedGroupsFirst();
            long selectionSerial = Selection != null ? Selection.LatestUndoSerial : long.MinValue;
            long meshSerial = LatestUndoSerial;
            // Nothing left in this session's history: Ctrl+Z crosses the topology operation that
            // started it, if any (Docs/24, "Undo: the topology stack").
            if (selectionSerial == long.MinValue && meshSerial == long.MinValue)
                return MeshEditorTopologyStack.TryUndoAcross(this);

            if (selectionSerial > meshSerial)
            {
                if (UndoSelectionStep())
                {
                    Proportional.MarkDirty();
                    SceneView.RepaintAll();
                    return true;
                }
                selectionSerial = long.MinValue;
            }

            if (meshSerial != long.MinValue)
            {
                Undo();
                SceneView.RepaintAll();
                return true;
            }

            if (selectionSerial != long.MinValue && UndoSelectionStep())
            {
                Proportional.MarkDirty();
                SceneView.RepaintAll();
                return true;
            }

            return false;
        }

        public bool TryRedoLatestAction()
        {
            SettleAddedGroupsFirst();
            long selectionSerial = Selection != null ? Selection.LatestRedoSerial : long.MinValue;
            long meshSerial = LatestRedoSerial;
            // Nothing left to redo here: Ctrl+Y resumes the session the last Ctrl+Z across an
            // operation set aside, if any.
            if (selectionSerial == long.MinValue && meshSerial == long.MinValue)
                return MeshEditorTopologyStack.TryRedoAcross(this);

            if (selectionSerial > meshSerial)
            {
                if (RedoSelectionStep())
                {
                    Proportional.MarkDirty();
                    SceneView.RepaintAll();
                    return true;
                }
                selectionSerial = long.MinValue;
            }

            if (meshSerial != long.MinValue)
            {
                Redo();
                SceneView.RepaintAll();
                return true;
            }

            if (selectionSerial != long.MinValue && RedoSelectionStep())
            {
                Proportional.MarkDirty();
                SceneView.RepaintAll();
                return true;
            }

            return false;
        }

        /// <summary>
        /// Undo or Redo from the Shift+right-click menu or the window while a weight tool that added groups is open (a
        /// Line Fill still placed): end the tool first, as Ctrl+Z in the Scene view does (its key cancels every drag), so
        /// the groups settle onto their step before it is undone (the review, 2026-11-29).
        /// </summary>
        void SettleAddedGroupsFirst()
        {
            if (MissingBoneGroups.HasAdded) MeshEditorSceneViewHandler.CancelAllDrags();
        }

        /// <summary>
        /// Take back the newest mesh step without recording a redo, when it is the one with
        /// <paramref name="serial"/>: the Adjust Last Transform panel runs the transform again in
        /// its place (Docs/31, T3), as <see cref="VertexSelection.RevertLatestPush"/> does for selections.
        /// </summary>
        internal bool RevertLatestUndo(long serial)
        {
            if (_undoStack.Count == 0 || _undoStack[_undoStack.Count - 1].Serial != serial) return false;
            var entry = _undoStack[_undoStack.Count - 1];
            _undoStack.RemoveAt(_undoStack.Count - 1);
            if (!ApplyHistoryEntry(entry, out _, "Redo")) return false;
            OnMeshModified?.Invoke();
            return true;
        }

        public void Undo()
        {
            if (_undoStack.Count == 0) return;
            var entry = _undoStack[_undoStack.Count - 1];
            _undoStack.RemoveAt(_undoStack.Count - 1);
            if (!ApplyHistoryEntry(entry, out UndoEntry reverse, "Redo")) return;
            _redoStack.Add(reverse);
            OnMeshModified?.Invoke();
        }

        public void Redo()
        {
            PruneStaleRedoEntries();
            if (_redoStack.Count == 0) return;
            var entry = _redoStack[_redoStack.Count - 1];
            _redoStack.RemoveAt(_redoStack.Count - 1);
            if (!ApplyHistoryEntry(entry, out UndoEntry reverse, "Undo")) return;
            _undoStack.Add(reverse);
            OnMeshModified?.Invoke();
        }

        /// <summary>
        /// Restore an entry: move the cursor to its target if needed, put its positions into the
        /// edit buffer, restore group weights. Produces the reverse entry for the other stack.
        /// </summary>
        bool ApplyHistoryEntry(UndoEntry entry, out UndoEntry reverse, string reverseDescription)
        {
            reverse = default;
            if (!EditSet.CanRestoreSnapshot(entry.Snapshot)) return false;
            // A redo of a step that added groups: they come back first, at zero, so the reverse entry captured below holds
            // them at zero (its undo then removes them again) and the restore below can write their weights.
            if (entry.Added != null && entry.Added.AddOnApply)
                foreach (var (ownerId, boneIndex) in entry.Added.Bones) MissingBoneGroups.AddAgain(this, ownerId, boneIndex);
            bool cursorChanged = entry.Snapshot.Cursors[FocusedOwnerId] != Cursor;
            EditSet.PrepareSnapshotRestore(entry.Snapshot);
            if (cursorChanged)
            {
                LoadCursor(Cursor);
                if (EditSet.Owners.Count == 1) Selection.ResetForContextSwitch();
            }
            reverse = new UndoEntry
            {
                Serial = MeshEditorHistoryCoordinator.RecordHistoryTraversal(),
                Generation = MeshEditorHistoryCoordinator.CurrentGeneration,
                Description = reverseDescription,
                // The entry being applied holds the other side of the same step: what that step did
                // not change is shared with it.
                Snapshot = EditSet.CaptureSnapshot(entry.Snapshot.IncludesWeights, entry.Snapshot, entry.Snapshot),
                Added = entry.Added?.Reversed()
            };
            ScheduleSettle();
            // The symmetry maps are deliberately not rebuilt here. RestoreSnapshot replaces the
            // welded buffer and commits it, which moves EditableMeshData.CommittedVersion, and the
            // first read of a map after that re-tests the pairing and rebuilds only if it broke —
            // so an undo of a MIRRORED edit costs nothing, and an undo of a rotate costs one
            // rebuild at the moment something actually wants the pairing. Rebuilding three maps
            // here would charge every undo 150-250 ms whether or not anyone was mirroring.
            EditSet.RestoreSnapshot(entry.Snapshot);
            // An undo of a step that added groups: they are back at zero now, and go. One added during the stroke (Average
            // All, after the step's snapshot) has no entry in the snapshot, so nothing wrote it back: it did not exist before
            // the step, so its weights go first (2026-11-29).
            if (entry.Added != null && !entry.Added.AddOnApply)
                foreach (var (ownerId, boneIndex) in entry.Added.Bones)
                {
                    if ((uint)ownerId >= (uint)EditSet.Owners.Count) continue;
                    VertexGroupCollection groups = EditSet.Owners[ownerId].Groups;
                    int index = groups.Groups.FindIndex(g => g.Type == VertexGroupType.Bone && g.BoneIndex == boneIndex);
                    if (index < 0) continue;
                    if (entry.Snapshot.IncludesWeights && !entry.Snapshot.GroupWeights.ContainsKey(new OwnerGroupReference(ownerId, boneIndex, Guid.Empty)))
                        Array.Clear(groups.Groups[index].Weights, 0, groups.Groups[index].Weights.Length);
                    groups.RemoveEmptyBoneGroup(index);
                }
            Proportional.MarkDirty();
            MarkOverlayDirty();
            if (entry.Snapshot.IncludesWeights) SkinnedDisplay?.InvalidateBoneWeights();
            RebuildDisplayComposite();
            return true;
        }
    }
}