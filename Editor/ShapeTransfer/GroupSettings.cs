using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// A GROUP'S SETTINGS (2.0.99, the owner's yes to "settings per group"). Every setting that depends on what a group
    /// transfers (its source and its targets) is the group's own; the component keeps only what is the avatar's (Run at
    /// build, Skip empty shapes, the save folder). Until 2.0.99 the component held shared settings that each group used
    /// unless it overrode a block of them.
    ///
    /// | Block | Fields | Depends on |
    /// |---|---|---|
    /// | Method | transferMethod, anchorDistance, anchorAutoMultiplier, visibilityFiltering, nNeighbors, tCoef | How the source and the targets fit |
    /// | Weight-aware matching | weightAwareMatching, weightMatchThreshold, weightMatchForeignPenalty, weightMatchPenalizedBones | The source's bones |
    /// | Positions | vertexTransformMode, weldVertices, weldDistance, outfitAsOneMesh (2.1.0) | The source's and targets' meshes (shared only, before) |
    /// | Smoothing | smoothIterations … sourceClampFactor | The targets (a skirt, a tight top) |
    /// | Correct penetration | correctPenetration, penetrationClearance, penetrationMode | The targets' layers |
    /// | Recalculate normals | recalculateNormals | The targets' normals (experimental, Off) |
    ///
    /// The groups of one avatar often want the same values, which shared settings gave for free: a new group copies
    /// <see cref="Template"/>'s settings, and a group's ⋮ "Copy Settings to Other Groups…" sets several at once.
    /// </summary>
    public static class GroupSettings
    {
        /// <summary>The settings fields of a group, by block (the table above). The component has fields of the same names (its old shared settings).</summary>
        public static readonly string[] Method = { "transferMethod", "anchorDistance", "anchorAutoMultiplier", "visibilityFiltering", "nNeighbors", "tCoef" };
        public static readonly string[] WeightMatching = { "weightAwareMatching", "weightMatchThreshold", "weightMatchForeignPenalty", "weightMatchPenalizedBones" };
        public static readonly string[] Positions = { "vertexTransformMode", "weldVertices", "weldDistance", "outfitAsOneMesh", "legsSpread", "legSpreadDegrees" };
        public static readonly string[] Smoothing =
        {
            "smoothIterations", "smoothStrength", "distanceSmoothEnabled", "distanceSmoothRadius", "distanceSmoothFalloff",
            "distanceSmoothIterations", "distanceSmoothStart", "distanceAttenuationRadius", "distanceAttenuationFalloff", "centerSmoothAxis",
            "centerSmoothFalloff", "sourceClampFactor",
        };
        public static readonly string[] Penetration = { "correctPenetration", "penetrationClearance", "penetrationMode" };
        public static readonly string[] Normals = { "recalculateNormals" };

        /// <summary>Every settings field of a group.</summary>
        public static IEnumerable<string> All()
        {
            foreach (string[] block in new[] { Method, WeightMatching, Positions, Smoothing, Penetration, Normals })
                foreach (string name in block) yield return name;
        }

        const BindingFlags Public = BindingFlags.Public | BindingFlags.Instance;

        static FieldInfo GroupField(string name) =>
            typeof(TransferGroup).GetField(name, Public) ?? throw new MissingFieldException(nameof(TransferGroup), name);

        /// <summary>Copies every settings field of <paramref name="from"/> onto <paramref name="to"/>; what they transfer is kept.</summary>
        public static void Copy(TransferGroup from, TransferGroup to)
        {
            if (from == null || to == null || from == to) return;
            foreach (string name in All())
            {
                FieldInfo f = GroupField(name);
                f.SetValue(to, f.GetValue(from));
            }
        }

        /// <summary>The two groups have the same settings.</summary>
        public static bool Same(TransferGroup a, TransferGroup b)
        {
            foreach (string name in All())
            {
                FieldInfo f = GroupField(name);
                if (!Equals(f.GetValue(a), f.GetValue(b))) return false;
            }
            return true;
        }

        /// <summary>
        /// The group a new group starts from: the last group with this source (Shape Toggle Setup adds groups of one body),
        /// else the last group, else null (the defaults).
        /// </summary>
        public static TransferGroup Template(IList<TransferGroup> groups, SkinnedMeshRenderer source)
        {
            if (groups == null) return null;
            TransferGroup last = null;
            for (int i = groups.Count - 1; i >= 0; i--)
            {
                TransferGroup g = groups[i];
                if (g == null) continue;
                if (source != null && g.sourceRenderer == source) return g;
                last ??= g;
            }
            return last;
        }

        /// <summary>
        /// Writes into the group the settings it ran with before 2.0.99: the component's shared value for every block the
        /// group did not override, and the component's Positions (which no group could override). The result is unchanged.
        /// </summary>
        public static void TakeEffective(ShapeTransferComponent component, TransferGroup group)
        {
            if (component == null || group == null) return;
            if (!group.overrideMethod) FromComponent(component, group, Method);
            if (!group.overrideWeightMatching) FromComponent(component, group, WeightMatching);
            FromComponent(component, group, Positions);
            if (!group.overrideSmoothing) FromComponent(component, group, Smoothing);
            if (!group.overridePenetration) FromComponent(component, group, Penetration);
            if (!group.overrideNormals) FromComponent(component, group, Normals);
        }

        static void FromComponent(ShapeTransferComponent component, TransferGroup group, string[] names)
        {
            foreach (string name in names)
            {
                FieldInfo c = typeof(ShapeTransferComponent).GetField(name, Public) ?? throw new MissingFieldException(nameof(ShapeTransferComponent), name);
                GroupField(name).SetValue(group, c.GetValue(component));
            }
        }
    }
}
