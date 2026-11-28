using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.UI
{
    /// <summary>
    /// The Bone L/R Detection rules (<see cref="LRDetectionSettings"/>), drawn in the settings
    /// window. They are one rule set for every mesh and session, so they no longer sit in each
    /// mesh section.
    /// </summary>
    internal static class BoneSideDetectionGUI
    {
        static readonly GUIContent PairsLabel = new GUIContent("Bone pairs",
            "Which bone a mirrored weight stroke paints. Strict: a bone's name and place must both match its partner. " +
            "By Name: names alone, even where the bones are not mirrored. Off: the same bone on both sides.");
        static readonly GUIContent[] PairsItems =
        {
            new GUIContent("Strict", "A bone's name and place must both match its partner; a bone across with no matching name pairs only as an exact mirror."),
            new GUIContent("By Name", "Pairs by name and the humanoid map, even where the two bones are not mirrored."),
            new GUIContent("Off", "No pairs: a mirrored stroke paints the same bone on the other side."),
        };

        /// <summary>Set the bone pairing mode and pair every mesh of the open session again.</summary>
        internal static void SetPairMode(BonePairMode mode)
        {
            if (BonePairSettings.Mode == mode) return;
            BonePairSettings.Mode = mode;
            RefreshSessionSides();
            SceneView.RepaintAll();
        }

        public static void Draw()
        {
            int mode = SettingRows.SegmentsRow(PairsLabel, (int)BonePairSettings.Mode, PairsItems);
            if (mode != (int)BonePairSettings.Mode) SetPairMode((BonePairMode)mode);
            EditorGUILayout.Space(2);

            var s = LRDetectionSettings.Default;
            EditorGUI.BeginChangeCheck();

            s.CaseInsensitive = EditorGUILayout.Toggle(
                new GUIContent("Case-insensitive", "All pattern comparisons ignore letter case when enabled."),
                s.CaseInsensitive);
            s.PreferHumanoidWhenAvailable = EditorGUILayout.Toggle(
                new GUIContent("Prefer Humanoid", "When the rig is humanoid, use Avatar metadata before name patterns."),
                s.PreferHumanoidWhenAvailable);
            s.StripBlenderDuplicateSuffix = EditorGUILayout.Toggle(
                new GUIContent("Strip Blender .NNN", "Strip '.001' / '.002' suffixes before matching and reattach them afterward. 'Bone_L.001' pairs with 'Bone_R.001'."),
                s.StripBlenderDuplicateSuffix);

            EditorGUILayout.Space(2);
            DrawNamePairList("Suffix pairs (end-of-name)", s.SuffixPairs);
            DrawNamePairList("Prefix pairs (start-of-name)", s.PrefixPairs);
            DrawNamePairList("Custom mappings (explicit name pairs)", s.CustomMappings);

            EditorGUILayout.Space(2);
            DrawRegexRuleList(s.RegexRules);

            EditorGUILayout.Space(4);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Reset to Defaults", EditorStyles.miniButton))
            {
                if (EditorUtility.DisplayDialog("Reset L/R detection rules?",
                        "Restore all suffix / prefix / regex / custom-mapping rules to the shipped defaults?",
                        "Reset", "Cancel"))
                {
                    s.ResetToDefaults();
                    s.SaveToEditorPrefs();
                    RefreshSessionSides();
                }
            }
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();

            if (EditorGUI.EndChangeCheck())
            {
                s.SaveToEditorPrefs();
                RefreshSessionSides();
            }
        }

        /// <summary>
        /// Add one custom left/right pair, save the rules, and re-apply them to every mesh of the
        /// session. Used by the bone group row's "Set L↔R mapping". The pair is saved in the same
        /// EditorPrefs rules as Settings ▸ Bone L/R Detection, so it survives a script reload.
        /// A pair that is already there, in either order, is skipped. Returns false when skipped.
        /// </summary>
        internal static bool AddCustomMapping(string boneName, string counterpartName)
        {
            if (string.IsNullOrEmpty(boneName) || string.IsNullOrEmpty(counterpartName)) return false;
            var s = LRDetectionSettings.Default;
            var cmp = s.CaseInsensitive ? System.StringComparison.OrdinalIgnoreCase : System.StringComparison.Ordinal;
            foreach (var p in s.CustomMappings)
            {
                if (p == null) continue;
                // Custom pairs work both ways, so B→A is the same pair as A→B.
                bool same = (string.Equals(p.Left, boneName, cmp) && string.Equals(p.Right, counterpartName, cmp))
                         || (string.Equals(p.Left, counterpartName, cmp) && string.Equals(p.Right, boneName, cmp));
                if (same)
                {
                    Debug.Log($"[Mesh Editor] L↔R mapping {boneName} ↔ {counterpartName} is already in the rules.");
                    return false;
                }
            }
            s.CustomMappings.Add(new LRDetectionSettings.NamePair(boneName, counterpartName));
            s.SaveToEditorPrefs();
            RefreshSessionSides();
            return true;
        }

        /// <summary>Re-apply the rules to every skinned mesh of the open session.</summary>
        internal static void RefreshSessionSides()
        {
            BonePairs.ForgetAll();
            var session = MeshEditorSession.Instance;
            if (session == null) return;
            foreach (var owner in session.EditSet.Owners)
            {
                if (!(owner.Renderer is SkinnedMeshRenderer smr) || owner.Groups == null) continue;
                owner.Groups.ApplyBonePairs(smr, BonePairs.Cached(smr));
            }
        }

        static void DrawNamePairList(string label, List<LRDetectionSettings.NamePair> list)
        {
            EditorGUILayout.LabelField(label, EditorStyles.miniBoldLabel);
            int removeAt = -1;
            for (int i = 0; i < list.Count; i++)
            {
                var p = list[i];
                EditorGUILayout.BeginHorizontal();
                p.Left = EditorGUILayout.TextField(p.Left ?? string.Empty);
                p.Right = EditorGUILayout.TextField(p.Right ?? string.Empty);
                if (GUILayout.Button("✕", EditorStyles.miniButton, GUILayout.Width(20)))
                    removeAt = i;
                EditorGUILayout.EndHorizontal();
            }
            if (removeAt >= 0) list.RemoveAt(removeAt);
            if (GUILayout.Button("+ add row", EditorStyles.miniButton))
                list.Add(new LRDetectionSettings.NamePair(string.Empty, string.Empty));
        }

        static void DrawRegexRuleList(List<LRDetectionSettings.RegexRule> list)
        {
            EditorGUILayout.LabelField("Regex rules (advanced)", EditorStyles.miniBoldLabel);
            int removeAt = -1;
            for (int i = 0; i < list.Count; i++)
            {
                var r = list[i];
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                r.Pattern = EditorGUILayout.TextField("Pattern", r.Pattern ?? string.Empty);
                r.LeftToRightReplacement = EditorGUILayout.TextField("L→R replace", r.LeftToRightReplacement ?? string.Empty);
                r.RightToLeftReplacement = EditorGUILayout.TextField("R→L replace", r.RightToLeftReplacement ?? string.Empty);
                EditorGUILayout.BeginHorizontal();
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("Remove Rule", EditorStyles.miniButton, GUILayout.Width(110)))
                    removeAt = i;
                EditorGUILayout.EndHorizontal();
                EditorGUILayout.EndVertical();
            }
            if (removeAt >= 0) list.RemoveAt(removeAt);
            if (GUILayout.Button("+ add regex rule", EditorStyles.miniButton))
                list.Add(new LRDetectionSettings.RegexRule());
        }
    }
}
