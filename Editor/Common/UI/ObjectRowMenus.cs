using System;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE ⋮ MENUS OF A TRANSFER WINDOW'S PICKED OBJECTS (2.0.95): the source renderer and the root its targets are under.
    /// One copy for Advanced Shape Transfer and Weight Transfer, so a menu learnt in one window is the same in the other
    /// (the owner's rule: "we don't want to teach the user the layout … a second time").
    ///
    /// | Menu | Items |
    /// |---|---|
    /// | Source | Use Selected, Select in Hierarchy, Show Mesh Asset, Clear |
    /// | Root | Use Selected, Use the Source's Root, Select in Hierarchy, Find Target Meshes Again, Clear |
    /// | A picked mesh (an asset or a scene object) | Use Selected, Select in Hierarchy or Show in Project, Show Mesh Asset, Swap Source and Target, Clear |
    /// | A Meshes card | Find Target Meshes Again, Open These Meshes in (the other transfer window) |
    ///
    /// The items run after the GUI pass: each one calls back with the new object, and the window refreshes and repaints.
    /// </summary>
    public static class ObjectRowMenus
    {
        /// <summary>The source renderer's ⋮.</summary>
        public static void ShowSource(SkinnedMeshRenderer current, Action<SkinnedMeshRenderer> set)
        {
            var menu = new GenericMenu();
            GameObject selected = Selection.activeGameObject;
            var selectedRenderer = selected != null ? selected.GetComponent<SkinnedMeshRenderer>() : null;
            if (selectedRenderer != null)
                menu.AddItem(new GUIContent($"Use Selected ({MenuSafe(selected.name)})"), false, () => set(selectedRenderer));
            else menu.AddDisabledItem(new GUIContent("Use Selected (no skinned mesh selected)"));
            if (current != null)
            {
                menu.AddItem(new GUIContent("Select in Hierarchy"), false, () =>
                {
                    if (current == null) return;
                    Selection.activeGameObject = current.gameObject;
                    EditorGUIUtility.PingObject(current.gameObject);
                });
                Mesh mesh = current.sharedMesh;
                if (mesh != null && EditorUtility.IsPersistent(mesh))
                    menu.AddItem(new GUIContent("Show Mesh Asset"), false, () => EditorGUIUtility.PingObject(mesh));
                else menu.AddDisabledItem(new GUIContent("Show Mesh Asset"));
                menu.AddSeparator(string.Empty);
                menu.AddItem(new GUIContent("Clear"), false, () => set(null));
            }
            menu.ShowAsContext();
        }

        /// <summary>
        /// The ⋮ of a picked mesh that can be an asset or a scene object (Simple Shape Transfer's source and target, 2.0.96):
        /// the source's items in the same words, Show in Project for an asset in place of Select in Hierarchy.
        /// <paramref name="mesh"/> is the mesh the pick resolves to (Show Mesh Asset when it is not the pick itself);
        /// <paramref name="swap"/> adds Swap Source and Target when given.
        /// </summary>
        public static void ShowPicked(UnityEngine.Object current, Mesh mesh, Action<UnityEngine.Object> set, Action swap = null)
        {
            var menu = new GenericMenu();
            UnityEngine.Object selected = Selection.activeObject;
            if (selected != null)
                menu.AddItem(new GUIContent($"Use Selected ({MenuSafe(selected.name)})"), false, () => set(selected));
            else menu.AddDisabledItem(new GUIContent("Use Selected (nothing selected)"));
            if (current != null)
            {
                bool asset = EditorUtility.IsPersistent(current);
                menu.AddItem(new GUIContent(asset ? "Show in Project" : "Select in Hierarchy"), false, () =>
                {
                    if (current == null) return;
                    Selection.activeObject = current is Component c ? c.gameObject : current;
                    EditorGUIUtility.PingObject(current);
                });
                if (mesh != null && mesh != current && EditorUtility.IsPersistent(mesh))
                    menu.AddItem(new GUIContent("Show Mesh Asset"), false, () => EditorGUIUtility.PingObject(mesh));
                else menu.AddDisabledItem(new GUIContent("Show Mesh Asset"));
            }
            if (swap != null)
            {
                menu.AddSeparator(string.Empty);
                menu.AddItem(new GUIContent("Swap Source and Target"), false, () => swap());
            }
            if (current != null)
            {
                menu.AddSeparator(string.Empty);
                menu.AddItem(new GUIContent("Clear"), false, () => set(null));
            }
            menu.ShowAsContext();
        }

        /// <summary>
        /// The root's ⋮. <paramref name="findAgain"/> looks for the meshes under it again, named <paramref name="findAgainLabel"/>
        /// (the Mesh Editor's root lists meshes to edit, not targets: "Find Meshes Again", 2026-11-22).
        /// </summary>
        public static void ShowRoot(GameObject current, SkinnedMeshRenderer source, Action<GameObject> set, Action findAgain,
            string findAgainLabel = "Find Target Meshes Again")
        {
            var menu = new GenericMenu();
            GameObject selected = Selection.activeGameObject;
            if (selected != null)
                menu.AddItem(new GUIContent($"Use Selected ({MenuSafe(selected.name)})"), false, () => set(selected));
            else menu.AddDisabledItem(new GUIContent("Use Selected (nothing selected)"));
            if (source != null)
            {
                GameObject top = AvatarRoots.Of(source.transform);
                menu.AddItem(new GUIContent($"Use the Source's Root ({MenuSafe(top.name)})"), false, () => set(top));
            }
            if (current != null)
            {
                menu.AddItem(new GUIContent("Select in Hierarchy"), false, () =>
                {
                    if (current == null) return;
                    Selection.activeGameObject = current;
                    EditorGUIUtility.PingObject(current);
                });
                menu.AddItem(new GUIContent(findAgainLabel), false, () => findAgain());
                menu.AddSeparator(string.Empty);
                menu.AddItem(new GUIContent("Clear"), false, () => set(null));
            }
            menu.ShowAsContext();
        }

        /// <summary>
        /// The ⋮ on a Meshes card's header: Find Target Meshes Again, greyed when <paramref name="findAgain"/> is null (no
        /// root); then, for each other transfer window (<see cref="TransferWindows"/>), "Open These Meshes in …", which opens
        /// it as a tab beside this one on the same source and avatar (2.0.97). Open Distance Visualizer was removed in
        /// 2.1.0 (the owner: the viewers show distances and results).
        /// </summary>
        public static void ShowMeshesCard(Action findAgain,
            Type window = null, SkinnedMeshRenderer source = null, GameObject root = null)
        {
            var menu = new GenericMenu();
            if (findAgain != null) menu.AddItem(new GUIContent("Find Target Meshes Again"), false, () => findAgain());
            else menu.AddDisabledItem(new GUIContent("Find Target Meshes Again"));
            if (window != null)
            {
                bool first = true;
                foreach (TransferWindows.Entry other in TransferWindows.Others(window))
                {
                    if (first) menu.AddSeparator(string.Empty);
                    first = false;
                    TransferWindows.Entry e = other;
                    menu.AddItem(new GUIContent($"Open These Meshes in {e.Title}"), false, () => e.Open(source, root));
                }
            }
            menu.ShowAsContext();
        }

        /// <summary>
        /// The ⋮ of a written mesh in a Last run list, the same in every transfer UI: Select in Hierarchy, Show Mesh Asset,
        /// and Revert This Mesh when <paramref name="revert"/> is given.
        /// </summary>
        public static void ShowWrittenMesh(Renderer renderer, Mesh written, Action revert)
        {
            var menu = new GenericMenu();
            if (renderer != null)
                menu.AddItem(new GUIContent("Select in Hierarchy"), false, () =>
                {
                    if (renderer == null) return;
                    Selection.activeGameObject = renderer.gameObject;
                    EditorGUIUtility.PingObject(renderer.gameObject);
                });
            else menu.AddDisabledItem(new GUIContent("Select in Hierarchy"));
            if (written != null && EditorUtility.IsPersistent(written))
                menu.AddItem(new GUIContent("Show Mesh Asset"), false, () => EditorGUIUtility.PingObject(written));
            else menu.AddDisabledItem(new GUIContent("Show Mesh Asset"));
            if (revert != null)
            {
                menu.AddSeparator(string.Empty);
                menu.AddItem(new GUIContent("Revert This Mesh"), false, () => revert());
            }
            menu.ShowAsContext();
        }

        /// <summary>GenericMenu reads "/" as a submenu: show a division slash instead.</summary>
        public static string MenuSafe(string name) => string.IsNullOrEmpty(name) ? "(unnamed)" : name.Replace('/', '∕');
    }
}
