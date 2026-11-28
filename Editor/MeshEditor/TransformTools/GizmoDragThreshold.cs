using UnityEngine;

namespace BaviGeometry.MeshEditor.TransformTools
{
    /// <summary>
    /// The Move, Rotate and Scale gizmos start a drag only once the mouse has gone <see cref="Pixels"/> from
    /// the press (2.0.111). Unity's handles move on any drag event, even one pixel. Since a double-click on the
    /// gizmo selects a loop (MeshEditorSceneViewHandler.TakeLoopClickBeforeGizmo), the gizmo still gets that
    /// double-click's first press, and a hand that shifted a pixel during it moved the selection. Blender's
    /// drag threshold for the mouse is 3 px too. The arrows, planes, rings and scale handles count from the
    /// press, so the drag that starts takes in the first pixels and the selection stays under the cursor.
    /// </summary>
    internal sealed class GizmoDragThreshold
    {
        /// <summary>How far the mouse goes from the press before a gizmo drag starts, in points.</summary>
        internal const float Pixels = 3f;

        Vector2 _press;
        bool _passed;
        bool _held;

        /// <summary>
        /// A left press this count saw is still held on a control (Unity's hot control): the gizmo is held, and
        /// before <see cref="Passed"/> nothing has moved. Esc then cancels instead of leaving edit mode.
        /// </summary>
        internal bool Holding => _held && GUIUtility.hotControl != 0;

        /// <summary>Call with every event before the handle: a left press starts a new count.</summary>
        internal void See(Event evt) => See(evt.type, evt.button, evt.mousePosition);

        /// <summary>As <see cref="See(Event)"/>, by the event's values (a test's own Event reads as Ignore outside a GUI pass).</summary>
        internal void See(EventType type, int button, Vector2 mouse)
        {
            if (type == EventType.MouseDown && button == 0)
            {
                _press = mouse;
                _passed = false;
                _held = true;
            }
            else if (GUIUtility.hotControl == 0) _held = false;
        }

        /// <summary>The handle changed with the mouse at <paramref name="mouse"/>: true once it has gone <see cref="Pixels"/> from the press, and from then on until the next press.</summary>
        internal bool Passed(Vector2 mouse)
        {
            if (!_passed && (mouse - _press).sqrMagnitude >= Pixels * Pixels) _passed = true;
            return _passed;
        }
    }
}
