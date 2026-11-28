using System;
using System.Collections.Generic;
using System.Reflection;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// ADVANCED SHAPE TRANSFER'S PRESETS (2.1.0; the owner's list and order). A preset sets every value of the Matching and
    /// Smoothing cards that shape the result: the method and its box, weight-aware matching, both smoothings, Correct
    /// penetration and the limits. Not the Positions box (Transform mode, welding, Outfit as one mesh: they depend on how the
    /// meshes were made, not on the look wanted), not Recalculate normals, the targets, the shapes, the mask or the output.
    /// The window and every component group show one, from the same values (<see cref="Values"/>), so the two never drift.
    ///
    /// | Preset | Values, from Default's |
    /// |---|---|
    /// | Default | As a new group: Surface Projection, Auto ×2, spatial smoothing off, Smooth far from the source on, Correct penetration on, the centre plane X within 1 cm |
    /// | Smooth | Spatial smoothing on at strength 1 (2 passes) |
    /// | Breasts | Weight-aware matching on (the "breast" bones penalized), spatial smoothing 2 × 0.5 |
    /// | Breasts Center Smoothed | Breasts, with spatial smoothing 3 × 0.7 and the centre plane X within 3 cm |
    /// | Skin-Tight | Spatial smoothing and Smooth far from the source off, so clothing on the skin follows the body's shape as it is |
    ///
    /// Nothing is stored: the preset shown is the one whose values all match (Custom when none does), as Weight Transfer's.
    /// So no saved format changes (page 48). Tests: <c>ShapeTransferPresetsTests</c>.
    /// </summary>
    internal static class ShapeTransferPresets
    {
        internal enum Preset { Custom, Default, Smooth, Breasts, BreastsCenterSmoothed, SkinTight }

        /// <summary>The presets in the menu's order (the owner's).</summary>
        internal static readonly Preset[] All = { Preset.Default, Preset.Smooth, Preset.Breasts, Preset.BreastsCenterSmoothed, Preset.SkinTight };

        /// <summary>The fields a preset sets: the Method, Weight-aware matching, Smoothing (with the limits) and Penetration blocks.</summary>
        internal static readonly string[] Fields = Join(GroupSettings.Method, GroupSettings.WeightMatching, GroupSettings.Smoothing, GroupSettings.Penetration);

        internal static string Name(Preset preset) => preset switch
        {
            Preset.Default => "Default",
            Preset.Smooth => "Smooth",
            Preset.Breasts => "Breasts",
            Preset.BreastsCenterSmoothed => "Breasts Center Smoothed",
            Preset.SkinTight => "Skin-Tight",
            _ => "Custom",
        };

        internal static readonly GUIContent Tip = new GUIContent("Preset",
            "A preset sets the method, weight-aware matching, both smoothings, " +
            "Correct penetration and the limits (not Positions, Recalculate " +
            "normals, the meshes, the shapes, the mask or the output). " +
            "Custom: no preset matches.\n\nDefault: most clothing.\nSmooth: " +
            "full spatial smoothing, for spiky or creased results.\nBreasts: " +
            "weight-aware matching, so clothing between and under the " +
            "breasts does not take a breast's shape.\nBreasts Center Smoothed: " +
            "Breasts with more smoothing and a 3 cm center plane, so clothing " +
            "between the breasts stays on the center line.\nSkin-Tight: " +
            "no smoothing, for clothing on the skin (stockings, a bodysuit).");

        /// <summary>A new group holding <paramref name="preset"/>'s values (Custom gives Default's).</summary>
        internal static TransferGroup Values(Preset preset)
        {
            var g = new TransferGroup();
            switch (preset)
            {
                case Preset.Smooth:
                    g.smoothIterations = 2;
                    g.smoothStrength = 1f;
                    break;
                case Preset.Breasts:
                    Breasts(g);
                    break;
                case Preset.BreastsCenterSmoothed:
                    Breasts(g);
                    g.smoothIterations = 3;
                    g.smoothStrength = 0.7f;
                    g.centerSmoothAxis = 0;
                    g.centerSmoothFalloff = 0.03f;
                    break;
                case Preset.SkinTight:
                    g.smoothIterations = 0;
                    g.distanceSmoothEnabled = false;
                    break;
            }
            return g;
        }

        static void Breasts(TransferGroup g)
        {
            g.weightAwareMatching = true;
            g.weightMatchPenalizedBones = "breast";
            g.smoothIterations = 2;
            g.smoothStrength = 0.5f;
        }

        /// <summary>The preset whose values all equal the fields <paramref name="find"/> reads, or Custom.</summary>
        internal static Preset Matching(FindSetting find)
        {
            foreach (Preset preset in All)
            {
                TransferGroup values = Values(preset);
                bool same = true;
                foreach (string name in Fields)
                {
                    SerializedProperty p = find(name);
                    if (p == null || !Same(p, Field(name).GetValue(values))) { same = false; break; }
                }
                if (same) return preset;
            }
            return Preset.Custom;
        }

        /// <summary>Writes <paramref name="preset"/>'s values into the fields <paramref name="find"/> reads (one Undo step on a component).</summary>
        internal static void Apply(FindSetting find, Preset preset)
        {
            SerializedProperty any = find(Fields[0]);
            if (any == null) return;
            UnityEngine.Object target = any.serializedObject.targetObject;
            if (target == null) return;
            string prefix = any.propertyPath.Substring(0, any.propertyPath.Length - Fields[0].Length);
            var so = new SerializedObject(target);
            TransferGroup values = Values(preset);
            foreach (string name in Fields) Set(so.FindProperty(prefix + name), Field(name).GetValue(values));
            if (target is EditorWindow) so.ApplyModifiedPropertiesWithoutUndo();
            else so.ApplyModifiedProperties();
            any.serializedObject.Update();
            UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
        }

        /// <summary>
        /// "Preset: Default ▾" cut from the right of a heading's row (Weight Transfer's look); its menu lists the presets, the one
        /// shown ticked. A choice is written after the GUI pass.
        /// </summary>
        internal static void PullDown(ref RowCutter row, FindSetting find)
        {
            Preset shown = Matching(find);
            string text = "Preset: " + Name(shown);
            Rect r = BaviGui.Middle(row.Right(Mathf.Min(row.Width * 0.6f, BaviGui.Fit(EditorStyles.miniPullDown, text, 4f))), BaviGui.LineHeight);
            var content = new GUIContent(BaviGui.Ellipsize(text, EditorStyles.miniPullDown, r.width), Tip.tooltip);
            if (!EditorGUI.DropdownButton(r, content, FocusType.Keyboard, EditorStyles.miniPullDown)) return;
            var menu = new GenericMenu();
            foreach (Preset preset in All)
            {
                Preset p = preset;
                menu.AddItem(new GUIContent(Name(p)), shown == p, () => Apply(find, p));
            }
            menu.DropDown(r);
        }

        // ── Fields ──

        const BindingFlags Public = BindingFlags.Public | BindingFlags.Instance;

        static FieldInfo Field(string name) =>
            typeof(TransferGroup).GetField(name, Public) ?? throw new MissingFieldException(nameof(TransferGroup), name);

        static bool Same(SerializedProperty p, object value) => value switch
        {
            bool b => p.propertyType == SerializedPropertyType.Boolean && p.boolValue == b,
            int i => p.propertyType == SerializedPropertyType.Integer && p.intValue == i,
            float f => p.propertyType == SerializedPropertyType.Float && Mathf.Abs(p.floatValue - f) <= 1e-6f * Mathf.Max(1f, Mathf.Abs(f)),
            double d => p.propertyType == SerializedPropertyType.Float && Math.Abs(p.doubleValue - d) <= 1e-9 * Math.Max(1.0, Math.Abs(d)),
            string s => p.propertyType == SerializedPropertyType.String && p.stringValue == s,
            Enum e => p.propertyType == SerializedPropertyType.Enum && p.intValue == Convert.ToInt32(e),
            _ => false,
        };

        static void Set(SerializedProperty p, object value)
        {
            if (p == null) return;
            switch (value)
            {
                case bool b: p.boolValue = b; break;
                case int i: p.intValue = i; break;
                case float f: p.floatValue = f; break;
                case double d: p.doubleValue = d; break;
                case string s: p.stringValue = s; break;
                case Enum e: p.intValue = Convert.ToInt32(e); break;
            }
        }

        static string[] Join(params string[][] lists)
        {
            var all = new List<string>();
            foreach (string[] list in lists) all.AddRange(list);
            return all.ToArray();
        }
    }
}
