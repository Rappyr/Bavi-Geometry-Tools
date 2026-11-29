using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BaviGeometry.Common;
using Unity.Collections;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// Algorithm used for weight smoothing operations (both brush and button).
    /// </summary>
    public enum WeightSmoothAlgorithm
    {
        /// <summary>Standard uniform Laplacian: averages with 1-ring neighbors.</summary>
        Laplacian,
        /// <summary>Taubin λ|μ: alternating shrink/inflate steps. Prevents valley artifacts.</summary>
        Taubin,
        /// <summary>Bilateral: value-aware smoothing that preserves sharp weight boundaries.</summary>
        Bilateral,
        /// <summary>Median filter: replaces with median of neighbors. Removes spike noise.</summary>
        Median
    }

    /// <summary>
    /// Manages all vertex groups (custom + bone) for a mesh editing session.
    /// </summary>
    public class VertexGroupCollection
    {
        public List<VertexGroup> Groups { get; private set; } = new List<VertexGroup>();
        public int ActiveIndex = -1;
        public VertexGroup ActiveGroup => ActiveIndex >= 0 && ActiveIndex < Groups.Count ? Groups[ActiveIndex] : null;

        /// <summary>
        /// True when any group weights have been modified since the last save/load.
        /// </summary>
        public bool IsDirty
        {
            get => _isDirty;
            set
            {
                _isDirty = value;
                if (value) WeightsVersion++;
            }
        }
        bool _isDirty;

        /// <summary>
        /// Monotonically increasing counter bumped every time IsDirty transitions to true.
        /// External consumers (e.g. the display-composite recompute) can compare against
        /// a cached value to detect any weight-painting / weight-mutating change without
        /// needing per-group event subscriptions.
        /// </summary>
        public int WeightsVersion { get; private set; }

        /// <summary>
        /// These groups after a topology operation (Docs/24, "What is carried", rows 3 and 4): new
        /// group objects, in the same order, with the same names, types, bone indices, locks and
        /// sides, the same active index, dirty flag and weights version; each group's weights
        /// gathered by <paramref name="weldedMap"/> (for each new welded vertex, the welded vertex it
        /// comes from), or copied when it is null. New objects, so the session the operation
        /// suspends keeps its own groups untouched for Ctrl+Z.
        /// </summary>
        /// <param name="newOfOld">Filled with each old group's new object, for the references kept by group (ids, masks).</param>
        internal VertexGroupCollection Gathered(int[] weldedMap, Dictionary<VertexGroup, VertexGroup> newOfOld = null)
        {
            var copy = new VertexGroupCollection { ActiveIndex = ActiveIndex };
            foreach (VertexGroup group in Groups)
            {
                if (group == null) { copy.Groups.Add(null); continue; }
                var gathered = new VertexGroup(group.Name, group.Type, 0)
                {
                    Weights = GatherWeights(group.Weights, weldedMap),
                    BoneIndex = group.BoneIndex,
                    IsLocked = group.IsLocked,
                    DetectedSide = group.DetectedSide
                };
                copy.Groups.Add(gathered);
                if (newOfOld != null) newOfOld[group] = gathered;
            }
            copy._isDirty = _isDirty;
            copy.WeightsVersion = WeightsVersion;
            return copy;
        }

        /// <summary>One welded array through a topology operation's welded map; a copy when the map is null.</summary>
        internal static float[] GatherWeights(float[] weights, int[] weldedMap)
        {
            if (weights == null) return null;
            if (weldedMap == null) return (float[])weights.Clone();
            var result = new float[weldedMap.Length];
            for (int w = 0; w < weldedMap.Length; w++) result[w] = weights[weldedMap[w]];
            return result;
        }

        /// <summary>
        /// Create a new custom group with all weights initialized to 0.
        /// </summary>
        public VertexGroup AddCustomGroup(string name, int weldedCount)
        {
            var group = new VertexGroup(name, VertexGroupType.Custom, weldedCount);
            Groups.Add(group);
            if (ActiveIndex < 0) ActiveIndex = Groups.Count - 1;
            IsDirty = true;
            return group;
        }

        /// <summary>
        /// Create a new mask group with all weights initialized to 0.
        /// Automatically appends a numeric suffix (.001, .002, etc.) if a group with the same name already exists.
        /// </summary>
        public VertexGroup AddMaskGroup(string name, int weldedCount)
        {
            name = MakeUniqueName(name);
            var group = new VertexGroup(name, VertexGroupType.Mask, weldedCount);
            Groups.Add(group);
            if (ActiveIndex < 0) ActiveIndex = Groups.Count - 1;
            IsDirty = true;
            return group;
        }

        string MakeUniqueName(string baseName)
        {
            bool exists = false;
            for (int i = 0; i < Groups.Count; i++)
                if (Groups[i].Name == baseName) { exists = true; break; }
            if (!exists) return baseName;

            for (int n = 1; n < 1000; n++)
            {
                string candidate = baseName + "." + n.ToString("D3");
                bool taken = false;
                for (int i = 0; i < Groups.Count; i++)
                    if (Groups[i].Name == candidate) { taken = true; break; }
                if (!taken) return candidate;
            }
            return baseName + "_" + System.Guid.NewGuid().ToString("N").Substring(0, 6);
        }

        /// <summary>
        /// Remove a group by index. Only custom and mask groups can be removed.
        /// </summary>
        public bool RemoveGroup(int index)
        {
            if (index < 0 || index >= Groups.Count) return false;
            if (Groups[index].Type == VertexGroupType.Bone) return false;

            VertexGroup painted = ActiveGroup;
            Groups.RemoveAt(index);
            KeepPainted(painted);
            IsDirty = true;
            return true;
        }

        /// <summary>
        /// Remove a bone group that carries no weight at all: one Add Missing Bone Groups added for a stroke that left it
        /// empty (MissingBoneGroups). A bone group with any weight is the skin's and is never removed here.
        /// <paramref name="markUnsaved"/> off: the group is taken back at the end of the stroke that added it, which never
        /// marked the mesh changed either, so a mesh the stroke never reached is not left marked (2026-11-29).
        /// </summary>
        internal bool RemoveEmptyBoneGroup(int index, bool markUnsaved = true)
        {
            if (index < 0 || index >= Groups.Count || Groups[index].Type != VertexGroupType.Bone) return false;
            foreach (float w in Groups[index].Weights) if (w > 0f) return false;
            VertexGroup painted = ActiveGroup;
            Groups.RemoveAt(index);
            KeepPainted(painted);
            if (markUnsaved) IsDirty = true;
            return true;
        }

        /// <summary>
        /// Point <see cref="ActiveIndex"/> back at the painted group after the list changed (2026-11-25): a row removed
        /// above it no longer moves the brush onto another group. A bone group rebuilt from the skin is found again by
        /// its bone (the same bone index and name); a removed group leaves no group painted, never a neighbor.
        /// </summary>
        public void KeepPainted(VertexGroup painted)
        {
            if (painted == null) { ActiveIndex = -1; return; }
            int at = Groups.IndexOf(painted);
            if (at < 0 && painted.Type == VertexGroupType.Bone)
                at = Groups.FindIndex(g => g != null && g.Type == VertexGroupType.Bone && g.BoneIndex == painted.BoneIndex && g.Name == painted.Name);
            ActiveIndex = at;
        }

        /// <summary>
        /// The one group named exactly <paramref name="name"/> of <paramref name="type"/>, or -1 when there is none or
        /// more than one (an AAO-merged mesh can hold several bones of one name: never guess between them).
        /// </summary>
        public int IndexOfOnly(string name, VertexGroupType type)
        {
            int found = -1;
            for (int i = 0; i < Groups.Count; i++)
            {
                if (Groups[i] == null || Groups[i].Type != type || !string.Equals(Groups[i].Name, name, StringComparison.Ordinal)) continue;
                if (found >= 0) return -1;
                found = i;
            }
            return found;
        }

        /// <summary>
        /// Populate bone groups by reading all bone weights from a SkinnedMeshRenderer.
        /// Creates one VertexGroup per bone. Existing bone groups are replaced.
        /// </summary>
        public void PopulateBoneGroups(Mesh mesh, SkinnedMeshRenderer smr, WeldMap weld)
        {
            if (mesh == null || smr == null || weld == null) return;

            // Remove existing bone groups; the painted group is found again below (KeepPainted)
            VertexGroup painted = ActiveGroup;
            Groups.RemoveAll(g => g.Type == VertexGroupType.Bone);

            var bones = smr.bones;
            if (bones == null || bones.Length == 0) { KeepPainted(painted); return; }

            var bonesPerVertex = mesh.GetBonesPerVertex();
            var allBoneWeights = mesh.GetAllBoneWeights();

            // Create a group per bone
            var boneGroups = new VertexGroup[bones.Length];
            for (int b = 0; b < bones.Length; b++)
            {
                string boneName = bones[b] != null ? bones[b].name : $"Bone {b}";
                boneGroups[b] = new VertexGroup(boneName, VertexGroupType.Bone, weld.WeldedCount);
                boneGroups[b].BoneIndex = b;
            }

            // Read bone weights and map to welded indices
            int weightIdx = 0;
            for (int v = 0; v < bonesPerVertex.Length; v++)
            {
                int weldedIdx = weld.OriginalToWelded[v];
                int count = bonesPerVertex[v];
                for (int j = 0; j < count; j++)
                {
                    var bw = allBoneWeights[weightIdx++];
                    // Take the max weight across split copies for this welded vertex
                    if (bw.weight > boneGroups[bw.boneIndex].Weights[weldedIdx])
                        boneGroups[bw.boneIndex].Weights[weldedIdx] = bw.weight;
                }
            }

            // Only add bone groups that have non-zero weights
            for (int b = 0; b < boneGroups.Length; b++)
            {
                bool hasWeight = false;
                for (int w = 0; w < boneGroups[b].Weights.Length; w++)
                {
                    if (boneGroups[b].Weights[w] > 0f) { hasWeight = true; break; }
                }
                if (hasWeight)
                    Groups.Add(boneGroups[b]);
            }
            KeepPainted(painted);
        }

        /// <summary>
        /// Set weight on the active group for all selected vertices.
        /// </summary>
        public void AssignFromSelection(VertexSelection sel, float weight)
        {
            var group = ActiveGroup;
            if (group == null || group.IsLocked) return;

            foreach (int w in sel.Selected)
                group.SetWeight(w, weight);

            IsDirty = true;
        }

        /// <summary>
        /// Set weight to 0 for all selected vertices on the active group.
        /// </summary>
        public void RemoveFromSelection(VertexSelection sel)
        {
            AssignFromSelection(sel, 0f);
        }

        /// <summary>
        /// Select all vertices whose active group weight exceeds a threshold.
        /// </summary>
        public void SelectFromGroup(VertexSelection sel, float threshold = 0f)
        {
            var group = ActiveGroup;
            if (group == null) return;

            for (int w = 0; w < group.Weights.Length; w++)
            {
                if (group.Weights[w] > threshold)
                    sel.Select(w);
            }
        }

        /// <summary>
        /// Deselect all vertices that have weight > 0 on the active group.
        /// </summary>
        public void DeselectFromGroup(VertexSelection sel)
        {
            var group = ActiveGroup;
            if (group == null) return;

            for (int w = 0; w < group.Weights.Length; w++)
            {
                if (group.Weights[w] > 0f)
                    sel.Deselect(w);
            }
        }

        /// <summary>
        /// Returns true if there are any custom groups.
        /// </summary>
        public bool HasCustomGroups()
        {
            foreach (var g in Groups)
                if (g.Type == VertexGroupType.Custom) return true;
            return false;
        }

        /// <summary>
        /// Write all bone group weights back to the mesh's bone weight arrays.
        /// Call after modifying bone group weights so the skinning updates.
        /// </summary>
        public void SyncBoneGroupsToMesh(Mesh mesh, WeldMap weld)
        {
            if (mesh == null || weld == null) return;

            var boneGroups = new List<VertexGroup>();
            foreach (var g in Groups)
                if (g.Type == VertexGroupType.Bone)
                    boneGroups.Add(g);

            if (boneGroups.Count == 0) return;

            int groupCount = boneGroups.Count;
            var groupWeights = new float[groupCount][];
            var groupBones = new int[groupCount];
            for (int g = 0; g < groupCount; g++)
            {
                groupWeights[g] = boneGroups[g].Weights;
                groupBones[g] = boneGroups[g].BoneIndex;
            }

            // Every split copy of a welded vertex reads the same welded weights, so each welded
            // vertex is resolved once. Vertices are independent, so they resolve in parallel.
            // Per vertex the rule is unchanged: collect non-zero weights in group order, sort by
            // weight descending with the same comparison, keep the top four, normalise. That
            // keeps the output identical, including the order of equal weights.
            int weldedCount = weld.WeldedCount;
            var resolvedCount = new byte[weldedCount];
            var resolvedBone = new int[weldedCount * MaxInfluences];
            var resolvedWeight = new float[weldedCount * MaxInfluences];
            Parallel.For(0, weldedCount, () => new List<(int boneIndex, float weight)>(8), (w, _, weights) =>
            {
                weights.Clear();
                for (int g = 0; g < groupCount; g++)
                {
                    float value = groupWeights[g][w];
                    if (value > 0f)
                        weights.Add((groupBones[g], value));
                }

                weights.Sort(ByWeightDescending);
                int count = Math.Min(weights.Count, MaxInfluences);
                int slot = w * MaxInfluences;

                if (count == 0)
                {
                    // Fallback: keep at least one bone with weight 1
                    resolvedBone[slot] = 0;
                    resolvedWeight[slot] = 1f;
                    resolvedCount[w] = 1;
                    return weights;
                }

                // Normalize
                float total = 0f;
                for (int i = 0; i < count; i++) total += weights[i].weight;
                for (int i = 0; i < count; i++)
                {
                    resolvedBone[slot + i] = weights[i].boneIndex;
                    resolvedWeight[slot + i] = weights[i].weight / total;
                }
                resolvedCount[w] = (byte)count;
                return weights;
            }, _ => { });

            int vertexCount = mesh.vertexCount;
            var bonesPerVertex = new byte[vertexCount];
            int influenceCount = 0;
            for (int v = 0; v < vertexCount; v++)
            {
                byte count = resolvedCount[weld.OriginalToWelded[v]];
                bonesPerVertex[v] = count;
                influenceCount += count;
            }

            var boneWeights = new BoneWeight1[influenceCount];
            int next = 0;
            for (int v = 0; v < vertexCount; v++)
            {
                int w = weld.OriginalToWelded[v];
                int slot = w * MaxInfluences;
                for (int i = 0; i < resolvedCount[w]; i++)
                    boneWeights[next++] = new BoneWeight1 { boneIndex = resolvedBone[slot + i], weight = resolvedWeight[slot + i] };
            }

            using (var bpvNative = new NativeArray<byte>(bonesPerVertex, Allocator.Temp))
            using (var bwNative = new NativeArray<BoneWeight1>(boneWeights, Allocator.Temp))
                mesh.SetBoneWeights(bpvNative, bwNative);
        }

        const int MaxInfluences = 4;

        // Same comparison the sort has always used, held once so no delegate is made per vertex.
        static readonly Comparison<(int boneIndex, float weight)> ByWeightDescending =
            (a, b) => b.weight.CompareTo(a.weight);

        // ──────────────────────────────────────────────────
        // Weight Utility Operations
        // ──────────────────────────────────────────────────

        /// <summary>
        /// Normalize all bone group weights per-vertex so they sum to 1.
        /// Respects IsLocked: locked groups keep their weights unchanged;
        /// only unlocked groups are rescaled to fill the remaining budget.
        ///
        /// When <paramref name="activeGroup"/> is a non-locked bone group, that
        /// group's value is treated as authoritative (prioritize-active) — see
        /// <see cref="NormalizeBoneWeightsAtVertex"/>. When null, plain
        /// proportional normalize is used (the legacy behaviour, e.g. the
        /// inspector's Normalize button and internal Mirror/Flip/Copy ops).
        /// </summary>
        /// <returns>How many vertices it put back a lowered weight at (<see cref="NormalizeBoneWeightsAtVertex"/>).</returns>
        public int NormalizeAllBoneWeights(VertexGroup activeGroup = null) => NormalizeAllBoneWeights(activeGroup, null);

        /// <summary>
        /// As above; with <paramref name="activeBefore"/> (the active group's weights before the tool wrote) a vertex is
        /// counted only where the tool lowered the weight. Without it every put-back vertex of the mesh counted, also one
        /// the tool never touched or raised (an imported lone 0.9999 snapped to 1): one Flood Fill warned falsely (2026-11-27).
        /// </summary>
        public int NormalizeAllBoneWeights(VertexGroup activeGroup, float[] activeBefore)
        {
            var lockedGroups = new List<VertexGroup>();
            var unlockedGroups = new List<VertexGroup>();
            foreach (var g in Groups)
            {
                if (g.Type != VertexGroupType.Bone) continue;
                if (g.IsLocked) lockedGroups.Add(g);
                else unlockedGroups.Add(g);
            }

            if (unlockedGroups.Count == 0) return 0;

            bool hasActive = activeGroup != null
                && activeGroup.Type == VertexGroupType.Bone
                && !activeGroup.IsLocked
                && unlockedGroups.Contains(activeGroup);

            int kept = 0;
            int weldedCount = unlockedGroups[0].Weights.Length;
            VertexGroup active = hasActive ? activeGroup : null;
            for (int w = 0; w < weldedCount; w++)
            {
                float written = active != null ? active.Weights[w] : 0f;
                if (NormalizeBoneWeightsAtVertex(w, lockedGroups, unlockedGroups, active)
                    && (activeBefore == null || (w < activeBefore.Length && written < activeBefore[w] - 1e-6f)))
                    kept++;
            }

            IsDirty = true;
            return kept;
        }

        /// <summary>
        /// Per-vertex bone-weight normalization shared by the inspector button,
        /// the fill tools, and the weight-paint brushes.
        ///
        /// When <paramref name="activeGroup"/> is non-null it is treated as the
        /// authoritative painted group: its value is clamped to the available
        /// budget and preserved verbatim, and only the remaining budget is
        /// redistributed across the other unlocked groups (so painting toward
        /// 1/0 actually reaches 1/0). When null, all unlocked groups are scaled
        /// proportionally to fill the budget.
        ///
        /// <paramref name="activeGroup"/>, when set, must already be present in
        /// <paramref name="unlockedGroups"/> — callers resolve that.
        ///
        /// Returns true when it put back a weight the painted group was lowered by: no other
        /// unlocked bone group holds weight at this vertex, so the rest has nowhere to go and the
        /// painted group takes the whole budget again (Docs/51; the tools then say so).
        /// </summary>
        internal static bool NormalizeBoneWeightsAtVertex(int w,
            List<VertexGroup> lockedGroups, List<VertexGroup> unlockedGroups,
            VertexGroup activeGroup)
        {
            float lockedSum = 0f;
            for (int i = 0; i < lockedGroups.Count; i++)
                lockedSum += lockedGroups[i].Weights[w];

            float budget = Mathf.Max(0f, 1f - lockedSum);

            if (activeGroup == null)
            {
                float unlockedSum = 0f;
                for (int i = 0; i < unlockedGroups.Count; i++)
                    unlockedSum += unlockedGroups[i].Weights[w];

                if (unlockedSum < 1e-6f)
                {
                    for (int i = 0; i < unlockedGroups.Count; i++)
                        unlockedGroups[i].Weights[w] = 0f;
                    return false;
                }

                float scale = budget / unlockedSum;
                for (int i = 0; i < unlockedGroups.Count; i++)
                    unlockedGroups[i].Weights[w] *= scale;
                return false;
            }

            // Prioritize-active: the painted group's value is authoritative.
            float activeWeight = Mathf.Clamp(activeGroup.Weights[w], 0f, budget);
            activeGroup.Weights[w] = activeWeight;
            float remaining = budget - activeWeight;

            float otherSum = 0f;
            for (int i = 0; i < unlockedGroups.Count; i++)
            {
                if (unlockedGroups[i] == activeGroup) continue;
                otherSum += unlockedGroups[i].Weights[w];
            }

            if (otherSum < 1e-6f)
            {
                // No other influence can hold the remainder — active absorbs it.
                bool keptBack = activeWeight < budget - 1e-6f;
                activeGroup.Weights[w] = budget;
                for (int i = 0; i < unlockedGroups.Count; i++)
                    if (unlockedGroups[i] != activeGroup)
                        unlockedGroups[i].Weights[w] = 0f;
                return keptBack;
            }

            float redistScale = remaining / otherSum;
            for (int i = 0; i < unlockedGroups.Count; i++)
            {
                if (unlockedGroups[i] == activeGroup) continue;
                unlockedGroups[i].Weights[w] *= redistScale;
            }
            return false;
        }

        /// <summary>
        /// Normalizes vertex <paramref name="w"/> where a mirrored stroke painted both the active bone <paramref name="a"/> and
        /// its partner <paramref name="b"/> (2026-11-28, the owner's "Blend both"): the two keep what was painted, side by
        /// side; if together they pass the budget (1 less the locked groups) they share it in proportion; the other unlocked
        /// bones make room. With no other bone to take the rest, the two absorb it in proportion (evenly when both are 0).
        /// On the center line, where both sides paint the same amount, the two come out equal.
        /// Returns true when it put back weight the two were lowered to (no other bone holds weight there; Docs/51).
        /// </summary>
        internal static bool NormalizeBoneWeightsTogetherAtVertex(int w,
            List<VertexGroup> lockedGroups, List<VertexGroup> unlockedGroups, VertexGroup a, VertexGroup b)
        {
            float lockedSum = 0f;
            for (int i = 0; i < lockedGroups.Count; i++)
                lockedSum += lockedGroups[i].Weights[w];
            float budget = Mathf.Max(0f, 1f - lockedSum);

            float pa = Mathf.Clamp(a.Weights[w], 0f, budget);
            float pb = Mathf.Clamp(b.Weights[w], 0f, budget);
            float painted = pa + pb;
            if (painted > budget)
            {
                float scale = budget / painted;
                pa *= scale;
                pb *= scale;
                painted = budget;
            }

            float otherSum = 0f;
            for (int i = 0; i < unlockedGroups.Count; i++)
                if (unlockedGroups[i] != a && unlockedGroups[i] != b) otherSum += unlockedGroups[i].Weights[w];

            if (otherSum < 1e-6f)
            {
                // No other influence can hold the remainder: the two absorb it.
                bool keptBack = painted < budget - 1e-6f;
                if (painted > 1e-6f) { pa *= budget / painted; pb *= budget / painted; }
                else { pa = pb = budget * 0.5f; }
                a.Weights[w] = pa;
                b.Weights[w] = pb;
                for (int i = 0; i < unlockedGroups.Count; i++)
                    if (unlockedGroups[i] != a && unlockedGroups[i] != b) unlockedGroups[i].Weights[w] = 0f;
                return keptBack;
            }

            a.Weights[w] = pa;
            b.Weights[w] = pb;
            float redistScale = (budget - painted) / otherSum;
            for (int i = 0; i < unlockedGroups.Count; i++)
                if (unlockedGroups[i] != a && unlockedGroups[i] != b) unlockedGroups[i].Weights[w] *= redistScale;
            return false;
        }

        /// <summary>
        /// Set to 0 any weight below threshold on the active group.
        /// </summary>
        public void CleanWeights(float threshold)
        {
            var group = ActiveGroup;
            if (group == null || group.IsLocked) return;

            for (int w = 0; w < group.Weights.Length; w++)
            {
                if (group.Weights[w] > 0f && group.Weights[w] < threshold)
                    group.Weights[w] = 0f;
            }

            IsDirty = true;
        }

        /// <summary>
        /// Invert weights (w = 1 - w) for the active group.
        /// </summary>
        public void InvertWeights()
        {
            var group = ActiveGroup;
            if (group == null || group.IsLocked) return;

            for (int w = 0; w < group.Weights.Length; w++)
                group.Weights[w] = 1f - group.Weights[w];

            IsDirty = true;
        }

        /// <summary>
        /// Mirror Across: copy weights from positive-side vertices to their negative-side mirrors.
        /// Center vertices keep their weight.
        /// </summary>
        public void MirrorAcrossWeights(int groupIndex, SymmetryMap map)
        {
            if (groupIndex < 0 || groupIndex >= Groups.Count) return;
            var group = Groups[groupIndex];
            if (group.IsLocked || map == null || !map.IsBuilt) return;

            var processed = new HashSet<long>(new LongKeyComparer());

            // `MirrorPairs` is an int array now, one entry per welded vertex with -1 for a vertex
            // that has no mirror, where it used to be a dictionary holding an entry only for the
            // matched ones. Skipping -1 visits the same vertices the foreach did; the pair-key set
            // still decides each pair once, so which member of a pair is seen first cannot matter.
            int[] pairs = map.MirrorPairs;
            for (int a = 0; a < pairs.Length; a++)
            {
                int b = pairs[a];
                if (b < 0 || a == b) continue;

                int lo = a < b ? a : b;
                int hi = a < b ? b : a;
                long pairKey = ((long)lo << 32) | (uint)hi;
                if (!processed.Add(pairKey)) continue;

                if (map.SideLabels[a] == VertexSide.Positive && map.SideLabels[b] == VertexSide.Negative)
                    group.Weights[b] = group.Weights[a];
                else if (map.SideLabels[b] == VertexSide.Positive && map.SideLabels[a] == VertexSide.Negative)
                    group.Weights[a] = group.Weights[b];
            }

            IsDirty = true;
        }

        /// <summary>
        /// Flip: swap weights between each mirror pair (positive ↔ negative).
        /// Center vertices keep their weight.
        /// </summary>
        public void FlipWeights(int groupIndex, SymmetryMap map)
        {
            if (groupIndex < 0 || groupIndex >= Groups.Count) return;
            var group = Groups[groupIndex];
            if (group.IsLocked || map == null || !map.IsBuilt) return;

            var processed = new HashSet<long>(new LongKeyComparer());

            // See MirrorAcrossWeights for why the array walk visits the same pairs the dictionary
            // foreach did. A swap does not care which member of the pair it reaches first either.
            int[] pairs = map.MirrorPairs;
            for (int a = 0; a < pairs.Length; a++)
            {
                int b = pairs[a];
                if (b < 0 || a == b) continue;

                int lo = a < b ? a : b;
                int hi = a < b ? b : a;
                long pairKey = ((long)lo << 32) | (uint)hi;
                if (!processed.Add(pairKey)) continue;

                float tmp = group.Weights[a];
                group.Weights[a] = group.Weights[b];
                group.Weights[b] = tmp;
            }

            IsDirty = true;
        }

        /// <summary>
        /// Legacy wrapper — mirrors active group (positive → negative).
        /// </summary>
        public void MirrorWeights(SymmetryMap map)
        {
            if (ActiveGroup == null) return;
            MirrorAcrossWeights(ActiveIndex, map);
        }

        /// <summary>
        /// Duplicate a group with "_copy" suffix. Refuses to duplicate Bone-type
        /// groups: bones are bound 1:1 to skeleton entries via BoneIndex, so a
        /// duplicate would either alias the same bone (semantically meaningless)
        /// or become an orphan with no real bone behind it.
        /// </summary>
        public VertexGroup CopyGroup(int index)
        {
            if (index < 0 || index >= Groups.Count) return null;

            var src = Groups[index];
            if (src.Type == VertexGroupType.Bone)
            {
                UnityEngine.Debug.LogWarning(
                    $"[Mesh Editor] Refusing to duplicate Bone group '{src.Name}' — " +
                    "bone groups are tied to skeleton entries and cannot be cloned.");
                return null;
            }
            var copy = new VertexGroup(src.Name + "_copy", src.Type, src.Weights.Length);
            System.Array.Copy(src.Weights, copy.Weights, src.Weights.Length);
            copy.BoneIndex = src.BoneIndex;
            Groups.Add(copy);
            return copy;
        }

        /// <summary>
        /// Lock all groups (bone + custom).
        /// </summary>
        public void LockAll(VertexGroupType? only = null) => SetLocked(true, only);

        /// <summary>
        /// Unlock all groups (bone + custom).
        /// </summary>
        public void UnlockAll(VertexGroupType? only = null) => SetLocked(false, only);

        void SetLocked(bool locked, VertexGroupType? only)
        {
            foreach (var g in Groups)
                if (IsOfKind(g, only)) g.IsLocked = locked;
        }

        /// <summary>
        /// Which groups a bulk lock takes: one named kind, or bone and custom groups when no kind
        /// is named. A mask is never locked by accident alongside the bones.
        /// </summary>
        public static bool IsOfKind(VertexGroup group, VertexGroupType? only) =>
            only.HasValue ? group.Type == only.Value : group.Type != VertexGroupType.Mask;

        /// <summary>
        /// Lock every group of one kind except <paramref name="spare"/> — Blender's "lock all
        /// except active" workflow. The spared row is the painted group on the Bones view and the
        /// tool mask on the Masks view, and those are not the same index.
        /// </summary>
        public void LockAllExceptActive(VertexGroupType? only = null, int spare = -1)
        {
            if (spare < 0) spare = ActiveIndex;
            for (int i = 0; i < Groups.Count; i++)
                if (IsOfKind(Groups[i], only)) Groups[i].IsLocked = i != spare;
        }

        /// <summary>
        /// Clean weights below threshold on a specific group (by index).
        /// </summary>
        public void CleanWeightsOnGroup(int groupIndex, float threshold)
        {
            if (groupIndex < 0 || groupIndex >= Groups.Count) return;
            var group = Groups[groupIndex];
            if (group.IsLocked) return;

            for (int w = 0; w < group.Weights.Length; w++)
            {
                if (group.Weights[w] > 0f && group.Weights[w] < threshold)
                    group.Weights[w] = 0f;
            }
            IsDirty = true;
        }

        /// <summary>
        /// Invert weights on a specific group (by index).
        /// </summary>
        public void InvertWeightsOnGroup(int groupIndex)
        {
            if (groupIndex < 0 || groupIndex >= Groups.Count) return;
            var group = Groups[groupIndex];
            if (group.IsLocked) return;

            for (int w = 0; w < group.Weights.Length; w++)
                group.Weights[w] = 1f - group.Weights[w];
            IsDirty = true;
        }

        BonePairs _pairs;
        Transform[] _pairBones;

        /// <summary>The avatar's bone pairs these groups read, or null before <see cref="ApplyBonePairs"/>.</summary>
        public BonePairs BonePairs => _pairs;

        /// <summary>
        /// Read left and right from the avatar's bone pairs (<see cref="BonePairs"/>, Docs/49) for the weight mirror.
        /// <see cref="VertexGroup.DetectedSide"/> stays as before (humanoid map, then names): Grab's twin rule reads it.
        /// </summary>
        public void ApplyBonePairs(SkinnedMeshRenderer smr, BonePairs pairs)
        {
            if (smr == null) return;
            ApplyHumanoidSideClassification(smr, HumanoidBoneSideResolver.Build(smr));
            _pairs = pairs;
            _pairBones = smr.bones;
        }

        /// <summary>The side the bone pairs give a bone group by its place; Unknown before the pairs are read.</summary>
        BoneSide PairSide(VertexGroup g) => _pairs != null && g.Type == VertexGroupType.Bone ? _pairs.Side(BoneOf(g)) : BoneSide.Unknown;

        Transform BoneOf(VertexGroup g) =>
            _pairBones != null && g.BoneIndex >= 0 && g.BoneIndex < _pairBones.Length ? _pairBones[g.BoneIndex] : null;

        int GroupOfBone(Transform bone)
        {
            if (bone == null) return -1;
            for (int i = 0; i < Groups.Count; i++)
                if (Groups[i] != null && Groups[i].Type == VertexGroupType.Bone && BoneOf(Groups[i]) == bone) return i;
            return -1;
        }

        /// <summary>
        /// The group across from this one for L/R mirroring, or -1. A bone group reads the avatar's bone pairs
        /// (<see cref="ApplyBonePairs"/>): its partner bone's group on this mesh, or -1 when the bone has no partner or
        /// the partner carries no weights here. Never the first group of the other side (before 2.1.0 it was, and
        /// painting Airi's <c>Left arm</c> wrote into <c>Right shoulder</c>). Other groups, and bone groups before the
        /// pairs are read, go by the L/R name rules (<see cref="LRDetectionSettings"/>).
        /// </summary>
        public int FindCounterpartGroup(int groupIndex)
        {
            if (groupIndex < 0 || groupIndex >= Groups.Count) return -1;
            VertexGroup group = Groups[groupIndex];
            if (_pairs != null && group.Type == VertexGroupType.Bone)
            {
                Transform bone = BoneOf(group);
                if (bone != null && _pairs.Holds(bone)) return GroupOfBone(_pairs.Partner(bone));
            }

            string target = LRDetectionSettings.Default.FindCounterpartName(group.Name);
            if (target == null) return -1;
            for (int i = 0; i < Groups.Count; i++)
            {
                if (i == groupIndex) continue;
                if (string.Equals(Groups[i].Name, target, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        /// <summary>
        /// The group a mirrored X stroke paints: the counterpart (<see cref="FindCounterpartGroup"/>); the same group
        /// for a bone on the center line, a bone the pairs do not hold, any non-bone group, every group when pairing is
        /// Off, and a locked partner (as before 2.1.0: WeightBrushPinTests); -1 (the mirrored part paints nothing) for a
        /// bone on one side with no partner here. A one-sided bone (a pocket, a bag strap) never paints its weights onto
        /// the other side.
        /// </summary>
        public int MirrorGroupIndex(int groupIndex)
        {
            if (groupIndex < 0 || groupIndex >= Groups.Count) return -1;
            int counterpart = FindCounterpartGroup(groupIndex);
            if (counterpart >= 0) return Groups[counterpart].IsLocked ? groupIndex : counterpart;
            VertexGroup group = Groups[groupIndex];
            if (group.Type != VertexGroupType.Bone || _pairs == null || _pairs.Mode == BonePairMode.Off) return groupIndex;
            BoneSide side = PairSide(group);
            return side == BoneSide.Left || side == BoneSide.Right ? -1 : groupIndex;
        }

        /// <summary>A bone group on one side whose bone has no partner on this mesh: its row shows the no-pair mark.</summary>
        public bool LacksPartner(int groupIndex)
        {
            if (groupIndex < 0 || groupIndex >= Groups.Count) return false;
            VertexGroup group = Groups[groupIndex];
            if (group.Type != VertexGroupType.Bone) return false;
            BoneSide side = PairSide(group);
            if (side == BoneSide.Unknown) side = group.DetectedSide;
            if (side != BoneSide.Left && side != BoneSide.Right) return false;
            return FindCounterpartGroup(groupIndex) < 0;
        }

        /// <summary>
        /// Legacy static accessor — delegates to <see cref="LRDetectionSettings.Default"/>.
        /// Kept for backward compatibility with any external caller.
        /// </summary>
        public static string GetCounterpartName(string name)
            => LRDetectionSettings.Default.FindCounterpartName(name);

        /// <summary>
        /// Apply the humanoid side resolver to all Bone groups in this collection,
        /// caching <see cref="VertexGroup.DetectedSide"/> per group. Falls back to
        /// name-pattern detection when humanoid metadata is unavailable. Custom
        /// mappings override both at <see cref="FindCounterpartGroup"/> query time.
        /// </summary>
        public void ApplyHumanoidSideClassification(SkinnedMeshRenderer smr, HumanoidBoneSideResolver resolver)
        {
            if (smr == null) return;
            Transform[] bones = smr.bones;
            for (int i = 0; i < Groups.Count; i++)
            {
                var g = Groups[i];
                if (g == null || g.Type != VertexGroupType.Bone) continue;

                BoneSide humanoidSide = BoneSide.Unknown;
                if (resolver != null && resolver.IsHumanoid
                    && g.BoneIndex >= 0 && g.BoneIndex < bones.Length)
                {
                    humanoidSide = resolver.GetSide(bones[g.BoneIndex]);
                }

                if (humanoidSide != BoneSide.Unknown)
                {
                    g.DetectedSide = humanoidSide;
                    continue;
                }

                // Name-pattern fallback. Center bones in a humanoid rig are
                // identified by humanoid; non-humanoid rigs go through the
                // pattern check. If a counterpart exists, we know we're on
                // one side; we can't tell which without the pattern itself
                // identifying L vs R, so check explicitly.
                g.DetectedSide = ClassifySideByName(g.Name);
            }
        }

        /// <summary>A bone name's side by the L/R rules (suffixes, prefixes, custom mappings); also read by the pose items (Core/PoseRig.cs).</summary>
        internal static BoneSide ClassifySideByName(string name)
        {
            if (string.IsNullOrEmpty(name)) return BoneSide.Unknown;
            var s = LRDetectionSettings.Default;

            // Strip Blender duplicate suffix so 'Bone_L.001' classifies as Left
            // via its 'Bone_L' core. Matches the same preprocess in FindCounterpartName.
            if (s.StripBlenderDuplicateSuffix)
            {
                var m = System.Text.RegularExpressions.Regex.Match(name, @"\.\d+$");
                if (m.Success)
                    name = name.Substring(0, name.Length - m.Length);
            }

            StringComparison cmp = s.CaseInsensitive
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

            if (s.SuffixPairs != null)
            {
                for (int i = 0; i < s.SuffixPairs.Count; i++)
                {
                    var p = s.SuffixPairs[i];
                    if (p == null) continue;
                    if (!string.IsNullOrEmpty(p.Left) && name.EndsWith(p.Left, cmp)) return BoneSide.Left;
                    if (!string.IsNullOrEmpty(p.Right) && name.EndsWith(p.Right, cmp)) return BoneSide.Right;
                }
            }
            if (s.PrefixPairs != null)
            {
                for (int i = 0; i < s.PrefixPairs.Count; i++)
                {
                    var p = s.PrefixPairs[i];
                    if (p == null) continue;
                    if (!string.IsNullOrEmpty(p.Left) && name.StartsWith(p.Left, cmp)) return BoneSide.Left;
                    if (!string.IsNullOrEmpty(p.Right) && name.StartsWith(p.Right, cmp)) return BoneSide.Right;
                }
            }
            // Custom mappings — if present, both endpoints are explicitly labeled.
            if (s.CustomMappings != null)
            {
                for (int i = 0; i < s.CustomMappings.Count; i++)
                {
                    var p = s.CustomMappings[i];
                    if (p == null) continue;
                    if (string.Equals(name, p.Left, cmp)) return BoneSide.Left;
                    if (string.Equals(name, p.Right, cmp)) return BoneSide.Right;
                }
            }
            return BoneSide.Unknown;
        }

        /// <summary>
        /// Copy weights from one group to another (same vertex count assumed).
        /// </summary>
        public void CopyWeightsBetweenGroups(int srcIndex, int dstIndex)
        {
            if (srcIndex < 0 || srcIndex >= Groups.Count) return;
            if (dstIndex < 0 || dstIndex >= Groups.Count) return;
            if (Groups[dstIndex].IsLocked) return;

            var src = Groups[srcIndex];
            var dst = Groups[dstIndex];
            System.Array.Copy(src.Weights, dst.Weights, src.Weights.Length);
            IsDirty = true;
        }

        /// <summary>
        /// Copy weights from one group to another, spatially mirroring via the symmetry map.
        /// For each vertex w, the weight of src[w] is written to dst[mirror(w)].
        /// This is the correct behavior for copying e.g. Leg_L → Leg_R.
        /// </summary>
        public void CopyWeightsMirrored(int srcIndex, int dstIndex, SymmetryMap map)
        {
            if (srcIndex < 0 || srcIndex >= Groups.Count) return;
            if (dstIndex < 0 || dstIndex >= Groups.Count) return;
            if (Groups[dstIndex].IsLocked) return;
            if (map == null || !map.IsBuilt)
            {
                // Fallback to raw copy if no symmetry map
                CopyWeightsBetweenGroups(srcIndex, dstIndex);
                return;
            }

            var src = Groups[srcIndex];
            var dst = Groups[dstIndex];

            for (int w = 0; w < src.Weights.Length; w++)
            {
                // A vertex with no mirror — and an index this map does not cover — copies to
                // itself, which is what the dictionary miss used to do.
                int m = map.GetMirror(w);
                int target = m >= 0 ? m : w;
                dst.Weights[target] = src.Weights[w];
            }

            IsDirty = true;
        }

        /// <summary>
        /// Iterative neighbor-average smooth for a single vertex group.
        /// Each iteration: w[v] = lerp(w[v], avg(neighbors), factor * mask[v]).
        /// </summary>
        public void SmoothWeightsIterative(int groupIndex, int iterations, float factor,
            EditableMeshData data, float[] maskWeights = null)
        {
            if (groupIndex < 0 || groupIndex >= Groups.Count) return;
            var group = Groups[groupIndex];
            if (group.IsLocked || group.Type == VertexGroupType.Mask) return;

            int count = data.Weld.WeldedCount;
            var offsets = data.AdjOffsets;
            var neighbors = data.AdjNeighbors;
            var cotW = data.AdjCotWeights;
            if (offsets == null || offsets.Length < count + 1) return;

            var bufA = (float[])group.Weights.Clone();
            var bufB = new float[count];

            for (int iter = 0; iter < iterations; iter++)
            {
                var src = (iter & 1) == 0 ? bufA : bufB;
                var dst = (iter & 1) == 0 ? bufB : bufA;
                Array.Copy(src, dst, count);

                for (int v = 0; v < count; v++)
                {
                    int start = offsets[v], end = offsets[v + 1];
                    if (start == end) continue;

                    float m = maskWeights != null && (uint)v < (uint)maskWeights.Length
                        ? maskWeights[v] : 1f;
                    if (m < 1e-6f) continue;

                    float sum = 0f;
                    float totalCw = 0f;
                    for (int n = start; n < end; n++)
                    {
                        int nb = neighbors[n];
                        float cw = cotW[n];
                        sum += src[nb] * cw;
                        totalCw += cw;
                    }
                    if (totalCw < 1e-6f) continue;
                    float avg = sum / totalCw;
                    dst[v] = src[v] + factor * m * (avg - src[v]);
                }
            }

            var final = (iterations & 1) == 0 ? bufA : bufB;
            Array.Copy(final, group.Weights, count);
            IsDirty = true;
        }

        /// <summary>
        /// Smooth ALL unlocked bone groups iteratively, then normalize.
        /// Mask groups are excluded. Each iteration smooths every group,
        /// then a normalization pass ensures weights sum to 1.
        /// </summary>
        public void SmoothAllBoneWeightsIterative(int iterations, float factor,
            EditableMeshData data, float[] maskWeights = null)
        {
            var boneGroups = new List<VertexGroup>();
            foreach (var g in Groups)
            {
                if (g.Type == VertexGroupType.Bone && !g.IsLocked)
                    boneGroups.Add(g);
            }
            if (boneGroups.Count == 0) return;

            int count = data.Weld.WeldedCount;
            int gCount = boneGroups.Count;
            var offsets = data.AdjOffsets;
            var adjNb = data.AdjNeighbors;
            var cotW = data.AdjCotWeights;
            if (offsets == null || offsets.Length < count + 1) return;

            // Allocate double-buffers: [group][vertex]
            var bufA = new float[gCount][];
            var bufB = new float[gCount][];
            for (int g = 0; g < gCount; g++)
            {
                bufA[g] = (float[])boneGroups[g].Weights.Clone();
                bufB[g] = new float[count];
            }

            for (int iter = 0; iter < iterations; iter++)
            {
                var src = (iter & 1) == 0 ? bufA : bufB;
                var dst = (iter & 1) == 0 ? bufB : bufA;
                for (int g = 0; g < gCount; g++)
                    Array.Copy(src[g], dst[g], count);

                Parallel.For(0, count, v =>
                {
                    int start = offsets[v], end = offsets[v + 1];
                    if (start == end) return;

                    float m = maskWeights != null && (uint)v < (uint)maskWeights.Length
                        ? maskWeights[v] : 1f;
                    if (m < 1e-6f) return;

                    for (int g = 0; g < gCount; g++)
                    {
                        float sum = 0f;
                        float totalCw = 0f;
                        var srcG = src[g];
                        for (int n = start; n < end; n++)
                        {
                            sum += srcG[adjNb[n]] * cotW[n];
                            totalCw += cotW[n];
                        }
                        if (totalCw < 1e-6f) return;
                        float avg = sum / totalCw;
                        dst[g][v] = srcG[v] + factor * m * (avg - srcG[v]);
                    }
                });
            }

            // Copy results back
            var final2 = (iterations & 1) == 0 ? bufA : bufB;
            for (int g = 0; g < gCount; g++)
                Array.Copy(final2[g], boneGroups[g].Weights, count);

            // Normalize after smoothing
            NormalizeAllBoneWeights();
            IsDirty = true;
        }

        /// <summary>
        /// Spatial smooth: distance-weighted (Gaussian) neighbor averaging within a radius.
        /// Uses WeldedPositions for spatial queries instead of topology adjacency.
        /// </summary>
        public void SmoothWeightsSpatial(int groupIndex, int iterations, float factor,
            float radius, EditableMeshData data, float[] maskWeights = null)
        {
            if (groupIndex < 0 || groupIndex >= Groups.Count) return;
            var group = Groups[groupIndex];
            if (group.IsLocked || group.Type == VertexGroupType.Mask) return;

            int count = data.Weld.WeldedCount;
            if (count == 0) return;

            float cellSize = Mathf.Max(radius, 1e-6f);
            float invCell = 1f / cellSize;
            float radiusSq = radius * radius;
            float invTwoSigmaSq = 1f / (2f * (radius * 0.33f) * (radius * 0.33f));

            // Build spatial grid
            var grid = new Dictionary<long, List<int>>(count / 4, new LongKeyComparer());
            for (int w = 0; w < count; w++)
            {
                Vector3 pos = data.WeldedPositions[w];
                long key = PackCellKey(
                    Mathf.FloorToInt(pos.x * invCell),
                    Mathf.FloorToInt(pos.y * invCell),
                    Mathf.FloorToInt(pos.z * invCell));
                if (!grid.TryGetValue(key, out var cell))
                {
                    cell = new List<int>(8);
                    grid[key] = cell;
                }
                cell.Add(w);
            }

            for (int iter = 0; iter < iterations; iter++)
            {
                float[] snapshot = (float[])group.Weights.Clone();

                for (int v = 0; v < count; v++)
                {
                    float m = maskWeights != null && (uint)v < (uint)maskWeights.Length
                        ? maskWeights[v] : 1f;
                    if (m < 1e-6f) continue;

                    Vector3 pos = data.WeldedPositions[v];
                    int cx = Mathf.FloorToInt(pos.x * invCell);
                    int cy = Mathf.FloorToInt(pos.y * invCell);
                    int cz = Mathf.FloorToInt(pos.z * invCell);

                    float weightedSum = 0f;
                    float totalGw = 0f;

                    for (int dx = -1; dx <= 1; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        long key = PackCellKey(cx + dx, cy + dy, cz + dz);
                        if (!grid.TryGetValue(key, out var cell)) continue;

                        for (int j = 0; j < cell.Count; j++)
                        {
                            int nb = cell[j];
                            if (nb == v) continue;
                            float distSq = (data.WeldedPositions[nb] - pos).sqrMagnitude;
                            if (distSq > radiusSq) continue;
                            float gw = Mathf.Exp(-distSq * invTwoSigmaSq);
                            weightedSum += snapshot[nb] * gw;
                            totalGw += gw;
                        }
                    }

                    if (totalGw < 1e-6f) continue;
                    float avg = weightedSum / totalGw;
                    group.Weights[v] = Mathf.Lerp(snapshot[v], avg, factor * m);
                }
            }

            IsDirty = true;
        }

        // ═══════════════════════════════════════════════════════════════
        // Taubin λ|μ smooth — volume-preserving, prevents valley artifacts
        // ═══════════════════════════════════════════════════════════════

        /// <summary>
        /// Taubin λ|μ smooth for a single vertex group.
        /// Each iteration performs two sub-passes: a shrink step (λ > 0) followed by
        /// an inflate step (μ &lt; 0). The inflate step cancels the checkerboard oscillation
        /// that causes valley artifacts in standard Laplacian smoothing.
        /// </summary>
        public void SmoothWeightsTaubin(int groupIndex, int iterations, float lambda, float mu,
            EditableMeshData data, float[] maskWeights = null)
        {
            if (groupIndex < 0 || groupIndex >= Groups.Count) return;
            var group = Groups[groupIndex];
            if (group.IsLocked || group.Type == VertexGroupType.Mask) return;

            int count = data.Weld.WeldedCount;
            var offsets = data.AdjOffsets;
            if (offsets == null || offsets.Length < count + 1) return;

            var buf = new float[count];

            for (int iter = 0; iter < iterations; iter++)
            {
                // Sub-pass 1: shrink (λ > 0)
                ApplyLaplacianPass(group.Weights, buf, count, data, lambda, maskWeights);
                Array.Copy(buf, group.Weights, count);
                // Sub-pass 2: inflate (μ < 0)
                ApplyLaplacianPass(group.Weights, buf, count, data, mu, maskWeights);
                Array.Copy(buf, group.Weights, count);
            }

            IsDirty = true;
        }

        /// <summary>
        /// Taubin λ|μ smooth for ALL unlocked bone groups, then normalize.
        /// </summary>
        public void SmoothAllBoneWeightsTaubin(int iterations, float lambda, float mu,
            EditableMeshData data, float[] maskWeights = null)
        {
            var boneGroups = new List<VertexGroup>();
            foreach (var g in Groups)
            {
                if (g.Type == VertexGroupType.Bone && !g.IsLocked)
                    boneGroups.Add(g);
            }
            if (boneGroups.Count == 0) return;

            int count = data.Weld.WeldedCount;
            int gCount = boneGroups.Count;
            var offsets = data.AdjOffsets;
            if (offsets == null || offsets.Length < count + 1) return;

            var bufs = new float[gCount][];
            for (int g = 0; g < gCount; g++)
                bufs[g] = new float[count];

            for (int iter = 0; iter < iterations; iter++)
            {
                // Sub-pass 1: shrink (λ > 0)
                ApplyLaplacianPassMulti(boneGroups, bufs, count, data, lambda, maskWeights);
                for (int g = 0; g < gCount; g++)
                    Array.Copy(bufs[g], boneGroups[g].Weights, count);
                // Sub-pass 2: inflate (μ < 0)
                ApplyLaplacianPassMulti(boneGroups, bufs, count, data, mu, maskWeights);
                for (int g = 0; g < gCount; g++)
                    Array.Copy(bufs[g], boneGroups[g].Weights, count);
            }

            NormalizeAllBoneWeights();
            IsDirty = true;
        }

        /// <summary>
        /// Single Laplacian pass: dst[v] = src[v] + factor * (avg_neighbors - src[v]) * mask[v].
        /// Reads from src (weights), writes to dst (pre-allocated buffer).
        /// </summary>
        void ApplyLaplacianPass(float[] src, float[] dst, int count, EditableMeshData data,
            float factor, float[] maskWeights)
        {
            var offsets = data.AdjOffsets;
            var adjNb = data.AdjNeighbors;
            var cotW = data.AdjCotWeights;
            float absF = factor >= 0f ? factor : -factor;
            float sign = factor >= 0f ? 1f : -1f;

            Array.Copy(src, dst, count);
            for (int v = 0; v < count; v++)
            {
                int start = offsets[v], end = offsets[v + 1];
                if (start == end) continue;

                float m = maskWeights != null && (uint)v < (uint)maskWeights.Length
                    ? maskWeights[v] : 1f;
                if (m < 1e-6f) continue;

                float sum = 0f;
                float totalCw = 0f;
                for (int n = start; n < end; n++)
                {
                    sum += src[adjNb[n]] * cotW[n];
                    totalCw += cotW[n];
                }
                if (totalCw < 1e-6f) continue;
                float avg = sum / totalCw;
                dst[v] = src[v] + sign * absF * m * (avg - src[v]);
            }
        }

        /// <summary>
        /// Single Laplacian pass for multiple groups simultaneously (Parallel.For).
        /// Reads from group.Weights, writes to bufs[g].
        /// </summary>
        void ApplyLaplacianPassMulti(List<VertexGroup> groups, float[][] bufs, int count,
            EditableMeshData data, float factor, float[] maskWeights)
        {
            var offsets = data.AdjOffsets;
            var adjNb = data.AdjNeighbors;
            var cotW = data.AdjCotWeights;
            int gCount = groups.Count;
            float absF = factor >= 0f ? factor : -factor;
            float sign = factor >= 0f ? 1f : -1f;

            // Snapshot current weights (read-only during parallel loop)
            var snapshots = new float[gCount][];
            for (int g = 0; g < gCount; g++)
            {
                snapshots[g] = bufs[g]; // reuse bufs as snapshot storage
                Array.Copy(groups[g].Weights, snapshots[g], count);
            }

            Parallel.For(0, count, v =>
            {
                int start = offsets[v], end = offsets[v + 1];
                if (start == end) return;

                float m = maskWeights != null && (uint)v < (uint)maskWeights.Length
                    ? maskWeights[v] : 1f;
                if (m < 1e-6f) return;

                for (int g = 0; g < gCount; g++)
                {
                    var srcG = snapshots[g];
                    float sum = 0f;
                    float totalCw = 0f;
                    for (int n = start; n < end; n++)
                    {
                        sum += srcG[adjNb[n]] * cotW[n];
                        totalCw += cotW[n];
                    }
                    if (totalCw < 1e-6f) return;
                    float avg = sum / totalCw;
                    bufs[g][v] = srcG[v] + sign * absF * m * (avg - srcG[v]);
                }
            });
        }

        // ═══════════════════════════════════════════════════════════════
        // Bilateral smooth — value-aware, preserves sharp weight boundaries
        // ═══════════════════════════════════════════════════════════════

        /// <summary>
        /// Bilateral smooth (topology): neighbors with similar weight values contribute more.
        /// Prevents cross-boundary contamination (e.g., hand bone vs arm bone).
        /// sigmaRange controls how much value difference is tolerated (default 0.1).
        /// </summary>
        public void SmoothWeightsBilateral(int groupIndex, int iterations, float factor,
            float sigmaRange, EditableMeshData data, float[] maskWeights = null)
        {
            if (groupIndex < 0 || groupIndex >= Groups.Count) return;
            var group = Groups[groupIndex];
            if (group.IsLocked || group.Type == VertexGroupType.Mask) return;

            int count = data.Weld.WeldedCount;
            var offsets = data.AdjOffsets;
            if (offsets == null || offsets.Length < count + 1) return;
            var adjNb = data.AdjNeighbors;
            var cotW = data.AdjCotWeights;

            float invTwoSigmaRangeSq = 1f / (2f * sigmaRange * sigmaRange);
            var bufA = (float[])group.Weights.Clone();
            var bufB = new float[count];

            for (int iter = 0; iter < iterations; iter++)
            {
                var src = (iter & 1) == 0 ? bufA : bufB;
                var dst = (iter & 1) == 0 ? bufB : bufA;

                for (int v = 0; v < count; v++)
                {
                    int start = offsets[v], end = offsets[v + 1];
                    dst[v] = src[v];
                    if (start == end) continue;

                    float m = maskWeights != null && (uint)v < (uint)maskWeights.Length
                        ? maskWeights[v] : 1f;
                    if (m < 1e-6f) continue;

                    float selfVal = src[v];
                    float weightedSum = 0f;
                    float totalGw = 0f;

                    for (int n = start; n < end; n++)
                    {
                        float nbVal = src[adjNb[n]];
                        float valueDiff = nbVal - selfVal;
                        float gw = cotW[n] * Mathf.Exp(-valueDiff * valueDiff * invTwoSigmaRangeSq);
                        weightedSum += nbVal * gw;
                        totalGw += gw;
                    }
                    if (totalGw < 1e-6f) continue;
                    float avg = weightedSum / totalGw;
                    dst[v] = Mathf.Lerp(src[v], avg, factor * m);
                }
            }

            var final_ = (iterations & 1) == 0 ? bufA : bufB;
            Array.Copy(final_, group.Weights, count);
            IsDirty = true;
        }

        /// <summary>
        /// Bilateral smooth for ALL unlocked bone groups, then normalize.
        /// </summary>
        public void SmoothAllBoneWeightsBilateral(int iterations, float factor,
            float sigmaRange, EditableMeshData data, float[] maskWeights = null)
        {
            var boneGroups = new List<VertexGroup>();
            foreach (var g in Groups)
            {
                if (g.Type == VertexGroupType.Bone && !g.IsLocked)
                    boneGroups.Add(g);
            }
            if (boneGroups.Count == 0) return;

            int count = data.Weld.WeldedCount;
            int gCount = boneGroups.Count;
            var offsets = data.AdjOffsets;
            if (offsets == null || offsets.Length < count + 1) return;
            var adjNb = data.AdjNeighbors;
            var cotW = data.AdjCotWeights;

            float invTwoSigmaRangeSq = 1f / (2f * sigmaRange * sigmaRange);

            var bufA = new float[gCount][];
            var bufB = new float[gCount][];
            for (int g = 0; g < gCount; g++)
            {
                bufA[g] = (float[])boneGroups[g].Weights.Clone();
                bufB[g] = new float[count];
            }

            for (int iter = 0; iter < iterations; iter++)
            {
                var src = (iter & 1) == 0 ? bufA : bufB;
                var dst = (iter & 1) == 0 ? bufB : bufA;

                Parallel.For(0, count, v =>
                {
                    int start = offsets[v], end = offsets[v + 1];

                    float m = maskWeights != null && (uint)v < (uint)maskWeights.Length
                        ? maskWeights[v] : 1f;

                    for (int g = 0; g < gCount; g++)
                    {
                        if (start == end || m < 1e-6f)
                        {
                            dst[g][v] = src[g][v];
                            continue;
                        }

                        float selfVal = src[g][v];
                        float weightedSum = 0f;
                        float totalGw = 0f;

                        for (int n = start; n < end; n++)
                        {
                            float nbVal = src[g][adjNb[n]];
                            float valueDiff = nbVal - selfVal;
                            float gw = cotW[n] * Mathf.Exp(-valueDiff * valueDiff * invTwoSigmaRangeSq);
                            weightedSum += nbVal * gw;
                            totalGw += gw;
                        }
                        if (totalGw < 1e-6f)
                        {
                            dst[g][v] = src[g][v];
                            continue;
                        }
                        float avg = weightedSum / totalGw;
                        dst[g][v] = Mathf.Lerp(src[g][v], avg, factor * m);
                    }
                });
            }

            var final_ = (iterations & 1) == 0 ? bufA : bufB;
            for (int g = 0; g < gCount; g++)
                Array.Copy(final_[g], boneGroups[g].Weights, count);

            NormalizeAllBoneWeights();
            IsDirty = true;
        }

        /// <summary>
        /// Spatial bilateral smooth: combines Gaussian distance kernel with value-aware range kernel.
        /// Fixes cross-layer noise on overlapping/folded geometry.
        /// </summary>
        public void SmoothWeightsBilateralSpatial(int groupIndex, int iterations, float factor,
            float radius, float sigmaRange, EditableMeshData data, float[] maskWeights = null)
        {
            if (groupIndex < 0 || groupIndex >= Groups.Count) return;
            var group = Groups[groupIndex];
            if (group.IsLocked || group.Type == VertexGroupType.Mask) return;

            int count = data.Weld.WeldedCount;
            if (count == 0) return;

            float cellSize = Mathf.Max(radius, 1e-6f);
            float invCell = 1f / cellSize;
            float radiusSq = radius * radius;
            float sigmaSpatial = radius * 0.33f;
            float invTwoSigmaSpatialSq = 1f / (2f * sigmaSpatial * sigmaSpatial);
            float invTwoSigmaRangeSq = 1f / (2f * sigmaRange * sigmaRange);

            // Build spatial grid
            var grid = new Dictionary<long, List<int>>(count / 4, new LongKeyComparer());
            for (int w = 0; w < count; w++)
            {
                Vector3 pos = data.WeldedPositions[w];
                long key = PackCellKey(
                    Mathf.FloorToInt(pos.x * invCell),
                    Mathf.FloorToInt(pos.y * invCell),
                    Mathf.FloorToInt(pos.z * invCell));
                if (!grid.TryGetValue(key, out var cell))
                {
                    cell = new List<int>(8);
                    grid[key] = cell;
                }
                cell.Add(w);
            }

            for (int iter = 0; iter < iterations; iter++)
            {
                float[] snapshot = (float[])group.Weights.Clone();

                for (int v = 0; v < count; v++)
                {
                    float m = maskWeights != null && (uint)v < (uint)maskWeights.Length
                        ? maskWeights[v] : 1f;
                    if (m < 1e-6f) continue;

                    Vector3 pos = data.WeldedPositions[v];
                    int cx = Mathf.FloorToInt(pos.x * invCell);
                    int cy = Mathf.FloorToInt(pos.y * invCell);
                    int cz = Mathf.FloorToInt(pos.z * invCell);
                    float selfVal = snapshot[v];

                    float weightedSum = 0f;
                    float totalGw = 0f;

                    for (int dx = -1; dx <= 1; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        long key = PackCellKey(cx + dx, cy + dy, cz + dz);
                        if (!grid.TryGetValue(key, out var cell)) continue;

                        for (int j = 0; j < cell.Count; j++)
                        {
                            int nb = cell[j];
                            if (nb == v) continue;
                            float distSq = (data.WeldedPositions[nb] - pos).sqrMagnitude;
                            if (distSq > radiusSq) continue;
                            float nbVal = snapshot[nb];
                            float valueDiff = nbVal - selfVal;
                            // Combined spatial × range kernel
                            float gw = Mathf.Exp(-distSq * invTwoSigmaSpatialSq
                                                 - valueDiff * valueDiff * invTwoSigmaRangeSq);
                            weightedSum += nbVal * gw;
                            totalGw += gw;
                        }
                    }

                    if (totalGw < 1e-6f) continue;
                    float avg = weightedSum / totalGw;
                    group.Weights[v] = Mathf.Lerp(snapshot[v], avg, factor * m);
                }
            }

            IsDirty = true;
        }

        // ═══════════════════════════════════════════════════════════════
        // Median filter — removes spike noise without blurring gradients
        // ═══════════════════════════════════════════════════════════════

        /// <summary>
        /// Median smooth for a single vertex group.
        /// Replaces each vertex weight with the median of its 1-ring neighbors,
        /// blended by factor. Specifically targets impulse noise (single-vertex spikes).
        /// </summary>
        public void SmoothWeightsMedian(int groupIndex, int iterations, float factor,
            EditableMeshData data, float[] maskWeights = null)
        {
            if (groupIndex < 0 || groupIndex >= Groups.Count) return;
            var group = Groups[groupIndex];
            if (group.IsLocked || group.Type == VertexGroupType.Mask) return;

            int count = data.Weld.WeldedCount;
            var offsets = data.AdjOffsets;
            if (offsets == null || offsets.Length < count + 1) return;
            var adjNb = data.AdjNeighbors;

            var bufA = (float[])group.Weights.Clone();
            var bufB = new float[count];
            var neighborBuf = new List<float>(12);

            for (int iter = 0; iter < iterations; iter++)
            {
                var src = (iter & 1) == 0 ? bufA : bufB;
                var dst = (iter & 1) == 0 ? bufB : bufA;

                for (int v = 0; v < count; v++)
                {
                    int start = offsets[v], end = offsets[v + 1];
                    dst[v] = src[v];
                    if (start == end) continue;

                    float m = maskWeights != null && (uint)v < (uint)maskWeights.Length
                        ? maskWeights[v] : 1f;
                    if (m < 1e-6f) continue;

                    neighborBuf.Clear();
                    for (int n = start; n < end; n++)
                        neighborBuf.Add(src[adjNb[n]]);
                    if (neighborBuf.Count == 0) continue;

                    neighborBuf.Sort();
                    int mid = neighborBuf.Count / 2;
                    float median = (neighborBuf.Count % 2 == 1)
                        ? neighborBuf[mid]
                        : (neighborBuf[mid - 1] + neighborBuf[mid]) * 0.5f;

                    dst[v] = Mathf.Lerp(src[v], median, factor * m);
                }
            }

            var final_ = (iterations & 1) == 0 ? bufA : bufB;
            Array.Copy(final_, group.Weights, count);
            IsDirty = true;
        }

        /// <summary>
        /// Median smooth for ALL unlocked bone groups, then normalize.
        /// </summary>
        public void SmoothAllBoneWeightsMedian(int iterations, float factor,
            EditableMeshData data, float[] maskWeights = null)
        {
            var boneGroups = new List<VertexGroup>();
            foreach (var g in Groups)
            {
                if (g.Type == VertexGroupType.Bone && !g.IsLocked)
                    boneGroups.Add(g);
            }
            if (boneGroups.Count == 0) return;

            int count = data.Weld.WeldedCount;
            int gCount = boneGroups.Count;
            var offsets = data.AdjOffsets;
            if (offsets == null || offsets.Length < count + 1) return;
            var adjNb = data.AdjNeighbors;

            var bufA = new float[gCount][];
            var bufB = new float[gCount][];
            for (int g = 0; g < gCount; g++)
            {
                bufA[g] = (float[])boneGroups[g].Weights.Clone();
                bufB[g] = new float[count];
            }

            for (int iter = 0; iter < iterations; iter++)
            {
                var src = (iter & 1) == 0 ? bufA : bufB;
                var dst = (iter & 1) == 0 ? bufB : bufA;

                Parallel.For(0, count, () => new List<float>(12), (v, _, localBuf) =>
                {
                    int start = offsets[v], end = offsets[v + 1];

                    float m = maskWeights != null && (uint)v < (uint)maskWeights.Length
                        ? maskWeights[v] : 1f;

                    for (int g = 0; g < gCount; g++)
                    {
                        if (start == end || m < 1e-6f)
                        {
                            dst[g][v] = src[g][v];
                            continue;
                        }

                        localBuf.Clear();
                        for (int n = start; n < end; n++)
                            localBuf.Add(src[g][adjNb[n]]);
                        if (localBuf.Count == 0)
                        {
                            dst[g][v] = src[g][v];
                            continue;
                        }

                        localBuf.Sort();
                        int mid = localBuf.Count / 2;
                        float median = (localBuf.Count % 2 == 1)
                            ? localBuf[mid]
                            : (localBuf[mid - 1] + localBuf[mid]) * 0.5f;

                        dst[g][v] = Mathf.Lerp(src[g][v], median, factor * m);
                    }
                    return localBuf;
                }, _ => { });
            }

            var final_ = (iterations & 1) == 0 ? bufA : bufB;
            for (int g = 0; g < gCount; g++)
                Array.Copy(final_[g], boneGroups[g].Weights, count);

            NormalizeAllBoneWeights();
            IsDirty = true;
        }

        static long PackCellKey(int x, int y, int z) => CellGrid.Pack(x, y, z);
    }
}
