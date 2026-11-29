using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEngine;

namespace BaviGeometry.MeshEditor.SculptTools
{
    /// <summary>
    /// THE AVERAGE OF EVERYTHING UNDER THE BRUSH, OVER EVERY MESH (2026-11-29, the owner: "'Average' isn't simply one group
    /// it's averaging everything underneath it's brush so the average result isn't accurate/correct on meshes without the
    /// sufficient groups"). With several meshes each mesh's brush runs in its own view and saw only its own vertices, so a
    /// strap over the body averaged the strap alone: its own one bone, and a group it lacked stayed at zero. The dispatcher
    /// now gathers the sums of every mesh's share of the tick once, before the mesh views open
    /// (MeshEditorSceneViewHandler.RunOwnerWeightEvent), and each mesh's Average and Average All take their average here.
    ///
    /// | Rule | Why |
    /// |---|---|
    /// | A bone is the same bone on two meshes when it is the same bone object; with Sync groups by name on, also a bone of that name in another armature (an outfit's own Hips for the avatar's) | The rule Add Missing Bone Groups adds by (MissingBoneGroups.BoneIndexFor), so what is pooled and what is added agree. A name two bones of one armature carry (Sio's two "tail" bones) is never pooled: never guess |
    /// | A mesh with two groups of one bone (an AAO merge) keeps its own average for them | Never two averages into one group, never a guess between them |
    /// | The meshes pooled are the ones the stroke runs on: editable, shown, painting an unlocked group (with Add Missing Bone Groups on, a mesh lacking the painted bone gets it at the press and runs) | A mesh the stroke does not run on is not written, so it is not read either: its share would pull the others toward weights it never takes |
    /// | Average All: one falloff sum per part (direct, X, Y, Z) over every skinned mesh the stroke runs on; a bone a mesh lacks counts as 0 there | The averages of one part still sum to what each vertex holds, so normalizing keeps the blend |
    /// | Average: per bone and part (the painted group's own part, the X partner's), over the meshes whose group of that part is that bone | Each mesh's painted group and partner, as its own stroke splits them |
    /// | Locked groups of the meshes pooled are read, never written | The truest average of what lies under the brush; the brush still writes unlocked groups only |
    /// | Masks, custom groups, a mesh without a skin: their own average, as before | They have no bone to match across meshes |
    /// | Average All gives a skinned mesh the bones it lacks that the average holds where that mesh is reached, when its skin lists the bone (MissingBoneGroups.AddDuringStroke) | Otherwise the strap could never take the body's blend |
    ///
    /// One mesh, "Paint across meshes" off, or only one mesh reached: each sum starts at 0 and takes one mesh's sum, summed in
    /// the order the brush sums it, so the average is the brush's own, bit for bit.
    /// </summary>
    internal sealed class PooledAverages
    {
        internal const int Slots = 4;
        // Average: the painted group's part (direct, with the mirror parts into the painted group itself) and the X partner's.
        internal const int OwnSlot = 0, PartnerSlot = 1;
        const float MinFalloff = 1e-6f;

        /// <summary>For tests: off, every mesh averages its own vertices, as until 2026-11-29.</summary>
        internal static bool AcrossMeshes = true;

        bool _live, _all;
        int _classes;
        readonly Dictionary<VertexGroup, int> _classOf = new Dictionary<VertexGroup, int>();
        readonly Dictionary<object, int> _classOfKey = new Dictionary<object, int>();
        readonly List<Transform> _classBone = new List<Transform>();
        readonly List<string> _className = new List<string>();
        readonly HashSet<string> _ambiguous = new HashSet<string>(System.StringComparer.Ordinal);
        readonly Dictionary<(string, Transform), Transform> _nameInArmature = new Dictionary<(string, Transform), Transform>();
        readonly Dictionary<object, int> _onThisMesh = new Dictionary<object, int>();
        readonly List<Footprint> _ownParts = new List<Footprint>(3);
        readonly Footprint _merged = new Footprint();
        readonly Dictionary<int, int> _mergedAt = new Dictionary<int, int>();
        float[] _sum = new float[0], _falloff = new float[0];
        // Per stroke (BeginStroke): each mesh's avatar root, and the bones a mesh's skin cannot take, so neither is looked
        // up again on every tick.
        readonly Dictionary<int, Transform> _rootOf = new Dictionary<int, Transform>();
        readonly HashSet<(int, string)> _cannotAdd = new HashSet<(int, string)>();
        readonly float[] _slotFalloff = new float[Slots];

        /// <summary>A stroke starts: forget the last stroke's avatar roots and refused bones.</summary>
        internal void BeginStroke()
        {
            _rootOf.Clear();
            _cannotAdd.Clear();
        }

        /// <summary>Sums gathered for the tick running now (the dispatcher clears them when its event ends).</summary>
        internal bool IsLive => _live;
        internal bool AverageAll => _all;
        internal void Clear() => _live = false;

        /// <summary>
        /// The tick's sums over <paramref name="running"/> (the meshes whose Average brush runs this tick), each mesh's share
        /// of the reach as its brush will paint it.
        /// </summary>
        internal void Gather(MeshEditorSession session, bool averageAll, List<int> running, WeightBrushReach reach)
        {
            BuildClasses(session);
            int n = _classes * Slots;
            if (_sum.Length < n) { _sum = new float[n]; _falloff = new float[n]; }
            System.Array.Clear(_sum, 0, n);
            System.Array.Clear(_falloff, 0, n);
            System.Array.Clear(_slotFalloff, 0, Slots);
            foreach (int id in running)
            {
                MeshEditOwner owner = session.EditSet.Owners[id];
                if (!(owner.Renderer is SkinnedMeshRenderer) || id >= reach.MeshCount) continue;
                WeightParts parts = reach.PartsOf(id);
                int welded = owner.LocalData.Weld.WeldedCount;
                if (averageAll)
                {
                    for (int s = 0; s < Slots; s++) AddAll(owner, PartOf(parts, s), s, welded);
                    continue;
                }
                VertexGroupCollection groups = owner.Groups;
                VertexGroup painted = groups.ActiveGroup;
                if (painted == null) continue;
                WeightPaintBrushTool.SplitSingleGroupParts(groups, parts, _ownParts, out VertexGroup partner, out Footprint partnerPart);
                AddSingle(painted, WeightPaintBrushTool.MergeParts(parts.Direct, _ownParts, _merged, _mergedAt), OwnSlot, welded);
                AddSingle(partner, partnerPart, PartnerSlot, welded);
            }
            _all = averageAll;
            _live = true;
        }

        /// <summary>
        /// Average All: each running skinned mesh reached where the average holds a bone it has no group for gets that
        /// bone's group, when its skin lists the bone (MissingBoneGroups.AddDuringStroke; taken back at the end if left empty).
        /// </summary>
        internal void AddMissing(MeshEditorSession session, List<int> running, WeightBrushReach reach)
        {
            if (!_live || !_all) return;
            bool byName = session.SyncActiveGroupByName;
            foreach (int id in running)
            {
                MeshEditOwner owner = session.EditSet.Owners[id];
                if (!(owner.Renderer is SkinnedMeshRenderer) || id >= reach.MeshCount) continue;
                WeightParts parts = reach.PartsOf(id);
                if (parts.IsEmpty) continue;
                for (int c = 0; c < _classes; c++)
                {
                    bool wanted = false;
                    for (int s = 0; s < Slots && !wanted; s++)
                    {
                        Footprint part = PartOf(parts, s);
                        wanted = part != null && part.Count > 0 && _slotFalloff[s] >= MinFalloff && _sum[c * Slots + s] > 0f;
                    }
                    if (!wanted || Holds(owner, c) || _cannotAdd.Contains((id, _className[c]))) continue;
                    int slot = MissingBoneGroups.BoneIndexFor(owner, _classBone[c], _className[c], byName);
                    VertexGroup added = MissingBoneGroups.AddDuringStroke(session, owner, slot);
                    if (added == null) { _cannotAdd.Add((id, _className[c])); continue; }
                    if (!_classOf.ContainsKey(added)) _classOf[added] = c;
                }
            }
        }

        /// <summary>Average: <paramref name="group"/>'s average over its part <paramref name="slot"/> on every mesh, when pooled.</summary>
        internal bool TryAverage(VertexGroup group, int slot, out float average)
        {
            average = 0f;
            if (!_live || _all || group == null || !_classOf.TryGetValue(group, out int c) || c < 0) return false;
            float falloff = _falloff[c * Slots + slot];
            if (falloff < MinFalloff) return false;
            average = _sum[c * Slots + slot] / falloff;
            return true;
        }

        /// <summary>Average All: <paramref name="group"/>'s average over part <paramref name="slot"/> of every mesh (NaN: no weight there), when pooled.</summary>
        internal bool TryAverageAll(VertexGroup group, int slot, out float average)
        {
            average = float.NaN;
            if (!_live || !_all || group == null || !_classOf.TryGetValue(group, out int c) || c < 0) return false;
            float falloff = _slotFalloff[slot];
            if (falloff < MinFalloff) return false;
            float sum = _sum[c * Slots + slot];
            average = sum > 0f ? sum / falloff : float.NaN;
            return true;
        }

        static Footprint PartOf(WeightParts parts, int slot) => slot == 0 ? parts.Direct : parts.Carried(slot - 1);

        bool Holds(MeshEditOwner owner, int c)
        {
            foreach (VertexGroup g in owner.Groups.Groups)
                if (g != null && _classOf.TryGetValue(g, out int at) && at == c) return true;
            return false;
        }

        // Average All: the part's falloff for the common sum, and each bone group's weight in it (as AveragesOver sums them).
        void AddAll(MeshEditOwner owner, Footprint part, int slot, int welded)
        {
            if (part == null || part.Count == 0) return;
            List<VertexGroup> groups = owner.Groups.Groups;
            // The brush's own limit (WritableCount over the unlocked bone groups it averages), so one mesh sums as it does.
            int limit = welded;
            foreach (VertexGroup g in groups)
                if (g != null && g.Type == VertexGroupType.Bone && !g.IsLocked) limit = Mathf.Min(limit, g.Weights.Length);
            float falloffSum = 0f;
            for (int i = 0; i < part.Count; i++)
                if ((uint)part.Welded[i] < (uint)limit) falloffSum += part.Weight[i];
            _slotFalloff[slot] += falloffSum;
            foreach (VertexGroup g in groups)
            {
                if (g == null || g.Type != VertexGroupType.Bone || !_classOf.TryGetValue(g, out int c) || c < 0) continue;
                float[] weights = g.Weights;
                float sum = 0f;
                for (int i = 0; i < part.Count; i++)
                {
                    int w = part.Welded[i];
                    if ((uint)w < (uint)limit) sum += weights[w] * part.Weight[i];
                }
                _sum[c * Slots + slot] += sum;
            }
        }

        // Average: the group's weight and the falloff over its part (as PaintPart sums them).
        void AddSingle(VertexGroup group, Footprint part, int slot, int welded)
        {
            if (group == null || part == null || part.Count == 0 || !_classOf.TryGetValue(group, out int c) || c < 0) return;
            int limit = Mathf.Min(group.Weights.Length, welded);
            float[] weights = group.Weights;
            float weightedSum = 0f, falloffSum = 0f;
            for (int i = 0; i < part.Count; i++)
            {
                int w = part.Welded[i];
                if ((uint)w >= (uint)limit) continue;
                float f = part.Weight[i];
                weightedSum += weights[w] * f;
                falloffSum += f;
            }
            _sum[c * Slots + slot] += weightedSum;
            _falloff[c * Slots + slot] += falloffSum;
        }

        /// <summary>Which bone each bone group of every mesh is (see the table above); -1 for a group that keeps its own average.</summary>
        void BuildClasses(MeshEditorSession session)
        {
            _classOf.Clear();
            _classOfKey.Clear();
            _classBone.Clear();
            _className.Clear();
            _ambiguous.Clear();
            _nameInArmature.Clear();
            _classes = 0;
            bool byName = session.SyncActiveGroupByName;
            IReadOnlyList<MeshEditOwner> owners = session.EditSet.Owners;
            if (byName)
                foreach (MeshEditOwner owner in owners)
                {
                    if (!(owner.Renderer is SkinnedMeshRenderer smr)) continue;
                    if (!_rootOf.TryGetValue(owner.Id, out Transform root)) _rootOf[owner.Id] = root = BoneAvatarRoot.Of(smr, out _);
                    foreach (VertexGroup g in owner.Groups.Groups)
                    {
                        Transform bone = BoneOf(owner, g);
                        if (bone == null) continue;
                        var at = (g.Name, MissingBoneGroups.ArmatureOf(bone, root));
                        if (_nameInArmature.TryGetValue(at, out Transform seen)) { if (seen != bone) _ambiguous.Add(g.Name); }
                        else _nameInArmature[at] = bone;
                    }
                }
            foreach (MeshEditOwner owner in owners)
            {
                if (!(owner.Renderer is SkinnedMeshRenderer)) continue;
                _onThisMesh.Clear();
                foreach (VertexGroup g in owner.Groups.Groups)
                {
                    object key = KeyOf(owner, g, byName);
                    if (key != null) _onThisMesh[key] = _onThisMesh.TryGetValue(key, out int k) ? k + 1 : 1;
                }
                foreach (VertexGroup g in owner.Groups.Groups)
                {
                    object key = KeyOf(owner, g, byName);
                    if (key == null || _onThisMesh[key] > 1) { if (g != null) _classOf[g] = -1; continue; }
                    if (!_classOfKey.TryGetValue(key, out int c))
                    {
                        c = _classes++;
                        _classOfKey[key] = c;
                        _classBone.Add(BoneOf(owner, g));
                        _className.Add(g.Name);
                    }
                    _classOf[g] = c;
                }
            }
        }

        object KeyOf(MeshEditOwner owner, VertexGroup g, bool byName)
        {
            Transform bone = BoneOf(owner, g);
            if (bone == null) return null;
            if (!byName) return bone;
            return _ambiguous.Contains(g.Name) ? null : g.Name;
        }

        static Transform BoneOf(MeshEditOwner owner, VertexGroup g)
        {
            if (g == null || g.Type != VertexGroupType.Bone || string.IsNullOrEmpty(g.Name)) return null;
            return (uint)g.BoneIndex < (uint)owner.Bones.Length ? owner.Bones[g.BoneIndex] : null;
        }
    }
}
