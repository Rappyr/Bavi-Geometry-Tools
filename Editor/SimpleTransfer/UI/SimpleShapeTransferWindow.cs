using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.SimpleTransfer.UI
{
    /// <summary>
    /// Simple Shape Transfer: copies shapes between two versions of the same mesh (an outfit
    /// fitted to two bodies, say). The window matches the meshes as soon as both are set, shows
    /// the check and a 3D view of the match, lets the user settle doubtful parts, and writes a new
    /// file only after the review. See Docs/16-simple-shape-transfer-plan.md.
    /// </summary>
    /// <remarks>
    /// Parts: this file holds state, input syncing and layout; <c>.Cards</c> the Meshes card (with the match
    /// under the meshes since 2.1.0) and the card helpers; <c>.Viewer</c> the viewer; <c>.Shapes</c> the shape list
    /// and the Output card; <c>.Fallbacks</c> the Match settings box and the comparison;
    /// <c>.Decisions</c> the decision list; <c>.Transfer</c> the request and Restore…; <c>.Generate</c> Generate, Apply and the bar.
    ///
    /// The cards are those of the other transfer windows, in their order (2.1.0, the refresh): Meshes,
    /// Shapes; the Settings heading: Output; the Result heading: the Viewer (beside the cards when wide), Fixed
    /// by hand. Generate and Apply are pinned in the shared bar at the foot.
    /// </remarks>
    public partial class SimpleShapeTransferWindow : EditorWindow
    {
        // The output folder is the project's setting (MeshOutputFolder), shared with the Mesh Editor.
        const string PrefsPrefix = "BaviGeometry.SimpleTransfer.";
        const float WideLayoutWidth = 820f;
        const float MinWidth = 440f;   // 2.1.0: 420 until Restore… took room at the bar's left; the shortest status cut at 420

        [SerializeField] Object _sourcePick;
        [SerializeField] Object _targetPick;
        [SerializeField] List<string> _untickedShapes = new List<string>();
        [SerializeField] string _shapeFilter = "";
        [SerializeField] bool _meshesOpen = true;
        [SerializeField] bool _decisionsOpen = true;
        [SerializeField] bool _shapesOpen = true;
        [SerializeField] bool _transferOptionsOpen = true;   // the Output card: open, as in the other transfer windows
        [SerializeField] float _sideWidth = 420f;
        [SerializeField] ViewerColourMode _colourMode = ViewerColourMode.HowMatched;
        [SerializeField] ViewerTool _tool = ViewerTool.Orbit;
        [SerializeField] ViewerLayout _layout = ViewerLayout.SideBySide;
        [SerializeField] int _uvChannel;
        [SerializeField] int _partFilter = -1;
        [SerializeField] int _upAxis;               // 0 = automatic, 1 = Y up, 2 = Z up
        [SerializeField] float _previewWeight = 100f;
        [SerializeField] string _previewShapeName = "";

        readonly MatchSettings _settings = new MatchSettings();
        bool _clearExisting;
        bool _addBasisDifference;
        string _basisDifferenceName = "BasisDifference";

        MeshInput _source = MeshInput.From(null), _target = MeshInput.From(null);
        Mesh _sourceMesh, _targetMesh;             // the meshes the match data was built from
        MatchMesh _sourceMatch, _targetMatch;
        MeshExtras _sourceExtras, _targetExtras;   // UV channels and material parts, for the viewer only
        CorrespondenceBuilder _builder;
        readonly MatchDecisions _decisions = new MatchDecisions();
        Correspondence _map;
        MatchCheck _check;
        int _builtVersion = -1;
        string _builtSettings;
        string _matchError;
        MatchViewer _viewer;
        Mesh _lastWritten;
        string _notice;
        bool _noticeIsError;
        int _unmatchedIndex = -1;
        Vector2 _sideScroll;
        bool _resizing;

        [MenuItem(BaviMenu.SimpleShapeTransfer, priority = BaviMenu.SimpleShapeTransferPriority)]
        public static void ShowWindow()
        {
            var window = GetWindow<SimpleShapeTransferWindow>("Simple Shape Transfer");
            window.minSize = new Vector2(MinWidth, 520f);
        }

        /// <summary>
        /// The "?" card (2.0.90): what the tool does and its steps, written only from what
        /// Docs/16 ("What the tool is for", "Using it") says; the owner replaces it with the user help.
        /// </summary>
        /// <summary>The "?" and the first-open card: the tool's guide (2.0.103, <see cref="ToolGuides"/>).</summary>
        static HelpCard.Content Help => ToolGuides.SimpleShapeTransfer;

        string NextGuideStep() =>
            TransferBlocker() != null ? "Drop the mesh with shapes into Source, the target into Target, and tick Shapes."
            : _generated == null || !IsCurrent(_generated) ? "Click Generate at the bottom to preview the transfer."
            : "Preview shapes in the Viewer (use Fix by hand if needed), then click Apply….";

        /// <summary>Unity draws this in the window's title bar, beside the tab's ⋮.</summary>
        void ShowButton(Rect r) => HelpCard.TitleBarButton(r, Help);

        // ── The tutorial (2.1.0, the owner, 2026-11-21; Common/UI/Tutorial.cs, as Advanced Shape Transfer's) ──

        Tutorial _tutorial;

        /// <summary>
        /// Whether the window sees a step of <see cref="ToolGuides.SimpleShapeTransferTutorial"/> done; null for the
        /// Viewer check, which has Next.
        /// </summary>
        internal bool? TutorialDone(string id)
        {
            switch (id)
            {
                case "source": return !_source.IsEmpty && _source.IsUsable;
                case "target": return !_target.IsEmpty && _target.IsUsable;
                case "shapes": return TickedShapeIndices().Count > 0;
                case "generate": return _generated != null && IsCurrent(_generated);
                case "apply": return AppliedOnShow();
                default: return null;
            }
        }

        /// <summary>A step's card is opened when the step comes, so its outline is on show.</summary>
        void OpenForStep(string id)
        {
            if (id == "source" || id == "target") _meshesOpen = true;
            else if (id == "shapes") _shapesOpen = true;
        }

        void OnEnable()
        {
            _tutorial = new Tutorial(Help, TutorialDone);
            wantsMouseMove = true;
            LoadPrefs();
            // A window kept from before 2.1.0 may hold a colouring that no longer exists.
            if (!System.Enum.IsDefined(typeof(ViewerColourMode), _colourMode)) _colourMode = ViewerColourMode.HowMatched;
            _viewer = new MatchViewer
            {
                ColourMode = _colourMode, Tool = _tool, Layout = _layout, UvChannel = _uvChannel,
                PartFilter = _partFilter, PreviewWeight = _previewWeight,
                RepaintRequested = Repaint,
                PieceAssigned = OnPieceAssigned,
                PairPicked = OnPairPicked,
                PieceExcludeToggled = OnExcludeToggled,
                ShapeOffsets = ShapeOffsets
            };
            _sourceMesh = _targetMesh = null;
            Undo.undoRedoPerformed += Repaint;
        }

        void OnDisable()
        {
            Undo.undoRedoPerformed -= Repaint;
            EditorApplication.update -= ApplyFromTheEditorLoop;   // an Apply… asked for just before closing does not run
            SavePrefs();
            DropGenerated();
            _viewer?.Dispose();
            _viewer = null;
        }

        void LoadPrefs()
        {
            _settings.Method = (MatchMethod)EditorPrefs.GetInt(PrefsPrefix + "Method", (int)MatchMethod.Auto);
            _settings.UvRadius = EditorPrefs.GetFloat(PrefsPrefix + "UvRadius", 0.001f);
            _settings.PositionFallback = EditorPrefs.GetBool(PrefsPrefix + "PositionFallback", false);
            _settings.MaxPositionDistance = EditorPrefs.GetFloat(PrefsPrefix + "MaxPositionDistance", 0.02f);
            _settings.FillFromNeighbours = EditorPrefs.GetBool(PrefsPrefix + "FillFromNeighbours", true);
            _settings.FillFromNearby = EditorPrefs.GetBool(PrefsPrefix + "FillFromNearby", false);
            _settings.NearbyReach = EditorPrefs.GetFloat(PrefsPrefix + "NearbyReach", 0.1f);
        }

        void SavePrefs()
        {
            EditorPrefs.SetInt(PrefsPrefix + "Method", (int)_settings.Method);
            EditorPrefs.SetFloat(PrefsPrefix + "UvRadius", _settings.UvRadius);
            EditorPrefs.SetBool(PrefsPrefix + "PositionFallback", _settings.PositionFallback);
            EditorPrefs.SetFloat(PrefsPrefix + "MaxPositionDistance", _settings.MaxPositionDistance);
            EditorPrefs.SetBool(PrefsPrefix + "FillFromNeighbours", _settings.FillFromNeighbours);
            EditorPrefs.SetBool(PrefsPrefix + "FillFromNearby", _settings.FillFromNearby);
            EditorPrefs.SetFloat(PrefsPrefix + "NearbyReach", _settings.NearbyReach);
        }

        // ── Inputs and matching ──

        /// <summary>
        /// Picks up what the fields point at now. A renderer can change mesh behind our back (an
        /// undo, or this tool's own output); the match data follows. Decisions only belong to one
        /// pair of meshes, so they are dropped when a mesh changes, except when the target simply
        /// moved to the file this window just wrote (same vertices, same pieces).
        /// </summary>
        // The target mesh the decisions were made on (2.1.0).
        Mesh _decisionsTarget;

        void SyncInputs()
        {
            _source = MeshInput.From(_sourcePick);
            _target = MeshInput.From(_targetPick);
            Mesh source = _source.IsUsable ? _source.Mesh : null;
            Mesh target = _target.IsUsable ? _target.Mesh : null;
            if (source == _sourceMesh && target == _targetMesh) return;

            // Kept for the file this window just wrote, and for the mesh they were made on (2.1.0: Restore… puts the original
            // back, and a review found it wiped the decisions; Ctrl+Z of a transfer did the same).
            bool keepDecisions = source == _sourceMesh && target != null && (target == _lastWritten || target == _decisionsTarget)
                                 && _targetMatch != null && target.vertexCount == _targetMatch.VertexCount;
            if (!keepDecisions && !_decisions.IsEmpty)
            {
                _decisions.Clear();
                SetNotice("Your fixes made by hand were cleared because a mesh changed.", false);
            }
            if (!keepDecisions) _decisionsTarget = target;
            if (source != _sourceMesh)
            {
                _sourceMatch = source != null ? MatchMesh.FromMesh(source) : null;
                _sourceExtras = MeshExtras.From(source, _source.Renderer);
            }
            if (target != _targetMesh)
            {
                _targetMatch = target != null ? MatchMesh.FromMesh(target) : null;
                _targetExtras = MeshExtras.From(target, _target.Renderer);
            }
            if (_sourceExtras != null && _sourceExtras.Find(_uvChannel) == null && _sourceExtras.Channels.Count > 0)
                _uvChannel = _sourceExtras.Channels[0].Number;
            _partFilter = -1;
            _sourceMesh = source;
            _targetMesh = target;
            _builder = _sourceMatch != null && _targetMatch != null ? new CorrespondenceBuilder(_sourceMatch, _targetMatch) : null;
            if (_viewer != null)
            {
                _viewer.SourceExtras = _sourceExtras;
                _viewer.TargetExtras = _targetExtras;
                _viewer.UvChannel = _uvChannel;
                _viewer.PartFilter = _partFilter;
            }
            _map = null;
            _check = null;
            _builtVersion = -1;
            _unmatchedIndex = -1;
            _focusText = null;
            _viewer?.SetMeshes(_sourceMatch, source != null ? source.name : "", TurnFor(_source, _sourceMatch),
                _targetMatch, target != null ? target.name : "", TurnFor(_target, _targetMatch));
        }

        string SettingsKey() =>
            $"{_settings.Method}|{_settings.UvRadius}|{_settings.PositionFallback}|{_settings.MaxPositionDistance}|" +
            $"{_settings.FillFromNeighbours}|{_settings.FillFromNearby}|{_settings.NearbyReach}";

        void EnsureMatch()
        {
            if (_builder == null) return;
            string key = SettingsKey();
            if (_map != null && _builtVersion == _decisions.Version && _builtSettings == key) return;
            try
            {
                _map = _builder.Build(_settings, _decisions);
                _check = MatchCheck.From(_sourceMatch, _targetMatch, _map);
                _matchError = null;
            }
            catch (System.Exception e)
            {
                _map = null;
                _check = null;
                _matchError = "Matching failed: " + e.Message;
                Debug.LogException(e);
            }
            _builtVersion = _decisions.Version;
            _builtSettings = key;
            // A comparison belongs to the settings it was built from.
            if (_compareMap != null) StopComparing();
            _viewer?.SetMatch(_map, _check, _decisions);
            // The blendshape on show was carried over by the old match: work it out again, so a
            // change in the fallbacks or the decisions shows in the preview as well as the colours.
            _viewer?.InvalidateShape();
        }

        void RequestRematch()
        {
            _builtSettings = null;
            Repaint();
        }

        Quaternion TurnFor(MeshInput input, MatchMesh mesh)
        {
            if (_upAxis == 1) return Quaternion.identity;
            if (_upAxis == 2) return Quaternion.Euler(-90f, 0f, 0f);
            if (input?.Renderer != null) return input.Renderer.transform.rotation;
            if (mesh == null) return Quaternion.identity;
            var bounds = new Bounds(mesh.Centre, Vector3.zero);
            foreach (var p in mesh.PositionsSplit) bounds.Encapsulate(p);
            return bounds.size.z > bounds.size.y * 1.15f ? Quaternion.Euler(-90f, 0f, 0f) : Quaternion.identity;
        }

        void SetNotice(string text, bool isError)
        {
            _notice = text;
            _noticeIsError = isError;
        }

        // ── Layout ──

        /// <summary>
        /// What this frame draws. IMGUI requires the layout pass and the passes after it to lay
        /// out the same rows, but a menu callback, a rebuilt match or a pressed button all land
        /// between them. So everything that decides whether a row exists is settled once, on the
        /// layout event, and every pass of that frame reads the same answer.
        /// </summary>
        struct FramePlan
        {
            public bool Fallbacks, VertexOrderOnly, Comparison;
            public bool Check, Decisions;
            // The comparison's own numbers travel with the plan: adopting or stopping it clears
            // the live fields, and a repaint of this frame must still have something to draw.
            public MatchCheck CompareCheck;
            public string CompareName, CompareSummary;
        }

        FramePlan _plan;
        bool _adoptPending;

        FramePlan MakePlan()
        {
            var plan = new FramePlan
            {
                Fallbacks = _check != null && _map != null,
                VertexOrderOnly = _map != null && _map.MethodUsed == MatchMethod.VertexOrder,
                Comparison = _compareMap != null && _compareCheck != null,
                CompareCheck = _compareCheck,
                CompareName = _compareName,
                CompareSummary = _compareSummary,
                Check = _builder != null,
                Decisions = _builder != null
            };
            return plan;
        }

        void OnGUI()
        {
            _tutorial.TakeFloatingClick();   // the tutorial's bubble lies over the window: its clicks are its own
            if (Event.current.type == EventType.Layout)
            {
                // A button pressed in the last frame may have asked for the compared settings.
                if (_adoptPending) { _adoptPending = false; AdoptComparedSettings(); }
                RunRequestedActions();
                SyncInputs();
                EnsureMatch();
                if (_viewer.PreviewShape != PreviewShapeIndex()) SyncPreviewShape();
                _plan = MakePlan();
                BottomBarHeight = BaviGui.RunBarHeightFor(position.width, RestoreReview.ButtonContent, BarButtons, 1, _barShortest);
            }
            // The tutorial's click is applied before whether it shows is read (Advanced Shape Transfer's Finish error).
            if (Event.current.type == EventType.Layout && _tutorial.Running)
            {
                _tutorial.Update();
                if (_tutorial.Running && _tutorial.TakeEntered(out string stepId)) OpenForStep(stepId);
            }
            bool tutorial = _tutorial.Running;
            bool wide = position.width >= WideLayoutWidth;
            float side = wide ? Mathf.Clamp(_sideWidth, 380f, Mathf.Min(560f, position.width - 360f)) : position.width;

            // The shared columns (Docs/37, rule 8): the label column from the width the cards are drawn in,
            // which is the side column when the viewer stands beside them.
            float labelWidth = EditorGUIUtility.labelWidth, fieldWidth = EditorGUIUtility.fieldWidth;
            EditorGUIUtility.labelWidth = Mathf.Max(110f, Mathf.Min(160f, Mathf.Floor(side * 0.42f)));
            EditorGUIUtility.fieldWidth = BaviGui.NumberFieldWidth;
            BaviGui.ResetRows("SimpleTransfer");

            if (wide)
            {
                var sideRect = new Rect(0f, 0f, side, position.height - BottomBarHeight);
                var viewRect = new Rect(side + 4f, 0f, position.width - side - 4f, position.height - BottomBarHeight);
                GUILayout.BeginArea(sideRect);
                float barHeight = DrawTutorialBar(tutorial, side);
                _sideScroll = EditorGUILayout.BeginScrollView(_sideScroll);
                DrawSideCards(includeViewer: false);
                EditorGUILayout.EndScrollView();
                if (tutorial && _tutorial.TakeScroll(sideRect.height - barHeight, ref _sideScroll)) Repaint();
                GUILayout.EndArea();
                DrawSplitter(new Rect(side, 0f, 4f, sideRect.height));
                DrawViewerPane(viewRect);
                _tutorial.Mark("check", new Rect(viewRect.x + 2f, viewRect.y + 2f, viewRect.width - 4f, viewRect.height - 4f), inScroll: false);
            }
            else
            {
                GUILayout.BeginArea(new Rect(0f, 0f, position.width, position.height - BottomBarHeight));
                float barHeight = DrawTutorialBar(tutorial, position.width);
                _sideScroll = EditorGUILayout.BeginScrollView(_sideScroll);
                DrawSideCards(includeViewer: true);
                EditorGUILayout.EndScrollView();
                if (tutorial && _tutorial.TakeScroll(position.height - BottomBarHeight - barHeight, ref _sideScroll)) Repaint();
                GUILayout.EndArea();
            }
            DrawBottomBar(new Rect(0f, position.height - BottomBarHeight, position.width, BottomBarHeight));
            if (BaviGui.RunBarButtons.Count == 2)
            {
                _tutorial.Mark("generate", BaviGui.RunBarButtons[0], inScroll: false);
                _tutorial.Mark("apply", BaviGui.RunBarButtons[1], inScroll: false);
            }
            _tutorial.FloatingNote(new Rect(0f, 0f, position.width, position.height), position.height - BottomBarHeight);
            EditorGUIUtility.labelWidth = labelWidth;
            EditorGUIUtility.fieldWidth = fieldWidth;
        }

        static GUIStyle _tutorialBarStyle;
        static GUIStyle TutorialBarStyle => _tutorialBarStyle ??= new GUIStyle { padding = new RectOffset(6, 6, 6, 0) };

        /// <summary>The tutorial's bar above the scroll view, in the cards' margin; its height (0 when it does not show).</summary>
        float DrawTutorialBar(bool tutorial, float width)
        {
            if (!tutorial) return 0f;
            EditorGUILayout.BeginVertical(TutorialBarStyle);
            float h = _tutorial.DrawBar(width - 12f) + TutorialBarStyle.padding.top;
            EditorGUILayout.EndVertical();
            return h;
        }

        static GUIStyle _outerStyle;
        /// <summary>The space around the cards: the other transfer windows' (6 px at the sides and the top).</summary>
        static GUIStyle OuterStyle => _outerStyle ??= new GUIStyle { padding = new RectOffset(6, 6, 6, 2) };

        void DrawSideCards(bool includeViewer)
        {
            EditorGUILayout.BeginVertical(OuterStyle);
            // The tutorial stands in the tip bar's place (as in Advanced Shape Transfer).
            if (!Tutorial.Has(Help)) HelpCard.FirstOpen(Help, NextGuideStep());
            DrawMeshesCard(); SimpleTransferStyle.CheckBalanced("Meshes");
            DrawShapesCard(); SimpleTransferStyle.CheckBalanced("Shapes");
            BaviGui.Heading(SettingsHeading);
            DrawTransferOptionsCard(); SimpleTransferStyle.CheckBalanced("Output");
            BaviGui.Heading(ResultHeading);
            if (includeViewer)
            {
                // A result: under the Result heading while the window is narrow; beside the cards when wide (as the other windows).
                _tutorial.Note("check", above: true);
                EditorGUILayout.BeginVertical();
                BaviGui.BeginFixedSection(ViewerTitle);
                SimpleTransferStyle.Depth++;
                DrawViewerArea(0f);
                SimpleTransferStyle.Depth--;
                BaviGui.EndSection(true);
                EditorGUILayout.EndVertical();
                _tutorial.MarkLast("check");
                SimpleTransferStyle.CheckBalanced("Viewer");
            }
            if (_plan.Decisions) { DrawDecisionsCard(); SimpleTransferStyle.CheckBalanced("Your decisions"); }
            EditorGUILayout.EndVertical();
        }

        static readonly GUIContent ViewerTitle = new GUIContent("Viewer", "The two meshes and how they matched. It never changes the transfer, except through Fix by hand.");
        static readonly GUIContent SettingsHeading = new GUIContent("Settings", "How the shapes are written, and where");
        static readonly GUIContent ResultHeading = new GUIContent("Result", "The meshes side by side, and what you fixed by hand");

        Vector2 _viewScroll;

        /// <summary>The wide window's pane at the right of the cards: the Viewer card, the picture taking the height left (as the other windows).</summary>
        void DrawViewerPane(Rect area)
        {
            GUILayout.BeginArea(area);
            _viewScroll = EditorGUILayout.BeginScrollView(_viewScroll);
            EditorGUILayout.BeginVertical(OuterStyle);
            BaviGui.BeginFixedSection(ViewerTitle);
            SimpleTransferStyle.Depth++;
            // The card's header and margins, and the outer padding, take about 46 px.
            DrawViewerArea(area.height - 46f);
            SimpleTransferStyle.Depth--;
            BaviGui.EndSection(true);
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        void DrawSplitter(Rect r)
        {
            EditorGUIUtility.AddCursorRect(r, MouseCursor.ResizeHorizontal);
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(new Rect(r.x + 1f, r.y, 1f, r.height), BaviGui.FrameBorder);
            Event e = Event.current;
            if (e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition)) { _resizing = true; e.Use(); }
            if (_resizing && e.type == EventType.MouseDrag) { _sideWidth = Mathf.Clamp(e.mousePosition.x, 380f, 560f); e.Use(); Repaint(); }
            if (_resizing && e.rawType == EventType.MouseUp) { _resizing = false; e.Use(); }
        }
    }
}
