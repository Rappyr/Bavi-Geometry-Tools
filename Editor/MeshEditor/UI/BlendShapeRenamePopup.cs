using BaviGeometry.Common;
using BaviGeometry.Shapes;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using BaviGeometry.MeshEditor;
using BaviGeometry.MeshEditor.Core;

namespace BaviGeometry.MeshEditor.UI
{
    /// <summary>
    /// Small utility popup for renaming a blendshape.
    /// </summary>
    public class BlendShapeRenamePopup : EditorWindow
    {
        string _newName;
        string _oldName;
        ShapeId _shapeId;
        MeshEditorWindow _selector;
        bool _focusSet; MeshEditorSession _session; int _ownerId;

        public static void Show(string currentName, int shapeIndex, MeshEditorWindow selector)
        {
            var popup = CreateInstance<BlendShapeRenamePopup>();
            popup._oldName = currentName;
            popup._newName = currentName;
            popup._selector = selector; popup._session = MeshEditorSession.Instance; popup._ownerId = popup._session?.FocusedOwnerId ?? 0;
            popup._shapeId = popup._session?.CursorForTarget(shapeIndex).Id ?? ShapeId.None;
            popup.titleContent = new GUIContent("Rename Blendshape");
            popup.minSize = new Vector2(300, 70);
            popup.maxSize = new Vector2(400, 70);
            popup.ShowUtility();
        }

        void OnGUI()
        {
            EditorGUILayout.Space(4);
            GUI.SetNextControlName("RenameField");
            _newName = EditorGUILayout.TextField("New name", _newName);

            if (!_focusSet)
            {
                EditorGUI.FocusTextInControl("RenameField");
                _focusSet = true;
            }

            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();

            bool confirmed = GUILayout.Button("OK", GUILayout.Width(80));
            bool cancelled = GUILayout.Button("Cancel", GUILayout.Width(80));

            // Enter key confirms
            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Return)
            {
                confirmed = true;
                Event.current.Use();
            }
            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape)
            {
                cancelled = true;
                Event.current.Use();
            }

            EditorGUILayout.EndHorizontal();

            if (confirmed && _selector != null)
            {
                if (_session != null && MeshEditorSession.Instance == _session) _selector.RunOwnerAction(_session, _ownerId, () => _selector.RenameBlendShapeById(_shapeId, _oldName, _newName));
                Close();
            }
            else if (cancelled)
            {
                Close();
            }
        }
    }
}
