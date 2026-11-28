using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.Shapes;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.UI
{
    /// <summary>Outcome of a <see cref="SaveChangesDialog"/> interaction.</summary>
    public enum SaveChangesChoice
    {
        Cancel,
        Save,
        DiscardAll
    }

    /// <summary>What the user chose. Everything is kept unless listed here as reverted.</summary>
    public class SaveChangesResult
    {
        public SaveChangesChoice Choice = SaveChangesChoice.Cancel;

        /// <summary>
        /// Shapes whose row was unticked: restored to the baseline (or dropped when new).
        /// Ids are local to one document, so this set only means anything alongside a single
        /// owner's rows. The batch path narrows <see cref="RevertedOwnerShapes"/> into it.
        /// </summary>
        public HashSet<ShapeId> RevertedShapes = new HashSet<ShapeId>();

        /// <summary>
        /// Owner-qualified form of <see cref="RevertedShapes"/>. Two meshes number their
        /// channels independently from 1, so matching a bare id against another owner's rows
        /// reverts a shape the user asked to keep.
        /// </summary>
        public HashSet<OwnerShapeReference> RevertedOwnerShapes = new HashSet<OwnerShapeReference>();

        /// <summary>The "Base Mesh" row was unticked: the basis goes back to the baseline.</summary>
        public bool RevertBasis; public HashSet<int> RevertedBasisOwners = new HashSet<int>();

        /// <summary>Save vertex group / weight paint changes at all.</summary>
        public bool SaveVertexGroups;

        /// <summary>Per-item vertex-group changes the user unticked.</summary>
        public HashSet<VertexGroupChange> VertexGroupChangesToRevert = new HashSet<VertexGroupChange>();

        /// <summary>
        /// Shapes added this session that are still empty and were ticked to keep. Everything
        /// else empty and new is dropped, so a plain Tab in and out writes nothing.
        /// </summary>
        public HashSet<ShapeId> KeptEmptyShapes = new HashSet<ShapeId>();

        /// <summary>Owner-qualified form of <see cref="KeptEmptyShapes"/>, as the batch path needs.</summary>
        public HashSet<OwnerShapeReference> KeptEmptyOwnerShapes = new HashSet<OwnerShapeReference>();

        /// <summary>Drop blendshapes the mesh already had whose frames are all zero. Only from this dialog.</summary>
        public bool StripEmptyBlendShapes;

        /// <summary>
        /// Drop every shape that moves none of a new mesh's vertices, from the meshes Separate, Duplicate
        /// and Join made (2.0.93; the owner's one option for new meshes, in place of their rows). On by
        /// default in the dialog; the batch save sets it per mesh, for new meshes only.
        /// </summary>
        public bool StripEmptyOnNewMeshes;

        /// <summary>
        /// Owner ids of the families whose header was unticked: "leave as it was" (Docs/24, the exit
        /// review). Nothing of such a family is written, whatever its rows say, and its renderer
        /// keeps the mesh it had before the session.
        /// </summary>
        public HashSet<int> LeftAsItWas = new HashSet<int>();
    }

    /// <summary>
    /// Modal picker that lists every unsaved change and lets the user untick the ones to
    /// revert. Used by <see cref="MeshEditorSession.RequestExit"/>.
    ///
    /// The layout (2.0.90, the owner: the review "looks kind of plain text and can risk getting
    /// excessively long"): one card per mesh, its header ticked to save it; under it the mesh's
    /// changes in one list of fixed length (shapes, then vertex groups) with a state badge per row,
    /// so fifty changes scroll inside the card instead of stretching the window; the files the save
    /// creates in a folded card; the buttons pinned at the foot. What a tick means is unchanged.
    /// </summary>
    public class SaveChangesDialog : EditorWindow
    {
        List<SaveDialogRow> _rows;
        bool[] _rowSelected;

        bool _hasGroups;
        bool _saveGroups = true;
        List<VertexGroupChange> _vgChanges;
        bool[] _vgSelected;

        bool _stripEmpty;
        bool _stripNew;
        internal const string StripNewPref = "BaviSaveReview_StripEmptyOnNewMeshes";

        // The meshes (Docs/24, the exit review): one family per mesh with something to save, its
        // header ticked to save it, unticked to leave it as it was.
        SaveReview _review;
        bool[] _familyKept;
        bool[] _familyOpen;
        // The Files section, planned for the families ticked now; planned again when a family's tick changes.
        MeshWriteResult _files;
        string _filesFor;
        bool _filesOpen;

        // Each card's list: its rows (shapes, a caption, groups), and its scroll and search.
        List<ChangeItem>[] _items;
        FixedList[] _lists;
        FixedList _fileList;

        // New meshes list no rows (2.0.93): their rows follow the family's existing mesh by name.
        HashSet<int> _newOwners;
        // A card's Details: every Geometry and Scene line, folded under the summary.
        bool[] _detailsOpen;
        FixedList[] _detailLists;
        internal const string DetailListLimitPref = "BaviSaveReview_DetailListLimit";

        /// <summary>One row of a card's change list.</summary>
        struct ChangeItem
        {
            public ChangeKind Kind;
            public int Index;   // into _rows or _vgChanges; unused for the caption and the whole-groups row
        }

        enum ChangeKind { Shape, GroupCaption, Group, AllGroups }

        internal const string ListLimitPref = "BaviSaveReview_ListLimit";
        internal const string FileListLimitPref = "BaviSaveReview_FileListLimit";

        SaveChangesResult _result;
        System.Action<SaveChangesResult> _onClose;

        Vector2 _scroll;

        /// <summary>
        /// Test seam: answers the review in place of the user, with the rows, the group changes and the
        /// Geometry lines it would show. Null shows the dialog. Tests set it and set it back.
        /// </summary>
        internal static System.Func<List<SaveDialogRow>, List<VertexGroupChange>, List<string>, SaveChangesResult> Answer;

        /// <summary>The review the dialog last opened with (its families and Files plan), for tests reading what it showed.</summary>
        internal static SaveReview LastReview { get; private set; }

        public static void Show(
            List<SaveDialogRow> rows,
            bool hasGroupsDirty,
            List<VertexGroupChange> vertexGroupChanges,
            System.Action<SaveChangesResult> onClose)
            => Show(rows, hasGroupsDirty, vertexGroupChanges, onClose, null);

        /// <param name="review">
        /// The meshes and the Files section (Docs/24, the exit review): each family's header and its
        /// Geometry rows, informational, never untickable, because later edits sit on the new
        /// topology; and the files the save would create. Null: neither section.
        /// </param>
        internal static void Show(
            List<SaveDialogRow> rows,
            bool hasGroupsDirty,
            List<VertexGroupChange> vertexGroupChanges,
            System.Action<SaveChangesResult> onClose,
            SaveReview review)
        {
            review ??= new SaveReview();
            LastReview = review;
            if (Answer != null)
            {
                onClose?.Invoke(Answer(rows ?? new List<SaveDialogRow>(), vertexGroupChanges ?? new List<VertexGroupChange>(), review.GeometryLines()));
                return;
            }
            BaviGui.ShowModal(Create(rows, hasGroupsDirty, vertexGroupChanges, onClose, review));
        }

        /// <summary>
        /// The review window, filled, sized and centred, not shown yet: <see cref="Show"/> opens it
        /// modal. Apart so a capture harness can show it without the modal loop.
        /// </summary>
        internal static SaveChangesDialog Create(
            List<SaveDialogRow> rows,
            bool hasGroupsDirty,
            List<VertexGroupChange> vertexGroupChanges,
            System.Action<SaveChangesResult> onClose,
            SaveReview review)
        {
            review ??= new SaveReview();
            var win = CreateInstance<SaveChangesDialog>();
            win._review = review;
            win._familyKept = new bool[review.Families.Count];
            for (int i = 0; i < win._familyKept.Length; i++) win._familyKept[i] = true;
            win._rows = rows ?? new List<SaveDialogRow>();
            win._rowSelected = new bool[win._rows.Count];
            // Everything is kept by default, except a new shape that is still empty.
            for (int i = 0; i < win._rowSelected.Length; i++) win._rowSelected[i] = !win._rows[i].IsEmptyAddition;
            win._hasGroups = hasGroupsDirty;
            win._vgChanges = vertexGroupChanges ?? new List<VertexGroupChange>();
            win._vgSelected = new bool[win._vgChanges.Count];
            for (int i = 0; i < win._vgSelected.Length; i++) win._vgSelected[i] = true;
            win._onClose = onClose;
            win._stripNew = EditorPrefs.GetBool(StripNewPref, true);
            win.BuildCards();

            win.titleContent = new GUIContent("Mesh Editor — Unsaved Changes");
            // Tall enough for every card's header and a few rows; the lists scroll inside their cards.
            float cards = 0f;
            for (int c = 0; c < win._items.Length; c++)
            {
                cards += BaviGui.HeaderHeight + 10f;
                if (win._familyOpen[c]) cards += Mathf.Min(win._items[c].Count, 8) * BaviGui.RowHeight + 40f;
            }
            float files = review.PlanFiles != null && review.Families.Count > 0 ? BaviGui.HeaderHeight + 10f : 0f;
            float h = Mathf.Clamp(cards + files + 150f, 300f, 640f);
            var size = new Vector2(520f, h);
            win.minSize = new Vector2(420f, 300f);
            win.maxSize = new Vector2(900f, 1000f);

            Rect main;
            try { main = EditorGUIUtility.GetMainWindowPosition(); }
            catch { main = new Rect(0, 0, 1600, 900); }
            float cx = main.x + (main.width - size.x) * 0.5f;
            float cy = main.y + (main.height - size.y) * 0.5f;
            win.position = new Rect(cx, cy, size.x, size.y);
            return win;
        }

        /// <summary>
        /// One card per family, its change list from the rows and group changes of its meshes; rows of
        /// no family (a review without families) go to one card of their own.
        /// </summary>
        void BuildCards()
        {
            int families = _review.Families.Count;
            _newOwners = new HashSet<int>();
            foreach (SaveReviewFamily family in _review.Families) _newOwners.UnionWith(family.NewMemberIds);
            bool orphans = false;
            int cardCount = families;
            var cardOf = new System.Func<int, int>(owner =>
            {
                for (int f = 0; f < families; f++)
                    if (_review.Families[f].OwnerId == owner || _review.Families[f].Members.Contains(owner)) return f;
                return -1;
            });
            foreach (SaveDialogRow row in _rows) if (cardOf(row.OwnerId) < 0) orphans = true;
            foreach (VertexGroupChange change in _vgChanges) if (cardOf(change.OwnerId) < 0) orphans = true;
            if (_hasGroups && _vgChanges.Count == 0 && families == 0) orphans = true;
            if (orphans) cardCount++;

            _items = new List<ChangeItem>[cardCount];
            _lists = new FixedList[cardCount];
            _familyOpen = new bool[cardCount];
            _detailsOpen = new bool[cardCount];
            _detailLists = new FixedList[cardCount];
            for (int c = 0; c < cardCount; c++)
            {
                _items[c] = new List<ChangeItem>();
                _lists[c] = new FixedList(ListLimitPref, 8) { NoMatchText = "No change matches the search." };
                _detailLists[c] = new FixedList(DetailListLimitPref, 6) { NoMatchText = "No line matches the search." };
                // Open while there are few meshes; with more, only the first, and each folded card's
                // header says what it holds.
                _familyOpen[c] = cardCount <= 3 || c == 0;
            }
            int CardFor(int owner) { int f = cardOf(owner); return f >= 0 ? f : cardCount - 1; }

            for (int i = 0; i < _rows.Count; i++)
                if (!_newOwners.Contains(_rows[i].OwnerId))
                    _items[CardFor(_rows[i].OwnerId)].Add(new ChangeItem { Kind = ChangeKind.Shape, Index = i });
            var withGroups = new HashSet<int>();
            for (int i = 0; i < _vgChanges.Count; i++)
            {
                if (_newOwners.Contains(_vgChanges[i].OwnerId)) continue;
                int card = CardFor(_vgChanges[i].OwnerId);
                if (withGroups.Add(card)) _items[card].Add(new ChangeItem { Kind = ChangeKind.GroupCaption });
                _items[card].Add(new ChangeItem { Kind = ChangeKind.Group, Index = i });
            }
            // Groups marked changed with no change listed: one row for them all, in the first card.
            if (_hasGroups && _vgChanges.Count == 0 && cardCount > 0)
                _items[0].Add(new ChangeItem { Kind = ChangeKind.AllGroups });
            _fileList = new FixedList(FileListLimitPref, 6) { Searchable = false, EmptyText = "No file is written." };
        }

        // ── Test seams: what the cards hold, and the answer the ticks give ──

        /// <summary>The card a shape row is listed in (a family's index; the last card holds rows of no family).</summary>
        internal int CardOfShapeRow(int row) => CardOf(ChangeKind.Shape, row);

        /// <summary>The card a vertex-group change is listed in.</summary>
        internal int CardOfGroupChange(int change) => CardOf(ChangeKind.Group, change);

        internal int CardCount => _items.Length;

        internal bool IsCardOpen(int card) => _familyOpen[card];

        /// <summary>Tick or untick every change of one card, as its All and None do (the search left empty).</summary>
        internal void SetCard(int card, bool on)
        {
            foreach (ChangeItem item in _items[card])
            {
                switch (item.Kind)
                {
                    case ChangeKind.Shape: _rowSelected[item.Index] = on; break;
                    case ChangeKind.Group: _vgSelected[item.Index] = on; break;
                    case ChangeKind.AllGroups: _saveGroups = on; break;
                }
            }
        }

        /// <summary>Tick or untick a family's header: unticked leaves that mesh as it was.</summary>
        internal void SetFamilyKept(int family, bool kept) => _familyKept[family] = kept;

        /// <summary>Tick or untick one shape row, as a click does.</summary>
        internal void SetRow(int row, bool on) => _rowSelected[row] = on;

        /// <summary>Tick or untick one vertex-group change, as a click does.</summary>
        internal void SetGroupChange(int change, bool on) => _vgSelected[change] = on;

        /// <summary>The result Save Ticked &amp; Exit would give now.</summary>
        internal SaveChangesResult ResultIfSaved() => BuildResult();

        int CardOf(ChangeKind kind, int index)
        {
            for (int c = 0; c < _items.Length; c++)
                foreach (ChangeItem item in _items[c])
                    if (item.Kind == kind && item.Index == index) return c;
            return -1;
        }

        void OnEnable()
        {
            // TOOLTIPS THAT STAYED UP (2.0.91, the owner: they "get stuck, they don't disappear when you move your
            // mouse away"). A tooltip closes on the window's next repaint with the mouse off its control. This window
            // is modal, and the editor's update tick, which used to repaint it, does not run while a modal window is
            // open, so nothing repainted it until a click. It now repaints on every mouse move, enter and leave; and
            // the list rows carry no tooltips (one line under the heading says what a tick means).
            // 2.0.94: no floating tooltip at all. The whole window draws inside BaviGui.HintScope, so no control
            // gets one, and what a tooltip said shows in the hint line at the foot while the mouse is over it.
            wantsMouseMove = true;
            wantsMouseEnterLeaveWindow = true;
            EditorApplication.update += Repaint;
        }

        void OnDisable()
        {
            EditorApplication.update -= Repaint;
        }

        void OnGUI()
        {
            using (BaviGui.HintScope()) DrawWindow();
        }

        void DrawWindow()
        {
            EventType type = Event.current.type;
            if (type == EventType.MouseMove || type == EventType.MouseEnterWindow || type == EventType.MouseLeaveWindow || type == EventType.MouseDrag)
                Repaint();
            GUI.tooltip = string.Empty;
            // After a script reload the review is gone; nothing can be saved from here.
            if (_rows == null || _review == null || _familyKept == null) { Close(); return; }
            if (_items == null) BuildCards();

            // The heading: one line, what to do.
            EditorGUILayout.Space(6);
            Rect heading = GUILayoutUtility.GetRect(0f, BaviGui.RowHeight, GUILayout.ExpandWidth(true));
            var head = new RowCutter(new Rect(heading.x + 8f, heading.y, heading.width - 16f, heading.height));
            GUI.Label(BaviGui.Middle(head.Left(BaviGui.Fit(BaviGui.NameStyle, "Save Changes", 2f)), BaviGui.LineHeight), "Save Changes", BaviGui.NameStyle);
            BaviGui.FittedLabel(BaviGui.Middle(head.Rest, BaviGui.LineHeight), "Untick anything you don't want saved.", BaviGui.DimMiniRightStyle);
            // What a tick means, once, instead of a tooltip on every row.
            Rect legend = GUILayoutUtility.GetRect(0f, BaviGui.LineHeight, GUILayout.ExpandWidth(true));
            BaviGui.FittedLabel(new Rect(legend.x + 8f, legend.y, legend.width - 16f, legend.height),
                "Ticked: saved. Unticked: discarded. Untick a mesh to leave it unchanged.",
                BaviGui.DimMiniStyle,
                // Short enough for the review's width (2.1.0: it was cut at "Untick a mesh to…"); the detail in the tooltip.
                "Ticked: saved. Unticked: discarded: a new shape is dropped, a removed shape is kept. Untick a mesh to leave it unchanged.");
            EditorGUILayout.Space(4);

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            EditorGUILayout.BeginVertical(new GUIStyle { padding = new RectOffset(6, 6, 0, 0) });
            for (int c = 0; c < _items.Length; c++) DrawCard(c);
            DrawFiles();
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndScrollView();

            DrawFooter();
            DrawHintLine();
        }

        internal const string NoHint = "Point at a button, a line or a cut-off name to read it in full here.";

        /// <summary>
        /// The window's hint line (2.0.94): what the control under the mouse says, in place of a floating
        /// tooltip, which over this modal window could stay up after the mouse left. Drawn last, so every
        /// control of this repaint has said its hint; three lines high whatever it holds, so nothing moves.
        /// </summary>
        void DrawHintLine()
        {
            Rect line = GUILayoutUtility.GetRect(0f, BaviGui.LineHeight * 3f, GUILayout.ExpandWidth(true));
            if (Event.current.type != EventType.Repaint) return;
            EditorGUI.DrawRect(new Rect(line.x, line.y, line.width, 1f), BaviGui.FrameBorder);
            string hint = BaviGui.HintText;
            GUI.Label(new Rect(line.x + 8f, line.y + 3f, line.width - 16f, line.height - 4f),
                string.IsNullOrEmpty(hint) ? NoHint : hint, BaviGui.WrappedDimMiniStyle);
        }

        // ── The meshes and the files (Docs/24, the exit review) ──

        bool IsLeft(int ownerId)
        {
            if (_review == null) return false;
            for (int i = 0; i < _familyKept.Length; i++)
                if (!_familyKept[i] && (_review.Families[i].OwnerId == ownerId || _review.Families[i].Members.Contains(ownerId))) return true;
            return false;
        }

        /// <summary>
        /// How to take a mesh's operations back, under its Geometry rows. Ctrl+Z goes back through
        /// the edits made after an operation first (the experience review of 2026-10-10: the line
        /// said only "Cancel, then Ctrl+Z", and a sculpt made after the Delete came back first).
        /// </summary>
        internal static string UndoHint(int operations) => operations == 1
            ? "To undo it: Cancel, then Ctrl+Z in the Scene view; edits made after it are undone first."
            : "To undo them: Cancel, then Ctrl+Z in the Scene view; the latest goes first, after the edits made since.";

        /// <summary>
        /// One card per family: the header (fold arrow, the tick that saves it or leaves it as it was,
        /// the mesh's name, its counts); then its Geometry and scene lines, which cannot be unticked,
        /// and its changes in a list of fixed length.
        /// </summary>
        void DrawCard(int c)
        {
            bool isFamily = c < _review.Families.Count;
            SaveReviewFamily family = isFamily ? _review.Families[c] : null;
            List<ChangeItem> items = _items[c];

            int shapes = 0, groups = 0;
            foreach (ChangeItem item in items)
            {
                if (item.Kind == ChangeKind.Shape) shapes++;
                else if (item.Kind == ChangeKind.Group || item.Kind == ChangeKind.AllGroups) groups++;
            }
            var parts = new List<string>();
            if (shapes > 0) parts.Add(shapes == 1 ? "1 shape" : $"{shapes} shapes");
            if (groups > 0) parts.Add(groups == 1 ? "1 group" : $"{groups} groups");
            if (family != null && family.HeadOperations > 0) parts.Add(family.HeadOperations == 1 ? "1 geometry edit" : $"{family.HeadOperations} geometry edits");
            int pieces = family == null ? 0 : family.NewMemberIds.Count - (family.NewMemberIds.Contains(family.OwnerId) ? 1 : 0);
            if (pieces > 0) parts.Add(pieces == 1 ? "1 new mesh" : $"{pieces} new meshes");
            string summary = family != null && !_familyKept[c] ? "left as it was" : string.Join(" · ", parts);

            Rect frame = EditorGUILayout.BeginVertical(BaviGui.FrameStyle);
            BaviGui.DrawCardPanel(frame);   // 2.0.100: the same panel as BeginSection's cards (the Files card)
            Rect bar = GUILayoutUtility.GetRect(0f, BaviGui.HeaderHeight, GUILayout.ExpandWidth(true));
            BaviGui.DrawHeaderBar(bar, _familyOpen[c]);
            var row = new RowCutter(new Rect(bar.x + 4f, bar.y, bar.width - 8f, bar.height));
            _familyOpen[c] = BaviGui.HeaderArrow(ref row, _familyOpen[c]);
            string name = family != null ? family.Name : "Changes";
            if (family != null)
            {
                _familyKept[c] = GUI.Toggle(BaviGui.Middle(row.Left(16f), 16f), _familyKept[c], GUIContent.none);
            }
            float summaryWidth = string.IsNullOrEmpty(summary) ? 0f : Mathf.Min(BaviGui.Fit(BaviGui.DimMiniRightStyle, summary, 2f), row.Width * 0.5f);
            Rect summaryRect = summaryWidth > 0f ? row.Right(summaryWidth) : default;
            float titleWidth = Mathf.Min(BaviGui.Fit(BaviGui.NameStyle, name, 2f), row.Width);
            string shown = BaviGui.Ellipsize(name, BaviGui.NameStyle, titleWidth);
            _familyOpen[c] = BaviGui.HeaderTitle(ref row, _familyOpen[c], titleWidth,
                new GUIContent(shown), BaviGui.NameStyle);
            if (summaryWidth > 0f) BaviGui.FittedLabel(BaviGui.Middle(summaryRect, BaviGui.LineHeight), summary, BaviGui.DimMiniRightStyle, summary);

            if (_familyOpen[c])
            {
                EditorGUILayout.BeginVertical(BaviGui.BodyStyle);
                if (family != null && !_familyKept[c])
                {
                    BaviGui.Note(family.Scene.Count > 0
                        ? $"Left as it was: nothing of {family.Name} is written, and its new objects are removed."
                        : $"Left as it was: nothing of {family.Name} is written.");
                }
                else
                {
                    if (family != null) DrawSummary(c, family);
                    if (items.Count > 0) DrawChangeList(c, family);
                    else if (family != null && family.NewMemberIds.Contains(family.OwnerId))
                        BaviGui.Note("A new mesh: saved with its shapes and groups (the option below strips the shapes that do not move it).");
                    else BaviGui.Note("No shape or group changes; the geometry above is saved.");
                }
                EditorGUILayout.EndVertical();
            }
            EditorGUILayout.EndVertical();
            EditorGUILayout.Space(BaviGui.Gap);
        }

        /// <summary>
        /// What the save does that no tick takes back, short (2.0.93): the existing mesh's operations in
        /// one line, its new meshes in one, the Join's notes; every line folded under Details.
        /// </summary>
        void DrawSummary(int c, SaveReviewFamily family)
        {
            string tip = "What this session changed in the mesh's faces and vertices, or the new meshes it made. It is saved with " +
                         "the mesh; later edits sit on the new geometry, so it cannot be unticked here.\n" + UndoHint(Mathf.Max(1, family.Geometry.Count));
            foreach (string line in family.Summary)
            {
                EditorGUILayout.LabelField(line, EditorStyles.wordWrappedLabel);
                BaviGui.Hint(GUILayoutUtility.GetLastRect(), tip);
            }
            foreach (string note in family.Notes) BaviGui.Note(note);
            var lines = new List<string>(family.Geometry);
            foreach (string line in family.Scene)
                if (!family.Notes.Contains(line) && !line.StartsWith("Animations and toggles")) lines.Add(line);
            if (lines.Count > family.Summary.Count)
            {
                _detailsOpen[c] = EditorGUILayout.Foldout(_detailsOpen[c],
                    new GUIContent(DetailsLabel(family.Geometry.Count, lines.Count - family.Geometry.Count)), true);
                BaviGui.Hint(GUILayoutUtility.GetLastRect(), "Every operation and every new object, one line each.");
                if (_detailsOpen[c])
                {
                    FixedList list = _detailLists[c];
                    list.Searchable = lines.Count > 8;
                    list.Draw(lines.Count,
                        (i, text) => lines[i].IndexOf(text, System.StringComparison.OrdinalIgnoreCase) >= 0,
                        (r, i) => BaviGui.FittedLabel(BaviGui.Middle(new Rect(r.x + 6f, r.y, r.width - 12f, r.height), BaviGui.LineHeight), lines[i], EditorStyles.label));
                    if (family.Geometry.Count > 0) BaviGui.Note(UndoHint(family.Geometry.Count));
                }
            }
            if (family.Summary.Count > 0 || family.Notes.Count > 0) EditorGUILayout.Space(4);
        }

        /// <summary>"Details: 42 geometry lines, 21 new objects".</summary>
        internal static string DetailsLabel(int geometry, int scene)
        {
            var parts = new List<string>();
            if (geometry > 0) parts.Add(geometry == 1 ? "1 geometry line" : $"{geometry} geometry lines");
            if (scene > 0) parts.Add(scene == 1 ? "1 new object" : $"{scene} new objects");
            return "Details: " + string.Join(", ", parts);
        }

        /// <summary>The card's changes: shapes, then a caption and the vertex groups. All and None tick the rows in view.</summary>
        void DrawChangeList(int c, SaveReviewFamily family)
        {
            List<ChangeItem> items = _items[c];
            FixedList list = _lists[c];
            list.Searchable = items.Count > 8;
            list.SearchRowRight = (ref RowCutter r) =>
            {
                Rect none = BaviGui.Middle(r.Right(44f), BaviGui.LineHeight);
                if (GUI.Button(none, BaviGui.Tip(none, new GUIContent("None", "Untick all listed changes so they are not saved.")), EditorStyles.miniButton))
                    SetAll(c, false);
                Rect all = BaviGui.Middle(r.Right(36f), BaviGui.LineHeight);
                if (GUI.Button(all, BaviGui.Tip(all, new GUIContent("All", "Tick all listed changes to save them.")), EditorStyles.miniButton))
                    SetAll(c, true);
            };
            if (!list.Searchable)
            {
                // No search row: All and None sit on a short row of their own.
                Rect buttons = GUILayoutUtility.GetRect(0f, BaviGui.RowHeight, GUILayout.ExpandWidth(true));
                var cut = new RowCutter(buttons);
                list.SearchRowRight(ref cut);
                GUI.Label(BaviGui.Middle(cut.Rest, BaviGui.LineHeight), "Ticked = keep, unticked = put back", BaviGui.DimMiniStyle);
                EditorGUILayout.Space(2f);
            }
            string prefix = family != null ? family.Name + " / " : null;
            list.Draw(items.Count,
                (i, text) => LabelOf(items[i], prefix).IndexOf(text, System.StringComparison.OrdinalIgnoreCase) >= 0,
                (r, i) => DrawChangeRow(r, items[i], prefix));
        }

        void SetAll(int card, bool on)
        {
            FixedList list = _lists[card];
            foreach (int k in list.Shown)
            {
                ChangeItem item = _items[card][k];
                switch (item.Kind)
                {
                    case ChangeKind.Shape: _rowSelected[item.Index] = on; break;
                    case ChangeKind.Group: _vgSelected[item.Index] = on; break;
                    case ChangeKind.AllGroups: _saveGroups = on; break;
                }
            }
            GUI.changed = true;
        }

        string LabelOf(ChangeItem item, string prefix)
        {
            switch (item.Kind)
            {
                case ChangeKind.Shape:
                {
                    string name = _rows[item.Index].DisplayName ?? string.Empty;
                    // Under its own mesh's card the row needs no "Mesh / " in front.
                    return prefix != null && name.StartsWith(prefix, System.StringComparison.Ordinal) ? name.Substring(prefix.Length) : name;
                }
                case ChangeKind.Group:
                {
                    VertexGroupChange change = _vgChanges[item.Index];
                    string name = change.Kind == VertexGroupChangeKind.BoneWeightsChanged ? "Bone weights" : change.Name ?? string.Empty;
                    return prefix != null && !string.IsNullOrEmpty(change.OwnerName) && change.OwnerName + " / " != prefix
                        ? change.OwnerName + " / " + name : name;
                }
                case ChangeKind.AllGroups: return "Vertex group edits";
                default: return "Vertex groups";
            }
        }

        void DrawChangeRow(Rect r, ChangeItem item, string prefix)
        {
            if (item.Kind == ChangeKind.GroupCaption)
            {
                GUI.Label(new Rect(r.x + 6f, r.y, r.width - 12f, r.height), "Vertex groups", BaviGui.CardCaptionStyle);
                if (Event.current.type == EventType.Repaint)
                    EditorGUI.DrawRect(new Rect(r.x, r.yMax - 1f, r.width, 1f), BaviGui.RowSeparator);
                return;
            }

            string label = LabelOf(item, prefix);
            bool on;
            string badge, note = null;
            Color badgeColor = BaviGui.DimText;
            bool bold = false, italic = false, disabled;
            switch (item.Kind)
            {
                case ChangeKind.Shape:
                {
                    SaveDialogRow row = _rows[item.Index];
                    on = _rowSelected[item.Index];
                    badge = BadgeForRow(row, out badgeColor);
                    if (!string.IsNullOrEmpty(row.RenamedFrom)) note = "was " + row.RenamedFrom;
                    bold = row.IsActive;
                    italic = row.IsEmptyAddition;
                    disabled = IsLeft(row.OwnerId);
                    break;
                }
                case ChangeKind.Group:
                {
                    VertexGroupChange change = _vgChanges[item.Index];
                    on = _vgSelected[item.Index];
                    badge = BadgeForVgKind(change.Kind, out badgeColor);
                    disabled = IsLeft(change.OwnerId);
                    break;
                }
                default:
                    on = _saveGroups;
                    badge = "Edited";
                    disabled = false;
                    break;
            }

            BaviGui.DrawRowBackground(r, false);
            var cut = new RowCutter(new Rect(r.x + 4f, r.y, r.width - 8f, r.height));
            Rect tick = cut.Left(16f);
            float badgeWidth = BaviGui.PillBadgeWidth(badge);
            Rect badgeRect = cut.Right(badgeWidth);
            Rect noteRect = default;
            if (note != null)
            {
                float w = Mathf.Min(BaviGui.Fit(BaviGui.DimMiniRightStyle, note, 2f), cut.Width * 0.4f);
                noteRect = cut.Right(w);
            }
            using (new EditorGUI.DisabledScope(disabled))
            {
                bool now = GUI.Toggle(BaviGui.Middle(tick, 16f), on, GUIContent.none);
                GUIStyle style = bold ? BaviGui.RowNameBoldStyle : BaviGui.RowNameStyle;
                if (italic) style = ItalicName;
                BaviGui.FittedLabel(cut.Rest, label, style);   // a cut-off name: in full in the hint line
                Event e = Event.current;
                // Clicking the name ticks too, as a toggle's label does.
                if (!disabled && e.type == EventType.MouseDown && e.button == 0 && cut.Rest.Contains(e.mousePosition))
                {
                    now = !on;
                    e.Use();
                }
                if (note != null) BaviGui.FittedLabel(BaviGui.Middle(noteRect, BaviGui.LineHeight), note, BaviGui.DimMiniRightStyle, string.Empty);
                BaviGui.PillBadge(badgeRect, badge, badgeColor);
                if (now != on)
                {
                    switch (item.Kind)
                    {
                        case ChangeKind.Shape: _rowSelected[item.Index] = now; break;
                        case ChangeKind.Group: _vgSelected[item.Index] = now; break;
                        default: _saveGroups = now; break;
                    }
                }
            }
        }

        static GUIStyle _italicName;
        static GUIStyle ItalicName => _italicName ??= new GUIStyle(BaviGui.RowNameStyle) { fontStyle = FontStyle.Italic };

        /// <summary>
        /// Every file the save would create, in the order it writes them, planned by the safe writer
        /// for the meshes ticked now (nothing is written to plan them). Planned again when a mesh's
        /// tick changes. Folded at first: the header says how many files and where they go.
        /// </summary>
        void DrawFiles()
        {
            // No mesh would write a version (only a group list marked changed with no change in it): no files.
            if (_review?.PlanFiles == null || _review.Families.Count == 0) return;
            var left = new List<int>();
            for (int i = 0; i < _familyKept.Length; i++) if (!_familyKept[i]) left.Add(_review.Families[i].OwnerId);
            string key = string.Join(",", left);
            if (_files == null || _filesFor != key)
            {
                try { _files = _review.PlanFiles(left); }
                catch (System.Exception e) { _files = new MeshWriteResult { Failure = e.Message }; }
                _filesFor = key;
            }

            bool nothing = left.Count == _review.Families.Count;
            string summary;
            if (nothing) summary = "nothing is written";
            else if (!_files.Success) summary = "the save would stop";
            else summary = FolderSummary(_files.PlannedPaths);
            string title = nothing || !_files.Success ? "Files" : $"Files ({_files.PlannedPaths.Count})";
            _filesOpen = BaviGui.BeginSection(_filesOpen,
                new GUIContent(title, "Lists all files that will be created in write order. Existing files are never overwritten or deleted."), summary);
            if (_filesOpen)
            {
                if (nothing)
                    BaviGui.Note("Nothing is written: every mesh is left as it was.");
                else if (!_files.Success)
                    EditorGUILayout.HelpBox("The save would stop before writing anything: " + _files.Failure, MessageType.Warning);
                else
                {
                    IReadOnlyList<string> paths = _files.PlannedPaths;
                    _fileList.Draw(paths.Count, null, (r, i) =>
                    {
                        string path = paths[i];
                        int slash = path.LastIndexOf('/');
                        string file = slash >= 0 ? path.Substring(slash + 1) : path;
                        string folder = slash >= 0 ? path.Substring(0, slash) : string.Empty;
                        BaviGui.DrawRowBackground(r, false);
                        var cut = new RowCutter(new Rect(r.x + 6f, r.y, r.width - 12f, r.height));
                        float fileWidth = Mathf.Min(BaviGui.Fit(BaviGui.RowNameStyle, file, 2f), cut.Width * 0.6f);
                        BaviGui.FittedLabel(cut.Left(fileWidth), file, BaviGui.RowNameStyle, path);
                        // The folder keeps its end: the mesh's or the operation's folder is what tells files apart (Docs/36).
                        Rect folderRect = BaviGui.Middle(cut.Rest, BaviGui.LineHeight);
                        GUI.Label(folderRect, BaviGui.EllipsizeStart(folder, BaviGui.DimMiniRightStyle, folderRect.width), BaviGui.DimMiniRightStyle);
                        BaviGui.Hint(folderRect, path);
                    });
                    int newMeshes = NewMeshesSaved(out _);
                    if (newMeshes > MeshEditorSession.ManyNewMeshes)
                        WarningNote($"{newMeshes} new meshes: each is a mesh file and a lineage file, in the folder of the operation that made it.");
                    foreach (string warning in _files.Warnings) WarningNote(warning);
                    BaviGui.Note("Planned with every row ticked. A mesh whose rows are all unticked writes none of its files.");
                }
            }
            BaviGui.EndSection(_filesOpen);
        }

        /// <summary>The new meshes the save writes now (families ticked), and how many of them no Separate asked about.</summary>
        int NewMeshesSaved(out int unconfirmed)
        {
            int total = 0;
            unconfirmed = 0;
            if (_review == null) return 0;
            for (int i = 0; i < _review.Families.Count; i++)
            {
                if (!_familyKept[i]) continue;
                total += _review.Families[i].NewMeshes;
                unconfirmed += _review.Families[i].UnconfirmedNewMeshes;
            }
            return total;
        }

        /// <summary>
        /// Save Ticked &amp; Exit's last check: more than <see cref="MeshEditorSession.ManyNewMeshes"/> new
        /// meshes that no Separate asked about (several smaller operations) are asked about once, here
        /// (Docs/36). False: the user went back to the review.
        /// </summary>
        internal bool SaveGoesAhead()
        {
            int total = NewMeshesSaved(out int unconfirmed);
            return unconfirmed <= MeshEditorSession.ManyNewMeshes || ConfirmManyNewMeshes(total);
        }

        /// <summary>Test seam: answers the big-save question in place of the user. Null asks.</summary>
        internal static System.Func<int, bool> ConfirmManyAnswer;

        static bool ConfirmManyNewMeshes(int count) => ConfirmManyAnswer != null
            ? ConfirmManyAnswer(count)
            : EditorUtility.DisplayDialog("Save Changes",
                $"This save writes {count} new meshes, each a mesh file and a lineage file in the folder of the operation that made it. Save them?",
                $"Save {count} Meshes", "Back to the Review");

        static GUIStyle _warningNote;
        static void WarningNote(string text)
        {
            _warningNote ??= new GUIStyle(BaviGui.WrappedDimMiniStyle) { normal = { textColor = BaviGui.WarningText } };
            EditorGUILayout.LabelField(text, _warningNote);
        }

        /// <summary>"in Assets/Avatar/Bavi-Generated/Outfit/Shirt" when every file shares one folder, "in 3 folders" otherwise.</summary>
        internal static string FolderSummary(IReadOnlyList<string> paths)
        {
            var folders = new HashSet<string>();
            string first = null;
            foreach (string path in paths)
            {
                int slash = path.LastIndexOf('/');
                string folder = slash >= 0 ? path.Substring(0, slash) : string.Empty;
                folders.Add(folder);
                first ??= folder;
            }
            if (folders.Count == 0) return string.Empty;
            return folders.Count == 1 ? "in " + first : $"in {folders.Count} folders";
        }

        /// <summary>The cleanup option and the three buttons, pinned under the cards.</summary>
        void DrawFooter()
        {
            Rect rule = GUILayoutUtility.GetRect(0f, 1f, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(rule, BaviGui.FrameBorder);
            EditorGUILayout.Space(4);

            Rect options = GUILayoutUtility.GetRect(0f, BaviGui.RowHeight, GUILayout.ExpandWidth(true));
            var cut = new RowCutter(new Rect(options.x + 8f, options.y, options.width - 16f, options.height));
            var strip = new GUIContent("Strip empty blendshapes",
                "Removes pre-existing blendshapes whose frames are all zero. Shapes added this " +
                "session are controlled by their individual rows above. Applies only in this dialog.");
            _stripEmpty = BaviGui.PillToggleButton(cut.Left(BaviGui.Fit(BaviGui.PillToggle, strip.text, 14f)), _stripEmpty, strip);
            if (_newOwners != null && _newOwners.Count > 0)
            {
                cut.Left(6f);
                var stripNew = new GUIContent("Strip empty blendshapes from new meshes",
                    "Every mesh Separate, Duplicate or Join made has all the shapes of the mesh it came " +
                    "from. On: each new mesh keeps only the shapes that move its vertices. Your ticks on " +
                    "the source mesh's rows apply to its new meshes by name. Remembered for the next save.");
                bool now = BaviGui.PillToggleButton(cut.Left(BaviGui.Fit(BaviGui.PillToggle, stripNew.text, 14f)), _stripNew, stripNew);
                if (now != _stripNew) { _stripNew = now; EditorPrefs.SetBool(StripNewPref, now); }
            }
            else
            {
                Rect note = BaviGui.Middle(cut.Rest, BaviGui.LineHeight);
                GUI.Label(note, BaviGui.Tip(note, new GUIContent("cleanup, on save", strip.tooltip)), BaviGui.DimMiniStyle);
            }
            EditorGUILayout.Space(6);

            Rect buttons = GUILayoutUtility.GetRect(0f, 26f, GUILayout.ExpandWidth(true));
            var row = new RowCutter(new Rect(buttons.x + 8f, buttons.y, buttons.width - 16f, buttons.height));
            Rect save = row.Right(Mathf.Max(150f, BaviGui.Fit(BaviGui.PrimaryButtonStyle, "Save Ticked & Exit", 16f)));
            Rect cancel = row.Left(80f);
            Rect discard = row.Left(Mathf.Max(130f, BaviGui.Fit(GUI.skin.button, "Discard All & Exit", 16f)));
            EditorGUILayout.Space(8);

            if (GUI.Button(cancel, BaviGui.Tip(cancel, new GUIContent("Cancel", "Back to edit mode; nothing is saved or discarded."))))
            {
                _result = new SaveChangesResult { Choice = SaveChangesChoice.Cancel };
                Close();
                GUIUtility.ExitGUI();
            }
            if (GUI.Button(discard, BaviGui.Tip(discard, new GUIContent("Discard All & Exit", "Leave edit mode without saving anything listed here."))))
            {
                if (!EditorUtility.DisplayDialog(
                    "Discard All Changes?",
                    "This will discard every unsaved change and exit edit mode.",
                    "Discard", "Keep Editing"))
                {
                    GUIUtility.ExitGUI();
                }
                _result = new SaveChangesResult { Choice = SaveChangesChoice.DiscardAll };
                Close();
                GUIUtility.ExitGUI();
            }
            if (GUI.Button(save, BaviGui.Tip(save, new GUIContent("Save Ticked & Exit", "Save the ticked changes, revert the unticked ones, and leave edit mode.")), BaviGui.PrimaryButtonStyle))
            {
                if (!SaveGoesAhead()) GUIUtility.ExitGUI();
                _result = BuildResult();
                Close();
                GUIUtility.ExitGUI();
            }
        }

        /// <summary>What the ticks say: everything kept unless unticked (the class summary of <see cref="SaveChangesResult"/>).</summary>
        SaveChangesResult BuildResult()
        {
            var r = new SaveChangesResult { Choice = SaveChangesChoice.Save };
            for (int i = 0; i < _rows.Count; i++)
            {
                SaveDialogRow row = _rows[i];
                if (TickOf(i))
                {
                    // A ticked empty new shape is kept on purpose; every other empty new
                    // shape is dropped without being listed as a revert.
                    if (row.IsEmptyAddition)
                    {
                        r.KeptEmptyShapes.Add(row.Id);
                        r.KeptEmptyOwnerShapes.Add(new OwnerShapeReference(row.OwnerId, row.Id));
                    }
                    continue;
                }
                if (row.Kind == SaveRowKind.BaseMesh) { r.RevertBasis = true; r.RevertedBasisOwners.Add(row.OwnerId); }
                else
                {
                    r.RevertedShapes.Add(row.Id);
                    r.RevertedOwnerShapes.Add(new OwnerShapeReference(row.OwnerId, row.Id));
                }
            }

            r.SaveVertexGroups = _hasGroups && _saveGroups;
            if (r.SaveVertexGroups && _vgChanges != null)
            {
                for (int i = 0; i < _vgChanges.Count; i++)
                    if (!GroupTickOf(i)) r.VertexGroupChangesToRevert.Add(_vgChanges[i]);
            }
            r.StripEmptyBlendShapes = _stripEmpty;
            r.StripEmptyOnNewMeshes = _stripNew;
            for (int i = 0; i < _familyKept.Length; i++)
                if (!_familyKept[i]) r.LeftAsItWas.Add(_review.Families[i].OwnerId);
            return r;
        }

        /// <summary>The family a new mesh belongs to, or null.</summary>
        SaveReviewFamily FamilyOfNew(int owner)
        {
            if (_newOwners == null || !_newOwners.Contains(owner)) return null;
            foreach (SaveReviewFamily family in _review.Families)
                if (family.NewMemberIds.Contains(owner)) return family;
            return null;
        }

        /// <summary>
        /// A row's tick. A new mesh's rows are not listed (2.0.93): each follows the row of the same shape
        /// on the family's existing mesh when there is one, and is kept as the default says otherwise.
        /// </summary>
        bool TickOf(int i)
        {
            SaveDialogRow row = _rows[i];
            SaveReviewFamily family = FamilyOfNew(row.OwnerId);
            if (family == null || row.Kind == SaveRowKind.BaseMesh || family.OwnerId == row.OwnerId) return _rowSelected[i];
            for (int j = 0; j < _rows.Count; j++)
                if (_rows[j].OwnerId == family.OwnerId && _rows[j].Kind != SaveRowKind.BaseMesh
                    && !string.IsNullOrEmpty(row.ShapeName) && _rows[j].ShapeName == row.ShapeName)
                    return _rowSelected[j];
            return _rowSelected[i];
        }

        /// <summary>A group change's tick: a new mesh's follows the same group's change on the family's existing mesh.</summary>
        bool GroupTickOf(int i)
        {
            VertexGroupChange change = _vgChanges[i];
            SaveReviewFamily family = FamilyOfNew(change.OwnerId);
            if (family == null || family.OwnerId == change.OwnerId) return _vgSelected[i];
            for (int j = 0; j < _vgChanges.Count; j++)
                if (_vgChanges[j].OwnerId == family.OwnerId && _vgChanges[j].Name == change.Name && _vgChanges[j].Kind == change.Kind)
                    return _vgSelected[j];
            return _vgSelected[i];
        }

        void OnDestroy()
        {
            BaviGui.BeforeModalCloses();   // Unity, not another application, comes to the front (2026-11-20)
            var callback = _onClose;
            _onClose = null;
            callback?.Invoke(_result ?? new SaveChangesResult { Choice = SaveChangesChoice.Cancel });
        }

        // ── Row rendering ──

        /// <summary>The row's state as a short badge, and its colour (colour only for state).</summary>
        internal static string BadgeForRow(SaveDialogRow row, out Color color)
        {
            color = BaviGui.DimText;
            if (row.IsEmptyAddition) return "Empty";
            switch (row.Kind)
            {
                case SaveRowKind.NewBaked: color = BaviGui.GoodText; return "New";
                case SaveRowKind.Removed: color = BaviGui.ErrorText; return "Removed";
                case SaveRowKind.BaseMesh: return "Basis";
                case SaveRowKind.Existing:
                default:
                    return row.HasDirtyContent ? "Edited" : !string.IsNullOrEmpty(row.RenamedFrom) ? "Renamed" : "Edited";
            }
        }


        internal static string BadgeForVgKind(VertexGroupChangeKind k, out Color color)
        {
            color = BaviGui.DimText;
            switch (k)
            {
                case VertexGroupChangeKind.Added: color = BaviGui.GoodText; return "Added";
                case VertexGroupChangeKind.Removed: color = BaviGui.ErrorText; return "Removed";
                case VertexGroupChangeKind.BoneWeightsChanged: return "Painted";
                case VertexGroupChangeKind.Modified:
                default: return "Edited";
            }
        }

    }
}
