using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE "ACTIVE SHAPES" BOX (2.1.0, the owner: "provide a list to set which shapes are 'Active' and by default they are
    /// set to 0… The Source Mesh List… The Target Mesh List… group it by prefab/hierarchy… Copy the current active/inactive
    /// shapes to the list"; Docs/43). One box in Advanced Shape Transfer's component group card, its window and Weight
    /// Transfer's window, under the targets. It replaced "Source shapes held".
    ///
    ///     ▾ Active shapes
    ///       Source · Body_Base                               ⋮  +
    ///         Foot_HighHeel    [=========|] 100              ✕ ⋮
    ///         Breasts_big      [=========|] 100              ✕ ⋮
    ///       NEO Pnada_Chocolat 2  prefab                      ⋮  +
    ///       ▾ Waist_slim       [=========|] 100     5 of 5   ✕ ⋮
    ///           ☑ Top   ☑ Top2 …                                 (one line per mesh)
    ///                                          [Copy From the Scene…]
    ///
    /// | Part | Does |
    /// |---|---|
    /// | Source heading's + | The source's shapes, by section in a long list; shrink keys and section markers are not listed (<see cref="ShrinkShapes"/>) |
    /// | A source row | Weight (a slider that ends where it is let go), ✕, ⋮ Set to 100 / Set to the Scene's Value Now / Remove |
    /// | Shapes on (2.1.0, eleventh round) | [From the scene \| This list]. From the scene, the default: the shapes set above 0 in the scene now, less shrink keys and part toggles, shown read-only (<see cref="ActiveShapes.Effective"/>). This list: the rows below, edited here |
    /// | From the source (2.1.0, eleventh round) | A source row is on, at its weight, on every target with a shape of its name (capitals ignored) and no row of it: dimmed rows "from the source"; ⋮ Set Here or Keep Off Here makes them rows of their own. It replaced the warning line and its Make Active There |
    /// | An outfit heading | The mesh picker's headings (<see cref="MeshPickerGroup"/>): a prefab's outermost root, a child of the avatar, or the avatar's own meshes; only headings with a target. + lists the names on its meshes, most meshes first; a pick adds it at 100 on each of them. ⋮ Clear, Select in Hierarchy, Split Off Into Its Own Group (the component) |
    /// | A target row | The heading's rows folded by name and weight: "5 of 5" is the meshes with a row of those that have the name; ▸ opens one tick per mesh |
    /// | Copy From the Scene… | <see cref="CopyFromScenePopup"/>: the shapes set in the scene now, ticked, to replace the lists |
    ///
    /// A weight dragged or typed changes the lists in place (Draw returns true). Every other change goes to the caller's
    /// <c>later</c>, applied after the GUI pass (a change on the layout event makes the rows above differ between layout
    /// and repaint: the 2.1.0 review of the held box).
    /// </summary>
    internal sealed class ActiveShapesBox
    {
        public delegate void Change(List<BlendShapeActivation> source, List<TargetShapeActivation> targets);

        public static readonly GUIContent Title = new GUIContent("Active Shapes");
        static readonly GUIContent CopyContent = new GUIContent("Copy From the Scene…",
            "Copy the blendshapes set in the scene (each renderer's Inspector) on the source and the targets " +
            "into these lists. Shrink keys stay at 0, and part toggles (…_Delete, …_OFF) are left unticked.");

        enum Kind { SourceHeading, SourceRow, Heading, Row, Mesh }

        sealed class Heading
        {
            public string Name;
            public Transform Top;
            public bool IsPrefab, IsAvatar, Orphans;
            public readonly List<SkinnedMeshRenderer> Meshes = new List<SkinnedMeshRenderer>();
            public readonly List<Folded> Rows = new List<Folded>();
        }

        sealed class Folded
        {
            public string Name;
            public float Weight;
            public readonly List<int> Rows = new List<int>();   // indices into the target rows
            public int Have;                                      // the heading's meshes that have the name
            public string Key;
            public bool Synced;                                   // from the source's row of its name (no row of its own)
        }

        struct Line
        {
            public Kind Kind;
            public int Index;            // source row
            public Heading Heading;
            public Folded Row;
            public SkinnedMeshRenderer Mesh;
        }

        readonly FixedList _list;
        readonly List<ReleaseSlider> _sliders = new List<ReleaseSlider>();
        readonly HashSet<string> _open = new HashSet<string>();
        readonly List<Line> _lines = new List<Line>();
        List<Heading> _frozen;
        SkinnedMeshRenderer _frozenSource;
        Action<Change> _later;
        int _listed;          // the rows before this index are the caller's; the rest are from the source
        bool _fromScene;
        OutfitScope _scope;   // From the scene: the outfits this transfer wears (2.1.0), for the rows' "set by" notes
        // "Active shapes", the box's own name (2.1.0, twelfth round, the owner: for consistency; it said "Shapes on").
        // The modes Auto and Manual (the owner, 2026-11-21: "From the Scene" and "This List" were ambiguous; "a more
        // realistic naming … Auto and Manual", in every transfer UI). The stored field keeps its name (activeFromScene).
        static readonly GUIContent ModeContent = new GUIContent("Active Shapes",
            "Auto: the shapes set above 0 in each renderer's Inspector now, except shrink keys and part toggles. " +
            "Manual: the shapes ticked in the rows below. Either way, a source shape is on for targets that have a shape of its name.");
        static readonly GUIContent[] Modes =
        {
            new GUIContent("Auto", "Uses the shapes set in the scene right now, so there is nothing to keep up to date."),
            new GUIContent("Manual", "Uses the shapes ticked in the rows below. They start as the scene's."),
        };
        // 2026-11-24 (the owner: toggles "inside the 'Auto' Active Shapes", named plainly): how shrink keys are found (ShrinkShapes).
        // The owner (2026-11-24): the tooltips say the two ways, by name first and foremost, then by geometry collapsing.
        static readonly GUIContent ShrinkContent = new GUIContent("Shrink keys",
            "Shrink keys stay at 0 while measuring. They are found by name first, then by blendshapes that collapse part of the body.");
        static readonly GUIContent ShrinkNameContent = new GUIContent("Name",
            "Finds shrink keys by name: \"shrink\" in the name, or under a Shrink divider.");
        static readonly GUIContent ShrinkShapeContent = new GUIContent("Shape",
            "Finds shrink keys by geometry: blendshapes that collapse part of the body to a point.");

        // The headings from the hierarchy, rebuilt when the avatar, the source or the targets change, or after a second.
        List<MeshPickerGroup> _groups;
        Transform _groupsAvatar;
        SkinnedMeshRenderer _groupsSource;
        int _groupsTargets;
        double _groupsAt;

        /// <param name="listPref">The EditorPrefs key for the list's dragged height.</param>
        public ActiveShapesBox(string listPref)
        {
            _list = new FixedList(listPref, 8) { Selectable = false, Searchable = false, EmptyText = "Pick a source first." };
        }

        /// <summary>
        /// Draws the box. <paramref name="targets"/> are the meshes the transfer writes (their headings are shown);
        /// <paramref name="transferred"/> the names it transfers (greyed in the + menus; null: none). A weight change edits
        /// the lists in place and returns true; every other change goes to <paramref name="later"/>.
        /// <paramref name="splitOff"/>: the component's Split Off Into Its Own Group, with a heading's meshes (null: not offered).
        /// <paramref name="shrinkByName"/>, <paramref name="shrinkByShape"/>, <paramref name="setShrink"/>: Auto's Shrink keys
        /// row (2026-11-24), Name and Shape (null: not offered; by name only).
        /// </summary>
        public bool Draw(Transform avatar, SkinnedMeshRenderer source, IReadOnlyList<SkinnedMeshRenderer> targets,
            List<BlendShapeActivation> sourceRows, List<TargetShapeActivation> targetRows, ICollection<string> transferred,
            string tooltip, Action<Change> later, Action<string, List<SkinnedMeshRenderer>> splitOff = null,
            bool fromScene = false, Action<bool> setFromScene = null, bool shrinkByName = true, bool shrinkByShape = false,
            Action<bool, bool> setShrink = null)
        {
            _later = later;
            _fromScene = fromScene && setFromScene != null;
            if (setShrink == null)
            {
                shrinkByName = true;
                shrinkByShape = false;
            }
            // No count in the header (2.1.0, the owner: "unnecessary redundant header data… with zero context what it is
            // counting"): the rows say what is active.
            // The fold is remembered under the caption as it read before 2.1.0's capitalization ("Active shapes"), so
            // renaming it to Title Case did not reopen or close anyone's box.
            bool open = BaviGui.BeginBox(new GUIContent(Title.text, tooltip), null, key: "Active shapes", openByDefault: false);
            if (!open)
            {
                BaviGui.EndGroup();
                return false;
            }

            // While a weight is dragged or typed the lines stay as they were (a review: a target row whose weight reached
            // another row's folded into it mid-drag, so the drag and its slider's state carried on into the next line;
            // a warning line coming or going above shifted the sliders the same way). Rebuilt once the edit ends.
            // 2.1.0, eleventh round: from the scene (the default) or this list, and the source's rows on the targets.
            List<BlendShapeActivation> shownSource;
            List<TargetShapeActivation> shownTargets;
            _scope = _fromScene ? OutfitScope.For(source, targets) : null;
            if (_fromScene)
            {
                shownSource = ActiveShapes.SourceFromScene(source, targets, shrinkByShape, shrinkByName);
                shownTargets = ActiveShapes.TargetsFromScene(targets, source, shrinkByShape, shrinkByName);
            }
            else
            {
                shownSource = sourceRows;
                shownTargets = new List<TargetShapeActivation>(targetRows);   // the same row objects: a weight edits them
            }
            _listed = shownTargets.Count;
            shownTargets.AddRange(ActiveShapes.WithSourceOnTargets(shownSource, targets, shownTargets, _fromScene && shrinkByShape,
                !_fromScene || shrinkByName));
            if (setFromScene != null)
            {
                RowCutter mode = BaviGui.LabelRow(ModeContent, EditorGUIUtility.labelWidth);
                int picked = BaviGui.Segments(mode.Rest, _fromScene ? 0 : 1, Modes);
                if (picked != (_fromScene ? 0 : 1))
                {
                    if (picked == 1)
                    {
                        // This list starts as what the scene gives now, so nothing changes until a row does.
                        var src = ActiveShapes.SourceFromScene(source, targets, shrinkByShape, shrinkByName);
                        var tgt = ActiveShapes.TargetsFromScene(targets, source, shrinkByShape, shrinkByName);
                        _later((s, t) =>
                        {
                            s.Clear();
                            s.AddRange(src);
                            t.Clear();
                            t.AddRange(tgt);
                        });
                    }
                    setFromScene(picked == 0);
                }
                if (_fromScene && setShrink != null)
                {
                    RowCutter shrinkRow = SettingRows.Row(ShrinkContent);
                    bool byName = BaviGui.PillToggleButton(BaviGui.Middle(shrinkRow.Left(SettingRows.PillWidth(ShrinkNameContent)), BaviGui.LineHeight),
                        shrinkByName, ShrinkNameContent);
                    shrinkRow.Left(4f);
                    bool byShape = BaviGui.PillToggleButton(BaviGui.Middle(shrinkRow.Left(SettingRows.PillWidth(ShrinkShapeContent)), BaviGui.LineHeight),
                        shrinkByShape, ShrinkShapeContent);
                    if (byName != shrinkByName || byShape != shrinkByShape) setShrink(byName, byShape);
                }
            }

            bool editing = GUIUtility.hotControl != 0 || EditorGUIUtility.editingTextField;
            List<Heading> headings;
            if (editing && _frozen != null && _frozenSource == source && _lines.Count > 0) headings = _frozen;
            else
            {
                headings = Headings(avatar, source, targets, shownTargets);
                BuildLines(source, targets, shownSource, shownTargets, headings);
                _frozen = headings;
                _frozenSource = source;
            }
            while (_sliders.Count < _lines.Count) _sliders.Add(new ReleaseSlider());

            bool changed = false;
            // From the scene the rows are shown, not edited: no sliders, ✕ or + (2.1.0, the owner: greyed controls gave "mixed
            // signals"); each row says where its weight comes from.
            _list.Draw(source != null ? _lines.Count : 0, null, (r, i) =>
            {
                if (i < _lines.Count && DrawLine(r, i, _lines[i], source, targets, shownSource, shownTargets, transferred, splitOff)) changed = true;
            });
            if (_fromScene)
            {
                BaviGui.EndGroup();
                return false;
            }

            Rect buttons = EditorGUILayout.GetControlRect(false, BaviGui.RowHeight);
            var row = new RowCutter(buttons);
            using (new EditorGUI.DisabledScope(source == null))
            {
                Rect copy = BaviGui.Middle(row.Right(BaviGui.Fit(EditorStyles.miniButton, CopyContent.text, 12f)), BaviGui.LineHeight);
                if (GUI.Button(copy, CopyContent, EditorStyles.miniButton))
                {
                    var popup = new CopyFromScenePopup(source, headings.ConvertAll(h => (h.Name, (IReadOnlyList<SkinnedMeshRenderer>)h.Meshes)),
                        transferred, (src, tgt) => _later((s, t) =>
                        {
                            s.Clear();
                            s.AddRange(src);
                            t.Clear();
                            t.AddRange(tgt);
                        }), Mathf.Max(360f, buttons.width));
                    PopupWindow.Show(copy, popup);
                }
            }
            BaviGui.EndGroup();
            return changed;
        }

        // ── The lines ──

        List<Heading> Headings(Transform avatar, SkinnedMeshRenderer source, IReadOnlyList<SkinnedMeshRenderer> targets,
            List<TargetShapeActivation> rows)
        {
            int targetCount = targets != null ? targets.Count : 0;
            if (_groups == null || _groupsAvatar != avatar || _groupsSource != source || _groupsTargets != targetCount
                || (Event.current.type == EventType.Layout && EditorApplication.timeSinceStartup - _groupsAt > 1.0))
            {
                _groups = avatar != null ? MeshPickerGroup.Build(avatar, source) : new List<MeshPickerGroup>();
                _groupsAvatar = avatar;
                _groupsSource = source;
                _groupsTargets = targetCount;
                _groupsAt = EditorApplication.timeSinceStartup;
            }

            var isTarget = new HashSet<SkinnedMeshRenderer>();
            if (targets != null) foreach (SkinnedMeshRenderer t in targets) if (t != null) isTarget.Add(t);
            var headings = new List<Heading>();
            var placed = new HashSet<SkinnedMeshRenderer>();
            foreach (MeshPickerGroup g in _groups)
            {
                var h = new Heading { Name = g.Name, Top = g.Top, IsPrefab = g.IsPrefab, IsAvatar = g.IsAvatar };
                foreach (MeshPickerGroup.Entry e in g.Meshes)
                    if (e.Renderer != null && isTarget.Contains(e.Renderer)) { h.Meshes.Add(e.Renderer); placed.Add(e.Renderer); }
                if (h.Meshes.Count > 0) headings.Add(h);
            }
            // A target outside the avatar (the window's root may be another object): its own heading.
            var loose = new Heading { Name = "Other targets" };
            foreach (SkinnedMeshRenderer t in isTarget) if (!placed.Contains(t)) { loose.Meshes.Add(t); placed.Add(t); }
            if (loose.Meshes.Count > 0) headings.Add(loose);
            // Rows on a mesh that is no longer a target: kept, shown apart, so they can be seen and removed.
            var orphans = new Heading { Name = "Not currently a target", Orphans = true };
            for (int i = 0; i < rows.Count; i++)
                if (rows[i] != null && (rows[i].Renderer == null || !placed.Contains(rows[i].Renderer)) && !orphans.Meshes.Contains(rows[i].Renderer))
                    orphans.Meshes.Add(rows[i].Renderer);
            if (orphans.Meshes.Count > 0) headings.Add(orphans);

            // Fold each heading's rows by name and weight.
            var meshHeading = new Dictionary<SkinnedMeshRenderer, Heading>();
            foreach (Heading h in headings) foreach (SkinnedMeshRenderer m in h.Meshes) if (m != null && !meshHeading.ContainsKey(m)) meshHeading[m] = h;
            for (int i = 0; i < rows.Count; i++)
            {
                TargetShapeActivation row = rows[i];
                if (row == null) continue;
                Heading h = row.Renderer != null && meshHeading.TryGetValue(row.Renderer, out Heading found) ? found : orphans;
                float w = Mathf.Round(Mathf.Clamp(row.Weight, 0f, 100f) * 100f) / 100f;
                bool synced = i >= _listed;
                Folded f = h.Rows.Find(x => x.Name == row.Name && Mathf.Approximately(x.Weight, w) && x.Synced == synced);
                if (f == null)
                {
                    f = new Folded
                    {
                        Name = row.Name, Weight = w, Synced = synced,
                        Key = (h.Top != null ? h.Top.GetInstanceID().ToString() : h.Name) + "|" + row.Name + "|" + w + (synced ? "|synced" : ""),
                    };
                    foreach (SkinnedMeshRenderer m in h.Meshes) if (Has(m, row.Name)) f.Have++;
                    h.Rows.Add(f);
                }
                f.Rows.Add(i);
            }
            return headings;
        }

        void BuildLines(SkinnedMeshRenderer source, IReadOnlyList<SkinnedMeshRenderer> targets, List<BlendShapeActivation> sourceRows,
            List<TargetShapeActivation> targetRows, List<Heading> headings)
        {
            _lines.Clear();
            if (source == null) return;
            _lines.Add(new Line { Kind = Kind.SourceHeading });
            // No warning line for a source shape at 0 on the targets: its row goes on them by itself (2.1.0, eleventh round).
            for (int i = 0; i < sourceRows.Count; i++) _lines.Add(new Line { Kind = Kind.SourceRow, Index = i });
            foreach (Heading h in headings)
            {
                _lines.Add(new Line { Kind = Kind.Heading, Heading = h });
                foreach (Folded f in h.Rows)
                {
                    _lines.Add(new Line { Kind = Kind.Row, Heading = h, Row = f });
                    if (!_open.Contains(f.Key) || h.Orphans || f.Synced) continue;
                    foreach (SkinnedMeshRenderer m in h.Meshes)
                        if (Has(m, f.Name)) _lines.Add(new Line { Kind = Kind.Mesh, Heading = h, Row = f, Mesh = m });
                }
            }
        }

        static bool Has(SkinnedMeshRenderer m, string name)
        {
            Mesh mesh = m != null ? m.sharedMesh : null;
            return mesh != null && !string.IsNullOrEmpty(name) && mesh.GetBlendShapeIndex(name) >= 0 && !ShrinkShapes.Ignored(mesh, name);
        }

        // ── Drawing ──

        bool DrawLine(Rect r, int i, Line line, SkinnedMeshRenderer source, IReadOnlyList<SkinnedMeshRenderer> targets,
            List<BlendShapeActivation> sourceRows, List<TargetShapeActivation> targetRows, ICollection<string> transferred,
            Action<string, List<SkinnedMeshRenderer>> splitOff)
        {
            switch (line.Kind)
            {
                case Kind.SourceHeading: DrawSourceHeading(r, source, sourceRows); return false;
                case Kind.SourceRow: return DrawSourceRow(r, i, line.Index, source, sourceRows);
                case Kind.Heading: DrawHeading(r, line.Heading, targetRows, transferred, splitOff); return false;
                case Kind.Row: return DrawTargetRow(r, i, line.Heading, line.Row, targetRows);
                case Kind.Mesh: DrawMesh(r, line, targetRows); return false;
            }
            return false;
        }

        void DrawSourceHeading(Rect r, SkinnedMeshRenderer source, List<BlendShapeActivation> rows)
        {
            RowCutter row = OutfitHeadings.Line(r);
            Rect menu = row.Right(18f);   // ⋮ right-most, in the rows' ⋮ column
            Rect add = row.Right(18f);
            string text = "Source · " + (source != null ? source.name : "none");
            BaviGui.FittedLabel(BaviGui.Middle(row.Rest, BaviGui.LineHeight), text, BaviGui.RowNameBoldStyle,
                "The body is measured with these shapes on and all others at 0. A ticked one is written inverted onto meshes without it.");
            if (_fromScene) return;
            if (BaviGui.RowAddButton(add, "Make one of the source's shapes active")) ShowSourceAdd(add, source, rows);
            if (BaviGui.RowMenuButton(menu))
            {
                var m = new GenericMenu();
                if (rows.Count > 0) m.AddItem(new GUIContent("Clear"), false, () => _later(((s, t) => s.Clear())));
                else m.AddDisabledItem(new GUIContent("Clear"));
                m.ShowAsContext();
            }
        }

        /// <summary>
        /// From the scene, a row as it is read (2.1.0): its name, its weight and where the weight comes from, at the row's
        /// right: a Modular Avatar Shape Changer (named, the object it is on) or the renderer's own weight in the Inspector.
        /// </summary>
        void DrawSceneRow(Rect r, SkinnedMeshRenderer renderer, string name, float weight, string extra, float indent)
        {
            BaviGui.DrawRowBackground(r, false);
            var row = new RowCutter(new Rect(r.x + indent, r.y, r.width - indent - 4f, r.height));
            Component by = renderer != null ? SceneShapes.SetBy(renderer, name, _scope) : null;
            string from = by != null ? "Shape Changer · " + by.gameObject.name : "Inspector";
            string tip = by != null
                ? $"Set by the Modular Avatar Shape Changer on '{PathOf(by.transform)}'. Its outfit is worn for this transfer (an outfit it writes, or none: the avatar's own)."
                : "Set on the renderer in the Inspector.";
            if (extra != null) { from = extra + " · " + from; }
            Rect fromRect = row.Right(Mathf.Min(BaviGui.Fit(BaviGui.DimMiniRightStyle, from, 6f), row.Width * 0.5f));
            Rect weightRect = row.Right(44f);
            BaviGui.FittedLabel(BaviGui.Middle(row.Rest, BaviGui.LineHeight), name ?? string.Empty, BaviGui.RowNameStyle, name);
            GUI.Label(BaviGui.Middle(weightRect, BaviGui.LineHeight), new GUIContent(weight.ToString("0.##"), "Its weight during the transfer"), EditorStyles.label);
            BaviGui.FittedLabel(BaviGui.Middle(fromRect, BaviGui.LineHeight), from, BaviGui.DimMiniRightStyle, tip);
        }

        static string PathOf(Transform t)
        {
            var parts = new List<string>();
            for (; t != null; t = t.parent) parts.Insert(0, t.name);
            return string.Join("/", parts);
        }

        bool DrawSourceRow(Rect r, int line, int index, SkinnedMeshRenderer source, List<BlendShapeActivation> rows)
        {
            if (index >= rows.Count) return false;
            if (_fromScene)
            {
                DrawSceneRow(r, source, rows[index].Name, rows[index].Weight, null, 16f);
                return false;
            }
            BlendShapeActivation shape = rows[index];
            Mesh mesh = source != null ? source.sharedMesh : null;
            bool onSource = mesh != null && mesh.GetBlendShapeIndex(shape.Name) >= 0;
            bool shrink = onSource && ShrinkShapes.Ignored(mesh, shape.Name);
            BaviGui.DrawRowBackground(r, false);
            var row = new RowCutter(new Rect(r.x + 16f, r.y, r.width - 20f, r.height));
            Rect menu = row.Right(18f);
            Rect remove = row.Right(18f);
            row.Right(4f);
            Rect slider = row.Right(Mathf.Clamp(row.Width * 0.42f, 90f, 200f));
            row.Right(4f);
            string note = !onSource ? "not on the source" : shrink ? "shrink key: never on" : null;
            Rect noteRect = note == null ? default : row.Right(Mathf.Min(BaviGui.Fit(BaviGui.DimMiniRightStyle, note, 2f), Mathf.Max(0f, row.Width - 50f)));
            BaviGui.FittedLabel(BaviGui.Middle(row.Rest, BaviGui.LineHeight), shape.Name ?? string.Empty,
                note == null ? BaviGui.RowNameStyle : BaviGui.DimLabelStyle, shape.Name);
            if (note != null)
                BaviGui.FittedLabel(BaviGui.Middle(noteRect, BaviGui.LineHeight), note, BaviGui.Tinted(BaviGui.DimMiniRightStyle, BaviGui.WarningText),
                    shrink ? "Shrink keys pull the body in under clothing; they are always kept at 0 during the transfer." : "The source renderer has no shape of this name.");

            bool changed = false;
            EditorGUI.BeginChangeCheck();
            float weight = _sliders[line].Draw(BaviGui.Middle(slider, BaviGui.LineHeight), shape.Weight, 0f, 100f);
            if (EditorGUI.EndChangeCheck() && !Mathf.Approximately(weight, shape.Weight))
            {
                shape.Weight = Mathf.Clamp(weight, 0f, 100f);
                changed = true;
            }
            string name = shape.Name;
            if (BaviGui.RowRemoveButton(remove, "Back to 0")) _later(((s, t) => s.RemoveAll(a => a.Name == name)));
            if (BaviGui.RowMenuButton(menu))
            {
                var m = new GenericMenu();
                m.AddItem(new GUIContent("Set to 100"), false, () => _later(((s, t) => SetSource(s, name, 100f))));
                int at = mesh != null ? mesh.GetBlendShapeIndex(name) : -1;
                var fromScene = new GUIContent("Set to the Scene's Value Now");
                if (at >= 0)
                {
                    float value = SceneShapes.Weight(source, at);
                    m.AddItem(new GUIContent($"{fromScene.text} ({value:0.##})"), false, () => _later(((s, t) => SetSource(s, name, value))));
                }
                else m.AddDisabledItem(fromScene);
                m.AddSeparator(string.Empty);
                m.AddItem(new GUIContent("Remove"), false, () => _later(((s, t) => s.RemoveAll(a => a.Name == name))));
                m.ShowAsContext();
            }
            return changed;
        }

        void DrawHeading(Rect r, Heading h, List<TargetShapeActivation> rows, ICollection<string> transferred,
            Action<string, List<SkinnedMeshRenderer>> splitOff)
        {
            // The target lists' outfit line (OutfitHeadings): one look for an outfit everywhere. No count of its rows
            // (2.1.0, the owner: a bare number at the right "with zero context what it is counting").
            RowCutter row = OutfitHeadings.Line(r);
            Rect menu = row.Right(18f);   // ⋮ right-most, in the rows' ⋮ column
            Rect add = h.Orphans ? default : row.Right(18f);
            OutfitHeadings.Name(ref row, h.Name, h.IsPrefab ? "prefab" : h.IsAvatar ? "avatar" : null,
                h.Orphans ? "Rows on meshes the transfer does not write now (excluded, or gone): kept, not used."
                    : $"{h.Meshes.Count} target {(h.Meshes.Count == 1 ? "mesh" : "meshes")}", h.Orphans);

            if (!h.Orphans && !_fromScene && BaviGui.RowAddButton(add, "Make a shape active on this outfit's meshes")) ShowTargetAdd(add, h, rows, transferred);
            if (BaviGui.RowMenuButton(menu))
            {
                var meshes = new List<SkinnedMeshRenderer>(h.Meshes);
                var m = new GenericMenu();
                if (h.Rows.Count > 0 && !_fromScene)
                    m.AddItem(new GUIContent("Clear"), false, () => _later(((s, t) => t.RemoveAll(x => x == null || meshes.Contains(x.Renderer)))));
                else m.AddDisabledItem(new GUIContent(_fromScene ? "Clear (Auto: the rows come from the scene)" : "Clear"));
                if (h.Top != null) m.AddItem(new GUIContent("Select in Hierarchy"), false, () =>
                {
                    Selection.activeTransform = h.Top;
                    EditorGUIUtility.PingObject(h.Top.gameObject);
                });
                if (splitOff != null && !h.Orphans)
                {
                    m.AddSeparator(string.Empty);
                    string outfit = h.Name;
                    m.AddItem(new GUIContent("Split Off Into Its Own Group"), false, () => splitOff(outfit, meshes));
                }
                m.ShowAsContext();
            }
        }

        bool DrawTargetRow(Rect r, int line, Heading h, Folded f, List<TargetShapeActivation> rows)
        {
            if (_fromScene)
            {
                // Read from the scene: "from the source" for a source row on this outfit's meshes, else the meshes it is on.
                SkinnedMeshRenderer first = f.Rows.Count > 0 && f.Rows[0] < rows.Count ? rows[f.Rows[0]]?.Renderer : null;
                string extra = f.Synced ? "from the source" : $"{f.Rows.Count} of {Mathf.Max(f.Have, f.Rows.Count)}";
                if (f.Synced) DrawSceneRow(r, null, f.Name, f.Weight, extra, 4f);
                else DrawSceneRow(r, first, f.Name, f.Weight, extra, 4f);
                return false;
            }
            BaviGui.DrawRowBackground(r, false);
            var row = new RowCutter(new Rect(r.x + 4f, r.y, r.width - 8f, r.height));
            Rect arrow = row.Left(12f);
            bool open = _open.Contains(f.Key);
            if (!h.Orphans && !f.Synced)
            {
                if (Event.current.type == EventType.Repaint)
                    EditorStyles.foldout.Draw(BaviGui.Middle(arrow, 13f), GUIContent.none, false, false, open, false);
                if (Event.current.type == EventType.MouseDown && arrow.Contains(Event.current.mousePosition))
                {
                    if (!_open.Remove(f.Key)) _open.Add(f.Key);
                    Event.current.Use();
                }
            }
            row.Left(4f);
            Rect menu = row.Right(18f);
            Rect remove = row.Right(18f);
            row.Right(4f);
            string count = h.Orphans ? MeshNames(rows, f)
                : f.Synced ? (f.Rows.Count == 1 ? "from the source" : $"from the source · {f.Rows.Count}")
                : $"{f.Rows.Count} of {Mathf.Max(f.Have, f.Rows.Count)}";
            Rect countRect = row.Right(Mathf.Min(BaviGui.Fit(BaviGui.DimMiniRightStyle, count, 6f), row.Width * 0.3f));
            Rect slider = row.Right(Mathf.Clamp(row.Width * 0.42f, 90f, 200f));
            row.Right(4f);
            BaviGui.FittedLabel(BaviGui.Middle(row.Rest, BaviGui.LineHeight), f.Name ?? string.Empty,
                h.Orphans || f.Synced ? BaviGui.DimLabelStyle : BaviGui.RowNameStyle, f.Name);
            BaviGui.FittedLabel(BaviGui.Middle(countRect, BaviGui.LineHeight), count, BaviGui.DimMiniRightStyle,
                h.Orphans ? null : f.Synced ? "Inherited from the source at its current weight. Use ⋮ ▸ Set Here or Keep Off Here to override it."
                    : "The meshes it is on, of this outfit's target meshes that have the shape. ▸ shows them.");

            bool changed = false;
            using (new EditorGUI.DisabledScope(h.Orphans || f.Synced))
            {
                EditorGUI.BeginChangeCheck();
                float weight = _sliders[line].Draw(BaviGui.Middle(slider, BaviGui.LineHeight), f.Weight, 0f, 100f);
                if (EditorGUI.EndChangeCheck() && !Mathf.Approximately(weight, f.Weight))
                {
                    float w = Mathf.Clamp(weight, 0f, 100f);
                    foreach (int i in f.Rows) if (i < rows.Count && rows[i] != null) rows[i].Weight = w;
                    f.Weight = Mathf.Round(w * 100f) / 100f;   // the held line shows the new weight until it is rebuilt
                    // The folded row keeps its open state under its new weight.
                    if (_open.Remove(f.Key)) _open.Add(f.Key.Substring(0, f.Key.LastIndexOf('|') + 1) + (Mathf.Round(w * 100f) / 100f));
                    changed = true;
                }
            }
            var members = new List<(SkinnedMeshRenderer renderer, string name)>();
            foreach (int i in f.Rows) if (i < rows.Count && rows[i] != null) members.Add((rows[i].Renderer, rows[i].Name));
            if (f.Synced)
            {
                // From the source: no ✕ (its row is the source's); ⋮ makes it a row of its own here.
                if (BaviGui.RowMenuButton(menu))
                {
                    var m = new GenericMenu();
                    float at = f.Weight;
                    m.AddItem(new GUIContent("Set Here"), false, () => _later(((s, t) => { foreach (var x in members) SetTarget(t, x.renderer, x.name, at); })));
                    m.AddItem(new GUIContent("Keep Off Here"), false, () => _later(((s, t) => { foreach (var x in members) SetTarget(t, x.renderer, x.name, 0f); })));
                    m.ShowAsContext();
                }
                return changed;
            }
            if (BaviGui.RowRemoveButton(remove, "Back to 0 on these meshes")) _later(((s, t) => RemoveTargets(t, members)));
            if (BaviGui.RowMenuButton(menu))
            {
                var m = new GenericMenu();
                if (!h.Orphans)
                {
                    m.AddItem(new GUIContent("Set to 100"), false, () => _later(((s, t) => { foreach (var x in members) SetTarget(t, x.renderer, x.name, 100f); })));
                    m.AddItem(new GUIContent("Set to the Scene's Value Now"), false, () => _later(((s, t) =>
                    {
                        foreach (var x in members)
                        {
                            Mesh mesh = x.renderer != null ? x.renderer.sharedMesh : null;
                            int at = mesh != null ? mesh.GetBlendShapeIndex(x.name) : -1;
                            if (at >= 0) SetTarget(t, x.renderer, x.name, SceneShapes.Weight(x.renderer, at));
                        }
                    })));
                    m.AddItem(new GUIContent("Select the Meshes"), false, () =>
                    {
                        var objects = new List<Object>();
                        foreach (var x in members) if (x.renderer != null) objects.Add(x.renderer.gameObject);
                        Selection.objects = objects.ToArray();
                    });
                    m.AddSeparator(string.Empty);
                }
                m.AddItem(new GUIContent("Remove"), false, () => _later(((s, t) => RemoveTargets(t, members))));
                m.ShowAsContext();
            }
            return changed;
        }

        static string MeshNames(List<TargetShapeActivation> rows, Folded f)
        {
            var names = new List<string>();
            foreach (int i in f.Rows)
                if (i < rows.Count && rows[i] != null) names.Add(rows[i].Renderer != null ? rows[i].Renderer.name : "missing mesh");
            return string.Join(", ", names);
        }

        void DrawMesh(Rect r, Line line, List<TargetShapeActivation> rows)
        {
            BaviGui.DrawRowBackground(r, false);
            var row = new RowCutter(new Rect(r.x + 34f, r.y, r.width - 38f, r.height));
            SkinnedMeshRenderer m = line.Mesh;
            Folded f = line.Row;
            bool on = rows.Exists(x => x != null && x.Renderer == m && x.Name == f.Name && Mathf.Approximately(Mathf.Round(x.Weight * 100f) / 100f, f.Weight));
            bool other = !on && rows.Exists(x => x != null && x.Renderer == m && x.Name == f.Name);
            if (other)
            {
                string note = "another weight";
                BaviGui.FittedLabel(BaviGui.Middle(row.Right(BaviGui.Fit(BaviGui.DimMiniRightStyle, note, 4f)), BaviGui.LineHeight), note, BaviGui.DimMiniRightStyle);
            }
            bool now = FixedList.ToggleRow(new Rect(row.Rest.x - 4f, r.y, row.Rest.width + 4f, r.height), on, m != null ? m.name : "missing mesh");
            if (now == on) return;
            string name = f.Name;
            float weight = f.Weight;
            _later(((s, t) =>
            {
                if (now) SetTarget(t, m, name, weight);
                else t.RemoveAll(x => x != null && x.Renderer == m && x.Name == name);
            }));
        }

        // ── Menus ──

        void ShowSourceAdd(Rect under, SkinnedMeshRenderer source, List<BlendShapeActivation> rows)
        {
            Mesh mesh = source != null ? source.sharedMesh : null;
            var active = new HashSet<string>();
            foreach (BlendShapeActivation a in rows) active.Add(a.Name);
            var menu = new GenericMenu();
            int count = mesh != null ? mesh.blendShapeCount : 0;
            bool bySection = count > 40;
            int listed = 0;
            for (int i = 0; i < count; i++)
            {
                string name = mesh.GetBlendShapeName(i);
                if (ShrinkShapes.Ignored(mesh, name)) continue;
                string section = bySection ? ShrinkShapes.SectionOf(mesh, i) : null;
                var item = new GUIContent((section != null ? ObjectRowMenus.MenuSafe(section) + "/" : string.Empty) + ObjectRowMenus.MenuSafe(name));
                listed++;
                if (active.Contains(name)) menu.AddDisabledItem(item, true);
                else menu.AddItem(item, false, () => _later(((s, t) => SetSource(s, name, 100f))));
            }
            if (listed == 0) menu.AddDisabledItem(new GUIContent(count == 0 ? "The source has no blendshapes" : "Only shrink keys: never on"));
            menu.DropDown(under);
        }

        void ShowTargetAdd(Rect under, Heading h, List<TargetShapeActivation> rows, ICollection<string> transferred)
        {
            // Every name on the heading's meshes, with the meshes that have it, most meshes first.
            var byName = new Dictionary<string, List<SkinnedMeshRenderer>>();
            var order = new List<string>();
            var sectionOf = new Dictionary<string, string>();
            int longest = 0;
            foreach (SkinnedMeshRenderer m in h.Meshes)
            {
                Mesh mesh = m != null ? m.sharedMesh : null;
                if (mesh == null) continue;
                longest = Mathf.Max(longest, mesh.blendShapeCount);
                for (int i = 0; i < mesh.blendShapeCount; i++)
                {
                    string name = mesh.GetBlendShapeName(i);
                    if (ShrinkShapes.Ignored(mesh, name)) continue;
                    if (!byName.TryGetValue(name, out var list)) { byName[name] = list = new List<SkinnedMeshRenderer>(); order.Add(name); sectionOf[name] = ShrinkShapes.SectionOf(mesh, i); }
                    if (!list.Contains(m)) list.Add(m);
                }
            }
            var firstAt = new Dictionary<string, int>();
            for (int i = 0; i < order.Count; i++) firstAt[order[i]] = i;
            // Most meshes first, then the meshes' own order (a review: IndexOf on the list being sorted is not stable).
            order.Sort((a, b) =>
            {
                int byCount = byName[b].Count.CompareTo(byName[a].Count);
                return byCount != 0 ? byCount : firstAt[a].CompareTo(firstAt[b]);
            });
            bool bySection = order.Count > 40;
            var menu = new GenericMenu();
            if (order.Count == 0) menu.AddDisabledItem(new GUIContent("These meshes have no blendshapes"));
            foreach (string name in order)
            {
                List<SkinnedMeshRenderer> meshes = byName[name];
                string section = bySection ? sectionOf[name] : null;
                string label = (section != null ? ObjectRowMenus.MenuSafe(section) + "/" : string.Empty) + ObjectRowMenus.MenuSafe(name) + $" ({meshes.Count})";
                bool all = meshes.TrueForAll(m => rows.Exists(x => x != null && x.Renderer == m && x.Name == name));
                if (transferred != null && transferred.Contains(name))
                    menu.AddDisabledItem(new GUIContent(label + " — ticked in Shapes"));
                else if (all) menu.AddDisabledItem(new GUIContent(label), true);
                else menu.AddItem(new GUIContent(label), false, () => _later(((s, t) =>
                {
                    foreach (SkinnedMeshRenderer m in meshes)
                        if (!t.Exists(x => x != null && x.Renderer == m && x.Name == name)) t.Add(new TargetShapeActivation(m, name, 100f));
                })));
            }
            menu.DropDown(under);
        }

        // ── Changes ──

        static void SetSource(List<BlendShapeActivation> rows, string name, float weight)
        {
            weight = Mathf.Clamp(weight, 0f, 100f);
            BlendShapeActivation a = rows.Find(x => x.Name == name);
            if (a != null) a.Weight = weight;
            else rows.Add(new BlendShapeActivation(name, weight));
        }

        static void SetTarget(List<TargetShapeActivation> rows, SkinnedMeshRenderer renderer, string name, float weight)
        {
            if (renderer == null) return;
            weight = Mathf.Clamp(weight, 0f, 100f);
            TargetShapeActivation row = rows.Find(x => x != null && x.Renderer == renderer && x.Name == name);
            if (row != null) row.Weight = weight;
            else rows.Add(new TargetShapeActivation(renderer, name, weight));
        }

        static void RemoveTargets(List<TargetShapeActivation> rows, List<(SkinnedMeshRenderer renderer, string name)> members)
        {
            rows.RemoveAll(x => x == null || members.Exists(m => m.renderer == x.Renderer && m.name == x.Name));
        }

        // ── Serialized arrays (the component's group) ──

        /// <summary>
        /// A <c>later</c> for a group's two arrays (<paramref name="source"/>: { name, weight }; <paramref name="targets"/>:
        /// { renderer, name, weight }): reads them again on their object after the GUI pass, changes them and applies them
        /// (with Undo on a component).
        /// </summary>
        public static Action<Change> LaterFor(SerializedProperty source, SerializedProperty targets)
        {
            Object target = source.serializedObject.targetObject;
            string sourcePath = source.propertyPath, targetsPath = targets.propertyPath;
            return change =>
            {
                if (target == null) return;
                var so = new SerializedObject(target);
                SerializedProperty s = so.FindProperty(sourcePath), t = so.FindProperty(targetsPath);
                if (s == null || t == null) return;
                List<BlendShapeActivation> sourceList = ReadSource(s);
                List<TargetShapeActivation> targetList = ReadTargets(t);
                change(sourceList, targetList);
                WriteSource(s, sourceList);
                WriteTargets(t, targetList);
                if (target is EditorWindow) so.ApplyModifiedPropertiesWithoutUndo();
                else so.ApplyModifiedProperties();
                InternalEditorUtility.RepaintAllViews();
            };
        }

        /// <summary>A serialized array of { name, weight } (a group's heldShapes) as a list.</summary>
        public static List<BlendShapeActivation> ReadSource(SerializedProperty array)
        {
            var list = new List<BlendShapeActivation>(array != null ? array.arraySize : 0);
            for (int i = 0; array != null && i < array.arraySize; i++)
            {
                SerializedProperty e = array.GetArrayElementAtIndex(i);
                list.Add(new BlendShapeActivation(e.FindPropertyRelative("name").stringValue, e.FindPropertyRelative("weight").floatValue));
            }
            return list;
        }

        /// <summary>Writes <paramref name="list"/> into a serialized array of { name, weight }.</summary>
        public static void WriteSource(SerializedProperty array, List<BlendShapeActivation> list)
        {
            if (array == null) return;
            array.arraySize = list.Count;
            for (int i = 0; i < list.Count; i++)
            {
                SerializedProperty e = array.GetArrayElementAtIndex(i);
                e.FindPropertyRelative("name").stringValue = list[i].Name ?? string.Empty;
                e.FindPropertyRelative("weight").floatValue = list[i].Weight;
            }
        }

        public static List<TargetShapeActivation> ReadTargets(SerializedProperty array)
        {
            var list = new List<TargetShapeActivation>(array != null ? array.arraySize : 0);
            for (int i = 0; array != null && i < array.arraySize; i++)
            {
                SerializedProperty e = array.GetArrayElementAtIndex(i);
                list.Add(new TargetShapeActivation(e.FindPropertyRelative("renderer").objectReferenceValue as SkinnedMeshRenderer,
                    e.FindPropertyRelative("name").stringValue, e.FindPropertyRelative("weight").floatValue));
            }
            return list;
        }

        public static void WriteTargets(SerializedProperty array, List<TargetShapeActivation> list)
        {
            if (array == null) return;
            array.arraySize = list.Count;
            for (int i = 0; i < list.Count; i++)
            {
                SerializedProperty e = array.GetArrayElementAtIndex(i);
                e.FindPropertyRelative("renderer").objectReferenceValue = list[i].Renderer;
                e.FindPropertyRelative("name").stringValue = list[i].Name ?? string.Empty;
                e.FindPropertyRelative("weight").floatValue = list[i].Weight;
            }
        }
    }
}
