using UnityEditor;
using UnityEngine;
using BaviGeometry.MeshEditor.UI.Shortcuts;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// The Split Faces item: Y at the cursor's Scene view, and "Split Faces (Y)" in the Shift+right-click
    /// menu, greyed with the reason when it cannot run (Docs/24, "Keys and the Shift+right-click menu").
    /// </summary>
    internal static class SplitFacesCommand
    {
        /// <summary>The shortcut's id in the registry.</summary>
        internal const string ShortcutId = "mesh.splitFaces";

        /// <summary>The menu label's key hint, "  (Y)", from the registry (it is rebindable); empty when unbound.</summary>
        internal static string KeyHint()
        {
            ShortcutDef def = ShortcutRegistry.GetById(ShortcutId);
            return def == null || def.CurrentCombo.IsNone ? "" : "  (" + def.CurrentCombo.ToDisplay() + ")";
        }

        /// <summary>Add the item to <paramref name="menu"/>, greyed with the reason when it cannot run.</summary>
        internal static void AddTo(GenericMenu menu, MeshEditorSession session)
        {
            string label = MeshEditorSession.SplitFacesLabel + KeyHint();
            string reason = session.SplitFacesRefusal(out _);
            if (reason != null) { menu.AddDisabledItem(new GUIContent(label + ": " + reason)); return; }
            menu.AddItem(new GUIContent(label), false, () => Run(session));
        }

        /// <summary>The key and the menu item: split now, on the session it was asked of.</summary>
        internal static void Run(MeshEditorSession session)
        {
            if (MeshEditorSession.Instance != session) return;
            session.SplitSelectedFaces();
            SceneView.RepaintAll();
        }
    }
}
