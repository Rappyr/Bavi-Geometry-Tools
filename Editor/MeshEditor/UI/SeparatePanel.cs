using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.UI
{
    /// <summary>
    /// THE SEPARATE OR DUPLICATE PANEL (P; the owner's requests of 2026-10-10 and 2026-10-11: say what
    /// each item does, keep it compact, and make each item's name the thing that stands out). A native
    /// menu shows no descriptions, so P opens this panel at the cursor; nothing happens until a row is
    /// clicked.
    ///
    /// | Part | What |
    /// |---|---|
    /// | Two groups | "Separate — moves faces out of the mesh" and "Duplicate — copies faces; the mesh stays as it is" |
    /// | A row: two lines | The item's name, large and bold ("…" when the run will ask first, past 20 new meshes), with its count on the right ("3 new meshes ▸"), the Materials button on the two by-Material rows, and its number key; under it a short grey reminder ("Each ticked material becomes its own mesh; the rest stays"), or the reason it cannot run. The whole rule is in the name's tooltip, the full summary in the count's |
    /// | The list, opt-in | The count opens it: each mesh, what stays in it ("Mat_Cloth stays"), and each new mesh with its faces, in a box that scrolls past <see cref="ListRows"/> lines |
    /// | Materials, opt-in | Each mesh's slots with their faces, ticked as the item takes them; the count follows the ticks. Also a scrolling box |
    /// | The foot | "Saved when you leave edit mode. Ctrl+Z undoes." |
    /// | Keys | 1 to 5 run a row; Up and Down move the highlight over the rows that can run; Enter runs it; Esc or P closes; other keys do nothing, so none reaches Unity's own shortcuts |
    ///
    /// The plans come from <see cref="MeshEditorSession.PlanSeparate"/>, so the list names exactly the
    /// meshes a click makes.
    /// </summary>
    internal sealed class SeparatePanel : PopupWindowContent
    {
        const float Width = 460f, Pad = 10f, Row = 18f, Line = 15f, ListLine = 16f, KeyWidth = 16f, PickerButtonWidth = 76f;
        /// <summary>A details or materials box shows this many lines, then scrolls.</summary>
        internal const int ListRows = 8;

        readonly MeshEditorSession _session;
        readonly Dictionary<int, (TopologyInput input, int[] faceOf)> _meshes = new Dictionary<int, (TopologyInput, int[])>();
        readonly Dictionary<SeparateKind, Dictionary<int, HashSet<int>>> _ticked = new Dictionary<SeparateKind, Dictionary<int, HashSet<int>>>();
        readonly HashSet<SeparateKind> _pickerOpen = new HashSet<SeparateKind>();
        readonly HashSet<SeparateKind> _detailsOpen = new HashSet<SeparateKind>();
        readonly Dictionary<SeparateKind, Vector2> _detailsScroll = new Dictionary<SeparateKind, Vector2>();
        readonly Dictionary<SeparateKind, Vector2> _pickerScroll = new Dictionary<SeparateKind, Vector2>();
        List<SeparateMenu.Item> _items;
        int _highlight = -1;

        public SeparatePanel(MeshEditorSession session)
        {
            _session = session;
            if (!Live) return;
            foreach (SeparateKind kind in new[] { SeparateKind.ByMaterial, SeparateKind.DuplicateByMaterial })
            {
                var perMesh = new Dictionary<int, HashSet<int>>();
                foreach (int o in session.SeparateScope())
                    perMesh[o] = new HashSet<int>(MeshEditorSession.DefaultMaterialSlots(session.EditSet.Owners[o], SeparateMenu.IsDuplicate(kind)));
                _ticked[kind] = perMesh;
            }
            Replan();
            for (int i = 0; i < _items.Count && _highlight < 0; i++) if (_items[i].Enabled) _highlight = i;
        }

        bool Live => _session != null && MeshEditorSession.Instance == _session;

        /// <summary>The items as the panel shows them now (tests read them).</summary>
        internal IReadOnlyList<SeparateMenu.Item> Items => _items;

        /// <summary>The row the keyboard refers to, or -1.</summary>
        internal int Highlight => _highlight;

        /// <summary>Tick or untick a slot of a mesh for a by-Material row; the plans follow (tests and the picker).</summary>
        internal void SetTicked(SeparateKind kind, int ownerId, int slot, bool on)
        {
            if (!_ticked.TryGetValue(kind, out var perMesh) || !perMesh.TryGetValue(ownerId, out var slots)) return;
            if (on) slots.Add(slot); else slots.Remove(slot);
            Replan();
        }

        /// <summary>Open or close a row's details (tests and the capture harness).</summary>
        internal void SetDetailsOpen(SeparateKind kind, bool open)
        {
            if (open) _detailsOpen.Add(kind); else _detailsOpen.Remove(kind);
        }

        /// <summary>The capture harness: open a row's materials or details as a click would.</summary>
        internal void OpenForPreview(string what)
        {
            if (what == "Materials") _pickerOpen.Add(SeparateKind.ByMaterial);
            if (what == "Details") _detailsOpen.Add(SeparateKind.ByLooseParts);
        }

        void Replan()
        {
            var slots = new Dictionary<SeparateKind, IReadOnlyDictionary<int, IReadOnlyCollection<int>>>();
            foreach (var item in _ticked)
            {
                var perMesh = new Dictionary<int, IReadOnlyCollection<int>>();
                foreach (var mesh in item.Value) perMesh[mesh.Key] = mesh.Value;
                slots[item.Key] = perMesh;
            }
            _items = SeparateMenu.Items(_session, slots, _meshes);
        }

        public override void OnOpen()
        {
            if (editorWindow != null) editorWindow.wantsMouseMove = true;
        }

        // ── Styles ──

        static GUIStyle _title, _description, _blocked, _group, _key, _foot, _listName, _listCount, _listHead, _listStays, _count;
        static Color Grey => EditorGUIUtility.isProSkin ? new Color(0.62f, 0.62f, 0.62f) : new Color(0.38f, 0.38f, 0.38f);
        static GUIStyle TitleStyle => _title ??= new GUIStyle(EditorStyles.boldLabel) { fontSize = 13, clipping = TextClipping.Clip };
        static GUIStyle DescriptionStyle => _description ??= new GUIStyle(EditorStyles.miniLabel) { clipping = TextClipping.Clip, normal = { textColor = Grey } };
        static GUIStyle BlockedStyle => _blocked ??= new GUIStyle(EditorStyles.miniLabel)
        {
            clipping = TextClipping.Clip,
            normal = { textColor = EditorGUIUtility.isProSkin ? new Color(0.96f, 0.76f, 0.30f) : new Color(0.6f, 0.4f, 0f) }
        };
        static GUIStyle GroupStyle => _group ??= new GUIStyle(EditorStyles.miniBoldLabel);
        static GUIStyle KeyStyle => _key ??= new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleRight, normal = { textColor = Grey } };
        static GUIStyle FootStyle => _foot ??= new GUIStyle(EditorStyles.wordWrappedMiniLabel) { normal = { textColor = Grey } };
        static GUIStyle ListNameStyle => _listName ??= new GUIStyle(EditorStyles.miniLabel) { clipping = TextClipping.Clip };
        static GUIStyle ListStaysStyle => _listStays ??= new GUIStyle(EditorStyles.miniLabel) { clipping = TextClipping.Clip, fontStyle = FontStyle.Italic, normal = { textColor = Grey } };
        static GUIStyle CountStyle => _count ??= new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleRight };
        static GUIStyle ListHeadStyle => _listHead ??= new GUIStyle(EditorStyles.miniBoldLabel) { clipping = TextClipping.Clip };
        static GUIStyle ListCountStyle => _listCount ??= new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleRight, normal = { textColor = Grey } };
        static Color HighlightColor => EditorGUIUtility.isProSkin ? new Color(0.17f, 0.36f, 0.53f, 0.55f) : new Color(0.62f, 0.75f, 0.9f, 0.6f);
        static Color LineColor => new Color(0f, 0f, 0f, EditorGUIUtility.isProSkin ? 0.45f : 0.2f);
        static Color BoxColor => EditorGUIUtility.isProSkin ? new Color(0f, 0f, 0f, 0.18f) : new Color(0f, 0f, 0f, 0.06f);

        /// <summary>A reason as the panel shows it, a sentence of its own: "Select whole faces."</summary>
        static string Sentence(string reason) =>
            string.IsNullOrEmpty(reason) ? reason : char.ToUpperInvariant(reason[0]) + reason.Substring(1) + (reason.EndsWith(".") ? "" : ".");

        // ── Layout: one pass measures (draw false) and draws (draw true), so the size is the drawing's ──

        public override Vector2 GetWindowSize() => new Vector2(Width, Layout(new Rect(0f, 0f, Width, 10000f), draw: false));

        public override void OnGUI(Rect rect)
        {
            if (!Live || _items == null)
            {
                GUI.Label(new Rect(Pad, Pad, rect.width - Pad * 2f, Row), "Edit mode has ended.", EditorStyles.miniLabel);
                return;
            }
            if (Event.current != null && HandleKey(Event.current)) return;
            Layout(rect, draw: true);
            if (Event.current.type == EventType.MouseMove && editorWindow != null) editorWindow.Repaint();
        }

        float Layout(Rect rect, bool draw)
        {
            if (_items == null) return Pad * 2f + Row;
            float x = Pad, w = rect.width - Pad * 2f, y = Pad;
            if (draw) GUI.Label(new Rect(x, y, w, Row + 2f), "Separate or Duplicate", EditorStyles.boldLabel);
            y += Row + 2f;

            for (int i = 0; i < _items.Count; i++)
            {
                SeparateMenu.Item item = _items[i];
                if (i == 0 || item.Group != _items[i - 1].Group)
                {
                    if (i > 0) y += 3f;
                    if (draw)
                    {
                        GUI.Label(new Rect(x, y, w, Line + 2f), SeparateMenu.GroupHeader(SeparateMenu.IsDuplicate(item.Kind)), GroupStyle);
                        if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(new Rect(x, y + Line + 2f, w, 1f), LineColor);
                    }
                    y += Line + 5f;
                }
                y = DrawRow(i, item, x, y, w, draw);
            }

            y += 3f;
            if (draw && Event.current.type == EventType.Repaint) EditorGUI.DrawRect(new Rect(x, y, w, 1f), LineColor);
            y += 3f;
            // Every height is fixed, so measuring needs no style (styles exist only while Unity draws).
            const float footHeight = Line;
            if (draw) GUI.Label(new Rect(x, y, w, footHeight), SeparateMenu.Footer, FootStyle);
            return y + footHeight + Pad - 2f;
        }

        float DrawRow(int index, SeparateMenu.Item item, float x, float y, float w, bool draw)
        {
            bool material = (item.Kind == SeparateKind.ByMaterial || item.Kind == SeparateKind.DuplicateByMaterial) && _ticked.ContainsKey(item.Kind);
            bool asks = item.Enabled && item.Work.Made.Count > MeshEditorSession.ManyNewMeshes;
            float inner = w - 8f;
            bool detailsOpen = item.Enabled && _detailsOpen.Contains(item.Kind);
            bool pickerOpen = material && _pickerOpen.Contains(item.Kind);
            float detailsHeight = detailsOpen ? BoxHeight(DetailLines(item.Work)) + 3f : 0f;
            float pickerHeight = pickerOpen ? BoxHeight(PickerLines(item.Kind)) + 3f : 0f;
            // Two lines: the name, which stands out, and a short reminder of what it does.
            float height = 3f + Row + Line + 3f + detailsHeight + pickerHeight;
            var row = new Rect(x, y, w, height);
            if (!draw) return y + height + 1f;

            Event e = Event.current;
            if (e.type == EventType.MouseMove && row.Contains(e.mousePosition) && item.Enabled && _highlight != index)
                _highlight = index;
            if (e.type == EventType.Repaint && index == _highlight && item.Enabled) EditorGUI.DrawRect(row, HighlightColor);

            float cx = x + 4f, cy = y + 3f;
            // Line 1, right to left: the number key, the Materials button, the count that opens the list.
            float right = cx + inner;
            GUI.Label(new Rect(right - KeyWidth, cy, KeyWidth, Row), (index + 1).ToString(), KeyStyle);
            right -= KeyWidth + 4f;
            if (material)
            {
                var button = new Rect(right - PickerButtonWidth, cy + 1f, PickerButtonWidth, Row - 2f);
                // The pull-down style draws its own arrow.
                if (GUI.Button(button, new GUIContent("Materials", pickerOpen
                        ? "Hide the material slots." : "Choose which material slots become new meshes."), EditorStyles.miniPullDown))
                {
                    if (pickerOpen) _pickerOpen.Remove(item.Kind); else _pickerOpen.Add(item.Kind);
                    Changed();
                }
                right -= PickerButtonWidth + 6f;
            }
            if (item.Enabled)
            {
                var count = new GUIContent(SeparateMenu.CountLabel(item.Work) + (detailsOpen ? "  ▾" : "  ▸"),
                    SeparateMenu.Summary(item.Work) + (detailsOpen ? "\nClick to hide the list." : "\nClick to list them."));
                float countWidth = CountStyle.CalcSize(count).x;
                if (GUI.Button(new Rect(right - countWidth, cy, countWidth, Row), count, CountStyle))
                {
                    SetDetailsOpen(item.Kind, !detailsOpen);
                    Changed();
                }
                right -= countWidth + 6f;
            }
            using (new EditorGUI.DisabledScope(!item.Enabled))
                GUI.Label(new Rect(cx, cy, right - cx, Row), new GUIContent(item.Name + (asks ? "…" : ""), item.Explanation), TitleStyle);
            cy += Row;
            // Line 2: the reminder, or why it cannot run.
            if (item.Enabled)
                GUI.Label(new Rect(cx, cy, inner, Line), new GUIContent(item.Description, item.Explanation), DescriptionStyle);
            else
            {
                string reason = Sentence(item.Reason);
                GUI.Label(new Rect(cx, cy, inner, Line), new GUIContent(MeshEditorWindow.Ellipsize(reason, BlockedStyle, inner), reason), BlockedStyle);
            }
            cy += Line + 3f;
            if (detailsOpen) { DrawDetails(item, cx, cy, inner); cy += detailsHeight; }
            if (pickerOpen) DrawPicker(item.Kind, cx, cy, inner);

            // The rest of the row runs the item; the controls above took their own clicks first.
            if (item.Enabled && e.type == EventType.MouseDown && e.button == 0 && row.Contains(e.mousePosition))
            {
                e.Use();
                Run(index);
            }
            return y + height + 1f;
        }

        static float BoxHeight(int lines) => Mathf.Min(lines, ListRows) * ListLine + 4f;

        void Changed()
        {
            if (editorWindow != null) editorWindow.Repaint();
            GUIUtility.ExitGUI();
        }

        // ── Details: each mesh, what stays in it, and its new meshes ──

        /// <summary>The list's lines: per source mesh its name, what stays (a Separate), then one line per new mesh.</summary>
        static int DetailLines(SeparateWork work)
        {
            int lines = 0;
            bool separate = !SeparateMenu.IsDuplicate(work.Kind);
            foreach (SeparateWork.Outcome o in work.Outcomes) lines += 1 + (separate ? 1 : 0) + o.NewMeshes.Count;
            return lines;
        }

        void DrawDetails(SeparateMenu.Item item, float x, float y, float w)
        {
            SeparateWork work = item.Work;
            bool separate = !SeparateMenu.IsDuplicate(item.Kind);
            int lines = DetailLines(work);
            var box = new Rect(x + 12f, y, w - 12f, BoxHeight(lines));
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(box, BoxColor);
            var inner = new Rect(box.x + 4f, box.y + 2f, box.width - 6f, box.height - 4f);
            bool scrolls = lines > ListRows;
            var view = new Rect(0f, 0f, inner.width - (scrolls ? 14f : 0f), lines * ListLine);

            // The right column fits its widest entry, so nothing is cut.
            float column = 0f;
            foreach (SeparateWork.Outcome o in work.Outcomes)
            {
                column = Mathf.Max(column, ListCountStyle.CalcSize(new GUIContent(separate ? Faces(o.SourceFaces) : "unchanged")).x);
                column = Mathf.Max(column, ListCountStyle.CalcSize(new GUIContent(Faces(o.KeptFaces))).x);
                foreach (var m in o.NewMeshes) column = Mathf.Max(column, ListCountStyle.CalcSize(new GUIContent(Faces(m.Faces))).x);
            }
            column = Mathf.Min(column + 4f, view.width * 0.4f);

            _detailsScroll.TryGetValue(item.Kind, out Vector2 scroll);
            scroll = GUI.BeginScrollView(inner, scroll, view);
            float ly = 0f, nameWidth = view.width - column - 4f;
            foreach (SeparateWork.Outcome o in work.Outcomes)
            {
                GUI.Label(new Rect(0f, ly, nameWidth, ListLine), o.Source, ListHeadStyle);
                GUI.Label(new Rect(view.width - column, ly, column, ListLine), separate ? Faces(o.SourceFaces) : "unchanged", ListCountStyle);
                ly += ListLine;
                if (separate)
                {
                    string stays = (o.Stays ?? "the rest") + " stays";
                    GUI.Label(new Rect(10f, ly, nameWidth - 10f, ListLine), new GUIContent(stays, stays), ListStaysStyle);
                    GUI.Label(new Rect(view.width - column, ly, column, ListLine), Faces(o.KeptFaces), ListCountStyle);
                    ly += ListLine;
                }
                foreach (var m in o.NewMeshes)
                {
                    GUI.Label(new Rect(10f, ly, nameWidth - 10f, ListLine), new GUIContent("→ " + m.Name, m.Material ?? m.Name), ListNameStyle);
                    GUI.Label(new Rect(view.width - column, ly, column, ListLine), Faces(m.Faces), ListCountStyle);
                    ly += ListLine;
                }
            }
            GUI.EndScrollView();
            _detailsScroll[item.Kind] = scroll;
        }

        static string Faces(int count) => $"{count:N0} {(count == 1 ? "face" : "faces")}";

        // ── Materials: each mesh's slots, ticked as the item takes them ──

        int PickerLines(SeparateKind kind)
        {
            var perMesh = _ticked[kind];
            int lines = 0;
            foreach (var mesh in perMesh)
            {
                if (perMesh.Count > 1) lines++;
                lines += MeshEditorSession.UsedSlots(_session.EditSet.Owners[mesh.Key]).Count;
            }
            return lines;
        }

        void DrawPicker(SeparateKind kind, float x, float y, float w)
        {
            var perMesh = _ticked[kind];
            int lines = PickerLines(kind);
            var box = new Rect(x + 12f, y, w - 12f, BoxHeight(lines));
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(box, BoxColor);
            var inner = new Rect(box.x + 4f, box.y + 2f, box.width - 6f, box.height - 4f);
            bool scrolls = lines > ListRows;
            var view = new Rect(0f, 0f, inner.width - (scrolls ? 14f : 0f), lines * ListLine);
            _pickerScroll.TryGetValue(kind, out Vector2 scroll);
            scroll = GUI.BeginScrollView(inner, scroll, view);
            float ly = 0f;
            bool changed = false;
            foreach (var mesh in perMesh)
            {
                MeshEditOwner owner = _session.EditSet.Owners[mesh.Key];
                if (perMesh.Count > 1)
                {
                    GUI.Label(new Rect(0f, ly, view.width, ListLine), owner.Renderer != null ? owner.Renderer.name : "a mesh", ListHeadStyle);
                    ly += ListLine;
                }
                List<int> used = MeshEditorSession.UsedSlots(owner);
                var names = new Dictionary<string, int>();
                foreach (int slot in used)
                {
                    string name = MeshEditorSession.MaterialName(owner, slot);
                    names[name] = names.TryGetValue(name, out int n) ? n + 1 : 1;
                }
                foreach (int slot in used)
                {
                    string name = MeshEditorSession.MaterialName(owner, slot);
                    // Slot numbers only where two slots show one material.
                    string label = names[name] > 1 ? $"{name} (slot {slot})" : name;
                    int faces = SlotFaces(mesh.Key, slot);
                    bool on = mesh.Value.Contains(slot);
                    bool now = EditorGUI.ToggleLeft(new Rect(4f, ly, view.width - 134f, ListLine), label, on, EditorStyles.miniLabel);
                    // An unticked slot of a Separate stays in the mesh; say so beside its faces.
                    string faceText = Faces(faces) + (!on && !SeparateMenu.IsDuplicate(kind) ? " · stays" : "");
                    GUI.Label(new Rect(view.width - 130f, ly, 130f, ListLine), faceText, ListCountStyle);
                    if (now != on)
                    {
                        if (now) mesh.Value.Add(slot); else mesh.Value.Remove(slot);
                        changed = true;
                    }
                    ly += ListLine;
                }
            }
            GUI.EndScrollView();
            _pickerScroll[kind] = scroll;
            if (changed)
            {
                Replan();
                Changed();
            }
        }

        readonly Dictionary<(int owner, int slot), int> _slotFaces = new Dictionary<(int, int), int>();

        /// <summary>A slot's faces on a mesh (polygons where known): what the picker shows beside it.</summary>
        int SlotFaces(int ownerId, int slot)
        {
            if (_slotFaces.TryGetValue((ownerId, slot), out int count)) return count;
            MeshEditOwner owner = _session.EditSet.Owners[ownerId];
            int[] faceOf = _meshes.TryGetValue(ownerId, out var read) ? read.faceOf : null;
            var faces = new HashSet<int>();
            int triangles = 0;
            for (int t = 0; t < owner.TriangleMaterialSlots.Length; t++)
            {
                if (owner.TriangleMaterialSlots[t] != slot) continue;
                triangles++;
                if (faceOf != null) faces.Add(faceOf[t]);
            }
            count = faceOf != null ? faces.Count : triangles;
            _slotFaces[(ownerId, slot)] = count;
            return count;
        }

        // ── Keys and running ──

        /// <summary>
        /// A key pressed in the panel (the class summary's keys); true when it was the panel's. Every
        /// other key without Ctrl, Alt or Cmd is the panel's too, and does nothing. A key the panel leaves
        /// unused goes on to Unity's own shortcuts: P would open the selected prefab in Prefab Mode,
        /// F would frame the selection.
        /// </summary>
        internal bool HandleKey(Event e)
        {
            if (e == null || e.type != EventType.KeyDown || e.keyCode == KeyCode.None) return false;
            switch (e.keyCode)
            {
                case KeyCode.Escape:
                case KeyCode.P when !e.control && !e.alt && !e.command:
                    // P again closes the panel, as Esc does.
                    e.Use();
                    editorWindow?.Close();
                    return true;
                case KeyCode.UpArrow:
                case KeyCode.DownArrow:
                {
                    int step = e.keyCode == KeyCode.UpArrow ? -1 : 1;
                    for (int i = 1; i <= _items.Count; i++)
                    {
                        int next = ((_highlight < 0 ? (step > 0 ? -1 : 0) : _highlight) + step * i + _items.Count * 2) % _items.Count;
                        if (_items[next].Enabled) { _highlight = next; break; }
                    }
                    e.Use();
                    editorWindow?.Repaint();
                    return true;
                }
                case KeyCode.Return:
                case KeyCode.KeypadEnter:
                    e.Use();
                    if (_highlight >= 0 && _items[_highlight].Enabled) Run(_highlight);
                    return true;
            }
            int number = e.keyCode >= KeyCode.Alpha1 && e.keyCode <= KeyCode.Alpha9 ? e.keyCode - KeyCode.Alpha1
                : e.keyCode >= KeyCode.Keypad1 && e.keyCode <= KeyCode.Keypad9 ? e.keyCode - KeyCode.Keypad1 : -1;
            if (number >= 0 && number < _items.Count)
            {
                e.Use();
                if (_items[number].Enabled) Run(number);
                return true;
            }
            if (e.control || e.alt || e.command) return false;
            e.Use();
            return true;
        }

        /// <summary>Run row <paramref name="index"/> with the materials ticked for it, then close.</summary>
        internal void Run(int index)
        {
            SeparateMenu.Item item = _items[index];
            IReadOnlyDictionary<int, IReadOnlyCollection<int>> slots = null;
            if (_ticked.TryGetValue(item.Kind, out var perMesh))
            {
                var copy = new Dictionary<int, IReadOnlyCollection<int>>();
                foreach (var mesh in perMesh) copy[mesh.Key] = new List<int>(mesh.Value);
                slots = copy;
            }
            editorWindow?.Close();
            SeparateMenu.Run(_session, item.Kind, slots);
            if (Event.current != null && editorWindow != null) GUIUtility.ExitGUI();
        }
    }
}
