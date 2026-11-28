using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.UI.Shortcuts;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// The Join item (Docs/24, "Join"): Ctrl+J in the Scene view during a session, "Join Meshes…
    /// (Ctrl+J)" in the Shift+right-click menu, and GameObject > Bavi-Geometry > Join Meshes outside
    /// edit mode, which enters the Mesh Editor on the selected renderers and asks the same question
    /// (decision D11): the exit review stays the only way anything is written.
    /// </summary>
    internal static class JoinCommand
    {
        /// <summary>The shortcut's id in the registry.</summary>
        internal const string ShortcutId = "mesh.join";

        const string MenuPath = BaviMenu.JoinMeshes;   // "…": it asks first

        /// <summary>The menu label's key hint, "  (Ctrl+J)", from the registry (it is rebindable); empty when unbound.</summary>
        internal static string KeyHint()
        {
            ShortcutDef def = ShortcutRegistry.GetById(ShortcutId);
            return def == null || def.CurrentCombo.IsNone ? "" : "  (" + def.CurrentCombo.ToDisplay() + ")";
        }

        /// <summary>Add the item to <paramref name="menu"/>, greyed with the reason when it cannot run.</summary>
        internal static void AddTo(GenericMenu menu, MeshEditorSession session)
        {
            string label = "Join Meshes…" + KeyHint();
            string reason = session.JoinRefusal();
            if (reason != null) { menu.AddDisabledItem(new GUIContent(label + ": " + reason)); return; }
            menu.AddItem(new GUIContent(label), false, () => Run(session));
        }

        /// <summary>The key and the menu item: the question, then the Join, on the session it was asked of.</summary>
        internal static void Run(MeshEditorSession session)
        {
            if (MeshEditorSession.Instance != session) return;
            session.JoinMeshes();
            SceneView.RepaintAll();
        }

        /// <summary>The renderers of the selected objects that show a mesh, in selection order.</summary>
        static List<Renderer> SelectedRenderers()
        {
            var renderers = new List<Renderer>();
            foreach (GameObject go in Selection.gameObjects)
            {
                if (go == null) continue;
                Renderer renderer = go.GetComponent<Renderer>();
                if (renderer is SkinnedMeshRenderer smr && smr.sharedMesh != null && !renderers.Contains(renderer)) renderers.Add(renderer);
                else if (renderer is MeshRenderer && go.TryGetComponent(out MeshFilter filter) && filter.sharedMesh != null && !renderers.Contains(renderer)) renderers.Add(renderer);
            }
            return renderers;
        }

        [MenuItem(MenuPath, true)]
        static bool CanJoinSelection() => !MeshEditorSession.IsActive && SelectedRenderers().Count >= 2;

        /// <summary>Outside edit mode: enter the Mesh Editor on the selection, then ask (D11).</summary>
        [MenuItem(MenuPath, false, BaviMenu.JoinMeshesPriority)]
        static void JoinSelection()
        {
            List<Renderer> renderers = SelectedRenderers();
            if (MeshEditorSession.IsActive || renderers.Count < 2) return;
            MeshEditorSession session = MeshEditorSession.EnterSet(renderers);
            if (session == null) return;
            session.JoinMeshes();
            SceneView.RepaintAll();
        }
    }
}
