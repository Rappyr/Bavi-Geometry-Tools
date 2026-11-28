using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.UI
{
    /// <summary>
    /// The mesh checklist behind **Edits reach** in the options bar. Each box is that mesh's box
    /// in its section header, so the two can never disagree about which meshes edits reach.
    /// </summary>
    internal sealed class MeshReachPopup : PopupWindowContent
    {
        const float Width = 280f, Row = 20f, Pad = 8f;
        readonly MeshEditorSession _session;
        Vector2 _scroll;

        public MeshReachPopup(MeshEditorSession session) { _session = session; }

        bool Live => _session != null && MeshEditorSession.Instance == _session;

        /// <summary>The button text: "All 3 meshes", "Body only", "2 of 3 meshes" or "No meshes".</summary>
        internal static string Label(MeshEditorSession session)
        {
            int count = session.EditSet.Owners.Count, on = 0;
            MeshEditOwner only = null;
            foreach (var owner in session.EditSet.Owners)
                if (owner.Editable) { on++; only = owner; }
            if (on == 0) return "No meshes";
            if (on == count) return count == 1 ? only.Renderer.name : $"All {count} meshes";
            if (on == 1) return only.Renderer.name + " only";
            return $"{on} of {count} meshes";
        }

        /// <summary>The same count with no words, for a bar with no room left: "2/3".</summary>
        internal static string ShortLabel(MeshEditorSession session)
        {
            int count = session.EditSet.Owners.Count, on = 0;
            foreach (var owner in session.EditSet.Owners)
                if (owner.Editable) on++;
            return on + "/" + count;
        }

        public override Vector2 GetWindowSize()
        {
            int rows = Live ? Mathf.Min(_session.EditSet.Owners.Count, 12) : 1;
            return new Vector2(Width, Pad * 2f + Row * (rows + 1) + 6f);
        }

        public override void OnGUI(Rect rect)
        {
            if (!Live)
            {
                GUI.Label(new Rect(Pad, Pad, rect.width - Pad * 2f, Row), "Edit mode has ended.", EditorStyles.miniLabel);
                return;
            }
            bool changed = false;
            var header = new Rect(Pad, Pad, rect.width - Pad * 2f, Row);
            float buttons = 44f;
            GUI.Label(new Rect(header.x, header.y, header.width - buttons * 2f, Row), "Edits reach these meshes", EditorStyles.boldLabel);
            if (GUI.Button(new Rect(header.xMax - buttons * 2f, header.y + 1f, buttons, Row - 2f), "All", EditorStyles.miniButtonLeft))
            {
                foreach (var owner in _session.EditSet.Owners) owner.Editable = true;
                changed = true;
            }
            if (GUI.Button(new Rect(header.xMax - buttons, header.y + 1f, buttons, Row - 2f), "None", EditorStyles.miniButtonRight))
            {
                foreach (var owner in _session.EditSet.Owners) owner.Editable = false;
                changed = true;
            }

            var listRect = new Rect(Pad, header.yMax + 6f, rect.width - Pad * 2f, rect.height - header.yMax - 6f - Pad);
            var owners = _session.EditSet.Owners;
            var view = new Rect(0f, 0f, listRect.width - (owners.Count * Row > listRect.height ? 14f : 0f), owners.Count * Row);
            _scroll = GUI.BeginScrollView(listRect, _scroll, view);
            for (int i = 0; i < owners.Count; i++)
            {
                var owner = owners[i];
                var r = new Rect(0f, i * Row, view.width, Row);
                string name = owner.Renderer != null ? owner.Renderer.name : "Missing renderer";
                bool on = EditorGUI.ToggleLeft(new Rect(r.x, r.y + 1f, r.width, Row - 2f), name, owner.Editable);
                if (on != owner.Editable) { owner.Editable = on; changed = true; }
            }
            GUI.EndScrollView();

            if (changed)
            {
                _session.MarkOverlayDirty();
                SceneView.RepaintAll();
                editorWindow.Repaint();
            }
        }
    }
}
