using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.UI
{
    /// <summary>
    /// Shape and group lists inside mesh sections. They sit inside the section scroll view, and
    /// a nested GUILayout scroll view with only a MaxHeight is given its minimum height there,
    /// which is why the lists collapsed to a sliver when the window was short. These lists get
    /// an explicit height: their measured content, bounded by a limit the user can drag.
    /// </summary>
    public partial class MeshEditorWindow
    {
        const float MinListHeight = 72f;     // about three rows
        const float MaxListHeight = 1200f;
        const float DefaultShapeListLimit = 250f;
        const float DefaultGroupListLimit = 300f;
        internal const string ShapeListLimitPref = "BMeshEditor_ShapeListLimit";
        internal const string GroupListLimitPref = "BMeshEditor_GroupListLimit";

        /// <summary>The height a list is drawn at, from its last measured content and its limit.</summary>
        internal static float SizedListHeight(float measuredContent, float limit)
        {
            limit = Mathf.Clamp(limit, MinListHeight, MaxListHeight);
            // Before the first repaint nothing is measured yet; open at the limit rather than collapsed.
            float wanted = measuredContent > 0f ? measuredContent + 6f : limit;
            return Mathf.Clamp(wanted, MinListHeight, limit);
        }

        static float ResolveLimit(float limit, string pref, float fallback) =>
            limit > 0f ? limit : EditorPrefs.GetFloat(pref, fallback);

        static GUIStyle _listBoxStyle;
        static GUIStyle ListBoxStyle => _listBoxStyle ??= new GUIStyle { padding = new RectOffset(1, 1, 1, 1) };

        // The grip ids taken by BeginSizedList, used by the DrawListResizeGrip that follows (2.0.91: see FixedList.GripHint).
        static readonly System.Collections.Generic.Stack<int> _gripIds = new System.Collections.Generic.Stack<int>();

        /// <summary>A recessed, framed list box with its own scroll view.</summary>
        static Vector2 BeginSizedList(Vector2 scroll, float measuredContent, float limit)
        {
            // The grip's id before the scroll view: its scrollbar comes and goes while the grip is dragged.
            _gripIds.Push(BaviGeometry.Common.FixedList.ReserveGripId());
            Rect box = EditorGUILayout.BeginVertical(ListBoxStyle);
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(box, ListFill);
                DrawFrame(box);
            }
            scroll = EditorGUILayout.BeginScrollView(scroll, GUILayout.Height(SizedListHeight(measuredContent, limit)));
            EditorGUILayout.BeginVertical();
            return scroll;
        }

        /// <returns>The content height, measured on repaint; otherwise the previous value.</returns>
        static float EndSizedList(float previousContent)
        {
            EditorGUILayout.EndVertical();
            float measured = Event.current.type == EventType.Repaint
                ? GUILayoutUtility.GetLastRect().height
                : previousContent;
            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();
            return measured;
        }

        /// <summary>
        /// A thin grip under a list. Dragging it sets how tall that list may grow; the value is
        /// also remembered as the size new mesh sections open with.
        /// </summary>
        float DrawListResizeGrip(float limit, string pref)
        {
            Rect bar = GUILayoutUtility.GetRect(0f, 10f, GUILayout.ExpandWidth(true));
            // Taken before the list by BeginSizedList (2.0.91): a later id moved when the list's scrollbar came or
            // went during the drag, and the drag stopped part way (FixedList.GripHint).
            int id = _gripIds.Count > 0 ? _gripIds.Pop() : BaviGeometry.Common.FixedList.ReserveGripId();
            // Only the middle of the bar is a grip, so it does not look like a divider.
            Rect handle = new Rect(bar.center.x - 30f, bar.y, 60f, bar.height);
            EditorGUIUtility.AddCursorRect(handle, MouseCursor.ResizeVertical);
            Event e = Event.current;
            switch (e.GetTypeForControl(id))
            {
                case EventType.MouseDown:
                    if (e.button == 0 && handle.Contains(e.mousePosition))
                    {
                        GUIUtility.hotControl = id;
                        e.Use();
                    }
                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == id)
                    {
                        limit = Mathf.Clamp(limit + e.delta.y, MinListHeight, MaxListHeight);
                        e.Use();
                        Repaint();
                    }
                    break;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl == id)
                    {
                        GUIUtility.hotControl = 0;
                        EditorPrefs.SetFloat(pref, limit);
                        e.Use();
                    }
                    break;
                case EventType.Repaint:
                    Color grip = GUIUtility.hotControl == id ? new Color(0.55f, 0.75f, 1f, 0.9f)
                        : EditorGUIUtility.isProSkin ? new Color(1f, 1f, 1f, 0.18f) : new Color(0f, 0f, 0f, 0.22f);
                    float y = Mathf.Round(bar.center.y);
                    EditorGUI.DrawRect(new Rect(Mathf.Round(bar.center.x - 12f), y - 2f, 24f, 1f), grip);
                    EditorGUI.DrawRect(new Rect(Mathf.Round(bar.center.x - 12f), y + 1f, 24f, 1f), grip);
                    break;
            }
            return limit;
        }
    }
}
