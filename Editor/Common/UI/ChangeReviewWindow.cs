using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE REVIEW BEFORE A TOOL CHANGES MESHES (2.1.0: the component's Apply All Groups Now; Restore to original next,
    /// page 46). Copy to Component's look, the setup the owner picked (page 37): a utility window of cards over the run bar.
    ///
    ///     ┌ Meshes ─────────────────────────────────────┐
    ///     │ ▸ Hoodie Outfit [prefab]  12 meshes, 3 shapes each ⋮ │   folded: one line for the outfit (a long list)
    ///     │ ▾ Avatar  [avatar]               2 meshes ⋮ │   the outfit line, as the mesh picker's (OutfitHeadings)
    ///     │    Shirt                       3 shapes   ⋮ │   a count with its noun; its tooltip names the shapes
    ///     │    Hat              [reverted]            ⋮ │   a one-word grey state
    ///     └─────────────────────────────────────────────┘
    ///     Writes new versions of 1 mesh; reverts Hat.   [Cancel] [Apply]   the run bar (BaviGui.RunBar)
    ///
    /// | Rule | Why |
    /// |---|---|
    /// | Not modal; tooltips, no hint line | Copy to Component is a utility window; a modal window shows no tooltips, which is all the old hint line was for |
    /// | Built again on focus, Undo, a Hierarchy change and any edit (<c>Rebuild</c>; <see cref="ObjectChangeEvents"/>) | The review never shows a stale plan (Copy to Component rebuilds too); not on every repaint |
    /// | A mesh that stops the work says so in its row, in the warning colour, and is listed first; a mesh the work writes nothing for is dimmed | The Targets box marks a problem row the same way |
    /// | The bar says what the button does, or in the warning colour why it cannot | Copy to Component's bar; no heading sentence, no "nothing written yet" |
    /// | As high as what it draws | The run bar under the last card, no empty band |
    /// | A long list (over 8 meshes) opens folded: one line per outfit with how many meshes and shapes; an outfit with a mesh that stops the work or is reverted opens | The owner: a long list needs "collapsing or some sort of compaction"; the mesh picker folds its outfits the same way |
    /// | With ticks (Restore to Original, Docs/46): a tick on each row the work can change and on each outfit's line (mixed while some are ticked); the user's ticks survive a rebuild; the button acts on the ticked rows | The owner: "an option for the user to select to turn off which ones to restore"; a rebuild must not undo a choice |
    /// </summary>
    public sealed class ChangeReviewWindow : EditorWindow
    {
        ChangeReview _review;
        Func<ChangeReview> _rebuild;
        Action _confirm;
        Action<List<Renderer>> _confirmTicked;
        // The user's ticks, by renderer: kept when the review is built again (a rebuild must not undo a choice).
        readonly Dictionary<Renderer, bool> _ticked = new Dictionary<Renderer, bool>();
        Vector2 _scroll;
        FixedList _list;
        readonly OutfitHeadings _outfits = new OutfitHeadings();
        // The outfits folded or opened by hand, by heading key; the others follow the default (folded in a long list).
        readonly Dictionary<string, bool> _foldedByHand = new Dictionary<string, bool>();
        int _fittedLines = -1;

        /// <summary>Where <see cref="Show"/> put the window (a batch editor has no screen and keeps every window at 0,0).</summary>
        internal Rect OpenedAt { get; private set; }

        /// <summary>A long list: its outfits start folded.</summary>
        public const int LongList = 8;

        const float Bar = 30f;
        static GUIStyle _page;
        static GUIStyle PageStyle => _page ??= new GUIStyle { padding = new RectOffset(6, 6, 6, 2) };

        /// <summary>
        /// Show the review (one at a time). <paramref name="rebuild"/> makes it again when the scene may have changed;
        /// <paramref name="confirm"/> runs after the window has closed, outside its GUI pass.
        /// </summary>
        public static ChangeReviewWindow Show(ChangeReview review, Func<ChangeReview> rebuild, Action confirm) =>
            Open(review, rebuild, confirm, null);

        /// <summary>
        /// Show a review with ticks (<see cref="ChangeReview.Ticks"/>): <paramref name="confirm"/> gets the ticked rows'
        /// renderers, after the window has closed.
        /// </summary>
        public static ChangeReviewWindow ShowTicked(ChangeReview review, Func<ChangeReview> rebuild, Action<List<Renderer>> confirm) =>
            Open(review, rebuild, null, confirm);

        static ChangeReviewWindow Open(ChangeReview review, Func<ChangeReview> rebuild, Action confirm, Action<List<Renderer>> confirmTicked)
        {
            foreach (ChangeReviewWindow open in Resources.FindObjectsOfTypeAll<ChangeReviewWindow>()) open.Close();
            var window = CreateInstance<ChangeReviewWindow>();
            window._review = review;
            window._rebuild = rebuild;
            window._confirm = confirm;
            window._confirmTicked = confirmTicked;
            window.titleContent = new GUIContent(review.WindowTitle);
            window.minSize = new Vector2(420f, 140f);
            // Centred on the editor (2.1.0, the owner: it opened in the screen's top-left corner); FitToContent then grows it
            // about its centre.
            window.OpenedAt = WindowPlacement.ShowUtilityCentred(window, new Vector2(480f, 240f));
            return window;
        }

        void OnEnable()
        {
            Undo.undoRedoPerformed += Rebuild;
            EditorApplication.hierarchyChanged += Rebuild;
            ObjectChangeEvents.changesPublished += OnChanges;
        }

        void OnDisable()
        {
            Undo.undoRedoPerformed -= Rebuild;
            EditorApplication.hierarchyChanged -= Rebuild;
            ObjectChangeEvents.changesPublished -= OnChanges;
        }

        void OnChanges(ref ObjectChangeEventStream stream) => Rebuild();

        void OnFocus() => Rebuild();

        void Rebuild()
        {
            if (_rebuild == null) return;
            ChangeReview fresh = _rebuild();
            if (fresh == null) { Close(); return; }
            _review = fresh;
            Repaint();
        }

        void OnGUI()
        {
            if (_review == null) { Close(); return; }
            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = BaviGui.LabelColumnWidth();
            BaviGui.ResetRows("ChangeReview");
            try
            {
                GUILayout.BeginArea(new Rect(0f, 0f, position.width, Mathf.Max(0f, position.height - Bar)));
                _scroll = EditorGUILayout.BeginScrollView(_scroll);
                EditorGUILayout.BeginVertical(PageStyle);
                BaviGui.BeginFixedSection(_review.ListTitle);
                DrawList();
                BaviGui.EndSection(true);
                EditorGUILayout.EndVertical();
                if (Event.current.type == EventType.Repaint) FitToContent(GUILayoutUtility.GetLastRect().height, VisibleLines());
                EditorGUILayout.EndScrollView();
                GUILayout.EndArea();
                DrawBar(new Rect(0f, position.height - Bar, position.width, Bar));
            }
            finally
            {
                EditorGUIUtility.labelWidth = labelWidth;
            }
        }

        void DrawList()
        {
            _list ??= new FixedList("BaviGeometry.ChangeReview.ListLimit", 8);
            _list.EmptyText = _review.EmptyText ?? "No mesh is changed.";
            List<ChangeReview.Row> rows = _review.Rows;
            _list.Searchable = rows.Count > 8;
            _outfits.Refresh(_review.Avatar, null);
            _list.HeadingOf = i => _outfits.Of(rows[i].Renderer).Key;
            _list.HeadingClosed = key => Folded(key, rows);
            _list.DrawHeading = (r, key, mine) =>
            {
                OutfitHeadings.Heading outfit = _outfits.ByKey(key);
                bool folded = Folded(key, rows);
                RowCutter line = OutfitHeadings.Line(r);
                if (OutfitHeadings.FoldArrow(ref line, !folded)) _foldedByHand[key] = !folded;
                if (_review.Ticks) OutfitTick(ref line, mine, rows);
                Rect menu = line.Right(18f);
                line.Right(2f);
                string summary = Summary(mine, rows, folded, out string tip);
                Rect count = line.Right(Mathf.Min(BaviGui.Fit(BaviGui.DimMiniRightStyle, summary, 4f), line.Width * 0.5f));
                OutfitHeadings.Name(ref line, outfit.Name, outfit.Badge, null);
                BaviGui.FittedLabel(BaviGui.Middle(count, BaviGui.LineHeight), summary, BaviGui.DimMiniRightStyle, tip);
                if (BaviGui.RowMenuButton(menu))
                {
                    var m = new GenericMenu();
                    if (outfit.Top != null) m.AddItem(new GUIContent("Select in Hierarchy"), false, () => OutfitHeadings.SelectInHierarchy(outfit));
                    else m.AddDisabledItem(new GUIContent("Select in Hierarchy"));
                    m.ShowAsContext();
                }
            };
            _list.Draw(rows.Count,
                (i, text) => rows[i].Renderer != null && rows[i].Renderer.name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0,
                (r, i) => DrawRow(r, rows[i]));
        }

        // ── Ticks (Restore to Original) ──

        bool IsTicked(ChangeReview.Row row) =>
            row.Tickable && row.Renderer != null && (_ticked.TryGetValue(row.Renderer, out bool on) ? on : row.StartsTicked);

        List<ChangeReview.Row> TickedRows()
        {
            var ticked = new List<ChangeReview.Row>();
            foreach (ChangeReview.Row row in _review.Rows) if (IsTicked(row)) ticked.Add(row);
            return ticked;
        }

        void SetTicks(IEnumerable<ChangeReview.Row> rows, bool on)
        {
            foreach (ChangeReview.Row row in rows) if (row.Tickable && row.Renderer != null) _ticked[row.Renderer] = on;
            Repaint();
        }

        /// <summary>An outfit line's tick: all its rows that can be ticked (mixed while some are), as the Targets list's.</summary>
        void OutfitTick(ref RowCutter line, List<int> mine, List<ChangeReview.Row> rows)
        {
            Rect tick = line.Left(16f);
            line.Left(2f);
            int usable = 0, ticked = 0;
            foreach (int i in mine)
            {
                if (!rows[i].Tickable) continue;
                usable++;
                if (IsTicked(rows[i])) ticked++;
            }
            using (new EditorGUI.DisabledScope(usable == 0))
            {
                bool mixed = EditorGUI.showMixedValue;
                EditorGUI.showMixedValue = ticked > 0 && ticked < usable;
                bool all = usable > 0 && ticked == usable;
                bool on = EditorGUI.Toggle(BaviGui.Middle(tick, 16f), all);   // EditorGUI's toggle: GUI.Toggle ignores showMixedValue
                EditorGUI.showMixedValue = mixed;
                if (on != all)
                {
                    var outfitRows = new List<ChangeReview.Row>();
                    foreach (int i in mine) outfitRows.Add(rows[i]);
                    SetTicks(outfitRows, ticked < usable);
                }
            }
        }

        /// <summary>A ticked review's row ⋮ (the ⋮ every ticked mesh list has, 2.0.98).</summary>
        void ShowTickMenu(ChangeReview.Row row)
        {
            var menu = new GenericMenu();
            Renderer renderer = row.Renderer;
            if (renderer != null)
                menu.AddItem(new GUIContent("Select in Hierarchy"), false, () =>
                {
                    if (renderer == null) return;
                    Selection.activeGameObject = renderer.gameObject;
                    EditorGUIUtility.PingObject(renderer.gameObject);
                });
            else menu.AddDisabledItem(new GUIContent("Select in Hierarchy"));
            if (row.Original != null) menu.AddItem(new GUIContent("Show Original Mesh"), false, () => EditorGUIUtility.PingObject(row.Original));
            else menu.AddDisabledItem(new GUIContent("Show Original Mesh"));
            menu.AddSeparator(string.Empty);
            if (row.Tickable)
                menu.AddItem(new GUIContent("Tick Only This"), false, () =>
                {
                    SetTicks(_review.Rows, false);
                    SetTicks(new[] { row }, true);
                });
            else menu.AddDisabledItem(new GUIContent("Tick Only This"));
            menu.AddItem(new GUIContent("Tick All"), false, () => SetTicks(_review.Rows, true));
            menu.AddItem(new GUIContent("Untick All"), false, () => SetTicks(_review.Rows, false));
            menu.ShowAsContext();
        }

        /// <summary>
        /// Folded: as the owner or the user left it; else folded in a long list, unless one of its meshes stops the work or is
        /// reverted (what needs a look is never folded away by default).
        /// </summary>
        bool Folded(string key, List<ChangeReview.Row> rows)
        {
            if (_foldedByHand.TryGetValue(key, out bool byHand)) return byHand;
            if (rows.Count <= LongList) return false;
            // With ticks (Restore) a grey badge is only a state ("new mesh", "joined"), common after a Separate or a Join: an
            // outfit stays open for a problem or a warning badge ("mask") only (a critic, 2.1.0).
            foreach (ChangeReview.Row row in rows)
                if (_outfits.Of(row.Renderer).Key == key
                    && (!string.IsNullOrEmpty(row.Problem) || (!string.IsNullOrEmpty(row.Badge) && (!_review.Ticks || row.BadgeIsWarning)))) return false;
            return true;
        }

        /// <summary>
        /// The outfit line's grey words: "12 meshes"; folded also what they get ("12 meshes, 3 shapes each", "12 meshes, 1 to 5
        /// shapes"), the tooltip naming the shapes when every mesh gets the same.
        /// </summary>
        static string Summary(List<int> mine, List<ChangeReview.Row> rows, bool folded, out string tip)
        {
            string meshes = $"{mine.Count} {(mine.Count == 1 ? "mesh" : "meshes")}";
            tip = meshes + " of this outfit";
            if (!folded) return meshes;
            int least = int.MaxValue, most = -1;
            string sameTip = null;
            bool same = true;
            foreach (int i in mine)
            {
                ChangeReview.Row row = rows[i];
                if (row.Shapes < 0) continue;
                least = Mathf.Min(least, row.Shapes);
                most = Mathf.Max(most, row.Shapes);
                if (sameTip == null) sameTip = row.CountTooltip;
                else if (sameTip != row.CountTooltip) same = false;
            }
            if (most < 0) return meshes;
            tip = same && sameTip != null ? sameTip : "Open to see what each mesh gets.";
            string noun = most == 1 ? "shape" : "shapes";
            return mine.Count == 1 ? $"{meshes}, {most} {noun}"
                : least == most ? $"{meshes}, {most} {noun} each" : $"{meshes}, {least} to {most} shapes";
        }

        /// <summary>A mesh row as the mesh picker and the Targets list draw one: under its outfit's name, the count grey at the right, its ⋮.</summary>
        void DrawRow(Rect r, ChangeReview.Row row)
        {
            BaviGui.DrawRowBackground(r, false);
            // Under its outfit's name, past the fold arrow, as the mesh picker indents its meshes. With ticks the row's tick
            // stands right under the outfit's (a critic: 4 px apart read as a slip).
            float indent = _review.Ticks ? 26f : 30f;
            var cut = new RowCutter(new Rect(r.x + indent, r.y, r.width - indent - 4f, r.height));
            if (_review.Ticks)
            {
                // A tick on each row that can be changed; the others keep the space, so the names line up.
                Rect tick = cut.Left(16f);
                cut.Left(2f);
                if (row.Tickable)
                {
                    bool was = IsTicked(row);
                    bool on = GUI.Toggle(BaviGui.Middle(tick, 16f), was, new GUIContent(string.Empty, "Ticked: " + _review.Confirm.text + " changes this mesh"));
                    if (on != was) SetTicks(new[] { row }, on);
                }
            }
            Rect menu = cut.Right(18f);
            cut.Right(2f);
            if (!string.IsNullOrEmpty(row.Problem))
            {
                Rect problem = cut.Right(Mathf.Min(BaviGui.Fit(BaviGui.DimMiniRightStyle, row.Problem, 2f), cut.Width * 0.55f));
                BaviGui.FittedLabel(BaviGui.Middle(problem, BaviGui.LineHeight), row.Problem,
                    BaviGui.Tinted(BaviGui.DimMiniRightStyle, BaviGui.WarningText), row.ProblemTooltip);
            }
            else if (!string.IsNullOrEmpty(row.Count))
            {
                Rect count = cut.Right(Mathf.Min(BaviGui.Fit(BaviGui.DimMiniRightStyle, row.Count, 2f), cut.Width * 0.45f));
                BaviGui.FittedLabel(BaviGui.Middle(count, BaviGui.LineHeight), row.Count, BaviGui.DimMiniRightStyle, row.CountTooltip);
            }
            if (!string.IsNullOrEmpty(row.Badge))
            {
                Rect badge = cut.Right(BaviGui.PillBadgeWidth(row.Badge));
                if (row.BadgeIsWarning) BaviGui.PillBadge(badge, row.Badge, BaviGui.WarningText);
                else BaviGui.PillBadge(badge, row.Badge);
                GUI.Label(badge, new GUIContent(string.Empty, row.BadgeTooltip));
            }
            string name = row.Renderer != null ? row.Renderer.name : "(missing)";
            BaviGui.FittedLabel(BaviGui.Middle(cut.Rest, BaviGui.LineHeight), name, row.Dimmed ? DimNameStyle : BaviGui.RowNameStyle,
                row.Dimmed ? name + ": " + row.CountTooltip : row.NameTooltip ?? name);
            if (BaviGui.RowMenuButton(menu))
            {
                if (_review.Ticks) ShowTickMenu(row);
                else ObjectRowMenus.ShowWrittenMesh(row.Renderer, OriginalMesh.MeshOf(row.Renderer), null);
            }
        }

        static GUIStyle _dimName;
        static GUIStyle DimNameStyle => _dimName ??= new GUIStyle(BaviGui.RowNameStyle) { normal = { textColor = BaviGui.DimText } };

        /// <summary>The outfit lines and the rows of the open outfits.</summary>
        int VisibleLines()
        {
            var seen = new HashSet<string>();
            int lines = 0;
            foreach (ChangeReview.Row row in _review.Rows)
            {
                string key = _outfits.Of(row.Renderer).Key;
                if (seen.Add(key)) lines++;
                if (!Folded(key, _review.Rows)) lines++;
            }
            return lines;
        }

        void DrawBar(Rect bar)
        {
            string blocker = _review.Blocker, status = _review.Status;
            bool warning = _review.StatusIsWarning;
            List<ChangeReview.Row> ticked = null;
            if (_review.Ticks && blocker == null)
            {
                ticked = TickedRows();
                if (ticked.Count == 0) blocker = _review.NothingTicked;
                else if (_review.TickedStatus != null) (status, warning) = _review.TickedStatus(ticked);
            }
            bool can = blocker == null;
            int clicked = BaviGui.RunBar(bar, null, false, new[] { new GUIContent("Cancel"), _review.Confirm }, new[] { true, can }, 1,
                blocker ?? status, can && !warning ? BaviGui.StatusKind.Waiting : BaviGui.StatusKind.Warning, out _,
                can ? _review.StatusTooltip : null);
            if (clicked == 0)
            {
                Close();
                GUIUtility.ExitGUI();
            }
            else if (clicked == 1 && can)
            {
                Action work = _confirm;
                _confirm = null;
                Action<List<Renderer>> workTicked = _confirmTicked;
                _confirmTicked = null;
                var renderers = new List<Renderer>();
                if (ticked != null) foreach (ChangeReview.Row row in ticked) renderers.Add(row.Renderer);
                Close();
                if (work != null) EditorApplication.delayCall += () => work();
                if (workTicked != null) EditorApplication.delayCall += () => workTicked(renderers);
                GUIUtility.ExitGUI();
            }
        }

        /// <summary>
        /// The window as high as its card and the bar, fitted again when the lines shown change (a row, a fold): the run bar
        /// sits under the last row, as in Copy to Component, with no empty band.
        /// </summary>
        void FitToContent(float content, int lines)
        {
            if (_fittedLines == lines || content <= 1f) return;
            _fittedLines = lines;
            float height = Mathf.Clamp(Mathf.Ceil(content + Bar + 4f), 140f, 640f);
            Rect p = position;
            if (Mathf.Abs(p.height - height) >= 2f) position = WindowPlacement.Resize(p, height);   // about its centre: it stays centred
        }
    }
}
