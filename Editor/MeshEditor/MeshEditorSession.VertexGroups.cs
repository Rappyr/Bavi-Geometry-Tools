using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.MeshEditor.SculptTools;
using BaviGeometry.Shapes;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    public partial class MeshEditorSession
    {
        // ── Vertex groups: session state, change detection, per-item revert, masks ──

        public VertexGroupCollection VertexGroups { get; private set; }
        public bool ShowGroupWeights;
        public bool AutoNormalize = true;
        // Restore-brush reference weights, keyed by group NAME so they survive bone-group repopulation.
        public Dictionary<string, float[]> PaintRestoreSnapshots;
        // These four are remembered between sessions, in WeightToolSettings: the Weight Tools
        // card folds them away behind a summary, so they must not reset silently. The Scene-view
        // Smooth brush reads the algorithm, Mu and Sharpness live, so its tuning persists too.
        public WeightSmoothAlgorithm SmoothAlgorithm
        {
            get => WeightToolSettings.Algorithm;
            set => WeightToolSettings.Algorithm = value;
        }
        public float TaubinLambda
        {
            get => WeightToolSettings.TaubinLambda;
            set => WeightToolSettings.TaubinLambda = value;
        }
        public float TaubinMu
        {
            get => WeightToolSettings.TaubinMu;
            set => WeightToolSettings.TaubinMu = value;
        }
        public float BilateralSigmaRange
        {
            get => WeightToolSettings.BilateralSigma;
            set => WeightToolSettings.BilateralSigma = value;
        }
        // The two brush rates stay with the session: the toolbar shows the active brush's, and the
        // Shift+right-click menu's Weight Paint has both, so neither is hidden state.
        public float WeightPaintSmoothSpeed = 0.06f;
        // Exponential-approach rate for Draw / Average / Restore brushes (20 = ~99% in ~5 ticks at 60Hz).
        public float WeightPaintBrushSpeed = 20f;
        public int ToolMaskIndex = -1;
        public bool ToolMaskInvert;
        public int MaskGroupIndex = -1;

        VertexGroupSnapshot _vertexGroupSnapshot;
        HumanoidBoneSideResolver _humanoidBoneSides;
        public HumanoidBoneSideResolver HumanoidBoneSides => _humanoidBoneSides;

        void InitializeVertexGroups()
        {
            VertexGroups = EditSet.Owners[0].Groups;

            if (ActiveRenderer is SkinnedMeshRenderer smr && EditData != null)
            {
                _humanoidBoneSides = HumanoidBoneSideResolver.Build(smr);
            }

            _vertexGroupSnapshot = VertexGroupSnapshot.Capture(VertexGroups);
            _lastVertexGroupsVersion = VertexGroups.WeightsVersion;
        }

        internal List<VertexGroupChange> ComputeVertexGroupChanges()
        {
            var changes = new List<VertexGroupChange>();
            if (_vertexGroupSnapshot == null || VertexGroups == null)
                return changes;

            var currentCustomAndMask = new Dictionary<string, (VertexGroupType type, float[] weights)>(StringComparer.Ordinal);
            foreach (VertexGroup group in VertexGroups.Groups)
            {
                if (group == null || string.IsNullOrEmpty(group.Name))
                    continue;

                if (group.Type == VertexGroupType.Custom || group.Type == VertexGroupType.Mask)
                    currentCustomAndMask[group.Name] = (group.Type, group.Weights);
            }

            foreach ((string name, (VertexGroupType type, float[] weights) current) in currentCustomAndMask)
            {
                if (!_vertexGroupSnapshot.Entries.TryGetValue(name, out VertexGroupSnapshot.Entry snapshotEntry)
                    || snapshotEntry.Type == VertexGroupType.Bone)
                {
                    changes.Add(new VertexGroupChange { Kind = VertexGroupChangeKind.Added, Name = name });
                }
                else if (!VertexGroupSnapshot.WeightsEqual(snapshotEntry.Weights, current.weights))
                {
                    changes.Add(new VertexGroupChange { Kind = VertexGroupChangeKind.Modified, Name = name });
                }
            }

            foreach ((string name, VertexGroupSnapshot.Entry entry) in _vertexGroupSnapshot.Entries)
            {
                if (entry.Type == VertexGroupType.Bone)
                    continue;

                if (!currentCustomAndMask.ContainsKey(name))
                    changes.Add(new VertexGroupChange { Kind = VertexGroupChangeKind.Removed, Name = name });
            }

            if (_vertexGroupSnapshot.BoneWeightsDiffer(VertexGroups))
                changes.Add(new VertexGroupChange { Kind = VertexGroupChangeKind.BoneWeightsChanged, Name = string.Empty });

            return changes;
        }

        internal void ApplyVertexGroupReversions(HashSet<VertexGroupChange> toRevert)
        {
            if (_vertexGroupSnapshot == null || VertexGroups == null || toRevert == null || toRevert.Count == 0)
                return;

            VertexGroup painted = VertexGroups.ActiveGroup;
            bool revertBones = false;
            foreach (VertexGroupChange change in toRevert)
            {
                switch (change.Kind)
                {
                    case VertexGroupChangeKind.Added:
                    {
                        int index = VertexGroups.Groups.FindIndex(group =>
                            group.Name == change.Name &&
                            (group.Type == VertexGroupType.Custom || group.Type == VertexGroupType.Mask));
                        if (index >= 0)
                            VertexGroups.Groups.RemoveAt(index);
                        break;
                    }
                    case VertexGroupChangeKind.Removed:
                    {
                        if (_vertexGroupSnapshot.Entries.TryGetValue(change.Name, out VertexGroupSnapshot.Entry entry)
                            && (entry.Type == VertexGroupType.Custom || entry.Type == VertexGroupType.Mask))
                        {
                            int length = entry.Weights != null ? entry.Weights.Length : 0;
                            var restored = new VertexGroup(change.Name, entry.Type, length);
                            if (length > 0)
                                Array.Copy(entry.Weights, restored.Weights, length);
                            VertexGroups.Groups.Add(restored);
                        }
                        break;
                    }
                    case VertexGroupChangeKind.Modified:
                    {
                        if (!_vertexGroupSnapshot.Entries.TryGetValue(change.Name, out VertexGroupSnapshot.Entry entry))
                            break;

                        VertexGroup group = VertexGroups.Groups.Find(candidate =>
                            candidate.Name == change.Name &&
                            (candidate.Type == VertexGroupType.Custom || candidate.Type == VertexGroupType.Mask));
                        if (group != null && entry.Weights != null && group.Weights != null && entry.Weights.Length == group.Weights.Length)
                            Array.Copy(entry.Weights, group.Weights, entry.Weights.Length);
                        break;
                    }
                    case VertexGroupChangeKind.BoneWeightsChanged:
                        revertBones = true;
                        break;
                }
            }

            if (revertBones)
            {
                var currentBones = new Dictionary<string, VertexGroup>(StringComparer.Ordinal);
                foreach (VertexGroup group in VertexGroups.Groups)
                {
                    if (group.Type == VertexGroupType.Bone && !string.IsNullOrEmpty(group.Name))
                        currentBones[group.Name] = group;
                }

                foreach ((string name, VertexGroupSnapshot.Entry entry) in _vertexGroupSnapshot.Entries)
                {
                    if (entry.Type != VertexGroupType.Bone)
                        continue;

                    int length = entry.Weights != null ? entry.Weights.Length : 0;
                    if (currentBones.TryGetValue(name, out VertexGroup group))
                    {
                        if (group.Weights != null && group.Weights.Length == length)
                            Array.Copy(entry.Weights, group.Weights, length);
                    }
                    else
                    {
                        var restored = new VertexGroup(name, VertexGroupType.Bone, length);
                        if (length > 0)
                            Array.Copy(entry.Weights, restored.Weights, length);
                        VertexGroups.Groups.Add(restored);
                    }
                }

                if (ActiveMesh != null && EditData != null)
                    EditSet.RestoreSavedSkinPayload(FocusedOwnerId);
            }

            VertexGroups.KeepPainted(painted);
            VertexGroups.IsDirty = false;
        }

        void RefreshVertexGroupSnapshot()
        {
            _vertexGroupSnapshot = VertexGroupSnapshot.Capture(VertexGroups);
            // Drop the Restore-brush reference too — it's re-captured lazily on
            // the next non-Restore paint stroke, so after a save/refresh the
            // Restore target tracks the new baseline rather than a stale one.
            PaintRestoreSnapshots = null;
        }

        class VertexGroupSnapshot
        {
            public Dictionary<string, Entry> Entries = new Dictionary<string, Entry>(StringComparer.Ordinal);

            public struct Entry
            {
                public VertexGroupType Type;
                public float[] Weights;
            }

            public static VertexGroupSnapshot Capture(VertexGroupCollection groups)
            {
                var snapshot = new VertexGroupSnapshot();
                if (groups == null)
                    return snapshot;

                foreach (VertexGroup group in groups.Groups)
                {
                    if (group == null || string.IsNullOrEmpty(group.Name))
                        continue;

                    var copy = new float[group.Weights != null ? group.Weights.Length : 0];
                    if (group.Weights != null && group.Weights.Length > 0)
                        Array.Copy(group.Weights, copy, copy.Length);
                    snapshot.Entries[group.Name] = new Entry { Type = group.Type, Weights = copy };
                }

                return snapshot;
            }

            public bool BoneWeightsDiffer(VertexGroupCollection current)
            {
                if (current == null)
                    return false;

                var currentBones = new Dictionary<string, float[]>(StringComparer.Ordinal);
                foreach (VertexGroup group in current.Groups)
                {
                    if (group.Type == VertexGroupType.Bone && !string.IsNullOrEmpty(group.Name))
                        currentBones[group.Name] = group.Weights;
                }

                foreach ((string name, Entry entry) in Entries)
                {
                    if (entry.Type != VertexGroupType.Bone)
                        continue;

                    if (!currentBones.TryGetValue(name, out float[] currentWeights))
                        return true;

                    if (!WeightsEqual(entry.Weights, currentWeights))
                        return true;
                }

                foreach ((string name, float[] weights) in currentBones)
                {
                    if (Entries.TryGetValue(name, out Entry entry) && entry.Type == VertexGroupType.Bone) continue;
                    // "Add Bone Group…" binds an existing renderer bone so it can be painted.
                    // Until something is painted it holds no weight, writes no influence
                    // (SyncBoneGroupsToMesh skips zeros), and is not an edit to report.
                    if (IsAllZero(weights)) continue;
                    return true;
                }

                return false;
            }

            static bool IsAllZero(float[] weights)
            {
                if (weights == null) return true;
                for (int i = 0; i < weights.Length; i++) if (weights[i] != 0f) return false;
                return true;
            }

            public static bool WeightsEqual(float[] a, float[] b)
            {
                if (a == null && b == null)
                    return true;
                if (a == null || b == null || a.Length != b.Length)
                    return false;

                for (int i = 0; i < a.Length; i++)
                {
                    if (a[i] != b[i])
                        return false;
                }

                return true;
            }
        }

        public void ReplaceVertexGroups(VertexGroupCollection newCollection)
        {
            VertexGroup painted = VertexGroups?.ActiveGroup;
            VertexGroups = newCollection ?? new VertexGroupCollection(); EditSet.Owners[FocusedOwnerId].Groups = VertexGroups;
            if (ActiveRenderer is SkinnedMeshRenderer smr && EditData != null)
            {
                // The skin as the file had it, in the session's topology: the topology base, never the
                // origin asset, whose vertices no longer match after an operation (Docs/24).
                VertexGroups.PopulateBoneGroups(TopologyBase ?? ActiveMesh, smr, EditData.Weld);
                if (_humanoidBoneSides == null)
                    _humanoidBoneSides = HumanoidBoneSideResolver.Build(smr);
                VertexGroups.ApplyBonePairs(smr, BonePairs.Cached(smr));
            }
            // The same group stays painted when the new list has exactly one of its name and type; else none.
            VertexGroups.ActiveIndex = painted != null ? VertexGroups.IndexOfOnly(painted.Name, painted.Type) : -1;
            _lastVertexGroupsVersion = VertexGroups.WeightsVersion;
            ToolMaskIndex = ClampGroupIndex(ToolMaskIndex);
            MaskGroupIndex = ClampGroupIndex(MaskGroupIndex);
            MixerMaskGroupIndex = ClampGroupIndex(MixerMaskGroupIndex);
            _maskPreviewGroupIndex = ClampGroupIndex(_maskPreviewGroupIndex);
        }

        // The mask array costs one pass over every welded vertex plus a material-scope probe
        // each, and the Erase and Spatial Smooth brushes ask for it on every mouse-move.
        // Cache it against a signature of everything ToolMaskWeight reads.
        float[] _toolMaskCache;
        int _toolMaskSignature;

        /// <summary>What the last <see cref="GetToolMaskWeights"/> was computed from; 0 with no mask.</summary>
        internal int ToolMaskSignature => _toolMaskCacheValid ? _toolMaskSignature : 0;
        bool _toolMaskCacheValid;

        public float[] GetToolMaskWeights()
        {
            // The current toolbar binds the first owner. Other owner bindings remain independent.
            var focused = EditSet.Owners[FocusedOwnerId];
            focused.ToolMaskIndex = ToolMaskIndex;
            focused.ToolMaskInvert = ToolMaskInvert;
            bool restricted = false;
            int signature = 17;
            unchecked
            {
                foreach (var owner in EditSet.Owners)
                {
                    restricted |= !owner.Editable || !owner.Visible || owner.HasHidden ||
                        owner.MaterialScope.Count > 0 || owner.ToolMaskIndex != -1;
                    signature = signature * 31 + (owner.Visible ? 1 : 0);
                    signature = signature * 31 + (owner.Editable ? 1 : 0);
                    signature = signature * 31 + owner.ToolMaskIndex;
                    signature = signature * 31 + (owner.ToolMaskInvert ? 1 : 0);
                    signature = signature * 31 + (owner.ExclusiveMaterialScope ? 1 : 0);
                    signature = signature * 31 + owner.Groups.Groups.Count;
                    signature = signature * 31 + owner.Groups.WeightsVersion;
                    // Order-independent, and unlike a plain count it still changes when one
                    // selected material slot is swapped for another.
                    foreach (int slot in owner.MaterialScope) signature ^= (slot + 1) * 0x27D4EB2D;
                }
                signature = signature * 31 + (InOwnerContext ? FocusedOwnerId + 1 : 0);
                signature = signature * 31 + (EditSet.Hidden?.Version ?? 0);
            }
            if (!restricted) { _toolMaskCacheValid = false; return null; }

            int count = EditData.Weld.WeldedCount;
            if (_toolMaskCacheValid && _toolMaskSignature == signature &&
                _toolMaskCache != null && _toolMaskCache.Length == count)
                return _toolMaskCache;

            if (_toolMaskCache == null || _toolMaskCache.Length != count) _toolMaskCache = new float[count];
            int offset = InOwnerContext ? EditSet.Data.OwnerWeldedOffsets[FocusedOwnerId] : 0;
            for (int w = 0; w < count; w++) _toolMaskCache[w] = EditSet.ToolMaskWeight(w + offset);
            _toolMaskSignature = signature;
            _toolMaskCacheValid = true;
            return _toolMaskCache;
        }
        public float[] GetMaskWeights() => GetWeldedMaskWeights(MaskGroupIndex);

        /// <summary>
        /// What a tool says when Auto-normalize put back weight it lowered (Docs/51, L-1; the owner's words, 2026-11-27:
        /// "Auto-Normalize is preventing the weight from changing"), with what to do instead.
        /// </summary>
        internal static string AutoNormalizeKeptText(int count) =>
            "Auto-normalize is preventing the weight of " + count.ToString("N0") + (count == 1 ? " vertex" : " vertices")
            + " from changing.\nNo other bone has weight there: paint the bone that should take it first.";

        // The vertices a running stroke's normalizing put back (owner id, local index): said once, when the stroke ends.
        readonly HashSet<long> _normalizeKept = new HashSet<long>();

        /// <summary>A brush or fill's normalizing put back the weight at <paramref name="local"/> on the focused mesh.</summary>
        internal void NoteNormalizeKept(int local) => _normalizeKept.Add(((long)FocusedOwnerId << 32) | (uint)local);

        /// <summary>At a stroke's end: says how many vertices Auto-normalize kept, if any, and forgets them.</summary>
        internal void ReportNormalizeKept()
        {
            int count = _normalizeKept.Count;
            _normalizeKept.Clear();
            ReportNormalizeKept(count, command: false);
        }

        // Paces the warning (Docs/51): a stroke or fill warns from its second time in a short while, never more than a few a minute.
        readonly WarningPacer _normalizeKeptPacer = new WarningPacer();

        /// <summary>The clock the pacing reads, in seconds; tests set it.</summary>
        internal static System.Func<double> WarningClock = () => EditorApplication.timeSinceStartup;

        /// <summary>
        /// Says that Auto-normalize kept <paramref name="count"/> vertices: always on the status bar, and as the full warning
        /// (notification and Console) when <see cref="WarningPacer"/> allows: a <paramref name="command"/> at once, a stroke or
        /// fill from its second time.
        /// </summary>
        internal void ReportNormalizeKept(int count, bool command)
        {
            if (count <= 0) return;
            ReportWarning(AutoNormalizeKeptText(count), _normalizeKeptPacer.Trigger(WarningClock(), command));
        }

        public int AssignSelectionWeights(float weight)
        {
            EditSet.Owners[FocusedOwnerId].WeightOperationMaskIndex = MaskGroupIndex;
            var targets = new List<OwnerGroupReference>();
            foreach (var owner in EditSet.Owners)
                if ((!InOwnerContext || owner.Id == FocusedOwnerId) && owner.Groups.ActiveGroup != null)
                    targets.Add(EditSet.GetGroupReference(owner.Id, owner.Groups.ActiveGroup));
            var selected = new List<int>(); foreach (int w in Selection.Selected) selected.Add(w + (InOwnerContext ? EditSet.Data.OwnerWeldedOffsets[FocusedOwnerId] : 0)); int changed = EditSet.AssignGroupWeights(targets, selected, weight, AutoNormalize, out int kept);
            ReportNormalizeKept(kept, command: true);
            if (changed > 0)
            {
                SkinnedDisplay?.InvalidateBoneWeights();
                MarkOverlayDirty();
                RebuildDisplayComposite();
            }
            return changed;
        }

        float[] _blockedMask = Array.Empty<float>();

        float[] GetWeldedMaskWeights(int groupIndex)
        {
            // One list's operations mask on a mesh without that mask (Docs/50): nothing passes, never "no mask".
            if (groupIndex == BlockedMaskIndex && EditData != null)
            {
                int count = EditData.Weld.WeldedCount;
                if (_blockedMask.Length != count) _blockedMask = new float[count];
                return _blockedMask;
            }
            if (!IsValidMaskIndex(groupIndex))
                return null;

            VertexGroup group = VertexGroups.Groups[groupIndex];
            return group?.Weights;
        }

        bool IsValidMaskIndex(int groupIndex)
        {
            return VertexGroups != null
                && groupIndex >= 0
                && groupIndex < VertexGroups.Groups.Count
                && VertexGroups.Groups[groupIndex] != null
                && VertexGroups.Groups[groupIndex].Type == VertexGroupType.Mask;
        }

        int ClampGroupIndex(int groupIndex)
        {
            if (groupIndex == BlockedMaskIndex) return groupIndex;   // One list's "mask missing here": stays blocked
            if (VertexGroups == null || groupIndex < 0 || groupIndex >= VertexGroups.Groups.Count)
                return -1;
            return groupIndex;
        }

        /// <summary>Any weight write invalidates the tool-mask array, even one this session
        /// does not otherwise act on (a stroke inside an owner-local weight view).</summary>
        internal void InvalidateToolMaskCache() => _toolMaskCacheValid = false;

        public void CommitBoneWeightChanges()
        {
            if (VertexGroups == null || EditData == null || ActiveMesh == null)
                return;

            InvalidateToolMaskCache();
            // Inside a guarded weight event the guard has not yet put disallowed writes back, and
            // rebuilding the skin is a full pass. Mark the owner; the dispatcher or the guard
            // flushes once the event is done.
            if (_deferSkinCommit || (_ownerWeightEvent && InOwnerContext))
            {
                if (ActiveRenderer is SkinnedMeshRenderer) EditSet.Owners[FocusedOwnerId].SkinSyncPending = true;
                return;
            }
            if (ActiveRenderer is SkinnedMeshRenderer) EditSet.MarkSkinWeightsChanged(FocusedOwnerId);
            VertexGroups.IsDirty = true;
            SkinnedDisplay?.InvalidateBoneWeights();
            EditData.MarkBVHDirty();
            MarkOverlayDirty();
            RebuildDisplayComposite();
        }

    }
}
