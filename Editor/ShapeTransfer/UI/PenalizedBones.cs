using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// WEIGHT-AWARE MATCHING'S PENALIZED BONES as a list (2.0.90). The setting is one comma-separated
    /// string (<c>weightMatchPenalizedBones</c>, read by the service as "breast,=Hips"): an entry is a
    /// text a bone name contains, or with a leading "=" an exact bone name, case ignored. The window
    /// and the component edit it the same way here; until 2.0.90 the component showed the raw string.
    ///
    ///     [≈] breast                   3 bones  ⋮
    ///     [=] Hips                     1 bone   ⋮
    /// </summary>
    internal static class PenalizedBones
    {
        /// <summary>The entries of the string, trimmed, empty ones kept (a row just added to type into).</summary>
        public static List<string> Parse(string csv)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(csv)) return list;
            foreach (string part in csv.Split(',')) list.Add(part.Trim());
            return list;
        }

        public static string Join(IEnumerable<string> entries) => string.Join(",", entries);

        /// <summary>True when the bone matches the entry, by the service's rule (ShapeTransferService, weight-aware matching).</summary>
        public static bool Matches(string boneName, string entry)
        {
            if (string.IsNullOrEmpty(boneName) || string.IsNullOrEmpty(entry)) return false;
            entry = entry.Trim();
            bool exact = entry.StartsWith("=");
            string value = exact ? entry.Substring(1) : entry;
            if (string.IsNullOrEmpty(value)) return false;
            return exact
                ? string.Equals(boneName, value, StringComparison.OrdinalIgnoreCase)
                : boneName.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>How many of the bones an entry matches.</summary>
        public static int CountMatches(Transform[] bones, string entry)
        {
            int count = 0;
            if (bones == null) return 0;
            foreach (Transform bone in bones)
                if (bone != null && Matches(bone.name, entry)) count++;
            return count;
        }

        static readonly GUIContent ListContent = new GUIContent("Penalized bones",
            "Penalizes matches when a source vertex has weight on these bones but the target vertex " +
            "does not. ≈ matches substrings and = matches exact bone names (case-insensitive).");
        static readonly GUIContent AddContent = new GUIContent("+", "Add an entry to specify a full or partial bone name.");
        static readonly GUIContent FromSourceContent = new GUIContent("From Source…", "Pick a bone from the source renderer to add by exact name.");
        static readonly GUIContent ContainsContent = new GUIContent("≈", "Contains: every bone whose name contains this text. Click for the exact name.");
        static readonly GUIContent ExactContent = new GUIContent("=", "Exact: only the bone with this name. Click for every bone that contains it.");

        /// <summary>
        /// The heading row with + and From Source…, then the list (only while <paramref name="showList"/>: the heading
        /// stays, so the layout does not jump). Writes the property when anything changes.
        /// </summary>
        public static void Draw(SerializedProperty csv, Transform[] sourceBones, FixedList list, bool showList = true)
        {
            List<string> entries = Parse(csv.stringValue);
            bool changed = false;

            var row = new RowCutter(BaviGui.RowRect());
            bool hasBones = sourceBones != null && sourceBones.Length > 0;
            Rect from = row.Right(BaviGui.Fit(EditorStyles.miniButton, FromSourceContent.text, 12f));
            Rect add = row.Right(24f);
            BaviGui.FittedLabel(BaviGui.Middle(row.Rest, BaviGui.LineHeight), ListContent.text, EditorStyles.label, ListContent.tooltip);
            if (GUI.Button(BaviGui.Middle(add, BaviGui.LineHeight), AddContent, EditorStyles.miniButton))
            {
                entries.Add(string.Empty);
                changed = true;
            }
            using (new EditorGUI.DisabledScope(!hasBones))
                if (GUI.Button(BaviGui.Middle(from, BaviGui.LineHeight), FromSourceContent, EditorStyles.miniButton))
                {
                    var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (string e in entries) existing.Add(e.StartsWith("=") ? e.Substring(1) : e);
                    var later = SettingRows.Later(csv);
                    BonePickerPopup.Show(sourceBones, existing, picked =>
                        later(p => p.stringValue = Join(Append(Parse(p.stringValue), "=" + picked))));
                }

            if (!showList)
            {
                if (changed) csv.stringValue = Join(entries);
                return;
            }
            list.Searchable = false;
            list.EmptyText = "None: every source bone counts the same.";
            var menuSetter = SettingRows.Later(csv);
            list.Draw(entries.Count, null, (r, i) =>
            {
                BaviGui.DrawRowBackground(r, false);
                var cut = new RowCutter(new Rect(r.x + 4f, r.y, r.width - 8f, r.height));
                Rect mode = cut.Left(22f);
                Rect menu = cut.Right(18f);
                string entry = entries[i];
                bool exact = entry.StartsWith("=");
                string text = exact ? entry.Substring(1) : entry;
                string note = string.IsNullOrEmpty(text) ? "type a name" : CountText(CountMatches(sourceBones, entry), hasBones);
                // One column for the counts, so the text fields end at one edge (2.0.95).
                Rect noteRect = cut.Right(Mathf.Min(56f, cut.Width * 0.4f));

                if (GUI.Button(BaviGui.Middle(mode, BaviGui.LineHeight), exact ? ExactContent : ContainsContent, EditorStyles.miniButton))
                {
                    entries[i] = exact ? text : "=" + text;
                    changed = true;
                }
                string typed = EditorGUI.TextField(BaviGui.Middle(cut.Rest, BaviGui.LineHeight), text);
                if (typed != text)
                {
                    entries[i] = (exact ? "=" : string.Empty) + typed.Replace(",", string.Empty);
                    changed = true;
                }
                // "no bone" is a problem: the warning colour; the counts stay grey (a critic, Docs/37 rules 6 and 11).
                BaviGui.FittedLabel(BaviGui.Middle(noteRect, BaviGui.LineHeight), note,
                    note == "no bone" ? BaviGui.Tinted(BaviGui.DimMiniRightStyle, BaviGui.WarningText) : BaviGui.DimMiniRightStyle);
                if (BaviGui.RowMenuButton(menu))
                {
                    int index = i;
                    var m = new GenericMenu();
                    m.AddItem(new GUIContent("Bone Name Contains It (≈)"), !exact, () => menuSetter(p => p.stringValue = Join(SetAt(Parse(p.stringValue), index, false))));
                    m.AddItem(new GUIContent("Exact Bone Name (=)"), exact, () => menuSetter(p => p.stringValue = Join(SetAt(Parse(p.stringValue), index, true))));
                    m.AddSeparator(string.Empty);
                    m.AddItem(new GUIContent("Remove"), false, () => menuSetter(p => p.stringValue = Join(RemoveAt(Parse(p.stringValue), index))));
                    m.ShowAsContext();
                }
            });

            if (changed) csv.stringValue = Join(entries);
        }

        static string CountText(int count, bool hasBones) =>
            !hasBones ? string.Empty : count == 0 ? "no bone" : count == 1 ? "1 bone" : $"{count} bones";

        static List<string> Append(List<string> entries, string entry)
        {
            entries.RemoveAll(string.IsNullOrEmpty);
            entries.Add(entry);
            return entries;
        }

        static List<string> SetAt(List<string> entries, int index, bool exact)
        {
            if (index < 0 || index >= entries.Count) return entries;
            string text = entries[index].StartsWith("=") ? entries[index].Substring(1) : entries[index];
            entries[index] = exact ? "=" + text : text;
            return entries;
        }

        static List<string> RemoveAt(List<string> entries, int index)
        {
            if (index >= 0 && index < entries.Count) entries.RemoveAt(index);
            return entries;
        }
    }
}
