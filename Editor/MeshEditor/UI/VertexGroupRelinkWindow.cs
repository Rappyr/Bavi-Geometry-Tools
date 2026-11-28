using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.UI
{
    /// <summary>
    /// Relink an orphaned vertex-group sidecar (.vgroups) to a mesh in edit mode: for when a
    /// sidecar is no longer found at its usual path, for example after a mesh was renamed or
    /// moved. Rarely needed, so it lives under Tools ▸ Bavi-Geometry ▸ Diagnostics rather than in every
    /// mesh section; the Mesh Editor window's ⋮ Options opens it too, through <see cref="Open"/> (until
    /// 2.0.90 through the menu path, which broke silently when the path changed).
    /// </summary>
    internal sealed class VertexGroupRelinkWindow : EditorWindow
    {
        VertexGroupAsset _source;
        int _ownerId;

        [MenuItem(BaviMenu.RelinkVertexGroups, priority = BaviMenu.RelinkVertexGroupsPriority)]
        internal static void Open()
        {
            var window = GetWindow<VertexGroupRelinkWindow>(true, "Relink Vertex Groups", true);
            window.minSize = new Vector2(360, 190);
            window.ShowUtility();
        }

        void OnGUI()
        {
            EditorGUILayout.LabelField(
                "Use this when a vertex-group sidecar (.vgroups) is no longer found at its usual path, " +
                "for example after the mesh was renamed or moved. Its groups replace the chosen mesh's groups.",
                EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space(4);

            var session = MeshEditorSession.Instance;
            if (session == null)
            {
                EditorGUILayout.HelpBox("Enter edit mode on the mesh first.", MessageType.Info);
                return;
            }

            var names = new List<GUIContent>();
            foreach (var owner in session.EditSet.Owners)
                names.Add(new GUIContent(owner.Renderer != null ? owner.Renderer.name : "Missing renderer"));
            _ownerId = Mathf.Clamp(_ownerId, 0, names.Count - 1);
            using (new EditorGUI.DisabledScope(names.Count < 2))
                _ownerId = EditorGUILayout.Popup(new GUIContent("Mesh", "The mesh in edit mode that receives the groups."),
                    _ownerId, names.ToArray());

            _source = (VertexGroupAsset)EditorGUILayout.ObjectField(
                new GUIContent("Orphaned sidecar", "Drag in the .vgroups asset whose groups you want to restore."),
                _source, typeof(VertexGroupAsset), allowSceneObjects: false);

            MeshEditOwner target = session.EditSet.Owners[_ownerId];
            int weldedCount = target.LocalData.Weld.WeldedCount;
            if (_source != null)
            {
                bool sizeMismatch = false;
                foreach (var group in _source.Groups)
                    if (group.Weights != null && group.Weights.Length != weldedCount) { sizeMismatch = true; break; }
                EditorGUILayout.LabelField($"Groups: {_source.Groups.Count}  |  Welded vertices: {weldedCount}", EditorStyles.miniLabel);
                if (sizeMismatch)
                    EditorGUILayout.HelpBox(
                        "The sidecar's weight arrays do not match this mesh's welded vertex count. " +
                        "Relinking may produce incorrect results.", MessageType.Warning);
            }

            EditorGUILayout.Space(4);
            using (new EditorGUI.DisabledScope(_source == null))
            {
                if (GUILayout.Button("Relink to Mesh"))
                    Relink(session, target.Id);
            }
        }

        void Relink(MeshEditorSession session, int ownerId)
        {
            bool relinked = false;
            session.RunForOwner(ownerId, () =>
            {
                int weldedCount = session.EditData.Weld.WeldedCount;
                if (!VertexGroupSidecar.Relink(_source, session.ActiveMesh, weldedCount, out var groups)) return;
                session.ReplaceVertexGroups(groups);
                session.VertexGroups.IsDirty = true;
                relinked = true;
            });
            if (!relinked) return;
            session.MarkOverlayDirty();
            SceneView.RepaintAll();
            _source = null;
            Debug.Log($"[Mesh Editor] Relinked vertex groups to '{session.EditSet.Owners[ownerId].Renderer.name}'.");
        }
    }
}
