using BaviGeometry.Common;
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BaviGeometry.SimpleTransfer.UI
{
    /// <summary>
    /// The Meshes card (the match under the meshes since 2.1.0), and the helpers every card of the window draws with. Since 2.0.96
    /// they are the shared pieces of Docs/37 (BaviGui, SettingRows, FixedList, ObjectRowMenus), so this window reads
    /// like the other transfer windows: card titles a size up, box captions a size down on a strip, a faint rule
    /// between rows, names in the label column, grey text only for units and counts.
    /// </summary>
    public partial class SimpleShapeTransferWindow
    {
        static readonly GUIContent MeshesTitle = new GUIContent("Meshes", "The mesh the shapes come from, and the mesh that gets them");
        static readonly GUIContent SwapContent = new GUIContent("Swap", "Swap source and target.");
        static readonly GUIContent SourceLabel = new GUIContent("Source", "The mesh the shapes come from: a mesh asset, or a renderer or object in the scene.");
        static readonly GUIContent TargetLabel = new GUIContent("Target", "The mesh that gets the shapes. The new file is assigned to a renderer; a mesh asset only gets a new file.");
        static readonly GUIContent MethodContent = new GUIContent("Match by",
            "How target vertices match source vertices. Auto uses vertex order when it matches, and UV matching otherwise.");
        static readonly GUIContent[] MethodItems =
        {
            // In MatchMethod order.
            new GUIContent("Auto", "Recommended. Uses vertex order when it matches, and UV matching otherwise. The check shows which method was used."),
            new GUIContent("Vertex Order", "Same vertex index on both meshes. Exact and instant, but only works when the vertex order is identical."),
            new GUIContent("UV", "Each target vertex takes the source vertex at the same UV; stacked UVs are settled by winding, neighbors and pieces."),
            new GUIContent("Position", "Each target vertex takes the nearest point on the aligned source. For meshes without usable UVs."),
        };
        static readonly GUIContent UvRadiusContent = new GUIContent("UV radius",
            "How far apart two UVs may be and still count as the same point, in UV space (0 to 1 across the texture). " +
            "Raise it slightly when the target's UVs were nudged. Used by Auto and UV.");
        const string UvRadiusUnit = "in UV space";

        // ── Cards and boxes: the shared ones, counted so a card that leaves one open is named ──

        bool BeginCard(ref bool open, GUIContent title, string count = null, BaviGui.HeaderControls right = null, bool countIsProblem = false)
        {
            SimpleTransferStyle.Depth++;
            open = BaviGui.BeginSection(open, title, count, right, null, countIsProblem);
            return open;
        }

        static void EndCard(bool open)
        {
            SimpleTransferStyle.Depth--;
            BaviGui.EndSection(open);
        }

        static bool BeginBox(GUIContent caption, string key = null, bool openByDefault = true, BaviGui.HeaderControls right = null)
        {
            SimpleTransferStyle.Depth++;
            return BaviGui.BeginBox(caption, right, key, openByDefault);
        }

        static void EndBox()
        {
            SimpleTransferStyle.Depth--;
            BaviGui.EndGroup();
        }

        /// <summary>
        /// A read-only row: its name in the label column, the value in the control column (in
        /// <paramref name="valueStyle"/>, the label's by default), and a small button at the right when
        /// <paramref name="button"/> is given. True when the button was clicked.
        /// </summary>
        static bool InfoRow(GUIContent label, string value, GUIStyle valueStyle = null, string button = null, string buttonTip = null)
        {
            RowCutter row = SettingRows.Row(label);
            bool clicked = false;
            if (button != null)
            {
                Rect b = BaviGui.Middle(row.Right(BaviGui.Fit(EditorStyles.miniButton, button, 14f)), BaviGui.LineHeight);
                clicked = GUI.Button(b, new GUIContent(button, buttonTip), EditorStyles.miniButton);
            }
            BaviGui.FittedLabel(BaviGui.Middle(row.Rest, BaviGui.LineHeight), value ?? string.Empty, valueStyle ?? EditorStyles.label);
            return clicked;
        }

        static readonly Dictionary<(GUIStyle, int), GUIStyle> _columnWrap = new Dictionary<(GUIStyle, int), GUIStyle>();

        /// <summary>
        /// <paramref name="style"/> wrapping its text in a column that starts <paramref name="left"/> px into its rect.
        /// GUILayout measures a wrapping style at the width the row really gets, so a wrapped row is exactly as tall as
        /// its lines in every window width (a width worked out by hand left a blank line at some widths). The padding
        /// makes one line a row's 20 px; a GUILayout.MinHeight would replace the measured height and cut the lines.
        /// </summary>
        static GUIStyle ColumnWrap(GUIStyle style, float left)
        {
            var key = (style, Mathf.RoundToInt(left));
            if (_columnWrap.TryGetValue(key, out GUIStyle wrap)) return wrap;
            if (_columnWrap.Count > 64) _columnWrap.Clear();
            _columnWrap[key] = wrap = new GUIStyle(style)
            {
                wordWrap = true, clipping = TextClipping.Overflow, alignment = TextAnchor.UpperLeft,
                padding = new RectOffset(key.Item2, 2, 2, 3), margin = new RectOffset(0, 0, 0, 0)
            };
            return wrap;
        }

        /// <summary>A read-only row whose value wraps onto more lines when it is long.</summary>
        static void WrappedInfoRow(GUIContent label, string value)
        {
            float column = BaviGui.LabelInBox(EditorGUIUtility.labelWidth) + BaviGui.Gap;
            GUIStyle wrap = ColumnWrap(EditorStyles.label, column);
            BaviGui.RowRect(0f);   // the rule above it, when a row came just before
            var content = new GUIContent(value ?? string.Empty);
            Rect r = GUILayoutUtility.GetRect(content, wrap, GUILayout.ExpandWidth(true));
            BaviGui.FittedLabel(new Rect(r.x, r.y + 1f, column - BaviGui.Gap, BaviGui.LineHeight), label.text, EditorStyles.label, label.tooltip);
            GUI.Label(r, content, wrap);
        }

        /// <summary>An icon and wrapped text across the card (the check's verdict, a failure), <paramref name="tooltip"/> over it.</summary>
        static void IconLine(string icon, string text, GUIStyle style, string tooltip)
        {
            GUIStyle wrap = ColumnWrap(style, 20f);
            BaviGui.EndRows();
            var content = new GUIContent(text, tooltip);
            Rect r = GUILayoutUtility.GetRect(content, wrap, GUILayout.ExpandWidth(true));
            GUI.Label(new Rect(r.x, r.y + 2f, 16f, 16f), EditorGUIUtility.IconContent(icon));
            GUI.Label(r, content, wrap);
        }

        static GUIStyle ErrorLabel => BaviGui.Tinted(EditorStyles.label, BaviGui.ErrorText);
        static GUIStyle WarningLabel => BaviGui.Tinted(EditorStyles.label, BaviGui.WarningText);

        // ── Meshes ──

        void DrawMeshesCard()
        {
            // While folded, the header keeps a problem with the match in sight (Docs/37, rule 5).
            bool open = BeginCard(ref _meshesOpen, MeshesTitle, _meshesOpen ? null : CheckHeaderWord(), (ref RowCutter r) =>
            {
                Rect swap = BaviGui.Middle(r.Right(BaviGui.Fit(EditorStyles.miniButton, SwapContent.text, 14f)), BaviGui.LineHeight);
                using (new EditorGUI.DisabledScope(_sourcePick == null && _targetPick == null))
                    if (GUI.Button(swap, SwapContent, EditorStyles.miniButton)) ChangePicks(_targetPick, _sourcePick);
                // The tutorial again, on the first card's header (the owner's pick, 2026-11-21); not while it runs.
                if (!_tutorial.Running)
                {
                    r.Right(BaviGui.Gap);
                    Rect walk = BaviGui.Middle(r.Right(BaviGui.Fit(EditorStyles.miniButton, HelpCard.WalkContent.text, 16f)), BaviGui.LineHeight);
                    if (GUI.Button(walk, BaviGui.Tip(walk, HelpCard.WalkContent), EditorStyles.miniButton)) Tutorial.Restart(Help);
                }
            }, countIsProblem: true);
            if (open)
            {
                PickRow(SourceLabel, _sourcePick, _source, false);
                PickRow(TargetLabel, _targetPick, _target, true);
                if (_plan.Check) DrawMatchRows();
            }
            EndCard(open);
        }

        /// <summary>
        /// A picked mesh: the shared object row with its ⋮, and a line under it only when it cannot be used (Docs/37, rule 6).
        /// What it holds (vertices, shapes, what was picked) is in the name's tooltip; the counts show in Matching's
        /// "Vertex order" row and the Shapes header.
        /// </summary>
        void PickRow(GUIContent label, Object pick, MeshInput input, bool isTarget)
        {
            float column = EditorGUIUtility.labelWidth;
            var named = new GUIContent(label.text, label.tooltip + PickedText(input));
            Object picked = BaviGui.ObjectRow(named, column, pick, typeof(Object), () =>
                ObjectRowMenus.ShowPicked(pick, input.Mesh, o =>
                {
                    if (isTarget) ChangePicks(_sourcePick, o); else ChangePicks(o, _targetPick);
                }, () => ChangePicks(_targetPick, _sourcePick)));
            _tutorial.MarkLast(isTarget ? "target" : "source");
            _tutorial.Note(isTarget ? "target" : "source");
            if (picked != pick)
            {
                if (isTarget) ChangePicks(_sourcePick, picked);
                else ChangePicks(picked, _targetPick);
            }

            if (input.IsEmpty) return;
            if (input.Problem != null) { BaviGui.ProblemLine(column, input.Problem); return; }
            if (input.NeedsReadWrite)
            {
                var row = new RowCutter(GUILayoutUtility.GetRect(0f, BaviGui.RowHeight, GUILayout.ExpandWidth(true)));
                row.Left(BaviGui.LabelInBox(column));
                if (input.FromModelFile)
                {
                    Rect button = BaviGui.Middle(row.Right(BaviGui.Fit(EditorStyles.miniButton, "Turn Read/Write On…", 12f)), BaviGui.LineHeight);
                    if (GUI.Button(button, "Turn Read/Write On…", EditorStyles.miniButton)) TurnOnReadWrite(input.Mesh);
                }
                string why = Application.isPlaying
                    ? "Read/Write is off, so the mesh cannot be read in Play Mode."
                    : "This mesh's data cannot be read (Read/Write is off and it is not an asset).";
                BaviGui.FittedLabel(BaviGui.Middle(row.Rest, BaviGui.LineHeight), why, BaviGui.WarningMiniStyle, why);
                BaviGui.EndRows();
                return;
            }
            bool locked = EditSessionLock.IsLocked(input.Mesh) || (input.Renderer != null && EditSessionLock.IsLocked(input.Renderer));
            if (locked) BaviGui.ProblemLine(column, "Open in the Mesh Editor: finish that session first.");
        }

        /// <summary>What a pick holds, for its tooltip: "Now: 78,812 vertices, 1 shape. Mesh asset 'Trousers' …".</summary>
        static string PickedText(MeshInput input)
        {
            if (input.IsEmpty || input.Mesh == null) return string.Empty;
            int shapes = input.Mesh.blendShapeCount;
            return $"\n\nNow: {input.Mesh.vertexCount:N0} vertices, {shapes} {(shapes == 1 ? "shape" : "shapes")}. {input.Describe()}";
        }

        /// <summary>Changes the picks, asking first when that would drop the user's decisions.</summary>
        void ChangePicks(Object source, Object target)
        {
            if (source == _sourcePick && target == _targetPick) return;
            if (!_decisions.IsEmpty && !EditorUtility.DisplayDialog("Change Mesh",
                    $"Changing a mesh clears your {_decisions.Count} fixes made by hand, because they belong to this pair of meshes.",
                    "Change and Clear", "Cancel"))
                return;
            _decisions.Clear();
            _sourcePick = source;
            _targetPick = target;
            _lastWritten = null;
            SetNotice(null, false);
            GUI.FocusControl(null);
            Repaint();
        }

        void TurnOnReadWrite(Mesh mesh)
        {
            string path = AssetDatabase.GetAssetPath(mesh);
            if (!EditorUtility.DisplayDialog("Turn Read/Write On",
                    $"This turns on Read/Write in the import settings of\n{path}\nand reimports it. The tool needs it to read the mesh.",
                    "Turn On", "Cancel"))
                return;
            if (!MeshReadWrite.TryEnable(mesh))
                SetNotice("Read/Write could not be turned on for this mesh. Turn it on in the model's import settings.", true);
            _sourceMesh = _targetMesh = null;
            Repaint();
        }

        // ── The match, under the meshes ──

        /// <summary>
        /// 2.1.0, the owner: a whole Matching category "didn't really seem like it showed much", and whether the meshes
        /// matched should be "front and center". So under Source and Target: how they are matched (one row), the verdict in
        /// one line (every measure in its tooltip), an Unmatched row only when some vertex has no source, and a closed
        /// Match settings box for the rest. Nothing of it shows until both meshes are set.
        /// </summary>
        void DrawMatchRows()
        {
            int method = (int)_settings.Method;
            int chosen = SettingRows.SegmentsRow(MethodContent, method, MethodItems);
            if (chosen != method)
            {
                _settings.Method = (MatchMethod)chosen;
                SavePrefs();
                RequestRematch();
            }
            if (_matchError != null || _check == null)
                IconLine("console.erroricon.sml", _matchError ?? "The meshes could not be matched.", ErrorLabel, null);
            else
            {
                var c = _check;
                string icon = c.Severity == 0 ? "TestPassed" : c.Severity == 1 ? "console.warnicon.sml" : "console.erroricon.sml";
                IconLine(icon, c.Headline, c.Severity == 2 ? ErrorLabel : c.Severity == 1 ? WarningLabel : EditorStyles.label, CheckDetails(c));
                if (c.UnmatchedVertices > 0 && InfoRow(UnmatchedContent, $"{c.UnmatchedVertices:N0} vertices", ErrorLabel, "Show Next"))
                    ShowNextUnmatched();
            }
            DrawFallbacksBox();
        }

        /// <summary>UV radius, in the Match settings box: greyed, never hidden, while UVs are not matched.</summary>
        void DrawUvRadiusRow()
        {
            using (new EditorGUI.DisabledScope(_settings.Method == MatchMethod.VertexOrder || _settings.Method == MatchMethod.Position))
            {
                RowCutter row = SettingRows.Row(UvRadiusContent);
                Rect field = BaviGui.Middle(row.Left(BaviGui.NumberFieldWidth), BaviGui.LineHeight);
                float radius = BaviGui.NumberField(field, _settings.UvRadius, UvRadiusContent.tooltip);
                SettingRows.Word(ref row, UvRadiusUnit);
                radius = Mathf.Clamp(radius, 0.00001f, 0.05f);
                if (!Mathf.Approximately(radius, _settings.UvRadius))
                {
                    _settings.UvRadius = radius;
                    SavePrefs();
                    RequestRematch();
                }
            }
        }

        static readonly GUIContent UnmatchedContent = new GUIContent("Unmatched",
            "Target vertices with no match. They do not move in any copied shape. Turn on a No UV partner step in Match settings to fill them in.");

        /// <summary>The header's one word, seen while the card is folded (Docs/37, rule 5): only for a problem.</summary>
        string CheckHeaderWord()
        {
            if (_matchError != null) return "failed";
            if (_check == null) return null;
            if (_check.Severity == 2) return "not advised";
            if (_check.UnmatchedVertices > 0) return "unmatched";
            return null;
        }

        /// <summary>The verdict's tooltip: everything the check measured, for whoever wants it.</summary>
        string CheckDetails(MatchCheck c)
        {
            var lines = new List<string> { "Method: " + MethodText() };
            lines.Add(c.SameOrderShare < 0f
                ? $"Vertex order: different ({c.SourceVertexCount:N0} vs {c.TargetVertexCount:N0} vertices)"
                : c.SameOrderShare >= CorrespondenceBuilder.SameOrderThreshold
                    ? $"Vertex order: the same (all {c.TargetVertexCount:N0} indices agree)"
                    : $"Vertex order: not the same ({MatchCheck.Percent(c.SameOrderShare)} of indices agree)");
            if (c.MethodUsed != MatchMethod.VertexOrder)
            {
                lines.Add(c.SourceHasUvs && c.TargetHasUvs
                    ? $"UV partners: {MatchCheck.Percent(c.UvPartnerShare)} of the target has one"
                    : "UV partners: none, a mesh has no UVs");
                lines.Add("Target: " + DecidedBy(c));
            }
            if (c.AlignmentSource != AlignmentSource.None)
                lines.Add($"Placed over the source by {AlignmentSourceText(c.AlignmentSource)} ({c.AlignmentPairCount:N0} pairs): " +
                          $"scale ×{c.Alignment.Scale:0.###}, turned {c.Alignment.AngleDegrees:0.#}°, distance left " +
                          $"{MatchCheck.Percent(c.MedianDistance)} of the mesh size (90% within {MatchCheck.Percent(c.P90Distance)})");
            if (_sourceMatch != null && _targetMatch != null)
                lines.Add($"Pieces: {_sourceMatch.PieceCount:N0} source, {_targetMatch.PieceCount:N0} target. Checked in {c.Milliseconds:N0} ms.");
            return string.Join("\n", lines);
        }

        /// <summary>The share of each of the viewer's states: "matched 98.5 %, filled in 1.5 %".</summary>
        static string DecidedBy(MatchCheck c)
        {
            int n = Mathf.Max(1, c.TargetVertexCount);
            var counts = new int[4];
            foreach (MatchKind kind in Enum.GetValues(typeof(MatchKind))) counts[(int)MatchColors.StateOf(kind)] += c.Count(kind);
            var parts = new List<string>();
            for (int s = 0; s < counts.Length; s++)
                if (counts[s] > 0) parts.Add($"{MatchColors.Label((MatchColors.State)s).ToLowerInvariant()} {MatchCheck.Percent(counts[s] / (float)n)}");
            return parts.Count > 0 ? string.Join(", ", parts) : "nothing";
        }

        static string AlignmentSourceText(AlignmentSource source)
        {
            switch (source)
            {
                case AlignmentSource.SameOrder: return "every index";
                case AlignmentSource.UniqueUv: return "the unstacked UV points";
                case AlignmentSource.BoundingBox: return "the bounding boxes, then the closest UV partners";
                case AlignmentSource.PointPairs: return "your vertex pairs";
                default: return "nothing";
            }
        }

        /// <summary>The method as the review names it: "Auto · UV", "Vertex Order".</summary>
        string MethodText()
        {
            string used = _map == null ? "" : _map.MethodUsed switch
            {
                MatchMethod.VertexOrder => "vertex order",
                MatchMethod.Uv => "UV",
                _ => "position"
            };
            switch (_settings.Method)
            {
                case MatchMethod.Auto: return used.Length > 0 ? "Auto · " + used : "Auto";
                case MatchMethod.VertexOrder: return "Vertex Order";
                case MatchMethod.Uv: return used == "position" ? "UV (no UVs: position)" : "UV";
                default: return "Position";
            }
        }

        void ShowNextUnmatched()
        {
            if (_map == null || _viewer == null) return;
            int count = _targetMatch.PieceCount;
            for (int step = 1; step <= count; step++)
            {
                int p = (_unmatchedIndex + step + count) % count;
                bool any = false;
                foreach (int t in _targetMatch.PieceVertices[p])
                    if (_map.Kind[t] == MatchKind.Unmatched) { any = true; break; }
                if (!any) continue;
                _unmatchedIndex = p;
                _viewer.Focus(p);
                SetFocusText(p);
                return;
            }
        }

    }
}
