using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;
using CommonRow = BaviGeometry.Common.RowCutter;

namespace BaviGeometry.MeshEditor.UI
{
    /// <summary>
    /// THE WINDOW OUTSIDE EDIT MODE (2026-11-22, the owner: "more refined … in line with the general tool", and "immediately
    /// indicating/telling the user to Select in Hierarchy and press 'Tab' in the scene to enter edit mode as the recommended
    /// workflow"). The transfer windows' cards, in two:
    ///
    ///     Mesh Editor                                     [⚙ Options ▾]
    ///     ┌ Enter Edit Mode ──────────────────────────────────────────┐
    ///     │ 1.  Select meshes in the Hierarchy.                        │
    ///     │ 2.  Press [Tab] in the Scene view.                          │   the key drawn as a key, as the Keys Pressed lines do
    ///     │ 3.  Press [Tab] again to review and save.                   │
    ///     │ ─────────────────────────────────────────────────────────  │
    ///     │ Selected     Body, Shirt, Pants                  3 meshes   │   what Tab would enter, read from the Hierarchy now
    ///     │                           [ Edit Hierarchy Selection (3) ] │   the same entry, by click
    ///     └────────────────────────────────────────────────────────────┘
    ///     ┌ ▸ Choose Meshes from a Root ───────────────────────────────┐   closed at first, remembered
    ///     │ Root         [ Milltina                         ◎ ] ⋮      │   the root's ⋮ of every window (ObjectRowMenus)
    ///     │ [search                                  ]   All  None     │
    ///     │ ▾ NEO Panda  prefab                                         │   meshes under their outfit, folding (OutfitHeadings)
    ///     │    ☑ Tights                          8,000 vertices          │
    ///     │                                  [ Edit Checked Meshes (2) ] │
    ///     └────────────────────────────────────────────────────────────┘
    ///
    /// | Choice | Why |
    /// |---|---|
    /// | The steps on the card's face, every time | Tab is the way in the owner recommends; a first-open bar stops after three sessions |
    /// | The Selected row names what Tab would enter, or says why nothing | A parent selected alone enters nothing ("a parent does not include its children"), which used to show only after the press |
    /// | Each card ends in its own button; the Hierarchy's is the primary (blue) one | Two ways in, each beside what it enters; no button whose meaning changes with a fold |
    /// | Button names kept: Edit Hierarchy Selection, Edit Checked Meshes | The user docs name them (the owner writes those) |
    /// </summary>
    public partial class MeshEditorWindow
    {
        const string RootCardOpenPref = "BMeshEditor_EntryRootCardOpen";
        const string RootListRowsPref = "BMeshEditor_EntryRootListRows";
        bool? _rootCardOpen;
        bool _entryErrorFromRoot;
        Vector2 _entryPageScroll;
        FixedList _rootList;
        readonly OutfitHeadings _rootOutfits = new OutfitHeadings();
        readonly HashSet<string> _rootFolded = new HashSet<string>();

        bool RootCardOpen
        {
            get => _rootCardOpen ??= EditorPrefs.GetBool(RootCardOpenPref, false);
            set { if (_rootCardOpen == value) return; _rootCardOpen = value; EditorPrefs.SetBool(RootCardOpenPref, value); }
        }

        static readonly GUIContent _enterTitle = new GUIContent("Enter Edit Mode",
            "Edit meshes in the Scene view: sculpt, paint weights, edit blendshapes, and delete, separate or join parts.");
        static readonly GUIContent _selectedContent = new GUIContent("Selected",
            "The meshes Tab enters: each selected object's own renderer. A parent does not include its children.");
        static readonly GUIContent _rootCardTitle = new GUIContent("Choose Meshes from a Root",
            "Tick meshes under one object, such as an avatar or an outfit, and edit them together.");
        static readonly GUIContent _rootContent = new GUIContent("Root",
            "The object whose meshes are listed: an avatar, an outfit, or any parent in the scene.");
        static readonly GUIContent _allContent = new GUIContent("All", "Tick every mesh listed");
        static readonly GUIContent _noneContent = new GUIContent("None", "Untick every mesh listed");
        readonly GUIContent _enterButton = new GUIContent();
        readonly GUIContent _checkedButton = new GUIContent();

        static GUIStyle _entryPageStyle, _stepNumberStyle, _stepTextStyle, _keyCapStyle, _entryErrorStyle;
        static GUIStyle EntryPageStyle => _entryPageStyle ??= new GUIStyle { padding = new RectOffset(6, 6, 6, 2) };
        // The numbers as the help card's steps draw them (HelpCard.DrawSteps), the words a setting's size.
        static GUIStyle StepNumberStyle => _stepNumberStyle ??= new GUIStyle(EditorStyles.boldLabel)
        {
            alignment = TextAnchor.MiddleRight, normal = { textColor = BaviGui.DimText },
        };
        static GUIStyle StepTextStyle => _stepTextStyle ??= new GUIStyle(EditorStyles.label)
        {
            alignment = TextAnchor.MiddleLeft, padding = new RectOffset(0, 0, 0, 0), clipping = TextClipping.Clip,
        };
        static GUIStyle KeyCapStyle => _keyCapStyle ??= new GUIStyle(EditorStyles.boldLabel)
        {
            fontSize = 11, alignment = TextAnchor.MiddleCenter, padding = new RectOffset(0, 0, 0, 1),
            normal = { textColor = EditorGUIUtility.isProSkin ? new Color(0.95f, 0.95f, 0.97f) : new Color(0.12f, 0.12f, 0.12f) },
        };
        static GUIStyle EntryErrorStyle => _entryErrorStyle ??= new GUIStyle(EditorStyles.miniLabel)
        {
            wordWrap = true, normal = { textColor = BaviGui.ErrorText },
        };

        const float StepHeight = 22f, KeyCapHeight = 18f, StepNumberWidth = 18f;

        /// <summary>Outside edit mode, under the entry bar: the two cards in a page that scrolls.</summary>
        void DrawEntryControls()
        {
            float labelWidth = EditorGUIUtility.labelWidth;
            // The transfer windows' label column (160 px, less when narrow), so the Root field lines up with theirs.
            float column = BaviGui.LabelColumnWidth();
            EditorGUIUtility.labelWidth = column;
            BaviGui.ResetRows("MeshEditorEntry");
            _entryPageScroll = EditorGUILayout.BeginScrollView(_entryPageScroll);
            EditorGUILayout.BeginVertical(EntryPageStyle);
            try
            {
                // The bar says what the tool does; the card under it says how to start, so the two never repeat.
                HelpCard.FirstOpen(ToolGuides.MeshEditor);
                DrawEnterCard(column);
                DrawRootCard(column);
            }
            finally
            {
                EditorGUILayout.EndVertical();
                EditorGUILayout.EndScrollView();
                EditorGUIUtility.labelWidth = labelWidth;
            }
        }

        // ── Enter Edit Mode ──

        void DrawEnterCard(float column)
        {
            BaviGui.BeginFixedSection(_enterTitle);
            DrawStep(1, "Select meshes in the Hierarchy.", null, null);
            DrawStep(2, "Press ", "Tab", " in the Scene view.");
            DrawStep(3, "Press ", "Tab", " again to review and save.");
            // A rule under the steps, as the help card draws between its steps.
            EditorGUILayout.Space(3f);
            Rect rule = GUILayoutUtility.GetRect(0f, 1f, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(rule, BaviGui.RowRule);
            EditorGUILayout.Space(2f);

            GameObject[] objects = UnityEditor.Selection.gameObjects;
            List<Renderer> selected = MeshEditorEntry.CollectSelection(objects, UnityEditor.Selection.activeGameObject);
            CommonRow row = BaviGui.LabelRow(_selectedContent, column);
            if (selected.Count > 0)
            {
                string count = selected.Count == 1 ? "1 mesh" : selected.Count + " meshes";
                Rect countRect = row.Right(Mathf.Min(BaviGui.Fit(BaviGui.DimMiniRightStyle, count, 4f), row.Width * 0.4f));
                GUI.Label(BaviGui.Middle(countRect, BaviGui.LineHeight), count, BaviGui.DimMiniRightStyle);
                BaviGui.FittedLabel(BaviGui.Middle(row.Rest, BaviGui.LineHeight), SelectedNames(selected), EditorStyles.label, SelectedTooltip(selected));
            }
            else
            {
                // An empty state is one dim line in its place (page 37 rule 15).
                GUI.Label(BaviGui.Middle(row.Rest, BaviGui.LineHeight), objects.Length > 0 ? "No mesh selected" : "Nothing selected",
                    BaviGui.DimLabelStyle);
            }
            BaviGui.EndRows();
            // A selection that enters nothing is a problem worth a line, with what to do: Tab would only say so after the press.
            if (selected.Count == 0 && objects.Length > 0)
                WrappedProblemLine(column, objects.Length == 1
                    ? $"'{objects[0].name}' has no mesh of its own. Select its meshes, or use Choose Meshes from a Root."
                    : "No selected object has a mesh of its own. Select the meshes, or use Choose Meshes from a Root.");

            _enterButton.text = $"Edit Hierarchy Selection ({selected.Count})";
            _enterButton.tooltip = selected.Count > 0
                ? "Enters edit mode on the selected meshes, as Tab in the Scene view does."
                : "Select meshes in the Hierarchy first.";
            if (ButtonAtRight(_enterButton, selected.Count > 0, primary: true))
            {
                if (!MeshEditorEntry.TryEnterHierarchySelection(out string error)) SetEntryError(error, fromRoot: false);
                else
                {
                    _entryError = null;
                    GUIUtility.ExitGUI();
                }
            }
            if (!_entryErrorFromRoot) EntryErrorLine();
            BaviGui.EndSection(true);
        }

        /// <summary>
        /// <see cref="BaviGui.ProblemLine"/>'s look, wrapped: this one says what to do as well, and a narrow window cut it
        /// (a capture at 440 px). Under the control column, as the shared line is.
        /// </summary>
        static void WrappedProblemLine(float column, string text)
        {
            _measure.text = text;
            float left = BaviGui.LabelInBox(column) + BaviGui.Gap;
            // The page's margins, the card's frame and padding, and a scroll bar: the width the line gets.
            float width = Mathf.Max(80f, EditorGUIUtility.currentViewWidth - 12f - 2f - 12f - 13f - left);
            Rect r = GUILayoutUtility.GetRect(0f, WrappedWarningStyle.CalcHeight(_measure, width), GUILayout.ExpandWidth(true));
            r.xMin += left;
            GUI.Label(r, text, WrappedWarningStyle);
        }

        static GUIStyle _wrappedWarning;
        static GUIStyle WrappedWarningStyle => _wrappedWarning ??= new GUIStyle(BaviGui.WarningMiniStyle) { wordWrap = true, clipping = TextClipping.Clip };

        /// <summary>The selected meshes' names, the active one first, as many as the row shows.</summary>
        static string SelectedNames(List<Renderer> selected)
        {
            var names = new System.Text.StringBuilder();
            for (int i = 0; i < selected.Count && i < 12; i++)
            {
                if (i > 0) names.Append(", ");
                names.Append(selected[i] != null ? selected[i].name : "Missing renderer");
            }
            if (selected.Count > 12) names.Append(", …");
            return names.ToString();
        }

        static string SelectedTooltip(List<Renderer> selected)
        {
            var text = new System.Text.StringBuilder();
            foreach (Renderer renderer in selected) text.Append(RendererPath(renderer)).Append('\n');
            return text.ToString().TrimEnd('\n');
        }

        /// <summary>A step: its number, then words with one key drawn as a key between them.</summary>
        static void DrawStep(int number, string before, string key, string after)
        {
            Rect r = GUILayoutUtility.GetRect(0f, StepHeight, GUILayout.ExpandWidth(true));
            var row = new CommonRow(r);
            GUI.Label(BaviGui.Middle(row.Left(StepNumberWidth), BaviGui.LineHeight), StepNumber(number), StepNumberStyle);
            row.Left(2f);
            Rect rest = row.Rest;
            float x = rest.x;
            x = StepWords(rest, x, before);
            if (!string.IsNullOrEmpty(key)) x = KeyCap(rest, x, key);
            StepWords(rest, x, after);
        }

        static readonly string[] _stepNumbers = { "1.", "2.", "3.", "4." };
        static string StepNumber(int n) => n >= 1 && n <= _stepNumbers.Length ? _stepNumbers[n - 1] : n + ".";

        static readonly GUIContent _measure = new GUIContent();

        /// <summary>Words from <paramref name="x"/> on, cut with "…" at the row's end; returns where they end.</summary>
        static float StepWords(Rect row, float x, string text)
        {
            if (string.IsNullOrEmpty(text) || x >= row.xMax) return x;
            _measure.text = text;
            float width = Mathf.Min(StepTextStyle.CalcSize(_measure).x, row.xMax - x);
            GUI.Label(new Rect(x, row.y, width, row.height), BaviGui.Ellipsize(text, StepTextStyle, width), StepTextStyle);
            return x + width;
        }

        /// <summary>
        /// A key drawn as a key: a face over a darker lip, as the Scene view's Keys Pressed lines draw them (KeyDisplay,
        /// 2.0.102), a size smaller for a window. Returns where it ends.
        /// </summary>
        static float KeyCap(Rect row, float x, string key)
        {
            _measure.text = key;
            float width = Mathf.Max(KeyCapHeight + 4f, KeyCapStyle.CalcSize(_measure).x + 12f);
            if (x + width > row.xMax) return x;
            var cap = new Rect(x + 1f, row.y + Mathf.Floor((row.height - KeyCapHeight) * 0.5f), width, KeyCapHeight);
            if (Event.current.type == EventType.Repaint)
            {
                bool pro = EditorGUIUtility.isProSkin;
                GUI.DrawTexture(new Rect(cap.x, cap.y + 2f, cap.width, cap.height), Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f,
                    pro ? new Color(0.15f, 0.15f, 0.17f, 1f) : new Color(0.55f, 0.55f, 0.57f, 1f), 0f, 3f);
                GUI.DrawTexture(cap, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f,
                    pro ? new Color(0.37f, 0.37f, 0.40f, 1f) : new Color(0.97f, 0.97f, 0.97f, 1f), 0f, 3f);
            }
            GUI.Label(cap, key, KeyCapStyle);
            return cap.xMax + 1f;
        }

        /// <summary>A card's own button at the right of a row of its own; the primary one in the run bar's blue.</summary>
        static bool ButtonAtRight(GUIContent content, bool enabled, bool primary)
        {
            Rect r = GUILayoutUtility.GetRect(0f, 30f, GUILayout.ExpandWidth(true));
            GUIStyle style = primary ? BaviGui.PrimaryButtonStyle : GUI.skin.button;
            float width = Mathf.Min(r.width, BaviGui.Fit(style, content.text, 28f));
            var b = new Rect(r.xMax - width, r.y + Mathf.Floor((r.height - 22f) * 0.5f) + 1f, width, 22f);
            using (new EditorGUI.DisabledScope(!enabled))
                return GUI.Button(b, BaviGui.Tip(b, content), style);
        }

        void SetEntryError(string error, bool fromRoot)
        {
            _entryError = error;
            _entryErrorFromRoot = fromRoot;
        }

        /// <summary>Why the last entry failed, in the error color, under the button that tried it.</summary>
        void EntryErrorLine()
        {
            if (string.IsNullOrEmpty(_entryError)) return;
            var content = new GUIContent(_entryError);
            Rect r = GUILayoutUtility.GetRect(content, EntryErrorStyle, GUILayout.ExpandWidth(true));
            GUI.Label(r, content, EntryErrorStyle);
        }

        // ── Choose Meshes from a Root ──

        void DrawRootCard(float column)
        {
            bool open = BaviGui.BeginSection(RootCardOpen, _rootCardTitle);
            RootCardOpen = open;
            if (open)
            {
                EditorGUI.BeginChangeCheck();
                var picked = (GameObject)BaviGui.ObjectRow(_rootContent, column, _root, typeof(GameObject), ShowRootMenu);
                if (EditorGUI.EndChangeCheck()) SetRoot(picked);
                BaviGui.EndRows();
                if (_root != null && _entries.Count > 0)
                {
                    DrawRootList();
                    int count = 0;
                    foreach (MeshEntry entry in _entries) if (entry.IsEditing && entry.Renderer != null) count++;
                    _checkedButton.text = $"Edit Checked Meshes ({count})";
                    _checkedButton.tooltip = count > 0 ? "Enters edit mode on the ticked meshes." : "Tick meshes in the list first.";
                    if (ButtonAtRight(_checkedButton, count > 0, primary: false))
                    {
                        EnterEditMode();
                        if (MeshEditorSession.IsActive) GUIUtility.ExitGUI();
                    }
                }
                else if (_root != null && string.IsNullOrEmpty(_entryError))
                {
                    var none = new CommonRow(BaviGui.RowRect());
                    none.Left(BaviGui.LabelInBox(column));
                    GUI.Label(BaviGui.Middle(none.Rest, BaviGui.LineHeight), "No mesh under this root.", BaviGui.DimLabelStyle);
                }
                if (_entryErrorFromRoot) EntryErrorLine();
            }
            BaviGui.EndSection(open);
        }

        void SetRoot(GameObject root)
        {
            _root = root;
            _rootFolded.Clear();
            DiscoverMeshes();
            if (!string.IsNullOrEmpty(_entryError)) _entryErrorFromRoot = true;
        }

        /// <summary>The root's ⋮: the items every window's root has (ObjectRowMenus).</summary>
        void ShowRootMenu() => ObjectRowMenus.ShowRoot(_root, null, root =>
        {
            SetRoot(root);
            Repaint();
        }, () =>
        {
            SoftRefreshMeshes();
            Repaint();
        }, "Find Meshes Again");

        void DrawRootList()
        {
            _rootList ??= new FixedList(RootListRowsPref, 8) { EmptyText = "No mesh under this root.", NoMatchText = "No mesh matches the search." };
            _rootList.Searchable = _entries.Count > 6;
            _rootList.SearchRowRight = (ref CommonRow r) =>
            {
                if (GUI.Button(BaviGui.Middle(r.Right(44f), BaviGui.LineHeight), _noneContent, EditorStyles.miniButton))
                    foreach (int i in _rootList.Shown) _entries[i].IsEditing = false;
                if (GUI.Button(BaviGui.Middle(r.Right(36f), BaviGui.LineHeight), _allContent, EditorStyles.miniButton))
                    foreach (int i in _rootList.Shown) _entries[i].IsEditing = true;
            };

            // Under their outfits, as every list of meshes is (page 37, 2.1.0), when there is more than one.
            _rootOutfits.Refresh(_root.transform, null);
            bool headings = RootHeadingCount() > 1;
            _rootList.HeadingOf = headings ? i => _rootOutfits.Of(_entries[i].Renderer).Key : (Func<int, string>)null;
            _rootList.HeadingClosed = headings ? key => _rootFolded.Contains(key) : (Func<string, bool>)null;
            _rootList.DrawHeading = headings ? DrawRootOutfit : (Action<Rect, string, List<int>>)null;
            _rootList.Draw(_entries.Count,
                (i, text) => _entries[i].Renderer != null && _entries[i].Renderer.name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0,
                (r, i) => DrawRootRow(r, i, headings));
        }

        int RootHeadingCount()
        {
            var keys = new HashSet<string>();
            foreach (MeshEntry entry in _entries) keys.Add(_rootOutfits.Of(entry.Renderer).Key);
            return keys.Count;
        }

        /// <summary>An outfit's line: the fold arrow, a tick for all its meshes (mixed while some are ticked), its name, and while folded what it holds.</summary>
        void DrawRootOutfit(Rect r, string key, List<int> shown)
        {
            OutfitHeadings.Heading outfit = _rootOutfits.ByKey(key);
            var rows = new List<int>();
            for (int i = 0; i < _entries.Count; i++)
                if (_rootOutfits.Of(_entries[i].Renderer).Key == key) rows.Add(i);
            bool folded = _rootFolded.Contains(key);
            CommonRow line = OutfitHeadings.Line(r);
            if (OutfitHeadings.FoldArrow(ref line, !folded))
            {
                if (folded) _rootFolded.Remove(key); else _rootFolded.Add(key);
            }
            Rect tick = line.Left(16f);
            // The outfit line's ⋮, as the transfer windows' Meshes lists have it (page 37 rule 12).
            if (BaviGui.RowMenuButton(line.Right(18f)))
            {
                var menu = new GenericMenu();
                var mine = new HashSet<int>(rows);
                menu.AddItem(new GUIContent("Tick Only This Outfit"), false, () =>
                {
                    for (int i = 0; i < _entries.Count; i++) _entries[i].IsEditing = mine.Contains(i) && _entries[i].Renderer != null;
                    Repaint();
                });
                if (outfit.Top != null) menu.AddItem(new GUIContent("Select in Hierarchy"), false, () => OutfitHeadings.SelectInHierarchy(outfit));
                else menu.AddDisabledItem(new GUIContent("Select in Hierarchy"));
                menu.ShowAsContext();
            }
            line.Right(2f);
            int ticked = 0;
            foreach (int i in rows) if (_entries[i].IsEditing) ticked++;
            bool mixed = EditorGUI.showMixedValue;
            EditorGUI.showMixedValue = ticked > 0 && ticked < rows.Count;
            bool all = ticked == rows.Count && rows.Count > 0;
            bool on = EditorGUI.Toggle(BaviGui.Middle(tick, 16f), all);
            EditorGUI.showMixedValue = mixed;
            if (on != all) foreach (int i in rows) _entries[i].IsEditing = ticked < rows.Count;
            line.Left(4f);
            if (folded)
            {
                string holds = rows.Count == 1 ? "1 mesh" : rows.Count + " meshes";
                Rect count = line.Right(Mathf.Min(BaviGui.Fit(BaviGui.DimMiniRightStyle, holds, 4f), line.Width * 0.4f));
                GUI.Label(BaviGui.Middle(count, BaviGui.LineHeight), holds, BaviGui.DimMiniRightStyle);
            }
            OutfitHeadings.Name(ref line, outfit.Name, outfit.Badge, $"{rows.Count} {(rows.Count == 1 ? "mesh" : "meshes")} of this outfit");
        }

        /// <summary>A mesh: its tick, its name (the path in the tooltip), and its size in gray.</summary>
        void DrawRootRow(Rect r, int index, bool indented)
        {
            MeshEntry entry = _entries[index];
            BaviGui.DrawRowBackground(r, false);
            // Under its outfit, the tick right under the outfit's (past the fold arrow), as the Apply review indents.
            float indent = indented ? 26f : 4f;
            var row = new CommonRow(new Rect(r.x + indent, r.y, r.width - 4f - indent, r.height));
            Rect tick = row.Left(16f);
            if (BaviGui.RowMenuButton(row.Right(18f))) ShowRootRowMenu(index);
            Mesh mesh = GetMeshFromRenderer(entry.Renderer);
            string note = mesh == null ? "no mesh" : mesh.blendShapeCount > 0
                ? $"{mesh.vertexCount:N0} vertices · {mesh.blendShapeCount} shapes" : $"{mesh.vertexCount:N0} vertices";
            Rect noteRect = row.Right(Mathf.Min(BaviGui.Fit(BaviGui.DimMiniRightStyle, note, 2f), row.Width * 0.5f));
            BaviGui.FittedLabel(BaviGui.Middle(noteRect, BaviGui.LineHeight), note, BaviGui.DimMiniRightStyle);
            entry.IsEditing = GUI.Toggle(BaviGui.Middle(tick, 16f), entry.IsEditing, GUIContent.none);
            string name = entry.Renderer != null ? entry.Renderer.name : "Missing renderer";
            BaviGui.FittedLabel(row.Rest, name, BaviGui.RowNameStyle, RendererPath(entry.Renderer));
            // The name ticks, as a toggle's label does (the list does not select).
            Event e = Event.current;
            if (e.type == EventType.MouseDown && e.button == 0 && row.Rest.Contains(e.mousePosition))
            {
                entry.IsEditing = !entry.IsEditing;
                e.Use();
            }
        }

        /// <summary>A mesh row's ⋮: tick it alone, or find it in the Hierarchy.</summary>
        void ShowRootRowMenu(int index)
        {
            MeshEntry entry = _entries[index];
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Tick Only This Mesh"), false, () =>
            {
                foreach (MeshEntry other in _entries) other.IsEditing = other == entry;
                Repaint();
            });
            if (entry.Renderer != null)
                menu.AddItem(new GUIContent("Select in Hierarchy"), false, () =>
                {
                    if (entry.Renderer == null) return;
                    UnityEditor.Selection.activeGameObject = entry.Renderer.gameObject;
                    EditorGUIUtility.PingObject(entry.Renderer.gameObject);
                });
            else menu.AddDisabledItem(new GUIContent("Select in Hierarchy"));
            menu.ShowAsContext();
        }
    }
}
