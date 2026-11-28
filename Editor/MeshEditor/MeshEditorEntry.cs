using System;
using System.Collections.Generic;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.Shapes;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>Hierarchy-driven entry shared by the editor button and Tab shortcuts.</summary>
    public static class MeshEditorEntry
    {
        /// <summary>
        /// Collect only renderer components on the selected scene objects. The active selected
        /// object comes first for panel focus; it never adds an object to the editing set.
        /// </summary>
        public static List<Renderer> CollectSelection(IReadOnlyList<GameObject> selectedObjects, GameObject activeObject = null)
        {
            var result = new List<Renderer>();
            if (selectedObjects == null) return result;
            var selected = new HashSet<GameObject>();
            foreach (var go in selectedObjects)
                if (go != null && !EditorUtility.IsPersistent(go) && go.scene.IsValid() && go.scene.isLoaded)
                    selected.Add(go);

            var seen = new HashSet<Renderer>();
            if (activeObject != null && selected.Contains(activeObject)) AddRenderers(activeObject, result, seen);
            foreach (var go in selectedObjects)
                if (go != null && selected.Contains(go)) AddRenderers(go, result, seen);
            return result;
        }

        static void AddRenderers(GameObject go, List<Renderer> result, HashSet<Renderer> seen)
        {
            foreach (var renderer in go.GetComponents<Renderer>())
                if ((renderer is MeshRenderer || renderer is SkinnedMeshRenderer) && seen.Add(renderer))
                    result.Add(renderer);
        }

        public static bool TryEnterHierarchySelection(out string error)
        {
            try
            {
                EnterSelection(UnityEditor.Selection.gameObjects, UnityEditor.Selection.activeGameObject);
                error = null;
                return true;
            }
            catch (Exception exception)
            {
                error = exception.Message;
                return false;
            }
        }

        internal static MeshEditorSession EnterSelection(IReadOnlyList<GameObject> selectedObjects, GameObject activeObject = null)
        {
            if (MeshEditorSession.IsActive)
                throw new InvalidOperationException("Finish the current editing session before entering another selection.");

            var renderers = CollectSelection(selectedObjects, activeObject);
            if (renderers.Count == 0)
                throw new ArgumentException("Select mesh objects in the Hierarchy, then press Tab. Selecting a parent does not include its children.");

            // Validate the complete selection before cloning or attaching any working mesh.
            foreach (var renderer in renderers)
            {
                Mesh mesh = MeshEditSet.GetMesh(renderer);
                if (mesh == null) throw new ArgumentException($"'{renderer.name}' has no mesh assigned.");
                if (!mesh.isReadable) throw new ArgumentException($"Mesh '{renderer.name}' is not readable. Enable Read/Write on its source mesh before editing.");
                if (mesh.vertexCount == 0) throw new ArgumentException($"Mesh '{renderer.name}' contains no vertices.");
                for (int slot = 0; slot < mesh.subMeshCount; slot++)
                    if (mesh.GetTopology(slot) != MeshTopology.Triangles)
                        throw new ArgumentException($"Mesh '{renderer.name}' contains non-triangle geometry.");
            }

            MeshEditorSession session = null;
            try
            {
                // Tab has always opened a fresh new shape. EnterSet gives every owner that same
                // destination under one name free on all of them, so a shared stroke cannot
                // change another mesh's Basis and the by-name syncs line the meshes up.
                session = MeshEditorSession.EnterSet(renderers, null, EditingMode.NewBlendShape, -1, null);
                if (session == null) throw new InvalidOperationException("The selected meshes could not enter edit mode.");
                ApplyUserDefaults(session);
                return session;
            }
            catch
            {
                if (session != null && MeshEditorSession.Instance == session) MeshEditorSession.Exit();
                throw;
            }
        }

        /// <summary>
        /// What a user's entry (Tab, or the window's entry) starts with, on top of a plain session: Symmetry X on (the
        /// owner, 2026-11-17: most avatar meshes are mirrored left and right). Ctrl+X still turns it off. Sessions made by
        /// code (tests, Join's own session) start with every axis off, as <see cref="MeshEditorSession.EnterSet"/> makes them.
        /// </summary>
        internal static void ApplyUserDefaults(MeshEditorSession session)
        {
            if (session == null) return;
            session.SymmetryXEnabled = true;
        }

        internal static bool IsUnmodifiedTab(Event input)
            => input != null && input.type == EventType.KeyDown && input.keyCode == KeyCode.Tab
                && input.modifiers == EventModifiers.None;
    }
}
