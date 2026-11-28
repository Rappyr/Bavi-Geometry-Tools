using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.Shapes;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

namespace BaviGeometry.MeshEditor.UI
{
    /// <summary>
    /// Mesh sections: one framed section per mesh in edit mode. Its header works while the
    /// section is collapsed and holds, in one row: the box that says whether edits reach this
    /// mesh, the name, an unsaved dot, what the mesh receives edits on, and its material limit.
    /// The body holds only what differs per mesh. Shared settings sit above the sections; the
    /// shared weight tools sit below them.
    /// </summary>
    public partial class MeshEditorWindow
    {
        // UI state belongs to a renderer, just like its shape document and groups.
        sealed class MeshPanelState
        {
            public bool Expanded = true;
            public bool CombineOpen;
            public string ShapeFilter = "";
            [NonSerialized] public SearchField Search;
            public Vector2 _mixerScrollPos;
            public List<MixerEntry> _mixerEntries = new List<MixerEntry>();
            public Renderer _mixerPopulatedFor;
            public string _mixedShapeName = "MixedShape";
            public bool _mixerSplitOutput;
            public bool _mixerDirty;
            public int _lastPreviewedActiveShape = int.MinValue;
            public Vector2 _vgroupScrollPos;
            // List sizing: measured content and the user-dragged limit (see MeshEditorWindow.Lists).
            // A limit of 0 means "not read yet"; EditorPrefs cannot be read while the window is
            // being constructed during a domain reload, so it is resolved on first draw.
            public float ShapeListContent;
            public float ShapeListLimit;
            public float GroupListContent;
            public float GroupListLimit;
        }

        readonly Dictionary<Renderer, MeshPanelState> _meshPanels = new Dictionary<Renderer, MeshPanelState>();
        MeshPanelState _panel = new MeshPanelState();
        Vector2 _meshSectionScroll;
        // Why the last entry failed (MeshEditorWindow.Entry), shown under the card that tried it.
        string _entryError;
        // Shared by every section: one slider range for all shape lists.
        int _mixerRangeIndex;
        Vector2 _mixerScrollPos { get => _panel._mixerScrollPos; set => _panel._mixerScrollPos = value; }
        List<MixerEntry> _mixerEntries { get => _panel._mixerEntries; set => _panel._mixerEntries = value; }
        Renderer _mixerPopulatedFor { get => _panel._mixerPopulatedFor; set => _panel._mixerPopulatedFor = value; }
        string _mixedShapeName { get => _panel._mixedShapeName; set => _panel._mixedShapeName = value; }
        bool _mixerSplitOutput { get => _panel._mixerSplitOutput; set => _panel._mixerSplitOutput = value; }
        bool _mixerDirty { get => _panel._mixerDirty; set => _panel._mixerDirty = value; }
        int _lastPreviewedActiveShape { get => _panel._lastPreviewedActiveShape; set => _panel._lastPreviewedActiveShape = value; }
        Vector2 _vgroupScrollPos { get => _panel._vgroupScrollPos; set => _panel._vgroupScrollPos = value; }

        MeshPanelState PanelFor(Renderer renderer)
        {
            if (!_meshPanels.TryGetValue(renderer, out var panel))
                _meshPanels[renderer] = panel = new MeshPanelState {
                    _mixerSplitOutput = EditorPrefs.GetBool("BMeshEditor_MixerSplitOutput", false)
                };
            return panel;
        }

        static string RendererPath(Renderer renderer)
        {
            if (renderer == null) return "Missing renderer";
            string path = renderer.name;
            for (var parent = renderer.transform.parent; parent != null; parent = parent.parent)
                path = parent.name + "/" + path;
            return path;
        }

        const string SyncShapesPref = "BMeshEditor_SyncShapeSelectionByName";
        // The session the preferences were applied to; let go when it ends (OnSessionEnded).
        MeshEditorSession _prefsAppliedTo;

        // ── Header text ──

        /// <summary>The mesh's current edit target, as the header dropdown shows it.</summary>
        internal static string OwnerTargetName(MeshEditOwner owner)
        {
            ShapeCursor cursor = owner.Shapes.Cursor;
            if (cursor.IsBasis) return "Basis";
            ShapeChannel channel = owner.Shapes.FindById(cursor.Id);
            return channel == null ? "Basis" : channel.Name;
        }

        /// <summary>The edit target as the section header shows it, where space is short.</summary>
        internal static string ShortTargetName(MeshEditOwner owner)
        {
            // The full name was "Basis (base mesh)" until 2.1.0's wording review; both are "Basis" now.
            return OwnerTargetName(owner);
        }

        /// <summary>The group weight brushes paint on this mesh, as the header dropdown shows it.</summary>
        internal static string OwnerGroupName(MeshEditOwner owner)
        {
            VertexGroup group = owner.Groups.ActiveGroup;
            return group == null ? "No group" : string.IsNullOrEmpty(group.Name) ? "(unnamed)" : group.Name;
        }

        /// <summary>What the section header's box says in each state.</summary>
        internal static string EditsReachTooltip(bool on) => on
            ? "Edits reach this mesh. Sculpt brushes, transforms, weight brushes, fills and the Weight Tools "
              + "may change it. Untick to leave this mesh alone — it keeps its shapes, its vertex groups, its "
              + "edit target and its unsaved edits, and it is still saved."
            : "Edits do not reach this mesh. Sculpt brushes, transforms, weight brushes, fills and the Weight "
              + "Tools all skip it, and the scene cannot select its vertices. Its unsaved edits stay on screen, "
              + "stay listed and are still saved. Tick to edit it again.";

        // GenericMenu reads "/" as a submenu separator, so a shape named "Eye/Blink" would
        // otherwise vanish into a submenu. Show a division slash instead of renaming anything.
        static string MenuSafeShapeName(string name) =>
            string.IsNullOrEmpty(name) ? "(unnamed)" : name.Replace('/', '∕');

        // ── Header menus ──

        void ShowOwnerTargetMenu(MeshEditorSession session, MeshEditOwner owner, Rect under)
        {
            var menu = new GenericMenu();
            ShapeCursor current = owner.Shapes.Cursor;
            AddOwnerTargetItem(menu, session, owner.Id, new GUIContent("Basis"),
                current.IsBasis, ShapeCursor.Basis);
            if (owner.Shapes.Channels.Count > 0) menu.AddSeparator(string.Empty);
            // GenericMenu keeps only the first item of a repeated label, so number any
            // repeat rather than leave that shape unreachable from here.
            var used = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < owner.Shapes.Channels.Count; i++)
            {
                ShapeChannel channel = owner.Shapes.Channels[i];
                string label = MenuSafeShapeName(channel.Name);
                if (!used.Add(label)) label = $"{label} ({i})";
                AddOwnerTargetItem(menu, session, owner.Id, new GUIContent(label),
                    current.IsChannel && current.Id == channel.Id, ShapeCursor.Channel(channel.Id));
            }
            menu.DropDown(under);
        }

        void AddOwnerTargetItem(GenericMenu menu, MeshEditorSession session, int ownerId,
            GUIContent label, bool on, ShapeCursor cursor)
        {
            menu.AddItem(label, on, () =>
            {
                // The menu resolves after this GUI pass; the session may be gone by then.
                if (MeshEditorSession.Instance != session) return;
                if (ownerId < 0 || ownerId >= session.EditSet.Owners.Count) return;
                session.SwitchOwnerCursor(ownerId, cursor);
                SceneView.RepaintAll();
                Repaint();
            });
        }

        void ShowOwnerGroupMenu(MeshEditorSession session, MeshEditOwner owner, Rect under)
        {
            var menu = new GenericMenu();
            int active = owner.Groups.ActiveIndex;
            AddOwnerGroupItem(menu, session, owner.Id, new GUIContent("No group"), active < 0, -1);
            if (owner.Groups.Groups.Count > 0) menu.AddSeparator(string.Empty);
            var used = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < owner.Groups.Groups.Count; i++)
            {
                VertexGroup group = owner.Groups.Groups[i];
                string folder = group.Type == VertexGroupType.Bone ? "Bones/" : group.Type == VertexGroupType.Mask ? "Masks/" : "Custom/";
                string label = folder + MenuSafeShapeName(group.Name);
                if (!used.Add(label)) label = $"{label} ({i})";
                AddOwnerGroupItem(menu, session, owner.Id, new GUIContent(label), i == active, i);
            }
            menu.DropDown(under);
        }

        void AddOwnerGroupItem(GenericMenu menu, MeshEditorSession session, int ownerId,
            GUIContent label, bool on, int groupIndex)
        {
            menu.AddItem(label, on, () =>
            {
                if (MeshEditorSession.Instance != session) return;
                if (ownerId < 0 || ownerId >= session.EditSet.Owners.Count) return;
                // In One list a mesh's own Painting menu is that mesh's choice alone (an AAO-merged mesh's two Hips, say);
                // the rows choose for every mesh.
                if (ShowsGroups && session.UsesOneGroupList)
                {
                    session.EditSet.Owners[ownerId].Groups.ActiveIndex = groupIndex;
                    session.OneListOwnChoice(ownerId);   // Add missing bone groups leaves its choice alone
                    session.MarkOverlayDirty();
                }
                else session.SetActiveGroup(ownerId, groupIndex);
                SceneView.RepaintAll();
                Repaint();
            });
        }

        // ── Context ──

        void UpdateGroupVisualization(MeshEditorSession session)
        {
            bool paintTool = MeshEditorSceneViewHandler.IsWeightPaintTool(session.ActiveTool);
            bool show = ShowsGroups || paintTool;
            if (show == session.ShowGroupWeights) return;
            session.ShowGroupWeights = show;
            session.MarkOverlayDirty();
            SceneView.RepaintAll();
        }

        EditorTool _lastSeenTool;
        bool _toolSeen;

        /// <summary>
        /// Picking a tool of the other kind opens the matching view (a weight tool opens the
        /// group view used last), so the view describes the kind of edit in hand. Only a change
        /// of kind does this; switching the view by hand afterwards is left alone.
        /// </summary>
        void FollowToolWithTab(MeshEditorSession session)
        {
            // The tab may only change before layout, never between layout and repaint.
            if (Event.current.type != EventType.Layout) return;
            if (session.RequestBonesView) { session.RequestBonesView = false; _view = WindowView.Bones; }
            EditorTool tool = session.ActiveTool;
            if (!_toolSeen) { _toolSeen = true; _lastSeenTool = tool; return; }
            if (tool == _lastSeenTool) return;
            EditFamily? family = MeshEditorSession.ToolFamily(tool);
            if (family != null && family != MeshEditorSession.ToolFamily(_lastSeenTool))
                _view = ViewForTool(_view, _lastGroupView, family.Value);
            _lastSeenTool = tool;
        }

        static WindowView ViewForTool(WindowView current, WindowView lastGroupView, EditFamily family)
        {
            if (family == EditFamily.Geometry) return WindowView.Blendshapes;
            return current == WindowView.Blendshapes ? lastGroupView : current;
        }

        /// <summary>OnGUI's call while a session is active: the window's preferences, applied once per session.</summary>
        internal void ApplySessionPrefs(MeshEditorSession session)
        {
            if (_prefsAppliedTo == session) return;
            _prefsAppliedTo = session;
            _toolSeen = false;
            _ownerUnsaved.Clear();
            session.SyncShapeSelectionByName = EditorPrefs.GetBool(SyncShapesPref, false);
        }

        // ── Options bar above the sections ──

        static readonly GUIContent _syncTargetsContent = new GUIContent("Sync targets by name",
            "Selecting a shape on one mesh switches all other meshes to their matching shape by name. " +
            "Meshes without that shape keep their current target. Preview sliders stay independent.");
        static readonly GUIContent _syncGroupsContent = new GUIContent("Sync groups by name",
            "Selecting, locking or unlocking a group on one mesh does the same to the group of that name on every other " +
            "mesh. A mesh without that group has no group selected, so brushes never paint an unrelated group there.");
        static readonly GUIContent _rangeContent = new GUIContent("Slider range", "The range of every shape slider");
        static readonly GUIContent _reachContent = new GUIContent("Edits reach",
            "Controls which meshes are affected by edits. Each checkbox mirrors that mesh's toggle in its section header.");
        readonly GUIContent _reachButtonContent = new GUIContent();
        static readonly GUIContent _acrossMeshesContent = new GUIContent("Paint across meshes",
            "When on, brush strokes and flood fills affect every mesh edits reach within " +
            "the brush radius around the hit point, so painting a shirt can also reach " +
            "the body underneath. When off, only the mesh under the cursor is painted.");
        static Texture _acrossIcon, _underCursorIcon;
        static Texture AcrossMeshesIcon => _acrossIcon ??= EditorGUIUtility.IconContent("d_Mesh Icon").image
            ?? EditorGUIUtility.IconContent("Mesh Icon").image;
        static Texture UnderCursorIcon => _underCursorIcon ??= EditorGUIUtility.IconContent("Grid.PaintTool").image;
        readonly GUIContent _rangeButtonContent = new GUIContent();
        static Texture _linkedIcon, _unlinkedIcon;
        static Texture LinkedIcon => _linkedIcon ??= EditorGUIUtility.IconContent("Linked").image;
        static Texture UnlinkedIcon => _unlinkedIcon ??= EditorGUIUtility.IconContent("Unlinked").image;

        const float OptionsBarHeight = 32f;

        /// <summary>
        /// The open tab's options in one recessed bar: the sync switch, Paint across meshes and
        /// Edits reach (two or more meshes), the Options menu, and the shared slider range on the
        /// Blendshapes tab. When space runs out the range drops its label first, then Edits reach
        /// its own, then Options its text.
        /// </summary>
        void DrawOptionsBar(MeshEditorSession session)
        {
            bool multi = session.EditSet.Owners.Count > 1;
            bool shapes = !ShowsGroups;
            Rect strip = GUILayoutUtility.GetRect(0f, OptionsBarHeight, GUILayout.ExpandWidth(true));
            var box = new Rect(strip.x + 6f, strip.y + 3f, strip.width - 12f, strip.height - 6f);
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(box, InsetFill);
                DrawFrame(box);
            }
            var row = new RowCutter(new Rect(box.x + 4f, box.y, box.width - 8f, box.height));

            GUIContent sync = shapes ? _syncTargetsContent : _syncGroupsContent;
            string rangeText = _rangeLabels[_mixerRangeIndex];
            // One list (Docs/50), Bones and Masks: its pill first. Edits reach stays: the mesh lines that hold the ticks start folded.
            float oneListWidth = !shapes && multi ? IconPillWidth(IconPillToggle, _oneListContent.text) + Gap : 0f;
            bool oneList = oneListWidth > 0f && MeshEditorSession.OneGroupList;
            float syncWidth = (multi ? IconPillWidth(IconPillToggle, sync.text) + Gap : 0f) + oneListWidth;
            // Only a session with two or more meshes can paint across them.
            float acrossWidth = !shapes && multi ? IconPillWidth(IconPillToggle, _acrossMeshesContent.text) + Gap : 0f;
            float rangeLong = shapes ? Fit(EditorStyles.miniPullDown, _rangeContent.text + ": " + rangeText, 4f) + Gap : 0f;
            float rangeShort = shapes ? Fit(EditorStyles.miniPullDown, rangeText, 4f) + Gap : 0f;
            // Two of the four reach labels are a mesh name, so both forms are capped and the text
            // is ellipsized into whatever the cut gives it.
            bool reach = multi;
            string reachText = reach ? MeshReachPopup.Label(session) : string.Empty;
            string reachTiny = reach ? MeshReachPopup.ShortLabel(session) : string.Empty;
            float reachCap = row.Width * 0.45f;
            float reachLong = reach ? Mathf.Min(Fit(EditorStyles.miniPullDown, _reachContent.text + ": " + reachText, 4f), reachCap) + Gap : 0f;
            float reachShort = reach ? Mathf.Min(Fit(EditorStyles.miniPullDown, reachText, 4f), reachCap) + Gap : 0f;
            float reachTinyWidth = reach ? Fit(EditorStyles.miniPullDown, reachTiny, 4f) + Gap : 0f;
            float optionsLong = OptionsButtonWidth(true), optionsShort = OptionsButtonWidth(false);
            bool rangeLabel = syncWidth + acrossWidth + reachLong + optionsLong + rangeLong <= row.Width;
            float rangeWidth = rangeLabel ? rangeLong : rangeShort;
            bool reachLabel = syncWidth + acrossWidth + reachLong + optionsLong + rangeWidth <= row.Width;
            // Edits reach gives way, down to an ellipsis if it must: Options is the way to every
            // menu in the window and may never be squeezed off the bar by a long mesh name.
            float reachRoom = Mathf.Max(0f, row.Width - syncWidth - acrossWidth - rangeWidth - optionsShort);
            float reachWidth = reach ? Mathf.Min(reachLabel ? reachLong : reachShort, reachRoom) : 0f;
            // Below the short form there is a shorter one that still says something: "2/3" reads,
            // where an ellipsized "2 of 3 me…" cut to 40 px does not.
            bool reachTinyOnly = reach && reachWidth < reachTinyWidth * 1.4f;
            if (reachTinyOnly) reachWidth = Mathf.Min(reachTinyWidth, reachRoom);
            // With One list's pill too, a narrow bar may have no room even for "2/3": the pill goes rather than overlap its
            // neighbor (the ticks stay under each section's Meshes).
            if (reach && oneList && reachRoom < reachTinyWidth) { reach = false; reachWidth = 0f; }
            bool optionsText = syncWidth + acrossWidth + reachWidth + optionsLong + rangeWidth <= row.Width;

            if (shapes)
            {
                Rect range = Middle(row.Right(rangeWidth - Gap), LineHeight);
                _rangeButtonContent.text = rangeLabel ? _rangeContent.text + ": " + rangeText : rangeText;
                _rangeButtonContent.tooltip = _rangeContent.tooltip;
                if (EditorGUI.DropdownButton(range, _rangeButtonContent, FocusType.Keyboard, EditorStyles.miniPullDown))
                    ShowRangeMenu(range);
            }
            if (oneListWidth > 0f) DrawOneListSwitch(row.Left(oneListWidth - Gap));
            if (multi) DrawSyncSwitch(session, row.Left(syncWidth - oneListWidth - Gap), sync);
            if (acrossWidth > 0f) DrawAcrossMeshesSwitch(row.Left(acrossWidth - Gap));
            if (reach) DrawReachDropdown(session, row.Left(reachWidth - Gap),
                reachLabel && !reachTinyOnly, reachTinyOnly ? reachTiny : reachText);
            DrawOptionsButton(row.Left(optionsText ? optionsLong : optionsShort), session, optionsText);
        }

        /// <summary>Which meshes edits reach: the count, and the checklist behind it.</summary>
        void DrawReachDropdown(MeshEditorSession session, Rect r, bool withLabel, string text)
        {
            Rect button = Middle(r, LineHeight);
            _reachButtonContent.text = Ellipsize(withLabel ? _reachContent.text + ": " + text : text,
                EditorStyles.miniPullDown, button.width);
            _reachButtonContent.tooltip = _reachContent.tooltip;
            if (EditorGUI.DropdownButton(button, _reachButtonContent, FocusType.Keyboard, EditorStyles.miniPullDown))
                PopupWindow.Show(button, new MeshReachPopup(session));
        }

        /// <summary>True when no mesh takes edits at all, so every scene tool would do nothing.</summary>
        static bool NoMeshTakesEdits(MeshEditorSession session)
        {
            foreach (var owner in session.EditSet.Owners)
                if (owner.Editable) return false;
            return true;
        }

        /// <summary>
        /// Whether a stroke reaches every mesh edits reach. The stored setting is the opposite one
        /// ("paint only the mesh under the cursor"), so what a user chose before still holds.
        /// </summary>
        void DrawAcrossMeshesSwitch(Rect r)
        {
            bool across = !MeshEditorSession.PaintUnderCursorOnly;
            EditorGUI.BeginChangeCheck();
            bool now = IconPillToggleButton(r, across, _acrossMeshesContent, across ? AcrossMeshesIcon : UnderCursorIcon);
            if (!EditorGUI.EndChangeCheck() || now == across) return;
            MeshEditorSession.ChoosePaintUnderCursorOnly(!now);
            SceneView.RepaintAll();
        }

        void ShowRangeMenu(Rect under)
        {
            var menu = new GenericMenu();
            for (int i = 0; i < _rangeLabels.Length; i++)
            {
                int index = i;
                menu.AddItem(new GUIContent(_rangeLabels[i]), i == _mixerRangeIndex, () => { _mixerRangeIndex = index; Repaint(); });
            }
            menu.DropDown(under);
        }

        void DrawSyncSwitch(MeshEditorSession session, Rect r, GUIContent content)
        {
            bool current = !ShowsGroups ? session.SyncShapeSelectionByName : session.SyncActiveGroupByName;
            EditorGUI.BeginChangeCheck();
            bool sync = IconPillToggleButton(r, current, content, current ? LinkedIcon : UnlinkedIcon);
            if (!EditorGUI.EndChangeCheck() || sync == current) return;
            if (!ShowsGroups)
            {
                session.SyncShapeSelectionByName = sync;
                EditorPrefs.SetBool(SyncShapesPref, sync);
                if (sync)
                {
                    var source = session.EditSet.Owners[session.FocusedOwnerId];
                    session.SyncOwnerCursorsByName(source.Id, source.Shapes.Cursor);
                }
            }
            else
            {
                session.SyncActiveGroupByName = sync;
                MeshEditorSession.SyncActiveGroupByNameDefault = sync;
                if (sync) session.SyncActiveGroupsByName(session.FocusedOwnerId);
            }
            SceneView.RepaintAll();
        }

        // ── Sections ──

        /// <summary>
        /// The meshes in the order their sections are drawn: each existing mesh, then the meshes made
        /// from it this session (Separate, Copy Selection to New Mesh), right under it (Docs/24).
        /// </summary>
        internal static List<MeshEditOwner> SectionOrder(MeshEditorSession session)
        {
            var order = new List<MeshEditOwner>(session.EditSet.Owners.Count);
            foreach (var owner in session.EditSet.Owners)
            {
                if (owner.IsNew) continue;
                order.Add(owner);
                foreach (var made in session.EditSet.Owners)
                    if (made.IsNew && made.FamilyParentId == owner.Id) order.Add(made);
            }
            // A new mesh whose family is not in the session (never, today) is still drawn.
            foreach (var owner in session.EditSet.Owners) if (!order.Contains(owner)) order.Add(owner);
            return order;
        }

        void DrawMeshSections(MeshEditorSession session)
        {
            bool multi = session.EditSet.Owners.Count > 1;
            // Unticking every mesh is one click in the checklist and undo does not bring it back,
            // so the window says what happened rather than letting every brush do nothing quietly.
            bool oneList = ShowsGroups && session.UsesOneGroupList;
            if (multi && NoMeshTakesEdits(session))
            {
                EditorGUILayout.BeginVertical(CardOuterStyle);
                EditorGUILayout.HelpBox(oneList ? "No mesh takes edits. Tick a mesh under Meshes in its section, or pick meshes in the reach menu above (it says \"No meshes\")."
                    : "No mesh takes edits. Tick a mesh in its section header, or pick meshes in the reach menu above (it says \"No meshes\").", MessageType.None);
                EditorGUILayout.EndVertical();
            }
            // A mask One list blocked a mesh with is let go once nothing chooses it (One list off, the mask deleted).
            if (multi && Event.current.type == EventType.Layout) session.SettleBlockedMasks();
            // The per-mesh lists in the sections One list uses (an avatar, each outfit), when the meshes come from two or more.
            List<OneListModel.Section> groups = oneList || !multi ? null : MeshGroups(session);
            if (groups != null && groups.Count < 2) groups = null;
            if (!multi) _allSearch = string.Empty;
            if (Event.current.type == EventType.Layout)
            {
                ReadSearchMatches(session);
                PrepareReveal(session, oneList, groups);
            }
            if (multi) DrawFoldAllBar(session, oneList, groups);
            _meshSectionScroll = EditorGUILayout.BeginScrollView(_meshSectionScroll);
            EditorGUILayout.BeginVertical(new GUIStyle { padding = new RectOffset(6, 6, 0, 6) });
            // One list (Docs/50): the Bones and Masks views as one section per armature.
            if (oneList) DrawOneListSections(session);
            else if (groups != null) DrawMeshGroups(session, groups);
            else foreach (var owner in SectionOrder(session)) if (SearchShows(owner.Id)) DrawMeshSection(session, owner, multi);
            if (Searching && _searchMatches.Count == 0)
            {
                Rect none = GUILayoutUtility.GetRect(0f, RowHeight, GUILayout.ExpandWidth(true));
                GUI.Label(new Rect(none.x + 8f, none.y, none.width - 8f, none.height), NoMatchText(), DimLabelStyle);
            }
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndScrollView();
            // A reveal whose target was not drawn (a search hides it) is let go after a few repaints.
            if (_revealOwner >= 0 && Event.current.type == EventType.Repaint && ++_revealRepaints > 3) _revealOwner = -1;
        }

        /// <summary>One mesh's section: its header line and, open, its list. While a search is typed every mesh with a match shows its list.</summary>
        void DrawMeshSection(MeshEditorSession session, MeshEditOwner owner, bool multi)
        {
            var panel = PanelFor(owner.Renderer);
            bool clicked = Event.current.type == EventType.MouseDown && Event.current.button == 0;
            var pointer = Event.current.mousePosition;
            Rect section = EditorGUILayout.BeginVertical(FrameStyle);
            bool revealing = _revealOwner == owner.Id && Event.current.type == EventType.Repaint;
            DrawSectionHeader(session, owner, panel);
            if (panel.Expanded || Searching)
            {
                // A mesh edits do not reach is drawn faded: its lists still work, but the
                // scene tools leave it alone.
                Color color = GUI.color;
                if (multi && !owner.Editable) GUI.color = new Color(color.r, color.g, color.b, color.a * FadedAlpha);
                try
                {
                    EditorGUILayout.BeginVertical(BodyStyle);
                    RunOwnerPanel(session, owner.Id, () =>
                    {
                        if (ShowsGroups) DrawVertexGroupsTab(); else DrawBlendshapesTab();
                    });
                    EditorGUILayout.EndVertical();
                }
                finally { GUI.color = color; }
            }
            EditorGUILayout.EndVertical();
            DrawFrame(section);
            if (revealing) FinishReveal(section.y);
            // Only interaction changes which mesh receives scene shortcuts.
            // Merely repainting or collapsing sections never changes edit targets.
            if (clicked && section.Contains(pointer)) session.FocusOwner(owner.Id);
            EditorGUILayout.Space(6);
        }

        // The per-mesh lists' sections: their own fold, apart from One list's (a section folded in Blendshapes stays open in Bones).
        readonly Dictionary<string, OneListSectionState> _meshGroupStates = new Dictionary<string, OneListSectionState>();

        /// <summary>
        /// The meshes by section (<see cref="MeshEditorSession.OneListSectionOf"/>), in section order. A mesh made this
        /// session (Separate) stays in the section of the mesh it was made from, right under it, as the order has it.
        /// </summary>
        internal static List<OneListModel.Section> MeshGroups(MeshEditorSession session)
        {
            var owners = session.EditSet.Owners;
            return OneListModel.Group(SectionOrder(session), o =>
            {
                for (int step = 0; step < 8 && o.IsNew && o.FamilyParentId >= 0 && o.FamilyParentId < owners.Count; step++)
                    o = owners[o.FamilyParentId];
                return session.OneListSectionOf(o);
            });
        }

        OneListSectionState MeshGroupState(string key)
        {
            if (!_meshGroupStates.TryGetValue(key, out OneListSectionState state)) _meshGroupStates[key] = state = new OneListSectionState();
            return state;
        }

        /// <summary>The per-mesh sections under a heading per avatar and outfit, each heading folding its meshes (the owner, 2026-11-26).</summary>
        void DrawMeshGroups(MeshEditorSession session, List<OneListModel.Section> groups)
        {
            foreach (OneListModel.Section group in groups)
            {
                if (Searching && !group.Owners.Exists(SearchShows)) continue;
                OneListSectionState state = MeshGroupState(group.Key);
                Rect frame = EditorGUILayout.BeginVertical(FrameStyle);
                DrawOneListHeading(session, group, state, true);
                if (state.Open || Searching)
                {
                    EditorGUILayout.BeginVertical(GroupBodyStyle);
                    foreach (int ownerId in group.Owners)
                        if (SearchShows(ownerId)) DrawMeshSection(session, session.EditSet.Owners[ownerId], true);
                    EditorGUILayout.EndVertical();
                }
                EditorGUILayout.EndVertical();
                DrawFrame(frame);
                EditorGUILayout.Space(6);
            }
        }

        static GUIStyle _groupBody;
        // The meshes' own frames sit inside the heading's, a little in from its sides; their last gap is the bottom margin.
        static GUIStyle GroupBodyStyle => _groupBody ??= new GUIStyle { padding = new RectOffset(4, 4, 4, 0) };

        /// <summary>"4 meshes", "4 meshes, 1 unticked": what a folded section holds, and meshes edits do not reach.</summary>
        static string HeldText(MeshEditorSession session, OneListModel.Section section)
        {
            int unticked = 0;
            foreach (int ownerId in section.Owners) if (!session.EditSet.Owners[ownerId].Editable) unticked++;
            return section.Owners.Count + (section.Owners.Count == 1 ? " mesh" : " meshes") + (unticked > 0 ? ", " + unticked + " unticked" : "");
        }

        // ── One search for every list (the owner's pick S-5, page 50) ──

        string _allSearch = string.Empty;
        SearchField _allSearchField;
        // The meshes whose list holds a match, read on each layout so layout and repaint draw the same meshes.
        readonly HashSet<int> _searchMatches = new HashSet<int>();

        bool Searching => !string.IsNullOrEmpty(_allSearch);

        /// <summary>A row's name matches the search above the sections (always, with no search).</summary>
        bool MatchesSearch(string name) => !Searching || (name ?? string.Empty).IndexOf(_allSearch, StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>Whether a mesh is drawn: always without a search; with one, when its list in this view holds a match.</summary>
        bool SearchShows(int ownerId) => !Searching || _searchMatches.Contains(ownerId);

        void ReadSearchMatches(MeshEditorSession session)
        {
            _searchMatches.Clear();
            if (!Searching) return;
            foreach (MeshEditOwner owner in session.EditSet.Owners)
                if (MeshMatchesSearch(owner)) _searchMatches.Add(owner.Id);
        }

        bool MeshMatchesSearch(MeshEditOwner owner)
        {
            if (ShowsGroups)
            {
                if (owner.Groups == null) return false;
                foreach (VertexGroup g in owner.Groups.Groups)
                    if (g != null && ShowsMasks == (g.Type == VertexGroupType.Mask) && MatchesSearch(g.Name)) return true;
                return false;
            }
            if (owner.Shapes == null) return false;
            foreach (var channel in owner.Shapes.Channels) if (MatchesSearch(channel.Name)) return true;
            return false;
        }

        string NoMatchText() => "No " + (!ShowsGroups ? "shape" : ShowsMasks ? "mask" : "group") + " on these meshes matches \"" + _allSearch + "\".";

        // ── Show Mesh in List (Shift+D) and D's row (the owner's picks S-3, S-6) ──

        int _revealOwner = -1;
        bool _revealRow;
        int _revealRepaints;
        MeshEditorSession _revealSession;
        int _revealSerial;

        /// <summary>
        /// On a layout, takes the session's request: opens the mesh's heading and its list (One list: its section, and
        /// for Shift+D its Meshes box), so the repaint that follows draws it and <see cref="FinishReveal"/> scrolls to it.
        /// </summary>
        void PrepareReveal(MeshEditorSession session, bool oneList, List<OneListModel.Section> groups)
        {
            // A window acts once per request; a request made before it first saw this session is not its own.
            if (_revealSession != session) { _revealSession = session; _revealSerial = session.RevealSerial; return; }
            if (_revealSerial == session.RevealSerial) return;
            _revealSerial = session.RevealSerial;
            int id = session.RevealOwnerId;
            bool row = session.RevealPaintedRow;
            if (id < 0 || id >= session.EditSet.Owners.Count) return;
            _revealOwner = id;
            _revealRow = row && ShowsGroups && !ShowsMasks;
            _revealRepaints = 0;
            MeshEditOwner owner = session.EditSet.Owners[id];
            if (oneList)
            {
                string key = session.OneListSectionOf(owner).Key;
                if (!_oneListSections.TryGetValue(key, out OneListSectionState state)) _oneListSections[key] = state = new OneListSectionState();
                state.Open = true;
                if (!_revealRow) state.MeshesOpen = true;
            }
            else
            {
                if (groups != null)
                    foreach (OneListModel.Section g in groups)
                        if (g.Owners.Contains(id)) MeshGroupState(g.Key).Open = true;
                PanelFor(owner.Renderer).Expanded = true;
            }
            Repaint();
        }

        /// <summary>Scrolls the sections so <paramref name="y"/> (in the scroll view's content) is at the top, and ends the reveal.</summary>
        void FinishReveal(float y)
        {
            _meshSectionScroll.y = Mathf.Max(0f, y - 4f);
            _revealOwner = -1;
            Repaint();
        }

        /// <summary>The painted row of the revealing mesh, drawn at <paramref name="row"/> inside its list: scrolls that list so it shows.</summary>
        static float RevealRowScroll(Rect row) => Mathf.Max(0f, row.y - RowHeight * 2f);

        // ── Expand All, Collapse All ──

        static readonly GUIContent _expandAllContent = new GUIContent("Expand All", "Open every mesh's section.");
        static readonly GUIContent _collapseAllContent = new GUIContent("Collapse All", "Fold every mesh's section to its header line.");
        static readonly GUIContent _expandAllSectionsContent = new GUIContent("Expand All", "Open every section.");
        static readonly GUIContent _collapseAllSectionsContent = new GUIContent("Collapse All", "Fold every section to its heading.");
        static readonly GUIContent _expandAllGroupsContent = new GUIContent("Expand All", "Open every section and every mesh's list.");
        static readonly GUIContent _collapseAllGroupsContent = new GUIContent("Collapse All", "Fold every section to its heading and every mesh to its header line.");

        /// <summary>
        /// Above the sections, with two or more meshes: the search for every list at the left, Expand All and Collapse All at
        /// the right (the owner, 2026-11-26: "no easy way to expand/collapse a large amount of meshes"). In One list they fold
        /// the armature sections; with the per-mesh lists under avatar and outfit headings, the headings and the meshes both.
        /// </summary>
        void DrawFoldAllBar(MeshEditorSession session, bool oneList, List<OneListModel.Section> groups)
        {
            Rect bar = GUILayoutUtility.GetRect(0f, RowHeight + 2f, GUILayout.ExpandWidth(true));
            var row = new RowCutter(new Rect(bar.x + 6f, bar.y + 1f, bar.width - 12f, bar.height - 2f));
            GUIContent collapse = oneList ? _collapseAllSectionsContent : groups != null ? _collapseAllGroupsContent : _collapseAllContent;
            GUIContent expand = oneList ? _expandAllSectionsContent : groups != null ? _expandAllGroupsContent : _expandAllContent;
            Rect collapseRect = row.Right(Fit(EditorStyles.miniButton, collapse.text, 12f));
            row.Right(2f);
            Rect expandRect = row.Right(Fit(EditorStyles.miniButton, expand.text, 12f));
            row.Right(6f);
            _allSearchField ??= new SearchField();
            string typed = _allSearchField.OnGUI(Middle(row.Rest, LineHeight), _allSearch);
            if (typed != _allSearch) { _allSearch = typed ?? string.Empty; Repaint(); }
            bool? open = null;
            if (GUI.Button(Middle(expandRect, LineHeight), expand, EditorStyles.miniButton)) open = true;
            if (GUI.Button(Middle(collapseRect, LineHeight), collapse, EditorStyles.miniButton)) open = false;
            if (open != null) FoldAll(session, open.Value);
        }

        /// <summary>Opens or folds everything the view shows: One list's sections, or every mesh and every heading.</summary>
        void FoldAll(MeshEditorSession session, bool open)
        {
            if (ShowsGroups && session.UsesOneGroupList)
                foreach (OneListSectionState s in _oneListSections.Values) s.Open = open;
            else
            {
                foreach (var owner in session.EditSet.Owners) PanelFor(owner.Renderer).Expanded = open;
                foreach (OneListModel.Section g in MeshGroups(session)) MeshGroupState(g.Key).Open = open;
            }
            Repaint();
        }

        const float EditBoxWidth = 16f;
        // How strongly a mesh is faded while edits do not reach it.
        const float FadedAlpha = 0.6f;
        static readonly GUIContent _dotContent = new GUIContent("●", "This mesh has unsaved changes. Exit and Save… lists them.");
        // Its own content, never the shared scratch: a control that sets only the tooltip would
        // otherwise inherit the previous one's text.
        static readonly GUIContent _editBoxContent = new GUIContent();
        readonly GUIContent _scratch = new GUIContent();

        /// <summary>
        /// One row: [▸][☑][Name][●] [Editing: target ▾] [Materials ▾].
        /// Widths are computed from the text so nothing is clipped; the name and the target
        /// share what is left, and both are shortened with an ellipsis when space runs out.
        /// <paramref name="asLine"/>: the same row as a mesh line of a One list section (Docs/50), without the fold, on a
        /// list row's background. Returns the row's rect.
        /// </summary>
        Rect DrawSectionHeader(MeshEditorSession session, MeshEditOwner owner, MeshPanelState panel, bool asLine = false)
        {
            bool multi = session.EditSet.Owners.Count > 1;
            Rect bar = GUILayoutUtility.GetRect(0f, asLine ? RowHeight + 2f : HeaderHeight, GUILayout.ExpandWidth(true));
            // No band for the focused mesh: the band is the painted row's (one look, one meaning; the status bar names the focus).
            if (asLine) DrawRowBackground(bar, false);
            else DrawHeaderBar(bar, panel.Expanded);
            var row = new RowCutter(new Rect(bar.x + 4f, bar.y, bar.width - 8f, bar.height));

            // Right side first: fixed or text-sized controls.
            string materials = MaterialLimitPopup.Label(owner);
            bool limited = owner.MaterialScope.Count > 0;
            Rect materialRect = row.Right(Mathf.Clamp(Fit(EditorStyles.miniPullDown, materials, 2f), 70f, 150f));

            // The name and the target pill share the rest.
            bool unsaved = OwnerUnsaved(session, owner);
            string name = owner.Renderer != null ? owner.Renderer.name : "Missing renderer";
            // A new mesh not written yet says so: the exit review writes it and keeps its object.
            if (owner.WritesNewLineage) name += " (new)";
            string pillTarget = ShowsGroups ? OwnerGroupName(owner) : ShortTargetName(owner);
            string pillText = (ShowsGroups ? "Painting: " : "Editing: ") + pillTarget;
            // rest = name + pill, after the arrow, the box, the dot and the gaps between them.
            // The box's term is gated exactly as its cut is, or a single-mesh row leaves a hole.
            float rest = row.Width - (asLine ? 0f : 12f + Gap)
                                   - (multi ? EditBoxWidth + Gap : 0f)
                                   - (unsaved ? 12f + Gap : 0f) - Gap;
            float nameWanted = Fit(NameStyle, name, 2f);
            float pillWanted = Fit(EditorStyles.miniPullDown, pillText, 2f);
            const float PillMin = 96f, PillMax = 240f, NameComfort = 110f;
            float pillWidth = Mathf.Clamp(pillWanted, PillMin, PillMax);
            float nameRoom = Mathf.Min(nameWanted, NameComfort);
            // The pill gives way to the name down to its minimum, never below.
            if (rest - pillWidth < nameRoom) pillWidth = Mathf.Max(PillMin, rest - nameRoom);
            float nameWidth = Mathf.Max(24f, Mathf.Min(rest - pillWidth, nameWanted));

            Rect pillRect = row.Right(pillWidth);
            // Left side, in draw order. The box comes before the fade, so the control that causes
            // the fade is never dimmed by it, and before the title, whose hit test uses the event.
            if (!asLine) panel.Expanded = HeaderArrow(ref row, panel.Expanded);
            if (multi) DrawEditBox(session, owner, row.Left(EditBoxWidth));
            _scratch.text = Ellipsize(name, NameStyle, nameWidth);
            _scratch.tooltip = owner.WritesNewLineage
                ? RendererPath(owner.Renderer) + "\nUnsaved new mesh: Exit and Save… writes the asset and adds its object to the scene."
                : RendererPath(owner.Renderer);
            Color content = GUI.contentColor;
            if (multi && !owner.Editable) GUI.contentColor = new Color(content.r, content.g, content.b, FadedAlpha);
            if (asLine) GUI.Label(Middle(row.Left(nameWidth), LineHeight), _scratch, NameStyle);
            else panel.Expanded = HeaderTitle(ref row, panel.Expanded, nameWidth, _scratch, NameStyle);
            GUI.contentColor = content;
            if (unsaved) GUI.Label(Middle(row.Left(12f), LineHeight), _dotContent, DotStyle);

            // Target (Blendshapes) or painted group (Bones, Masks). The "Editing:" prefix goes
            // first when space runs out; the name itself is shortened last.
            _scratch.text = pillWanted <= pillWidth ? pillText : Ellipsize(pillTarget, EditorStyles.miniPullDown, pillWidth);
            _scratch.tooltip = ShowsGroups
                ? "The vertex group on this mesh that weight brushes and fills paint to."
                : "The shape on this mesh that receives sculpt and transform edits.";
            Rect pill = Middle(pillRect, LineHeight);
            if (EditorGUI.DropdownButton(pill, _scratch, FocusType.Keyboard, EditorStyles.miniPullDown))
            {
                if (ShowsGroups) ShowOwnerGroupMenu(session, owner, pill);
                else ShowOwnerTargetMenu(session, owner, pill);
            }

            _scratch.text = Ellipsize(materials, limited ? LimitedPullDown : EditorStyles.miniPullDown, materialRect.width);
            _scratch.tooltip = limited
                ? "Scene edits on this mesh are limited to these materials. Click to change."
                : "Limit scene edits on this mesh to specific materials.";
            Rect materialButton = Middle(materialRect, LineHeight);
            if (EditorGUI.DropdownButton(materialButton, _scratch, FocusType.Keyboard, limited ? LimitedPullDown : EditorStyles.miniPullDown))
                PopupWindow.Show(materialButton, new MaterialLimitPopup(session, owner.Id));
            return bar;
        }

        /// <summary>
        /// The box that says whether edits reach this mesh. No label: the bold mesh name beside it
        /// names its subject, and no Unity list puts the word on every row.
        /// </summary>
        void DrawEditBox(MeshEditorSession session, MeshEditOwner owner, Rect r)
        {
            _editBoxContent.tooltip = EditsReachTooltip(owner.Editable);
            bool now = GUI.Toggle(Middle(r, 16f), owner.Editable, _editBoxContent, EditorStyles.toggle);
            if (now == owner.Editable) return;
            owner.Editable = now;
            session.MarkOverlayDirty();
            SceneView.RepaintAll();
        }

        // Unsaved state per mesh for the header dot. Measured at most twice a second and only
        // during layout, so the dot is never added or removed between layout and repaint.
        readonly Dictionary<int, (double time, bool dirty)> _ownerUnsaved = new Dictionary<int, (double, bool)>();

        bool OwnerUnsaved(MeshEditorSession session, MeshEditOwner owner)
        {
            _ownerUnsaved.TryGetValue(owner.Id, out var cached);
            double now = EditorApplication.timeSinceStartup;
            if (Event.current.type != EventType.Layout || (cached.time > 0 && now - cached.time < 0.5))
                return cached.dirty;
            bool dirty = owner.Groups.IsDirty || owner.SkinWeightsDirty || owner.SkinSyncPending;
            if (!dirty && !session.InOwnerContext)
                session.RunForOwner(owner.Id, () =>
                    // The same question the exit review asks: a new shape that is still empty is
                    // not an unsaved change, or every mesh would wear the dot from the moment Tab
                    // opened edit mode.
                    dirty = session.IsCursorDirty() || ShapeChangeLog.HasChangesToSave(session.Shapes, session.ShapeBaseline));
            _ownerUnsaved[owner.Id] = (now, dirty);
            return dirty;
        }

        // Used both by section drawing and delayed menus/popups. Repainting is the caller's choice.
        internal void RunOwnerPanel(MeshEditorSession session, int ownerId, Action action)
        {
            if (session == null || session != MeshEditorSession.Instance) return;
            if (ownerId < 0 || ownerId >= session.EditSet.Owners.Count) return;
            var previousPanel = _panel;
            var previousRenderer = _activeIndex >= 0 && _activeIndex < _entries.Count ? _entries[_activeIndex].Renderer : null;
            try
            {
                var renderer = session.EditSet.Owners[ownerId].Renderer;
                _activeIndex = _entries.FindIndex(e => e.Renderer == renderer);
                if (_activeIndex < 0) { SyncToActiveSession(); _activeIndex = _entries.FindIndex(e => e.Renderer == renderer); }
                _panel = PanelFor(renderer);
                session.RunForOwner(ownerId, () => { SoftRefreshMixerEntries(); action(); });
            }
            finally
            {
                _panel = previousPanel;
                _activeIndex = _entries.FindIndex(e => e.Renderer == previousRenderer);
            }
        }

        void AddOwnerItem(GenericMenu menu, GUIContent content, bool selected, GenericMenu.MenuFunction action)
        {
            var session = MeshEditorSession.Instance;
            int ownerId = session?.FocusedOwnerId ?? -1;
            menu.AddItem(content, selected, () =>
            {
                if (session == null) { action(); return; }
                if (MeshEditorSession.Instance != session) return;
                RunOwnerAction(session, ownerId, action);
            });
        }

        internal void RunOwnerAction(MeshEditorSession session, int ownerId, GenericMenu.MenuFunction action)
        {
            RunOwnerPanel(session, ownerId, () => action());
            if (MeshEditorSession.Instance == session) session.FocusOwner(ownerId);
            Repaint();
        }
    }
}
