using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;
using static BaviGeometry.SimpleTransfer.UI.SimpleTransferStyle;

namespace BaviGeometry.SimpleTransfer.UI
{
    /// <summary>
    /// The viewer: its rows, the strip on the picture, the colour key, the picture and the line under it.
    /// </summary>
    /// <remarks>
    /// 2.1.0, the refresh: built as the other transfer viewers are (Docs/37, the Viewer rows). Rows in the label column
    /// (Shape, Weight, Fix by hand, and Compare while a comparison is built); then one frame round the strip (View ▾, the
    /// layout, the submesh and the UV set, ⋮ for the up axis), the key band, the picture and the line under it (what
    /// the mouse or the armed tool says, in a few words; Frame). The rows never depend on the layout or the source's
    /// shapes, so the picture does not jump. 2.1.0, second pass (the owner): four colours instead of eleven, no "pieces
    /// to check" (the flag missed wrong pieces and marked right ones), the foot in key words, not sentences.
    /// </remarks>
    public partial class SimpleShapeTransferWindow
    {
        static readonly GUIContent FrameContent = new GUIContent("Focus All", "Focus the picture on both meshes (F)");
        static readonly GUIContent ShapeRowContent = new GUIContent("Shape",
            "Source blendshape to preview: the source uses its own shape, and the target shows the generated result (what Apply writes).");
        static readonly GUIContent WeightRowContent = new GUIContent("Weight", "The previewed blendshape's weight on both meshes");
        static readonly GUIContent FixRowContent = new GUIContent("Fix by hand",
            "Fix mismatches manually: pick a mode, then click in the view. Click the mode again to stop. Your edits are listed in Fixed by Hand.");
        static readonly GUIContent CompareRowContent = new GUIContent("Compare",
            "The match built a second time with other No UV partner steps (a step's ⋮ ▸ Compare). The transfer keeps using yours until you click Use These.");
        static readonly GUIContent[] LayoutItems =
        {
            // In ViewerLayout order.
            new GUIContent("Side by Side", "Source on the left, target on the right, turning together"),
            new GUIContent("Overlay", "The target drawn over the source using the match alignment"),
            new GUIContent("UV Sheets", "Both meshes laid out flat on their UVs. Islands separate there, so a mirrored half is easy to pick"),
        };
        static readonly GUIContent[] ToolItems =
        {
            new GUIContent("Pair Pieces",
                "Click the target piece that went wrong (right), then the source piece it came from (left). Every vertex of that piece then matches inside that one piece."),
            new GUIContent("Pair Vertices",
                "Click a target vertex (right), then its matching source vertex (left) to lock the pair and guide nearby vertices " +
                "on that piece. Three or more pairs also align the meshes using the scale, rotation, and offset from your pairs."),
            new GUIContent("Exclude",
                "Click target pieces to exclude them from the transfer, so they do not move in any shape. Click again to include them."),
        };
        static readonly ViewerTool[] ToolOrder = { ViewerTool.AssignPiece, ViewerTool.PairPoints, ViewerTool.Exclude };
        /// <summary>Below this many vertex pairs, the meshes are still placed by the automatic fit.</summary>
        const int MinimumPairsForAlignment = CorrespondenceBuilder.MinManualPairs;
        // One line, or two when even the shortest status would be cut beside the buttons (2.1.0: "No source shap…").
        float BottomBarHeight = BaviGui.OneLineRunBarHeight;
        string _barShortest, _fitShortest;
        const float StripHeight = 24f;
        const float KeyBandHeight = 30f;
        const float FootHeight = 22f;
        const string LongestViewName = "Piece pairs";

        // What the line under the picture says about the piece last framed or changed; cleared when a mesh or the tool changes.
        string _focusText;

        void SetFocusText(int targetPiece)
        {
            _focusText = _viewer != null ? _viewer.DescribeTarget(targetPiece) : null;
            Repaint();
        }

        static string ColourModeName(ViewerColourMode mode)
        {
            switch (mode)
            {
                case ViewerColourMode.Pieces: return "Piece pairs";
                case ViewerColourMode.Off: return "No colors";
                default: return "Match";
            }
        }

        static string ColourModeHelp(ViewerColourMode mode)
        {
            switch (mode)
            {
                case ViewerColourMode.Pieces: return "Paired pieces share a color on both meshes";
                case ViewerColourMode.Off: return "Plain meshes";
                default: return "Which target vertices are matched, filled in or not moved";
            }
        }

        // ── Layout ──

        /// <summary>The viewer's content width as the window gives it: the same in every event, unlike a layout rect.</summary>
        float ViewerWidth()
        {
            bool wide = position.width >= WideLayoutWidth;
            float side = Mathf.Clamp(_sideWidth, 380f, Mathf.Min(560f, position.width - 360f));
            return wide ? position.width - side - 4f - 30f : position.width - 42f;
        }

        /// <summary>Whether the strip takes two lines: View ▾ and the layout on the first, the rest on the second.</summary>
        bool StripTwoLines()
        {
            float view = BaviGui.Fit(EditorStyles.popup, LongestViewName, 22f);
            float right = 18f + BaviGui.Fit(EditorStyles.popup, "Submesh: All", 22f) + BaviGui.Fit(EditorStyles.popup, "UV0", 22f) + 3f * BaviGui.Gap;
            return ViewerWidth() - 10f < view + BaviGui.SegmentsWidth(LayoutItems) + right + 2f * BaviGui.Gap;
        }

        float StripLinesHeight() => StripTwoLines() ? 2f * StripHeight - 2f : StripHeight;

        /// <summary>
        /// The whole viewer. <paramref name="total"/> is the height it may take (the wide pane); 0 draws a picture as tall
        /// as the window is wide, 300 to 440 px (the narrow card, as the other viewers).
        /// </summary>
        void DrawViewerArea(float total)
        {
            float labelWidth = EditorGUIUtility.labelWidth;
            DrawShapeRows(labelWidth);
            DrawFixRow(labelWidth);
            if (_plan.Comparison) DrawCompareRow(labelWidth);
            BaviGui.EndRows();

            float rows = (3 + (_plan.Comparison ? 1 : 0)) * BaviGui.RowHeight;
            float chrome = rows + 4f + StripLinesHeight() + KeyBandHeight + FootHeight + 6f;
            float pictureHeight = total > 0f ? Mathf.Max(200f, total - chrome) : Mathf.Clamp(position.width - 40f, 300f, 440f);

            GUILayoutUtility.GetRect(0f, 4f, GUILayout.ExpandWidth(true));
            Rect strip = DrawStrip();
            Rect band = GUILayoutUtility.GetRect(0f, KeyBandHeight, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(band, BaviGui.CaptionFill);
            DrawKeyBand(new Rect(band.x + 6f, band.y, band.width - 12f, band.height));

            Rect view = GUILayoutUtility.GetRect(0f, pictureHeight, GUILayout.ExpandWidth(true));
            _viewer.Draw(view);
            BaviGui.DrawFrame(view);

            Rect foot = GUILayoutUtility.GetRect(0f, FootHeight, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(foot, BaviGui.CaptionFill);
            DrawFoot(new Rect(foot.x + 6f, foot.y, foot.width - 10f, foot.height));
            // One frame round the strip, the key, the picture and the line under it (as Weight Transfer's viewer).
            BaviGui.DrawFrame(new Rect(strip.x, strip.y, strip.width, foot.yMax - strip.y));
            GUILayoutUtility.GetRect(0f, 2f, GUILayout.ExpandWidth(true));
        }

        // ── The rows ──

        /// <summary>Shape (a pull-down, the name only) and Weight (a slider): the rows Advanced Shape Transfer's viewer starts with.</summary>
        void DrawShapeRows(float labelWidth)
        {
            var mesh = _source.IsUsable ? _source.Mesh : null;
            bool anyShape = mesh != null && mesh.blendShapeCount > 0;
            bool showing = PreviewShapeIndex() >= 0;
            RowCutter row = BaviGui.LabelRow(ShapeRowContent, labelWidth);
            using (new EditorGUI.DisabledScope(!anyShape))
            {
                string shown = showing ? _previewShapeName : anyShape ? "None" : mesh == null ? "Pick a source in Meshes" : "The source has no shapes";
                Rect r = BaviGui.Middle(row.Rest, BaviGui.LineHeight);
                if (EditorGUI.DropdownButton(r, new GUIContent(BaviGui.Ellipsize(shown, EditorStyles.popup, r.width - 18f), ShapeRowContent.tooltip),
                        FocusType.Keyboard, EditorStyles.popup))
                    ShowPreviewShapeMenu();
            }
            row = BaviGui.LabelRow(WeightRowContent, labelWidth);
            using (new EditorGUI.DisabledScope(!showing))
            {
                EditorGUI.BeginChangeCheck();
                float weight = EditorGUI.Slider(BaviGui.Middle(row.Rest, BaviGui.LineHeight), _previewWeight, 0f, 100f);
                if (EditorGUI.EndChangeCheck())
                {
                    _previewWeight = weight;
                    SyncPreviewShape();
                }
            }
        }

        /// <summary>
        /// Fix by hand: three joined buttons that latch (blue while armed; a click on the armed one lets go, and then the
        /// mouse only turns the view). They are the only part of the viewer that changes the transfer.
        /// </summary>
        void DrawFixRow(float labelWidth)
        {
            RowCutter row = BaviGui.LabelRow(FixRowContent, labelWidth);
            Rect r = BaviGui.Middle(row.Rest, BaviGui.LineHeight);
            using (new EditorGUI.DisabledScope(_map == null))
            {
                int n = ToolItems.Length;
                float x = r.x;
                for (int i = 0; i < n; i++)
                {
                    float next = i == n - 1 ? r.xMax : Mathf.Round(r.x + r.width * (i + 1) / n);
                    var cell = new Rect(x, r.y, next - x, r.height);
                    x = next;
                    bool on = _tool == ToolOrder[i];
                    GUIStyle style = i == 0 ? EditorStyles.miniButtonLeft : i == n - 1 ? EditorStyles.miniButtonRight : EditorStyles.miniButtonMid;
                    Color background = GUI.backgroundColor;
                    if (on) GUI.backgroundColor = BaviGui.ToggleOnTint;
                    bool now = GUI.Toggle(cell, on, BaviGui.Tip(cell, ToolItems[i]), style);
                    GUI.backgroundColor = background;
                    if (now != on) SetTool(now ? ToolOrder[i] : ViewerTool.Orbit);
                }
            }
        }

        static readonly GUIContent[] CompareItems =
        {
            new GUIContent("Yours", "The viewer shows your settings: what the transfer will use"),
            new GUIContent("Compared", "The viewer shows the compared settings; the transfer still uses yours until you click Use These."),
        };
        static readonly GUIContent UseTheseContent = new GUIContent("Use These", "Use the compared steps as your settings and stop comparing");
        static readonly GUIContent StopCompareContent = new GUIContent("✕", "Stop comparing");

        /// <summary>
        /// Compare, only while a comparison is built: [Yours | Compared] flips the picture, Use These takes the compared
        /// steps, ✕ stops. What was compared and how far apart the two are is in the row's tooltip.
        /// </summary>
        void DrawCompareRow(float labelWidth)
        {
            string name = _plan.CompareName ?? "";
            if (name.Length > 0) name = char.ToUpperInvariant(name[0]) + name.Substring(1);
            var label = new GUIContent(CompareRowContent.text, $"Compared: {name}.\n{_plan.CompareSummary}\n\n{CompareRowContent.tooltip}");
            RowCutter row = BaviGui.LabelRow(label, labelWidth);
            Rect stop = BaviGui.Middle(row.Right(22f), BaviGui.LineHeight);
            if (GUI.Button(stop, BaviGui.Tip(stop, StopCompareContent), EditorStyles.miniButton)) EditorApplication.delayCall += () => { StopComparing(); Repaint(); };
            Rect use = BaviGui.Middle(row.Right(BaviGui.Fit(EditorStyles.miniButton, UseTheseContent.text, 14f)), BaviGui.LineHeight);
            // Taking them changes which rows exist, so it happens at the start of the next frame.
            if (GUI.Button(use, BaviGui.Tip(use, UseTheseContent), EditorStyles.miniButton)) _adoptPending = true;
            var items = new[] { CompareItems[0], new GUIContent(BaviGui.Ellipsize(name, EditorStyles.miniButtonMid, row.Width * 0.6f), CompareItems[1].tooltip + "\n" + name) };
            int shown = BaviGui.Segments(row.Rest, _showingCompare ? 1 : 0, items);
            if ((shown == 1) != _showingCompare) ShowComparison(shown == 1);
        }

        // ── The strip on the picture ──

        /// <summary>
        /// The strip, in the other viewers' order: [View ▾] [Side by side | Overlay | UV sheets], and at the right
        /// [Submesh: … ▾] (with more than one submesh, in every layout), [UV0 ▾] (UV sheets) and ⋮ (the up axis; a blue dot
        /// while it is not Auto). Narrow: View and the layout on the first line, the rest on the second.
        /// </summary>
        Rect DrawStrip()
        {
            bool twoLines = StripTwoLines();
            Rect r = GUILayoutUtility.GetRect(0f, StripLinesHeight(), GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(r, BaviGui.CaptionFill);
            var first = new RowCutter(new Rect(r.x + 5f, r.y + 1f, r.width - 8f, StripHeight - 1f));
            RowCutter row = twoLines ? new RowCutter(new Rect(r.x + 5f, r.y + StripHeight - 2f, r.width - 8f, StripHeight - 1f)) : first;

            // ⋮: the up axis
            Rect menuRect = row.Right(18f);
            bool flat = _layout == ViewerLayout.UvMap;
            string upName = _upAxis == 1 ? "Y" : _upAxis == 2 ? "Z" : "Auto";
            if (BaviGui.RowMenuButton(menuRect, $"Up axis: {upName}" + (flat ? " (UV sheets have no up axis)" : _upAxis != 0 ? " (the blue dot: not Auto)" : ""))) ShowStripMenu(flat);
            if (_upAxis != 0 && Event.current.type == EventType.Repaint)
                GUI.DrawTexture(new Rect(menuRect.xMax - 6f, menuRect.y + 3f, 5f, 5f), Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f,
                    BaviGui.ToggleOnTint, 0f, 2.5f);

            // The UV set (UV sheets) and the submesh (more than one), from the right
            if (flat)
            {
                string uv = "UV" + _uvChannel;
                Rect uvRect = BaviGui.Middle(row.Right(BaviGui.Fit(EditorStyles.popup, uv, 22f)), BaviGui.LineHeight);
                if (EditorGUI.DropdownButton(uvRect, new GUIContent(uv, "Which UV set to display in the UV view. The match itself always uses UV0."),
                        FocusType.Keyboard, EditorStyles.popup))
                    ShowUvChannelMenu(UvChannelNumbers());
            }
            var parts = PartNames();
            if (parts.Count > 1)
            {
                string current = "Submesh: " + (_partFilter >= 0 && _partFilter < parts.Count ? parts[_partFilter] : "All");
                float most = Mathf.Max(80f, row.Width - (twoLines ? 0f : BaviGui.Fit(EditorStyles.popup, LongestViewName, 22f) + BaviGui.SegmentsWidth(LayoutItems) + 2f * BaviGui.Gap));
                float width = Mathf.Min(BaviGui.Fit(EditorStyles.popup, current, 22f), Mathf.Min(220f, most));
                Rect partRect = BaviGui.Middle(row.Right(width), BaviGui.LineHeight);
                if (EditorGUI.DropdownButton(partRect, new GUIContent(BaviGui.Ellipsize(current, EditorStyles.popup, width - 18f),
                        "Keep one submesh solid; the rest stay faint and clicks pass through them"), FocusType.Keyboard, EditorStyles.popup))
                    ShowPartMenu(parts);
            }

            // View ▾ and the layout, from the left of the first line
            float viewWidth = BaviGui.Fit(EditorStyles.popup, LongestViewName, 22f);
            Rect viewRect = BaviGui.Middle(first.Left(viewWidth), BaviGui.LineHeight);
            if (EditorGUI.DropdownButton(viewRect, new GUIContent(ColourModeName(_colourMode), "What the colors on the meshes show: " + ColourModeHelp(_colourMode)),
                    FocusType.Keyboard, EditorStyles.popup))
                ShowColourMenu(viewRect);
            first.Left(2f);
            float layoutWidth = Mathf.Min(BaviGui.SegmentsWidth(LayoutItems), first.Width);
            int layout = BaviGui.Segments(first.Left(layoutWidth), (int)_layout, LayoutItems);
            if (layout != (int)_layout) SetLayout((ViewerLayout)layout);
            return r;
        }

        void ShowStripMenu(bool flat)
        {
            var menu = new GenericMenu();
            string[] names = { "Up Axis/Auto (the renderer's rotation, or a guess)", "Up Axis/Y Up", "Up Axis/Z Up" };
            for (int i = 0; i < names.Length; i++)
            {
                int pick = i;
                if (flat) menu.AddDisabledItem(new GUIContent(names[i]), _upAxis == i);
                else menu.AddItem(new GUIContent(names[i]), _upAxis == i, () => SetUpAxis(pick));
            }
            menu.ShowAsContext();
        }

        void SetUpAxis(int up)
        {
            _upAxis = up;
            _viewer.SetTurns(TurnFor(_source, _sourceMatch), TurnFor(_target, _targetMatch));
            Repaint();
        }

        void ShowColourMenu(Rect r)
        {
            var menu = new GenericMenu();
            foreach (ViewerColourMode mode in System.Enum.GetValues(typeof(ViewerColourMode)))
            {
                var pick = mode;
                if (mode == ViewerColourMode.Off) menu.AddSeparator("");
                menu.AddItem(new GUIContent(ColourModeName(mode), ColourModeHelp(mode)), _colourMode == mode, () => SetColourMode(pick));
            }
            menu.DropDown(r);
        }

        /// <summary>A click in the picture changes the match only while one is armed; otherwise it turns the view and highlights.</summary>
        void SetTool(ViewerTool tool)
        {
            _tool = tool;
            _viewer.Tool = tool;
            _focusText = null;
            if ((tool == ViewerTool.AssignPiece || tool == ViewerTool.PairPoints) && _layout == ViewerLayout.Overlay)
                SetLayout(ViewerLayout.SideBySide);
        }

        List<int> UvChannelNumbers()
        {
            var numbers = new List<int>();
            foreach (var extras in new[] { _sourceExtras, _targetExtras })
                if (extras != null)
                    foreach (var channel in extras.Channels)
                        if (!numbers.Contains(channel.Number)) numbers.Add(channel.Number);
            numbers.Sort();
            if (numbers.Count == 0) numbers.Add(0);
            return numbers;
        }

        void ShowUvChannelMenu(List<int> channels)
        {
            var menu = new GenericMenu();
            foreach (int number in channels)
            {
                int pick = number;
                var source = _sourceExtras?.Find(number);
                var target = _targetExtras?.Find(number);
                string text = "UV" + number;
                if (number == 0) text += " (the match uses this one)";
                if (source == null || target == null) text += source == null ? " (the source has none)" : " (the target has none)";
                else if (source.AllTheSame || target.AllTheSame) text += " (one value everywhere)";
                menu.AddItem(new GUIContent(text), _uvChannel == number, () =>
                {
                    _uvChannel = pick;
                    _viewer.UvChannel = pick;
                    _viewer.Frame();
                    Repaint();
                });
            }
            menu.ShowAsContext();
        }

        List<string> PartNames()
        {
            var names = new List<string>();
            var extras = _targetExtras != null && _targetExtras.HasParts ? _targetExtras : _sourceExtras;
            if (extras != null)
                for (int i = 0; i < extras.PartCount; i++) names.Add(extras.PartName(i));
            return names;
        }

        void ShowPartMenu(List<string> parts)
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("All"), _partFilter < 0, () => SetPartFilter(-1));
            menu.AddSeparator("");
            for (int i = 0; i < parts.Count; i++)
            {
                int pick = i;
                menu.AddItem(new GUIContent($"{i}. {parts[i].Replace('/', '∕')}"), _partFilter == i, () => SetPartFilter(pick));
            }
            menu.ShowAsContext();
        }

        void SetPartFilter(int part)
        {
            _partFilter = part;
            _viewer.PartFilter = part;
            Repaint();
        }

        void SetColourMode(ViewerColourMode mode)
        {
            _colourMode = mode;
            _viewer.ColourMode = mode;
            SyncPreviewShape();
        }

        void SetLayout(ViewerLayout layout)
        {
            _layout = layout;
            _viewer.Layout = layout;
            if (layout == ViewerLayout.UvMap) _viewer.UvChannel = _uvChannel;
            _viewer.Frame();
            Repaint();
        }

        void ShowPreviewShapeMenu()
        {
            var menu = new GenericMenu();
            var mesh = _source.Mesh;
            menu.AddItem(new GUIContent("None"), PreviewShapeIndex() < 0, () =>
            {
                _previewShapeName = "";
                SyncPreviewShape();
            });
            if (mesh.blendShapeCount > 0) menu.AddSeparator("");
            for (int i = 0; i < mesh.blendShapeCount; i++)
            {
                string name = mesh.GetBlendShapeName(i);
                // GenericMenu reads "/" as a submenu; show a look-alike slash instead.
                menu.AddItem(new GUIContent(name.Replace('/', '∕')), name == _previewShapeName, () =>
                {
                    _previewShapeName = name;
                    SyncPreviewShape();
                });
            }
            menu.ShowAsContext();
        }

        int PreviewShapeIndex() =>
            _source.Mesh != null && !string.IsNullOrEmpty(_previewShapeName) ? _source.Mesh.GetBlendShapeIndex(_previewShapeName) : -1;

        void SyncPreviewShape()
        {
            if (_viewer == null) return;
            _viewer.PreviewShape = PreviewShapeIndex();
            _viewer.PreviewWeight = _previewWeight;
            _viewer.InvalidateShape();
            Repaint();
        }

        // ── Over and under the picture ──

        /// <summary>
        /// The line under the picture: at the left what the mouse is over, else what was just done, else the keys of the
        /// armed tool or of the view, in a few words; at the right Frame.
        /// </summary>
        void DrawFoot(Rect r)
        {
            var row = new RowCutter(r);
            Rect frame = BaviGui.Middle(row.Right(BaviGui.Fit(EditorStyles.miniButton, FrameContent.text, 14f)), BaviGui.LineHeight);
            if (GUI.Button(frame, BaviGui.Tip(frame, FrameContent), EditorStyles.miniButton)) _viewer.Frame();
            row.Right(4f);
            string text = _viewer.HoverText;
            if (string.IsNullOrEmpty(text)) text = _focusText;
            // A shape picked but not generated: the target stays still until Generate (2.1.0).
            if (string.IsNullOrEmpty(text) && _tool == ViewerTool.Orbit && !_showingCompare && PreviewShapeIndex() >= 0
                && GeneratedOffsets(_previewShapeName, 100f) == null)
                text = "Generate to see this shape on the target";
            if (string.IsNullOrEmpty(text)) text = _viewer.ToolHint;
            BaviGui.FittedLabel(BaviGui.Middle(row.Rest, BaviGui.LineHeight), text ?? "", BaviGui.DimMiniStyle, text);
        }

        // ── The colour key ──

        /// <summary>
        /// The key in its band under the strip, with no label (View ▾ names it): only the states in use, each with its
        /// count in the tooltip. Match colours the target only; the source stays plain.
        /// </summary>
        void DrawKeyBand(Rect band)
        {
            var entries = new List<(Color colour, string text, string tip)>();
            switch (_colourMode)
            {
                case ViewerColourMode.Pieces:
                    entries.Add((MatchColors.Piece(3), "Paired pieces share a color", null));
                    entries.Add((MatchColors.SourceUnused, "Source piece unused", null));
                    AddState(entries, MatchColors.State.Unmatched, true);
                    AddState(entries, MatchColors.State.Excluded, true);
                    break;
                case ViewerColourMode.Off:
                    return;
                default:
                    if (_check == null) return;
                    foreach (MatchColors.State state in System.Enum.GetValues(typeof(MatchColors.State)))
                        AddState(entries, state, false);
                    break;
            }
            var cutter = new RowCutter(BaviGui.Middle(band, 14f), 14f);
            foreach (var e in entries)
            {
                float width = BaviGui.Fit(LegendStyle, e.text, 2f) + 14f;
                if (width > cutter.Width) break;
                Rect cell = cutter.Left(width);
                Swatch(cell, e.colour);
                GUI.Label(new Rect(cell.x + 13f, cell.y, cell.width - 13f, cell.height), new GUIContent(e.text, e.tip), LegendStyle);
            }
        }

        static string FormatLength(float metres)
        {
            if (metres >= 0.01f) return $"{metres * 100f:0.#} cm";
            // Under a tenth of a millimetre, "0 mm" would read as nothing at all.
            return metres >= 0.001f ? $"{metres * 1000f:0.#} mm" : $"{metres * 1000f:0.###} mm";
        }

        /// <summary>One state's key entry, with how many target vertices it holds; left out when none do.</summary>
        void AddState(List<(Color, string, string)> entries, MatchColors.State state, bool always)
        {
            int count = 0;
            if (_check != null)
                foreach (MatchKind kind in System.Enum.GetValues(typeof(MatchKind)))
                    if (MatchColors.StateOf(kind) == state) count += _check.Count(kind);
            if (count == 0 && !always) return;
            string share = _check != null ? MatchCheck.Percent(count / (float)Mathf.Max(1, _check.TargetVertexCount)) : "";
            entries.Add((MatchColors.Of(state), MatchColors.Label(state), $"{MatchColors.Explain(state)}\n{count:N0} target vertices ({share})."));
        }
    }
}
