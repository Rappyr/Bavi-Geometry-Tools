using System;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE SETTINGS ROWS OF EVERY TRANSFER UI (2.0.90 in Advanced Shape Transfer; in Common since 2.0.95, so Weight
    /// Transfer draws its settings with the same code: until then it kept private copies that had drifted in names,
    /// ranges and units). Every row is one line: a name in the label column (<see cref="EditorGUIUtility.labelWidth"/>),
    /// its controls in the rest, and the control column lines up inside a box too (<see cref="BaviGui.LabelRow"/>).
    ///
    ///     Spatial smoothing          [====o=========] 2
    ///     ┌ Correct penetration                  (On) ┐
    ///     │ Clearance               [0.003] m          │
    ///
    /// | Row | Bound to a serialized field (prefab overrides, Undo) | Bound to a value (a window's own field) |
    /// |---|---|---|
    /// | A name, the controls after it | <see cref="Row"/> | <see cref="Row"/> |
    /// | On/off: an On/Off switch first in the control column | <see cref="SwitchRow(SerializedProperty, GUIContent, bool)"/> | <see cref="SwitchRow(GUIContent, bool)"/> |
    /// | A slider and its field, a unit after it when given | <see cref="Slider(Rect, SerializedProperty, float, float)"/> | <see cref="SliderRow"/>, <see cref="IntSliderRow"/> |
    /// | A number field (the shared width), a unit after it | <see cref="Float"/> | <see cref="NumberRow"/> |
    /// | Two or three short options as joined buttons | <see cref="Segments(Rect, SerializedProperty, GUIContent[])"/> | <see cref="SegmentsRow"/> |
    /// | A box whose caption carries the switch | <see cref="BeginSwitchBox"/> | <see cref="BaviGui.BeginFoldGroup"/> |
    /// | The save folder: the folder, or "Bavi-Generated beside each model", and Choose… | <see cref="FolderRow"/> | <see cref="FolderRow"/> |
    ///
    /// The look is the shared one of Docs/37 (<see cref="BaviGui"/>); these rows bind it to fields.
    /// </summary>
    public static class SettingRows
    {
        static float LabelWidth => EditorGUIUtility.labelWidth;

        /// <summary>A row with its name in the label column. The returned cutter holds the controls' part.</summary>
        public static RowCutter Row(GUIContent label, bool indent = false) => BaviGui.LabelRow(label, LabelWidth, indent);

        // ── Serialized fields ──

        /// <summary>An on/off setting: its name in the label column, an On/Off switch bound to <paramref name="prop"/> first in the control column. The rest is returned for its values.</summary>
        public static RowCutter SwitchRow(SerializedProperty prop, GUIContent label, bool indent = false)
        {
            var row = Row(label, indent);
            Switch(BaviGui.Middle(row.Left(BaviGui.SwitchWidth), BaviGui.LineHeight), prop, label.tooltip);
            return row;
        }

        /// <summary>An On/Off switch bound to a bool property. Returns its value after the click.</summary>
        public static bool Switch(Rect r, SerializedProperty prop, string tooltip)
        {
            EditorGUI.BeginProperty(r, GUIContent.none, prop);
            EditorGUI.BeginChangeCheck();
            bool now = BaviGui.Switch(r, prop.boolValue, tooltip);
            if (EditorGUI.EndChangeCheck()) prop.boolValue = now;
            EditorGUI.EndProperty();
            return prop.boolValue;
        }

        /// <summary>
        /// A box that folds, whose caption carries the On/Off switch bound to <paramref name="prop"/>.
        /// <paramref name="captionExtra"/> cuts more controls from the caption's right, left of the switch. Returns
        /// whether it is open, <paramref name="on"/> whether it is on: draw the content greyed while off, then
        /// <see cref="BaviGui.EndGroup"/>.
        /// </summary>
        public static bool BeginSwitchBox(SerializedProperty prop, GUIContent caption, out bool on, BaviGui.HeaderControls captionExtra = null,
            bool openByDefault = true)
        {
            bool value = prop.boolValue;
            bool before = value;
            bool open = BaviGui.BeginBox(caption, ref value, true, captionExtra, prop, null, openByDefault);
            if (value != before) prop.boolValue = value;
            on = prop.boolValue;
            return open;
        }

        /// <summary>The width a pill needs for its text.</summary>
        public static float PillWidth(GUIContent content) => BaviGui.Fit(BaviGui.PillToggle, content.text, 14f);

        /// <summary>
        /// A number field cut from the left (<see cref="BaviGui.NumberFieldWidth"/>), clamped to [min, max], shown in
        /// plain decimals ("0.00001", never "1E-05").
        /// </summary>
        public static void Float(ref RowCutter row, SerializedProperty prop, float min = 0f, float max = float.MaxValue, string tooltip = null)
        {
            Rect r = BaviGui.Middle(row.Left(BaviGui.NumberFieldWidth), BaviGui.LineHeight);
            if (tooltip != null) BaviGui.Hint(r, tooltip);
            EditorGUI.BeginProperty(r, GUIContent.none, prop);
            EditorGUI.BeginChangeCheck();
            float value = BaviGui.NumberField(r, prop.floatValue, tooltip);
            if (EditorGUI.EndChangeCheck()) prop.floatValue = Mathf.Clamp(value, min, max);
            EditorGUI.EndProperty();
        }

        /// <summary>
        /// A length kept in metres in <paramref name="prop"/>, shown and typed in <paramref name="unit"/> ("cm" or "mm"), the unit
        /// after the field (2.1.0: Advanced Shape Transfer, as Weight Transfer since its eighteenth round; the owner: the values
        /// should read in units fit for their size). Written only when the field is edited, so a preset is not turned into Custom
        /// by rounding; shown rounded to six places, so 0.003 m reads "3" mm, not "3.000000026".
        /// </summary>
        public static void Length(ref RowCutter row, SerializedProperty prop, float minMetres, float maxMetres, string unit, string tooltip = null)
        {
            double k = LengthScale(unit);
            Rect r = BaviGui.Middle(row.Left(BaviGui.NumberFieldWidth), BaviGui.LineHeight);
            if (tooltip != null) BaviGui.Hint(r, tooltip);
            EditorGUI.BeginProperty(r, GUIContent.none, prop);
            EditorGUI.BeginChangeCheck();
            double shown = BaviGui.NumberField(r, Math.Round(prop.floatValue * k, 6), tooltip);
            if (EditorGUI.EndChangeCheck()) prop.floatValue = Mathf.Clamp((float)(shown / k), minMetres, maxMetres);
            EditorGUI.EndProperty();
            Word(ref row, unit);
        }

        /// <summary>A length slider bound to <paramref name="prop"/> (metres), shown in <paramref name="unit"/>, its unit in the rows' unit slot.</summary>
        public static void LengthSlider(Rect r, SerializedProperty prop, float minMetres, float maxMetres, string unit)
        {
            var row = new RowCutter(r);
            UnitRight(ref row, unit);
            Rect s = BaviGui.Middle(row.Rest, BaviGui.LineHeight);
            EditorGUI.BeginProperty(s, GUIContent.none, prop);
            float now = LengthSlider(s, prop.floatValue, minMetres, maxMetres, unit);
            if (now != prop.floatValue) prop.floatValue = now;
            EditorGUI.EndProperty();
        }

        /// <summary>
        /// Two lengths that bound a range, on one row (2.1.0; the owner: "an intuitive slider that controls two points"):
        /// the first value's field, a slider with two handles, the second value's field, the unit. Both kept in metres in
        /// <paramref name="from"/> and <paramref name="to"/>, shown in <paramref name="unit"/>; the first never passes the second.
        /// A value past the slider's ends stays as it is until a handle is dragged (the fields take any value in range).
        /// </summary>
        public static void LengthRangeRow(GUIContent label, SerializedProperty from, SerializedProperty to, float minMetres, float maxMetres,
            float maxTypedMetres, string unit, string fromTip, string toTip)
        {
            var row = Row(label);
            UnitRight(ref row, unit);
            double k = LengthScale(unit);
            Rect toRect = BaviGui.Middle(row.Right(BaviGui.NumberFieldWidth), BaviGui.LineHeight);
            Rect fromRect = BaviGui.Middle(row.Left(BaviGui.NumberFieldWidth), BaviGui.LineHeight);
            Rect slider = BaviGui.Middle(row.Rest, BaviGui.LineHeight);
            slider.xMin += 2f;
            slider.xMax -= 2f;

            EditorGUI.BeginProperty(fromRect, GUIContent.none, from);
            EditorGUI.BeginChangeCheck();
            double a = BaviGui.NumberField(fromRect, Math.Round(from.floatValue * k, 6), fromTip);
            if (EditorGUI.EndChangeCheck()) from.floatValue = Mathf.Clamp((float)(a / k), 0f, to.floatValue);
            EditorGUI.EndProperty();

            EditorGUI.BeginProperty(toRect, GUIContent.none, to);
            EditorGUI.BeginChangeCheck();
            double b = BaviGui.NumberField(toRect, Math.Round(to.floatValue * k, 6), toTip);
            if (EditorGUI.EndChangeCheck()) to.floatValue = Mathf.Clamp((float)(b / k), Mathf.Max(from.floatValue, 1e-5f), maxTypedMetres);
            EditorGUI.EndProperty();

            if (slider.width < 24f) return;
            float lo = (float)(from.floatValue * k), hi = (float)(to.floatValue * k);
            float shownLo = Mathf.Clamp(lo, (float)(minMetres * k), (float)(maxMetres * k));
            float shownHi = Mathf.Clamp(hi, (float)(minMetres * k), (float)(maxMetres * k));
            BaviGui.Hint(slider, label.tooltip);
            EditorGUI.BeginChangeCheck();
            EditorGUI.MinMaxSlider(slider, ref shownLo, ref shownHi, (float)(minMetres * k), (float)(maxMetres * k));
            if (EditorGUI.EndChangeCheck())
            {
                // Rounded to the slider's step (0.1 of the unit), so a drag gives plain numbers.
                from.floatValue = (float)(Math.Round(shownLo, 1) / k);
                to.floatValue = (float)(Math.Max(Math.Round(shownHi, 1), Math.Round(shownLo, 1) + 0.1) / k);
            }
        }

        /// <summary>How many of <paramref name="unit"/> make a metre: 1000 for "mm", 100 for "cm", 1 otherwise.</summary>
        public static double LengthScale(string unit) => unit == "mm" ? 1000.0 : unit == "cm" ? 100.0 : 1.0;

        /// <summary>A double field over the rest of the row, kept at or above <paramref name="min"/>.</summary>
        public static void Double(ref RowCutter row, SerializedProperty prop, double min, string tooltip = null)
        {
            Rect r = BaviGui.Middle(row.Left(BaviGui.NumberFieldWidth), BaviGui.LineHeight);
            EditorGUI.BeginProperty(r, GUIContent.none, prop);
            EditorGUI.BeginChangeCheck();
            double value = BaviGui.NumberField(r, prop.doubleValue, tooltip);
            if (EditorGUI.EndChangeCheck()) prop.doubleValue = Math.Max(min, value);
            EditorGUI.EndProperty();
        }

        /// <summary>A slider with its number field over the rest of the row; a unit after it when given ("m").</summary>
        public static void Slider(Rect r, SerializedProperty prop, float min, float max, string unit = null)
        {
            var row = new RowCutter(r);
            if (unit != null) UnitRight(ref row, unit);
            EditorGUI.Slider(BaviGui.Middle(row.Rest, BaviGui.LineHeight), prop, min, max, GUIContent.none);
        }

        public static void IntSlider(Rect r, SerializedProperty prop, int min, int max) =>
            EditorGUI.IntSlider(BaviGui.Middle(r, BaviGui.LineHeight), prop, min, max, GUIContent.none);

        /// <summary>
        /// An enum's pull-down over the given rectangle. Not PropertyField: that would also draw the
        /// field's [Header] decorator (the component's fields have them) inside the row.
        /// </summary>
        public static void Enum(Rect r, SerializedProperty prop)
        {
            r = BaviGui.Middle(r, BaviGui.LineHeight);
            EditorGUI.BeginProperty(r, GUIContent.none, prop);
            EditorGUI.BeginChangeCheck();
            int index = EditorGUI.Popup(r, prop.enumValueIndex, prop.enumDisplayNames);
            if (EditorGUI.EndChangeCheck()) prop.enumValueIndex = index;
            EditorGUI.EndProperty();
        }

        /// <summary>
        /// Joined buttons over an enum or int property (two to four short options; every window draws such a choice
        /// the same way). <paramref name="items"/> are in the property's order.
        /// </summary>
        public static void Segments(Rect r, SerializedProperty prop, GUIContent[] items)
        {
            bool isEnum = prop.propertyType == SerializedPropertyType.Enum;
            int value = Mathf.Clamp(isEnum ? prop.enumValueIndex : prop.intValue, 0, items.Length - 1);
            EditorGUI.BeginProperty(r, GUIContent.none, prop);
            int picked = BaviGui.Segments(r, value, items);
            if (picked != value)
            {
                if (isEnum) prop.enumValueIndex = picked;
                else prop.intValue = picked;
            }
            EditorGUI.EndProperty();
        }

        // ── A window's own values ──

        /// <summary>An on/off setting bound to a value: its name, an On/Off switch. Returns the new state.</summary>
        public static bool SwitchRow(GUIContent label, bool on)
        {
            var row = Row(label);
            return BaviGui.Switch(BaviGui.Middle(row.Left(BaviGui.SwitchWidth), BaviGui.LineHeight), on, label.tooltip);
        }

        /// <summary>
        /// An on/off setting and its amount on one row (2.1.0, twentieth round: Weight Transfer's match checks): its name, an
        /// On/Off switch, then a slider and its field for the amount (named in <paramref name="amountTip"/>), greyed while off,
        /// a unit after it when given. Returns the new state; <paramref name="value"/> takes the new amount.
        /// </summary>
        public static bool SwitchSliderRow(GUIContent label, bool on, ref float value, float min, float max, string unit, string amountTip,
            string amountWord = null)
        {
            var row = Row(label);
            bool now = BaviGui.Switch(BaviGui.Middle(row.Left(BaviGui.SwitchWidth), BaviGui.LineHeight), on, label.tooltip);
            row.Left(6f);
            if (unit != null) UnitRight(ref row, unit);
            using (new EditorGUI.DisabledScope(!now))
            {
                // The amount's own name, short and grey before the slider ("max stretch"), so the number names its subject (a critic).
                if (!string.IsNullOrEmpty(amountWord))
                {
                    Word(ref row, amountWord, amountTip);
                    row.Left(4f);
                }
                Rect r = BaviGui.Middle(row.Rest, BaviGui.LineHeight);
                BaviGui.Hint(r, amountTip);
                value = EditorGUI.Slider(r, value, min, max);
            }
            return now;
        }

        /// <summary>A slider and its field over the control column, a unit after it when given ("m"). Returns the new value.</summary>
        public static float SliderRow(GUIContent label, float value, float min, float max, string unit = null)
        {
            var row = Row(label);
            if (unit != null) UnitRight(ref row, unit);
            Rect r = BaviGui.Middle(row.Rest, BaviGui.LineHeight);
            BaviGui.Hint(r, label.tooltip);
            return EditorGUI.Slider(r, value, min, max);
        }

        /// <summary>
        /// A length kept in metres, shown in <paramref name="unit"/> ("cm" or "mm"; 2.1.0, eighteenth round, the owner: "meters are
        /// too large when the differences are centimeters or even millimeters"). Returns metres; the value as it was when the
        /// slider was not touched, so a preset is not turned into Custom by rounding.
        /// </summary>
        public static float LengthRow(GUIContent label, float metres, float minMetres, float maxMetres, string unit)
        {
            var row = Row(label);
            UnitRight(ref row, unit);
            Rect r = BaviGui.Middle(row.Rest, BaviGui.LineHeight);
            BaviGui.Hint(r, label.tooltip);
            return LengthSlider(r, metres, minMetres, maxMetres, unit);
        }

        /// <summary>A length slider in <paramref name="unit"/> over <paramref name="r"/>, the value in metres.</summary>
        public static float LengthSlider(Rect r, float metres, float minMetres, float maxMetres, string unit)
        {
            float k = unit == "mm" ? 1000f : 100f;
            EditorGUI.BeginChangeCheck();
            float shown = EditorGUI.Slider(r, (float)Math.Round(metres * k, 5), minMetres * k, maxMetres * k);
            return EditorGUI.EndChangeCheck() ? shown / k : metres;
        }

        public static int IntSliderRow(GUIContent label, int value, int min, int max)
        {
            Rect r = BaviGui.Middle(Row(label).Rest, BaviGui.LineHeight);
            return EditorGUI.IntSlider(r, value, min, max);
        }

        /// <summary>A number field of the shared width, a unit after it when given. Returns the new value, at or above <paramref name="min"/>.</summary>
        public static double NumberRow(GUIContent label, double value, double min, string unit = null)
        {
            var row = Row(label);
            Rect r = BaviGui.Middle(row.Left(BaviGui.NumberFieldWidth), BaviGui.LineHeight);
            double now = Math.Max(min, BaviGui.NumberField(r, value, label.tooltip));
            if (unit != null) Word(ref row, unit);
            return now;
        }

        /// <summary>Joined buttons over the control column. Returns the chosen index.</summary>
        public static int SegmentsRow(GUIContent label, int value, GUIContent[] items) =>
            BaviGui.Segments(Row(label).Rest, value, items);

        /// <summary>A line of text over the control column, applied on Enter or when it loses focus. Returns the text.</summary>
        public static string TextRow(GUIContent label, string value)
        {
            Rect r = BaviGui.Middle(Row(label).Rest, BaviGui.LineHeight);
            BaviGui.Hint(r, label.tooltip);
            return EditorGUI.DelayedTextField(r, value ?? string.Empty);
        }

        /// <summary>A pull-down over the control column, for options too many or too long for joined buttons.</summary>
        public static int PopupRow(GUIContent label, int value, GUIContent[] items) =>
            EditorGUI.Popup(BaviGui.Middle(Row(label).Rest, BaviGui.LineHeight), value, items);

        // ── Words, warnings ──

        /// <summary>A short grey word cut from the left ("m", "within"), its width fitted to the text.</summary>
        public static void Word(ref RowCutter row, string text, string tooltip = null)
        {
            Rect r = row.Left(BaviGui.Fit(BaviGui.DimMiniStyle, text, 2f));
            GUI.Label(BaviGui.Middle(r, BaviGui.LineHeight), new GUIContent(text, tooltip), BaviGui.DimMiniStyle);
        }

        /// <summary>
        /// A unit cut from the right ("m" after a slider's field): one slot the width of "mm" for every short unit, so the
        /// fields of rows with a unit end at one place (2.1.0, twentieth round, a critic: "×", "cm" and "mm" set them at three);
        /// a longer unit takes its own width.
        /// </summary>
        static void UnitRight(ref RowCutter row, string unit)
        {
            float slot = Mathf.Max(14f, BaviGui.Fit(BaviGui.DimMiniStyle, "mm", 2f));
            Rect r = row.Right(Mathf.Max(slot, BaviGui.Fit(BaviGui.DimMiniStyle, unit, 2f)));
            GUI.Label(BaviGui.Middle(r, BaviGui.LineHeight), unit, BaviGui.DimMiniStyle);
        }

        /// <summary>The same unit slot as the rows' own (<see cref="UnitRight"/>), for a window's own row built by hand.</summary>
        public static void Unit(ref RowCutter row, string unit) => UnitRight(ref row, unit);

        /// <summary>A line in the warning colour, under the control column.</summary>
        public static void Warning(string text) => BaviGui.ProblemLine(LabelWidth, text);

        // ── The save folder ──

        static readonly GUIContent ChooseContent = new GUIContent("Choose…", "Choose a folder inside Assets, or go back to Bavi-Generated beside each model.");

        /// <summary>What an empty save folder means, in every window.</summary>
        // Short, so it fits beside Choose… (2.1.0: it was cut in every Simple Shape Transfer capture); the tooltip names
        // the Bavi-Generated folder.
        public const string DefaultFolderText = "Beside each model";

        /// <summary>
        /// The save folder row, one copy for every transfer UI: the folder (grey "Bavi-Generated beside each model" when
        /// empty; the warning colour when it is outside Assets) and Choose… with its two choices. <paramref name="set"/>
        /// runs after the GUI pass with the new folder ("" for the default).
        /// </summary>
        public static void FolderRow(GUIContent label, string folder, Action<string> set)
        {
            var row = Row(label);
            Rect choose = BaviGui.Middle(row.Right(BaviGui.Fit(EditorStyles.miniPullDown, ChooseContent.text, 8f)), BaviGui.LineHeight);
            folder ??= string.Empty;
            bool usable = folder.Length == 0 || MeshOutputFolder.TryNormalise(folder, out _, out _);
            Rect text = BaviGui.Middle(row.Rest, BaviGui.LineHeight);
            if (folder.Length == 0) BaviGui.FittedLabel(text, DefaultFolderText, BaviGui.DimLabelStyle,
                "A Bavi-Generated folder beside each target's model file (or beside its mesh asset), as page 36 lays it out.");
            else if (usable) BaviGui.FittedLabel(text, folder, EditorStyles.label, folder);
            else BaviGui.FittedLabel(text, folder, BaviGui.Tinted(BaviGui.DimLabelStyle, BaviGui.WarningText),
                folder + "\nNot inside this project's Assets folder: nothing can be written there.");

            if (!EditorGUI.DropdownButton(choose, ChooseContent, FocusType.Keyboard, EditorStyles.miniPullDown)) return;
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Choose a Folder…"), false, () =>
            {
                string start = folder.Length > 0 && usable ? folder : "Assets";
                string picked = EditorUtility.OpenFolderPanel("Save Folder", start, string.Empty);
                if (string.IsNullOrEmpty(picked)) return;
                if (!MeshOutputFolder.TryNormalise(picked, out string projectFolder, out string problem))
                {
                    EditorUtility.DisplayDialog("Save Folder", "Pick a folder inside this project's Assets folder (" + problem + ").", "OK");
                    return;
                }
                set(projectFolder);
            });
            if (folder.Length == 0) menu.AddDisabledItem(new GUIContent("Bavi-Generated Beside Each Model"), true);
            else menu.AddItem(new GUIContent("Bavi-Generated Beside Each Model"), false, () => set(string.Empty));
            menu.DropDown(choose);
        }

        /// <summary>
        /// A setter for <paramref name="prop"/> that a menu or a popup can call after this GUI pass, when
        /// the property itself may no longer be valid: it finds the field again on its object and applies
        /// the change (with Undo on a component, without it on a window).
        /// </summary>
        public static Action<Action<SerializedProperty>> Later(SerializedProperty prop)
        {
            UnityEngine.Object target = prop.serializedObject.targetObject;
            string path = prop.propertyPath;
            return set =>
            {
                if (target == null) return;
                var so = new SerializedObject(target);
                SerializedProperty p = so.FindProperty(path);
                if (p == null) return;
                set(p);
                if (target is EditorWindow) so.ApplyModifiedPropertiesWithoutUndo();
                else so.ApplyModifiedProperties();
                InternalEditorUtility.RepaintAllViews();
            };
        }
    }
}
