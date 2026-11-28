using System;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>The small field a group's ⋮ ▸ Rename… opens under its header. Enter keeps the name, Esc closes.</summary>
    internal sealed class GroupRenamePopup : PopupWindowContent
    {
        readonly Action<string> _apply;
        string _name;
        bool _focused;

        public GroupRenamePopup(string name, Action<string> apply)
        {
            _name = name ?? string.Empty;
            _apply = apply;
        }

        public override Vector2 GetWindowSize() => new Vector2(260f, 52f);

        public override void OnGUI(Rect rect)
        {
            Event e = Event.current;
            if (e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter))
            {
                Apply();
                e.Use();
                return;
            }
            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)
            {
                editorWindow.Close();
                e.Use();
                return;
            }

            GUI.Label(new Rect(rect.x + 6f, rect.y + 4f, rect.width - 12f, 16f), "Group name", EditorStyles.miniBoldLabel);
            GUI.SetNextControlName("GroupName");
            _name = EditorGUI.TextField(new Rect(rect.x + 6f, rect.y + 24f, rect.width - 64f, 18f), _name);
            if (GUI.Button(new Rect(rect.xMax - 54f, rect.y + 24f, 48f, 18f), "OK")) Apply();
            if (!_focused)
            {
                _focused = true;
                EditorGUI.FocusTextInControl("GroupName");
            }
        }

        void Apply()
        {
            if (!string.IsNullOrWhiteSpace(_name)) _apply?.Invoke(_name.Trim());
            editorWindow.Close();
        }
    }
}
