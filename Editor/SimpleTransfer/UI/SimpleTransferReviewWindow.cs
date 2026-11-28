using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.SimpleTransfer.UI
{
    /// <summary>
    /// The review before a transfer writes anything: the file, the renderer change, the shapes
    /// that are new, replaced or removed, the match and the warnings. Only "Write File" runs the
    /// transfer; closing the window cancels it.
    /// </summary>
    /// <remarks>
    /// 2.0.96: the look of the Mesh Editor's save review (Docs/37): shared cards, names in the label column, one shape
    /// list with a badge per row, and, as that review is modal too, no floating tooltip: what a control says shows in the
    /// hint line at the foot while the mouse is over it (a tooltip over a modal window could stay up after the mouse left).
    /// </remarks>
    internal sealed class SimpleTransferReviewWindow : EditorWindow
    {
        SimpleTransferPlan _plan;
        List<string> _settingLines;
        Action _confirm;
        Vector2 _scroll;
        FixedList _shapeList;
        readonly List<(string Name, string Badge)> _shapeRows = new List<(string, string)>();

        const string NoHint = "Point at a line, a cut-off name or a button to read it in full here.";

        /// <summary>
        /// Tests only: called instead of opening the review, which is modal and would wait for a click
        /// (SimpleTransferWindowTests: the review never opens inside a GUI pass).
        /// </summary>
        internal static Action<SimpleTransferPlan, List<string>, Action> ShowForTests;

        public static void Show(SimpleTransferPlan plan, List<string> settingLines, Action confirm)
        {
            if (ShowForTests != null) { ShowForTests(plan, settingLines, confirm); return; }
            var window = CreateInstance<SimpleTransferReviewWindow>();
            window._plan = plan;
            window._settingLines = settingLines ?? new List<string>();
            window._confirm = confirm;
            window.titleContent = new GUIContent("Simple Shape Transfer — Review");
            var size = new Vector2(480f, 560f);
            window.minSize = new Vector2(400f, 340f);
            window.maxSize = new Vector2(900f, 1000f);
            Rect main;
            try { main = EditorGUIUtility.GetMainWindowPosition(); }
            catch { main = new Rect(0, 0, 1600, 900); }
            window.position = new Rect(main.x + (main.width - size.x) * 0.5f, main.y + (main.height - size.y) * 0.5f, size.x, size.y);
            BaviGui.ShowModal(window);
        }

        void OnEnable()
        {
            wantsMouseMove = true;
            wantsMouseEnterLeaveWindow = true;
            EditorApplication.update += Repaint;
        }

        void OnDisable() => EditorApplication.update -= Repaint;

        // Unity, not another application, comes to the front when this modal window closes (2026-11-20).
        void OnDestroy() => BaviGui.BeforeModalCloses();

        void OnGUI()
        {
            using (BaviGui.HintScope()) DrawWindow();
        }

        void DrawWindow()
        {
            EventType type = Event.current.type;
            if (type == EventType.MouseMove || type == EventType.MouseEnterWindow || type == EventType.MouseLeaveWindow)
                Repaint();
            GUI.tooltip = string.Empty;
            if (_plan == null) { Close(); return; }

            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = Mathf.Max(110f, Mathf.Min(140f, Mathf.Floor(position.width * 0.3f)));
            BaviGui.ResetRows("SimpleTransferReview");

            // The heading: one line, what this is.
            EditorGUILayout.Space(6);
            Rect heading = GUILayoutUtility.GetRect(0f, BaviGui.RowHeight, GUILayout.ExpandWidth(true));
            string title = _plan.CanWrite ? "Check what will be written" : "This transfer cannot run yet";
            GUI.Label(BaviGui.Middle(new Rect(heading.x + 8f, heading.y, heading.width - 16f, heading.height), BaviGui.LineHeight), title, BaviGui.NameStyle);
            EditorGUILayout.Space(4);

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            EditorGUILayout.BeginVertical(OuterStyle);

            if (!_plan.CanWrite)
            {
                BaviGui.BeginFixedSection(new GUIContent("Problems"));
                foreach (string problem in _plan.Problems) IconLine("console.erroricon.sml", problem, BaviGui.Tinted(EditorStyles.label, BaviGui.ErrorText));
                BaviGui.EndSection(true);
            }

            BaviGui.BeginFixedSection(new GUIContent("Output", "The file this transfer writes, and the renderer that will use it"));
            Line("Target", _plan.TargetDescription ?? "");
            Line("New file", System.IO.Path.GetFileName(_plan.OutputPath ?? ""), "A new versioned mesh. The target mesh asset itself is not changed.");
            Line("In folder", System.IO.Path.GetDirectoryName(_plan.OutputPath ?? "")?.Replace('\\', '/') ?? "");
            Line("Renderer", _plan.RepointsRenderer
                ? $"'{_plan.RendererName}' will use the new file (undo restores it)"
                : "none: only the file is written");
            BaviGui.EndSection(true);

            BaviGui.BeginFixedSection(new GUIContent("Shapes", "The shapes the new file gets, replaces or loses"),
                $"{_plan.ShapeCount} {(_plan.ShapeCount == 1 ? "shape" : "shapes")}");
            DrawShapeList();
            if (_plan.KeptShapeCount > 0)
                Line("Kept as they are", $"{_plan.KeptShapeCount} other target {(_plan.KeptShapeCount == 1 ? "shape" : "shapes")}");
            BaviGui.EndSection(true);

            if (_plan.Check != null)
            {
                BaviGui.BeginFixedSection(new GUIContent("Match", "The match the shapes are copied through"));
                int severity = _plan.Check.Severity;
                IconLine(SeverityIcon(severity), _plan.Check.Headline, severity == 2 ? BaviGui.Tinted(EditorStyles.label, BaviGui.ErrorText)
                    : severity == 1 ? BaviGui.Tinted(EditorStyles.label, BaviGui.WarningText) : EditorStyles.label);
                Line("Matched", $"{MatchCheck.Percent(_plan.Check.MatchedShare)} of {_plan.Check.TargetVertexCount:N0} target vertices");
                foreach (string line in _settingLines)
                {
                    int split = line.IndexOf('|');
                    if (split > 0) Line(line.Substring(0, split), line.Substring(split + 1));
                }
                BaviGui.EndSection(true);
            }

            if (_plan.Warnings.Count > 0)
            {
                BaviGui.BeginFixedSection(new GUIContent("Before You Confirm"));
                foreach (string warning in _plan.Warnings) IconLine("console.warnicon.sml", warning, EditorStyles.label);
                BaviGui.EndSection(true);
            }

            EditorGUILayout.EndVertical();
            EditorGUILayout.EndScrollView();

            DrawFooter();
            DrawHintLine();
            EditorGUIUtility.labelWidth = labelWidth;
        }

        static GUIStyle _outer;
        static GUIStyle OuterStyle => _outer ??= new GUIStyle { padding = new RectOffset(6, 6, 0, 0) };

        static string SeverityIcon(int severity) =>
            severity == 0 ? "console.infoicon.sml" : severity == 1 ? "console.warnicon.sml" : "console.erroricon.sml";

        /// <summary>A read-only row: the name in the label column, the value after it (in full in the hint line when cut).</summary>
        static void Line(string name, string value, string tooltip = null)
        {
            RowCutter row = SettingRows.Row(new GUIContent(name, tooltip));
            BaviGui.FittedLabel(BaviGui.Middle(row.Rest, BaviGui.LineHeight), value, EditorStyles.label, tooltip != null ? value + "\n" + tooltip : null);
        }

        /// <summary>Every shape the file gains, replaces or loses, in one list with a badge each (as the save review shows its rows).</summary>
        void DrawShapeList()
        {
            _shapeList ??= new FixedList("BaviGeometry.SimpleTransfer.ReviewShapeListLimit", 8)
            {
                EmptyText = "No shape is copied, replaced or removed."
            };
            _shapeRows.Clear();
            foreach (string name in _plan.NewShapes) _shapeRows.Add((name, "New"));
            foreach (string name in _plan.ReplacedShapes) _shapeRows.Add((name, "Replaces"));
            foreach (string name in _plan.RemovedShapes) _shapeRows.Add((name, "Removed"));
            _shapeList.Searchable = _shapeRows.Count > 8;
            _shapeList.Draw(_shapeRows.Count,
                (i, text) => _shapeRows[i].Name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0,
                (r, i) =>
                {
                    var (name, badge) = _shapeRows[i];
                    BaviGui.DrawRowBackground(r, false);
                    var cut = new RowCutter(new Rect(r.x + 4f, r.y, r.width - 8f, r.height));
                    Rect badgeRect = cut.Right(BaviGui.PillBadgeWidth(badge));
                    BaviGui.FittedLabel(cut.Rest, name, BaviGui.RowNameStyle);
                    Color colour = badge == "New" ? BaviGui.GoodText : badge == "Removed" ? BaviGui.ErrorText : BaviGui.DimText;
                    BaviGui.PillBadge(badgeRect, badge, colour);
                    BaviGui.Hint(badgeRect, badge == "New" ? "The target has no shape of this name; the copy is added after its shapes."
                        : badge == "Removed" ? "Clear existing shapes is on: this target shape is dropped."
                        : "The target's shape of the same name is replaced at its current position in the list.");
                });
        }

        void IconLine(string icon, string text, GUIStyle style)
        {
            var content = new GUIContent(text);
            var wrap = new GUIStyle(style) { wordWrap = true };
            float width = Mathf.Max(100f, position.width - 64f);
            float height = Mathf.Max(BaviGui.RowHeight, wrap.CalcHeight(content, width));
            BaviGui.BeforeBlock();
            BaviGui.EndRows();
            Rect r = GUILayoutUtility.GetRect(0f, height, GUILayout.ExpandWidth(true));
            GUI.Label(new Rect(r.x, r.y + 2f, 16f, 16f), EditorGUIUtility.IconContent(icon));
            GUI.Label(new Rect(r.x + 20f, r.y, r.width - 20f, r.height), content, wrap);
        }

        void DrawFooter()
        {
            Rect rule = GUILayoutUtility.GetRect(0f, 1f, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(rule, BaviGui.FrameBorder);
            EditorGUILayout.Space(6);
            Rect buttons = GUILayoutUtility.GetRect(0f, 26f, GUILayout.ExpandWidth(true));
            var row = new RowCutter(new Rect(buttons.x + 8f, buttons.y, buttons.width - 16f, buttons.height));
            Rect write = row.Right(Mathf.Max(110f, BaviGui.Fit(BaviGui.PrimaryButtonStyle, "Write File", 16f)));
            Rect cancel = row.Right(80f);
            BaviGui.FittedLabel(BaviGui.Middle(row.Rest, BaviGui.LineHeight), "Nothing has been written yet.", BaviGui.DimLabelStyle);
            EditorGUILayout.Space(8);

            if (GUI.Button(cancel, BaviGui.Tip(cancel, new GUIContent("Cancel", "Close the review; nothing is written."))))
            {
                Close();
                GUIUtility.ExitGUI();
            }
            using (new EditorGUI.DisabledScope(!_plan.CanWrite))
                if (GUI.Button(write, BaviGui.Tip(write, new GUIContent("Write File", "Write the new mesh file and assign it to the renderer.")), BaviGui.PrimaryButtonStyle))
                {
                    var confirm = _confirm;
                    _confirm = null;
                    Close();
                    confirm?.Invoke();
                    GUIUtility.ExitGUI();
                }
        }

        /// <summary>
        /// The window's hint line (the save review's, 2.0.94): what the control under the mouse says, drawn last so every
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
    }
}
