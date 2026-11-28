using BaviGeometry.Common;
using System;
using UnityEditor;
using UnityEngine;
using BaviGeometry.MeshEditor.Core;

namespace BaviGeometry.MeshEditor.UI.Shortcuts
{
    /// <summary>Top-level grouping used by the rebind window, in its order.</summary>
    public enum ShortcutCategory
    {
        Selection,
        Transform,
        Sculpt,
        Brush,
        Paint,
        Display,
        Symmetry,
        Mesh,
        Session
    }

    /// <summary>
    /// One shortcut. Created once at InitializeOnLoad time (see <see cref="ShortcutDefaults"/>) and owned
    /// by <see cref="ShortcutRegistry"/>.
    ///
    /// | Kind | Dispatched | Rebindable | Listed |
    /// |---|---|---|---|
    /// | A command (<see cref="ShortcutRegistry.All"/>) | Yes, by <see cref="ShortcutRegistry.TryInvoke"/> | Yes | By category |
    /// | A fixed control (<see cref="ShortcutRegistry.Fixed"/>, 2.0.90): Tab, Esc, F, undo, the modal keys, the mouse | No: the Scene view handler and the tools match it themselves | No | Greyed, under "Fixed controls" |
    ///
    /// <see cref="CurrentCombo"/> is the live binding (<see cref="KeyCombo.None"/> when the user cleared
    /// it); <see cref="DefaultCombo"/> is the factory one, for Reset.
    /// </summary>
    public sealed class ShortcutDef
    {
        public string Id;                         // e.g. "selection.boxSelect": stable, the key a saved binding is stored under
        public string DisplayName;                // the menu's label: "Box Select"
        public string Description;                // tooltip for the rebind row
        public ShortcutCategory Category;
        public KeyCombo DefaultCombo;
        public KeyCombo CurrentCombo;
        public bool Rebindable = true;

        /// <summary>
        /// A fixed control (2.0.90): listed greyed and checked for conflicts, never dispatched by the
        /// registry. A key one (<see cref="CurrentCombo"/> set) is one a rebind would collide with.
        /// </summary>
        public bool Fixed;

        /// <summary>For a fixed control: its keys in words when they are not one combo ("G G", "Ctrl+Scroll", "Double-click").</summary>
        public Func<string> KeyText;

        /// <summary>For a fixed control: where it works ("While a brush size is adjusted").</summary>
        public string Context;

        /// <summary>
        /// Runs when the binding fires. The registry has already used the event, so a key never reaches
        /// Unity's own shortcuts too.
        /// </summary>
        public Action<MeshEditorSession, SceneView, Event> Invoke;

        /// <summary>
        /// Why the command cannot run now, in the menu's words ("no painted group"), or null when it can.
        /// A key that is refused is still used, and the reason goes to the status bar (2.0.90): it used to
        /// fall through to Unity, where Ctrl+2 opened the Game view.
        /// </summary>
        public Func<MeshEditorSession, string> Unavailable;

        /// <summary>The keys as the lists show them: a fixed control's words where it has them, else the combo ("—" unbound).</summary>
        public string Keys => KeyText != null ? KeyText() : CurrentCombo.ToDisplay();
    }
}
