using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEngine;

namespace BaviGeometry.WeightTransfer
{
    /// <summary>
    /// THE ROWS OF THE BONES CARD (2.0.90): one list for one target mesh, built from the bone mapping
    /// the transfer uses (<see cref="BoneMapper.BuildMapping"/>). It replaces the window's two old
    /// lists, "Unmatched List" and "Bone Mapping", which counted different sides under one word.
    /// Each row says which side its bone is on:
    ///
    /// | Kind | Side | Row | What the transfer does with it |
    /// |---|---|---|---|
    /// | <see cref="Kind.Mapped"/> | both | source bone → target bone | The source bone's weights go to the target bone |
    /// | <see cref="Kind.NoTargetBone"/> | source | source bone → "no target bone" | Its weights go to the nearest mapped ancestor (<see cref="Row.ToTargetName"/>), or, with none, are shared out over the others |
    /// | <see cref="Kind.Unmatched"/> | target | — → target bone | No source bone feeds it. The window's "Unmatched bones" mode says whether it keeps its weights |
    ///
    /// A target bone in a VRCPhysBone chain is flagged (<see cref="Row.PhysBone"/>): it is locked
    /// like an unmatched bone, whether it is mapped or not. The card lists only the rows whose bones
    /// carry weight (<see cref="Weighted"/>). Tests: <c>WeightTransferBoneRowsTests</c>.
    /// </summary>
    internal static class WeightTransferBoneRows
    {
        internal enum Kind { Mapped, NoTargetBone, Unmatched }

        /// <summary>How a mapped pair was matched (<see cref="BoneMapper.BuildMapping"/>'s three passes).</summary>
        internal enum Match { SameName, OtherName, SuffixStripped }

        internal sealed class Row
        {
            public Kind Kind;
            public int SourceIndex = -1;
            public int TargetIndex = -1;
            public string SourceName;
            public string TargetName;
            public Match How;
            /// <summary>For <see cref="Kind.NoTargetBone"/>: the target bone its weights go to, or -1 (shared out).</summary>
            public int ToTargetIndex = -1;
            public string ToTargetName;
            /// <summary>The target bone is in a VRCPhysBone chain on the avatar.</summary>
            public bool PhysBone;
        }

        internal struct Counts
        {
            public int Mapped, NoTargetBone, Unmatched, PhysBone;
        }

        /// <summary>The rows for real bones: names and parents read from the transforms.</summary>
        internal static List<Row> FromBones(Transform[] sourceBones, Transform[] targetBones,
            BoneMappingResult mapping, ICollection<int> physBoneTargets)
        {
            sourceBones ??= Array.Empty<Transform>();
            targetBones ??= Array.Empty<Transform>();
            var sourceNames = new string[sourceBones.Length];
            var sourceParents = new int[sourceBones.Length];
            var index = new Dictionary<Transform, int>();
            for (int i = 0; i < sourceBones.Length; i++)
                if (sourceBones[i] != null && !index.ContainsKey(sourceBones[i])) index[sourceBones[i]] = i;
            for (int i = 0; i < sourceBones.Length; i++)
            {
                sourceNames[i] = sourceBones[i] != null ? sourceBones[i].name : null;
                sourceParents[i] = -1;
                // The nearest ancestor that is a source bone, as BoneMapper walks it (at most 20 steps).
                Transform t = sourceBones[i] != null ? sourceBones[i].parent : null;
                for (int depth = 0; t != null && depth < 20; depth++, t = t.parent)
                    if (index.TryGetValue(t, out int parent)) { sourceParents[i] = parent; break; }
            }
            var targetNames = new string[targetBones.Length];
            for (int i = 0; i < targetBones.Length; i++) targetNames[i] = targetBones[i] != null ? targetBones[i].name : null;
            return Build(sourceNames, sourceParents, targetNames, mapping, physBoneTargets);
        }

        /// <summary>
        /// The rows: every source bone in source order (mapped, or with no target bone), then every
        /// unmatched target bone in target order. A null name is a missing bone and gets no row.
        /// <paramref name="sourceParents"/>[i] is the source bone index of bone i's nearest ancestor
        /// among the source bones, or -1.
        /// </summary>
        internal static List<Row> Build(IList<string> sourceNames, IList<int> sourceParents, IList<string> targetNames,
            BoneMappingResult mapping, ICollection<int> physBoneTargets)
        {
            var rows = new List<Row>();
            if (sourceNames == null || targetNames == null || mapping == null) return rows;
            int[] sourceToTarget = mapping.SourceToTarget ?? Array.Empty<int>();
            int[] targetToSource = mapping.TargetToSource ?? Array.Empty<int>();

            for (int s = 0; s < sourceNames.Count; s++)
            {
                if (sourceNames[s] == null) continue;
                int t = s < sourceToTarget.Length ? sourceToTarget[s] : -1;
                if (t >= 0 && t < targetNames.Count)
                {
                    rows.Add(new Row
                    {
                        Kind = Kind.Mapped,
                        SourceIndex = s,
                        TargetIndex = t,
                        SourceName = sourceNames[s],
                        TargetName = targetNames[t],
                        How = HowMatched(sourceNames[s], targetNames[t]),
                        PhysBone = physBoneTargets != null && physBoneTargets.Contains(t)
                    });
                    continue;
                }
                int to = MappedAncestorTarget(s, sourceParents, sourceToTarget);
                rows.Add(new Row
                {
                    Kind = Kind.NoTargetBone,
                    SourceIndex = s,
                    SourceName = sourceNames[s],
                    ToTargetIndex = to,
                    ToTargetName = to >= 0 && to < targetNames.Count ? targetNames[to] : null
                });
            }

            for (int t = 0; t < targetNames.Count; t++)
            {
                if (targetNames[t] == null) continue;
                if (t < targetToSource.Length && targetToSource[t] >= 0) continue;
                rows.Add(new Row
                {
                    Kind = Kind.Unmatched,
                    TargetIndex = t,
                    TargetName = targetNames[t],
                    PhysBone = physBoneTargets != null && physBoneTargets.Contains(t)
                });
            }
            return rows;
        }

        /// <summary>
        /// The rows whose bones carry weight (2.1.0, twenty-fourth round; the owner: show "only the relevant one used by the
        /// source renderer/mesh ... instead of displaying a bunch of irrelevant bones like skirt"). The renderers list the
        /// whole armature (Airi's Body all: 270 bones, 89 weighted; each AgentKrash for Airi mesh: 196, the Cloth 68), so the
        /// card showed 402 rows for the Cloth; it shows 146 now (Body all's 89, the Cloth's 53 own weighted bones, and its 4
        /// twist bones of another name, which no Cloth vertex uses). A row stays when:
        ///
        /// | Row | Stays when |
        /// |---|---|
        /// | Mapped | Some source vertex is weighted to its source bone, or some target vertex to its target bone (the transfer moves weight onto it, or takes the target's off it) |
        /// | No target bone | Some source vertex is weighted to it (its weights go to the bone above) |
        /// | Unmatched | Some target vertex is weighted to it (Settings ▸ Unmatched bones acts on those weights), or <paramref name="keep"/> holds (the target's bone at a missing bone's place, weighted or not) |
        ///
        /// <paramref name="sourceUsed"/>[i] and <paramref name="targetUsed"/>[i] count the vertices weighted to bone i
        /// (<see cref="BoneNameCheck.WeightedVertexCounts"/>); null where a mesh's weights cannot be read keeps that side's rows.
        /// </summary>
        internal static List<Row> Weighted(IList<Row> rows, IList<int> sourceUsed, IList<int> targetUsed, Predicate<Row> keep = null)
        {
            var kept = new List<Row>();
            if (rows == null) return kept;
            foreach (Row row in rows)
            {
                bool source = Uses(sourceUsed, row.SourceIndex), target = Uses(targetUsed, row.TargetIndex);
                bool stays = row.Kind == Kind.Mapped ? source || target
                    : row.Kind == Kind.NoTargetBone ? source
                    : target || (keep != null && keep(row));
                if (stays) kept.Add(row);
            }
            return kept;
        }

        static bool Uses(IList<int> used, int bone) => used == null || (bone >= 0 && bone < used.Count && used[bone] > 0);

        internal static Counts Count(IList<Row> rows)
        {
            var counts = new Counts();
            if (rows == null) return counts;
            foreach (Row row in rows)
            {
                if (row.Kind == Kind.Mapped) counts.Mapped++;
                else if (row.Kind == Kind.NoTargetBone) counts.NoTargetBone++;
                else counts.Unmatched++;
                if (row.PhysBone) counts.PhysBone++;
            }
            return counts;
        }

        /// <summary>"15 mapped · 2 no target bone · 3 unmatched", the parts that are not zero.</summary>
        internal static string Summary(Counts counts)
        {
            var parts = new List<string>(4) { $"{counts.Mapped} mapped" };
            if (counts.NoTargetBone > 0) parts.Add($"{counts.NoTargetBone} no target bone");
            if (counts.Unmatched > 0) parts.Add($"{counts.Unmatched} unmatched");
            if (counts.PhysBone > 0) parts.Add($"{counts.PhysBone} PhysBone");
            return string.Join(" · ", parts);
        }

        static Match HowMatched(string source, string target)
        {
            if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase)) return Match.SameName;
            if (string.Equals(BoneMapper.StripBoneSuffix(source), BoneMapper.StripBoneSuffix(target), StringComparison.OrdinalIgnoreCase)
                && !string.Equals(Leaf(source), Leaf(target), StringComparison.OrdinalIgnoreCase))
                return Match.SuffixStripped;
            return Match.OtherName;
        }

        static string Leaf(string name)
        {
            int slash = name.LastIndexOf('/');
            return slash >= 0 ? name.Substring(slash + 1) : name;
        }

        /// <summary>The target bone of the nearest mapped ancestor, as <see cref="BoneMapper.RemapWeightsForVertex"/> finds it; -1 for none.</summary>
        static int MappedAncestorTarget(int source, IList<int> parents, int[] sourceToTarget)
        {
            if (parents == null) return -1;
            int p = source < parents.Count ? parents[source] : -1;
            for (int steps = 0; p >= 0 && steps < 64; steps++)
            {
                if (p < sourceToTarget.Length && sourceToTarget[p] >= 0) return sourceToTarget[p];
                p = p < parents.Count ? parents[p] : -1;
            }
            return -1;
        }
    }
}
