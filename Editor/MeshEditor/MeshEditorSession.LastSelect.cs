using UnityEditor;

namespace BaviGeometry.MeshEditor
{
    public partial class MeshEditorSession
    {
        // ── THE LAST SELECT COMMAND, for the Adjust panel (Blender's Adjust Last Operation; Docs/26) ──
        //
        // A select-by-trait command records one undo step. While that step is still the newest, the
        // panel can change the command's options and run it again: the step is taken back without a
        // redo (VertexSelection.RevertLatestPush, as a double-click's loop does) and the command runs
        // anew, so one step stays. Any other selection change makes the step not the newest, and the
        // panel goes away.

        SelectCommand _lastSelect;
        long _lastSelectSerial = long.MinValue;

        /// <summary>The command the Adjust panel shows, or null when its step is no longer the newest.</summary>
        internal SelectCommand LastSelect =>
            _lastSelect != null && _lastSelectSerial == Selection.LatestUndoSerial
            && _lastSelectSerial == MeshEditorHistoryCoordinator.LatestSerial ? _lastSelect : null;   // nothing newer, a transform included (2.0.51)

        /// <summary>Run <paramref name="command"/> (a menu item, a key); the status line says what it did or why not.</summary>
        internal string RunSelectCommand(SelectCommand command)
        {
            long before = Selection.LatestUndoSerial;
            string status = command.Run(this);
            if (Selection.LatestUndoSerial != before)
            {
                _lastSelect = command;
                _lastSelectSerial = Selection.LatestUndoSerial;
            }
            if (!string.IsNullOrEmpty(status)) ReportSelectStatus(status + ".");
            SceneView.RepaintAll();
            return status;
        }

        /// <summary>The Adjust panel changed an option: run the last command again in place of its own step.</summary>
        internal string RerunLastSelect()
        {
            SelectCommand command = LastSelect;
            if (command == null) return null;
            Selection.RevertLatestPush(_lastSelectSerial);
            _lastSelect = null;
            return RunSelectCommand(command);
        }
    }
}
