using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// THE TOGGLE CARD OF THE TWO SETUPS (2.1.0, eleventh round; the owner: "Having two different setups does feel
    /// strange", and show "only the essential information like what name &amp; path they want for the toggle… more settings
    /// can be present but should be collapsed"). Copy to Component and Shape Toggle Setup draw the same card:
    ///
    ///     ▾ Toggle                                   [On]
    ///       Toggle name   [Thicc_Example          ]      (empty: each shape's own name)
    ///       Menu folder   [Shapes                 ]
    ///       ▸ Options                                     (Default on, Saved, Slider: folded)
    ///
    /// The options are kept between setups and shared by both windows (EditorPrefs). Without VRCFury the switch is Off and
    /// greyed, with one problem line. What the toggles will be is said once, in the window's bar (<see cref="Plan"/>).
    /// </summary>
    internal sealed class ToggleCard
    {
        const string Prefs = "BaviToggleCard_";
        static readonly GUIContent Title = new GUIContent("Toggle",
            "VRCFury toggles in the avatar's menu for the shapes. A shape that has a toggle already keeps it. Off: no toggle.");
        static readonly GUIContent NameContent = new GUIContent("Toggle name",
            "Empty: each shape gets its own toggle, named after it. A name: one toggle with this name turns every shape on together. " +
            "A '/' becomes '-': submenus go in Menu folder.");
        static readonly GUIContent FolderContent = new GUIContent("Menu folder", "Submenu path in the avatar's menu where the toggles are placed. Leave empty for the top-level menu.");
        static readonly GUIContent OptionsContent = new GUIContent("Options", "How the toggle behaves in VRChat (VRCFury's own choices)");
        static readonly GUIContent DefaultOnContent = new GUIContent("Default on", "The toggle starts on (VRCFury's Default On).");
        static readonly GUIContent SavedContent = new GUIContent("Saved", "The toggle keeps its state across worlds (VRCFury's Saved).");
        static readonly GUIContent SliderContent = new GUIContent("Slider", "Uses a 0 to 100 radial slider for the blendshape instead of an on/off toggle (VRCFury's Slider).");
        const string NameControl = "BaviToggleCard.Name";

        /// <summary>The card's switch (worked out by the window: On when there is a toggle to make).</summary>
        public bool On;

        static string ToggleName { get => EditorPrefs.GetString(Prefs + "Name", ""); set => EditorPrefs.SetString(Prefs + "Name", value ?? ""); }
        static string Folder { get => EditorPrefs.GetString(Prefs + "Folder", "Shapes"); set => EditorPrefs.SetString(Prefs + "Folder", value ?? ""); }
        static bool DefaultOn { get => EditorPrefs.GetBool(Prefs + "DefaultOn", true); set => EditorPrefs.SetBool(Prefs + "DefaultOn", value); }
        static bool Saved { get => EditorPrefs.GetBool(Prefs + "Saved", true); set => EditorPrefs.SetBool(Prefs + "Saved", value); }
        static bool Slider { get => EditorPrefs.GetBool(Prefs + "Slider", false); set => EditorPrefs.SetBool(Prefs + "Slider", value); }

        /// <summary>Draws the card for <paramref name="shapes"/>. True when something on it changed.</summary>
        public bool Draw(IList<string> shapes)
        {
            bool vrcFury = VrcFuryToggles.Available;
            EditorGUI.BeginChangeCheck();
            bool open = BaviGui.BeginSection(SessionState.GetBool(Prefs + "Open", true), Title, null, (ref RowCutter r) =>
            {
                using (new EditorGUI.DisabledScope(!vrcFury))
                    On = BaviGui.Switch(r.Right(BaviGui.SwitchWidth), On && vrcFury,
                        vrcFury ? "Make the toggles" : "VRCFury is not in this project") && vrcFury;
            });
            SessionState.SetBool(Prefs + "Open", open);
            if (open)
            {
                float column = EditorGUIUtility.labelWidth;
                if (!vrcFury) BaviGui.ProblemLine(column, "VRCFury is not in this project: no toggle is made.");
                using (new EditorGUI.DisabledScope(!vrcFury || !On))
                {
                    RowCutter row = BaviGui.LabelRow(NameContent, column);
                    Rect field = BaviGui.Middle(row.Rest, BaviGui.LineHeight);
                    GUI.SetNextControlName(NameControl);
                    ToggleName = EditorGUI.TextField(field, ToggleName);
                    // While empty, what the toggles are called, inside the field (not under the caret: it would read as a value).
                    if (string.IsNullOrEmpty(ToggleName) && Event.current.type == EventType.Repaint && GUI.GetNameOfFocusedControl() != NameControl)
                        GUI.Label(new Rect(field.x + 3f, field.y, field.width - 6f, field.height),
                            shapes != null && shapes.Count == 1 ? shapes[0] : "each shape's name", BaviGui.DimLabelStyle);
                    row = BaviGui.LabelRow(FolderContent, column);
                    Folder = EditorGUI.TextField(BaviGui.Middle(row.Rest, BaviGui.LineHeight), Folder);
                    if (BaviGui.BeginBox(OptionsContent, null, Prefs + "Options", openByDefault: false))
                    {
                        DefaultOn = SettingRows.SwitchRow(DefaultOnContent, DefaultOn);
                        Saved = SettingRows.SwitchRow(SavedContent, Saved);
                        Slider = SettingRows.SwitchRow(SliderContent, Slider);
                    }
                    BaviGui.EndGroup();
                }
            }
            BaviGui.EndSection(open);
            return EditorGUI.EndChangeCheck();
        }

        /// <summary>The options as the setup takes them.</summary>
        public ShapeToggleSetup.Options Options() => new ShapeToggleSetup.Options
        {
            MakeToggles = On && VrcFuryToggles.Available,
            MenuFolder = Folder,
            DefaultOn = DefaultOn,
            Saved = Saved,
            Slider = Slider,
            ToggleName = ToggleName,
        };

        /// <summary>
        /// The toggles the setup will make, in a few words for the bar: "the toggle Shapes/Thicc_Example", "3 toggles in
        /// Shapes", or null when none (Off, no VRCFury, every shape has one).
        /// </summary>
        public string Plan(IList<string> shapes, ICollection<string> haveToggles)
        {
            ShapeToggleSetup.Options o = Options();
            if (!o.MakeToggles || shapes == null) return null;
            var fresh = new List<string>();
            foreach (string s in shapes) if (haveToggles == null || !haveToggles.Contains(s)) fresh.Add(s);
            if (fresh.Count == 0) return null;
            if (o.Named) return "the toggle " + o.MenuPath(o.ToggleName.Trim().Replace('/', '-'));
            if (fresh.Count == 1) return "the toggle " + o.MenuPath(fresh[0]);
            return string.IsNullOrWhiteSpace(o.MenuFolder) ? $"{fresh.Count} toggles" : $"{fresh.Count} toggles in {o.MenuFolder.Trim().TrimEnd('/')}";
        }
    }
}
