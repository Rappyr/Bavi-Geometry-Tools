using BaviGeometry.Common;
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// User-configurable name-pattern rules for L/R bone counterpart detection.
    /// Persisted as JSON in EditorPrefs (key <see cref="EditorPrefsKey"/>) and
    /// edited in the "Bone L/R Detection" foldout of the Mesh Editor's settings window.
    ///
    /// Resolution order at <see cref="FindCounterpartName"/> time:
    ///   1. Custom mappings (explicit L↔R pairs by name) — beats everything
    ///   2. Humanoid Avatar data (caller supplies a resolved counterpart) — handled outside
    ///   3. Suffix pairs    (e.g. "_L"/"_R")
    ///   4. Prefix pairs    (e.g. "L_"/"R_")
    ///   5. Regex pairs     (advanced, optional)
    ///
    /// Defaults intentionally OMIT bare "Left/Right" and "left/right" suffixes
    /// to avoid false positives ("leftover_bone" must not resolve).
    /// </summary>
    [Serializable]
    public class LRDetectionSettings
    {
        public const string EditorPrefsKey = "BMeshEditor_LRDetectionRules";

        [Serializable]
        public class NamePair
        {
            public string Left;
            public string Right;
            public NamePair() { }
            public NamePair(string left, string right) { Left = left; Right = right; }
        }

        [Serializable]
        public class RegexRule
        {
            // The pattern is applied to the input name. The two replacements are
            // applied in the two directions: LeftToRightReplacement transforms
            // a left-side name into the right-side, and vice-versa.
            // Both replacements run against the same compiled Regex; only the
            // one whose pre-replacement name matches is used.
            public string Pattern;
            public string LeftToRightReplacement;
            public string RightToLeftReplacement;
        }

        [Tooltip("Match the trailing portion of the name. Case-insensitive when CaseInsensitive is on.")]
        public List<NamePair> SuffixPairs = new List<NamePair>
        {
            new NamePair("_L",     "_R"),
            new NamePair(".L",     ".R"),
            new NamePair("_Left",  "_Right"),
            new NamePair(".Left",  ".Right"),
        };

        [Tooltip("Match the leading portion of the name. Case-insensitive when CaseInsensitive is on.")]
        public List<NamePair> PrefixPairs = new List<NamePair>
        {
            new NamePair("L_",     "R_"),
            new NamePair("Left_",  "Right_"),
        };

        [Tooltip("Advanced regex-based matchers. Use when suffix / prefix swaps aren't enough.")]
        public List<RegexRule> RegexRules = new List<RegexRule>();

        [Tooltip("Explicit name-to-name overrides. Bidirectional: A→B implies B→A.")]
        public List<NamePair> CustomMappings = new List<NamePair>();

        [Tooltip("All pattern comparisons are case-insensitive when enabled.")]
        public bool CaseInsensitive = true;

        [Tooltip("When the rig is humanoid, prefer Avatar metadata over name patterns.")]
        public bool PreferHumanoidWhenAvailable = true;

        [Tooltip("Strip Blender duplicate-name suffix (e.g. '.001') before matching, then reattach it to the result so 'Bone_L.001' pairs with 'Bone_R.001'.")]
        public bool StripBlenderDuplicateSuffix = true;

        // ──────────────────────────────────────────────────────────────────
        // EditorPrefs persistence — JSON serialised under EditorPrefsKey.
        // ──────────────────────────────────────────────────────────────────

        static LRDetectionSettings _defaultInstance;
        // Cached compiled trailing-duplicate regex. \.\d+$ — one period, digits, end.
        static readonly Regex _trailingDupRegex = new Regex(@"\.\d+$", RegexOptions.CultureInvariant);

        public static LRDetectionSettings Default
        {
            get
            {
                if (_defaultInstance != null) return _defaultInstance;
                _defaultInstance = LoadFromEditorPrefs();
                return _defaultInstance;
            }
        }

        /// <summary>Clear the cached Default instance so the next access reloads from EditorPrefs.</summary>
        public static void InvalidateDefault()
        {
            _defaultInstance = null;
        }

        static LRDetectionSettings LoadFromEditorPrefs()
        {
            string json = EditorPrefs.GetString(EditorPrefsKey, null);
            if (string.IsNullOrEmpty(json)) return new LRDetectionSettings();
            try
            {
                var parsed = JsonUtility.FromJson<LRDetectionSettings>(json);
                if (parsed == null) return new LRDetectionSettings();
                // JsonUtility leaves lists null when the field was missing from
                // an older save. Re-defaultise so the rest of the code can
                // iterate without null-guards.
                if (parsed.SuffixPairs == null) parsed.SuffixPairs = new List<NamePair>();
                if (parsed.PrefixPairs == null) parsed.PrefixPairs = new List<NamePair>();
                if (parsed.RegexRules == null) parsed.RegexRules = new List<RegexRule>();
                if (parsed.CustomMappings == null) parsed.CustomMappings = new List<NamePair>();
                return parsed;
            }
            catch
            {
                return new LRDetectionSettings();
            }
        }

        /// <summary>Serialise the current state into EditorPrefs and invalidate the Default cache.</summary>
        public void SaveToEditorPrefs()
        {
            try
            {
                string json = JsonUtility.ToJson(this);
                EditorPrefs.SetString(EditorPrefsKey, json);
                _defaultInstance = this;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Mesh Editor] Failed to save L/R detection settings: {e.Message}");
            }
        }

        /// <summary>Restore the defaults shipped with the tool. Does not auto-save.</summary>
        public void ResetToDefaults()
        {
            var fresh = new LRDetectionSettings();
            SuffixPairs = fresh.SuffixPairs;
            PrefixPairs = fresh.PrefixPairs;
            RegexRules = fresh.RegexRules;
            CustomMappings = fresh.CustomMappings;
            CaseInsensitive = fresh.CaseInsensitive;
            PreferHumanoidWhenAvailable = fresh.PreferHumanoidWhenAvailable;
            StripBlenderDuplicateSuffix = fresh.StripBlenderDuplicateSuffix;
        }

        // ──────────────────────────────────────────────────────────────────
        // Public API
        // ──────────────────────────────────────────────────────────────────

        /// <summary>
        /// Returns the L/R counterpart name for <paramref name="name"/> using the
        /// configured rules. Returns <c>null</c> when no rule matches.
        /// </summary>
        public string FindCounterpartName(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;

            // Blender duplicate-name suffix preprocess: peel off a trailing
            // ".NNN" (one or more digits) so 'Bone_L.001' is matched against
            // its core 'Bone_L', then reattach the suffix to the result. A
            // recursive single-pass; multi-level ('Foo.001.002') intentionally
            // unsupported in v1 — extremely rare.
            string trailing = null;
            string core = name;
            if (StripBlenderDuplicateSuffix)
            {
                var m = _trailingDupRegex.Match(name);
                if (m.Success)
                {
                    trailing = m.Value;
                    core = name.Substring(0, name.Length - trailing.Length);
                }
            }

            string match = FindCounterpartNameCore(core);
            if (match == null) return null;
            return trailing != null ? match + trailing : match;
        }

        string FindCounterpartNameCore(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            StringComparison cmp = CaseInsensitive
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

            // 1. Custom mappings — bidirectional
            if (CustomMappings != null)
            {
                for (int i = 0; i < CustomMappings.Count; i++)
                {
                    var p = CustomMappings[i];
                    if (p == null || string.IsNullOrEmpty(p.Left) || string.IsNullOrEmpty(p.Right))
                        continue;
                    if (string.Equals(name, p.Left, cmp)) return p.Right;
                    if (string.Equals(name, p.Right, cmp)) return p.Left;
                }
            }

            // 2. Suffix pairs
            if (SuffixPairs != null)
            {
                for (int i = 0; i < SuffixPairs.Count; i++)
                {
                    var p = SuffixPairs[i];
                    if (p == null || string.IsNullOrEmpty(p.Left) || string.IsNullOrEmpty(p.Right))
                        continue;
                    if (name.EndsWith(p.Left, cmp))
                        return name.Substring(0, name.Length - p.Left.Length) + p.Right;
                    if (name.EndsWith(p.Right, cmp))
                        return name.Substring(0, name.Length - p.Right.Length) + p.Left;
                }
            }

            // 3. Prefix pairs
            if (PrefixPairs != null)
            {
                for (int i = 0; i < PrefixPairs.Count; i++)
                {
                    var p = PrefixPairs[i];
                    if (p == null || string.IsNullOrEmpty(p.Left) || string.IsNullOrEmpty(p.Right))
                        continue;
                    if (name.StartsWith(p.Left, cmp))
                        return p.Right + name.Substring(p.Left.Length);
                    if (name.StartsWith(p.Right, cmp))
                        return p.Left + name.Substring(p.Right.Length);
                }
            }

            // 4. Regex rules
            if (RegexRules != null)
            {
                RegexOptions opts = RegexOptions.CultureInvariant;
                if (CaseInsensitive) opts |= RegexOptions.IgnoreCase;
                for (int i = 0; i < RegexRules.Count; i++)
                {
                    var r = RegexRules[i];
                    if (r == null || string.IsNullOrEmpty(r.Pattern)) continue;
                    Regex rx;
                    try { rx = new Regex(r.Pattern, opts); }
                    catch { continue; }
                    if (!rx.IsMatch(name)) continue;

                    string l2r = r.LeftToRightReplacement;
                    string r2l = r.RightToLeftReplacement;
                    // Try left→right then right→left; whichever produces a *different* name wins.
                    if (!string.IsNullOrEmpty(l2r))
                    {
                        string candidate = rx.Replace(name, l2r);
                        if (!string.Equals(candidate, name, cmp))
                            return candidate;
                    }
                    if (!string.IsNullOrEmpty(r2l))
                    {
                        string candidate = rx.Replace(name, r2l);
                        if (!string.Equals(candidate, name, cmp))
                            return candidate;
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// Strip the L/R side from <paramref name="name"/>, returning the base name.
        /// Used by Merge / Split to find a shared base. Returns the input unchanged
        /// when no side suffix or prefix is recognised.
        /// </summary>
        public string StripSideAffix(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;
            StringComparison cmp = CaseInsensitive
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

            if (SuffixPairs != null)
            {
                for (int i = 0; i < SuffixPairs.Count; i++)
                {
                    var p = SuffixPairs[i];
                    if (p == null) continue;
                    if (!string.IsNullOrEmpty(p.Left) && name.EndsWith(p.Left, cmp))
                        return name.Substring(0, name.Length - p.Left.Length);
                    if (!string.IsNullOrEmpty(p.Right) && name.EndsWith(p.Right, cmp))
                        return name.Substring(0, name.Length - p.Right.Length);
                }
            }
            if (PrefixPairs != null)
            {
                for (int i = 0; i < PrefixPairs.Count; i++)
                {
                    var p = PrefixPairs[i];
                    if (p == null) continue;
                    if (!string.IsNullOrEmpty(p.Left) && name.StartsWith(p.Left, cmp))
                        return name.Substring(p.Left.Length);
                    if (!string.IsNullOrEmpty(p.Right) && name.StartsWith(p.Right, cmp))
                        return name.Substring(p.Right.Length);
                }
            }
            return name;
        }
    }
}
