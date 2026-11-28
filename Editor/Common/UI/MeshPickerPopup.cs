using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE PICK… OF A MESH DROP BOX UNDER AN AVATAR (2.0.112). Unity's object picker listed every skinned mesh in the
    /// scene, in one flat list; this lists the avatar's only, under headings by where they sit (<see cref="MeshPickerGroup"/>,
    /// the owner's pick of two layouts):
    ///
    ///     Pick meshes under Milltina
    ///     [search                                   ]
    ///     ▾ ☐ Milltina                        2 meshes
    ///          ☐ Body                  12,345 vertices
    ///     ▾ ☐ Hoodie_Outfit  prefab           3 meshes
    ///          ☑ Hoodie       added     8,000 vertices     ← already in the list: ticked and greyed
    ///          ☐ Strings  Armature/Hips   400 vertices
    ///     ───────────────────────────────────────────
    ///     1 ticked                    [Cancel] [Add 1]
    ///
    /// A heading's tick ticks its meshes; a name ticks its row; Enter confirms, Esc closes. The button says what the
    /// list does with them ("Add", "Exclude").
    /// </summary>
    internal sealed class MeshPickerPopup : PopupWindowContent
    {
        const float Indent = 30f, FooterHeight = 30f, TitleHeight = 22f, SearchHeight = 22f;

        readonly string _title;
        readonly string _verb;
        readonly List<MeshPickerGroup> _groups;
        readonly IDictionary<SkinnedMeshRenderer, string> _already;
        readonly Action<List<SkinnedMeshRenderer>> _done;
        readonly float _width;
        readonly HashSet<SkinnedMeshRenderer> _ticked = new HashSet<SkinnedMeshRenderer>();
        readonly HashSet<MeshPickerGroup> _closed = new HashSet<MeshPickerGroup>();
        SearchField _searchField;   // made on the first draw: a capture host calls OnGUI without OnOpen
        string _search = string.Empty;
        Vector2 _scroll;

        static GUIStyle _titleStyle;
        static GUIStyle TitleStyle => _titleStyle ??= new GUIStyle(EditorStyles.boldLabel) { fontSize = 12, normal = { textColor = BaviGui.TitleText } };

        /// <param name="already">Meshes the list holds already, each with its note ("added", "excluded"): shown ticked and greyed.</param>
        public MeshPickerPopup(Transform avatar, SkinnedMeshRenderer source, string verb, IDictionary<SkinnedMeshRenderer, string> already,
            Action<List<SkinnedMeshRenderer>> done, float width)
        {
            _title = avatar != null ? "Pick meshes under " + avatar.name : "Pick meshes";
            _verb = string.IsNullOrEmpty(verb) ? "Add" : verb;
            _groups = MeshPickerGroup.Build(avatar, source);
            _already = already ?? new Dictionary<SkinnedMeshRenderer, string>();
            _done = done;
            _width = Mathf.Max(320f, width);
        }

        int RowCount
        {
            get
            {
                int n = 0;
                foreach (MeshPickerGroup g in _groups) n += 1 + g.Meshes.Count;
                return Mathf.Max(1, n);
            }
        }

        public override Vector2 GetWindowSize() =>
            new Vector2(_width, Mathf.Clamp(TitleHeight + SearchHeight + 6f + RowCount * BaviGui.RowHeight + FooterHeight + 4f, 160f, 460f));

        public override void OnOpen()
        {
            if (editorWindow != null) editorWindow.wantsMouseMove = true;
        }

        bool Pickable(MeshPickerGroup.Entry e) => e.Renderer != null && !e.EditorOnly && !_already.ContainsKey(e.Renderer);

        bool Matches(MeshPickerGroup g, MeshPickerGroup.Entry e)
        {
            if (string.IsNullOrEmpty(_search)) return true;
            return Contains(e.Name) || Contains(e.Path) || Contains(g.Name);
        }

        bool Contains(string text) => !string.IsNullOrEmpty(text) && text.IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0;

        public override void OnGUI(Rect rect)
        {
            Event e = Event.current;
            if (e.type == EventType.KeyDown)
            {
                if ((e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) && _ticked.Count > 0) { Confirm(); e.Use(); return; }
                if (e.keyCode == KeyCode.Escape) { editorWindow?.Close(); e.Use(); return; }
            }
            if (e.type == EventType.Repaint) EditorGUI.DrawRect(rect, BaviGui.CardBodyFill);

            var title = new Rect(rect.x + 8f, rect.y + 2f, rect.width - 16f, TitleHeight);
            GUI.Label(title, BaviGui.Ellipsize(_title, TitleStyle, title.width), TitleStyle);
            _searchField ??= new SearchField();
            var search = new Rect(rect.x + 6f, title.yMax, rect.width - 12f, SearchHeight - 4f);
            _search = _searchField.OnGUI(search, _search) ?? string.Empty;

            var footer = new Rect(rect.x, rect.yMax - FooterHeight, rect.width, FooterHeight);
            var list = new Rect(rect.x + 4f, search.yMax + 6f, rect.width - 8f, footer.y - search.yMax - 8f);
            DrawList(list);
            DrawFooter(footer);
            if (e.type == EventType.MouseMove) editorWindow?.Repaint();
        }

        void DrawList(Rect area)
        {
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(area, BaviGui.ListFill);
            // The rows shown: a heading with every matching mesh, or none when no mesh of it matches.
            var shown = new List<(MeshPickerGroup group, MeshPickerGroup.Entry entry)>();
            foreach (MeshPickerGroup g in _groups)
            {
                var matching = g.Meshes.FindAll(m => Matches(g, m));
                if (matching.Count == 0) continue;
                shown.Add((g, null));
                if (_closed.Contains(g) && string.IsNullOrEmpty(_search)) continue;
                foreach (MeshPickerGroup.Entry m in matching) shown.Add((g, m));
            }
            if (shown.Count == 0)
            {
                string empty = _groups.Count == 0 ? "No skinned mesh under the avatar." : "No mesh matches the search.";
                GUI.Label(new Rect(area.x + 6f, area.y + 2f, area.width - 12f, BaviGui.RowHeight), empty, BaviGui.DimLabelStyle);
                return;
            }
            var content = new Rect(0f, 0f, area.width - (shown.Count * BaviGui.RowHeight > area.height ? 14f : 0f), shown.Count * BaviGui.RowHeight);
            _scroll = GUI.BeginScrollView(area, _scroll, content);
            for (int i = 0; i < shown.Count; i++)
            {
                var r = new Rect(0f, i * BaviGui.RowHeight, content.width, BaviGui.RowHeight);
                if (r.yMax < _scroll.y || r.y > _scroll.y + area.height) continue;
                if (shown[i].entry == null) DrawHeading(r, shown[i].group);
                else DrawMesh(r, shown[i].entry);
            }
            GUI.EndScrollView();
        }

        void DrawHeading(Rect r, MeshPickerGroup g)
        {
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(r, BaviGui.CaptionFill);
            BaviGui.DrawRowBackground(r, false);
            var row = new RowCutter(new Rect(r.x + 4f, r.y, r.width - 8f, r.height));
            bool open = !_closed.Contains(g) || !string.IsNullOrEmpty(_search);
            Rect arrow = row.Left(12f);
            if (Event.current.type == EventType.Repaint)
                EditorStyles.foldout.Draw(BaviGui.Middle(arrow, 13f), GUIContent.none, false, false, open, false);
            if (Event.current.type == EventType.MouseDown && arrow.Contains(Event.current.mousePosition))
            {
                if (!_closed.Remove(g)) _closed.Add(g);
                Event.current.Use();
            }
            row.Left(2f);

            int pickable = 0, ticked = 0;
            foreach (MeshPickerGroup.Entry m in g.Meshes)
                if (Pickable(m)) { pickable++; if (_ticked.Contains(m.Renderer)) ticked++; }
            Rect tick = BaviGui.Middle(row.Left(16f), 16f);
            row.Left(4f);
            using (new EditorGUI.DisabledScope(pickable == 0))
            {
                EditorGUI.showMixedValue = ticked > 0 && ticked < pickable;
                bool all = pickable > 0 && ticked == pickable;
                bool now = EditorGUI.Toggle(tick, all);
                EditorGUI.showMixedValue = false;
                if (now != all)
                    foreach (MeshPickerGroup.Entry m in g.Meshes)
                        if (Pickable(m)) { if (now) _ticked.Add(m.Renderer); else _ticked.Remove(m.Renderer); }
            }

            string count = g.Meshes.Count == 1 ? "1 mesh" : $"{g.Meshes.Count} meshes";
            Rect countRect = row.Right(BaviGui.Fit(BaviGui.DimMiniRightStyle, count, 4f));
            string badge = g.IsPrefab ? "prefab" : g.IsAvatar ? "avatar" : null;
            float nameWidth = BaviGui.Fit(BaviGui.RowNameBoldStyle, g.Name, 2f);
            Rect name = row.Left(Mathf.Min(nameWidth, Mathf.Max(0f, row.Width - (badge != null ? BaviGui.PillBadgeWidth(badge) + 4f : 0f))));
            BaviGui.FittedLabel(BaviGui.Middle(name, BaviGui.LineHeight), g.Name, BaviGui.RowNameBoldStyle, g.Name);
            if (badge != null)
            {
                row.Left(4f);
                BaviGui.PillBadge(row.Left(Mathf.Min(BaviGui.PillBadgeWidth(badge), row.Width)), badge);
            }
            BaviGui.FittedLabel(BaviGui.Middle(countRect, BaviGui.LineHeight), count, BaviGui.DimMiniRightStyle);
        }

        void DrawMesh(Rect r, MeshPickerGroup.Entry m)
        {
            bool hover = r.Contains(Event.current.mousePosition);
            BaviGui.DrawRowBackground(r, false);
            if (hover && Event.current.type == EventType.Repaint) EditorGUI.DrawRect(r, BaviGui.RowSeparator);
            var row = new RowCutter(new Rect(r.x + Indent, r.y, r.width - Indent - 6f, r.height));
            bool pickable = Pickable(m);
            string note = m.EditorOnly ? "EditorOnly" : m.Renderer != null && _already.TryGetValue(m.Renderer, out string n) ? n : null;
            bool on = !pickable ? note != null && !m.EditorOnly : _ticked.Contains(m.Renderer);

            Rect tick = BaviGui.Middle(row.Left(16f), 16f);
            row.Left(4f);
            string vertices = $"{m.VertexCount:N0} vertices";
            Rect vertRect = row.Right(Mathf.Min(BaviGui.Fit(BaviGui.DimMiniRightStyle, vertices, 4f), row.Width * 0.35f));
            Rect noteRect = note != null ? row.Right(Mathf.Min(BaviGui.PillBadgeWidth(note) + 4f, row.Width * 0.3f)) : default;
            float nameWidth = Mathf.Min(BaviGui.Fit(BaviGui.RowNameStyle, m.Name, 2f), row.Width);
            Rect name = row.Left(nameWidth);
            using (new EditorGUI.DisabledScope(!pickable))
            {
                bool now = EditorGUI.Toggle(tick, on);
                BaviGui.FittedLabel(BaviGui.Middle(name, BaviGui.LineHeight), m.Name, BaviGui.RowNameStyle,
                    m.EditorOnly ? "Tagged EditorOnly: the build skips it." : m.Name);
                if (pickable && now != on) Toggle(m.Renderer);
            }
            if (!string.IsNullOrEmpty(m.Path) && row.Width > 20f)
            {
                row.Left(6f);
                BaviGui.FittedLabel(BaviGui.Middle(row.Rest, BaviGui.LineHeight),
                    BaviGui.EllipsizeStart(m.Path, BaviGui.DimMiniStyle, row.Rest.width), BaviGui.DimMiniStyle, m.Path);
            }
            if (note != null) BaviGui.PillBadge(new Rect(noteRect.x + 4f, noteRect.y, noteRect.width - 4f, noteRect.height), note);
            BaviGui.FittedLabel(BaviGui.Middle(vertRect, BaviGui.LineHeight), vertices, BaviGui.DimMiniRightStyle);

            // A click on the name (or the path) ticks the row too.
            if (pickable && Event.current.type == EventType.MouseDown && Event.current.button == 0
                && new Rect(name.x, r.y, vertRect.x - name.x, r.height).Contains(Event.current.mousePosition))
            {
                Toggle(m.Renderer);
                Event.current.Use();
            }
        }

        void Toggle(SkinnedMeshRenderer r)
        {
            if (!_ticked.Remove(r)) _ticked.Add(r);
        }

        void DrawFooter(Rect r)
        {
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(r, BaviGui.CardHeaderFill);
                EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 1f), BaviGui.FrameBorder);
            }
            var row = new RowCutter(new Rect(r.x + 8f, r.y, r.width - 14f, r.height));
            var confirm = new GUIContent(_ticked.Count > 0 ? $"{_verb} {_ticked.Count}" : _verb,
                _ticked.Count > 0 ? null : "Tick the meshes first");
            Rect button = BaviGui.Middle(row.Right(Mathf.Max(70f, BaviGui.Fit(BaviGui.PrimaryButtonStyle, confirm.text, 16f))), 22f);
            row.Right(BaviGui.Gap);
            Rect cancel = BaviGui.Middle(row.Right(64f), 22f);
            string count = _ticked.Count == 1 ? "1 ticked" : $"{_ticked.Count} ticked";
            GUI.Label(BaviGui.Middle(row.Rest, BaviGui.LineHeight), count, BaviGui.DimLabelStyle);
            if (GUI.Button(cancel, "Cancel")) editorWindow?.Close();
            using (new EditorGUI.DisabledScope(_ticked.Count == 0))
                if (GUI.Button(button, confirm, BaviGui.PrimaryButtonStyle)) Confirm();
        }

        /// <summary>Hands back the ticked meshes in the Hierarchy's order and closes.</summary>
        void Confirm()
        {
            var picked = new List<SkinnedMeshRenderer>();
            foreach (MeshPickerGroup g in _groups)
                foreach (MeshPickerGroup.Entry m in g.Meshes)
                    if (m.Renderer != null && _ticked.Contains(m.Renderer)) picked.Add(m.Renderer);
            editorWindow?.Close();
            _done?.Invoke(picked);
        }
    }
}
