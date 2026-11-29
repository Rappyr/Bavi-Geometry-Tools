using BaviGeometry.Common;
using BaviGeometry.MeshEditor.UI;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.MeshEditor;
using BaviGeometry.MeshEditor.Rendering;
using BaviGeometry.MeshEditor.SelectionTools;
using BaviGeometry.MeshEditor.SculptTools;
using BaviGeometry.MeshEditor.TransformTools;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>Scene View status bar and its pills: tool mask, asymmetry and layered-shape warnings, geometry counts, shortcut panel.</summary>
    public static partial class MeshEditorSceneViewHandler
    {
        /// <summary>
        /// The status bar's hint for the active tool. The keys a user can rebind are read from the bindings
        /// in force (2.0.90; they were typed), and a part whose key is unbound is left out. The mouse and the
        /// fixed keys (F, Ctrl+Scroll, T, Esc) are written as they are.
        /// </summary>
        internal static string ToolHint(MeshEditorSession session)
        {
            // " · key what", or "" while the command has no key.
            string Seg(string id, string what)
            {
                string key = UI.Shortcuts.ShortcutRegistry.KeyText(id);
                return key.Length == 0 ? "" : " · " + key + " " + what;
            }
            string Twice(string id)
            {
                string key = UI.Shortcuts.ShortcutRegistry.KeyText(id);
                return key.Length == 0 ? "" : $" · {key} {key} Mouse/Typed";
            }
            const string sep = " · ";
            string sample = Seg("paint.sampleWeight", "Sample") + Seg("paint.resetTargetWeight", "Target 1");
            switch (session.ActiveTool)
            {
                case EditorTool.BoxSelect:
                    return "LMB Select" + sep + "Shift Add" + sep + "Ctrl Deselect" + sep + "Double-click Loop" + sep + "Ctrl+click Path"
                           + Seg("selection.toggleAll", "All/None");
                case EditorTool.CircleSelect:
                    return "LMB Paint Select" + sep + "Ctrl Deselect" + sep + "F Radius";
                case EditorTool.Move:
                case EditorTool.Rotate:
                case EditorTool.Scale:
                {
                    string id = session.ActiveTool == EditorTool.Move ? "transform.move"
                              : session.ActiveTool == EditorTool.Rotate ? "transform.rotate" : "transform.scale";
                    return session.Proportional.Enabled
                        ? "Drag Transform" + Twice(id) + sep + "F Prop. Radius" + sep + "Ctrl+Scroll Radius"
                        : "Drag Transform" + Twice(id) + sep + "Click Pick" + sep + "Shift Add" + sep + "Ctrl Deselect" + sep + "Double-click Loop";
                }
                case EditorTool.SculptGrab:
                case EditorTool.SculptElasticGrab:
                    return "LMB Sculpt" + sep + "Ctrl+LMB Push/Pull" + sep + "F Radius" + sep + "Shift+F Strength";
                case EditorTool.SculptSmooth:
                case EditorTool.SculptErase:
                case EditorTool.SculptBlendshapeErase:
                    return "LMB Sculpt" + sep + "F Radius" + sep + "Shift+F Strength";
                case EditorTool.WeightPaintDraw:
                    return "LMB Paint" + sep + "Ctrl+LMB Subtract" + sep + "F Radius" + sep + "Shift+F Strength" + sep + "Ctrl+F Target" + sample;
                case EditorTool.WeightPaintSmooth:
                    return "LMB Smooth" + sep + "Shift+LMB Smooth All" + sep + "Ctrl Erase" + sep + "F Radius" + sep + "Shift+F Strength";
                case EditorTool.WeightPaintAverage:
                    return "LMB Average" + sep + "Shift+LMB Average All" + sep + "Ctrl Erase" + sep + "F Radius" + sep + "Shift+F Strength";
                case EditorTool.WeightPaintSmoothAll:
                    return "LMB Smooth All Groups" + sep + "Ctrl Erase" + sep + "F Radius";
                case EditorTool.WeightPaintRestore:
                    return (session.VertexGroups?.ActiveGroup?.Type == VertexGroupType.Bone
                               ? "LMB Restore All Bones" + sep + "Shift+LMB Painted Group Only"
                               : "LMB Restore" + sep + "Shift+LMB Restore All Bones")
                           + sep + "F Radius" + sep + "Shift+F Strength";
                case EditorTool.WeightGradientFill:
                    return "LMB Drag Screen Gradient" + sep + "Ctrl+LMB Subtract" + sep + "Shift+F Strength" + sep + "Ctrl+F Target" + sample;
                case EditorTool.WeightLineFill:
                    return "LMB Place" + sep + "Shift+LMB Add" + sep + "Scroll/F Radius" + sep + "Shift+F Strength" + sep + "Ctrl+F Target" + sep + "Ctrl+LMB Subtract"
                           + sample + sep + "T Soft Tips" + sep + "Esc Clear";
                case EditorTool.WeightFloodFill:
                    return "LMB Fill Island" + sep + "Shift+LMB Fill All" + sep + "Ctrl+LMB Subtract" + sep + "Shift+F Strength" + sep + "Ctrl+F Target" + sample;
                default:
                    return "";
            }
        }

        static void DrawStatusBar(MeshEditorSession session, SceneView sceneView)
        {
            Handles.BeginGUI();

            // ── Style initialization (once) ──
            if (_whiteMiniStyle == null)
            {
                _whiteMiniStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    normal = { textColor = new Color(0.95f, 0.95f, 0.95f, 1f) },
                    richText = true
                };
            }

            // ── Auto-show welcome panel on first session ──
            // Pref key is versioned so bumping `_welcomePrefKey` forces the welcome
            // card to show once per user after a UI refresh. Bump when the welcome
            // content changes materially.
            if (!_welcomeChecked)
            {
                _welcomeChecked = true;
                if (!EditorPrefs.GetBool(_welcomePrefKey, false))
                {
                    _shortcutPanelAnchor = ShortcutPanelAnchor.Center;
                    _showShortcutPanel = true;
                    _panelScrollPos = Vector2.zero;
                    EditorPrefs.SetBool(_welcomePrefKey, true);
                }
            }

            // Tool display name
            string toolName;
            switch (session.ActiveTool)
            {
                case EditorTool.BoxSelect:       toolName = "Box Select"; break;
                case EditorTool.CircleSelect:    toolName = "Circle Select"; break;
                case EditorTool.Move:            toolName = "Move"; break;
                case EditorTool.Rotate:          toolName = "Rotate"; break;
                case EditorTool.Scale:           toolName = "Scale"; break;
                case EditorTool.SculptGrab:      toolName = "Grab"; break;
                case EditorTool.SculptElasticGrab: toolName = "Elastic Grab"; break;
                case EditorTool.SculptSmooth:    toolName = "Shape Smooth"; break;
                case EditorTool.SculptErase:     toolName = "Undo Brush"; break;
                case EditorTool.SculptBlendshapeErase: toolName = "Shape Erase"; break;
                case EditorTool.WeightPaintDraw: toolName = "Paint Draw"; break;
                case EditorTool.WeightPaintSmooth: toolName = "Paint Smooth"; break;
                case EditorTool.WeightPaintAverage: toolName = "Paint Average"; break;
                case EditorTool.WeightPaintRestore: toolName = "Paint Restore"; break;
                case EditorTool.WeightPaintSmoothAll: toolName = "Paint Smooth (All)"; break;
                case EditorTool.WeightGradientFill: toolName = "Gradient Fill"; break;
                case EditorTool.WeightLineFill: toolName = "Line Fill"; break;
                case EditorTool.WeightFloodFill: toolName = "Flood Fill"; break;
                default: toolName = ""; break;
            }

            // Tool-specific help text (shortened for bottom bar).
            // Conventions for the restyle pass:
            //   • use middle-dot " · " as a lighter separator than " | "
            //   • prefer compact words ("Radius" not "Prop. Radius") — the tool
            //     pill already provides the context
            //   • Line Fill gets the most aggressive abbreviation since it has
            //     the largest hint set
            string toolHelp = ToolHint(session);

            // ── Bottom status bar (tool info left, state info right) ──
            // Restyled: layered background (outer border line + inner fill + subtle
            // top highlight), amber accent dot before tool name, middle-dot separators.
            float barHeight = 24;
            Rect barRect = new Rect(0, sceneView.position.height - barHeight - 25, sceneView.position.width, barHeight);

            // Outer 1px top border line (lighter) — visual separation from scene
            EditorGUI.DrawRect(new Rect(barRect.x, barRect.y - 1, barRect.width, 1),
                new Color(0.28f, 0.22f, 0.10f, 0.6f));
            // Main fill — slightly richer black with a hint of warmth to echo the amber accent
            EditorGUI.DrawRect(barRect, new Color(0.05f, 0.05f, 0.07f, 0.78f));
            // Inner 1px top highlight — creates a subtle "edge" without textures
            EditorGUI.DrawRect(new Rect(barRect.x, barRect.y, barRect.width, 1),
                new Color(1f, 1f, 1f, 0.04f));

            // Override left status while a modal transform is active
            string leftStatus;
            if (_modal.Active)
            {
                string axisHex = _modal.AxisLock == ModalAxisLock.None
                    ? "#d4b84a"
                    : ColorToHex(ModalTransformState.AxisColor(_modal.AxisLock));
                string modeName = _modal.ModeName;
                string modalText = _modal.BuildStatusText();
                leftStatus = $"  <color={axisHex}>\u25CF</color>  <color={axisHex}><b>{modeName}</b></color>   {modalText}    <color=#8a8a8a>{_modal.HintText}</color>";
            }
            else
            {
                // Amber accent dot + pill-style tool name (color block) + hint text
                leftStatus = $"  <color=#d4b84a>\u25CF</color>  <color=#d4b84a><b>{toolName}</b></color>   <color=#cccccc>{toolHelp}</color>";
                if (IsSculptTool(session.ActiveTool))
                {
                    var brush = session.SculptBrush;
                    string brushInfo = string.Empty;
                    if (SupportsBrushRadiusAdjust(session.ActiveTool))
                        brushInfo = $"r={brush.Radius:F2}";
                    if (SupportsBrushStrengthAdjust(session.ActiveTool))
                        brushInfo = string.IsNullOrEmpty(brushInfo)
                            ? $"str={brush.Strength:F2}"
                            : $"{brushInfo} str={brush.Strength:F2}";
                    if (SupportsBrushTargetAdjust(session.ActiveTool))
                        brushInfo = string.IsNullOrEmpty(brushInfo)
                            ? $"target={brush.TargetWeight:F2}"
                            : $"{brushInfo} target={brush.TargetWeight:F2}";

                    if (!string.IsNullOrEmpty(brushInfo))
                        leftStatus += $"     <color=#9a9a9a>Brush:</color> {brushInfo}";
                    if (brush.ConnectedOnly && SupportsBrushRadiusAdjust(session.ActiveTool))
                        leftStatus += " <color=#a88a3a>Connected</color>";

                }
            }
            GUI.Label(barRect, leftStatus, _whiteMiniStyle);
            float countsWidth = DrawBarCounts(session, barRect);
            if (!_modal.Active) DrawBarMessage(barRect, _whiteMiniStyle.CalcSize(new GUIContent(leftStatus)).x, countsWidth);

            // The bar: the tool's hint at the left; the counts at the right end (DrawBarCounts), a
            // selection's result just left of them. The notices (asymmetry, layered shapes, guessed
            // quads, hidden faces) stack centred above the bar (NoticeX); the bottom left is the
            // Adjust Last Operation panel's (2.0.66).

            // ── The Help pill (always visible): the scene pills' neutral colours, blue while the panel is open ──
            // The click is handled early (before tool dispatch) so tools don't steal it; here it is only drawn.
            DrawHelpPill(HelpButtonRect(sceneView));

            // Weight info overlay (bottom-right, when single vertex selected)
            if (session.ShowWeightInfo)
                DrawWeightInfoOverlay(session, sceneView, barRect);

            // Asymmetry warning (bottom-left, above status bar) — only when a symmetry
            // axis is active AND the map already built shows unmatched vertices.
            // We never force a build here; if the user hasn't interacted with symmetry
            // yet, the overlay stays hidden.
            DrawAsymmetryWarning(session, sceneView, barRect);

            // Mask toolbar pill (dropdown + invert) — bottom-RIGHT, in the Help
            // button's row. The weight-value overlay now sits above the Help
            // button so there is no longer a collision with this pill.
            if (IsMaskRelevantTool(session.ActiveTool))
                DrawToolMaskPill(session, barRect);

            // Layered-shapes warning (bottom-left, stacked above the asymmetry pill).
            // Tells the user that other shapes are being composited on top of the
            // active one — a common surprise when sculpt brushes appear to do
            // nothing in regions that look bumpy because the bumps come from
            // layered shapes rather than the active one.
            DrawLayeredShapesWarning(session, barRect);

            // Guessed-faces tip (bottom-left, stacked above the layered-shapes pill): the faces of a
            // mesh with no polygon record and no FBX are guessed quads (Docs/29), with Use Triangles.
            DrawGuessedFacesTip(session, barRect);

            // Hidden-elements pill (bottom-left, stacked above the tips): what is hidden, and Reveal (Docs/30).
            DrawHiddenPill(session, barRect);

            // The keys pressed (2.0.102): above the Help pill's row and every notice there, so it moves none of them;
            // centred as the notices are, moved only as far as needed to clear Adjust Last Operation (bottom left) and the
            // weight panel (bottom right) when they are shown.
            if (KeyDisplay.Any && !(_showShortcutPanel && _shortcutPanelAnchor == ShortcutPanelAnchor.Center))
            {
                float left = barRect.x + 8f, right = barRect.xMax - 8f;
                if (sceneView.TryGetOverlay("bmesh-adjust-last", out UnityEditor.Overlays.Overlay adjust) && adjust.displayed && !adjust.collapsed)
                    left += 240f;   // its 230 px, docked at the bottom of the left column
                if (session.ShowWeightInfo) right -= 270f;   // the weight panel, 260 px, above the Help pill
                if (_showShortcutPanel && _panelRect.width > 0f) right = Mathf.Min(right, _panelRect.x - 8f);   // the help panel, docked right
                KeyDisplay.Draw(Mathf.Min(NoticesTop(barRect), HelpButtonRect(sceneView).y), barRect.x, barRect.xMax, left, right, 60f,
                    KeyDisplay.ShownFor(sceneView.position.height));
            }


            // Shortcut / welcome panel
            if (_showShortcutPanel)
                DrawShortcutPanel(sceneView);
            else
                _customizeBtnRect = Rect.zero;

            Handles.EndGUI();
        }

        // ────────────────────────────────────────────────
        // Hidden Elements Pill (Docs/30)
        // ────────────────────────────────────────────────

        /// <summary>The guessed-faces tip's top, or NaN when it is not drawn (the hidden pill stacks above it).</summary>
        static float _guessPillTopY = float.NaN;

        /// <summary>The pill's Reveal button, for the early click test.</summary>
        internal static Rect RevealButtonRect = Rect.zero;

        static GUIStyle _hiddenPillStyle;

        /// <summary>
        /// While anything is hidden (H, Shift+H): how much, and Reveal, so hidden geometry is never
        /// forgotten. Neutral colours: nothing is wrong, it is a view state.
        /// </summary>
        /// <summary>The hidden pill's top, or NaN when it is not drawn (the keys pressed stack above it).</summary>
        static float _hiddenPillTopY = float.NaN;

        /// <summary>The top of the notices stacked above the bar (asymmetry, layered shapes, guessed quads, hidden), or the bar's top.</summary>
        static float NoticesTop(Rect barRect)
        {
            float top = barRect.y;
            foreach (float y in new[] { _asymPillTopY, _layeredPillTopY, _guessPillTopY, _hiddenPillTopY })
                if (!float.IsNaN(y)) top = Mathf.Min(top, y);
            return top;
        }

        static void DrawHiddenPill(MeshEditorSession session, Rect barRect)
        {
            RevealButtonRect = Rect.zero;
            _hiddenPillTopY = float.NaN;
            BaviGeometry.MeshEditor.Core.HiddenElements hidden = session.Hidden;
            if (hidden == null || !hidden.Any) return;
            if (_hiddenPillStyle == null)
            {
                _hiddenPillStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    normal = { textColor = new Color(0.86f, 0.86f, 0.90f, 1f) },
                    fontStyle = FontStyle.Bold,
                    fontSize = 11,
                    alignment = TextAnchor.MiddleLeft,
                    padding = new RectOffset(10, 6, 2, 2),
                };
            }
            string faces = hidden.HiddenFaceCount == 1 ? "1 face" : $"{hidden.HiddenFaceCount:N0} faces";
            string label = hidden.Isolating
                ? $"\u25C7 Isolated \u2014 {faces} hidden, other objects too"
                : $"\u25C7 {faces} hidden";
            string revealKey = UI.Shortcuts.ShortcutRegistry.KeyText("display.reveal");
            string btnLabel = "Reveal" + UI.Shortcuts.ShortcutRegistry.Paren("display.reveal");
            Vector2 labelSize = _hiddenPillStyle.CalcSize(new GUIContent(label));
            Vector2 btnSize = EditorStyles.miniButton.CalcSize(new GUIContent(btnLabel));
            float btnW = Mathf.Max(btnSize.x + 8f, 48f);
            float pillH = 20f;
            float pillW = labelSize.x + 8f + btnW + 8f;
            float lowerLaneTopY = float.IsNaN(_asymPillTopY) ? (barRect.y - pillH - 6f) : _asymPillTopY;
            float belowTopY = !float.IsNaN(_guessPillTopY) ? _guessPillTopY : !float.IsNaN(_layeredPillTopY) ? _layeredPillTopY : lowerLaneTopY;
            Rect pillRect = new Rect(NoticeX(barRect, pillW), belowTopY - pillH - 4f, pillW, pillH);
            _hiddenPillTopY = pillRect.y;

            EditorGUI.DrawRect(new Rect(pillRect.x - 1, pillRect.y - 1, pillRect.width + 2, pillRect.height + 2),
                new Color(0.26f, 0.26f, 0.32f, 0.95f));
            EditorGUI.DrawRect(pillRect, new Color(0.08f, 0.08f, 0.11f, 0.92f));
            Rect labelRect = new Rect(pillRect.x, pillRect.y, labelSize.x + 8f, pillRect.height);
            GUI.Label(labelRect, new GUIContent(label, $"{hidden.HiddenFaceCount:N0} faces and {hidden.HiddenVertexCount:N0} vertices are hidden: not drawn, not selectable, not moved. " +
                (revealKey.Length > 0 ? revealKey : "Reveal") + " shows them again, selected."), _hiddenPillStyle);
            Rect btnRect = new Rect(labelRect.xMax, pillRect.y + 2f, btnW, 16f);
            RevealButtonRect = btnRect;
            if (GUI.Button(btnRect, btnLabel, EditorStyles.miniButton)) session.ReportSelectStatus(session.Reveal() + ".");

            Event evt = Event.current;
            if (evt.type == EventType.MouseDown && pillRect.Contains(evt.mousePosition) && !btnRect.Contains(evt.mousePosition))
                evt.Use();
        }

        // ────────────────────────────────────────────────
        // The bar's message (a selection's result, 2.0.48)
        // ────────────────────────────────────────────────

        const double BarMessageSeconds = 4.0, BarWarningSeconds = 10.0;
        static string _barMessage;
        static bool _barMessageWarning;
        static double _barMessageUntil;
        static GUIStyle _barMessageStyle;
        static readonly Color BarMessageGray = new Color(0.78f, 0.78f, 0.78f, 1f);
        // The bar is dark in both skins: the dark skin's warning color.
        static readonly Color BarWarningColor = new Color(0.96f, 0.76f, 0.30f, 1f);

        /// <summary>Show <paramref name="text"/> at the right of the status bar for a few seconds; a warning in its color, for longer.</summary>
        internal static void ShowBarMessage(string text, bool warning = false)
        {
            _barMessage = text;
            _barMessageWarning = warning;
            _barMessageUntil = EditorApplication.timeSinceStartup + (warning ? BarWarningSeconds : BarMessageSeconds);
            EditorApplication.update -= ClearBarMessageWhenDue;
            EditorApplication.update += ClearBarMessageWhenDue;
            SceneView.RepaintAll();
        }

        static void ClearBarMessageWhenDue()
        {
            if (EditorApplication.timeSinceStartup < _barMessageUntil) return;
            _barMessage = null;
            EditorApplication.update -= ClearBarMessageWhenDue;
            SceneView.RepaintAll();
        }

        /// <summary>The message, right-aligned in the bar left of the counts, cut short (whole text as tooltip) where the tool's hint needs the room.</summary>
        static void DrawBarMessage(Rect barRect, float leftWidth, float rightWidth)
        {
            if (string.IsNullOrEmpty(_barMessage)) return;
            if (_barMessageStyle == null)
            {
                _barMessageStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    normal = { textColor = BarMessageGray },
                    alignment = TextAnchor.MiddleRight,
                    padding = new RectOffset(4, 10, 0, 0),
                    clipping = TextClipping.Clip
                };
            }
            _barMessageStyle.normal.textColor = _barMessageWarning ? BarWarningColor : BarMessageGray;
            _barMessageStyle.fontStyle = _barMessageWarning ? FontStyle.Bold : FontStyle.Normal;
            float room = barRect.width - leftWidth - rightWidth - 24f;
            if (room < 80f) return;
            string shown = _barMessage;
            if (_barMessageStyle.CalcSize(new GUIContent(shown)).x > room)
            {
                int keep = shown.Length;
                while (keep > 8 && _barMessageStyle.CalcSize(new GUIContent(shown.Substring(0, keep) + "\u2026")).x > room) keep -= 4;
                shown = shown.Substring(0, keep).TrimEnd() + "\u2026";
            }
            Rect rect = new Rect(barRect.xMax - rightWidth - room, barRect.y, room, barRect.height);
            GUI.Label(rect, new GUIContent(shown, _barMessage), _barMessageStyle);
        }

        // ────────────────────────────────────────────────
        // Tool Mask Toolbar Pill
        // ────────────────────────────────────────────────

        static GUIStyle _maskPillDropdownStyle;
        static GUIStyle _maskPillInvertStyle;

        // The bottom-right row: the Help button at the right end, the Mask pill (dropdown and Inv) left of it.
        const float HelpButtonWidth = 54f, HelpButtonMargin = 6f, MaskInvertWidth = 32f, MaskDropdownWidth = 140f, MaskGap = 4f;

        /// <summary>
        /// The left edge of the bottom-right row as this repaint draws it: the Mask pill's while the tool has
        /// one, else the Help button's. The symmetry pill, in the same row, stays left of it (2.0.85).
        /// </summary>
        static float BottomRightRowLeft(MeshEditorSession session, Rect barRect)
        {
            float help = barRect.xMax - HelpButtonWidth - HelpButtonMargin;
            return IsMaskRelevantTool(session.ActiveTool) ? help - MaskGap - MaskInvertWidth - MaskGap - MaskDropdownWidth : help;
        }

        static bool IsMaskRelevantTool(EditorTool tool)
        {
            return tool == EditorTool.Move
                || tool == EditorTool.Rotate
                || tool == EditorTool.Scale
                || tool == EditorTool.SculptGrab
                || tool == EditorTool.SculptElasticGrab
                || tool == EditorTool.SculptSmooth
                || tool == EditorTool.SculptErase
                || tool == EditorTool.SculptBlendshapeErase;
        }

        static void DrawToolMaskPill(MeshEditorSession session, Rect barRect)
        {
            if (_maskPillDropdownStyle == null)
            {
                _maskPillDropdownStyle = new GUIStyle(EditorStyles.miniButton)
                {
                    fontSize = 11,
                    alignment = TextAnchor.MiddleLeft,
                    fixedHeight = 20,
                    padding = new RectOffset(6, 18, 2, 2)
                };
                _maskPillInvertStyle = new GUIStyle(EditorStyles.miniButton)
                {
                    fontSize = 11,
                    fontStyle = FontStyle.Bold,
                    fixedHeight = 20,
                    padding = new RectOffset(6, 6, 2, 2)
                };
            }

            var groups = session.VertexGroups;
            var masks = new List<int>();
            if (groups != null)
            {
                for (int i = 0; i < groups.Groups.Count; i++)
                {
                    var g = groups.Groups[i];
                    if (g != null && g.Type == VertexGroupType.Mask)
                        masks.Add(i);
                }
            }

            float pillH = 20;
            // Bottom-RIGHT, same row as the Help button (barRect.y - 20 - 4).
            // Anchored to the left of the Help button so the two read as one row.
            // Help button geometry (from OnSceneGUI): xMax - 54 - 6, width 54.
            float helpBtnX = barRect.xMax - HelpButtonWidth - HelpButtonMargin;
            float pillY = barRect.y - pillH - 4f;
            float invertW = MaskInvertWidth;
            float dropdownW = MaskDropdownWidth;
            float gap = MaskGap;

            // Right-anchored: invert sits just left of the Help button, dropdown left of invert.
            Rect invertRect = new Rect(helpBtnX - gap - invertW, pillY, invertW, pillH);
            Rect dropdownRect = new Rect(invertRect.x - gap - dropdownW, pillY, dropdownW, pillH);

            // Dropdown label
            string label;
            bool blocked = session.ToolMaskIndex == MeshEditorSession.BlockedMaskIndex;
            if (blocked)
            {
                // One list chose a mask this mesh does not have: it is not sculpted (Docs/50). Before "(no masks)",
                // and never grayed, so (none) can always undo it.
                label = "Mask: not on this mesh";
            }
            else if (masks.Count == 0)
            {
                label = "Mask: (no masks)";
            }
            else if (session.ToolMaskIndex < 0 || !masks.Contains(session.ToolMaskIndex))
            {
                label = "Mask: (none)";
            }
            else
            {
                string name = groups.Groups[session.ToolMaskIndex].Name;
                if (string.IsNullOrEmpty(name)) name = $"Mask {session.ToolMaskIndex}";
                label = $"Mask: {name}";
            }

            // Disable interaction when there are no masks (still draws as a dim hint).
            using (new EditorGUI.DisabledScope(masks.Count == 0 && !blocked))
            {
                if (GUI.Button(dropdownRect, label, _maskPillDropdownStyle))
                {
                    var menu = new GenericMenu();
                    // One list chooses the tool mask for every mesh (Docs/50), so (none) clears it on every mesh.
                    menu.AddItem(new GUIContent("(none)"), session.ToolMaskIndex < 0,
                        () => { if (session.UsesOneGroupList) session.ClearToolMasks(); else session.ToolMaskIndex = -1; });
                    foreach (int idx in masks)
                    {
                        int capturedIdx = idx;
                        string name = groups.Groups[idx].Name;
                        if (string.IsNullOrEmpty(name)) name = $"Mask {idx}";
                        menu.AddItem(new GUIContent(name), session.ToolMaskIndex == idx,
                            () => { session.ToolMaskIndex = capturedIdx; });
                    }
                    menu.DropDown(dropdownRect);
                }

                Color prev = GUI.backgroundColor;
                if (session.ToolMaskInvert)
                    GUI.backgroundColor = new Color(0.9f, 0.75f, 0.3f, 1f);
                if (GUI.Button(invertRect, "Inv", _maskPillInvertStyle))
                    session.ToolMaskInvert = !session.ToolMaskInvert;
                GUI.backgroundColor = prev;
            }

            // No _asymPillTopY claim — that's the left-lane channel for stacking
            // the layered-shapes warning. This pill is bottom-right, in the Help
            // button's row, and must not affect left-lane stacking.
        }

        // ────────────────────────────────────────────────
        // Symmetry Pill (the asymmetry warning, the pose note, the pose record)
        // ────────────────────────────────────────────────

        static GUIStyle _asymWarnStyle;
        static GUIStyle _asymBtnStyle;
        static GUIStyle _poseNoteStyle;
        static GUIStyle _poseBtnStyle;
        static GUIStyle _asymWarnStyleNext;
        static GUIStyle _poseNoteStyleNext;

        // Top-Y of the asymmetry pill from the most recent draw, used by the
        // layered-shapes pill to stack above without overlapping. NaN when the
        // asymmetry pill was not drawn this frame.
        static float _asymPillTopY = float.NaN;
        // The pill's buttons from the most recent DrawAsymmetryWarning pass: View/Hide, Pose and
        // Restore. Read by OnSceneGUI's early hit-test so a click works even when tool dispatch or
        // proportional-radius adjust would otherwise eat it. Zero when the button is not drawn.
        static Rect _asymViewBtnRect = Rect.zero;
        static Rect _asymPoseBtnRect = Rect.zero;
        static Rect _asymRestoreBtnRect = Rect.zero;

        /// <summary>
        /// What the symmetry pill says and which buttons it offers (2.0.85), decided apart from the
        /// drawing so a test can ask. The pill is amber while something is wrong to see (unmatched
        /// points, a pose that is not mirrored) and neutral when it only says that Symmetry ▸ Pose
        /// changed the pose: that is a state, not a fault.
        ///
        /// | Shown | Button | When |
        /// |---|---|---|
        /// | "⚠ Asymmetric: N unmatched" | View / Hide (Show Unmatched Points) | Some points of a live plane have no exact mirror partner |
        /// | "Pose not mirrored" | Pose (the Symmetry ▸ Pose items) | The drawn pose is not mirror-symmetric (MeshEditorSession.PoseNotMirrored) |
        /// | "Pose changed" | Restore (Restore Pose) | Symmetry ▸ Pose has moved bones that can be put back; beside "Pose not mirrored" only the button |
        /// </summary>
        internal readonly struct SymmetryPill
        {
            internal readonly int Unmatched;
            internal readonly bool PoseNotMirrored;
            internal readonly bool PoseRecorded;

            internal SymmetryPill(int unmatched, bool poseNotMirrored, bool poseRecorded)
            {
                Unmatched = unmatched;
                PoseNotMirrored = poseNotMirrored;
                PoseRecorded = poseRecorded;
            }

            internal bool Shown => Unmatched > 0 || PoseNotMirrored || PoseRecorded;
            internal bool OffersView => Unmatched > 0;
            internal bool OffersPose => PoseNotMirrored;
            internal bool OffersRestore => PoseRecorded;
            internal bool Warning => Unmatched > 0 || PoseNotMirrored;
            /// <summary>"Pose changed" in words: only when "Pose not mirrored" does not already stand before Restore.</summary>
            internal bool SaysPoseChanged => PoseRecorded && !PoseNotMirrored;

            /// <summary>
            /// The pill's text segments in order, each followed by its buttons when drawn; <paramref name="tail"/>
            /// ends the unmatched one. <paramref name="compact"/> drops "Asymmetric:" where the full pill would run
            /// under the Mask pill (a narrow Scene view); the tooltip still says it.
            /// </summary>
            internal string[] Segments(string tail, bool compact = false)
            {
                var parts = new List<string>(3);
                if (Unmatched > 0) parts.Add(compact ? $"⚠ {Unmatched} unmatched{tail}" : $"⚠ Asymmetric: {Unmatched} unmatched{tail}");
                if (PoseNotMirrored) parts.Add((parts.Count > 0 ? "· " : "⚠ ") + "Pose not mirrored");
                if (SaysPoseChanged) parts.Add((parts.Count > 0 ? "· " : "◇ ") + "Pose changed");
                return parts.ToArray();
            }

            internal static SymmetryPill Of(MeshEditorSession session, out string poseDetail)
            {
                int unmatched = 0;
                for (int axis = 0; axis < 3; axis++)
                {
                    bool on = axis == 0 ? session.SymmetryXEnabled : axis == 1 ? session.SymmetryYEnabled : session.SymmetryZEnabled;
                    if (!on) continue;
                    SymmetryMap map = axis == 0 ? session.SymmetryX : axis == 1 ? session.SymmetryY : session.SymmetryZ;
                    if (map == null || !map.IsBuilt) continue;
                    unmatched += map.UnmatchedCount;
                }
                // The pose note (2.0.80, MeshEditorSession.PoseNote.cs): a pose that is not mirror-symmetric
                // shows a mirrored edit unmirrored. Said while it is true, even on a mesh that pairs whole.
                bool poseNote = session.PoseNotMirrored(out poseDetail);
                return new SymmetryPill(unmatched, poseNote, MeshEditorSession.CanRestorePose);
            }
        }

        /// <summary>
        /// The symmetry pill above the status bar: "⚠ Asymmetric: N unmatched" with View, "Pose not
        /// mirrored" with Pose (2.0.85: the Symmetry ▸ Pose items as a menu at the button), and, while
        /// Symmetry ▸ Pose has moved bones, Restore (2.0.85). See <see cref="SymmetryPill"/>. Short:
        /// the whole story of each part is its tooltip (the long form ran under the Mask pill, 2.0.76).
        ///
        /// WHAT IT COSTS. It cannot BUILD a map — an axis that is switched off has none and the
        /// property answers null — but for an axis that IS on it can rebuild one whose pairing the
        /// last edit broke, and that is deliberate: this pill runs on every repaint, so it is usually
        /// the thing that lands the rebuild on the first frame after a stroke, which is where manual
        /// check 8 tells the owner to expect it.
        /// </summary>
        /// <returns>The right edge X of the drawn pill, or the left margin (8f) when nothing is drawn.</returns>
        static float DrawAsymmetryWarning(MeshEditorSession session, SceneView sceneView, Rect barRect)
        {
            _asymViewBtnRect = _asymPoseBtnRect = _asymRestoreBtnRect = Rect.zero;
            SymmetryPill pill = SymmetryPill.Of(session, out string poseDetail);
            if (!pill.Shown)
            {
                _asymPillTopY = float.NaN;
                return 8f;
            }

            EnsureSymmetryPillStyles();
            GUIStyle textStyle = pill.Warning ? _asymWarnStyle : _poseNoteStyle;
            GUIStyle btnStyle = pill.Warning ? _asymBtnStyle : _poseBtnStyle;

            string tail = "", unmatchedTip = "";
            if (pill.Unmatched > 0)
            {
                tail = UnmatchedFollow(session, out string detail);
                unmatchedTip = $"{pill.Unmatched} vertices have no exact mirror partner. {detail} View colors them.";
            }
            string poseTip = "The pose is asymmetric, so mirrored edits save symmetrically " +
                             "to the mesh even if the posed preview looks uneven. Turn off " +
                             "View ▸ Skinned Display to preview the bind pose, or use Pose " +
                             "(Symmetry ▸ Pose) to mirror the pose or spread the legs.\n\n" + poseDetail;
            const string changedTip = "Symmetry ▸ Pose has moved bones on the avatar as an editing aid. " +
                                      "Restore puts those bones back as they were; leaving edit mode does too.";

            // The parts in order: each text, then its buttons.
            bool mirrorOn = session.ShowMirrorDebug && session.MirrorDebugMode == UnmatchedView;
            var view = new GUIContent(mirrorOn ? "Hide" : "View", mirrorOn ? "Stop coloring the unmatched points." : "Color the unmatched points (Symmetry ▸ Diagnostics ▸ Show Unmatched Points" +
                (UI.Shortcuts.ShortcutRegistry.KeyText("symmetry.showUnmatched") is string mKey && mKey.Length > 0 ? ", " + mKey : "") + ").");
            var pose = new GUIContent("Pose", "Symmetry ▸ Pose: mirror one side's pose onto the other, or spread the legs, so a mirrored edit also looks mirrored.");
            var restore = new GUIContent("Restore", "Put back every bone Symmetry ▸ Pose moved, exactly as it was (Symmetry ▸ Pose ▸ Restore Pose).");
            List<(GUIContent content, int button)> Parts(bool compact)   // button: 0 text, 1 View, 2 Pose, 3 Restore
            {
                string[] segments = pill.Segments(tail, compact);
                var parts = new List<(GUIContent content, int button)>();
                int s = 0;
                if (pill.Unmatched > 0) { parts.Add((new GUIContent(segments[s++], unmatchedTip), 0)); parts.Add((view, 1)); }
                if (pill.PoseNotMirrored)
                {
                    parts.Add((new GUIContent(segments[s++], poseTip), 0));
                    parts.Add((pose, 2));
                    if (pill.OffersRestore) parts.Add((restore, 3));
                }
                else if (pill.SaysPoseChanged) { parts.Add((new GUIContent(segments[s++], changedTip), 0)); parts.Add((restore, 3)); }
                return parts;
            }

            // A text after a button starts with "· ", so it needs less room on its left than the first.
            const float gap = 4f;
            GUIStyle nextStyle = pill.Warning ? _asymWarnStyleNext : _poseNoteStyleNext;
            float Width((GUIContent content, int button) item, bool first)
                => item.button == 0 ? (first ? textStyle : nextStyle).CalcSize(item.content).x
                                    : Mathf.Max(btnStyle.CalcSize(item.content).x + 8f, 40f) + gap;
            float WidthOf(List<(GUIContent content, int button)> parts)
            {
                float sum = 4f;
                for (int i = 0; i < parts.Count; i++) sum += Width(parts[i], i == 0);
                return sum;
            }

            // Centred, but never under the bottom-right row (the Mask pill and Help; it clipped there in 2.0.76):
            // where the centred pill would reach it, the short form, moved left as far as it must.
            List<(GUIContent content, int button)> items = Parts(compact: false);
            float pillW = WidthOf(items);
            float pillX = NoticeX(barRect, pillW);
            float right = BottomRightRowLeft(session, barRect) - 8f;
            if (pillX + pillW > right)
            {
                items = Parts(compact: true);
                pillW = WidthOf(items);
                pillX = Mathf.Max(barRect.x + 8f, Mathf.Min(NoticeX(barRect, pillW), right - pillW));
            }

            float pillH = 20f;
            float pillY = barRect.y - pillH - 6f;
            Rect pillRect = new Rect(pillX, pillY, pillW, pillH);
            _asymPillTopY = pillY;

            // Amber-tinted while something is wrong to see; the hidden pill's neutral colours when it only
            // says that the pose was changed. 1px border.
            EditorGUI.DrawRect(new Rect(pillRect.x - 1, pillRect.y - 1, pillRect.width + 2, pillRect.height + 2),
                pill.Warning ? new Color(0.35f, 0.22f, 0.05f, 0.95f) : new Color(0.26f, 0.26f, 0.32f, 0.95f));
            EditorGUI.DrawRect(pillRect, pill.Warning ? new Color(0.18f, 0.12f, 0.03f, 0.92f) : new Color(0.08f, 0.08f, 0.11f, 0.92f));

            float x = pillRect.x;
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                float w = Width(item, i == 0);
                if (item.button == 0)
                {
                    GUI.Label(new Rect(x, pillRect.y, w, pillRect.height), item.content, i == 0 ? textStyle : nextStyle);
                    x += w;
                    continue;
                }
                Rect btnRect = new Rect(x, pillRect.y + 2f, w - gap, 16f);
                x += w;
                if (item.button == 1) _asymViewBtnRect = btnRect;
                else if (item.button == 2) _asymPoseBtnRect = btnRect;
                else _asymRestoreBtnRect = btnRect;
                if (!GUI.Button(btnRect, item.content, btnStyle)) continue;
                if (item.button == 1) PressSymmetryPillView(session);
                else if (item.button == 2) PressSymmetryPillPose(btnRect);
                else PressSymmetryPillRestore(session);
            }

            // Consume any other clicks inside the pill so they don't fall through to tools.
            Event evt = Event.current;
            if (evt.type == EventType.MouseDown && pillRect.Contains(evt.mousePosition)
                && !_asymViewBtnRect.Contains(evt.mousePosition) && !_asymPoseBtnRect.Contains(evt.mousePosition)
                && !_asymRestoreBtnRect.Contains(evt.mousePosition))
                evt.Use();

            return pillRect.xMax;
        }

        static void EnsureSymmetryPillStyles()
        {
            if (_asymWarnStyle == null)
            {
                _asymWarnStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    normal = { textColor = new Color(1f, 0.85f, 0.35f, 1f) },
                    fontStyle = FontStyle.Bold,
                    fontSize = 11,
                    alignment = TextAnchor.MiddleLeft,
                    padding = new RectOffset(10, 6, 2, 2),
                    richText = true
                };
            }
            if (_asymBtnStyle == null)
            {
                _asymBtnStyle = new GUIStyle(EditorStyles.miniButton)
                {
                    fontSize = 10,
                    fontStyle = FontStyle.Bold,
                    fixedHeight = 16,
                    padding = new RectOffset(8, 8, 1, 1),
                    margin = new RectOffset(0, 0, 0, 0),
                    normal = { textColor = new Color(1f, 0.92f, 0.55f, 1f) },
                    hover = { textColor = Color.white }
                };
            }
            if (_poseNoteStyle == null)
            {
                // The hidden pill's neutral text: a state, not a warning.
                _poseNoteStyle = new GUIStyle(_asymWarnStyle) { normal = { textColor = new Color(0.86f, 0.86f, 0.90f, 1f) } };
            }
            // A text that follows a button: the button's gap and the "· " already part it.
            if (_asymWarnStyleNext == null) _asymWarnStyleNext = new GUIStyle(_asymWarnStyle) { padding = new RectOffset(2, 6, 2, 2) };
            if (_poseNoteStyleNext == null) _poseNoteStyleNext = new GUIStyle(_poseNoteStyle) { padding = new RectOffset(2, 6, 2, 2) };
            if (_poseBtnStyle == null)
            {
                _poseBtnStyle = new GUIStyle(EditorStyles.miniButton)
                {
                    fontSize = 10,
                    fontStyle = FontStyle.Bold,
                    fixedHeight = 16,
                    padding = new RectOffset(8, 8, 1, 1),
                    margin = new RectOffset(0, 0, 0, 0),
                };
            }
        }

        /// <summary>The pill's View/Hide: Show Unmatched Points on, or the view off.</summary>
        internal static void PressSymmetryPillView(MeshEditorSession session)
        {
            if (session.ShowMirrorDebug && session.MirrorDebugMode == UnmatchedView) session.ShowMirrorDebug = false;
            else
            {
                session.MirrorDebugMode = UnmatchedView;
                session.ShowMirrorDebug = true;
            }
            SceneView.RepaintAll();
        }

        /// <summary>The pill's Pose: the Symmetry ▸ Pose items (MirrorMatchMenu.AddPoseItems) as a menu at the button.</summary>
        static void PressSymmetryPillPose(Rect button)
        {
            var menu = new GenericMenu();
            MirrorMatchMenu.AddPoseItems(menu, "");
            menu.DropDown(button);
        }

        /// <summary>The pill's Restore: Restore Pose, which prints its own Console line.</summary>
        internal static void PressSymmetryPillRestore(MeshEditorSession session)
        {
            session.RestorePose();
            SceneView.RepaintAll();
        }

        /// <summary>
        /// What the mirror does with the unmatched vertices now (Docs/34), summed over the live axes,
        /// as a short tail for the pill. Under Follow Their Mirror Image every one follows (since
        /// 2026-11-29 also those with nothing of their mesh across the plane), so there is no tail;
        /// under Stay Still none of them mirrors.
        /// </summary>
        static string UnmatchedFollow(MeshEditorSession session, out string detail)
        {
            detail = UnmatchedFollowDetail(session);
            return MeshEditorSession.MirrorMatch != MirrorMatch.Spatial ? ", none mirrored" : "";
        }

        /// <summary>The full sentence for the pill's tooltip: how many follow and how many stay still, and why.</summary>
        static string UnmatchedFollowDetail(MeshEditorSession session)
        {
            if (MeshEditorSession.MirrorMatch != MirrorMatch.Spatial)
                return "Under Unpaired Points ▸ Stay Still a mirrored stroke or fill leaves them still.";
            int follow = 0, ownFrame = 0;
            for (int axis = 0; axis < 3; axis++)
            {
                if (!session.IsMirrorAxisActive(axis)) continue;
                session.CountUnpairedFollow(axis, out int f, out int o);
                follow += f;
                ownFrame += o;
            }
            string reach = MirrorMatchMenu.Centimetres(MeshEditorSession.MirrorReach);
            return $"Points without an exact mirror partner. {follow} follow their mirror image, in strokes and in the gradient and line fills. "
                 + $"For {ownFrame} of them nothing of their mesh lies within {reach} of that image, so it is placed from the point itself, exact at rest.";
        }

        // ────────────────────────────────────────────────
        // Layered Shapes Warning Overlay
        // ────────────────────────────────────────────────

        static GUIStyle _layeredWarnStyle;
        static GUIStyle _layeredBtnStyle;

        /// <summary>
        /// Draws a soft blue/cyan "Other shapes are layered" pill in the
        /// bottom-left, stacked above the asymmetry pill (or directly above
        /// the status bar when there is no asymmetry warning). Triggers when
        /// the mixer has any non-active included shape contributing to the
        /// composite, surfacing the otherwise-invisible "your brushes only
        /// edit the active shape" rule.
        /// </summary>
        static void DrawLayeredShapesWarning(MeshEditorSession session, Rect barRect)
        {
            _layeredPillTopY = float.NaN;
            if (session.MixerCompositeCount <= 0) return;

            if (_layeredWarnStyle == null)
            {
                _layeredWarnStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    normal = { textColor = new Color(0.55f, 0.85f, 1.0f, 1f) },
                    fontStyle = FontStyle.Bold,
                    fontSize = 11,
                    alignment = TextAnchor.MiddleLeft,
                    padding = new RectOffset(10, 6, 2, 2),
                    richText = true
                };
            }
            if (_layeredBtnStyle == null)
            {
                _layeredBtnStyle = new GUIStyle(EditorStyles.miniButton)
                {
                    fontSize = 10,
                    fontStyle = FontStyle.Bold,
                    fixedHeight = 16,
                    padding = new RectOffset(8, 8, 1, 1),
                    margin = new RectOffset(0, 0, 0, 0),
                    normal = { textColor = new Color(0.7f, 0.9f, 1f, 1f) },
                    hover = { textColor = Color.white }
                };
            }

            int count = session.MixerCompositeCount;
            string label = count == 1
                ? "\u29BF Other shape is layered \u2014 brushes only edit the active one"
                : $"\u29BF {count} other shapes are layered \u2014 brushes only edit the active one";
            Vector2 labelSize = _layeredWarnStyle.CalcSize(new GUIContent(label));

            string btnLabel = "Blendshapes";
            Vector2 btnSize = _layeredBtnStyle.CalcSize(new GUIContent(btnLabel));
            float btnW = Mathf.Max(btnSize.x + 8f, 48f);

            float pillH = 20f;
            float pillW = labelSize.x + 8f + btnW + 8f;
            float pillX = NoticeX(barRect, pillW);
            // Always stack above the lower lane (asymmetry pill OR geometry V/Sel pill, both
            // share Y = barRect.y - pillH - 6f). Otherwise the layered pill overlaps the
            // geometry pill horizontally when no asymmetry pill is drawn.
            float lowerLaneTopY = float.IsNaN(_asymPillTopY) ? (barRect.y - pillH - 6f) : _asymPillTopY;
            float pillY = lowerLaneTopY - pillH - 4f;
            Rect pillRect = new Rect(pillX, pillY, pillW, pillH);
            _layeredPillTopY = pillY;

            // Soft blue/cyan tint to distinguish from the amber asymmetry pill.
            EditorGUI.DrawRect(new Rect(pillRect.x - 1, pillRect.y - 1, pillRect.width + 2, pillRect.height + 2),
                new Color(0.10f, 0.22f, 0.35f, 0.95f));
            EditorGUI.DrawRect(pillRect, new Color(0.05f, 0.12f, 0.20f, 0.92f));

            Rect labelRect = new Rect(pillRect.x, pillRect.y, labelSize.x + 8f, pillRect.height);
            GUI.Label(labelRect, label, _layeredWarnStyle);

            Rect btnRect = new Rect(labelRect.xMax, pillRect.y + 2f, btnW, 16f);
            if (GUI.Button(btnRect, btnLabel, _layeredBtnStyle))
            {
                MeshEditorWindow.ShowWindowNoFocus();
            }

            // Consume other clicks inside the pill so they don't fall through to tools.
            Event evt = Event.current;
            if (evt.type == EventType.MouseDown && pillRect.Contains(evt.mousePosition) && !btnRect.Contains(evt.mousePosition))
                evt.Use();
        }

        // ────────────────────────────────────────────────
        // Guessed Faces Tip
        // ────────────────────────────────────────────────

        /// <summary>The layered-shapes pill's top, or NaN when it is not drawn (the guessed-faces tip stacks above it).</summary>
        static float _layeredPillTopY = float.NaN;

        /// <summary>The tip's button, for the early click test (as the asymmetry pill's).</summary>
        internal static Rect GuessedFacesButtonRect = Rect.zero;

        static GUIStyle _guessTipStyle;
        static GUIStyle _guessBtnStyle;

        /// <summary>
        /// A soft green tip at the bottom left while any mesh's faces are guessed quads (Docs/29): no
        /// polygon record and no FBX gave its polygons, so loops and faces follow a guess. Its button
        /// sets those meshes to their triangles; once they are, the tip stays with Guess Quads to undo
        /// the choice. A tip, not a warning: nothing is wrong with the mesh.
        /// </summary>
        /// <summary>The tip's button: Turn Off in the debug mode, else Use Triangles or Guess Quads.</summary>
        internal static void PressGuessedFacesTip(MeshEditorSession session)
        {
            if (MeshEditorSession.GuessQuadsEverywhere) session.SetGuessQuadsEverywhere(false);
            else session.SetUseTriangles(session.GuessedMeshCount > 0);
        }

        static void DrawGuessedFacesTip(MeshEditorSession session, Rect barRect)
        {
            GuessedFacesButtonRect = Rect.zero;
            _guessPillTopY = float.NaN;
            int guessed = session.GuessedMeshCount, triangles = session.TrianglesChosenCount;
            if (guessed == 0 && triangles == 0) return;

            if (_guessTipStyle == null)
            {
                _guessTipStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    normal = { textColor = new Color(0.72f, 0.92f, 0.70f, 1f) },
                    fontStyle = FontStyle.Bold,
                    fontSize = 11,
                    alignment = TextAnchor.MiddleLeft,
                    padding = new RectOffset(10, 6, 2, 2),
                    richText = true
                };
            }
            if (_guessBtnStyle == null)
            {
                _guessBtnStyle = new GUIStyle(EditorStyles.miniButton)
                {
                    fontSize = 10,
                    fontStyle = FontStyle.Bold,
                    fixedHeight = 16,
                    padding = new RectOffset(8, 8, 1, 1),
                    margin = new RectOffset(0, 0, 0, 0),
                    normal = { textColor = new Color(0.80f, 0.96f, 0.78f, 1f) },
                    hover = { textColor = Color.white }
                };
            }

            string meshes = (guessed > 0 ? guessed : triangles) == 1 ? "" : $" on {(guessed > 0 ? guessed : triangles)} meshes";
            bool debug = MeshEditorSession.GuessQuadsEverywhere;
            string label = debug
                ? $"◇ Debug: quads guessed on every mesh{meshes} — the FBX polygons set aside"
                : guessed > 0
                    ? $"◇ Quads guessed from triangles{meshes} — no FBX quads"
                    : $"◇ Triangles{meshes} — no FBX quads";
            string btnLabel = debug ? "Turn Off" : guessed > 0 ? "Use Triangles" : "Guess Quads";
            Vector2 labelSize = _guessTipStyle.CalcSize(new GUIContent(label));
            Vector2 btnSize = _guessBtnStyle.CalcSize(new GUIContent(btnLabel));
            float btnW = Mathf.Max(btnSize.x + 8f, 48f);

            float pillH = 20f;
            float pillW = labelSize.x + 8f + btnW + 8f;
            float lowerLaneTopY = float.IsNaN(_asymPillTopY) ? (barRect.y - pillH - 6f) : _asymPillTopY;
            float belowTopY = float.IsNaN(_layeredPillTopY) ? lowerLaneTopY : _layeredPillTopY;
            Rect pillRect = new Rect(NoticeX(barRect, pillW), belowTopY - pillH - 4f, pillW, pillH);
            _guessPillTopY = pillRect.y;

            EditorGUI.DrawRect(new Rect(pillRect.x - 1, pillRect.y - 1, pillRect.width + 2, pillRect.height + 2),
                new Color(0.16f, 0.30f, 0.16f, 0.95f));
            EditorGUI.DrawRect(pillRect, new Color(0.07f, 0.14f, 0.07f, 0.92f));

            Rect labelRect = new Rect(pillRect.x, pillRect.y, labelSize.x + 8f, pillRect.height);
            GUI.Label(labelRect, label, _guessTipStyle);

            Rect btnRect = new Rect(labelRect.xMax, pillRect.y + 2f, btnW, 16f);
            GuessedFacesButtonRect = btnRect;
            if (GUI.Button(btnRect, btnLabel, _guessBtnStyle)) PressGuessedFacesTip(session);

            Event evt = Event.current;
            if (evt.type == EventType.MouseDown && pillRect.Contains(evt.mousePosition) && !btnRect.Contains(evt.mousePosition))
                evt.Use();
        }

        // ────────────────────────────────────────────────
        // The counts, at the status bar's right end (2.0.66)
        // ────────────────────────────────────────────────

        static GUIStyle _barCountsStyle;

        /// <summary>
        /// Where a notice pill goes: centred above the status bar (2.0.66). The bottom left is the Adjust
        /// Last Operation panel's, as in Blender (the owner's choice of 2026-10-15); the notices stack
        /// upward from the middle instead, each above the one below it.
        /// </summary>
        static float NoticeX(Rect barRect, float pillWidth) => barRect.x + Mathf.Max(8f, (barRect.width - pillWidth) * 0.5f);

        /// <summary>
        /// The welded vertex count, the selected count and, when there are any, the degenerate triangles,
        /// at the right end of the status bar, as Blender's scene statistics. Until 2.0.66 a pill above
        /// the bar at the bottom left, where the Adjust Last Operation panel now goes. Returns the width
        /// it took.
        /// </summary>
        static float DrawBarCounts(MeshEditorSession session, Rect barRect)
        {
            if (session.EditData == null) return 0f;
            if (_barCountsStyle == null)
            {
                _barCountsStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    normal = { textColor = new Color(0.90f, 0.90f, 0.90f, 1f) },
                    alignment = TextAnchor.MiddleRight,
                    padding = new RectOffset(4, 10, 0, 0),
                    richText = true
                };
            }

            int welded = session.EditData.Weld != null ? session.EditData.Weld.WeldedCount : session.EditData.VertexCount;
            int sel = session.Selection != null ? session.Selection.Count : 0;
            int degen = session.EditData.DegenerateTriangleCount;

            var sb = new System.Text.StringBuilder(96);
            sb.Append("<color=#9a9a9a>V</color> ").Append(welded.ToString("N0"));
            sb.Append("   <color=#9a9a9a>Sel</color> ").Append(sel.ToString("N0"));
            if (degen > 0)
                sb.Append("   <color=#ff6a50>\u25B3 ").Append(degen).Append(" degen</color>");

            var content = new GUIContent(sb.ToString(),
                degen > 0
                    ? $"{welded:N0} welded vertices, {sel:N0} selected.\n{degen} degenerate triangle(s) — zero-area or collapsed faces. Blender's Mesh \u203A Clean Up or a remesh removes them."
                    : $"{welded:N0} welded vertices, {sel:N0} selected.");
            float width = _barCountsStyle.CalcSize(content).x;
            GUI.Label(new Rect(barRect.xMax - width, barRect.y, width, barRect.height), content, _barCountsStyle);
            return width;
        }

        // ────────────────────────────────────────────────
        // The Help pill and the help panel (2.0.90)
        // ────────────────────────────────────────────────

        static GUIStyle _helpPillOnStyle;

        /// <summary>
        /// The Help pill: the scene pills' neutral colours (the hidden pill's), blue while the panel is open, as
        /// the toolbar's toggles are. Colour says the state only (the owner's rule). Drawn here; clicked through
        /// the early hit-test in OnSceneGUI (<see cref="HelpButtonRect"/>).
        /// </summary>
        static void DrawHelpPill(Rect rect)
        {
            EnsureSymmetryPillStyles();
            if (_helpBtnStyle == null)
                _helpBtnStyle = new GUIStyle(_poseNoteStyle) { alignment = TextAnchor.MiddleCenter, padding = new RectOffset(4, 4, 2, 2) };
            if (_helpPillOnStyle == null)
                _helpPillOnStyle = new GUIStyle(_helpBtnStyle) { normal = { textColor = Color.white } };
            bool on = _showShortcutPanel;
            EditorGUI.DrawRect(new Rect(rect.x - 1, rect.y - 1, rect.width + 2, rect.height + 2),
                on ? new Color(0.24f, 0.49f, 0.78f, 1f) : new Color(0.26f, 0.26f, 0.32f, 0.95f));
            EditorGUI.DrawRect(rect, on ? new Color(0.17f, 0.33f, 0.55f, 0.95f) : new Color(0.08f, 0.08f, 0.11f, 0.92f));
            GUI.Label(rect, new GUIContent("Help", on ? "Close the shortcut list." : "View the Mesh Editor's shortcuts, or open Customize Shortcuts… to rebind them."),
                on ? _helpPillOnStyle : _helpBtnStyle);
        }

        /// <summary>One line of the help panel: its section, the keys in force, what they do, the rest in its tooltip, and the entries it names.</summary>
        internal readonly struct HelpLine
        {
            internal readonly string Section, Keys, Action, Tip;
            internal readonly string[] Ids;

            internal HelpLine(string section, string keys, string action, string tip, string[] ids)
            {
                Section = section;
                Keys = keys;
                Action = action;
                Tip = tip;
                Ids = ids;
            }

            public override string ToString() => $"{Section}: {Keys} — {Action}";
        }

        internal const string HelpBasics = "Basics", HelpSelect = "Select", HelpTransform = "Transform and edit",
                              HelpBrushes = "Brushes and paint", HelpView = "View and symmetry";

        /// <summary>
        /// THE HELP PANEL'S LINES (2.0.90): one per entry, "keys — action", the keys read from the bindings in
        /// force (a rebind shows here at once), the explanation in the tooltip. Built apart from the drawing so a
        /// test can read it. A key that is unbound reads "—". Every command with a default key is on a line.
        /// </summary>
        internal static List<HelpLine> ShortcutPanelLines()
        {
            var lines = new List<HelpLine>();
            // A line naming the entries ids, their keys as Keys writes them.
            void Line(string section, string action, string tip, params string[] ids)
                => lines.Add(new HelpLine(section, Keys(ids), action, tip ?? "", ids));
            // A line whose keys are written another way (a run, a pair, words).
            void LineAs(string section, string keys, string action, string tip, params string[] ids)
                => lines.Add(new HelpLine(section, keys, action, tip ?? "", ids));
            string Tip(string id) => UI.Shortcuts.ShortcutRegistry.GetById(id) is UI.Shortcuts.ShortcutDef d
                ? (string.IsNullOrEmpty(d.Context) ? d.Description ?? "" : d.Context + "." + (string.IsNullOrEmpty(d.Description) ? "" : " " + d.Description))
                : "";

            Line(HelpBasics, "Enter or leave edit mode", Tip("session.exitTab"), "session.exitTab");
            Line(HelpBasics, "Cancel what is in progress, else leave", Tip("session.exitEsc"), "session.exitEsc");
            Line(HelpBasics, "Every command, in a menu",
                "The menu's View has Skinned Display (the posed view), the heatmap and the weights on faces.", "fixed.contextMenu");
            Line(HelpBasics, "Undo / redo", UI.Shortcuts.ShortcutRegistry.KeyText("fixed.redoShift") + " redoes too.", "fixed.undo", "fixed.redo");
            Line(HelpBasics, "Previous / next shape", "Edit the shape above or below in the list; the basis is first.",
                "session.previousShape", "session.nextShape");

            Line(HelpSelect, "Box Select / Circle Select", null, "selection.boxSelect", "selection.circleSelect");
            Line(HelpSelect, "Select all or none / select all", null, "selection.toggleAll", "selection.selectAll");
            Line(HelpSelect, "Invert / mirror the selection", "Select Mirror's axis and Extend are in the Adjust Last Selection panel.",
                "selection.invert", "selection.mirror");
            LineAs(HelpSelect, Run("selection.modeVertex", "selection.modeEdge", "selection.modeFace"), "Vertex / edge / face select mode",
                "What a click, a box and a circle select. A face is a polygon of the source file where its polygons are known.",
                "selection.modeVertex", "selection.modeEdge", "selection.modeFace");
            Line(HelpSelect, "Edge loop; Alt: edge ring",
                "In face mode the face loop. On an open edge the rim; double-click it again for the whole boundary.", "fixed.loop");
            LineAs(HelpSelect, "Ctrl+click", "Shortest path; Ctrl+Shift+click: fill region", Tip("fixed.path"), "fixed.path");
            Line(HelpSelect, "Linked under the cursor / to the selection",
                "Their Delimit (Seam, Sharp, Material) is in the Adjust Last Selection panel.", "selection.pickLinked", "selection.selectLinked");
            Line(HelpSelect, "Select more / less", null, "selection.grow", "selection.shrink");
            Line(HelpSelect, "Hide / isolate / reveal",
                "Hidden elements are not drawn, picked or moved, and never saved. Isolate also hides the scene's other objects.",
                "display.hide", "display.hideUnselected", "display.reveal");

            Line(HelpTransform, "Move / Rotate / Scale tool", null, "transform.move", "transform.rotate", "transform.scale");
            Line(HelpTransform, "By mouse or typed value",
                "Pressed twice quickly. X, Y or Z locks an axis; type a number (= for units); Enter or click confirms, Esc or right-click cancels.", "fixed.modal");
            LineAs(HelpTransform, EdgeSlideKeys(), "Edge Slide (E even, F flipped)", "G during a move slides; G again goes back to the move.",
                "transform.edgeSlide", "fixed.modalSlide");
            Line(HelpTransform, "Vertex Slide", null, "transform.vertexSlide");
            Line(HelpTransform, "Proportional / Connected Only / next falloff", "The falloff and Connected Only serve the brushes too.",
                "transform.proportional.toggle", "transform.proportional.connected", "transform.proportional.cycleFalloff");
            LineAs(HelpTransform, "F, Ctrl+Scroll", "Proportional radius", Tip("fixed.proportionalScroll"), "fixed.brushRadius", "fixed.proportionalScroll");
            Line(HelpTransform, "Delete menu", "Vertices, Edges or Faces; nothing is deleted until an item is chosen.", DeleteMenu.ShortcutId, "fixed.delete");
            Line(HelpTransform, "Split / Separate or Duplicate / Join",
                "Split Faces, the Separate or Duplicate panel, Join Meshes. The exit review writes the new meshes.",
                SplitFacesCommand.ShortcutId, SeparateMenu.ShortcutId, JoinCommand.ShortcutId);

            LineAs(HelpBrushes, Run("sculpt.grab", "sculpt.elasticGrab", "sculpt.undoBrush", "sculpt.shapeSmooth", "sculpt.shapeErase"),
                "Grab, Elastic Grab, Undo Brush, Shape Smooth, Shape Erase", "Shape Erase while a blendshape is edited.",
                "sculpt.grab", "sculpt.elasticGrab", "sculpt.undoBrush", "sculpt.shapeSmooth", "sculpt.shapeErase");
            LineAs(HelpBrushes, Run("paint.draw", "paint.average", "paint.restore", "paint.smooth", "paint.flood", "paint.gradient", "paint.line"),
                "Paint Draw, Average, Restore, Smooth, Flood, Gradient, Line Fill", "The weight tools paint the painted group: pick one in the Mesh Editor window first.",
                "paint.draw", "paint.average", "paint.restore", "paint.smooth", "paint.flood", "paint.gradient", "paint.line");
            Line(HelpBrushes, "Brush radius / strength / target weight",
                "Move the mouse; click, F or Enter to set, Esc to cancel. Target sets the target weight of Paint Draw and the fills.",
                "fixed.brushRadius", "fixed.brushStrength", "fixed.brushTarget");
            LineAs(HelpBrushes, Pair("brush.strDecrease", "brush.strIncrease") + " / " + Pair("brush.radiusDecrease", "brush.radiusIncrease"),
                "Strength / radius in steps", null, "brush.strDecrease", "brush.strIncrease", "brush.radiusDecrease", "brush.radiusIncrease");
            Line(HelpBrushes, "Grab: push or pull; paint: subtract", Tip("fixed.pushPull"), "fixed.pushPull");
            Line(HelpBrushes, "Sample the weight / target back to 1", null, "paint.sampleWeight", "paint.resetTargetWeight");
            Line(HelpBrushes, "Paint the strongest bone under the cursor (again: the next)", null, "paint.pickGroup");
            Line(HelpBrushes, "Auto-Normalize on or off", null, "paint.autoNormalize");

            Line(HelpView, "X-Ray / Wireframe / All Vertices / Vertex Weights", null,
                "display.xray", "display.wireframe", "display.showAllVerts", "display.weightInfo");
            Line(HelpView, "Show the mesh under the cursor in the window's list", null, "display.showMeshInList");
            Line(HelpView, "Symmetry X / Side Lock X",
                "The Sym toolbar control has the axes and the presets; Recommended suits most bodies and outfits.", "symmetry.x", "symmetry.sideLockX");
            Line(HelpView, "Show unmatched points",
                "With a symmetry axis on. The pill above the status bar says when points have no partner or the pose is not mirrored.", "symmetry.showUnmatched");
            return lines;
        }

        /// <summary>The keys of <paramref name="ids"/> in force, "A / Ctrl+A"; "—" for one that is unbound.</summary>
        static string Keys(params string[] ids)
        {
            var parts = new string[ids.Length];
            for (int i = 0; i < ids.Length; i++)
            {
                string key = UI.Shortcuts.ShortcutRegistry.KeyText(ids[i]);
                parts[i] = key.Length == 0 ? "—" : key;
            }
            return string.Join(" / ", parts);
        }

        /// <summary>
        /// The keys of a run of commands: "1–5" or "Ctrl+1–7" while they are one modifier and digits counting
        /// up by one (the defaults), else each key as <see cref="Keys"/> writes them.
        /// </summary>
        internal static string Run(params string[] ids)
        {
            string prefix = null;
            int first = -1, previous = -1;
            foreach (string id in ids)
            {
                string key = UI.Shortcuts.ShortcutRegistry.KeyText(id);
                if (key.Length == 0 || !char.IsDigit(key[key.Length - 1]) || (key.Length > 1 && key[key.Length - 2] != '+')) return Keys(ids);
                string p = key.Substring(0, key.Length - 1);
                int digit = key[key.Length - 1] - '0';
                if (prefix == null) { prefix = p; first = digit; }
                else if (p != prefix || digit != previous + 1) return Keys(ids);
                previous = digit;
            }
            return prefix == null ? Keys(ids) : $"{prefix}{first}–{previous}";
        }

        /// <summary>Two keys with one modifier, "Shift+[ ]"; otherwise both in full.</summary>
        static string Pair(string a, string b)
        {
            string ka = UI.Shortcuts.ShortcutRegistry.KeyText(a), kb = UI.Shortcuts.ShortcutRegistry.KeyText(b);
            if (ka.Length == 0 || kb.Length == 0) return Keys(a, b);
            // The modifiers end at the last '+' before the key itself (a key may be "+" or "Num+").
            int pa = ka.Length < 2 ? -1 : ka.LastIndexOf('+', ka.Length - 2), pb = kb.Length < 2 ? -1 : kb.LastIndexOf('+', kb.Length - 2);
            string prefixA = pa < 0 ? "" : ka.Substring(0, pa + 1), prefixB = pb < 0 ? "" : kb.Substring(0, pb + 1);
            return prefixA == prefixB ? prefixA + ka.Substring(prefixA.Length) + " " + kb.Substring(prefixB.Length) : ka + " " + kb;
        }

        /// <summary>Edge Slide's keys: its own when bound, else the Move key twice and G ("G G G").</summary>
        static string EdgeSlideKeys()
        {
            string own = UI.Shortcuts.ShortcutRegistry.KeyText("transform.edgeSlide");
            if (own.Length > 0) return own;
            string move = UI.Shortcuts.ShortcutRegistry.KeyText("transform.move");
            return move.Length == 0 ? "—" : $"{move} {move} G";
        }

        static void EnsureHelpPanelStyles()
        {
            // Neutral colours only (the owner: colour for state); the keys in bold, the actions plain.
            if (_panelTitleStyle == null)
                _panelTitleStyle = new GUIStyle(EditorStyles.boldLabel) { normal = { textColor = new Color(0.92f, 0.92f, 0.92f, 1f) }, fontSize = 13 };
            if (_panelTipStyle == null)
                _panelTipStyle = new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = new Color(0.66f, 0.66f, 0.66f, 1f) }, wordWrap = true };
            if (_panelHeaderStyle == null)
                _panelHeaderStyle = new GUIStyle(EditorStyles.boldLabel) { normal = { textColor = new Color(0.72f, 0.72f, 0.74f, 1f) }, fontSize = 11 };
            if (_panelKeyStyle == null)
                _panelKeyStyle = new GUIStyle(EditorStyles.miniBoldLabel) { normal = { textColor = new Color(0.90f, 0.90f, 0.90f, 1f) }, wordWrap = true };
            if (_panelLabelStyle == null)
                _panelLabelStyle = new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = new Color(0.80f, 0.80f, 0.80f, 1f) }, wordWrap = true };
        }

        /// <summary>
        /// The help panel (the Help pill; shown once, centred, at a user's first session): a compact key table
        /// from <see cref="ShortcutPanelLines"/>, sections in one column, a line's tooltip saying the rest. It
        /// scrolls with the wheel when taller than the view. The footer keeps Close, Dock Right or Center, and
        /// Customize Shortcuts…, taken by the early hit-test in OnSceneGUI.
        /// </summary>
        static void DrawShortcutPanel(SceneView sceneView)
        {
            EnsureHelpPanelStyles();
            const string title = "Mesh Editor keys";
            const string subtitle = "Hover a line for more. Customize Shortcuts… lists every key and rebinds them.";
            List<HelpLine> lines = ShortcutPanelLines();

            const float pad = 10f, footerH = 28f, rowGap = 2f, sectionGap = 6f;
            float panelW = _shortcutPanelAnchor == ShortcutPanelAnchor.Center
                ? Mathf.Min(480f, sceneView.position.width - 32f)
                : Mathf.Min(420f, sceneView.position.width - 24f);
            panelW = Mathf.Max(320f, panelW);
            float contentW = panelW - pad * 2f - 14f;   // room for the scroll bar either way, so lines do not reflow
            float keyW = 0f;
            foreach (HelpLine line in lines) keyW = Mathf.Max(keyW, _panelKeyStyle.CalcSize(new GUIContent(line.Keys)).x);
            keyW = Mathf.Min(keyW + 6f, contentW * 0.42f);
            float actionW = contentW - keyW;

            float RowHeight(HelpLine line) => Mathf.Max(_panelKeyStyle.CalcHeight(new GUIContent(line.Keys), keyW),
                                                        _panelLabelStyle.CalcHeight(new GUIContent(line.Action), actionW));

            // Measure.
            float contentH = pad + _panelTitleStyle.CalcHeight(new GUIContent(title), contentW) + 2f
                             + _panelTipStyle.CalcHeight(new GUIContent(subtitle), contentW) + 4f;
            string section = null;
            foreach (HelpLine line in lines)
            {
                if (line.Section != section)
                {
                    section = line.Section;
                    contentH += sectionGap + _panelHeaderStyle.CalcHeight(new GUIContent(section), contentW) + 2f;
                }
                contentH += RowHeight(line) + rowGap;
            }
            contentH += pad;

            // Place: below the toolbars at the top (and, docked right, below the view gizmo), and never over the
            // Help pill's row, so the pill stays clickable. It scrolls with the wheel when that is too short.
            float top = _shortcutPanelAnchor == ShortcutPanelAnchor.Center ? 92f : 176f;
            float bottom = HelpButtonRect(sceneView).y - 8f;
            float panelH = Mathf.Max(120f, Mathf.Min(contentH + footerH, bottom - top));
            float scrollH = panelH - footerH;
            _panelScrollMax = Mathf.Max(0f, contentH - scrollH);
            _panelScrollPos.y = Mathf.Clamp(_panelScrollPos.y, 0f, _panelScrollMax);
            float panelX = _shortcutPanelAnchor == ShortcutPanelAnchor.Center
                ? Mathf.Max(12f, (sceneView.position.width - panelW) * 0.5f)
                : sceneView.position.width - panelW - 12f;
            float panelY = _shortcutPanelAnchor == ShortcutPanelAnchor.Center
                ? Mathf.Max(top, top + (bottom - top - panelH) * 0.5f)
                : top;
            Rect panelRect = new Rect(panelX, panelY, panelW, panelH);
            _panelRect = panelRect;

            EditorGUI.DrawRect(new Rect(panelRect.x - 1, panelRect.y - 1, panelRect.width + 2, panelRect.height + 2), new Color(0.26f, 0.26f, 0.32f, 0.95f));
            EditorGUI.DrawRect(panelRect, new Color(0.08f, 0.08f, 0.11f, 0.96f));

            // The lines, scrolled by the wheel (the early test in OnSceneGUI): drawn in a clip of the scroll area.
            Rect scrollRect = new Rect(panelX, panelY, panelW, scrollH);
            GUI.BeginClip(scrollRect);
            float x = pad, y = pad - _panelScrollPos.y;
            float titleH = _panelTitleStyle.CalcHeight(new GUIContent(title), contentW);
            GUI.Label(new Rect(x, y, contentW, titleH), title, _panelTitleStyle);
            y += titleH + 2f;
            float subH = _panelTipStyle.CalcHeight(new GUIContent(subtitle), contentW);
            GUI.Label(new Rect(x, y, contentW, subH), subtitle, _panelTipStyle);
            y += subH + 4f;
            section = null;
            foreach (HelpLine line in lines)
            {
                if (line.Section != section)
                {
                    section = line.Section;
                    y += sectionGap;
                    float headerH = _panelHeaderStyle.CalcHeight(new GUIContent(section), contentW);
                    GUI.Label(new Rect(x, y, contentW, headerH), section, _panelHeaderStyle);
                    y += headerH + 2f;
                }
                float h = RowHeight(line);
                string tip = string.IsNullOrEmpty(line.Tip) ? null : line.Tip;
                GUI.Label(new Rect(x, y, keyW, h), new GUIContent(line.Keys, tip), _panelKeyStyle);
                GUI.Label(new Rect(x + keyW, y, actionW, h), new GUIContent(line.Action, tip), _panelLabelStyle);
                y += h + rowGap;
            }
            GUI.EndClip();

            // A thin scroll indicator while the lines are taller than the panel.
            if (_panelScrollMax > 0f)
            {
                float trackH = scrollH - 8f;
                float thumbH = Mathf.Max(20f, trackH * scrollH / contentH);
                float thumbY = panelY + 4f + (trackH - thumbH) * (_panelScrollPos.y / _panelScrollMax);
                EditorGUI.DrawRect(new Rect(panelX + panelW - 7f, panelY + 4f, 3f, trackH), new Color(1f, 1f, 1f, 0.06f));
                EditorGUI.DrawRect(new Rect(panelX + panelW - 7f, thumbY, 3f, thumbH), new Color(1f, 1f, 1f, 0.28f));
            }

            // Footer strip — drawn outside the scrolled lines in scene-view coords so the early hit-test in
            // OnSceneGUI can find the buttons' rects (a button inside the scrolled area was drawn after tool
            // dispatch had already consumed the MouseDown).
            Rect footer = new Rect(panelX, panelY + scrollH, panelW, footerH);
            EditorGUI.DrawRect(new Rect(footer.x, footer.y, footer.width, 1f), new Color(1f, 1f, 1f, 0.06f));
            string dockLabel = _shortcutPanelAnchor == ShortcutPanelAnchor.Center ? "Dock Right" : "Center";
            const float closeW = 54f, dockW = 86f, gap = 6f;
            float customizeW = panelW - pad * 2f - closeW - dockW - gap * 2f;
            float buttonY = footer.y + 5f;
            _closeBtnRect = new Rect(panelX + pad, buttonY, closeW, 18f);
            _dockBtnRect = new Rect(_closeBtnRect.xMax + gap, buttonY, dockW, 18f);
            _customizeBtnRect = new Rect(_dockBtnRect.xMax + gap, buttonY, customizeW, 18f);
            GUI.Button(_closeBtnRect, "Close", EditorStyles.miniButton);
            GUI.Button(_dockBtnRect, dockLabel, EditorStyles.miniButton);
            GUI.Button(_customizeBtnRect, "Customize Shortcuts…", EditorStyles.miniButton);
        }

    }
}
