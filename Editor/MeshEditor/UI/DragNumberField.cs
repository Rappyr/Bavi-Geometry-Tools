using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.UI
{
    /// <summary>
    /// A number field whose label drags the value as Blender's do (Docs/31, T3 after the owner's
    /// check): a fixed step per pixel suited to what it holds, Shift for a tenth of it (precision),
    /// Ctrl to snap to a round step. Unity's own label drag scales its step with the value and
    /// makes Shift faster, which threw a vertex centimetres per pixel (the owner, 2026-10-14).
    /// Typing into the field works as usual.
    /// </summary>
    internal static class DragNumberField
    {
        static float _startValue, _moved;

        /// <summary>Distances in metres: half a millimetre per pixel; Ctrl snaps to a millimetre.</summary>
        internal const float DistanceStep = 0.0005f, DistanceSnap = 0.001f;
        /// <summary>Angles in degrees: half a degree per pixel; Ctrl snaps to five degrees.</summary>
        internal const float AngleStep = 0.5f, AngleSnap = 5f;
        /// <summary>Scale factors: 0.005 per pixel; Ctrl snaps to 0.1.</summary>
        internal const float FactorStep = 0.005f, FactorSnap = 0.1f;
        /// <summary>Shift: a tenth of the step.</summary>
        internal const float PrecisionShare = 0.1f;

        /// <summary>A labelled row: the label drags, the field types.</summary>
        internal static float Layout(GUIContent label, float value, float step, float snap)
        {
            Rect r = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight);
            float labelWidth = EditorGUIUtility.labelWidth;
            return Draw(new Rect(r.x, r.y, labelWidth, r.height), new Rect(r.x + labelWidth, r.y, r.width - labelWidth, r.height), label, value, step, snap);
        }

        /// <summary>Three fields on one row, each with its draggable X, Y or Z.</summary>
        internal static Vector3 Vector3Layout(GUIContent label, Vector3 value, float step, float snap)
        {
            EditorGUILayout.LabelField(label);
            Rect r = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight);
            r.xMin += 12f;
            float each = r.width / 3f;
            const float axisLabel = 14f;
            string[] names = { "X", "Y", "Z" };
            for (int i = 0; i < 3; i++)
            {
                float x = r.x + each * i;
                value[i] = Draw(new Rect(x, r.y, axisLabel, r.height), new Rect(x + axisLabel, r.y, each - axisLabel - 3f, r.height),
                    new GUIContent(names[i]), value[i], step, snap);
            }
            return value;
        }

        /// <summary>
        /// The label at <paramref name="labelRect"/> drags the value (<paramref name="step"/> per
        /// pixel, a tenth with Shift, snapped to <paramref name="snap"/> with Ctrl); the field at
        /// <paramref name="fieldRect"/> types it. GUI.changed is set when it changed.
        /// </summary>
        internal static float Draw(Rect labelRect, Rect fieldRect, GUIContent label, float value, float step, float snap)
        {
            int id = GUIUtility.GetControlID(FocusType.Passive, labelRect);
            EditorGUI.LabelField(labelRect, label);
            EditorGUIUtility.AddCursorRect(labelRect, MouseCursor.SlideArrow);
            Event e = Event.current;
            switch (e.GetTypeForControl(id))
            {
                case EventType.MouseDown:
                    if (e.button == 0 && labelRect.Contains(e.mousePosition))
                    {
                        GUIUtility.hotControl = id;
                        GUIUtility.keyboardControl = 0;
                        _startValue = value;
                        _moved = 0f;
                        e.Use();
                    }
                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == id)
                    {
                        // Each pixel at the step held now: pressing Shift mid-drag refines from there on.
                        _moved += e.delta.x * step * (e.shift ? PrecisionShare : 1f);
                        float next = _startValue + _moved;
                        if ((e.control || e.command) && snap > 0f) next = Mathf.Round(next / snap) * snap;
                        if (next != value) { value = next; GUI.changed = true; }
                        e.Use();
                    }
                    break;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl == id) { GUIUtility.hotControl = 0; e.Use(); }
                    break;
            }
            return EditorGUI.FloatField(fieldRect, value);
        }
    }
}
