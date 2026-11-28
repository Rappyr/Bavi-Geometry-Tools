using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.UI
{
    /// <summary>
    /// Shared look of the window, modelled on Unity's own Inspector: neutral framed sections
    /// with a header bar, one control height, and rows laid out by explicit rectangles so text
    /// is never clipped or pushed off centre. No per-mesh colours; the bold mesh name leads.
    /// </summary>
    public partial class MeshEditorWindow
    {
        const float HeaderHeight = 24f;
        const float RowHeight = 20f;
        const float Gap = 4f;
        static float LineHeight => EditorGUIUtility.singleLineHeight;

        // The colours and the plain styles are the shared look's (Common/UI/BaviGui, 2.0.90), so the
        // transfer windows, the save review and this window cannot drift apart.
        static Color FrameBorder => BaviGui.FrameBorder;
        static Color HeaderFill => BaviGui.HeaderFill;
        static Color ListFill => BaviGui.ListFill;
        static Color RowSeparator => BaviGui.RowSeparator;
        static Color SelectedRow => BaviGui.SelectedRow;
        static Color ToggleOnTint => BaviGui.ToggleOnTint;
        static Color WarningText => BaviGui.WarningText;
        static Color DimText => BaviGui.DimText;
        static Color InsetFill => BaviGui.InsetFill;
        static Color InsetBorder => BaviGui.InsetBorder;
        static Color BadgeFill => BaviGui.BadgeFill;

        static GUIStyle _dotStyle, _limitedPullDown, _iconPillToggle, _iconPillToggleOff, _iconPullDown;

        static GUIStyle NameStyle => BaviGui.NameStyle;
        static GUIStyle DimMiniStyle => BaviGui.DimMiniStyle;
        static GUIStyle DimMiniRightStyle => BaviGui.DimMiniRightStyle;
        static GUIStyle DimLabelStyle => BaviGui.DimLabelStyle;

        static GUIStyle DotStyle => _dotStyle ??= new GUIStyle(EditorStyles.label)
        {
            alignment = TextAnchor.MiddleCenter, padding = new RectOffset(0, 0, 0, 1), normal = { textColor = WarningText }
        };

        static GUIStyle LimitedPullDown => _limitedPullDown ??= new GUIStyle(EditorStyles.miniPullDown)
        {
            normal = { textColor = WarningText }, hover = { textColor = WarningText },
            focused = { textColor = WarningText }, active = { textColor = WarningText }
        };

        static GUIStyle RowNameStyle => BaviGui.RowNameStyle;
        static GUIStyle RowNameBoldStyle => BaviGui.RowNameBoldStyle;
        static GUIStyle BadgeStyle => BaviGui.BadgeStyle;
        static GUIStyle FrameStyle => BaviGui.FrameStyle;
        static GUIStyle BodyStyle => BaviGui.BodyStyle;
        static GUIStyle CardCaptionStyle => BaviGui.CardCaptionStyle;
        static GUIStyle PillToggle => BaviGui.PillToggle;
        static GUIStyle PillToggleOff => BaviGui.PillToggleOff;

        // Pill toggle and pull-down with room for an icon drawn at their left edge.
        const float IconSize = 14f;
        static GUIStyle IconPillToggle => _iconPillToggle ??= new GUIStyle(PillToggle)
        {
            padding = new RectOffset(PillToggle.padding.left + (int)IconSize + 4, PillToggle.padding.right + 2,
                PillToggle.padding.top, PillToggle.padding.bottom)
        };

        static GUIStyle IconPillToggleOff => _iconPillToggleOff ??= new GUIStyle(IconPillToggle)
        {
            normal = { textColor = DimText }, hover = { textColor = DimText }
        };

        static GUIStyle IconPullDown => _iconPullDown ??= new GUIStyle(EditorStyles.miniPullDown)
        {
            padding = new RectOffset(EditorStyles.miniPullDown.padding.left + (int)IconSize + 4, EditorStyles.miniPullDown.padding.right,
                EditorStyles.miniPullDown.padding.top, EditorStyles.miniPullDown.padding.bottom)
        };

        /// <summary>The window's tabs: Unity's large segmented buttons, as the Lighting window uses.</summary>
        static GUIStyle TabStyle => BaviGui.TabStyle;

        /// <summary>A recessed panel inside a card, grouping related tools.</summary>
        static GUIStyle InsetStyle => BaviGui.InsetStyle;

        static GUIStyle PillBadgeStyle => BaviGui.PillBadgeStyle;

        // ── Rectangles ──

        /// <summary>Cuts fixed-width pieces off either end of a row; what is left is the flexible part.</summary>
        struct RowCutter
        {
            Rect _rest;
            public RowCutter(Rect row) { _rest = row; }
            public Rect Rest => _rest;
            public float Width => _rest.width;

            public Rect Left(float width)
            {
                width = Mathf.Min(width, Mathf.Max(0f, _rest.width));
                var piece = new Rect(_rest.x, _rest.y, width, _rest.height);
                float used = Mathf.Min(_rest.width, width + Gap);
                _rest.xMin += used;
                return piece;
            }

            public Rect Right(float width)
            {
                width = Mathf.Min(width, Mathf.Max(0f, _rest.width));
                var piece = new Rect(_rest.xMax - width, _rest.y, width, _rest.height);
                float used = Mathf.Min(_rest.width, width + Gap);
                _rest.xMax -= used;
                return piece;
            }
        }

        /// <summary>A rectangle of the given height centred vertically in <paramref name="r"/>.</summary>
        static Rect Middle(Rect r, float height) =>
            new Rect(r.x, r.y + Mathf.Floor((r.height - height) * 0.5f), r.width, height);

        /// <summary>The width a control needs for its text, plus room for decorations.</summary>
        static float Fit(GUIStyle style, string text, float extra = 0f) =>
            Mathf.Ceil(style.CalcSize(new GUIContent(text)).x + extra);

        static readonly Dictionary<(string, int, GUIStyle), string> _ellipsized = new Dictionary<(string, int, GUIStyle), string>();

        /// <summary>The text shortened with an ellipsis so it fits <paramref name="width"/>.</summary>
        internal static string Ellipsize(string text, GUIStyle style, float width)
        {
            if (string.IsNullOrEmpty(text) || width <= 0f) return string.Empty;
            var key = (text, (int)width, style);
            if (_ellipsized.TryGetValue(key, out var cached)) return cached;
            string result = text;
            var content = new GUIContent(text);
            if (style.CalcSize(content).x > width)
            {
                int low = 0, high = text.Length;
                while (low < high)
                {
                    int mid = (low + high + 1) / 2;
                    content.text = text.Substring(0, mid).TrimEnd() + "…";
                    if (style.CalcSize(content).x <= width) low = mid; else high = mid - 1;
                }
                result = low == 0 ? "…" : text.Substring(0, low).TrimEnd() + "…";
            }
            if (_ellipsized.Count > 2048) _ellipsized.Clear();
            _ellipsized[key] = result;
            return result;
        }

        static void DrawFrame(Rect r)
        {
            if (Event.current.type != EventType.Repaint) return;
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 1f), FrameBorder);
            EditorGUI.DrawRect(new Rect(r.x, r.yMax - 1f, r.width, 1f), FrameBorder);
            EditorGUI.DrawRect(new Rect(r.x, r.y, 1f, r.height), FrameBorder);
            EditorGUI.DrawRect(new Rect(r.xMax - 1f, r.y, 1f, r.height), FrameBorder);
        }

        /// <summary>A header bar with a bottom rule when the section below it is open.</summary>
        static void DrawHeaderBar(Rect r, bool open)
        {
            if (Event.current.type != EventType.Repaint) return;
            EditorGUI.DrawRect(r, HeaderFill);
            if (open) EditorGUI.DrawRect(new Rect(r.x, r.yMax - 1f, r.width, 1f), FrameBorder);
        }

        /// <summary>The foldout arrow of a header bar, cut from the left. Returns the new state.</summary>
        static bool HeaderArrow(ref RowCutter row, bool open) =>
            EditorGUI.Foldout(Middle(row.Left(12f), LineHeight), open, GUIContent.none, true);

        /// <summary>
        /// A header title, cut from the left, that toggles the section when clicked. Its own hit
        /// test consumes the event, so anything sharing the bar is drawn before it.
        /// </summary>
        static bool HeaderTitle(ref RowCutter row, bool open, float titleWidth, GUIContent title, GUIStyle style)
        {
            Rect label = row.Left(titleWidth);
            GUI.Label(Middle(label, LineHeight), title, style);
            Event e = Event.current;
            if (e.type == EventType.MouseDown && e.button == 0 && label.Contains(e.mousePosition))
            {
                open = !open;
                e.Use();
            }
            return open;
        }

        /// <summary>
        /// Foldout arrow plus a clickable title, cut in that order. Returns the new open state;
        /// the rest of the bar is handed back through <paramref name="row"/> for the caller.
        /// </summary>
        static bool HeaderFoldout(ref RowCutter row, bool open, float titleWidth, GUIContent title, GUIStyle style)
        {
            open = HeaderArrow(ref row, open);
            return HeaderTitle(ref row, open, titleWidth, title, style);
        }

        /// <summary>The width a pill with an icon needs for its text.</summary>
        static float IconPillWidth(GUIStyle style, string text) => Fit(style, text, 2f);

        /// <summary>A pill toggle with an icon before its text: pressed and tinted when on, dimmed when off.</summary>
        static bool IconPillToggleButton(Rect r, bool on, GUIContent content, Texture icon)
        {
            Color background = GUI.backgroundColor;
            if (on) GUI.backgroundColor = ToggleOnTint;
            Rect button = Middle(r, LineHeight);
            bool result = GUI.Toggle(button, on, content, on ? IconPillToggle : IconPillToggleOff);
            GUI.backgroundColor = background;
            DrawPillIcon(button, icon, on ? 1f : 0.6f, PillToggle.padding.left);
            return result;
        }

        /// <summary>A pull-down button with an icon before its text. Returns true when clicked.</summary>
        static bool IconPullDownButton(Rect r, GUIContent content, Texture icon)
        {
            Rect button = Middle(r, LineHeight);
            bool clicked = EditorGUI.DropdownButton(button, content, FocusType.Keyboard, IconPullDown);
            DrawPillIcon(button, icon, 1f, EditorStyles.miniPullDown.padding.left);
            return clicked;
        }

        static void DrawPillIcon(Rect button, Texture icon, float alpha, float left)
        {
            if (icon == null || Event.current.type != EventType.Repaint) return;
            var iconRect = new Rect(button.x + left, button.y + Mathf.Floor((button.height - IconSize) * 0.5f), IconSize, IconSize);
            Color color = GUI.color;
            GUI.color = new Color(color.r, color.g, color.b, color.a * alpha);
            GUI.DrawTexture(iconRect, icon, ScaleMode.ScaleToFit);
            GUI.color = color;
        }

        /// <summary>A small rounded label, such as "New", drawn inside a list row.</summary>
        static void PillBadge(Rect r, string text)
        {
            if (Event.current.type != EventType.Repaint) return;
            Rect badge = Middle(r, 14f);
            GUI.DrawTexture(badge, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, BadgeFill, 0f, 4f);
            GUI.Label(badge, text, PillBadgeStyle);
        }

        static float PillBadgeWidth(string text) => Fit(PillBadgeStyle, text, 10f);

        /// <summary>Starts a recessed panel that groups related tools inside a card.</summary>
        static void BeginInset()
        {
            Rect r = EditorGUILayout.BeginVertical(InsetStyle);
            if (Event.current.type != EventType.Repaint) return;
            EditorGUI.DrawRect(r, InsetFill);
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 1f), InsetBorder);
            EditorGUI.DrawRect(new Rect(r.x, r.yMax - 1f, r.width, 1f), InsetBorder);
            EditorGUI.DrawRect(new Rect(r.x, r.y, 1f, r.height), InsetBorder);
            EditorGUI.DrawRect(new Rect(r.xMax - 1f, r.y, 1f, r.height), InsetBorder);
        }

        static void EndInset() => EditorGUILayout.EndVertical();

        /// <summary>A small bold caption with a separator line above it, inside a card body.</summary>
        static void CardCaption(string text, bool first = false)
        {
            if (!first)
            {
                EditorGUILayout.Space(4);
                Rect line = GUILayoutUtility.GetRect(0f, 1f, GUILayout.ExpandWidth(true));
                if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(line, RowSeparator * 3f);
                EditorGUILayout.Space(3);
            }
            Rect r = GUILayoutUtility.GetRect(0f, LineHeight, GUILayout.ExpandWidth(true));
            GUI.Label(r, text, CardCaptionStyle);
        }

        /// <summary>
        /// The Weight Tools card's fixed left column. It holds a block's bold caption on that
        /// block's first row, or an ordinary prefix label on the rows below it, and nothing else.
        /// <see cref="EditorGUIUtility.labelWidth"/> is set to it, so Unity's own prefix labels
        /// are the same column and every row in the card shares one left edge.
        /// </summary>
        internal const float CaptionColumn = 88f;

        /// <summary>The separator between two blocks of a card, without a caption under it.</summary>
        static void BlockRule()
        {
            EditorGUILayout.Space(4);
            Rect line = GUILayoutUtility.GetRect(0f, 1f, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(line, RowSeparator * 3f);
            EditorGUILayout.Space(3);
        }

        /// <summary>
        /// A block's first row: its caption in the caption column, then its buttons, anchored at
        /// the column's right edge and capped so they never stretch to the window's width.
        /// Returns the index clicked, or -1. The caption costs no height of its own.
        /// </summary>
        static int CaptionButtonRow(GUIContent caption, GUIContent[] buttons, float maxButtonWidth, params bool[] enabled)
        {
            var cut = new RowCutter(GUILayoutUtility.GetRect(0f, LineHeight + 4f, GUILayout.ExpandWidth(true)));
            GUI.Label(Middle(cut.Left(CaptionColumn - Gap), LineHeight), caption, CardCaptionStyle);
            return LayOutButtons(cut.Rest, buttons, maxButtonWidth, enabled);
        }

        /// <summary>
        /// What the Weight Tools card takes from the window's width before a block's buttons: its margins and frame
        /// (12 + 2), its body's padding (12), a scroll bar (13) and the caption column with its gap.
        /// </summary>
        const float WeightCardChrome = 12f + 2f + 12f + 13f + CaptionColumn + Gap;

        /// <summary>
        /// <see cref="CaptionButtonRow"/> for four buttons that a narrow window would cut (Lock groups, 2026-11-22: "Lock
        /// Unselected" at 420 px): one row where every button fits its words, else two rows of two, the caption on the
        /// first. Decided from the window's width, not the row's, so the layout pass and the repaint lay out the same rows.
        /// </summary>
        static int CaptionButtonRows(GUIContent caption, GUIContent[] buttons, float maxButtonWidth, params bool[] enabled)
        {
            int count = buttons.Length;
            float widest = 0f;
            for (int i = 0; i < count; i++) widest = Mathf.Max(widest, GUI.skin.button.CalcSize(buttons[i]).x);
            float track = EditorGUIUtility.currentViewWidth - WeightCardChrome;
            if (count < 4 || track >= widest * count + Gap * (count - 1))
                return CaptionButtonRow(caption, buttons, maxButtonWidth, enabled);

            float rowHeight = LineHeight + 4f;
            var cut = new RowCutter(GUILayoutUtility.GetRect(0f, rowHeight * 2f, GUILayout.ExpandWidth(true)));
            Rect head = cut.Left(CaptionColumn - Gap);
            GUI.Label(Middle(new Rect(head.x, head.y, head.width, rowHeight), LineHeight), caption, CardCaptionStyle);
            Rect area = cut.Rest;
            int perRow = (count + 1) / 2;
            // Two columns that split the whole track, so the grid ends where a full row of four above it ends (a critic,
            // 2026-11-22: Selection's four filled the row at 420 px, the locks' grid stopped 60 px short).
            float width = float.MaxValue;
            int clicked = LayOutButtons(new Rect(area.x, area.y, area.width, rowHeight), buttons, 0, perRow, width, enabled);
            int second = LayOutButtons(new Rect(area.x, area.y + rowHeight, area.width, rowHeight), buttons, perRow, count - perRow, width, enabled);
            return clicked >= 0 ? clicked : second;
        }

        /// <summary>
        /// The same row for a block whose settings fold away: an arrow, the caption, the buttons,
        /// and a dim summary of the settings that will run, right-aligned in what is left.
        /// Alt+click a button opens the settings instead of running it, the way an option box
        /// does elsewhere; the arrow is the route that needs no knowing.
        /// </summary>
        static int CaptionFoldRow(GUIContent caption, ref bool open, GUIContent[] buttons,
                                  float maxButtonWidth, string summary, params bool[] enabled)
        {
            var cut = new RowCutter(GUILayoutUtility.GetRect(0f, LineHeight + 4f, GUILayout.ExpandWidth(true)));
            Rect head = cut.Left(CaptionColumn - Gap);
            var arrow = new Rect(head.x, head.y, 12f, head.height);
            var label = new Rect(head.x + 12f, head.y, Mathf.Max(0f, head.width - 12f), head.height);
            open = EditorGUI.Foldout(Middle(arrow, LineHeight), open, GUIContent.none, true);
            GUI.Label(Middle(label, LineHeight), caption, CardCaptionStyle);
            Event e = Event.current;
            if (e.type == EventType.MouseDown && e.button == 0 && label.Contains(e.mousePosition))
            {
                open = !open;
                e.Use();
            }

            int count = buttons.Length;
            float width = Mathf.Min(maxButtonWidth, (cut.Width - Gap * (count - 1)) / count);
            int clicked = LayOutButtons(cut.Left(width * count + Gap * (count - 1)), buttons, maxButtonWidth, enabled);
            if (clicked >= 0 && e.alt) { open = !open; clicked = -1; }

            // Under 40 px the summary would be an ellipsis; both buttons carry it in their
            // tooltips as well, so it is never the only place a folded value can be read.
            if (!string.IsNullOrEmpty(summary) && cut.Width >= 40f)
                GUI.Label(Middle(cut.Rest, LineHeight), Ellipsize(summary, DimMiniRightStyle, cut.Width), DimMiniRightStyle);
            return clicked;
        }

        /// <summary>Row background: a selection band for the active row, a faint rule otherwise.</summary>
        static void DrawRowBackground(Rect row, bool selected)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (selected) EditorGUI.DrawRect(row, SelectedRow);
            EditorGUI.DrawRect(new Rect(row.x, row.yMax - 1f, row.width, 1f), RowSeparator);
        }

        /// <summary>
        /// Equal-width buttons across one row, each optionally disabled. Returns the index
        /// clicked, or -1.
        /// </summary>
        static int ButtonRow(GUIContent[] buttons, params bool[] enabled)
        {
            Rect row = GUILayoutUtility.GetRect(0f, LineHeight + 4f, GUILayout.ExpandWidth(true));
            return LayOutButtons(row, buttons, float.MaxValue, enabled);
        }

        /// <summary>Buttons laid across a track, left-anchored, each capped and each optionally disabled.</summary>
        static int LayOutButtons(Rect track, GUIContent[] buttons, float maxButtonWidth, bool[] enabled) =>
            LayOutButtons(track, buttons, 0, buttons.Length, maxButtonWidth, enabled);

        /// <summary>Buttons <paramref name="first"/> to <paramref name="first"/> + <paramref name="count"/> − 1 across one track; returns the index clicked in <paramref name="buttons"/>, or -1.</summary>
        static int LayOutButtons(Rect track, GUIContent[] buttons, int first, int count, float maxButtonWidth, bool[] enabled)
        {
            float width = Mathf.Min(maxButtonWidth, (track.width - Gap * (count - 1)) / count);
            int clicked = -1;
            for (int k = 0; k < count; k++)
            {
                int i = first + k;
                var r = new Rect(Mathf.Round(track.x + k * (width + Gap)), track.y + 2f, Mathf.Round(width), LineHeight);
                using (new EditorGUI.DisabledScope(i < enabled.Length && !enabled[i]))
                    if (GUI.Button(r, buttons[i])) clicked = i;
            }
            return clicked;
        }
    }
}
