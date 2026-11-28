using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.WeightTransfer
{
    /// <summary>
    /// The viewer as drawn (2.1.0, fourteenth and fifteenth rounds): its rows, the strip on the picture, the colour key,
    /// the picture, the line under it and the list, in the pieces and the order of Advanced Shape Transfer's viewer.
    /// </summary>
    public partial class WeightTransferWindow
    {
        static readonly GUIContent ViewerTitle = new GUIContent("Viewer",
            "The weights before they are written, on the meshes in the transfer's pose or a test animation (on a hidden copy of the " +
            "skeleton: the avatar never moves).");
        // 2.1.0, fifteenth round (the owner: "Pose" was "named poorly since we select animations there as well").
        static readonly GUIContent ViewAnimContent = new GUIContent("Animation",
            "Matching Pose: the meshes as the transfer matched them. A test animation turns " +
            "or scales bones in a loop, to see how the weights hold up when the avatar moves.");
        static readonly GUIContent ViewTimeContent = new GUIContent("Time", "Current position in the animation; click ▶ or press Space over the preview to play");
        const string TimeStillTip = "Matching Pose is static: pick an animation above to play it";
        // A critic: "12 moments" understated the check more than three times for Range of motion.
        static readonly GUIContent ViewCheckContent = new GUIContent("Check Clipping",
            "Checks clipping about four times a second through the animation (34 key poses for Full range of motion, every 2° for Knees bend), and more often where clipping starts, " +
            "with the current and the generated weights. Goes to the moment with the most new clipping and focuses on it. " +
            "Marks under Time show how much each moment clips (click one to go there).");
        // 2026-11-18: with the strip's ⋮ ▸ Check Clipping by Joint Turn on.
        static readonly GUIContent ViewCheckByTurnContent = new GUIContent("Check Clipping",
            "Checks clipping every 10° any joint turns and at each joint's farthest turn, skipping poses already checked, and more often " +
            "where clipping starts, with the current and the generated weights. Goes to the moment with the most new clipping and focuses on it. " +
            "Marks under Time show how much each moment clips (click one to go there).");
        // 2.1.0, twenty-second round (the owner: "make a easy button to quickly select the general rotation test for full range
        // of motion"): the transfer pose and Full range of motion one click away; every other test under More tests.
        static readonly GUIContent ViewMoreContent = new GUIContent("More tests",
            "All other test animations: rotation tests, followed by scale tests (simulating physics bones like MarshmallowPB).");
        static readonly GUIContent ViewTargetsContent = new GUIContent("Target weights", "Which weights the target meshes are drawn with");
        static readonly GUIContent[] ViewTargetsItems =
        {
            new GUIContent("Generated", "The last Generate: what Apply writes"),
            new GUIContent("Current", "The weights the target meshes have now, before Apply"),
        };
        static readonly GUIContent ViewModeContent = new GUIContent("View",
            "Selects the vertex color mode. Copied or Filled In: weight source per vertex. Distance to " +
            "Source: distance from source mesh. Bone Weight: single bone influence. Weight Change: how " +
            "much the weights changed, in all or by step. Clipping: vertices inside the source mesh.");
        static readonly GUIContent ViewStepContent = new GUIContent("Step",
            "Which weight change the colors show: All steps (from current " +
            "weights), or a single transfer step. Disabled steps are grayed out.");
        // Short on the buttons; the settings rows' own names in the tooltips and the key (a critic: one name per idea).
        static readonly GUIContent[] ViewStepItems =
        {
            new GUIContent("Current → Generated", "How much each vertex's weights changed from the current ones to the generated ones: every step together"),
            new GUIContent("Close-range", "Smoothing ▸ Close-range copy: how much it moved each vertex's weights toward the nearest source's"),
            new GUIContent("Smoothing", "Smoothing ▸ Weight smoothing: how much it moved each vertex's weights"),
            new GUIContent("Own side", "Smoothing ▸ Keep weights on their side: how much weight it took off bones of the other side"),
            // 2.1.0, twentieth round: Center smoothing's two passes (Mirror smoothing and Smooth across the center until then).
            new GUIContent("Center smoothing", "Smoothing ▸ Center smoothing (first pass): how much each center vertex blended with its mirrored counterpart."),
            new GUIContent("Center smoothing, second pass", "Smoothing ▸ Center smoothing ▸ Second pass in a region: how much it moved each vertex's weights across the center line"),
            new GUIContent("Parts with no anchor", "Loose parts with no anchor at all: how much their weights " +
                "changed when they took the nearest anchors of every target mesh"),
        };
        // The settings rows' names of each step after Matching (the Smoothing card's captions).
        static readonly string[] StepSettingNames = { "Current → Generated", "Close-range copy", "Weight smoothing", "Keep weights on their side", "Center smoothing",
            "Center smoothing's second pass", "Parts with no anchor" };
        static readonly GUIContent ViewWireButton = new GUIContent("Wireframe", "The meshes' edges over the colors (the source mesh's while it is Solid)");
        static readonly GUIContent ViewBodyContent = new GUIContent("Source Mesh", "How the source mesh is drawn");
        static readonly GUIContent[] ViewBodyItems =
        {
            new GUIContent("Solid", "The source mesh solid: what is behind it is hidden (the strip's menu ▸ Clipping Through Meshes shows clipping through it)"),
            new GUIContent("See-through", "Renders the source mesh semi-transparently so target meshes underneath remain visible."),
            new GUIContent("Hidden", "The target meshes alone"),
        };
        static readonly GUIContent ViewFrameContent = new GUIContent("Focus All", "Focus the picture on the source and target meshes (F).");
        static readonly GUIContent ViewNextAreaContent = new GUIContent("Next Clipping", "Focus the picture on the next clipping area at this moment, new ones first");
        static readonly GUIContent ViewBoneContent = new GUIContent("Bone",
            "Bone whose weights are displayed: click to search the list, use ◀ ▶ or [ ] for " +
            "the previous or next bone, or click a vertex to cycle through its strongest bones.");
        static readonly GUIContent ViewPrevBone = new GUIContent("◀", "Previous bone ([)");
        static readonly GUIContent ViewNextBone = new GUIContent("▶", "Next bone (])");
        const string ClipThroughItem = "Clipping Through Meshes";
        // 2.1.0, a test toggle (the owner: "checking from the source if it is occluded or not before and after").
        const string ShowThroughItem = "Count Source Showing Through (Test)";
        // 2026-11-18: the old count's filters and Check Clipping's moments (ClippingFilters, JointTurnMoments, MovedAsOne).
        const string ClipStillItem = "Leave Out Clipping of the Matching Pose";
        const string BackFacesItem = "Count Only Clipping Through Back Faces";
        const string SeenItem = "Count Only Clipping That Can Be Seen";
        const string GpuItem = "Measure Clipping on the GPU";
        const string FacesItem = "Count Clipping Inside Faces";
        const string ByTurnItem = "Check Clipping by Joint Turn";
        const string SkipUnbentItem = "Check Only Where the Pose Bends";

        // Anchors' colours, one per reason (an anchor plain grey: the usual case; the rest stand out). Past the anchor distance is
        // the same teal in Distance to source.
        static readonly Color32 AnchorColour = new Color32(190, 190, 190, 255);
        static readonly Color32 TooFarColour = new Color32(40, 176, 166, 255);
        static readonly Color32 VisibilityColour = new Color32(132, 206, 92, 255);
        static readonly Color32 NormalCheckColour = new Color32(240, 150, 40, 255);
        static readonly Color32 TearCheckColour = new Color32(215, 80, 200, 255);
        static readonly Color32 NoAnchorColour = new Color32(245, 215, 70, 255);
        static readonly Color32 KeptColour = new Color32(90, 140, 240, 255);
        static readonly Color32 KeptUnmatchedColour = new Color32(150, 110, 230, 255);
        // 2.1.0, glove-finger build: the Lock (kept).
        static readonly Color32 KeptLockColour = new Color32(110, 200, 240, 255);

        const float StripHeight = 24f;
        // The colour key under the strip, one height in every view so the picture stays put (2.1.0, twenty-second round:
        // a 50 px slot outside the frame, mostly empty, before), and the line under the picture.
        const float KeyBandHeight = 30f;
        const float FootHeight = 22f;
        // The bone list's state, kept so it opens where it was (a reviewer).
        [System.NonSerialized] UnityEditor.IMGUI.Controls.AdvancedDropdownState _bonePickerState;
        Vector2 _viewScroll;
        FixedList _viewListWidget;
        FixedList ViewList => _viewListWidget ??= new FixedList(PrefPrefix + "ViewListLimit", 6)
        {
            EmptyText = "Tick a target mesh in Meshes.",
            SearchRowRight = DrawListHeaderRight,
        };

        static GUIStyle _status, _centredDim, _tick;
        static GUIStyle StatusStyle => _status ??= new GUIStyle(BaviGui.DimMiniRightStyle);
        static GUIStyle CentredDim => _centredDim ??= new GUIStyle(BaviGui.DimLabelStyle) { alignment = TextAnchor.MiddleCenter, wordWrap = true };
        static GUIStyle TickStyle => _tick ??= new GUIStyle(BaviGui.DimMiniStyle) { alignment = TextAnchor.UpperCenter, clipping = TextClipping.Overflow };
        static GUIStyle _topTick, _leftTick;
        static GUIStyle TopTickStyle => _topTick ??= new GUIStyle(TickStyle) { alignment = TextAnchor.UpperRight };
        static GUIStyle LeftTickStyle => _leftTick ??= new GUIStyle(TickStyle) { alignment = TextAnchor.UpperLeft, clipping = TextClipping.Clip };

        // ── The card (narrow) and the pane (wide) ──

        void DrawViewerCard()
        {
            bool open = BaviGui.BeginSection(ViewerFold.Open, ViewerTitle);
            ViewerFold.Open = open;
            if (open) DrawViewerBody(Mathf.Clamp(position.width - 40f, 320f, 480f), inPane: false);
            BaviGui.EndSection(open);
        }

        void DrawViewerPane(Rect area)
        {
            GUILayout.BeginArea(area);
            _viewScroll = EditorGUILayout.BeginScrollView(_viewScroll);
            EditorGUILayout.BeginVertical(PageStyle);
            EditorGUILayout.Space(BaviGui.Gap);
            BaviGui.BeginFixedSection(ViewerTitle);
            // What is over and under the picture: the rows (a line when the generation is out of date), the strip, the key,
            // the line under the picture, the list (with its header row) and the card's margins (the card ends about 10 px
            // over the run bar, as it starts 10 px under the window's top: a critic found 24 px).
            float rows = (AnimationLines(true) + 2f + (StaleLine() != null ? 1f : 0f)) * BaviGui.RowHeight + 4f + StripLinesHeight(true)
                         + KeyBandHeight + FootHeight + 6f;
            float list = ViewList.Limit + 8f + BaviGui.RowHeight;
            DrawViewerBody(Mathf.Max(220f, area.height - rows - list - 58f), inPane: true);
            BaviGui.EndSection(true);
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        string StaleLine() => _generated != null && !IsCurrent(_generated) && _viewShowing == 0
            ? "Changed since Generate: " + string.Join(", ", ChangesSince(_generated)) + ". Generate again before Apply."
            : null;

        void DrawViewerBody(float pictureHeight, bool inPane)
        {
            float labelWidth = EditorGUIUtility.labelWidth;
            TestPose test = ShownTestPose();
            HandleViewerKeys();

            DrawAnimationRows(labelWidth, test, inPane);
            DrawTimeRow(labelWidth, test);
            // Target Meshes: Generated, Current Mesh
            RowCutter row = BaviGui.LabelRow(ViewTargetsContent, labelWidth);
            var items = new[]
            {
                new GUIContent(ViewTargetsItems[0].text, _generated == null ? "Nothing generated yet. Click Generate at the bottom of the window." : ViewTargetsItems[0].tooltip),
                ViewTargetsItems[1],
            };
            int showing = BaviGui.Segments(row.Rest, _viewShowing, items, new[] { _generated != null, true });
            if (showing != _viewShowing) _viewShowing = showing;
            string stale = StaleLine();
            if (stale != null)
            {
                row = new RowCutter(BaviGui.RowRect());
                row.Left(BaviGui.LabelInBox(labelWidth));
                BaviGui.FittedLabel(BaviGui.Middle(row.Rest, BaviGui.LineHeight), stale, BaviGui.Tinted(EditorStyles.label, BaviGui.WarningText), stale);
            }
            BaviGui.EndRows();

            // One frame round the strip, the key, the picture and the line under it, as one block (2.1.0, twenty-second
            // round, the critics: the key floated on the card between two frames, the line under the picture on the card).
            GUILayoutUtility.GetRect(0f, 4f, GUILayout.ExpandWidth(true));
            Rect strip = DrawShowStrip(inPane);
            Rect band = GUILayoutUtility.GetRect(0f, KeyBandHeight, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(band, BaviGui.CaptionFill);
            DrawKeyBand(band);

            // The picture (2.1.0, the owner: no tooltip over it; the hint is in the line under it while nothing else is)
            Rect picture = GUILayoutUtility.GetRect(0f, pictureHeight, GUILayout.ExpandWidth(true));
            if (_pane == null)
            {
                _pane = new PreviewPane();
                _pane.FrameRequested += FrameViewer;
                _pane.RepaintRequested += Repaint;
                _framePending = true;
            }
            if (_framePending && _viewBody?.Positions != null && Event.current.type == EventType.Repaint)
            {
                _framePending = false;
                FrameViewer();
            }
            // After a Check: the worst mesh's deepest area at the worst moment, once its clipping is known.
            if (_frameWorstMesh != null && !_clipStale && Event.current.type == EventType.Repaint)
            {
                ViewMesh m = _frameWorstMesh;
                _frameWorstMesh = null;
                if (_viewMeshes.Contains(m) && ClipShownCount(m) > 0) NextAreaOf(m, describe: false);
            }
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(picture, PreviewPalette.Background);
            if (_viewBody?.Positions != null)
            {
                HandlePictureMouse(picture);
                HandlePlayKey(picture);
                _pane.HandleInput(picture);
                var drawWatch = System.Diagnostics.Stopwatch.StartNew();
                _pane.Draw(picture, RenderViewer);
                if (Event.current.type == EventType.Repaint) _drawMs = (float)drawWatch.Elapsed.TotalMilliseconds;
                DrawClipMarkers(picture);
                DrawPickedVertex(picture);
                DrawHoverBadge(picture);
            }
            else GUI.Label(picture, _viewProblem ?? "Pick the source renderer in Meshes.", CentredDim);
            BaviGui.DrawFrame(picture);
            Rect foot = DrawPictureFoot(test);
            BaviGui.DrawFrame(new Rect(strip.x, strip.y, strip.width, foot.yMax - strip.y));
            GUILayoutUtility.GetRect(0f, 6f, GUILayout.ExpandWidth(true));

            if (_viewBody != null)
            {
                ViewList.ShowGrip = true;
                ViewList.Searchable = _viewMeshes.Count > 8;
                List<ViewMesh> order = ListOrder();
                ViewList.Draw(order.Count, (i, filter) => order[i].Renderer.name.IndexOf(filter, System.StringComparison.OrdinalIgnoreCase) >= 0,
                    (r, i) => DrawViewRow(r, order[i]));
            }
        }

        // ── Animation and Time ──

        static GUIContent _playIcon, _pauseIcon;
        static GUIContent PlayIcon => _playIcon ??= IconOr("PlayButton", "▶");
        static GUIContent PauseIcon => _pauseIcon ??= IconOr("PauseButton", "II");

        /// <summary>A built-in editor icon (the dark skin's when it is on), else <paramref name="text"/>. Lazy: icons cannot load in a static field's set-up.</summary>
        static GUIStyle _moreTests, _moreArrow;
        static GUIStyle MoreTestsStyle => _moreTests ??= new GUIStyle(EditorStyles.miniButton)
        {
            alignment = TextAnchor.MiddleLeft,
            padding = new RectOffset(6, 20, EditorStyles.miniButton.padding.top, EditorStyles.miniButton.padding.bottom),
        };
        static GUIStyle MoreArrowStyle => _moreArrow ??= new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter };

        static GUIContent IconOr(string name, string text)
        {
            GUIContent icon = EditorGUIUtility.IconContent(EditorGUIUtility.isProSkin ? "d_" + name : name);
            if (icon == null || icon.image == null) icon = EditorGUIUtility.IconContent(name);
            return icon != null && icon.image != null ? new GUIContent(icon.image) : new GUIContent(text);
        }

        /// <summary>
        /// The viewer's content width as the window's width gives it (the same in every event, unlike a layout rect): the pane's
        /// width less its card's 14 px each side, or the window's less the card's sides and the window's scroll bar.
        /// </summary>
        float ViewerWidth(bool inPane) => inPane ? position.width - SideWidth() - 3f - 28f : position.width - 42f;

        static TestPose PoseNamed(string name)
        {
            foreach (TestPose p in TestPoses.All) if (p.Name == name) return p;
            return null;
        }

        GUIContent[] QuickItems()
        {
            TestPose rom = PoseNamed(TestPoses.RangeOfMotionName);
            return new[]
            {
                new GUIContent("Matching Pose", $"The meshes as the transfer matched them (Positions ▸ Matching pose: {TransferPoseName()}), not animated"),
                new GUIContent(TestPoses.RangeOfMotionName, QuickTip(rom)),
            };
        }

        string QuickTip(TestPose p) => p == null ? "" : _viewSkeleton != null && !p.IsAvailable(_viewSkeleton)
            ? p.Tooltip + " Its bones are not on this avatar."
            : p.Tooltip + " Picked here, it plays from the start.";

        /// <summary>
        /// Whether the quick picks fit the control column by their text; when not, the Animation rows put the label on a
        /// line of its own and the picks under it at the card's width (a critic: never cut the names).
        /// </summary>
        bool QuickPicksFit(bool inPane)
        {
            float need = 0f;
            foreach (GUIContent c in QuickItems()) need += BaviGui.Fit(EditorStyles.miniButtonMid, c.text, 10f);
            return ViewerWidth(inPane) - BaviGui.LabelInBox(EditorGUIUtility.labelWidth) - BaviGui.Gap >= need;
        }

        float AnimationLines(bool inPane) => QuickPicksFit(inPane) ? 2f : 3f;

        /// <summary>
        /// Animation: the quick picks [Transfer pose | Full range of motion] (none blue while a test from
        /// More tests is shown), then the More tests pull-down (blue while it holds the choice) and Check Clipping.
        /// </summary>
        void DrawAnimationRows(float labelWidth, TestPose test, bool inPane)
        {
            bool fit = QuickPicksFit(inPane);
            Rect all = BaviGui.RowRect((fit ? 2f : 3f) * BaviGui.RowHeight);
            float h = BaviGui.RowHeight;
            var first = new RowCutter(new Rect(all.x, all.y, all.width, h));
            Rect name = first.Left(BaviGui.LabelInBox(labelWidth));
            BaviGui.FittedLabel(BaviGui.Middle(name, BaviGui.LineHeight), ViewAnimContent.text, EditorStyles.label, ViewAnimContent.tooltip);
            Rect picks, line;
            if (fit)
            {
                picks = first.Rest;
                var second = new RowCutter(new Rect(all.x, all.y + h, all.width, h));
                second.Left(BaviGui.LabelInBox(labelWidth));
                line = second.Rest;
            }
            else
            {
                picks = new Rect(all.x, all.y + h, all.width, h);
                line = new Rect(all.x, all.y + 2f * h, all.width, h);
            }

            TestPose rom = PoseNamed(TestPoses.RangeOfMotionName);
            // A saved animation that no longer exists (Range of motion and Extreme range of motion until the twenty-third round)
            // shows as the transfer pose, which is what the picture shows then.
            int selected = test == null ? 0 : test == rom ? 1 : -1;
            bool Can(TestPose p) => p != null && _viewSkeleton != null && p.IsAvailable(_viewSkeleton);
            using (new EditorGUI.DisabledScope(_viewBody == null))
            {
                int pick = BaviGui.Segments(picks, selected, QuickItems(), new[] { true, Can(rom) });
                if (pick != selected)
                {
                    if (pick == 0) SetAnimation("");
                    else if (pick == 1 && rom != null) SetAnimation(rom.ToString(), playFromStart: true);
                }

                var row = new RowCutter(line);
                bool loop = test != null && test.Seconds > 0f;
                // Check, at the line's end: the animation's every moment.
                Rect check = BaviGui.Middle(row.Right(BaviGui.Fit(EditorStyles.miniButton, ViewCheckContent.text, 14f)), BaviGui.LineHeight);
                GUIContent checkContent = loop ? (_checkByTurn ? ViewCheckByTurnContent : ViewCheckContent)
                    : new GUIContent(ViewCheckContent.text, "Select an animation first to run Check Clipping across its frames");
                if (!loop) GUI.Label(check, new GUIContent(string.Empty, checkContent.tooltip));
                using (new EditorGUI.DisabledScope(!loop || _viewMeshes.Count == 0))
                    if (GUI.Button(check, BaviGui.Tip(check, checkContent), EditorStyles.miniButton))
                    {
                        StopPlaying();
                        EditorApplication.delayCall += CheckLoop;
                    }

                // More tests: a mini button with an arrow, on (the joined buttons' blue) while it holds the choice (a critic: a tinted
                // pull-down drew a second, duller blue under the buttons' one).
                bool more = selected < 0 && test != null;
                Rect pull = BaviGui.Middle(row.Rest, BaviGui.LineHeight);
                string shown = more ? test.Name : ViewMoreContent.text;
                Color background = GUI.backgroundColor;
                if (more) GUI.backgroundColor = BaviGui.ToggleOnTint;
                var content = new GUIContent(BaviGui.Ellipsize(shown, MoreTestsStyle, pull.width - 24f), more ? test.Tooltip : ViewMoreContent.tooltip);
                bool clicked = GUI.Toggle(pull, more, BaviGui.Tip(pull, content), MoreTestsStyle) != more;
                GUI.backgroundColor = background;
                GUI.Label(new Rect(pull.xMax - 16f, pull.y, 12f, pull.height), "▾", MoreArrowStyle);
                if (clicked) ShowMoreTestsMenu(pull);
            }
        }

        /// <summary>
        /// More tests: one flat list (a critic: the groups' submenus hid every name behind a hover), each group under a greyed
        /// heading, the chosen one ticked; a test whose bones the avatar lacks greyed, never hidden.
        /// </summary>
        void ShowMoreTestsMenu(Rect r)
        {
            var menu = new GenericMenu();
            string group = null;
            foreach (TestPose p in TestPoses.All)
            {
                if (TestPoses.IsRangeOfMotion(p)) continue;
                if (p.Group != group)
                {
                    if (group != null) menu.AddSeparator("");
                    group = p.Group;
                    menu.AddDisabledItem(new GUIContent(group == TestPose.RotationGroup ? "Rotation: Bones Turned" : "Scale: Bones Scaled"));
                }
                if (_viewSkeleton != null && p.IsAvailable(_viewSkeleton))
                {
                    string key = p.ToString();
                    menu.AddItem(new GUIContent("    " + p.Name, p.Tooltip), _viewPose == key, () => SetAnimation(key));
                }
                else menu.AddDisabledItem(new GUIContent("    " + p.Name + "  (the bones are not on this avatar)"));
            }
            menu.DropDown(r);
        }

        void SetAnimation(string key, bool playFromStart = false)
        {
            if (key == _viewPose) return;
            _viewPose = key;
            TestPose test = ShownTestPose();
            // An animation starts at its middle, where most hold their full pose; Full range of motion plays from its start (a
            // critic: its middle looks like the transfer pose with the knees bent, as if nothing happened).
            _viewTime = test != null && test.Seconds > 0f && !playFromStart ? TestPoses.ShowAt(test) : 0f;
            StopPlaying();
            ClearLoop();
            _framePending = true;   // framed again on the new pose
            _frameHand = TestPoses.MovesHands(test);   // a finger test or Hands bend and turn: on a hand
            if (playFromStart && test != null && test.Seconds > 0f) StartPlaying();
            Repaint();
        }

        void DrawTimeRow(float labelWidth, TestPose test)
        {
            RowCutter row = BaviGui.LabelRow(ViewTimeContent, labelWidth);
            bool loop = test != null && test.Seconds > 0f;
            // Transfer pose: the row stays (the picture does not jump), greyed, with one tooltip over it all.
            if (!loop) GUI.Label(row.Rest, new GUIContent(string.Empty, TimeStillTip));
            using (new EditorGUI.DisabledScope(!loop || _viewBody == null))
            {
                Rect play = BaviGui.Middle(row.Left(28f), BaviGui.LineHeight);
                Color background = GUI.backgroundColor;
                if (_viewPlaying) GUI.backgroundColor = BaviGui.ToggleOnTint;
                // Unity's own play and pause icons (2.1.0, nineteenth round, the owner: the pause sign was two text bars).
                GUIContent icon = _viewPlaying ? PauseIcon : PlayIcon;
                bool playing = GUI.Toggle(play, _viewPlaying, new GUIContent(icon.text, icon.image, _viewPlaying ? "Pause (Space)" : "Play the animation (Space)"), EditorStyles.miniButton);
                GUI.backgroundColor = background;
                if (playing != _viewPlaying)
                {
                    if (playing) StartPlaying();
                    else StopPlaying();
                }
                SettingRows.Unit(ref row, "s");
                Rect slider = BaviGui.Middle(row.Rest, BaviGui.LineHeight);
                if (!loop)
                {
                    // A still pose has no time: an empty field, not a 0 (a critic: four greyed controls and a 0 read as broken).
                    GUI.HorizontalSlider(SliderTrack(slider), 0f, 0f, 1f);
                    EditorGUI.TextField(new Rect(slider.xMax - EditorGUIUtility.fieldWidth, slider.y, EditorGUIUtility.fieldWidth, slider.height), string.Empty);
                    return;
                }
                HandleMomentMarks(slider, test);
                EditorGUI.BeginChangeCheck();
                float time = EditorGUI.Slider(slider, _viewTime, 0f, test.Seconds);
                if (EditorGUI.EndChangeCheck())
                {
                    _viewTime = time;
                    if (_viewPlaying) _playFrom = EditorApplication.timeSinceStartup - _viewTime;
                    // Dragged (not typed): the quick bake until it is let go (2.1.0, twentieth round).
                    else if (GUIUtility.hotControl != 0) _viewScrubbing = true;
                }
                DrawMoveTicks(slider, test);
                DrawMomentMarks(slider, test);
            }
        }

        /// <summary>
        /// A loop made of moves on the track (Full range of motion and Hands bend and turn, every 1.5 s; Fingers curl one at a time, every second): a
        /// short tick at each change of move.
        /// </summary>
        void DrawMoveTicks(Rect slider, TestPose test)
        {
            float every = TestPoses.MoveSeconds(test);
            if (every <= 0f || Event.current.type != EventType.Repaint) return;
            Rect track = SliderTrack(slider);
            Color tick = EditorGUIUtility.isProSkin ? new Color(1f, 1f, 1f, 0.35f) : new Color(0f, 0f, 0f, 0.35f);
            for (float t = every; t < test.Seconds - 0.01f; t += every)
                EditorGUI.DrawRect(new Rect(Mathf.Round(MomentX(track, t, test.Seconds)), track.y + 1f, 1f, 4f), tick);
        }

        /// <summary>The slider part of an <see cref="EditorGUI.Slider(Rect, float, float, float)"/> (its number field is at the right).</summary>
        static Rect SliderTrack(Rect slider) => new Rect(slider.x, slider.y, Mathf.Max(20f, slider.width - EditorGUIUtility.fieldWidth - 5f), slider.height);

        float MomentX(Rect track, float time, float seconds) => track.x + 5f + (track.width - 10f) * Mathf.Clamp01(time / seconds);

        /// <summary>
        /// The moments the last Check looked at, under the slider's track: a mark each, taller where there was more clipping
        /// (new clipping with a generation), in the warning colour where there was any.
        /// </summary>
        void DrawMomentMarks(Rect slider, TestPose test)
        {
            if (_loopTimes == null || Event.current.type != EventType.Repaint) return;
            Rect track = SliderTrack(slider);
            int most = 0;
            for (int k = 0; k < _loopTimes.Length; k++) most = Mathf.Max(most, MomentCount(k));
            // Along the foot of the slider, growing up from it: 2 px with none, up to 6 px for the worst (a critic: 7 px touched
            // the row's rule under it).
            float foot = track.yMax - 1f;
            Color none = EditorGUIUtility.isProSkin ? new Color(1f, 1f, 1f, 0.35f) : new Color(0f, 0f, 0f, 0.35f);
            Color some = new Color(BaviGui.WarningText.r, BaviGui.WarningText.g, BaviGui.WarningText.b, 0.55f);
            for (int k = 0; k < _loopTimes.Length; k++)
            {
                int n = MomentCount(k);
                float x = Mathf.Round(MomentX(track, _loopTimes[k], test.Seconds));
                bool worst = n > 0 && n == most;
                float h = n == 0 ? 2f : worst ? 6f : 3f + 2f * n / Mathf.Max(1, most);
                EditorGUI.DrawRect(new Rect(x - (worst ? 1.5f : 1f), foot - h, worst ? 3f : 2f, h), n == 0 ? none : worst ? BaviGui.WarningText : some);
            }
        }

        /// <summary>A click on a mark goes to that moment exactly: the nearest mark (a critic: 42 marks overlap on a short track).</summary>
        void HandleMomentMarks(Rect slider, TestPose test)
        {
            Event e = Event.current;
            if (_loopTimes == null || e.type != EventType.MouseDown || e.button != 0) return;
            Rect track = SliderTrack(slider);
            if (e.mousePosition.y < track.center.y + 1f || e.mousePosition.y > track.yMax + 2f) return;
            // On the knob: the slider's own (a drag must start).
            if (Mathf.Abs(e.mousePosition.x - MomentX(track, _viewTime, test.Seconds)) < 7f) return;
            int nearest = -1;
            float best = 4f;
            for (int k = 0; k < _loopTimes.Length; k++)
            {
                float off = Mathf.Abs(e.mousePosition.x - MomentX(track, _loopTimes[k], test.Seconds));
                if (off > best) continue;
                best = off;
                nearest = k;
            }
            if (nearest < 0) return;
            StopPlaying();
            _viewTime = _loopTimes[nearest];
            e.Use();
            Repaint();
        }

        // ── The strip on the picture ──

        // The longest name the View pull-down shows, so the strip's one or two lines do not change with the view.
        const string LongestViewName = "Weight Change: Center smoothing's second pass";

        /// <summary>
        /// Whether the strip takes two lines: the View pull-down's longest name (or Bone weight's view, arrows and a bone) and the
        /// right group do not fit one line. One answer per window width, so the picture never moves with the view.
        /// </summary>
        bool StripTwoLines(bool inPane)
        {
            float right = BaviGui.Fit(EditorStyles.popup, "Source: See-through", 22f) + BaviGui.Fit(EditorStyles.miniButton, ViewWireButton.text, 14f)
                          + 18f + 3f * BaviGui.Gap;
            // The popup's own size holds its arrow; a bone's name is shortened with "…" past 120 px.
            float view = Mathf.Max(BaviGui.Fit(EditorStyles.popup, LongestViewName, 4f),
                BaviGui.Fit(EditorStyles.popup, "Bone Weight", 26f) + 48f + 120f + 2f * BaviGui.Gap);
            return ViewerWidth(inPane) - 10f < view + BaviGui.Gap + right;
        }

        float StripLinesHeight(bool inPane) => StripTwoLines(inPane) ? 2f * StripHeight - 2f : StripHeight;

        float SideWidth() => Mathf.Clamp(Mathf.Floor(position.width * 0.5f), 380f, 560f);

        /// <summary>
        /// The strip on the picture, in Advanced Shape Transfer's order: [View ▾ to the right group] [Source: Solid ▾] [Wireframe] ⋮
        /// (2.1.0, twenty-second round, the critics: a View pull-down sized to its name left a hole of a new size in every view).
        /// Bone weight puts [◀|▶] [bone ▾] after its View pull-down, in the strip. Narrow: View on line 1, the rest on line 2.
        /// </summary>
        Rect DrawShowStrip(bool inPane)
        {
            bool twoLines = StripTwoLines(inPane);
            Rect r = GUILayoutUtility.GetRect(0f, StripLinesHeight(inPane), GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(r, BaviGui.CaptionFill);
            var first = new RowCutter(new Rect(r.x + 5f, r.y + 1f, r.width - 8f, StripHeight - 1f));
            RowCutter row = twoLines ? new RowCutter(new Rect(r.x + 5f, r.y + StripHeight - 2f, r.width - 8f, StripHeight - 1f)) : first;

            // ⋮: the less used (a blue dot while any is not as by default)
            Rect menuRect = row.Right(18f);
            // 2026-11-19: the three filters, Check Clipping by Joint Turn and Measure Clipping on the GPU are on by default (C-1);
            // Clipping Through Meshes too since 2026-11-21 (the owner).
            bool changed = !_viewClipThrough || _viewShowThrough || !_clipStill || !_clipBackFaces || !_clipSeen || !_clipGpu || _clipFaces || !_checkByTurn || _checkSkipUnbent;
            if (BaviGui.RowMenuButton(menuRect, "Less used: " + ClipThroughItem + ", what Clipping leaves out, how Check Clipping picks its moments, " +
                                                ShowThroughItem + (changed ? " (one is changed from its default)" : "")))
            {
                var menu = new GenericMenu();
                menu.AddItem(new GUIContent(ClipThroughItem), _viewClipThrough, () => { _viewClipThrough = !_viewClipThrough; Repaint(); });
                menu.AddSeparator("");
                // 2026-11-18, the owner's problems with the old count: each filter its own toggle, off by default.
                void Filter(string item, bool on, System.Action flip)
                {
                    if (_viewShowThrough) menu.AddDisabledItem(new GUIContent(item + "  (not with Source Showing Through)"), on);
                    else menu.AddItem(new GUIContent(item), on, () => { flip(); ClipFiltersChanged(); });
                }
                Filter(ClipStillItem, _clipStill, () => _clipStill = !_clipStill);
                Filter(BackFacesItem, _clipBackFaces, () => _clipBackFaces = !_clipBackFaces);
                Filter(SeenItem, _clipSeen, () => _clipSeen = !_clipSeen);
                // 2026-11-19: a face clipping in its middle, its corners outside; measured on the GPU only.
                if (!_clipGpu || _viewShowThrough) menu.AddDisabledItem(new GUIContent(FacesItem + "  (with " + GpuItem + ")"), _clipFaces);
                else Filter(FacesItem, _clipFaces, () => _clipFaces = !_clipFaces);
                menu.AddSeparator("");
                menu.AddItem(new GUIContent(ByTurnItem), _checkByTurn, () => { _checkByTurn = !_checkByTurn; Repaint(); });
                if (_viewShowThrough) menu.AddDisabledItem(new GUIContent(SkipUnbentItem + "  (not with Source Showing Through)"), _checkSkipUnbent);
                else if (_clipGpu && ClippingGpu.Supported) menu.AddDisabledItem(new GUIContent(SkipUnbentItem + "  (not needed on the GPU)"), _checkSkipUnbent);
                else menu.AddItem(new GUIContent(SkipUnbentItem), _checkSkipUnbent, () => { _checkSkipUnbent = !_checkSkipUnbent; Repaint(); });
                menu.AddSeparator("");
                // 2026-11-19: the first way's count (the same answers) measured on the graphics card, step 4 of the route; it
                // replaced the count from pictures (2026-11-18, a prototype, removed at the owner's word). Without compute
                // shaders the CPU's count runs.
                if (!ClippingGpu.Supported) menu.AddDisabledItem(new GUIContent(GpuItem + "  (this graphics card cannot: compute shaders)"), false);
                else if (_viewShowThrough) menu.AddDisabledItem(new GUIContent(GpuItem + "  (not with Source Showing Through)"), _clipGpu);
                else menu.AddItem(new GUIContent(GpuItem), _clipGpu, () => { _clipGpu = !_clipGpu; _gpuFailed = false; ClipFiltersChanged(); });
                menu.AddItem(new GUIContent(ShowThroughItem), _viewShowThrough, () => SetShowThrough(!_viewShowThrough));
                menu.ShowAsContext();
            }
            if (changed && Event.current.type == EventType.Repaint)
                GUI.DrawTexture(new Rect(menuRect.xMax - 6f, menuRect.y + 3f, 5f, 5f), Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f,
                    BaviGui.ToggleOnTint, 0f, 2.5f);

            string source = "Source: " + ViewBodyItems[Mathf.Clamp(_viewSource, 0, 2)].text;
            float sourceWidth = BaviGui.Fit(EditorStyles.popup, source, 22f);
            float wireWidth = BaviGui.Fit(EditorStyles.miniButton, ViewWireButton.text, 14f);
            Rect wireRect, sourceRect;
            if (twoLines)
            {
                sourceRect = row.Left(sourceWidth);
                wireRect = row.Left(wireWidth);
            }
            else
            {
                wireRect = row.Right(wireWidth);
                sourceRect = row.Right(sourceWidth);
            }
            sourceRect = BaviGui.Middle(sourceRect, BaviGui.LineHeight);
            if (EditorGUI.DropdownButton(sourceRect, new GUIContent(source, ViewBodyContent.tooltip), FocusType.Keyboard, EditorStyles.popup))
            {
                var menu = new GenericMenu();
                for (int i = 0; i < ViewBodyItems.Length; i++)
                {
                    int pick = i;
                    menu.AddItem(new GUIContent("Source Mesh/" + ViewBodyItems[i].text), _viewSource == i, () => { _viewSource = pick; Repaint(); });
                }
                menu.DropDown(sourceRect);
            }
            wireRect = BaviGui.Middle(wireRect, BaviGui.LineHeight);
            Color background = GUI.backgroundColor;
            if (_viewWire) GUI.backgroundColor = BaviGui.ToggleOnTint;
            bool wire = GUI.Toggle(wireRect, _viewWire, BaviGui.Tip(wireRect, ViewWireButton), EditorStyles.miniButton);
            GUI.backgroundColor = background;
            if (wire != _viewWire) _viewWire = wire;

            // The View pull-down: to the right group (line 1 alone when narrow); Bone weight's bone after it.
            if (!twoLines) row.Right(2f);
            RowCutter view = twoLines ? first : row;
            string label = "View: " + ViewModeName();   // 2.1.0, the owner: say it is a view of the colours
            float viewWidth = _viewMode == ColWeights ? Mathf.Min(view.Width, BaviGui.Fit(EditorStyles.popup, label, 26f)) : view.Width;
            Rect viewRect = BaviGui.Middle(view.Left(viewWidth), BaviGui.LineHeight);
            if (EditorGUI.DropdownButton(viewRect, new GUIContent(label, ViewModeContent.tooltip), FocusType.Keyboard, EditorStyles.popup))
                ShowViewMenu(viewRect);
            if (_viewMode == ColWeights) DrawBonePicker(ref view);
            return r;
        }

        /// <summary>Bone weight's bone: [◀|▶] joined, then the bone's pull-down to the end of <paramref name="row"/>.</summary>
        void DrawBonePicker(ref RowCutter row)
        {
            using (new EditorGUI.DisabledScope(_viewBody == null))
            {
                Rect pair = BaviGui.Middle(row.Left(48f), BaviGui.LineHeight);
                var prev = new Rect(pair.x, pair.y, 24f, pair.height);
                var next = new Rect(pair.x + 24f, pair.y, 24f, pair.height);
                if (GUI.Button(prev, BaviGui.Tip(prev, ViewPrevBone), EditorStyles.miniButtonLeft)) StepBone(-1);
                if (GUI.Button(next, BaviGui.Tip(next, ViewNextBone), EditorStyles.miniButtonRight)) StepBone(1);
                Rect r = BaviGui.Middle(row.Rest, BaviGui.LineHeight);
                string bone = "Bone: " + (string.IsNullOrEmpty(_viewBone) ? "None" : _viewBone);
                if (EditorGUI.DropdownButton(r, new GUIContent(BaviGui.Ellipsize(bone, EditorStyles.popup, r.width - 18f), ViewBoneContent.tooltip), FocusType.Keyboard, EditorStyles.popup))
                {
                    List<string> bones = WeightedBones(out List<string> own, out List<string> sourceOnly);
                    _bonePickerState ??= new UnityEditor.IMGUI.Controls.AdvancedDropdownState();
                    new BonePickerDropdown(_bonePickerState, bones, own, sourceOnly, _viewBone, pick => { _viewBone = pick; Repaint(); }).Show(r);
                }
            }
        }

        /// <summary>The view on show, as the pull-down names it.</summary>
        string ViewModeName()
        {
            switch (_viewMode)
            {
                case ColDistance: return "Distance to Source";
                case ColWeights: return "Bone Weight";
                case ColChange: return "Weight Change ▸ " + StepSettingNames[ShownStep()];
                case ColClipping: return _viewShowThrough ? "Clipping ▸ Source Showing Through (Test)" : "Clipping";
                default: return "Copied or Filled In";   // 2.1.0, the owner: "Anchors" was too vague
            }
        }

        /// <summary>The View pull-down: every view, Weight change's steps in the order they run (one that did not run greyed).</summary>
        void ShowViewMenu(Rect r)
        {
            var menu = new GenericMenu();
            void Pick(int mode, int step = -1)
            {
                _viewMode = mode;
                if (step >= 0) _viewStep = step;
                ClearHover();
                Repaint();
            }
            menu.AddItem(new GUIContent("Copied or Filled In"), _viewMode == ColAnchors, () => Pick(ColAnchors));
            menu.AddItem(new GUIContent("Distance to Source"), _viewMode == ColDistance, () => Pick(ColDistance));
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("Bone Weight"), _viewMode == ColWeights, () => Pick(ColWeights));
            menu.AddSeparator("");
            bool[] ran = StepsRun();
            int shown = ShownStep();
            for (int i = 0; i < StepSettingNames.Length; i++)
            {
                int step = i;
                var item = new GUIContent("Weight Change/" + StepSettingNames[i]);
                if (ran[i]) menu.AddItem(item, _viewMode == ColChange && shown == i, () => Pick(ColChange, step));
                else menu.AddDisabledItem(new GUIContent(item.text + "  (off)"));
                if (i == 0) menu.AddSeparator("Weight Change/");
            }
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("Clipping"), _viewMode == ColClipping, () => Pick(ColClipping));
            menu.DropDown(r);
        }

        // ── The colour key ──

        /// <summary>
        /// The key in its band under the strip, from the band's left, with no label of its own: the View pull-down above names
        /// it (2.1.0, twenty-second round, the critics: "Anchors" under [Anchors ▾] said it twice, and pushed the key into the
        /// control column, where it wrapped). Its explanation is the band's tooltip.
        /// </summary>
        void DrawKeyBand(Rect band)
        {
            var inner = new Rect(band.x + 6f, band.y, band.width - 12f, band.height);
            switch (_viewMode)
            {
                case ColClipping:
                    GUI.Label(band, new GUIContent(string.Empty, _viewShowThrough ? ShowThroughKeyTip : ClippingKeyTipNow()));
                    if (_viewMeshes.Count == 0) break;
                    // With Generated, all of its clipping: the new in the mesh's colour, what Current has too dimmed (the owner, 2026-11-17).
                    bool withGen = _generated != null && _viewShowing == 0;
                    var line = new RowCutter(BaviGui.Middle(inner, 15f), 12f);
                    Color32 grey = _viewShowThrough ? PreviewPalette.BodyGrey : PreviewPalette.ClothingGrey;
                    string first = _viewShowThrough
                        ? withGen ? "new: the covering mesh's color" : "source showing: the covering mesh's color"
                        : withGen ? "new: the mesh's color" : "clipping: the mesh's color";
                    void Bars(string text, bool dim)
                    {
                        Rect cell = line.Left(Mathf.Min(16f + BaviGui.Fit(BaviGui.DimMiniStyle, text, 2f), line.Width));
                        if (Event.current.type == EventType.Repaint)
                            for (int k = 0; k < 3; k++)
                                EditorGUI.DrawRect(new Rect(cell.x + k * 4f, cell.center.y - 5f, 4f, 10f),
                                    dim ? (Color)Color32.Lerp(PreviewPalette.Mesh(k), grey, AlsoBeforeDim) : (Color)PreviewPalette.Mesh(k));
                        GUI.Label(new Rect(cell.x + 16f, cell.y, cell.width - 16f, cell.height), text, BaviGui.DimMiniStyle);
                    }
                    Bars(first, false);
                    if (withGen) Bars("with Current too: dimmer", true);
                    Swatch(ref line, grey, "no clipping", null);
                    break;
                case ColAnchors:
                    DrawAnchorsKey(inner);
                    break;
                case ColDistance:
                    DrawDistanceKey(inner);
                    break;
                case ColWeights:
                    DrawRamp(inner, WeightTip, WeightColourAt, new List<(float, string)> { (0.5f, "0.5") }, "1", null,
                        string.IsNullOrEmpty(_viewBone) ? "Pick a bone in the strip above." : null);
                    break;
                case ColChange:
                {
                    if (ShownStep() > 0)
                    {
                        DrawStepRamp(inner);
                        break;
                    }
                    var swatches = new List<(Color32, string)> { (PreviewPalette.ClothingGrey, "unchanged") };
                    if (AnyKept()) swatches.Add((KeptColour, "kept"));
                    DrawRamp(inner, ChangeTip, x => HeatRamp.At(HeatRamp.FirstShade + (1f - HeatRamp.FirstShade) * x),
                        new List<(float, string)> { (0.5f, "0.5") }, "1", swatches, _generated == null ? "Generate to compare" : null);
                    break;
                }
            }
        }

        const string ClippingKeyTip =
            "Target vertices inside the source mesh in this pose, in their mesh's color (the list's " +
            "chips). With Generated, the clipping the new weights cause is in full color and the clipping the current weights " +
            "have too is dimmer. The strip's ⋮ ▸ Clipping Through Meshes draws it through what is in front of it.";

        /// <summary>The key's tooltip with the ⋮'s filters that are on (2026-11-18).</summary>
        string ClippingKeyTipNow()
        {
            string tip = ClippingKeyTip;
            if (_clipStill) tip += " Not counted: a vertex no more than 1 mm deeper than in the matching pose.";
            if (_clipBackFaces) tip += " Not counted: a vertex where the source came in through the mesh's front faces.";
            if (_clipSeen) tip += " Not counted: a vertex where the source over it cannot be seen from any side.";
            if (_clipFaces && UseGpu) tip += " Counted too: a face whose middle is inside the source, its vertices marked.";
            return tip;
        }

        const string ShowThroughKeyTip =
            "Source vertices a mesh covered in the matching pose that can be seen in this pose, on the source, in the color of the " +
            "mesh that covered them, where the source came through that mesh. Skin that comes out from under a mesh (past a " +
            "skirt's hem) and clipping hidden in a fold or under another mesh are not counted. With Generated, what the new " +
            "weights cause is in full color and what the current weights have too is dimmer.";

        /// <summary>A step's ramp: how much it moved each vertex, to the most it moved any vertex shown; its settings in the tooltip.</summary>
        void DrawStepRamp(Rect band)
        {
            int step = ShownStep();
            WeightStep ws = (WeightStep)(step - 1);
            float top = StepTop(ws);
            string summary = StepSettings(ws, _viewGen?.Settings);
            var swatches = new List<(Color32, string)> { (PreviewPalette.ClothingGrey, "unchanged") };
            if (AnyKept()) swatches.Add((KeptColour, "kept"));
            DrawRamp(band, $"How much {StepSettingNames[step]} changed each vertex's weights: half the sum of each bone's difference before " +
                    $"and after it. The scale ends at the most it moved any vertex shown ({top:0.00}). Its settings: {summary}",
                x => HeatRamp.At(HeatRamp.FirstShade + (1f - HeatRamp.FirstShade) * x), null, top.ToString("0.00"), swatches, null);
        }

        /// <summary>
        /// Anchors' key: a chip for each reason a vertex has the weights it has, named after the setting that decided it (the
        /// owner: "simply put the name of the setting"), only those some vertex shown has: Anchor, then Filled in by Anchor
        /// distance, Visibility filtering, Normal check, Tear check, then Part with no anchor, then Kept by Mask or Unmatched
        /// bones. One line when they fit (centred in the band), else two of 15 px.
        /// </summary>
        void DrawAnchorsKey(Rect band)
        {
            GUI.Label(band, new GUIContent(string.Empty, AnchorsTip));
            if (_generated == null)
            {
                BaviGui.FittedLabel(BaviGui.Middle(band, BaviGui.LineHeight), "Generate to see how each vertex got its weights.", BaviGui.DimMiniStyle);
                return;
            }
            int[] counts = CountReasons();
            // The entries in order; a caption goes with the chip after it, so it never ends a line alone.
            var entries = new List<(string Caption, Match Reason)> { (null, Match.Anchor) };
            bool filledCaption = true;
            foreach (Match m in new[] { Match.AnchorDistance, Match.Visibility, Match.NormalCheck, Match.TearCheck })
            {
                if (m != Match.AnchorDistance && counts[(int)m] == 0) continue;
                entries.Add((filledCaption ? "Filled in:" : null, m));
                filledCaption = false;
            }
            if (counts[(int)Match.NoAnchor] > 0) entries.Add((null, Match.NoAnchor));
            bool keptCaption = true;
            foreach (Match m in new[] { Match.KeptMask, Match.KeptUnmatched, Match.KeptLock })
            {
                if (counts[(int)m] == 0) continue;
                entries.Add((keptCaption ? "Kept:" : null, m));
                keptCaption = false;
            }
            float Width((string Caption, Match Reason) e) => (e.Caption != null ? BaviGui.Fit(BaviGui.DimMiniStyle, e.Caption, 2f) + 6f : 0f)
                                                             + 16f + BaviGui.Fit(BaviGui.DimMiniStyle, ReasonName(e.Reason), 2f);
            const float between = 12f;
            float total = -between;
            foreach (var e in entries) total += Width(e) + between;
            bool oneLine = total <= band.width;
            var line = new RowCutter(oneLine ? BaviGui.Middle(band, 15f) : new Rect(band.x, band.y, band.width, 15f), between);
            bool second = oneLine;
            foreach (var e in entries)
            {
                float w = Width(e);
                if (w > line.Width)
                {
                    if (second) break;   // a third line has no room: the rest are in the band's tooltip
                    second = true;
                    line = new RowCutter(new Rect(band.x, band.y + 15f, band.width, 15f), between);
                    if (w > line.Width) break;
                }
                Rect cell = line.Left(w);
                if (e.Caption != null)
                {
                    float cw = BaviGui.Fit(BaviGui.DimMiniStyle, e.Caption, 2f);
                    GUI.Label(new Rect(cell.x, cell.y, cw, cell.height), e.Caption, BaviGui.DimMiniStyle);
                    cell.xMin += cw + 6f;
                }
                if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(new Rect(cell.x, cell.center.y - 5f, 10f, 10f), ReasonColour(e.Reason));
                GUI.Label(new Rect(cell.x + 14f, cell.y, cell.width - 14f, cell.height), new GUIContent(ReasonName(e.Reason), ReasonTip(e.Reason)), BaviGui.DimMiniStyle);
            }
        }

        const string AnchorsTip =
            "How each target vertex got its weights. Copied: within the anchor distance of the source mesh and past every check, it " +
            "copies the source's weights at its closest point. Filled in: not an anchor, so its weights are filled in smoothly from the " +
            "anchors round it; the chip names the setting that decided it. Part with no anchor: a loose part with no anchor at all, whose " +
            "weights come from the nearest anchors of every target mesh. Kept: its weights are not changed (the Mask, or only Unmatched bones).";

        /// <summary>A swatch and its word, cut from the left of <paramref name="row"/> (dropped when it does not fit).</summary>
        static void Swatch(ref RowCutter row, Color32 colour, string text, string tip)
        {
            float w = 14f + BaviGui.Fit(BaviGui.DimMiniStyle, text, 2f);
            if (w > row.Width) return;
            Rect cell = row.Left(w);
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(new Rect(cell.x, cell.center.y - 5f, 10f, 10f), colour);
            GUI.Label(new Rect(cell.x + 14f, cell.y, cell.width - 14f, cell.height), new GUIContent(text, tip), BaviGui.DimMiniStyle);
        }

        /// <summary>Distance to source's key: 0 to the anchor distance (each mesh against its own), past it in one colour.</summary>
        void DrawDistanceKey(Rect band)
        {
            float anchor = AnchorDistance(out float top, out bool differ);
            string tip = "How far each target vertex was from its closest point on the source mesh when matched." +
                         (anchor > 0f ? "The scale ends at the mesh's own anchor distance (Auto gives each mesh its own; each row says it); past it, teal." : "");
            string topText = anchor <= 0f ? FormatLength(top) : differ ? "anchor distance" : "anchor distance " + FormatLength(anchor);
            DrawRamp(band, tip, x => HeatRamp.At(HeatRamp.FirstShade + (1f - HeatRamp.FirstShade) * x), null, topText,
                anchor > 0f ? new List<(Color32, string)> { (TooFarColour, "past anchor distance") } : null,
                _generated == null ? "Generate to measure the distances" : null);
        }

        /// <summary>The settings of a step, in a line (from the settings the shown generation ran with).</summary>
        static string StepSettings(WeightStep step, WeightTransferSettings s)
        {
            if (s == null) return "";
            switch (step)
            {
                case WeightStep.Proximity:
                    return $"Blend from {(s.ProximityBlendMode == ProximityBlendMode.NearestFaceInterpolated ? "Nearest face" : "Nearest vertex")} · " +
                           $"Full blend within {FormatLength(s.ProximityCloseThreshold)} · No blend past {FormatLength(s.ProximityFarThreshold)}";
                case WeightStep.Smoothing:
                    return $"Mode {(s.SmoothingMode == SmoothingMode.Spatial ? "Spatial" : "Topology")} · Passes {s.SmoothingIterations} · Strength {s.SmoothingStrength:0.##}" +
                           (s.SmoothingMode == SmoothingMode.Spatial ? $" · Spatial radius {FormatLength(s.SpatialSmoothRadius)}" : "") +
                           (s.SmoothingDistanceLimit > 0f ? $" · Full strength at {FormatLength(s.SmoothingDistanceLimit)}" : "");
                case WeightStep.CrossSide:
                    return $"Sample radius {FormatLength(s.CrossSideSampleRadius)} · Center width {FormatLength(s.CrossSideCenterWidth)} · Bone center width {FormatLength(s.CrossSideBoneCenterThreshold)}";
                case WeightStep.Mirror:
                    return (s.MirrorReach > 0f ? $"Band from center {FormatLength(s.MirrorReach)}" : "Band from center: the whole mesh") +
                           $" · Strength {s.MirrorSmoothingStrength:0.##} · Mirror vertex within {FormatLength(s.MirrorTolerance)}";
                case WeightStep.CentrePass:
                    return (s.CentrePassRegion == CentreRegion.Bones ? $"Bones \"{s.CentrePassBones}\"" : $"Vertex group {s.CentrePassGroup}") +
                           $" · Second-pass band {FormatLength(s.CentrePassReach)} · Spatial radius {FormatLength(s.CentrePassRadius)} · Passes {s.CentrePassPasses} · Strength {s.CentrePassStrength:0.##}";
                default:
                    return "From the nearest anchors of every target mesh";
            }
        }

        string _anyKeptKey;
        bool _anyKept;

        /// <summary>Whether a vertex of the generation is kept: read once per generation (it read every vertex on each GUI pass).</summary>
        bool AnyKept()
        {
            var keyText = new System.Text.StringBuilder().Append(_viewGen?.At.Ticks);
            foreach (ViewMesh m in _viewMeshes) keyText.Append('|').Append(m.Renderer.GetInstanceID()).Append(m.Gen != null ? 'g' : '-');
            string key = keyText.ToString();
            if (_anyKeptKey == key) return _anyKept;
            _anyKeptKey = key;
            _anyKept = false;
            foreach (ViewMesh m in _viewMeshes)
                if (m.Gen?.KeptVertices != null)
                    foreach (bool k in m.Gen.KeptVertices) if (k) return _anyKept = true;
            return false;
        }

        const string ChangeTip = "Weight Change: half the sum of each bone's weight difference: 0 none, 1 every weight moved to other bones";
        string WeightTip => $"Bone Weight: {_viewBone}'s weight on each vertex, in Blender's colors";

        float _swatchSlot;

        /// <summary>
        /// The width every ramp with swatches leaves for them, the widest set any view has, so the ramps end at one place (a
        /// critic: Distance, Weight change and a step ended theirs at three).
        /// </summary>
        float SwatchSlot()
        {
            if (_swatchSlot > 0f) return _swatchSlot;
            float W(string t) => 14f + BaviGui.Fit(BaviGui.DimMiniStyle, t, 2f);
            return _swatchSlot = Mathf.Max(W("past anchor distance"), W("unchanged") + 10f + W("kept")) + 8f;
        }

        /// <summary>
        /// A key in the band: the ramp with its ticks and the top's label, swatches after it in their slot; <paramref name="tip"/>
        /// over it all. A note in place of the ramp when there is nothing to show yet.
        /// </summary>
        void DrawRamp(Rect band, string tip, System.Func<float, Color> ramp, List<(float At, string Text)> ticks, string topText,
            List<(Color32 Colour, string Text)> swatches, string note, string zeroText = "0")
        {
            GUI.Label(band, new GUIContent(string.Empty, tip));
            if (note != null)
            {
                BaviGui.FittedLabel(BaviGui.Middle(band, BaviGui.LineHeight), note, BaviGui.DimMiniStyle, note);
                return;
            }
            float slot = swatches != null ? Mathf.Min(SwatchSlot(), band.width * 0.4f) : 0f;
            var bar = new Rect(band.x + 4f, band.y + 5f, band.width - 4f - slot, 9f);
            float ty = bar.yMax + 1f;
            float topWidth = BaviGui.Fit(TickStyle, topText, 0f);
            if (Event.current.type != EventType.Repaint) return;
            int steps = Mathf.Max(8, (int)bar.width / 3);
            for (int i = 0; i < steps; i++)
                EditorGUI.DrawRect(new Rect(bar.x + bar.width * i / steps, bar.y, Mathf.Ceil(bar.width / steps), bar.height), ramp(i / (steps - 1f)));
            GUI.Label(new Rect(bar.x - 4f, ty, 30f, 12f), zeroText, LeftTickStyle);
            // Clear of the 0's label and the top's (its width, so a long "anchor distance 40.7 cm" is never written over).
            if (ticks != null)
            {
                var placed = new List<float>();
                foreach (var (at, text) in ticks)
                {
                    float x = bar.x + bar.width * at;
                    float half = BaviGui.Fit(TickStyle, text, 0f) * 0.5f + 4f;
                    if (x - bar.x < half + 8f || bar.xMax - x < topWidth + half + 4f) continue;
                    bool clash = false;
                    foreach (float p in placed) if (Mathf.Abs(p - x) < half + 22f) clash = true;
                    if (clash) continue;
                    placed.Add(x);
                    EditorGUI.DrawRect(new Rect(x, bar.y, 1f, bar.height), new Color(0f, 0f, 0f, 0.5f));
                    GUI.Label(new Rect(x - 40f, ty, 80f, 12f), text, TickStyle);
                }
            }
            // The top: a line at its end (the anchor distance), its label under it.
            EditorGUI.DrawRect(new Rect(bar.xMax - 1f, bar.y - 2f, 2f, bar.height + 4f), EditorGUIUtility.isProSkin ? Color.white : Color.black);
            GUI.Label(new Rect(bar.xMax - topWidth - 4f, ty, topWidth + 4f, 12f), topText, TopTickStyle);
            if (swatches == null) return;
            var row = new RowCutter(new Rect(bar.xMax + 10f, bar.center.y - 7f, slot - 10f, 14f), 10f);
            foreach (var (colour, text) in swatches) Swatch(ref row, colour, text, null);
        }

        // ── The steps ──

        /// <summary>Distance's step on show: Matching when the chosen step did not run for any mesh shown.</summary>
        int ShownStep()
        {
            bool[] ran = StepsRun();
            return _viewStep > 0 && _viewStep < ran.Length && ran[_viewStep] ? _viewStep : StepMatching;
        }

        /// <summary>Per Step item: whether it ran for any mesh of the generation (Matching: whether there is one).</summary>
        bool[] StepsRun()
        {
            var ran = new bool[ViewStepItems.Length];
            ran[StepMatching] = true;
            foreach (ViewMesh m in _viewMeshes)
            {
                WeightStepRecord steps = m.Gen?.Steps;
                if (steps == null) continue;
                for (int i = 1; i < ran.Length; i++) if (steps.Change((WeightStep)(i - 1)) != null) ran[i] = true;
            }
            return ran;
        }

        string _stepTopKey;
        float _stepTopKept;

        /// <summary>The scale's top for a step: the most it moved any vertex of a mesh shown, at least 0.05 (kept until the colours change).</summary>
        float StepTop(WeightStep step)
        {
            string key = _viewColoursKey + "|" + step;
            if (_stepTopKey == key) return _stepTopKept;
            _stepTopKey = key;
            return _stepTopKept = StepTopNow(step);
        }

        float StepTopNow(WeightStep step)
        {
            float most = 0f;
            foreach (ViewMesh m in _viewMeshes)
            {
                float[] c = m.Gen?.Steps?.Change(step);
                if (c == null || m.Hidden) continue;
                bool[] kept = m.Gen.KeptVertices;
                for (int i = 0; i < c.Length; i++)
                    if ((kept == null || i >= kept.Length || !kept[i]) && c[i] > most) most = c[i];
            }
            return Mathf.Max(0.05f, Mathf.Ceil(most * 20f) / 20f);
        }

        enum Match { None, Anchor, AnchorDistance, Visibility, NormalCheck, TearCheck, NoAnchor, KeptMask, KeptUnmatched, KeptLock, Count }

        /// <summary>
        /// Why a vertex (of the mesh, not welded) has the weights it has, from the solver's own record (<see cref="MatchReason"/>;
        /// 2.1.0, eighteenth round), and its distance to the source mesh.
        /// </summary>
        static Match MatchOf(ViewMesh m, int i, out float distance)
        {
            distance = -1f;
            WeightTransferTargetResult g = m.Gen;
            if (g == null) return Match.None;
            VisualizationData d = g.Measures;
            if (d?.SurfaceDistances != null && i < d.SurfaceDistances.Length) distance = d.SurfaceDistances[i];
            if (g.KeptVertices != null && i < g.KeptVertices.Length && g.KeptVertices[i])
            {
                float[] mask = g.Steps?.Mask;
                if (mask != null && i < mask.Length && mask[i] <= 0f) return Match.KeptMask;
                // Unmatched bones ▸ Keep vertices they hold over 99 % keeps the Lock's bones too: name the Lock (a review).
                return g.LockedVertices != null && i < g.LockedVertices.Length && g.LockedVertices[i] ? Match.KeptLock : Match.KeptUnmatched;
            }
            // All its weight on bones Matching ▸ Lock keeps (2.1.0): its weights are the outfit's own.
            if (g.LockedVertices != null && i < g.LockedVertices.Length && g.LockedVertices[i]) return Match.KeptLock;
            if (d == null) return Match.None;
            if (d.MatchReasons != null && i < d.MatchReasons.Length)
                switch ((MatchReason)d.MatchReasons[i])
                {
                    case MatchReason.Anchor: return Match.Anchor;
                    case MatchReason.AnchorDistance: return Match.AnchorDistance;
                    case MatchReason.VisibilityFiltering: return Match.Visibility;
                    case MatchReason.Mask: return Match.KeptMask;
                    case MatchReason.NormalCheck: return Match.NormalCheck;
                    case MatchReason.TearCheck: return Match.TearCheck;
                    case MatchReason.NoAnchorOnPart: return Match.NoAnchor;
                }
            if (d.ForceAnchored != null && i < d.ForceAnchored.Length && d.ForceAnchored[i]) return Match.NoAnchor;
            if (d.Occluded != null && i < d.Occluded.Length && d.Occluded[i] != 0) return Match.Visibility;
            if (d.Lambdas != null && i < d.Lambdas.Length) return d.Lambdas[i] > 0.5f ? Match.Anchor : Match.AnchorDistance;
            // Point Cloud Heat keeps no anchors: every vertex counts as one, at its distance.
            return Match.Anchor;
        }

        static string ReasonName(Match reason) => reason switch
        {
            Match.Anchor => "Copied",   // 2.1.0: one word with Advanced Shape Transfer's key (the view is Copied or filled in)
            Match.AnchorDistance => "Anchor distance",
            Match.Visibility => "Occlusion check",
            Match.NormalCheck => "Normal check",
            Match.TearCheck => "Tear check",
            Match.NoAnchor => "Part with no anchor",
            Match.KeptMask => "Mask",
            Match.KeptUnmatched => "Unmatched bones",
            Match.KeptLock => "Lock",
            _ => "",
        };

        static string ReasonTip(Match reason) => reason switch
        {
            Match.Anchor => "Within the anchor distance and past every check: it copies the source's weights at its closest point.",
            Match.AnchorDistance => "Farther from the source mesh than its anchor distance: filled in from the anchors round it.",
            Match.Visibility => "Occlusion check: its closest source point is behind other parts of the source mesh: filled in.",
            Match.NormalCheck => "Matching ▸ Surface Projection ▸ Normal check: its surface and the source's face more than the Max angle apart: filled in.",
            Match.TearCheck => "Matching ▸ Surface Projection ▸ Tear check: its closest points spread far apart from its neighbors': filled in.",
            Match.NoAnchor => "A loose part with no anchor at all: its weights come from the nearest anchors of every target mesh.",
            Match.KeptMask => "Kept as it was: the Mask leaves it out.",
            Match.KeptUnmatched => "Kept as it was: all its weight is on Unmatched bones (bones the source does not have), which keep their weights.",
            Match.KeptLock => "Kept as it was: all its weight is on bones Matching ▸ Lock keeps.",
            _ => "",
        };

        static Color32 ReasonColour(Match reason) => reason switch
        {
            Match.Anchor => AnchorColour,
            Match.AnchorDistance => TooFarColour,
            Match.Visibility => VisibilityColour,
            Match.NormalCheck => NormalCheckColour,
            Match.TearCheck => TearCheckColour,
            Match.NoAnchor => NoAnchorColour,
            Match.KeptMask => KeptColour,
            Match.KeptUnmatched => KeptUnmatchedColour,
            Match.KeptLock => KeptLockColour,
            _ => PreviewPalette.ClothingGrey,
        };

        string _reasonsKey;
        int[] _reasons;

        /// <summary>How many vertices of the meshes shown have each reason (kept until the colours change).</summary>
        int[] CountReasons()
        {
            if (_reasons != null && _reasonsKey == _viewColoursKey) return _reasons;
            _reasonsKey = _viewColoursKey;
            var counts = _reasons = new int[(int)Match.Count];
            foreach (ViewMesh m in _viewMeshes) if (!m.Hidden) CountReasons(m, counts);
            return counts;
        }

        static void CountReasons(ViewMesh m, int[] counts)
        {
            if (m.Gen?.Measures == null) return;
            int n = m.Gen.Measures.VertexCount > 0 ? m.Gen.Measures.VertexCount : m.StartWeights?.Length ?? 0;
            for (int i = 0; i < n; i++) counts[(int)MatchOf(m, i, out _)]++;
        }

        // ── The bones ──

        /// <summary>
        /// The bones with weight on a target mesh shown, in the source armature's order (each bone, then its children); in
        /// <paramref name="own"/> the clothing's own bones the source has not; in <paramref name="sourceOnly"/> the bones with
        /// weight on the source only (◀ ▶ skip them: every mesh's row would say "no weight on it").
        /// </summary>
        List<string> WeightedBones(out List<string> own) => WeightedBones(out own, out _);

        string _weightedKey;
        (List<string> List, List<string> Own, List<string> SourceOnly) _weightedKept;

        /// <summary>Kept until the meshes shown, their weights or the generation change (2.1.0, twentieth round: [ and ] read every vertex's weights).</summary>
        List<string> WeightedBones(out List<string> own, out List<string> sourceOnly)
        {
            var key = new System.Text.StringBuilder().Append(_viewGen?.At.Ticks).Append('|').Append(_viewShowing).Append('|')
                .Append(_viewBody?.Renderer?.GetInstanceID()).Append(':').Append(_viewBody?.Mesh != null ? _viewBody.Mesh.GetInstanceID() : 0);
            foreach (ViewMesh m in _viewMeshes)
                key.Append('|').Append(m.Renderer.GetInstanceID()).Append(':').Append(m.Start != null ? m.Start.GetInstanceID() : 0)
                    .Append(m.Hidden ? 'h' : 's').Append(m.Gen != null ? 'g' : '-');
            if (_weightedKey != key.ToString() || _weightedKept.List == null)
            {
                _weightedKey = key.ToString();
                List<string> list = WeightedBonesNow(out List<string> o, out List<string> s);
                _weightedKept = (list, o, s);
            }
            own = new List<string>(_weightedKept.Own);
            sourceOnly = new List<string>(_weightedKept.SourceOnly);
            return new List<string>(_weightedKept.List);
        }

        List<string> WeightedBonesNow(out List<string> own, out List<string> sourceOnly)
        {
            own = new List<string>();
            sourceOnly = new List<string>();
            var list = new List<string>();
            if (_viewBody == null) return list;
            var weighted = new HashSet<string>();
            foreach (ViewMesh m in _viewMeshes)
            {
                BoneWeight[] ws = m.Hidden ? null : m.ShownWeights(_viewShowing);
                if (ws != null) foreach (BoneWeight w in ws) AddWeighted(weighted, w, m.BoneNames);
            }
            var onSource = new HashSet<string>();
            foreach (BoneWeight w in _viewBody.Weights) AddWeighted(onSource, w, _viewBody.BoneNames);
            // The source's bones, parents before children, siblings in the armature's order.
            Transform[] bones = _viewBody.Renderer != null ? _viewBody.Renderer.bones ?? System.Array.Empty<Transform>() : System.Array.Empty<Transform>();
            var set = new HashSet<Transform>();
            foreach (Transform b in bones) if (b != null) set.Add(b);
            var listed = new HashSet<string>();
            void Walk(Transform t)
            {
                if (set.Contains(t) && weighted.Contains(t.name) && listed.Add(t.name)) list.Add(t.name);
                for (int c = 0; c < t.childCount; c++) Walk(t.GetChild(c));
            }
            foreach (Transform b in bones)
                if (b != null && (b.parent == null || !set.Contains(b.parent)) && !listed.Contains(b.name))
                {
                    // A root of the source's bones: walk from it (its descendants that are bones follow it).
                    bool under = false;
                    for (Transform p = b.parent; p != null; p = p.parent) if (set.Contains(p)) under = true;
                    if (!under) Walk(b);
                }
            foreach (string n in _viewBody.BoneNames) if (n != null && weighted.Contains(n) && listed.Add(n)) list.Add(n);
            foreach (string n in weighted) if (!listed.Contains(n)) own.Add(n);
            own.Sort(System.StringComparer.OrdinalIgnoreCase);
            foreach (string n in _viewBody.BoneNames) if (n != null && onSource.Contains(n) && !weighted.Contains(n) && !sourceOnly.Contains(n)) sourceOnly.Add(n);
            return list;
        }

        /// <summary>The bone before or after the one on show (◀ ▶, [ ]), round the list.</summary>
        void StepBone(int by)
        {
            List<string> bones = WeightedBones(out List<string> own);
            bones.AddRange(own);
            if (bones.Count == 0) return;
            int at = bones.IndexOf(_viewBone);
            _viewBone = bones[at < 0 ? 0 : ((at + by) % bones.Count + bones.Count) % bones.Count];
            Repaint();
        }

        /// <summary>Space over the picture plays or pauses the animation (a critic: ▶ was far from the picture being watched).</summary>
        void HandlePlayKey(Rect picture)
        {
            Event e = Event.current;
            if (e.type != EventType.KeyDown || e.keyCode != KeyCode.Space || EditorGUIUtility.editingTextField || !picture.Contains(e.mousePosition)) return;
            TestPose test = ShownTestPose();
            if (test == null || test.Seconds <= 0f) return;
            if (_viewPlaying) StopPlaying();
            else StartPlaying();
            e.Use();
            Repaint();
        }

        void HandleViewerKeys()
        {
            Event e = Event.current;
            if (e.type != EventType.KeyDown || _viewMode != ColWeights || EditorGUIUtility.editingTextField) return;
            if (e.keyCode == KeyCode.LeftBracket) StepBone(-1);
            else if (e.keyCode == KeyCode.RightBracket) StepBone(1);
            else return;
            e.Use();
        }

        static void AddWeighted(HashSet<string> set, BoneWeight w, string[] names)
        {
            void Add(int b, float x)
            {
                if (x > 0.001f && b >= 0 && b < names.Length && names[b] != null) set.Add(names[b]);
            }
            Add(w.boneIndex0, w.weight0);
            Add(w.boneIndex1, w.weight1);
            Add(w.boneIndex2, w.weight2);
            Add(w.boneIndex3, w.weight3);
        }

        /// <summary>The anchor distance of the generation on show (0 when the method has none), and the ramp's top.</summary>
        float AnchorDistance(out float top) => AnchorDistance(out top, out _);

        string _anchorKey;
        (float Anchor, float Top, bool Differ) _anchorKept;

        float AnchorDistance(out float top, out bool differ)
        {
            // Kept until the generation or the meshes shown change (it read every distance of every mesh on each GUI event).
            var key = new System.Text.StringBuilder().Append(_viewGen?.At.Ticks).Append('|');
            foreach (ViewMesh m in _viewMeshes) key.Append(m.Hidden ? '1' : '0').Append(m.Gen != null ? 'g' : '-');
            if (_anchorKey == key.ToString())
            {
                top = _anchorKept.Top;
                differ = _anchorKept.Differ;
                return _anchorKept.Anchor;
            }
            _anchorKey = key.ToString();
            float anchorFound = AnchorDistanceNow(out top, out differ);
            _anchorKept = (anchorFound, top, differ);
            return anchorFound;
        }

        float AnchorDistanceNow(out float top, out bool differ)
        {
            float anchor = 0f, far = 0f, least = float.MaxValue;
            // The meshes shown only: one far-off mesh (a hat with a 40 cm Auto anchor) would push every other's colours to the
            // top; hiding it gives the rest the whole scale.
            foreach (ViewMesh m in _viewMeshes)
            {
                VisualizationData d = m.Gen?.Measures;
                if (d == null || m.Hidden) continue;
                anchor = Mathf.Max(anchor, d.AnchorDistanceThreshold);
                if (d.AnchorDistanceThreshold > 0f) least = Mathf.Min(least, d.AnchorDistanceThreshold);
                if (d.SurfaceDistances != null) foreach (float x in d.SurfaceDistances) if (x > far) far = x;
            }
            top = anchor > 0f ? anchor : far > 0f ? far : 0.01f;
            differ = anchor > 0f && least < anchor * 0.999f;
            return anchor;
        }

        static string FormatLength(float metres) =>
            metres >= 0.01f ? $"{metres * 100f:0.#} cm" : metres >= 0.001f ? $"{metres * 1000f:0.#} mm" : $"{metres * 1000f:0.##} mm";

        // ── The colours ──

        /// <summary>Blender's weight colours: blue 0, cyan 0.25, green 0.5, yellow 0.75, red 1.</summary>
        static Color WeightColourAt(float t)
        {
            t = Mathf.Clamp01(t);
            if (t < 0.25f) return Color.Lerp(new Color(0f, 0f, 1f), new Color(0f, 1f, 1f), t / 0.25f);
            if (t < 0.5f) return Color.Lerp(new Color(0f, 1f, 1f), new Color(0f, 1f, 0f), (t - 0.25f) / 0.25f);
            if (t < 0.75f) return Color.Lerp(new Color(0f, 1f, 0f), new Color(1f, 1f, 0f), (t - 0.5f) / 0.25f);
            return Color.Lerp(new Color(1f, 1f, 0f), new Color(1f, 0f, 0f), (t - 0.75f) / 0.25f);
        }

        static float WeightOf(BoneWeight w, bool[] isBone)
        {
            float s = 0f;
            if (Is(isBone, w.boneIndex0)) s += w.weight0;
            if (Is(isBone, w.boneIndex1)) s += w.weight1;
            if (Is(isBone, w.boneIndex2)) s += w.weight2;
            if (Is(isBone, w.boneIndex3)) s += w.weight3;
            return s;
        }

        static bool Is(bool[] isBone, int b) => b >= 0 && b < isBone.Length && isBone[b];

        static bool[] BonesNamed(string[] names, string name)
        {
            var mask = new bool[names?.Length ?? 0];
            for (int b = 0; b < mask.Length; b++) mask[b] = names[b] != null && names[b] == name;
            return mask;
        }

        /// <summary>How much a vertex's weights changed: half the sum of each bone's difference, 0 to 1.</summary>
        static float ChangeOf(BoneWeight a, BoneWeight b)
        {
            float s = 0f;
            void Add(int bone, float w, BoneWeight other)
            {
                if (w <= 0f) return;
                s += Mathf.Abs(w - Single(other, bone));
            }
            Add(a.boneIndex0, a.weight0, b); Add(a.boneIndex1, a.weight1, b); Add(a.boneIndex2, a.weight2, b); Add(a.boneIndex3, a.weight3, b);
            // The bones only b has.
            void Only(int bone, float w)
            {
                if (w > 0f && Single(a, bone) <= 0f) s += w;
            }
            Only(b.boneIndex0, b.weight0); Only(b.boneIndex1, b.weight1); Only(b.boneIndex2, b.weight2); Only(b.boneIndex3, b.weight3);
            return Mathf.Clamp01(s * 0.5f);
        }

        static float Single(BoneWeight w, int bone) =>
            (w.boneIndex0 == bone ? w.weight0 : 0f) + (w.boneIndex1 == bone ? w.weight1 : 0f)
            + (w.boneIndex2 == bone ? w.weight2 : 0f) + (w.boneIndex3 == bone ? w.weight3 : 0f);

        /// <summary>
        /// The drawn meshes in this view's colours (2.1.0, twentieth round): the colours worked out on every core, then only
        /// the colours given to a drawn copy that fits (and its positions when <paramref name="moved"/>); a copy is built again
        /// only when it is new, has another vertex count, or the wireframe was turned on or off. Hidden meshes wait until they
        /// are shown again (their pose is baked then, and they are coloured with it).
        /// </summary>
        void UpdateViewDisplays(bool moved = true)
        {
            if (_viewBody?.Positions == null) return;
            AnchorDistance(out float top);
            int step = ShownStep();
            WeightStep shownStep = step > 0 ? (WeightStep)(step - 1) : WeightStep.Proximity;
            float stepTop = step > 0 ? StepTop(shownStep) : 1f;
            bool[] bodyBone = BonesNamed(_viewBody.BoneNames, _viewBone);
            ViewBody body = _viewBody;
            bool weights0 = _viewMode == ColWeights;
            // Source Showing Through: the source's vertices that show, in the colour of the mesh that covered them.
            Color32[] bodyShows = _viewMode == ColClipping && _viewShowThrough ? ShowingColours(body.Positions.Length) : null;
            Color32[] bodyColours = WeldedColours(body.Positions.Length,
                w => weights0 ? (Color32)WeightColourAt(WeightOf(body.Weights[body.Weld.WeldedToOriginal[w][0]], bodyBone))
                    : bodyShows != null ? bodyShows[w] : PreviewPalette.BodyGrey,
                ref body.ColoursWelded);
            ShowDisplay(ref body.Display, "Bavi Weight Viewer Body", body.Weld, body.Positions, body.SplitTriangles, bodyColours,
                bodyShows != null ? w => !bodyShows[w].Equals(PreviewPalette.BodyGrey) : (System.Func<int, bool>)null,
                _viewWire ? PreviewMeshes.Edges(body.SplitTriangles, body.Weld) : null, moved, ref body.DrawPositions, ref body.DrawColours, ref body.DrawnWire);
            foreach (ViewMesh m in _viewMeshes)
            {
                Vector3[] shown = m.Weld != null && !m.Hidden ? m.Shown(_viewShowing) : null;
                if (shown == null) continue;
                ViewMesh mesh = m;
                BoneWeight[] weights = m.ShownWeights(_viewShowing);
                bool[] isBone = BonesNamed(m.BoneNames, _viewBone);
                bool[] kept = m.Gen?.KeptVertices;
                float[] stepChange = step > 0 ? m.Gen?.Steps?.Change(shownStep) : null;
                float meshAnchor = m.Gen?.Measures?.AnchorDistanceThreshold ?? 0f;
                Color32 own = PreviewPalette.Mesh(m.Colour);
                System.Func<int, Color32> colour = _viewMode switch
                {
                    ColAnchors => w => ReasonColour(MatchOf(mesh, mesh.Weld.WeldedToOriginal[w][0], out _)),
                    ColDistance => w =>
                    {
                        float[] dist = mesh.Gen?.Measures?.SurfaceDistances;
                        int i = mesh.Weld.WeldedToOriginal[w][0];
                        if (dist == null || i >= dist.Length) return PreviewPalette.ClothingGrey;
                        float d = dist[i];
                        if (meshAnchor > 0f)
                            return d > meshAnchor ? TooFarColour : (Color32)HeatRamp.At(HeatRamp.FirstShade + (1f - HeatRamp.FirstShade) * Mathf.Clamp01(d / meshAnchor));
                        return d <= 0f ? HeatRamp.At(HeatRamp.FirstShade) : (Color32)HeatRamp.Of(d, top, log: true);
                    },
                    ColChange when step > 0 => w =>
                    {
                        int i = mesh.Weld.WeldedToOriginal[w][0];
                        if (kept != null && i < kept.Length && kept[i]) return KeptColour;
                        if (stepChange == null || i >= stepChange.Length || stepChange[i] < 0.005f) return PreviewPalette.ClothingGrey;
                        return HeatRamp.Of(stepChange[i], stepTop, log: false);
                    },
                    ColWeights => w => WeightColourAt(WeightOf(weights[mesh.Weld.WeldedToOriginal[w][0]], isBone)),
                    ColChange => w =>
                    {
                        int i = mesh.Weld.WeldedToOriginal[w][0];
                        if (mesh.GenWeights == null) return PreviewPalette.ClothingGrey;
                        if (kept != null && i < kept.Length && kept[i]) return KeptColour;
                        float c = ChangeOf(mesh.StartWeights[i], mesh.GenWeights[i]);
                        return c < 0.005f ? PreviewPalette.ClothingGrey : (Color32)HeatRamp.Of(c, 1f, log: false);
                    },
                    // Source Showing Through counts the source's vertices: the meshes stay grey.
                    _ when _viewShowThrough => w => PreviewPalette.ClothingGrey,
                    _ => w => ClipColour(mesh, w, own, PreviewPalette.ClothingGrey),
                };
                System.Func<int, bool> marked = _viewMode == ColClipping && !_viewShowThrough ? w => ClipsShown(mesh, w) : (System.Func<int, bool>)null;
                Color32[] byWeld = WeldedColours(shown.Length, colour, ref m.ColoursWelded);
                ShowDisplay(ref m.Display, "Bavi Weight Viewer " + m.Renderer.name, m.Weld, shown, m.SplitTriangles, byWeld, marked,
                    _viewWire ? PreviewMeshes.Edges(m.SplitTriangles, m.Weld) : null, moved, ref m.DrawPositions, ref m.DrawColours, ref m.DrawnWire);
            }
        }

        /// <summary>Source Showing Through: per welded source vertex, the colour of the shown mesh whose count has it, else the source's grey.</summary>
        Color32[] ShowingColours(int count)
        {
            var colours = new Color32[count];
            for (int w = 0; w < count; w++) colours[w] = PreviewPalette.BodyGrey;
            foreach (ViewMesh m in _viewMeshes)
            {
                ClippingResult r = m.Hidden ? null : ShownClipping(m);
                if (r == null || r.Inside.Length != count) continue;
                Color32 own = PreviewPalette.Mesh(m.Colour);
                for (int w = 0; w < count; w++) if (ClipsShown(m, w)) colours[w] = ClipColour(m, w, own, PreviewPalette.BodyGrey);
            }
            return colours;
        }

        /// <summary>The share of directions a source vertex is seen from before and now, and the mesh that covered it (Source Showing Through), or false.</summary>
        bool SeenAt(int w, out float before, out float now, out ViewMesh cover)
        {
            before = now = 0f;
            cover = null;
            ShowThroughResult see = _viewShowing == 0 && _seeGen != null ? _seeGen : _seeStart;
            if (see?.SeenNow == null || _seeMeshes == null || w < 0 || w >= see.Cover.Length) return false;
            before = see.SeenBefore[w];
            now = see.SeenNow[w];
            int k = see.Cover[w];
            cover = k >= 0 && k < _seeMeshes.Count ? _seeMeshes[k] : null;
            return true;
        }

        /// <summary>One colour per welded vertex, into <paramref name="buffer"/> (kept by the caller), on every core for a large mesh. The colour functions only read.</summary>
        static Color32[] WeldedColours(int count, System.Func<int, Color32> colour, ref Color32[] buffer)
        {
            if (buffer == null || buffer.Length != count) buffer = new Color32[count];
            Color32[] into = buffer;
            const int Block = 4096;
            if (count <= Block) for (int w = 0; w < count; w++) into[w] = colour(w);
            else System.Threading.Tasks.Parallel.For(0, (count + Block - 1) / Block, b =>
            {
                int to = Mathf.Min(count, (b + 1) * Block);
                for (int w = b * Block; w < to; w++) into[w] = colour(w);
            });
            return into;
        }

        /// <summary>A drawn copy in new colours: coloured again (and moved) when it fits, else built again.</summary>
        static void ShowDisplay(ref Mesh display, string name, WeldMap weld, Vector3[] welded, int[] splitTriangles, Color32[] byWeld,
            System.Func<int, bool> marked, int[] lines, bool moved, ref Vector3[] drawPositions, ref Color32[] drawColours, ref bool drawnWire)
        {
            bool wire = lines != null;
            if (display != null && drawnWire == wire && display.vertexCount == weld.OriginalToWelded.Length)
            {
                if (moved) PreviewMeshes.Move(display, weld, welded, lines, ref drawPositions);
                if (PreviewMeshes.Recolour(display, weld, splitTriangles, byWeld, marked, ref drawColours)) return;
            }
            display = PreviewMeshes.Display(display, name, weld, welded, splitTriangles, byWeld, marked, lines);
            drawnWire = wire;
        }

        /// <summary>The drawn meshes moved to this frame's positions, colours and triangles kept (see SyncViewer).</summary>
        void MoveViewDisplays()
        {
            if (_viewBody?.Positions == null) return;
            if (_viewBody.Display == null) { UpdateViewDisplays(); return; }
            foreach (ViewMesh m in _viewMeshes)
                if (!m.Hidden && m.Weld != null && m.Display == null) { UpdateViewDisplays(); return; }
            PreviewMeshes.Move(_viewBody.Display, _viewBody.Weld, _viewBody.Positions,
                _viewWire ? PreviewMeshes.Edges(_viewBody.SplitTriangles, _viewBody.Weld) : null, ref _viewBody.DrawPositions);
            foreach (ViewMesh m in _viewMeshes)
            {
                if (m.Hidden || m.Weld == null) continue;
                PreviewMeshes.Move(m.Display, m.Weld, m.Shown(_viewShowing), _viewWire ? PreviewMeshes.Edges(m.SplitTriangles, m.Weld) : null, ref m.DrawPositions);
            }
        }

        void RenderViewer(PreviewRenderUtility view)
        {
            if (_viewSolid == null)
            {
                _viewSolid = PreviewMaterials.Solid();
                _viewSeeThrough = PreviewMaterials.SeeThrough(0.28f);
                _viewBehind = PreviewMaterials.Behind(0.4f);
                _viewWireMaterial = PreviewMaterials.Wire(new Color(0.08f, 0.08f, 0.08f, 0.22f));
            }
            Matrix4x4 model = Matrix4x4.identity;
            foreach (ViewMesh m in _viewMeshes)
            {
                if (m.Hidden || m.Display == null) continue;
                view.DrawMesh(m.Display, model, _viewSolid, 0);
                // Through the meshes in front of it only on request (the owner: "by default it shouldn't").
                if (_viewMode == ColClipping && _viewClipThrough && m.Display.subMeshCount > 1 && m.Display.GetIndexCount(1) > 0) view.DrawMesh(m.Display, model, _viewBehind, 1);
                if (_viewWire && m.Display.subMeshCount > 2) view.DrawMesh(m.Display, model, _viewWireMaterial, 2);
            }
            Mesh body = _viewBody?.Display;
            int look = Mathf.Clamp(_viewSource, 0, 2);
            if (body != null && look != SourceHidden) view.DrawMesh(body, model, look == SourceSolid ? _viewSolid : _viewSeeThrough, 0);
            // Source Showing Through marks the source: its marked triangles stay solid while it is See-through or Hidden.
            if (body != null && look != SourceSolid && _viewMode == ColClipping && _viewShowThrough && body.subMeshCount > 1 && body.GetIndexCount(1) > 0)
                view.DrawMesh(body, model, _viewSolid, 1);
            // ⋮ Clipping Through Meshes with the default count: the marked skin drawn faintly through whatever is in front of it.
            if (body != null && _viewMode == ColClipping && _viewShowThrough && _viewClipThrough && body.subMeshCount > 1 && body.GetIndexCount(1) > 0)
                view.DrawMesh(body, model, _viewBehind, 1);
            if (_viewWire && body != null && look == SourceSolid && body.subMeshCount > 2) view.DrawMesh(body, model, _viewWireMaterial, 2);
        }

        // ── Framing ──

        // A finger test was just picked: the next frame is on a hand (a review: the whole avatar left a finger 4 px wide).
        bool _frameHand;

        void FrameViewer()
        {
            if (_pane == null || _viewBody?.Positions == null) return;
            TestPose shownTest = ShownTestPose();
            if (_frameHand)
            {
                _frameHand = false;
                if (TestPoses.MovesHands(shownTest)
                    && TestPoses.TryHandBox(_viewSkeleton, shownTest.Name == TestPoses.HandsName, out Bounds hand))
                {
                    // Fingers spread moves the fingers in the palm's plane: seen from above (F frames the whole avatar again).
                    if (TestPoses.IsSpread(shownTest)) _pane.Pitch = 70f;
                    _pane.Frame(hand, 0.8f);
                    return;
                }
            }
            var box = new Bounds(_viewBody.Positions.Length > 0 ? _viewBody.Positions[0] : Vector3.zero, Vector3.zero);
            foreach (Vector3 p in _viewBody.Positions) box.Encapsulate(p);
            // The meshes on show too (a critic: a hat above the head was cut off in a test pose).
            foreach (ViewMesh m in _viewMeshes)
            {
                Vector3[] shown = m.Hidden || m.Weld == null ? null : m.Shown(_viewShowing);
                if (shown != null) foreach (Vector3 p in shown) box.Encapsulate(p);
            }
            // With an animation, room for its moves past the pose it was framed on (the extreme loop lifts the arms over the head).
            _pane.Frame(box, shownTest != null ? 0.8f : 0.88f);
        }

        void FrameMesh(ViewMesh m)
        {
            Vector3[] shown = m.Shown(_viewShowing);
            if (_pane == null || shown == null || shown.Length == 0) return;
            var box = new Bounds(shown[0], Vector3.zero);
            foreach (Vector3 p in shown) box.Encapsulate(p);
            _pane.Focus(box.center, Mathf.Max(box.extents.magnitude * 1.05f, 0.02f));
        }

        /// <summary>Frames a mesh's next clipping area on show, deepest first (the areas the colours count).</summary>
        void NextAreaOf(ViewMesh m, bool describe = true)
        {
            ClippingResult r = ShownClipping(m);
            if (r == null || _pane == null) return;
            // Every area on show, the new ones first (with Generated: clipping the current weights do not have), each group largest first.
            var areas = new List<ClippingResult.Area>();
            var older = new List<ClippingResult.Area>();
            foreach (ClippingResult.Area a in r.Areas)
            {
                bool shown = false, isNew = false;
                foreach (int v in a.Vertices)
                {
                    if (!ClipsShown(m, v)) continue;
                    shown = true;
                    if (ClipIsNew(m, v)) { isNew = true; break; }
                }
                if (shown) (isNew ? areas : older).Add(a);
            }
            areas.AddRange(older);
            if (areas.Count == 0) return;
            ClippingResult.Area area = areas[m.NextArea % areas.Count];
            m.NextArea = (m.NextArea + 1) % areas.Count;
            // Room around it (an area is often a few millimetres: framed tight, the camera ended up inside the body), and at least
            // a chest's width, so the picture says where on the body it is (2.1.0, twenty-second round, a critic: 0.08 filled the
            // picture with one grey surface).
            _pane.Focus(area.Centre, Mathf.Max(area.Radius * 3f, 0.15f));
            _focusMesh = m;
            _focusBody = _viewShowThrough;
            _focusArea = area;
            _focusAt = EditorApplication.timeSinceStartup;
            if (describe)
            {
                _loopText = _viewShowThrough
                    ? $"{m.Renderer.name}: area {areas.IndexOf(area) + 1} of {areas.Count} where the source shows, seen from up to {area.Depth * 100f:0}% more directions"
                    : $"{m.Renderer.name}: area {areas.IndexOf(area) + 1} of {areas.Count}, {FormatLength(area.Depth)} deep";
                _loopMove = null;
                _loopStats = null;
                _loopWarn = false;
            }
        }

        // ── The clipping areas over the picture (Advanced Shape Transfer's markers, 2.0.108) ──

        const int MostDots = 12;
        const float DotBelowPixels = 10f;
        const double FocusSeconds = 2.0;
        ViewMesh _focusMesh;
        ClippingResult.Area _focusArea;
        bool _focusBody;   // the area is on the source (Source Showing Through)
        double _focusAt = -100.0;

        /// <summary>
        /// In Clipping: a dot in its mesh's colour on each counted area too small on screen to see by its colour (the first
        /// few of each mesh), and a thin outline round the area Next Area or a Check framed, fading after a moment.
        /// </summary>
        void DrawClipMarkers(Rect picture)
        {
            if (_viewMode != ColClipping || Event.current.type != EventType.Repaint) return;
            GUI.BeginClip(picture);
            bool drawDots = _viewClipThrough;   // a dot is drawn over whatever is in front of it (a critic): only when asked for
            var local = new Rect(0f, 0f, picture.width, picture.height);
            foreach (ViewMesh m in _viewMeshes)
            {
                ClippingResult r = m.Hidden ? null : ShownClipping(m);
                if (r == null) continue;
                Color colour = PreviewPalette.Mesh(m.Colour);
                Vector3[] drawn = m.Shown(_viewShowing);
                // Up to MostDots dots a mesh, on the largest areas too small to see (2026-11-18: the cap counted the areas large
                // enough to see too, so the GPU count's many areas left no dot for the small ones).
                int dots = 0;
                foreach (ClippingResult.Area area in r.Areas)
                {
                    if (!drawDots || dots >= MostDots) break;
                    bool counted = false;
                    foreach (int v in area.Vertices) if (ClipsShown(m, v)) { counted = true; break; }
                    if (!counted) continue;
                    // Placed on the mesh as drawn now, not where the area was when it was measured (while playing, the moment
                    // checked nearest; 2026-11-18, the owner: the dots stayed at "specific separate points").
                    Vector3 centre = area.Centre;
                    float radius = area.Radius;
                    if (drawn != null) AreaOn(area, drawn, ref centre, ref radius);
                    if (!_pane.WorldToGui(local, centre, out Vector2 at, out float perMetre) || radius * perMetre >= DotBelowPixels) continue;
                    if (!local.Contains(at)) continue;
                    dots++;
                    GUI.DrawTexture(new Rect(at.x - 5f, at.y - 5f, 10f, 10f), Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f,
                        new Color(0.05f, 0.05f, 0.05f, 0.9f), 0f, 5f);
                    GUI.DrawTexture(new Rect(at.x - 4f, at.y - 4f, 8f, 8f), Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, colour, 0f, 4f);
                }
            }
            DrawFocusOutline(local);
            GUI.EndClip();
        }

        /// <summary>An area's centre and radius at <paramref name="positions"/> (welded): unchanged when one of its vertices is not there.</summary>
        static void AreaOn(ClippingResult.Area area, Vector3[] positions, ref Vector3 centre, ref float radius)
        {
            if (area.Vertices == null || area.Vertices.Length == 0) return;
            Vector3 sum = Vector3.zero;
            foreach (int v in area.Vertices)
            {
                if (v < 0 || v >= positions.Length) return;
                sum += positions[v];
            }
            Vector3 c = sum / area.Vertices.Length;
            float r = 0f;
            foreach (int v in area.Vertices) r = Mathf.Max(r, (positions[v] - c).sqrMagnitude);
            centre = c;
            radius = Mathf.Sqrt(r);
        }

        void DrawFocusOutline(Rect local)
        {
            double age = EditorApplication.timeSinceStartup - _focusAt;
            Vector3[] positions = _focusMesh == null || _focusMesh.Hidden ? null : _focusBody ? _viewBody?.Positions : _focusMesh.Shown(_viewShowing);
            if (positions == null || _focusArea.Vertices == null || age > FocusSeconds) return;
            var points = new List<Vector2>();
            foreach (int v in _focusArea.Vertices)
                if (v < positions.Length && _pane.WorldToGui(local, positions[v], out Vector2 at, out _)) points.Add(at);
            List<Vector2> hull = PreviewPane.Hull(points);
            if (hull.Count < 2) return;
            Vector2 centre = Vector2.zero;
            foreach (Vector2 p in hull) centre += p;
            centre /= hull.Count;
            var line = new Vector3[hull.Count + 1];
            for (int i = 0; i <= hull.Count; i++)
            {
                Vector2 p = hull[i % hull.Count];
                Vector2 away = p - centre;
                line[i] = p + (away.sqrMagnitude > 0f ? away.normalized * 4f : Vector2.zero);
            }
            float alpha = age < FocusSeconds * 0.5 ? 1f : (float)(1.0 - (age - FocusSeconds * 0.5) / (FocusSeconds * 0.5));
            Color keep = Handles.color;
            Handles.color = new Color(1f, 1f, 1f, 0.9f * alpha);
            Handles.DrawAAPolyLine(2f, line);
            Handles.color = keep;
            Repaint();   // until it has faded
        }

        // ── The vertex under the mouse, and the one clicked ──

        void ClearHover()
        {
            _hoverMesh = null;
            _hoverBody = false;
            _hoverVertex = -1;
        }

        void ClearPicked()
        {
            _pickedMesh = null;
            _pickedBody = false;
            _pickedVertex = -1;
            _pickedRank = 0;
        }

        Vector2 _clickFrom;
        bool _clickArmed;
        int _clickCount;

        void HandlePictureMouse(Rect picture)
        {
            Event e = Event.current;
            if (e.type == EventType.MouseMove)
            {
                bool hovered = _hoverVertex >= 0;
                if (picture.Contains(e.mousePosition)) Pick(picture, e.mousePosition);
                else if (hovered) ClearHover();
                // Drawn again only while the badge shows or goes (it follows the mouse): every move anywhere in the window
                // repainted all of it (2.1.0, twentieth round).
                if (hovered || _hoverVertex >= 0) Repaint();
            }
            else if (e.type == EventType.MouseDown && e.button == 0 && picture.Contains(e.mousePosition))
            {
                _clickFrom = e.mousePosition;
                _clickArmed = !e.alt;
                _clickCount = e.clickCount;
                if (e.clickCount == 2 && _viewMode != ColWeights)
                {
                    // A double-click: the vertex's strongest bone in Weights.
                    Pick(picture, e.mousePosition);
                    if (_hoverVertex >= 0)
                    {
                        PickVertex(rank: 0);
                        _viewMode = ColWeights;
                        _clickArmed = false;
                        e.Use();
                        Repaint();
                    }
                }
            }
            else if (e.type == EventType.MouseUp && e.button == 0 && _clickArmed)
            {
                _clickArmed = false;
                // A click, not a drag (a drag turns the picture).
                if ((e.mousePosition - _clickFrom).sqrMagnitude > 16f) return;
                Pick(picture, e.mousePosition);
                if (_hoverVertex < 0)
                {
                    ClearPicked();
                    Repaint();
                    return;
                }
                bool same = _hoverMesh == _pickedMesh && _hoverBody == _pickedBody && _hoverVertex == _pickedVertex;
                if (_viewMode == ColWeights)
                    // Again on the same vertex: its next bone; the second click of a double-click is not "again" (a reviewer).
                    PickVertex(same && _clickCount < 2 ? _pickedRank + 1 : same ? _pickedRank : 0);
                else
                {
                    // Elsewhere the vertex is picked (ringed, its bones under the picture); the colours stay.
                    _pickedMesh = _hoverMesh;
                    _pickedBody = _hoverBody;
                    _pickedVertex = _hoverVertex;
                    _pickedRank = 0;
                }
                Repaint();
            }
        }

        /// <summary>The vertex under the mouse becomes the clicked one; its <paramref name="rank"/>-th strongest bone is shown (round its bones).</summary>
        void PickVertex(int rank)
        {
            _pickedMesh = _hoverMesh;
            _pickedBody = _hoverBody;
            _pickedVertex = _hoverVertex;
            List<(string Bone, float Weight)> bones = PickedInfluences();
            if (bones.Count == 0) return;
            _pickedRank = rank % bones.Count;
            _viewBone = bones[_pickedRank].Bone;
        }

        /// <summary>The clicked vertex's bones, strongest first.</summary>
        List<(string Bone, float Weight)> PickedInfluences()
        {
            var list = new List<(string, float)>();
            if (_pickedVertex < 0) return list;
            BoneWeight w;
            string[] names;
            if (_pickedBody)
            {
                if (_viewBody == null || _pickedVertex >= _viewBody.Weld.WeldedCount) return list;
                w = _viewBody.Weights[_viewBody.Weld.WeldedToOriginal[_pickedVertex][0]];
                names = _viewBody.BoneNames;
            }
            else if (_pickedMesh?.Weld != null && _pickedVertex < _pickedMesh.Weld.WeldedCount)
            {
                BoneWeight[] ws = _pickedMesh.ShownWeights(_viewShowing);
                if (ws == null) return list;
                w = ws[_pickedMesh.Weld.WeldedToOriginal[_pickedVertex][0]];
                names = _pickedMesh.BoneNames;
            }
            else return list;
            void Add(int b, float x)
            {
                if (x >= 0.005f && b >= 0 && b < names.Length && names[b] != null) list.Add((names[b], x));
            }
            Add(w.boneIndex0, w.weight0);
            Add(w.boneIndex1, w.weight1);
            Add(w.boneIndex2, w.weight2);
            Add(w.boneIndex3, w.weight3);
            list.Sort((a, b) => b.Item2.CompareTo(a.Item2));
            return list;
        }

        /// <summary>The clicked vertex, ringed in the picture (Weights).</summary>
        void DrawPickedVertex(Rect picture)
        {
            if (_pickedVertex < 0 || Event.current.type != EventType.Repaint) return;
            Vector3[] positions = _pickedBody ? _viewBody?.Positions : _pickedMesh != null && !_pickedMesh.Hidden ? _pickedMesh.Shown(_viewShowing) : null;
            if (positions == null || _pickedVertex >= positions.Length) return;
            if (!_pane.WorldToGui(picture, positions[_pickedVertex], out Vector2 at, out _) || !picture.Contains(at)) return;
            GUI.DrawTexture(new Rect(at.x - 6f, at.y - 6f, 12f, 12f), Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, Color.black, 0f, 6f);
            GUI.DrawTexture(new Rect(at.x - 5f, at.y - 5f, 10f, 10f), Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, Color.white, 0f, 5f);
            GUI.DrawTexture(new Rect(at.x - 3f, at.y - 3f, 6f, 6f), Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, Color.black, 0f, 3f);
        }

        /// <summary>The nearest vertex to the eye within 8 px of the mouse, over the meshes drawn (the source mesh while it is drawn).</summary>
        void Pick(Rect picture, Vector2 mouse)
        {
            ClearHover();
            if (_pane == null || !_pane.LastWorldToClip(out Matrix4x4 clip)) return;
            float best = float.MaxValue;
            // On every core (2.1.0, twentieth round: 12 ms a move on an outfit of 440,000 vertices); the same vertex as before.
            void Try(Vector3[] positions, ViewMesh m, bool body)
            {
                int w = PreviewPane.NearestToEye(clip, picture, mouse, positions, 8f, best, out float depth);
                if (w < 0) return;
                best = depth;
                _hoverMesh = m;
                _hoverBody = body;
                _hoverVertex = w;
            }
            foreach (ViewMesh m in _viewMeshes) if (!m.Hidden && m.Weld != null) Try(m.Shown(_viewShowing), m, false);
            if (_viewSource != SourceHidden) Try(_viewBody.Positions, null, true);
        }

        static string Influences(BoneWeight w, string[] names)
        {
            var parts = new List<string>();
            void Add(int b, float x)
            {
                if (x < 0.005f || b < 0 || b >= names.Length) return;
                parts.Add($"{names[b]} {x:0.00}");
            }
            Add(w.boneIndex0, w.weight0);
            Add(w.boneIndex1, w.weight1);
            Add(w.boneIndex2, w.weight2);
            Add(w.boneIndex3, w.weight3);
            return parts.Count == 0 ? "no weight" : string.Join(", ", parts);
        }

        /// <summary>How a vertex got its weights, in words (Distance ▸ Matching), and what the steps after it did.</summary>
        string MatchingText(ViewMesh m, int i)
        {
            Match match = MatchOf(m, i, out float d);
            float anchor = m.Gen?.Measures?.AnchorDistanceThreshold ?? 0f;
            if (match == Match.None) return "Generate to see how it got its weights";
            string text = ReasonName(match).ToLowerInvariant() + (d >= 0f ? $" · {FormatLength(d)} from the source" : "") + (anchor > 0f ? $" (anchor distance {FormatLength(anchor)})" : "");
            float[] mask = m.Gen?.Steps?.Mask;
            if (mask != null && i < mask.Length && mask[i] > 0f && mask[i] < 0.999f) text += $" · mask {mask[i]:0.00}";
            return text;
        }

        /// <summary>Source Showing Through, for a source vertex in words: how much of the view around it is open now and before, and what covered it.</summary>
        string SeenText(int w)
        {
            if (!SeenAt(w, out float before, out float now, out ViewMesh cover)) return _clipStale ? "checking" : "not checked yet";
            if (cover == null) return "not covered by a mesh";
            if (before >= ShowThroughCheck.MostlyHidden) return $"covered by {cover.Renderer.name}, seen from {before * 100f:0}% of directions already";
            ShowThroughResult see = _viewShowing == 0 && _seeGen != null ? _seeGen : _seeStart;
            bool outFromUnder = now - before >= ShowThroughCheck.ShowsMore && see?.Through != null && w < see.Through.Length && !see.Through[w];
            return $"covered by {cover.Renderer.name} · seen from {now * 100f:0}% of directions (before {before * 100f:0}%)"
                   + (outFromUnder ? " · came out from under it, not through it: not counted" : "");
        }

        string HoverText()
        {
            if (_hoverVertex < 0 || _viewBody == null) return null;
            if (_hoverBody && _hoverVertex >= _viewBody.Weld.WeldedCount) return null;
            if (_hoverBody)
            {
                BoneWeight w = _viewBody.Weights[_viewBody.Weld.WeldedToOriginal[_hoverVertex][0]];
                string lead = _viewMode == ColWeights ? $" · {_viewBone} {WeightOf(w, BonesNamed(_viewBody.BoneNames, _viewBone)):0.00}" : "";
                if (_viewMode == ColClipping && _viewShowThrough) lead = " · " + SeenText(_hoverVertex);
                return $"{_sourceRenderer.name} (source){lead} · {Influences(w, _viewBody.BoneNames)}";
            }
            ViewMesh m = _hoverMesh;
            if (m?.Weld == null || _hoverVertex >= m.Weld.WeldedCount) return null;
            int i = m.Weld.WeldedToOriginal[_hoverVertex][0];
            var text = new System.Text.StringBuilder(m.Renderer.name);
            BoneWeight[] shownWeights = m.ShownWeights(_viewShowing);
            // A critic: the colour's own quantity first.
            ClippingResult clip = ShownClipping(m);
            int step = ShownStep();
            if (_viewMode == ColClipping && _viewShowThrough) { }   // counted on the source: nothing to say per mesh vertex
            else if (_viewMode == ColClipping)
                text.Append(clip == null ? " · not checked yet" : clip.Inside[_hoverVertex]
                    ? $" · {FormatLength(clip.Depth[_hoverVertex])} inside the source" + (ClipIsNew(m, _hoverVertex) ? "" : " (with Current too)")
                    : " · not inside");
            else if (_viewMode == ColWeights && shownWeights != null && i < shownWeights.Length)
                text.Append($" · {_viewBone} {WeightOf(shownWeights[i], BonesNamed(m.BoneNames, _viewBone)):0.00}");
            else if (_viewMode == ColChange && step == 0 && m.GenWeights != null && i < m.GenWeights.Length)
                text.Append($" · changed {ChangeOf(m.StartWeights[i], m.GenWeights[i]):0.00}");
            else if (_viewMode == ColChange && step > 0)
            {
                float[] c = m.Gen?.Steps?.Change((WeightStep)(step - 1));
                text.Append(c == null || i >= c.Length ? $" · {StepSettingNames[step]}: off"
                    : c[i] < 0.005f ? $" · {StepSettingNames[step]}: unchanged" : $" · {StepSettingNames[step]}: changed {c[i]:0.00}");
            }
            if (_viewMode == ColAnchors) text.Append(" · ").Append(MatchingText(m, i));
            else
            {
                float[] distance = m.Gen?.Measures?.SurfaceDistances;
                if (distance != null && i < distance.Length) text.Append(" · ").Append(FormatLength(distance[i])).Append(" from the source");
            }
            if (shownWeights != null && i < shownWeights.Length) text.Append(" · ").Append(Influences(shownWeights[i], m.BoneNames));
            if (m.ShowsGen(_viewShowing))
            {
                if (_viewMode != ColAnchors && m.Gen.KeptVertices != null && i < m.Gen.KeptVertices.Length && m.Gen.KeptVertices[i]) text.Append(" · kept");
                else if (_viewMode == ColChange) text.Append(" · was ").Append(Influences(m.StartWeights[i], m.BoneNames));
            }
            return text.ToString();
        }

        // ── The badge by the mouse ──

        bool _hoverForCapture;

        /// <summary>For the capture harness only: the badge as if the mouse were on vertex <paramref name="vertex"/> of the <paramref name="mesh"/>-th mesh.</summary>
        internal void HoverForCapture(int mesh, int vertex)
        {
            if (mesh < 0 || mesh >= _viewMeshes.Count) return;
            _hoverMesh = _viewMeshes[mesh];
            _hoverBody = false;
            _hoverVertex = vertex;
            _hoverForCapture = true;
            Repaint();
        }

        static GUIStyle _badge, _badgeWord;
        static GUIStyle BadgeStyle => _badge ??= new GUIStyle(EditorStyles.boldLabel)
        {
            fontSize = 13, alignment = TextAnchor.MiddleLeft, normal = { textColor = Color.white }, clipping = TextClipping.Overflow,
        };
        static GUIStyle BadgeWordStyle => _badgeWord ??= new GUIStyle(EditorStyles.miniLabel)
        {
            alignment = TextAnchor.MiddleLeft, normal = { textColor = new Color(1f, 1f, 1f, 0.7f) }, clipping = TextClipping.Overflow,
        };

        /// <summary>
        /// What the colour under the mouse says, as one number and at most one word: Distance ▸ Matching "5.6 mm" with how it
        /// was matched; a step "0.08 moved"; Clipping "2.1 mm inside"; Weights the bone's weight; Change "0.12". Null over
        /// nothing, or where the view has no number (the source outside Weights).
        /// </summary>
        bool HoverBadge(out string number, out string word, out Color chip)
        {
            number = word = null;
            chip = Color.clear;
            if (_hoverVertex < 0 || _viewBody == null) return false;
            if (_hoverBody)
            {
                if (_viewMode == ColClipping && _viewShowThrough)
                {
                    if (!SeenAt(_hoverVertex, out float before, out float now, out ViewMesh cover) || cover == null) return false;
                    bool counted = !cover.Hidden && ClipsShown(cover, _hoverVertex);
                    number = $"{now * 100f:0}%";
                    word = $"seen, before {before * 100f:0}%";
                    chip = counted ? (Color)PreviewPalette.Mesh(cover.Colour) : (Color)PreviewPalette.BodyGrey;
                    return true;
                }
                if (_viewMode != ColWeights || _hoverVertex >= _viewBody.Weld.WeldedCount) return false;
                float x = WeightOf(_viewBody.Weights[_viewBody.Weld.WeldedToOriginal[_hoverVertex][0]], BonesNamed(_viewBody.BoneNames, _viewBone));
                number = x.ToString("0.00");
                word = "source";
                chip = WeightColourAt(x);
                return true;
            }
            ViewMesh m = _hoverMesh;
            if (m?.Weld == null || _hoverVertex >= m.Weld.WeldedCount) return false;
            int i = m.Weld.WeldedToOriginal[_hoverVertex][0];
            switch (_viewMode)
            {
                case ColChange when ShownStep() > 0:
                {
                    float[] c = m.Gen?.Steps?.Change((WeightStep)(ShownStep() - 1));
                    if (c == null || i >= c.Length) return false;
                    if (m.Gen.KeptVertices != null && i < m.Gen.KeptVertices.Length && m.Gen.KeptVertices[i]) { number = "kept"; chip = KeptColour; return true; }
                    if (c[i] < 0.005f) { number = "unchanged"; chip = PreviewPalette.ClothingGrey; return true; }
                    number = c[i].ToString("0.00");
                    word = "changed";
                    chip = HeatRamp.Of(c[i], StepTop((WeightStep)(ShownStep() - 1)), log: false);
                    return true;
                }
                case ColAnchors:
                {
                    // The number is the distance the anchor distance tested; the word the setting that decided it.
                    Match match = MatchOf(m, i, out float d);
                    if (match == Match.None) return false;
                    number = d >= 0f ? FormatLength(d) : "—";
                    word = match == Match.KeptMask ? "kept: Mask" : match == Match.KeptUnmatched ? "kept: Unmatched bones" : match == Match.KeptLock ? "kept: Lock" : ReasonName(match);
                    chip = ReasonColour(match);
                    return true;
                }
                case ColDistance:
                {
                    float[] dist = m.Gen?.Measures?.SurfaceDistances;
                    if (dist == null || i >= dist.Length) return false;
                    float d = dist[i];
                    float anchor = m.Gen.Measures.AnchorDistanceThreshold;
                    number = FormatLength(d);
                    word = anchor <= 0f ? null : d > anchor ? "past Anchor distance " + FormatLength(anchor) : "Anchor distance " + FormatLength(anchor);
                    chip = anchor > 0f && d > anchor ? (Color)TooFarColour
                        : anchor > 0f ? HeatRamp.At(HeatRamp.FirstShade + (1f - HeatRamp.FirstShade) * Mathf.Clamp01(d / anchor)) : HeatRamp.At(0.6f);
                    return true;
                }
                case ColClipping:
                {
                    ClippingResult clip = ShownClipping(m);
                    if (_viewShowThrough || clip == null || _hoverVertex >= clip.Inside.Length) return false;
                    if (!clip.Inside[_hoverVertex])
                    {
                        // Inside the source, but left out by a filter of the strip's ⋮ (2026-11-18): say which.
                        byte why = clip.LeftOutOf(_hoverVertex);
                        number = why == ClippingResult.LeftOutNone ? "no clipping" : "not counted";
                        word = why == ClippingResult.LeftOutStill ? "as in the matching pose" : why == ClippingResult.LeftOutFront ? "through a front face"
                            : why == ClippingResult.LeftOutHidden ? "cannot be seen" : null;
                        chip = PreviewPalette.ClothingGrey;
                        return true;
                    }
                    number = FormatLength(clip.Depth[_hoverVertex]);
                    word = ClipIsNew(m, _hoverVertex) ? "inside" : "inside, with Current too";
                    chip = PreviewPalette.Mesh(m.Colour);
                    return true;
                }
                case ColWeights:
                {
                    BoneWeight[] ws = m.ShownWeights(_viewShowing);
                    if (ws == null || i >= ws.Length) return false;
                    float x = WeightOf(ws[i], BonesNamed(m.BoneNames, _viewBone));
                    number = x.ToString("0.00");
                    chip = WeightColourAt(x);
                    return true;
                }
                default:
                {
                    if (m.GenWeights == null || i >= m.GenWeights.Length || i >= m.StartWeights.Length) return false;
                    if (m.Gen.KeptVertices != null && i < m.Gen.KeptVertices.Length && m.Gen.KeptVertices[i]) { number = "kept"; chip = KeptColour; return true; }
                    float changed = ChangeOf(m.StartWeights[i], m.GenWeights[i]);
                    if (changed < 0.005f) { number = "unchanged"; chip = PreviewPalette.ClothingGrey; return true; }
                    number = changed.ToString("0.00");
                    word = "changed";
                    chip = HeatRamp.Of(changed, 1f, log: false);
                    return true;
                }
            }
        }

        /// <summary>The widest number and word the badge can show in the view on show, so its size does not change.</summary>
        string BadgeWidest(out string word)
        {
            switch (_viewMode)
            {
                case ColAnchors: word = "kept: Unmatched bones"; return "00.0 mm";
                case ColDistance: word = "past Anchor distance 00.0 cm"; return "00.0 mm";
                case ColClipping: word = "inside, with Current too"; return "no clipping";
                case ColWeights: word = "source"; return "0.00";
                default: word = "changed"; return "unchanged";
            }
        }

        /// <summary>The badge: down and right of the mouse (flipped at the picture's edges), its size the same whatever it says.</summary>
        void DrawHoverBadge(Rect picture)
        {
            Event e = Event.current;
            if (e.type != EventType.Repaint) return;
            Vector2 mouse = e.mousePosition;
            if (_hoverForCapture && _hoverVertex >= 0)
            {
                // The capture harness has no mouse: the badge is put by the vertex it chose (HoverForCapture).
                Vector3[] at = _hoverBody ? _viewBody?.Positions : _hoverMesh?.Shown(_viewShowing);
                if (at == null || _hoverVertex >= at.Length || !_pane.WorldToGui(picture, at[_hoverVertex], out mouse, out _)) return;
            }
            else if (!picture.Contains(mouse) || GUIUtility.hotControl != 0) return;
            if (!HoverBadge(out string number, out string word, out Color chip)) return;
            const float h = 24f;
            // One size per view, whatever it says (a critic: its edge jumped with each word).
            float numberWidth = Mathf.Max(BadgeStyle.CalcSize(new GUIContent(BadgeWidest(out string widestWord))).x, BadgeStyle.CalcSize(new GUIContent(number)).x);
            float wordWidth = widestWord == null ? 0f : Mathf.Max(BadgeWordStyle.CalcSize(new GUIContent(widestWord)).x, string.IsNullOrEmpty(word) ? 0f : BadgeWordStyle.CalcSize(new GUIContent(word)).x) + 6f;
            float chipWidth = 14f;
            float w = 10f + chipWidth + numberWidth + wordWidth + 8f;
            var r = new Rect(mouse.x + 16f, mouse.y + 18f, w, h);
            if (r.xMax > picture.xMax - 4f) r.x = mouse.x - 16f - w;
            if (r.yMax > picture.yMax - 4f) r.y = mouse.y - 18f - h;
            // A light ring on the vertex it describes, so the number and the point go together.
            GUI.DrawTexture(new Rect(mouse.x - 5f, mouse.y - 5f, 10f, 10f), Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f,
                new Color(1f, 1f, 1f, 0.85f), 1.5f, 5f);
            GUI.DrawTexture(r, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, new Color(0.06f, 0.06f, 0.06f, 0.95f), 0f, 5f);
            float x = r.x + 8f;
            if (chip.a > 0f) GUI.DrawTexture(new Rect(x, r.center.y - 5f, 10f, 10f), Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, chip, 0f, 2f);
            x += chipWidth;
            GUI.Label(new Rect(x, r.y, numberWidth, h), number, BadgeStyle);
            x += numberWidth + 6f;
            if (wordWidth > 0f) GUI.Label(new Rect(x, r.y + 1f, wordWidth, h), word, BadgeWordStyle);
        }

        // ── Under the picture ──

        // The least plain first, so a narrow line drops the plainest whole phrases from its end (a critic: "click a ve…").
        static readonly string[] FootHintPhrases = { "Click a vertex for its bones", "drag turns", "middle-drag moves", "wheel zooms", "F focuses all" };

        /// <summary>The hint, as many whole phrases as fit <paramref name="width"/>.</summary>
        static string FootHint(float width)
        {
            string text = string.Join(" · ", FootHintPhrases);
            for (int n = FootHintPhrases.Length; n > 1 && BaviGui.Fit(BaviGui.DimMiniStyle, text, 2f) > width; n--)
                text = string.Join(" · ", FootHintPhrases, 0, n - 1);
            return text;
        }

        /// <summary>
        /// The line under the picture, the frame's foot (2.1.0, twenty-second round): at the left the clicked vertex's bones, the
        /// last Check's result, the move of a loop made of moves (Full range of motion, Fingers curl one at a time) at the time shown, or the hint; Next Clipping (in Clipping) and Frame at the right.
        /// </summary>
        Rect DrawPictureFoot(TestPose test)
        {
            Rect r = GUILayoutUtility.GetRect(0f, FootHeight, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(r, BaviGui.CaptionFill);
            var row = new RowCutter(new Rect(r.x + 6f, r.y, r.width - 9f, r.height));
            Rect frame = BaviGui.Middle(row.Right(BaviGui.Fit(EditorStyles.miniButton, ViewFrameContent.text, 14f)), BaviGui.LineHeight);
            if (GUI.Button(frame, BaviGui.Tip(frame, ViewFrameContent), EditorStyles.miniButton)) FrameViewer();
            if (_viewMode == ColClipping)
            {
                Rect next = BaviGui.Middle(row.Right(BaviGui.Fit(EditorStyles.miniButton, ViewNextAreaContent.text, 14f)), BaviGui.LineHeight);
                ViewMesh worst = null;
                foreach (ViewMesh m in ListOrder())
                    if (!m.Hidden && ClipShownCount(m) > 0) { worst = m; break; }
                using (new EditorGUI.DisabledScope(worst == null))
                    if (GUI.Button(next, BaviGui.Tip(next, ViewNextAreaContent), EditorStyles.miniButton) && worst != null) NextAreaOf(worst);
            }
            row.Right(2f);
            // The vertex under the mouse is the badge by the mouse (DrawHoverBadge), not this line.
            if (_pickedVertex >= 0 && DrawPickedBones(row.Rest)) return r;
            bool playingClip = _viewMode == ColClipping && _viewPlaying;
            // A loop made of moves (Full range of motion, Fingers curl one at a time) names the move at the time shown, playing or
            // scrubbed after a Check too (a review: the finger curling was not named after a Check, nor while playing in Clipping).
            string move = TestPoses.MoveAt(test, _viewTime);
            // After a Check, playing shows its clipping at the nearest moment it checked (2026-11-18); else the picture's own check waits.
            string playing = _replayMoment >= 0 ? $"clipping at {_loopTimes[_replayMoment]:0.##} s, the nearest moment checked" : "clipping is checked when the animation stops";
            string text = playingClip ? (move != null ? move + " · " + playing : char.ToUpperInvariant(playing[0]) + playing.Substring(1) + ".")
                : _loopText ?? move ?? FootHint(row.Width);
            string tip = text;
            // The Check's result whole, then the move at the time shown, then what the Check did (its moments and time, after
            // clipping was found), each only when the line has room for it (never cut mid-way); all of it in the tooltip.
            if (!playingClip && _loopText != null)
            {
                string withMove = (move ?? _loopMove) != null ? _loopText + " · " + (move ?? _loopMove) : _loopText;
                string all = _loopStats != null ? withMove + " · " + _loopStats : withMove;
                tip = all;
                if (_loopWarn && _loopStats != null && BaviGui.Fit(BaviGui.DimMiniStyle, all, 2f) <= row.Width) text = all;
                else if (BaviGui.Fit(BaviGui.DimMiniStyle, withMove, 2f) <= row.Width) text = withMove;
            }
            GUIStyle style = !playingClip && _loopText != null && _loopWarn ? BaviGui.Tinted(BaviGui.DimMiniStyle, BaviGui.WarningText) : BaviGui.DimMiniStyle;
            BaviGui.FittedLabel(BaviGui.Middle(row.Rest, BaviGui.LineHeight), text, style, tip);
            return r;
        }

        /// <summary>The clicked vertex's bones, strongest first, as buttons: a click shows that bone. False when it has none.</summary>
        bool DrawPickedBones(Rect r)
        {
            List<(string Bone, float Weight)> bones = PickedInfluences();
            if (bones.Count == 0) return false;
            var row = new RowCutter(r);
            string owner = _pickedBody ? _sourceRenderer.name : _pickedMesh.Renderer.name;
            string lead = BaviGui.Ellipsize(owner + ":", BaviGui.DimMiniStyle, Mathf.Min(140f, r.width * 0.3f));
            Rect leadRect = row.Left(BaviGui.Fit(BaviGui.DimMiniStyle, lead, 4f));
            GUI.Label(BaviGui.Middle(leadRect, BaviGui.LineHeight), new GUIContent(lead, "The vertex you clicked: its bones, strongest first. Click one to show its weights."), BaviGui.DimMiniStyle);
            foreach (var (bone, weight) in bones)
            {
                string label = $"{bone} {weight:0.00}";
                float w = BaviGui.Fit(EditorStyles.miniButton, label, 12f);
                if (w > row.Width) break;
                Rect b = BaviGui.Middle(row.Left(w), BaviGui.LineHeight);
                row.Left(3f);
                Color background = GUI.backgroundColor;
                if (bone == _viewBone && _viewMode == ColWeights) GUI.backgroundColor = BaviGui.ToggleOnTint;
                if (GUI.Button(b, new GUIContent(label, $"Show {bone}'s weights (Weights)"), EditorStyles.miniButton))
                {
                    _viewBone = bone;
                    _viewMode = ColWeights;
                    _pickedRank = bones.FindIndex(x => x.Bone == bone);
                    ClearHover();
                    Repaint();
                }
                GUI.backgroundColor = background;
            }
            return true;
        }

        readonly Dictionary<ViewMesh, (ClippingResult Result, bool All, int Count)> _clipShownKept = new Dictionary<ViewMesh, (ClippingResult, bool, int)>();

        /// <summary>The vertices counted as clipping on show; kept per result (the foot's Next Clipping read every vertex on each GUI pass).</summary>
        int ClipShownCount(ViewMesh m)
        {
            ClippingResult r = ShownClipping(m);
            if (r == null) return 0;
            const bool all = true;
            if (_clipShownKept.TryGetValue(m, out var kept) && kept.Result == r && kept.All == all) return kept.Count;
            int n = 0;
            for (int w = 0; w < r.Inside.Length; w++) if (ClipsShown(m, w)) n++;
            _clipShownKept[m] = (r, all, n);
            return n;
        }

        // ── The list ──

        /// <summary>The list's header row, at its right: one eye for every mesh (show them all, or hide them all).</summary>
        void DrawListHeaderRight(ref RowCutter row)
        {
            if (_viewMeshes.Count == 0) return;
            // Over the rows' eyes exactly (a critic: 8 px off): the list's frame and the rows' margin (3 px), the ⋮ column
            // (18 px) and its gap, and the scroll bar when the list has one, in one cut (each cut takes a gap of its own).
            bool scrolls = _viewMeshes.Count * BaviGui.RowHeight > ViewList.Limit - 2f;
            row.Right(3f + 18f + (scrolls ? 14f : 0f));
            bool all = _viewMeshes.TrueForAll(m => !m.Hidden);
            bool some = !all && _viewMeshes.Exists(m => !m.Hidden);
            bool now = BaviGui.EyeToggle(row.Right(BaviGui.EyeWidth), all, all ? "Hide every mesh" : some ? "Some are hidden: show every mesh" : "Show every mesh");
            if (now != all)
            {
                foreach (ViewMesh m in _viewMeshes) m.Hidden = !now;
                ClearHover();
                Repaint();
            }
        }

        /// <summary>Ctrl+click on an eye: <paramref name="m"/> alone in the picture, or every mesh again when it already was.</summary>
        void ShowAlone(ViewMesh m)
        {
            bool already = !m.Hidden && _viewMeshes.TrueForAll(o => o == m || o.Hidden);
            foreach (ViewMesh o in _viewMeshes) o.Hidden = !already && o != m;
            ClearHover();
            if (!already) FrameMesh(m);
            Repaint();
        }

        void DrawViewRow(Rect r, ViewMesh m)
        {
            // The mesh under the mouse in the picture: its row lit, so the list says which it is.
            if (m == _hoverMesh && Event.current.type == EventType.Repaint)
                EditorGUI.DrawRect(r, EditorGUIUtility.isProSkin ? new Color(1f, 1f, 1f, 0.06f) : new Color(0f, 0f, 0f, 0.06f));
            var row = new RowCutter(new Rect(r.x + 4f, r.y, r.width - 6f, r.height));
            Rect menuRect = row.Right(18f);
            if (BaviGui.RowMenuButton(menuRect, "Focus on it, show it alone, show its next clipping area, or select it in the Hierarchy"))
            {
                var menu = new GenericMenu();
                if (m.Weld != null) menu.AddItem(new GUIContent("Focus on This Mesh"), false, () => FrameMesh(m));
                else menu.AddDisabledItem(new GUIContent("Focus on This Mesh"));
                bool alone = !m.Hidden && _viewMeshes.TrueForAll(o => o == m || o.Hidden);
                if (!alone) menu.AddItem(new GUIContent("Show Only This (Ctrl+click its eye)"), false, () => ShowAlone(m));
                else menu.AddDisabledItem(new GUIContent("Show Only This (Ctrl+click its eye)"));
                if (_viewMeshes.Exists(o => o.Hidden)) menu.AddItem(new GUIContent("Show All"), false, () =>
                {
                    foreach (ViewMesh o in _viewMeshes) o.Hidden = false;
                    Repaint();
                });
                else menu.AddDisabledItem(new GUIContent("Show All"));
                menu.AddSeparator("");
                if (_viewMode == ColClipping && ClipShownCount(m) > 0) menu.AddItem(new GUIContent("Show Next Clipping"), false, () => NextAreaOf(m));
                else menu.AddDisabledItem(new GUIContent("Show Next Clipping"));
                if (m.LoopNew > 0) menu.AddItem(new GUIContent($"Go to Its Worst Moment ({m.LoopWorst:0.##} s)"), false, () => GoToWorst(m));
                else menu.AddDisabledItem(new GUIContent("Go to Its Worst Moment (Check Clipping first)"));
                menu.AddSeparator("");
                menu.AddItem(new GUIContent("Select in Hierarchy"), false, () =>
                {
                    if (m.Renderer == null) return;
                    Selection.activeGameObject = m.Renderer.gameObject;
                    EditorGUIUtility.PingObject(m.Renderer.gameObject);
                });
                menu.ShowAsContext();
            }
            bool shown = BaviGui.EyeToggle(row.Right(BaviGui.EyeWidth), !m.Hidden,
                (m.Hidden ? "Show it" : "Hide it") + " in the picture. " + BaviGui.EyeGestures, out bool soloClick);
            if (soloClick) ShowAlone(m);
            else if (shown == m.Hidden)
            {
                m.Hidden = !shown;
                ClearHover();
            }
            // The mesh's colour chip in Clipping only, where the picture colours by mesh; else the name from the left (a critic:
            // an empty chip slot indented every name under no heading).
            if (_viewMode == ColClipping)
            {
                Rect chip = BaviGui.Middle(row.Left(12f), 12f);
                if (Event.current.type == EventType.Repaint)
                {
                    EditorGUI.DrawRect(chip, PreviewPalette.Mesh(m.Colour));
                    BaviGui.DrawFrame(chip);
                }
            }

            // After a Check, its worst moment for this mesh is a button of its own (2026-11-18, the owner: "a dedicated button to
            // Focus the meshes worst point in the motion ... instead of having it hidden in the hamburger button"; until then a
            // click on the row's "6 at 4.78 s"). Its place is kept on every row, so the counts line up.
            if (_viewMode == ColClipping && _loopTimes != null)
            {
                Rect worstRect = BaviGui.Middle(row.Right(BaviGui.Fit(EditorStyles.miniButton, "Worst 00.00 s", 10f)), BaviGui.LineHeight);
                if (m.LoopNew > 0 && GUI.Button(worstRect, BaviGui.Tip(worstRect, new GUIContent($"Worst {m.LoopWorst:0.##} s", WorstTip(m))), EditorStyles.miniButton))
                    GoToWorst(m);
            }
            string status = RowStatus(m, out string tip, out bool warning);
            GUIStyle style = warning ? BaviGui.Tinted(StatusStyle, BaviGui.WarningText) : StatusStyle;
            float statusWidth = Mathf.Min(BaviGui.Fit(style, status, 6f), row.Width * 0.6f);
            Rect statusRect = BaviGui.Middle(row.Right(statusWidth), BaviGui.LineHeight);
            BaviGui.FittedLabel(statusRect, status, style, tip);
            Rect nameRect = row.Rest;
            BaviGui.FittedLabel(BaviGui.Middle(nameRect, BaviGui.LineHeight), m.Renderer.name, m.Hidden ? BaviGui.DimLabelStyle : EditorStyles.label,
                _viewMode == ColClipping ? "Click: focus on its next clipping area at this moment (or on the mesh when it has none)" : "Click: focus on it");
            EditorGUIUtility.AddCursorRect(nameRect, MouseCursor.Link);
            if (GUI.Button(nameRect, GUIContent.none, GUIStyle.none))
            {
                if (_viewMode == ColClipping && ClipShownCount(m) > 0) NextAreaOf(m);
                else FrameMesh(m);
            }
        }

        /// <summary>The worst-moment button's tooltip: what the last Check found on this mesh.</summary>
        string WorstTip(ViewMesh m)
        {
            string noun = _viewShowThrough ? "source vertices" : "vertices";
            string found = m.Gen != null
                ? $"{m.LoopNew:N0} new {noun} clip at {m.LoopWorst:0.##} s, the most of the {MomentsChecked()} moments checked (at most {m.LoopBefore:N0} with the Current weights, {m.LoopAfter:N0} with the Generated)."
                : $"{m.LoopNew:N0} {noun} clip at {m.LoopWorst:0.##} s, the most of the {MomentsChecked()} moments checked.";
            return "Go to this mesh's worst moment in the last Check and focus on its clipping there. " + found;
        }

        void GoToWorst(ViewMesh m)
        {
            StopPlaying();
            _viewTime = m.LoopWorst;
            _viewMode = ColClipping;
            if (m.Hidden) m.Hidden = false;
            m.NextArea = 0;
            _frameWorstMesh = m;
            Repaint();
        }

        readonly Dictionary<ViewMesh, (string Key, string Status, string Tip, bool Warning)> _rowCache = new Dictionary<ViewMesh, (string, string, string, bool)>();

        /// <summary>
        /// A row's words, kept until what they depend on changes (2.1.0, nineteenth round: each row counted every vertex of its
        /// mesh on every GUI event, a third of a frame while an animation played).
        /// </summary>
        string RowStatus(ViewMesh m, out string tip, out bool warning)
        {
            string key = $"{_viewColoursKey}|{(_viewMode == ColClipping ? _viewPosedKey + "|" + _clipVersion + "|" + _replayMoment : "")}|{m.LoopBefore}|{m.LoopNew}|{m.LoopWorst}|" +
                         $"{_viewPlaying}|{_generated?.At.Ticks}|{m.Problem}|{m.Gen != null}";
            if (_rowCache.TryGetValue(m, out var c) && c.Key == key)
            {
                tip = c.Tip;
                warning = c.Warning;
                return c.Status;
            }
            string status = RowStatusNow(m, out tip, out warning);
            _rowCache[m] = (key, status, tip, warning);
            return status;
        }

        string RowStatusNow(ViewMesh m, out string tip, out bool warning)
        {
            warning = false;
            tip = null;
            if (m.Problem != null)
            {
                warning = true;
                return tip = m.Problem;
            }
            bool notGenerated = _generated != null && m.Gen == null;
            string prefix = notGenerated && _viewShowing == 0 ? "not generated · " : "";
            if (notGenerated) tip = "Not in the last Generate (it was not ticked then, or it shows another mesh now): drawn with its current weights.";
            switch (_viewMode)
            {
                case ColAnchors:
                {
                    if (m.Gen?.Measures == null) return prefix + (m.Gen == null ? "Generate to see" : "no anchors (this method keeps none)");
                    var counts = new int[(int)Match.Count];
                    CountReasons(m, counts);
                    int filled = counts[(int)Match.AnchorDistance] + counts[(int)Match.Visibility] + counts[(int)Match.NormalCheck] + counts[(int)Match.TearCheck];
                    int noAnchor = counts[(int)Match.NoAnchor], kept = counts[(int)Match.KeptMask] + counts[(int)Match.KeptUnmatched] + counts[(int)Match.KeptLock];
                    var lines = new List<string>();
                    for (int k = 1; k < (int)Match.Count; k++)
                        if (counts[k] > 0) lines.Add($"{ReasonName((Match)k)}: {counts[k]:N0}");
                    tip ??= "Vertices (split, as the mesh stores them) by how they got their weights. " + string.Join(", ", lines) + ".";
                    var parts = new List<string>();
                    if (filled > 0) parts.Add($"{filled:N0} filled in");
                    if (noAnchor > 0) parts.Add($"{noAnchor:N0} no anchor");
                    if (kept > 0) parts.Add($"{kept:N0} kept");
                    return prefix + (parts.Count == 0 ? "all anchors" : string.Join(" · ", parts));
                }
                case ColDistance:
                {
                    VisualizationData d = m.Gen?.Measures;
                    if (d?.SurfaceDistances == null) return prefix + (m.Gen == null ? "Generate to measure" : "no distances (this method keeps none)");
                    float farthest = 0f;
                    foreach (float x in d.SurfaceDistances) farthest = Mathf.Max(farthest, x);
                    tip ??= "Its anchor distance (Auto measures one per mesh), then how far its vertex farthest from the source mesh was; all within: no vertex is past its anchor distance.";
                    if (d.AnchorDistanceThreshold <= 0f) return prefix + $"farthest {FormatLength(farthest)}";
                    return prefix + "anchor distance " + FormatLength(d.AnchorDistanceThreshold) +
                           (farthest <= d.AnchorDistanceThreshold ? " · all within" : $" · farthest {FormatLength(farthest)}");
                }
                case ColWeights:
                {
                    BoneWeight[] ws = m.ShownWeights(_viewShowing);
                    if (ws == null) return prefix;
                    bool[] isBone = BonesNamed(m.BoneNames, _viewBone);
                    int n = 0;
                    float most = 0f;
                    foreach (BoneWeight w in ws)
                    {
                        float x = WeightOf(w, isBone);
                        if (x > 0.001f) n++;
                        most = Mathf.Max(most, x);
                    }
                    tip ??= $"Vertices (split, as the mesh stores them) with a weight on {_viewBone}, and its largest weight there.";
                    return prefix + (n == 0 ? "no weight" : $"{n:N0} vertices · up to {(most < 0.01f ? most.ToString("0.###") : most.ToString("0.00"))}");
                }
                case ColChange when ShownStep() > 0:
                {
                    int step = ShownStep();
                    float[] c = m.Gen?.Steps?.Change((WeightStep)(step - 1));
                    if (c == null) return m.Gen == null ? prefix + "Generate to compare" : "off";
                    int n = 0;
                    float most = 0f;
                    bool[] kept = m.Gen.KeptVertices;
                    for (int i = 0; i < c.Length; i++)
                    {
                        if (kept != null && i < kept.Length && kept[i]) continue;
                        if (c[i] >= 0.005f) n++;
                        most = Mathf.Max(most, c[i]);
                    }
                    tip ??= $"Vertices (split, as the mesh stores them) whose weights {StepSettingNames[step]} changed by 0.005 or more, and the most it changed one.";
                    return n == 0 ? "unchanged" : $"{n:N0} changed · max {most:0.00}";
                }
                case ColChange:
                {
                    if (m.GenWeights == null) return prefix + "Generate to compare";
                    int changed = 0, kept = 0;
                    for (int i = 0; i < m.GenWeights.Length; i++)
                    {
                        if (m.Gen.KeptVertices != null && i < m.Gen.KeptVertices.Length && m.Gen.KeptVertices[i]) kept++;
                        else if (ChangeOf(m.StartWeights[i], m.GenWeights[i]) >= 0.005f) changed++;
                    }
                    tip ??= "Vertices (split, as the mesh stores them) whose weights changed by 0.005 or more; kept: masked out, or on preserved bones only.";
                    if (changed == 0 && kept == 0) return "unchanged";
                    return $"{changed:N0} changed" + (kept > 0 ? $" · {kept:N0} kept" : "");
                }
                default:
                {
                    // What clips at the time shown, in words (2026-11-18, the owner: "6 at 4.78 s" lacked context; the Check's
                    // worst moment is the row's own button). While the animation plays after a Check: the Check's nearest moment.
                    string noun = _viewShowThrough ? "source vertices" : "vertices";
                    int k = _replayMoment, before, after, brought;
                    string at = "this pose";
                    if (k >= 0 && m.LoopBeforeAt != null && k < m.LoopBeforeAt.Length)
                    {
                        before = m.LoopBeforeAt[k];
                        after = m.LoopAfterAt[k];
                        brought = m.LoopNewAt[k];
                        at = $"the Check's nearest moment, {_loopTimes[k]:0.##} s";
                    }
                    else if (m.ResStart == null && m.ResGen == null)
                    {
                        if (_viewPlaying) return "checked when it stops";
                        if (!_clipFailed) return "Checking…";
                        warning = true;
                        tip = "Clipping check stopped with an error (see Console). It will re-run when the preview updates.";
                        return "check failed";
                    }
                    else
                    {
                        before = ClipCount(m.ResStart, true);
                        after = m.ResGen != null ? ClipCount(m.ResGen, true) : before;
                        brought = m.ResGen != null ? ClipCount(m.ResGen, false) : before;
                    }
                    string what = char.ToUpperInvariant(ClipNoun()[0]) + ClipNoun().Substring(1);
                    if (m.ResGen == null || !m.ShowsGen(_viewShowing))
                    {
                        tip ??= $"{what} in {at}, with its weights now.";
                        return before == 0 ? "no clipping" : $"{before:N0} {noun} clip";
                    }
                    int fixedCount = Mathf.Max(0, before - after + brought);
                    tip = $"{what} in {at}: {before:N0} with the Current weights, {after:N0} with the Generated ones; " +
                          $"new: {brought:N0} only with the Generated weights; fixed: {fixedCount:N0} only with the Current ones.";
                    if (brought > 0)
                    {
                        warning = true;
                        return $"{brought:N0} new {noun} clip" + (fixedCount > 0 ? $" · {fixedCount:N0} fixed" : "");
                    }
                    if (fixedCount > 0) return $"{fixedCount:N0} fixed";
                    // Clipping the Current weights have too (drawn dimmer) is named, not hidden behind "no new clipping" (the owner,
                    // 2026-11-21: Sleeves' cuff clipped in the picture, its weights kept by Lock, and the row read as if nothing did).
                    return after == 0 ? "no clipping" : $"{after:N0} {noun} clip, with Current too";
                }
            }
        }

        int MomentsChecked() => _loopTimes?.Length ?? 0;

        /// <summary>What the Clipping rows count, in words.</summary>
        string ClipNoun() => _viewShowThrough ? "source vertices this mesh covered in the matching pose that show" : "vertices inside the source mesh";

        /// <summary>The order the list shows the meshes in: in Clipping the most new clipping first (a critic), else the Meshes list's.</summary>
        string _orderKey;
        List<ViewMesh> _orderKept;

        List<ViewMesh> ListOrder()
        {
            if (_viewMode != ColClipping) return _viewMeshes;
            string key = $"{_viewColoursKey}|{_viewPosedKey}|{_clipVersion}|{_viewMeshes.Count}";
            foreach (ViewMesh m in _viewMeshes) key += "|" + m.LoopNew;
            if (_orderKept != null && _orderKey == key) return _orderKept;
            _orderKey = key;
            _orderKept = ListOrderNow();
            return _orderKept;
        }

        List<ViewMesh> ListOrderNow()
        {
            var order = new List<ViewMesh>(_viewMeshes);
            int Key(ViewMesh m) => m.LoopNew >= 0 ? m.LoopNew : ClipShownCount(m);
            var keys = new Dictionary<ViewMesh, int>();
            foreach (ViewMesh m in order) keys[m] = Key(m);
            order.Sort((x, y) =>
            {
                int c = keys[y].CompareTo(keys[x]);
                return c != 0 ? c : _viewMeshes.IndexOf(x).CompareTo(_viewMeshes.IndexOf(y));
            });
            return order;
        }
    }
}
