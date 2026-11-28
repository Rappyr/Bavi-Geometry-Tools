using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// The Shape Heatmap's settings and counts (<see cref="DisplacementLegend.DrawSettings"/>), from
    /// the toolbar button's ▾: shown when asked for, not all the time (the owner, 2026-10-15). While
    /// it is open, the displacement of the vertex under the mouse is measured and shown in it.
    /// </summary>
    sealed class DisplacementSettingsPopup : PopupWindowContent
    {
        const float Width = 300f;
        int _shownVersion = -1, _shownHover = -2;

        /// <summary>The vertex under the mouse is measured only while this is open.</summary>
        internal static bool IsOpen { get; private set; }

        public override Vector2 GetWindowSize()
        {
            bool weights = MeshEditorSession.IsActive && MeshEditorSession.Instance.DrawsGroupWeights;
            return new Vector2(Width, weights ? 214f : 178f);
        }

        public override void OnOpen()
        {
            IsOpen = true;
            EditorApplication.update += Poll;
        }

        public override void OnClose()
        {
            IsOpen = false;
            EditorApplication.update -= Poll;
        }

        // The counts change with the mesh, not with this window's own events.
        void Poll()
        {
            if (!MeshEditorSession.IsActive) { editorWindow?.Close(); return; }
            int version = MeshEditorSession.Instance.Displacement.Version, hover = MeshEditorSceneViewHandler.DisplacementHoverVertex;
            if (version == _shownVersion && hover == _shownHover) return;
            _shownVersion = version;
            _shownHover = hover;
            editorWindow?.Repaint();
        }

        public override void OnGUI(Rect rect)
        {
            if (!MeshEditorSession.IsActive) return;
            GUILayout.Space(4f);
            using (new GUILayout.HorizontalScope())
            {
                GUILayout.Space(6f);
                using (new GUILayout.VerticalScope(GUILayout.Width(Width - 12f)))
                    DisplacementLegend.DrawSettings(MeshEditorSession.Instance);
            }
        }
    }
}
