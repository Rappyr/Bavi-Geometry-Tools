using BaviGeometry.MeshEditor.TransformTools;
using UnityEditor;
using UnityEditor.Overlays;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// ADJUST LAST OPERATION (Blender's one redo panel; Docs/26, Docs/31, Docs/32): the options of
    /// the newest action while it can still be changed. A select-by-trait command (Sharpness,
    /// Delimit, Extend…; <see cref="MeshEditorSession.RerunLastSelect"/>), or a move, rotate, scale
    /// or slide (<see cref="TransformAdjustSection"/>). Only the newest action can be adjusted, so
    /// one panel holds both (the owner's choice of 2026-10-14; until 2.0.62 they were two panels,
    /// each placed on its own). The title is the action's name (Move, Edge Slide, Select Sharp
    /// Edges…). At first docked at the bottom of the left column, above the status bar, where Blender
    /// shows its redo panel (2.0.66, the owner's choice); compact, 230 px wide, folding to its values
    /// (<see cref="TransformAdjustSection"/>). A Unity overlay, so it can be moved, and it stays where
    /// it is put (<see cref="OverlayPlacement"/>).
    /// </summary>
    [Overlay(typeof(SceneView), "bmesh-adjust-last", "Adjust Last Operation",
        defaultDockZone = DockZone.LeftColumn, defaultDockPosition = DockPosition.Bottom)]
    public class AdjustLastOverlay : IMGUIOverlay
    {
        readonly OverlayPlacement.Watcher _place = new OverlayPlacement.Watcher();

        object _shown;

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

        /// <summary>The newest action's command if it can be adjusted (a select command with options, or a transform), else null.</summary>
        static object Adjustable()
        {
            if (!MeshEditorSession.IsActive) return null;
            MeshEditorSession session = MeshEditorSession.Instance;
            TransformCommand transform = session.LastTransform;
            if (transform != null) return transform;
            SelectCommand select = session.LastSelect;
            return select != null && select.HasOptions ? select : null;
        }

        void Poll()
        {
            object command = Adjustable();
            OverlayPlacement.SetDisplayed(this, command != null, _place);
            if (command == _shown) return;
            _shown = command;
            if (command is TransformCommand t) displayName = t.MeshSpace ? t.Title + " (mesh)" : t.Title;
            else if (command is SelectCommand s) displayName = s.Title;
        }

        public override void OnGUI()
        {
            object command = Adjustable();
            if (command == null) return;
            MeshEditorSession session = MeshEditorSession.Instance;
            if (command is TransformCommand transform)
            {
                TransformAdjustSection.Draw(session, transform);
                return;
            }
            EditorGUIUtility.labelWidth = 104f;
            using (new EditorGUILayout.VerticalScope(GUILayout.Width(TransformAdjustSection.Width)))
            {
                if (((SelectCommand)command).DrawOptions()) session.RerunLastSelect();
            }
        }
    }
}
