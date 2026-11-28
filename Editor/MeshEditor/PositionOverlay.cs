using BaviGeometry.MeshEditor.Rendering;
using BaviGeometry.MeshEditor.UI;
using UnityEditor;
using UnityEditor.Overlays;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// THE POSITION PANEL (Docs/31, T4; the owner: not a sidebar, shown like the weight info only
    /// while something is selected, and telling the median from the active element). The median
    /// of the selected vertices and the active vertex, edge or face as X, Y and Z: Global, where
    /// it is drawn in the world (as the gizmo stands), or Local, the mesh's own coordinates of the
    /// shape being edited. Typing or dragging a value moves the whole selection so that point
    /// lands there (<see cref="MeshEditorSession.SetSelectionPoint"/>). Shown while the toolbar's
    /// Position Info is on and something is selected.
    ///
    /// In 2.0.62 it was the Info panel, with the Shape Heatmap's settings below; the owner found
    /// those out of place beside the position (2026-10-15), and they moved to the toolbar button's
    /// ▾ (<see cref="DisplacementLegend"/>). The id stays "bmesh-info", so the place the owner gave
    /// the panel is kept. Docked in the right column at first; it stays where it is put
    /// (<see cref="OverlayPlacement"/>).
    /// </summary>
    [Overlay(typeof(SceneView), "bmesh-info", "Position",
        defaultDockZone = DockZone.RightColumn, defaultDockPosition = DockPosition.Top)]   // the bottom right holds the mask field and Help
    public class PositionOverlay : IMGUIOverlay
    {
        readonly OverlayPlacement.Watcher _place = new OverlayPlacement.Watcher();

        const string SpacePref = "BMeshEditor_PositionPanel_Local";
        static readonly GUIContent[] SpaceTips =
        {
            new GUIContent("Global", "Shows the point's current world position, including the pose and any previewed shapes, matching the gizmo."),
            new GUIContent("Local", "Shows the stored local coordinates of the shape being edited, without pose or preview offsets."),
        };

        public override void OnCreated()
        {
            base.OnCreated();
            OverlayPlacement.SetDisplayed(this, false, _place);
            EditorApplication.update += Poll;
        }

        public override void OnWillBeDestroyed()
        {
            EditorApplication.update -= Poll;
            base.OnWillBeDestroyed();
        }

        static bool Wanted()
        {
            if (!MeshEditorSession.IsActive || !OverlaySettings.ShowPositionInfo) return false;
            MeshEditorSession session = MeshEditorSession.Instance;
            return !session.InOwnerContext && session.Selection != null && session.Selection.HasSelection;
        }

        void Poll() => OverlayPlacement.SetDisplayed(this, Wanted(), _place);

        // Compact, to sit at the side (the owner, 2026-10-15: "too large and wide"): four short lines,
        // the point's name with Global | Local on the first, X Y Z under it, at 0.01 mm. Until 2.0.64,
        // 320 px wide with Global | Local on a line of its own and the fields indented.
        const float Width = 230f, SpaceWidth = 88f, AxisLabel = 11f, Gap = 2f;
        static readonly string[] AxisNames = { "X", "Y", "Z" };

        public override void OnGUI()
        {
            if (!Wanted()) return;
            MeshEditorSession session = MeshEditorSession.Instance;
            bool local = EditorPrefs.GetBool(SpacePref, false);
            PositionSpace s = local ? PositionSpace.Local : PositionSpace.Global;
            using (new EditorGUILayout.VerticalScope(GUILayout.Width(Width)))
            {
                SelectionPoint median = session.SelectionPointOf(SelectionPointKind.Median);
                Row(session, SelectionPointKind.Median, median, s, true);
                if (session.Selection.Count > 1)
                {
                    SelectionPoint active = session.SelectionPointOf(SelectionPointKind.Active);
                    if (active.Valid) Row(session, SelectionPointKind.Active, active, s, false);
                }
            }
        }

        static float Round(float metres) => (float)System.Math.Round(metres, 5);

        static void Row(MeshEditorSession session, SelectionPointKind kind, SelectionPoint point, PositionSpace space, bool withSpace)
        {
            if (!point.Valid) return;
            bool usable = space == PositionSpace.Global || point.LocalValid;
            Vector3 value = space == PositionSpace.Global ? point.Global : point.Local;
            string tip = kind == SelectionPointKind.Median
                ? "The average of the selected vertices. Type or drag a value: the whole selection moves so the median lands there (one undo step; proportional editing is not used)."
                : "The active element's center (the vertex, edge or face last clicked). Type or drag a value: the whole selection moves so it lands there.";
            if (!usable) tip = "When editing multiple meshes with separate local spaces, only Global is available." + tip;

            // The name, and Global | Local at the right of the first one.
            Rect head = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight);
            Rect name = withSpace ? new Rect(head.x, head.y, head.width - SpaceWidth - Gap, head.height) : head;
            EditorGUI.LabelField(name, new GUIContent(usable ? point.Label : point.Label + " (Global only)", tip), EditorStyles.miniLabel);
            if (withSpace)
            {
                bool local = space == PositionSpace.Local;
                Rect toggle = new Rect(head.xMax - SpaceWidth, head.y + 1f, SpaceWidth, head.height - 2f);
                int picked = GUI.Toolbar(toggle, local ? 1 : 0, SpaceTips, EditorStyles.miniButton);
                if (picked != (local ? 1 : 0)) { EditorPrefs.SetBool(SpacePref, picked == 1); SceneView.RepaintAll(); }
            }

            // X Y Z on one line. Shown to 0.01 mm; only an axis the user changed is applied, so the
            // rounding of the other two never moves anything.
            Vector3 shown = new Vector3(Round(value.x), Round(value.y), Round(value.z));
            Rect line = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight);
            float each = line.width / 3f;
            Vector3 next = shown;
            using (new EditorGUI.DisabledScope(!usable))
            {
                for (int i = 0; i < 3; i++)
                {
                    float x = line.x + each * i;
                    next[i] = DragNumberField.Draw(new Rect(x, line.y, AxisLabel, line.height),
                        new Rect(x + AxisLabel, line.y, each - AxisLabel - Gap, line.height),
                        new GUIContent(AxisNames[i], tip), shown[i], DragNumberField.DistanceStep, DragNumberField.DistanceSnap);
                }
            }
            if (usable && (next.x != shown.x || next.y != shown.y || next.z != shown.z))
            {
                Vector3 target = value;
                for (int i = 0; i < 3; i++) if (next[i] != shown[i]) target[i] = next[i];
                string status = session.SetSelectionPoint(kind, space, target);
                if (!string.IsNullOrEmpty(status)) session.ReportSelectStatus(status + ".");
                SceneView.RepaintAll();
            }
        }
    }
}
