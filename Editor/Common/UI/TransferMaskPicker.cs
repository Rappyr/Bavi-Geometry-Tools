using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE TRANSFER MASK ROW (2.0.90), one copy for the Advanced Shape Transfer window, its component's
    /// groups and Weight Transfer (until 2.0.90 three copies of the same section). It works on the
    /// mask's NAME, so it binds to a window field and to a serialized group field alike.
    ///
    ///     Mask                  [Chest — on 3 of 5 meshes      ▾] [↻]
    ///     Invert                (Off)
    ///     Skip meshes without it (On)  2 of 5 meshes have no "Chest": skipped
    ///
    /// Since 2.0.91 the two options are rows with an On/Off switch, their names in the label column (they were pills
    /// holding their names, which the owner found misaligned). Since 2.0.95 an empty catalogue is said by the pull-down
    /// itself ("None (no target has a mask group)"; the ↻'s tooltip says how to paint one), not by a paragraph under it.
    ///
    /// | Part | What |
    /// |---|---|
    /// | Pull-down | None (the whole mesh), or a mask group found on the targets, with how many have it |
    /// | ↻ | Look for masks again (<see cref="TransferMaskCatalog.Gather"/>), after painting one in the Mesh Editor's Masks view |
    /// | Invert | Transfer only where the mask is NOT painted |
    /// | Skip meshes without it | A target without the mask is skipped; off, it is transferred unmasked |
    /// </summary>
    public static class TransferMaskPicker
    {
        // 2.1.0, glove-finger build (the owner: "consistent with wording and functionality"): the code now does what these say;
        // until then it kept the painted vertices and wrote the rest.
        static readonly GUIContent MaskLabel = new GUIContent("Mask",
            "A mask group painted in the Mesh Editor limits where the transfer writes: painted vertices are written, the rest keep " +
            "what they have; a partly painted vertex is a blend of the two. None: the whole mesh.");
        static readonly GUIContent InvertContent = new GUIContent("Invert",
            "Write only where the mask is NOT painted: the painted vertices keep what they have.");
        static readonly GUIContent SkipContent = new GUIContent("Skip meshes without it",
            "On: a target mesh without this mask is not written. Off: it is written unmasked.");
        const string RefreshTip = "Look for mask groups on the target meshes again. A mask group is painted in the Mesh Editor's Masks view.";

        /// <summary>
        /// Draw the row. <paramref name="maskName"/> is null or empty for None. <paramref name="refresh"/>
        /// re-gathers the catalogue (the caller owns it). True when anything changed.
        /// </summary>
        public static bool Draw(IList<TransferMaskCatalog.MaskEntry> catalog, ref string maskName, ref bool invert, ref bool skipMissing,
            Action refresh, float labelWidth = 0f)
        {
            if (labelWidth <= 0f) labelWidth = EditorGUIUtility.labelWidth;
            catalog ??= Array.Empty<TransferMaskCatalog.MaskEntry>();
            bool changed = false;

            RowCutter row = BaviGui.LabelRow(MaskLabel, labelWidth);
            if (refresh != null && BaviGui.RefreshButton(BaviGui.Middle(row.Right(24f), BaviGui.LineHeight), RefreshTip))
                refresh();

            // The pull-down: None, then each mask with its coverage. A chosen mask no target has any more stays listed.
            // With no mask group on any target, None says so in its own words (2.0.95: no paragraph under the row).
            bool noMasks = catalog.Count == 0 && string.IsNullOrEmpty(maskName);
            var labels = new List<GUIContent> { new GUIContent(noMasks ? "None (no target has a mask group)" : "None (the whole mesh)") };
            int selected = 0;
            foreach (TransferMaskCatalog.MaskEntry entry in catalog)
            {
                labels.Add(new GUIContent($"{entry.Name} — on {entry.TargetCount} of {entry.TotalTargets} {(entry.TotalTargets == 1 ? "mesh" : "meshes")}"));
                if (string.Equals(entry.Name, maskName, StringComparison.Ordinal)) selected = labels.Count - 1;
            }
            if (!string.IsNullOrEmpty(maskName) && selected == 0)
            {
                labels.Add(new GUIContent($"{maskName} — on no target"));
                selected = labels.Count - 1;
            }
            using (new EditorGUI.DisabledScope(noMasks))
            {
                int picked = EditorGUI.Popup(BaviGui.Middle(row.Rest, BaviGui.LineHeight), selected, labels.ToArray());
                if (picked != selected)
                {
                    maskName = picked == 0 ? null : picked - 1 < catalog.Count ? catalog[picked - 1].Name : maskName;
                    changed = true;
                }
            }

            if (string.IsNullOrEmpty(maskName)) return changed;

            row = BaviGui.LabelRow(InvertContent, labelWidth);
            bool newInvert = BaviGui.Switch(BaviGui.Middle(row.Left(BaviGui.SwitchWidth), BaviGui.LineHeight), invert, InvertContent.tooltip);
            row = BaviGui.LabelRow(SkipContent, labelWidth);
            bool newSkip = BaviGui.Switch(BaviGui.Middle(row.Left(BaviGui.SwitchWidth), BaviGui.LineHeight), skipMissing, SkipContent.tooltip);
            if (newInvert != invert) { invert = newInvert; changed = true; }
            if (newSkip != skipMissing) { skipMissing = newSkip; changed = true; }

            // How many targets lack the mask, beside the switch it concerns.
            foreach (TransferMaskCatalog.MaskEntry entry in catalog)
            {
                if (!string.Equals(entry.Name, maskName, StringComparison.Ordinal)) continue;
                int without = entry.TotalTargets - entry.TargetCount;
                if (without > 0)
                {
                    string text = $"{without} of {entry.TotalTargets} lack it";
                    string tip = $"{without} of {entry.TotalTargets} {(entry.TotalTargets == 1 ? "mesh has" : "meshes have")} no \"{maskName}\": " +
                                 (skipMissing ? "they are skipped." : "they are written unmasked.");
                    BaviGui.FittedLabel(BaviGui.Middle(row.Rest, BaviGui.LineHeight), text, BaviGui.DimMiniStyle, tip);
                }
            }
            return changed;
        }
    }
}
