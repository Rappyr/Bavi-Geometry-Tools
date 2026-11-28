using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// Searches the source skeleton's bones and hands back the one clicked: the "From Source…" of
    /// Weight-aware matching's penalized bones (window and component alike). Until 2.0.90 it lived
    /// inside ShapeTransferWindow.cs.
    /// </summary>
    public class BonePickerPopup : EditorWindow
    {
        private string _search = "";
        private string[] _boneNames;
        private System.Action<string> _onSelect;
        private Vector2 _scroll;

        public static void Show(Transform[] bones, HashSet<string> existing, System.Action<string> onSelect)
        {
            var names = new List<string>();
            for (int i = 0; i < bones.Length; i++)
            {
                if (bones[i] == null) continue;
                string n = bones[i].name;
                if ((existing == null || !existing.Contains(n)) && !names.Contains(n))
                    names.Add(n);
            }
            names.Sort(System.StringComparer.OrdinalIgnoreCase);

            var win = CreateInstance<BonePickerPopup>();
            win._boneNames = names.ToArray();
            win._onSelect = onSelect;
            win.titleContent = new GUIContent("Select Bone");
            win.wantsMouseMove = true;
            win.ShowAuxWindow();
            win.minSize = new Vector2(280, 360);
            win.maxSize = new Vector2(400, 600);
        }

        private void OnGUI()
        {
            EditorGUILayout.Space(4);
            GUI.SetNextControlName("BoneSearch");
            _search = EditorGUILayout.TextField(_search, EditorStyles.toolbarSearchField);
            EditorGUI.FocusTextInControl("BoneSearch");

            string filter = (_search ?? "").Trim();
            EditorGUILayout.Space(2);
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            int count = 0;
            for (int i = 0; _boneNames != null && i < _boneNames.Length; i++)
            {
                string name = _boneNames[i];
                if (!string.IsNullOrEmpty(filter)
                    && name.IndexOf(filter, System.StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                Rect r = GUILayoutUtility.GetRect(0f, BaviGui.RowHeight, GUILayout.ExpandWidth(true));
                BaviGui.DrawRowBackground(r, r.Contains(Event.current.mousePosition));
                if (GUI.Button(new Rect(r.x + 4f, r.y, r.width - 8f, r.height), name, BaviGui.RowNameStyle))
                {
                    _onSelect?.Invoke(name);
                    Close();
                    GUIUtility.ExitGUI();
                    return;
                }
                count++;
            }
            if (count == 0)
                EditorGUILayout.LabelField("No matching bones", EditorStyles.centeredGreyMiniLabel);
            EditorGUILayout.EndScrollView();
            if (Event.current.type == EventType.MouseMove) Repaint();
        }
    }
}
