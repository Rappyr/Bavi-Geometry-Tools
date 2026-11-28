using System;
using System.Collections.Generic;
using BaviGeometry.MeshEditor.UI.Shortcuts;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// THE DELETE MENU (Docs/24, "Keys and the Shift+right-click menu"): Vertices, Edges and Faces,
    /// the select mode's item first. Shift+X opens it at the cursor, and so does the Delete key (as
    /// Blender's X and Delete do; Unity's own Delete would delete the selected GameObject); the
    /// Shift+right-click menu has the same items under "Delete  (Shift+X)", in the mesh edits' section
    /// below View (since 2.0.38).
    ///
    /// An item that cannot run now is greyed, and its label says why: during a stroke, a modal
    /// transform, a mesh view or in Prefab Mode, and when the selection gives that item no face.
    /// Unity menus show no tooltips, so the rule a tooltip would carry (a Unity mesh cannot keep
    /// loose edges or vertices, so the corners of a deleted face go with it when no face is left)
    /// is in the quick start panel and on page 24.
    /// </summary>
    internal static class DeleteMenu
    {
        /// <summary>The shortcut's id in the registry.</summary>
        internal const string ShortcutId = "mesh.delete";

        /// <summary>One item of the menu.</summary>
        internal sealed class Item
        {
            public DeleteKind Kind;
            /// <summary>"Vertices", "Edges", "Faces".</summary>
            public string Name;
            /// <summary>Null when the item can run; otherwise why not, as its greyed label says.</summary>
            public string Reason;
            public bool Enabled => Reason == null;
        }

        /// <summary>Test seam: receives the items Shift+X would show, in place of the menu. Tests set it and set it back.</summary>
        internal static Action<List<Item>> ShowProbe;

        /// <summary>The three items for <paramref name="session"/> now, the select mode's item first, then the others in Blender's order.</summary>
        internal static List<Item> Items(MeshEditorSession session)
        {
            var order = new List<DeleteKind> { DeleteKind.Vertices, DeleteKind.Edges, DeleteKind.Faces };
            DeleteKind first = session.SelectMode == Core.ElementMode.Edge ? DeleteKind.Edges
                : session.SelectMode == Core.ElementMode.Face ? DeleteKind.Faces : DeleteKind.Vertices;
            order.Remove(first);
            order.Insert(0, first);
            var items = new List<Item>(3);
            foreach (DeleteKind kind in order)
                items.Add(new Item { Kind = kind, Name = kind.ToString(), Reason = session.DeleteRefusal(kind, out _) });
            return items;
        }

        /// <summary>The menu label's key hint, "  (Shift+X)", from the registry (it is rebindable); empty when unbound.</summary>
        internal static string KeyHint()
        {
            ShortcutDef def = ShortcutRegistry.GetById(ShortcutId);
            return def == null || def.CurrentCombo.IsNone ? "" : "  (" + def.CurrentCombo.ToDisplay() + ")";
        }

        /// <summary>
        /// Add the items to <paramref name="menu"/>: under <paramref name="prefix"/> ("Delete  (Shift+X)/")
        /// with their plain names, or at the top level as "Delete Vertices" when the prefix is empty.
        /// </summary>
        internal static void AddTo(GenericMenu menu, MeshEditorSession session, string prefix)
        {
            foreach (Item item in Items(session))
            {
                string label = string.IsNullOrEmpty(prefix) ? MeshEditorSession.DeleteLabel(item.Kind) : prefix + item.Name;
                if (!item.Enabled)
                {
                    menu.AddDisabledItem(new GUIContent(label + ": " + item.Reason));
                    continue;
                }
                DeleteKind kind = item.Kind;
                menu.AddItem(new GUIContent(label), false, () => Run(session, kind));
            }
        }

        /// <summary>Shift+X: the menu at the cursor.</summary>
        internal static void Show(MeshEditorSession session)
        {
            if (ShowProbe != null) { ShowProbe(Items(session)); return; }
            var menu = new GenericMenu();
            AddTo(menu, session, "");
            menu.ShowAsContext();
        }

        static double _shownByDeleteKeyAt = double.NegativeInfinity;

        /// <summary>
        /// The Delete key (<see cref="MeshEditorSceneViewHandler.HandleUnityDelete"/>): the same menu,
        /// once per press. The key can reach the Scene view twice, as the key and as Unity's Delete
        /// command made from it; the second within a fraction of a second opens nothing.
        /// </summary>
        internal static void ShowOncePerPress(MeshEditorSession session)
        {
            double now = EditorApplication.timeSinceStartup;
            if (now - _shownByDeleteKeyAt < 0.3) return;
            _shownByDeleteKeyAt = now;
            Show(session);
        }

        /// <summary>Tests: the next Delete key opens the menu again at once.</summary>
        internal static void ForgetDeleteKey() => _shownByDeleteKeyAt = double.NegativeInfinity;

        static void Run(MeshEditorSession session, DeleteKind kind)
        {
            // The menu answers on a later event: the session it was opened for must still be the running one.
            if (MeshEditorSession.Instance != session) return;
            session.DeleteSelected(kind);
            SceneView.RepaintAll();
        }
    }
}
