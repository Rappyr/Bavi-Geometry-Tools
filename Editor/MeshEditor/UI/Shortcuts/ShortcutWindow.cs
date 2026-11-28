using BaviGeometry.Common;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.UI.Shortcuts
{
    /// <summary>
    /// The Mesh Editor Shortcuts window: every command's key, to search, rebind, reset, export and import,
    /// then the fixed controls, greyed (2.0.90). Opens from Tools ▸ Bavi-Geometry ▸ Mesh Editor Shortcuts
    /// and from the help panel's Customize Shortcuts….
    ///
    /// | Part | What |
    /// |---|---|
    /// | A command's row | Its name (the menu's label; the tooltip has what it does and its id), its key (click, then press the new key; Esc cancels, Backspace clears), ⚠ when another command or a fixed control has the same key, ↺ back to the default |
    /// | Fixed controls | Tab, Esc, F, undo, the modal keys and the mouse, with where each works. Not rebindable: the editor's essentials |
    ///
    /// Alt and a letter are refused: on Windows they open Unity's main menu (2.0.49).
    /// </summary>
    public class ShortcutWindow : EditorWindow
    {
        string _search = "";
        Vector2 _scroll;
        ShortcutDef _capturing;          // non-null while waiting for a new combo
        string _refusal;                 // why the last pressed combo was not bound
        bool _repaintHooked;

        [MenuItem(BaviMenu.MeshEditorShortcuts, priority = BaviMenu.MeshEditorShortcutsPriority)]
        public static void Open()
        {
            var w = GetWindow<ShortcutWindow>(utility: false, title: "Mesh Editor Shortcuts");
            w.minSize = new Vector2(560, 400);
            w.Show();
        }

        void OnEnable()
        {
            if (!_repaintHooked)
            {
                ShortcutRegistry.OnChanged += Repaint;
                _repaintHooked = true;
            }
        }

        void OnDisable()
        {
            if (_repaintHooked)
            {
                ShortcutRegistry.OnChanged -= Repaint;
                _repaintHooked = false;
            }
        }

        void OnGUI()
        {
            HandleCaptureInput();
            DrawToolbar();
            EditorGUILayout.Space(4);
            DrawList();
        }

        // ── Combo capture ───────────────────────────────────────────────

        void HandleCaptureInput()
        {
            if (_capturing == null) return;
            var evt = Event.current;
            if (evt.type != EventType.KeyDown) return;

            // Escape cancels capture without rebinding.
            if (evt.keyCode == KeyCode.Escape && evt.modifiers == 0)
            {
                _capturing = null;
                _refusal = null;
                evt.Use();
                Repaint();
                return;
            }
            // Backspace clears the binding.
            if (evt.keyCode == KeyCode.Backspace && evt.modifiers == 0)
            {
                ShortcutRegistry.SetBinding(_capturing.Id, KeyCombo.None);
                _capturing = null;
                _refusal = null;
                evt.Use();
                Repaint();
                return;
            }
            // Modifier-only keystrokes don't count — wait for the real key.
            if (evt.keyCode == KeyCode.None
                || evt.keyCode == KeyCode.LeftControl  || evt.keyCode == KeyCode.RightControl
                || evt.keyCode == KeyCode.LeftShift    || evt.keyCode == KeyCode.RightShift
                || evt.keyCode == KeyCode.LeftAlt      || evt.keyCode == KeyCode.RightAlt
                || evt.keyCode == KeyCode.LeftCommand  || evt.keyCode == KeyCode.RightCommand
                || evt.keyCode == KeyCode.LeftWindows  || evt.keyCode == KeyCode.RightWindows)
                return;

            var combo = KeyCombo.FromEvent(evt);
            evt.Use();
            _refusal = ShortcutRegistry.WhyNotBindable(combo);
            if (_refusal == null)
            {
                ShortcutRegistry.SetBinding(_capturing.Id, combo);
                _capturing = null;
            }
            Repaint();
        }

        // ── Toolbar ─────────────────────────────────────────────────────

        void DrawToolbar()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                GUILayout.Label("Search:", EditorStyles.miniLabel, GUILayout.Width(50));
                _search = EditorGUILayout.TextField(_search, EditorStyles.toolbarSearchField, GUILayout.MinWidth(180));

                GUILayout.FlexibleSpace();

                if (GUILayout.Button("Reset All", EditorStyles.toolbarButton, GUILayout.Width(70)))
                {
                    if (EditorUtility.DisplayDialog("Reset All Shortcuts",
                        "Restore every binding to its factory default?", "Reset All", "Cancel"))
                    {
                        ShortcutRegistry.ResetAll();
                    }
                }
                if (GUILayout.Button("Export…", EditorStyles.toolbarButton, GUILayout.Width(60)))
                {
                    string path = EditorUtility.SaveFilePanel("Export Shortcut Profile", "",
                        "BaviMeshEditorShortcuts.json", "json");
                    if (!string.IsNullOrEmpty(path)) ShortcutRegistry.ExportProfile(path);
                }
                if (GUILayout.Button("Import…", EditorStyles.toolbarButton, GUILayout.Width(60)))
                {
                    string path = EditorUtility.OpenFilePanel("Import Shortcut Profile", "", "json");
                    if (!string.IsNullOrEmpty(path)) ShortcutRegistry.ImportProfile(path);
                }
            }
        }

        // ── List ────────────────────────────────────────────────────────

        void DrawList()
        {
            _scroll = EditorGUILayout.BeginScrollView(_scroll);

            // Group by category preserving registration order within each group.
            var byCat = new Dictionary<ShortcutCategory, List<ShortcutDef>>();
            foreach (var d in ShortcutRegistry.All)
            {
                if (!MatchesSearch(d)) continue;
                if (!byCat.TryGetValue(d.Category, out var list))
                    byCat[d.Category] = list = new List<ShortcutDef>();
                list.Add(d);
            }

            foreach (ShortcutCategory cat in System.Enum.GetValues(typeof(ShortcutCategory)))
            {
                if (!byCat.TryGetValue(cat, out var list)) continue;

                EditorGUILayout.Space(6);
                GUILayout.Label(cat.ToString(), EditorStyles.boldLabel);
                DrawSeparator();

                foreach (var def in list)
                    DrawRow(def);
            }

            // The fixed controls, greyed: listed so every key is in one place, and so a rebind onto one shows ⚠.
            var fixedRows = new List<ShortcutDef>();
            foreach (var d in ShortcutRegistry.Fixed) if (MatchesSearch(d)) fixedRows.Add(d);
            if (fixedRows.Count > 0)
            {
                EditorGUILayout.Space(6);
                GUILayout.Label(new GUIContent("Fixed controls", "Core editor shortcuts that work everywhere and cannot be rebound."), EditorStyles.boldLabel);
                DrawSeparator();
                using (new EditorGUI.DisabledScope(true))
                    foreach (var def in fixedRows) DrawFixedRow(def);
            }

            EditorGUILayout.EndScrollView();

            if (_capturing != null)
            {
                EditorGUILayout.HelpBox(
                    $"Press a key combo for “{_capturing.DisplayName}”. "
                    + "Esc = cancel, Backspace = clear.",
                    MessageType.Info);
            }
            if (!string.IsNullOrEmpty(_refusal))
                EditorGUILayout.HelpBox(_refusal, MessageType.Warning);
        }

        bool MatchesSearch(ShortcutDef d)
        {
            if (string.IsNullOrEmpty(_search)) return true;
            string s = _search.ToLowerInvariant();
            return (d.DisplayName != null && d.DisplayName.ToLowerInvariant().Contains(s))
                || (d.Id != null && d.Id.ToLowerInvariant().Contains(s))
                || (d.Keys.ToLowerInvariant().Contains(s))
                || (d.Context != null && d.Context.ToLowerInvariant().Contains(s));
        }

        void DrawRow(ShortcutDef def)
        {
            var conflicts = ShortcutRegistry.FindConflicts(def);
            bool hasConflict = conflicts.Count > 0;

            using (new EditorGUILayout.HorizontalScope())
            {
                // Name + optional tooltip
                var nameContent = new GUIContent(def.DisplayName,
                    string.IsNullOrEmpty(def.Description) ? "id: " + def.Id : def.Description + "\n\nid: " + def.Id);
                GUILayout.Label(nameContent, GUILayout.Width(240));

                // Combo button — click to capture
                bool isCapturing = _capturing == def;
                string label = isCapturing ? "Press combo…" : def.CurrentCombo.ToDisplay();
                var btnStyle = new GUIStyle(EditorStyles.miniButton) { alignment = TextAnchor.MiddleCenter };
                if (isCapturing) btnStyle.normal.textColor = new Color(1f, 0.75f, 0.3f);
                if (GUILayout.Button(label, btnStyle, GUILayout.Width(140)) && def.Rebindable)
                {
                    _capturing = def;
                    _refusal = null;
                    Repaint();
                }

                // Conflict badge
                if (hasConflict)
                {
                    var prev = GUI.color;
                    GUI.color = new Color(1f, 0.45f, 0.35f);
                    var tip = new System.Text.StringBuilder("Same key as:\n");
                    for (int i = 0; i < conflicts.Count; i++)
                        tip.Append("  • ").Append(conflicts[i].DisplayName).Append(conflicts[i].Fixed ? " (fixed)" : "").Append('\n');
                    GUILayout.Label(new GUIContent("⚠", tip.ToString()),
                        EditorStyles.boldLabel, GUILayout.Width(18));
                    GUI.color = prev;
                }
                else
                {
                    GUILayout.Space(18);
                }

                // Reset
                using (new EditorGUI.DisabledScope(def.CurrentCombo == def.DefaultCombo))
                {
                    if (GUILayout.Button(new GUIContent("↺", "Reset to default: " + def.DefaultCombo.ToDisplay()),
                        EditorStyles.miniButton, GUILayout.Width(26)))
                    {
                        ShortcutRegistry.ResetBinding(def.Id);
                    }
                }
            }
        }

        static void DrawFixedRow(ShortcutDef def)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                string tip = (string.IsNullOrEmpty(def.Context) ? "" : def.Context + ".")
                             + (string.IsNullOrEmpty(def.Description) ? "" : "\n" + def.Description);
                GUILayout.Label(new GUIContent(def.DisplayName, tip), GUILayout.Width(200));
                GUILayout.Label(new GUIContent(def.Keys, tip), EditorStyles.wordWrappedMiniLabel, GUILayout.Width(150));
                // Where it works, wrapped to the window rather than scrolling it sideways.
                GUILayout.Label(new GUIContent(def.Context ?? "", tip), EditorStyles.wordWrappedMiniLabel, GUILayout.MinWidth(120));
            }
        }

        static void DrawSeparator()
        {
            var r = GUILayoutUtility.GetRect(1, 1, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(r, new Color(1f, 1f, 1f, 0.08f));
        }
    }
}
