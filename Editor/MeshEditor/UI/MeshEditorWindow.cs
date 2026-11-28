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
    /// The Mesh Editor window (titled "Geometry Editor" until 2.0.69): hierarchy entry, an optional root picker,
    /// a command bar for adding to several meshes at once, and per-mesh sections in the
    /// Blendshapes, Bones and Masks views.
    /// </summary>
    public partial class MeshEditorWindow : EditorWindow
    {
        GameObject _root;
        List<MeshEntry> _entries = new List<MeshEntry>();
        int _activeIndex = -1;

        string[] _blendShapeNames;

        // Output folder
        string _outputFolder;

        // Settings
        bool _sliderSnapping = true;
        float _snapThreshold = 4f;
        bool _overwriteCheck = true;
        float _defaultWeight = 100f;

        // What the sections list. One choice for the whole window, so switching between bones
        // and masks is one click however many meshes are open.
        enum WindowView { Blendshapes, Bones, Masks }
        WindowView _view = WindowView.Blendshapes;
        // The group view a weight tool opens: the one used last.
        WindowView _lastGroupView = WindowView.Bones;
        bool ShowsGroups => _view != WindowView.Blendshapes;
        bool ShowsMasks => _view == WindowView.Masks;
        static readonly string[] _rangeLabels = { "0 to 100", "-100 to 100", "0 to 200", "-200 to 200" };
        static readonly float[] _rangeMins = { 0f, -100f, 0f, -200f };
        static readonly float[] _rangeMaxs = { 100f, 100f, 200f, 200f };

        // Legacy clamp auto-disable tracking
        static bool _legacyClampChecked = false;

        // Session-exit detection. Track the session instance itself (not just a
        // bool) so a back-to-back Exit→Enter that completes between OnGUI ticks
        // is still detected as a transition. Let go the moment the session ends
        // (OnSessionEnded), with _sawSessionEnd standing in for it until OnGUI runs.
        MeshEditorSession _lastSeenSession = null;
        bool _sawSessionEnd;
        // The session was replaced by another of its chain (a topology operation, or Ctrl+Z or
        // Ctrl+Y across one), not ended: the next one edits the same meshes (OnSessionSwitching).
        bool _sawSwitch;

        class MeshEntry
        {
            public Renderer Renderer;
            public bool IsEditing;
        }

        class MixerEntry
        {
            public string Name;
            public int Index;
            public ShapeId Id;
            public bool Included;
            public float Weight; // 0-100
            /// <summary>Added this session and still empty: saving leaves it out unless the review keeps it.</summary>
            public bool IsEmptyNewShape;
        }

        [MenuItem(BaviMenu.MeshEditor, priority = BaviMenu.MeshEditorPriority)]
        public static void ShowWindow()
        {
            GetWindow<MeshEditorWindow>("Mesh Editor");
        }

        /// <summary>
        /// Open the inspector without stealing keyboard focus from the SceneView.
        /// Used by the TAB-to-edit path so that the next TAB press still routes to
        /// the SceneView handler (and our OnGUI Tab/Esc interceptor) instead of
        /// being eaten by Unity's IMGUI tab-cycling between text fields.
        /// </summary>
        public static void ShowWindowNoFocus()
        {
            // utility=false, focus=false, title
            GetWindow<MeshEditorWindow>(false, "Mesh Editor", false);
        }

        /// <summary>
        /// Returns the mesh that currently receives focused scene shortcuts.
        /// </summary>
        public static Renderer GetActiveRenderer()
        {
            return MeshEditorSession.Instance?.ActiveRenderer;
        }

        /// <summary>
        /// Returns the blendshape names for the currently active mesh, or null.
        /// Does not create the window if it doesn't exist.
        /// </summary>
        public static string[] GetActiveBlendShapeNames()
        {
            var mesh = MeshEditorSession.Instance?.ActiveMesh;
            if (mesh == null) return null;
            var names = new string[mesh.blendShapeCount];
            for (int i = 0; i < names.Length; i++) names[i] = mesh.GetBlendShapeName(i);
            return names;
        }

        void OnEnable()
        {
            minSize = new Vector2(420, 300);
            _outputFolder = MeshOutputFolder.Folder;
            _sliderSnapping = EditorPrefs.GetBool("BMeshEditor_SliderSnapping", true);
            _snapThreshold = EditorPrefs.GetFloat("BMeshEditor_SnapThreshold", 4f);
            _overwriteCheck = EditorPrefs.GetBool("BMeshEditor_OverwriteCheck", true);
            _defaultWeight = EditorPrefs.GetFloat("BMeshEditor_DefaultWeight", 100f);
            _mixerSplitOutput = EditorPrefs.GetBool("BMeshEditor_MixerSplitOutput", false);
            MeshEditorSession.Ended -= OnSessionEnded;
            MeshEditorSession.Ended += OnSessionEnded;
            // A topology operation, or Ctrl+Z across one, replaces the session (Docs/24): let the
            // replaced one go the same way; the next OnGUI follows the new one.
            MeshEditorSession.Switching -= OnSessionSwitching;
            MeshEditorSession.Switching += OnSessionSwitching;
        }

        void OnDisable()
        {
            MeshEditorSession.Ended -= OnSessionEnded;
            MeshEditorSession.Switching -= OnSessionSwitching;
        }

        /// <summary>
        /// The session has ended: let it go now. The window opens on every entry and usually stays
        /// docked; a docked tab that is not shown runs no OnGUI until it is shown, and until then
        /// these fields kept the ended session reachable, with its EditData, picture and
        /// selection. The next OnGUI still treats it as an exit (<see cref="FollowSession"/>).
        /// </summary>
        void OnSessionEnded()
        {
            if (_lastSeenSession != null) _sawSessionEnd = true;
            _lastSeenSession = null;
            _prefsAppliedTo = null;
            _sawSwitch = false;
            Repaint();
        }

        /// <summary>
        /// The session is being replaced by another of its chain: let it go as on an end, and
        /// remember that the next session edits the same meshes (<see cref="FollowSession"/>).
        /// </summary>
        void OnSessionSwitching()
        {
            OnSessionEnded();
            _sawSwitch = true;
        }

        /// <summary>
        /// OnGUI's session sync, before anything is drawn: a new session rebuilds the mesh list
        /// from it, and an ended one goes back to the scene's meshes.
        /// </summary>
        internal void FollowSession(MeshEditorSession currentSession)
        {
            if (currentSession != null)
            {
                if (currentSession != _lastSeenSession)
                {
                    // After a topology operation, or Ctrl+Z or Ctrl+Y across one, the same meshes
                    // keep their sections as the user left them (folded, filtered, scrolled, sized),
                    // as Blender's panels stay put through a Delete; only what the session fills in
                    // (the shape rows' previews) is read again. A new Tab starts them afresh (the
                    // experience review of 2026-10-10: every Delete unfolded all seventeen sections).
                    if (_sawSwitch) ForgetSessionStateOfPanels();
                    else _meshPanels.Clear();
                    SyncToActiveSession();
                }
            }
            else if (_lastSeenSession != null || _sawSessionEnd)
            {
                SoftRefreshMeshes();
                _meshPanels.Clear();
            }
            _lastSeenSession = currentSession;
            _sawSessionEnd = false;
            _sawSwitch = false;
        }

        /// <summary>
        /// Each mesh section's rows as the last session filled them (the shape rows and their preview
        /// weights): read again from the new session. What the user set on the section stays.
        /// Sections of renderers that are gone are dropped.
        /// </summary>
        void ForgetSessionStateOfPanels()
        {
            var gone = new List<Renderer>();
            foreach (var item in _meshPanels)
            {
                if (item.Key == null) { gone.Add(item.Key); continue; }
                MeshPanelState panel = item.Value;
                panel._mixerEntries.Clear();
                panel._mixerPopulatedFor = null;
                panel._mixerDirty = false;
                panel._lastPreviewedActiveShape = int.MinValue;
            }
            foreach (Renderer renderer in gone) _meshPanels.Remove(renderer);
        }

        // OnInspectorUpdate fires ~10x/sec regardless of focus or mouse position.
        // Without it the window only repaints on GUI events — i.e. when the user
        // moves the mouse over it — so session state changes driven from the
        // scene view (sculpt, shape switch, mixer edits) appeared stale until hover.
        void OnInspectorUpdate()
        {
            Repaint();
        }

        /// <summary>
        /// Whether the window takes <paramref name="e"/> as the exit key (Tab or Esc, no modifier). Not while
        /// a field is being typed in (<paramref name="editingText"/>): Esc then cancels the typing, as in
        /// every Unity field, and Tab moves to the next field (2.0.90; it used to leave edit mode).
        /// </summary>
        internal static bool TakesExitKey(Event e, bool editingText)
            => e != null && !editingText
               && e.type == EventType.KeyDown
               && e.modifiers == EventModifiers.None
               && (e.keyCode == KeyCode.Tab || e.keyCode == KeyCode.Escape);

        void OnGUI()
        {
            _gripIds.Clear();   // a pass cut short (ExitGUI) must not leave a list's grip id for the next one

            // ─── Exit-session shortcuts ──────────────────────────
            // When this window has keyboard focus (user clicked on it),
            // Tab would be swallowed by Unity's native focus cycling and
            // Escape by whatever control currently owns focus — meaning
            // MeshEditorSceneViewHandler never sees the key and the
            // save-changes dialog never appears. Intercept both here so
            // pressing Tab/Esc anywhere in the window behaves the same
            // as in the Scene view; not while a field is being typed in
            // (2.0.90): there Esc cancels the typing and Tab moves on.
            {
                var e = Event.current;
                if (TakesExitKey(e, EditorGUIUtility.editingTextField) && MeshEditorSession.IsActive)
                {
                    // Drop any IMGUI text-field focus so Unity's built-in
                    // tab-cycling doesn't try to advance to the next field on
                    // the same event. Without this, focus on a TextField can
                    // race the e.Use() below.
                    GUIUtility.keyboardControl = 0;
                    EditorGUIUtility.editingTextField = false;
                    e.Use();
                    MeshEditorSession.RequestExit();
                    Repaint();
                    return;
                }
            }

            // ─── Reload settings if changed from popup ───
            if (Event.current.type == EventType.ExecuteCommand && Event.current.commandName == "BMeshSettingsChanged")
            {
                _outputFolder = MeshOutputFolder.Folder;
                _sliderSnapping = EditorPrefs.GetBool("BMeshEditor_SliderSnapping", true);
                _snapThreshold = EditorPrefs.GetFloat("BMeshEditor_SnapThreshold", 4f);
                _overwriteCheck = EditorPrefs.GetBool("BMeshEditor_OverwriteCheck", true);
                _defaultWeight = EditorPrefs.GetFloat("BMeshEditor_DefaultWeight", 100f);
                Event.current.Use();
            }

            // ─── Session sync ───
            var currentSession = MeshEditorSession.IsActive ? MeshEditorSession.Instance : null;
            bool sessionActive = currentSession != null;
            if (sessionActive)
            {
                var e = Event.current;
                if (e != null && e.type == EventType.KeyDown && e.control)
                {
                    bool handled = false;
                    if (e.keyCode == KeyCode.Z && !e.shift)
                        handled = currentSession.TryUndoLatestAction();
                    else if ((e.keyCode == KeyCode.Z && e.shift) || e.keyCode == KeyCode.Y)
                        handled = currentSession.TryRedoLatestAction();

                    if (handled)
                    {
                        GUIUtility.keyboardControl = 0;
                        EditorGUIUtility.editingTextField = false;
                        e.Use();
                        Repaint();
                        return;
                    }
                }
            }

            FollowSession(currentSession);

            if (!sessionActive)
            {
                DrawEntryBar();
                DrawEntryControls();
                return;
            }

            // Top to bottom: the view, what can be added to every mesh and the way out, the
            // view's options, the meshes, then (Bones, Masks) the shared weight tools and what
            // they reach.
            ApplySessionPrefs(currentSession);
            ShowPendingBatchPopup(currentSession);
            DrawTabBand(currentSession);
            DrawCommandBar(currentSession);
            UpdateGroupVisualization(currentSession);
            DrawOptionsBar(currentSession);
            DrawMeshSections(currentSession);
            // Pinned under the scrolling sections, so they stay in reach however long the lists are.
            if (ShowsGroups) DrawWeightToolsCard(currentSession);
            DrawStatusBar(currentSession);
        }

        // In WindowView order.
        static readonly GUIContent[] _tabLabels =
        {
            new GUIContent("Blendshapes", "Shapes, edit targets and previews of each mesh"),
            new GUIContent("Bones", "Bone groups (skin weights) and custom groups of each mesh, and the weight tools"),
            new GUIContent("Masks", "Mask groups of each mesh: painted limits for tools and operations, and the weight tools"),
        };

        const float TabBandHeight = 36f;
        const float TabHeight = 24f;
        const float MinTabWidth = 120f;

        /// <summary>
        /// The tabs, centred in a band of their own at the top so the view in use is the first
        /// thing read. All tabs share one width so the row stays centred.
        /// </summary>
        void DrawTabBand(MeshEditorSession session)
        {
            FollowToolWithTab(session);
            Rect band = GUILayoutUtility.GetRect(0f, TabBandHeight, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(band, HeaderFill);
                EditorGUI.DrawRect(new Rect(band.x, band.yMax - 1f, band.width, 1f), FrameBorder);
            }
            float tabWidth = MinTabWidth;
            foreach (var label in _tabLabels) tabWidth = Mathf.Max(tabWidth, Fit(TabStyle, label.text, 24f));
            float total = Mathf.Min(tabWidth * _tabLabels.Length, band.width - 16f);
            var tabs = new Rect(Mathf.Round(band.center.x - total * 0.5f), band.y + Mathf.Floor((band.height - 1f - TabHeight) * 0.5f),
                Mathf.Round(total), TabHeight);
            int chosen = GUI.Toolbar(tabs, (int)_view, _tabLabels, TabStyle, GUI.ToolbarButtonSize.Fixed);
            if (chosen == (int)_view) return;
            // Everything below depends on the view; end this event so the next one lays it out afresh.
            SetView((WindowView)chosen);
            GUIUtility.ExitGUI();
        }

        void SetView(WindowView view)
        {
            _view = view;
            if (view != WindowView.Blendshapes) _lastGroupView = view;
        }

        static readonly GUIContent _entryTitle = new GUIContent("Mesh Editor");

        /// <summary>Outside edit mode: the window's name and the Options menu.</summary>
        void DrawEntryBar()
        {
            Rect bar = GUILayoutUtility.GetRect(0f, 30f, GUILayout.ExpandWidth(true));
            var row = new RowCutter(new Rect(bar.x + 6f, bar.y, bar.width - 12f, bar.height));
            DrawOptionsButton(row.Right(OptionsButtonWidth(true)), null, true);
            GUI.Label(Middle(row.Rest, LineHeight), _entryTitle, EditorStyles.boldLabel);
        }

        static readonly GUIContent _optionsContent = new GUIContent("Options",
            "Settings, Simple Shape Transfer, Relink Vertex Groups, and expanding or collapsing every mesh section");
        static Texture _optionsIcon;
        static Texture OptionsIcon => _optionsIcon ??= EditorGUIUtility.IconContent("Settings").image;

        static float OptionsButtonWidth(bool withText) =>
            withText ? IconPillWidth(IconPullDown, _optionsContent.text) : IconPillWidth(IconPullDown, string.Empty);

        void DrawOptionsButton(Rect r, MeshEditorSession session, bool withText)
        {
            _optionsButtonContent.text = withText ? _optionsContent.text : string.Empty;
            _optionsButtonContent.tooltip = _optionsContent.tooltip;
            if (IconPullDownButton(r, _optionsButtonContent, OptionsIcon))
                ShowOptionsMenu(session, Middle(r, LineHeight));
        }

        readonly GUIContent _optionsButtonContent = new GUIContent();

        void ShowOptionsMenu(MeshEditorSession session, Rect under)
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Settings…"), false, () => MeshEditorSettingsWindow.Open(this));
            menu.AddItem(new GUIContent("Open Simple Shape Transfer"), false, () =>
                EditorApplication.ExecuteMenuItem(BaviMenu.SimpleShapeTransfer));
            menu.AddItem(new GUIContent("Relink Vertex Groups…"), false, VertexGroupRelinkWindow.Open);
            if (session != null)
            {
                menu.AddSeparator(string.Empty);
                menu.AddItem(new GUIContent("Expand All Sections"), false, () => FoldAll(session, true));
                menu.AddItem(new GUIContent("Collapse All Sections"), false, () => FoldAll(session, false));
                // The owner's pick S-8 (page 50): Sync targets by name reaches only the meshes under the same heading.
                if (!ShowsGroups && session.EditSet.Owners.Count > 1)
                {
                    menu.AddSeparator(string.Empty);
                    menu.AddItem(new GUIContent("Sync Targets Within Each Heading"), MeshEditorSession.SyncShapesWithinHeading,
                        () => MeshEditorSession.ChooseSyncShapesWithinHeading(!MeshEditorSession.SyncShapesWithinHeading));
                }
            }
            menu.DropDown(under);
        }


        static readonly GUIContent _shortcutsContent = new GUIContent(string.Empty,
            "Click a mesh section to send shape-cycling shortcuts to that mesh. Scene tools still reach every mesh whose box is ticked.");

        void DrawStatusBar(MeshEditorSession session)
        {
            Rect bar = GUILayoutUtility.GetRect(0f, 20f, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(bar, HeaderFill);
                EditorGUI.DrawRect(new Rect(bar.x, bar.y, bar.width, 1f), FrameBorder);
            }
            var focused = session.EditSet.Owners[session.FocusedOwnerId];
            int count = session.EditSet.Owners.Count;
            string meshes = count == 1 ? "1 mesh in edit mode" : $"{count} meshes in edit mode";
            _shortcutsContent.text = Ellipsize($"{meshes}  ·  Shortcuts go to: {focused.Renderer.name}", DimMiniStyle, bar.width - 12f);
            GUI.Label(new Rect(bar.x + 6f, bar.y + 1f, bar.width - 12f, bar.height - 1f), _shortcutsContent, DimMiniStyle);
        }

        /// <summary>The "?" in the title bar (2.0.103): the Mesh Editor's guide (<see cref="ToolGuides"/>).</summary>
        void ShowButton(Rect r) => HelpCard.TitleBarButton(r, ToolGuides.MeshEditor);

        // ──────────────────────────────────────────────────
        // Discovery & Enter
        // ──────────────────────────────────────────────────

        void RefreshBlendShapeList()
        {
            _blendShapeNames = null;
            if (_activeIndex < 0 || _activeIndex >= _entries.Count) return;

            var entry = _entries[_activeIndex];
            Mesh mesh = GetMeshFromRenderer(entry.Renderer);
            if (mesh == null || mesh.blendShapeCount == 0) return;

            _blendShapeNames = new string[mesh.blendShapeCount];
            for (int i = 0; i < mesh.blendShapeCount; i++)
                _blendShapeNames[i] = mesh.GetBlendShapeName(i);
        }

        void DiscoverMeshes()
        {
            _entries.Clear();
            _activeIndex = -1;
            _blendShapeNames = null;
            _entryError = null;
            if (_root == null) return;
            if (EditorUtility.IsPersistent(_root) || !_root.scene.IsValid())
            {
                _entryError = "Choose a root object from the scene.";
                return;
            }
            foreach (var renderer in _root.GetComponentsInChildren<Renderer>(true))
            {
                var mesh = GetMeshFromRenderer(renderer);
                if (mesh == null || mesh.vertexCount == 0) continue;
                _entries.Add(new MeshEntry { Renderer = renderer, IsEditing = true });
            }
        }

        void SyncToActiveSession()
        {
            var session = MeshEditorSession.Instance;
            if (session == null) return;
            _entries.Clear();
            foreach (var owner in session.EditSet.Owners)
                _entries.Add(new MeshEntry { Renderer = owner.Renderer, IsEditing = true });
            _activeIndex = _entries.FindIndex(e => e.Renderer == session.ActiveRenderer);
            RefreshBlendShapeList();
        }

        void SoftRefreshMeshes()
        {
            if (MeshEditorSession.IsActive) { SyncToActiveSession(); return; }
            var checkedRenderers = new HashSet<Renderer>();
            foreach (var entry in _entries) if (entry.IsEditing) checkedRenderers.Add(entry.Renderer);
            DiscoverMeshes();
            foreach (var entry in _entries) entry.IsEditing = checkedRenderers.Contains(entry.Renderer);
        }

        // Rebuild the bound section from its owner's document and preview state.
        void SoftRefreshMixerEntries()
        {
            if (_activeIndex < 0 || _activeIndex >= _entries.Count)
            {
                _mixerEntries.Clear();
                _mixerPopulatedFor = null;
                return;
            }

            var entry = _entries[_activeIndex];
            Mesh mesh = GetMeshFromRenderer(entry.Renderer);
            if (mesh == null)
            {
                _mixerEntries.Clear();
                _mixerPopulatedFor = null;
                return;
            }

            var session = MeshEditorSession.Instance;
            var owner = session?.EditSet.FindOwner(entry.Renderer);
            _mixerEntries.Clear();
            _mixerPopulatedFor = entry.Renderer;
            if (owner == null) return;
            int index = 0;
            foreach (var channel in owner.Shapes.Channels)
            {
                bool hasPreview = owner.Preview.TryGetValue(channel.Id, out var preview);
                _mixerEntries.Add(new MixerEntry {
                    Name = channel.Name, Id = channel.Id, Index = index++,
                    Included = hasPreview && preview.Included,
                    Weight = hasPreview ? preview.Weight : _defaultWeight,
                    IsEmptyNewShape = session.IsEmptyNewShape(channel.Id)
                });
            }
        }
        void EnterEditMode()
        {
            if (MeshEditorSession.IsActive) return;
            var editing = new List<Renderer>();
            foreach (var entry in _entries)
                if (entry.IsEditing && entry.Renderer != null) editing.Add(entry.Renderer);
            if (editing.Count == 0) return;
            // Explicit root-picker entry retains the existing Basis starting mode.
            try
            {
                MeshEditorEntry.ApplyUserDefaults(MeshEditorSession.EnterSet(editing, null, EditingMode.ModifyBaseMesh, -1, null));
                _entryError = null;
            }
            catch (System.Exception error)
            {
                SetEntryError(error.Message, fromRoot: true);
                Debug.LogError("[Mesh Editor] Cannot enter edit mode: " + error.Message);
            }
        }
        static Mesh GetMeshFromRenderer(Renderer r)
        {
            if (r is SkinnedMeshRenderer smr)
                return smr.sharedMesh;
            if (r is MeshRenderer)
            {
                var mf = r.GetComponent<MeshFilter>();
                return mf != null ? mf.sharedMesh : null;
            }
            return null;
        }
    }
}
