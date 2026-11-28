using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE LOOK EVERY BAVI-GEOMETRY WINDOW SHARES (2.0.90): the Geometry Editor's window, modelled on
    /// Unity's own Inspector. Neutral framed sections with a header bar, one control height, rows laid
    /// out by explicit rectangles so text is never clipped or pushed off centre, colour only for state.
    /// The Mesh Editor's window reads its colours and styles from here, and the transfer windows, the
    /// component inspector and the save review draw with the same pieces, so the tools look alike.
    ///
    /// | Piece | What it draws |
    /// |---|---|
    /// | <see cref="BeginSection"/> / <see cref="EndSection"/> | A card: header bar (fold arrow, a title a size up, a count at most), framed body |
    /// | <see cref="BeginGroup"/> / <see cref="BeginFoldGroup"/> / <see cref="EndGroup"/> | A box of settings inside a card: a caption strip (a size down, its switch at the right), then its rows |
    /// | <see cref="BeginFixedBox"/> | A box that does not fold, for the content its card is shown for |
    /// | <see cref="LabelRow"/> | A setting: its name in the label column, its controls in the control column; a faint rule above it |
    /// | <see cref="Segments"/> | A choice between two or three short options, as joined buttons |
    /// | <see cref="ObjectRow"/> | A picked object (source, root): name, object field, ⋮ |
    /// | <see cref="FixedList"/> | A recessed list of fixed row height with a search field, a height the user drags, and a ⋮ per row |
    /// | <see cref="PillToggleButton"/> | An on/off option as a pill: pressed and blue while on |
    /// | <see cref="PillBadge"/> | A small rounded label inside a row ("New", "Removed") |
    /// | <see cref="RowMenuButton"/> | The ⋮ at a row's right end |
    ///
    /// The rules these pieces carry out are the owner's (Docs/37-ui-design-rules.md): one look reused everywhere,
    /// compact, settings visible, and each element set apart by size, a shift of colour or a border.
    /// </summary>
    public static class BaviGui
    {
        /// <summary>
        /// Shows <paramref name="window"/> modal (it returns when the window closes), then gives the keyboard back to the
        /// window that had it. On Windows, Unity enables its main window again only after a modal window is gone, so for that
        /// moment Windows brought the next application's window to the front (File Explorer, say) and Unity came back a
        /// little later, after the save had run: the owner saw the editor "briefly switch window when saving then refocus"
        /// (2026-11-20; seen in Unity 6 with real clicks). Focusing at once brings Unity back before any work starts.
        /// </summary>
        public static void ShowModal(EditorWindow window)
        {
            EditorWindow before = EditorWindow.focusedWindow;
            window.ShowModalUtility();
            if (before != null && before != window) before.Focus();
        }

        /// <summary>
        /// Call from a modal window's OnDestroy (it is about to close): on Windows the window that owns it (Unity's main
        /// window), disabled while the modal is up, is enabled now, so Windows gives the foreground back to Unity when the
        /// modal closes instead of to the next application's window. Unity enables it itself a moment later; refocusing
        /// after <see cref="ShowModal"/> returned was too late (measured: File Explorer stayed in front through the save).
        /// </summary>
        public static void BeforeModalCloses()
        {
#if UNITY_EDITOR_WIN
            try
            {
                IntPtr modal = GetActiveWindow();
                IntPtr owner = modal != IntPtr.Zero ? GetWindow(modal, 4 /* GW_OWNER */) : IntPtr.Zero;
                if (owner != IntPtr.Zero && !IsWindowEnabled(owner)) EnableWindow(owner, true);
            }
            catch (Exception) { }   // only the foreground on closing depends on it
#endif
        }

#if UNITY_EDITOR_WIN
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetActiveWindow();
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint command);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr window);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool EnableWindow(IntPtr window, bool enable);
#endif

        public const float HeaderHeight = 22f;
        public const float RowHeight = 20f;
        /// <summary>A box's caption strip.</summary>
        public const float CaptionHeight = 20f;
        public const float Gap = 4f;
        public static float LineHeight => EditorGUIUtility.singleLineHeight;

        // ── Colours (dark skin, light skin) ──

        static bool Pro => EditorGUIUtility.isProSkin;
        public static Color FrameBorder => Pro ? new Color(0.10f, 0.10f, 0.10f) : new Color(0.60f, 0.60f, 0.60f);
        public static Color HeaderFill => Pro ? new Color(0.255f, 0.255f, 0.255f) : new Color(0.80f, 0.80f, 0.80f);
        public static Color ListFill => Pro ? new Color(0.215f, 0.215f, 0.215f) : new Color(0.87f, 0.87f, 0.87f);
        public static Color RowSeparator => Pro ? new Color(1f, 1f, 1f, 0.035f) : new Color(0f, 0f, 0f, 0.05f);
        public static Color SelectedRow => Pro ? new Color(0.17f, 0.36f, 0.53f, 0.75f) : new Color(0.23f, 0.45f, 0.69f, 0.35f);
        public static Color ToggleOnTint => Pro ? new Color(0.55f, 0.72f, 1f) : new Color(0.62f, 0.78f, 1f);
        public static Color WarningText => Pro ? new Color(0.96f, 0.76f, 0.30f) : new Color(0.60f, 0.40f, 0.00f);
        public static Color ErrorText => Pro ? new Color(0.95f, 0.45f, 0.40f) : new Color(0.70f, 0.10f, 0.05f);
        public static Color GoodText => Pro ? new Color(0.50f, 0.85f, 0.55f) : new Color(0.10f, 0.50f, 0.15f);
        public static Color DimText => Pro ? new Color(0.62f, 0.62f, 0.62f) : new Color(0.40f, 0.40f, 0.40f);
        public static Color InsetFill => Pro ? new Color(0.225f, 0.225f, 0.225f) : new Color(0.83f, 0.83f, 0.83f);
        /// <summary>A box's body inside a card (2.0.100): a step under the card's body. The Mesh Editor's insets keep <see cref="InsetFill"/>.</summary>
        public static Color BoxBodyFill => Pro ? new Color(0.24f, 0.24f, 0.24f) : new Color(0.78f, 0.78f, 0.78f);
        public static Color InsetBorder => Pro ? new Color(0.145f, 0.145f, 0.145f) : new Color(0.68f, 0.68f, 0.68f);
        public static Color BadgeFill => Pro ? new Color(1f, 1f, 1f, 0.10f) : new Color(0f, 0f, 0f, 0.09f);
        /// <summary>
        /// THE GREY LADDER (2.0.100, the owner: the tops "lack contrast/segregation, it kind of blends together"; three
        /// reviews measured every level at the window's grey or one step from it). From light to dark, dark skin:
        ///
        /// | Level | Grey | Was |
        /// |---|---|---|
        /// | Card header highlight | 0.40 | 0.33 |
        /// | Card header | 0.335 | 0.285 |
        /// | Box caption strip | 0.30 | 0.235 (the window's grey: a closed box read as an empty outline) |
        /// | Card body, the window's own rows | 0.27 | none (the window's grey: a card was only its 1 px frame) |
        /// | Box body | 0.24 | 0.215 in 2.0.100, 0.205 before |
        /// | Mesh Editor inset | 0.225 | 0.205 |
        /// | Window, the gaps between cards | Unity's (0.22) | |
        /// | List | 0.215 | 0.18 in 2.0.100, 0.19 before |
        /// | A box's or a list's border | 0.145 | 0.13 |
        ///
        /// A second review measured the first ladder (0.315 / 0.285 / 0.26) at 6 to 7 grey levels a step, too few to read
        /// a card as a panel; these are about 10. Counts on a header bar are brighter (0.72) than counts in a body, so
        /// they keep their contrast on the lighter bar.
        ///
        /// 2.0.102, the owner: the darkest parts (a list's, a box's background) were "a bit too dark providing too much
        /// contrast that makes it hard for the human eye to focus". Lists and boxes were lifted to the window's grey and a
        /// step above it; the light side of the ladder stays, and the border keeps a list apart from its box.
        ///
        /// Grey only: colour stays for state (Docs/37).
        /// </summary>
        public static Color CardHeaderFill => Pro ? new Color(0.335f, 0.335f, 0.335f) : new Color(0.88f, 0.88f, 0.88f);
        public static Color CardHeaderLight => Pro ? new Color(0.40f, 0.40f, 0.40f) : new Color(0.96f, 0.96f, 0.96f);
        /// <summary>A card's body: a step above the window, so a card reads as a panel and not as its frame alone.</summary>
        public static Color CardBodyFill => Pro ? new Color(0.27f, 0.27f, 0.27f) : new Color(0.82f, 0.82f, 0.82f);
        /// <summary>A box's caption strip: between the card's body and its header, lighter than the box under it.</summary>
        public static Color CaptionFill => Pro ? new Color(0.30f, 0.30f, 0.30f) : new Color(0.86f, 0.86f, 0.86f);
        /// <summary>A heading's rule: a light line, so it never reads as a card's dark edge.</summary>
        public static Color HeadingRule => Pro ? new Color(0.42f, 0.42f, 0.42f) : new Color(0.55f, 0.55f, 0.55f);
        /// <summary>Titles (headings, cards): a step brighter than the setting names (Unity's label grey).</summary>
        public static Color TitleText => Pro ? new Color(0.86f, 0.86f, 0.86f) : new Color(0.10f, 0.10f, 0.10f);
        /// <summary>A count on a header bar: brighter than <see cref="DimText"/>, as the bar is lighter than a body.</summary>
        public static Color HeaderCountText => Pro ? new Color(0.72f, 0.72f, 0.72f) : new Color(0.32f, 0.32f, 0.32f);

        static GUIStyle _headerCount;
        /// <summary>A header bar's count, right-aligned (2.0.100).</summary>
        public static GUIStyle HeaderCountStyle => _headerCount ??= new GUIStyle(DimMiniRightStyle) { normal = { textColor = HeaderCountText } };
        /// <summary>The faint rule between two settings rows.</summary>
        public static Color RowRule => Pro ? new Color(1f, 1f, 1f, 0.085f) : new Color(0f, 0f, 0f, 0.10f);
        public static Color WarningFill => Pro ? new Color(0.96f, 0.76f, 0.30f, 0.10f) : new Color(0.85f, 0.60f, 0.10f, 0.16f);

        // ── Styles (made on first use: EditorStyles is not ready during type set-up) ──

        static GUIStyle _nameStyle, _dimMiniStyle, _dimMiniRightStyle, _dimLabelStyle, _rowNameStyle, _rowNameBoldStyle,
            _badgeStyle, _frameStyle, _bodyStyle, _cardCaptionStyle, _pillToggle, _pillToggleOff,
            _pillBadgeStyle, _wrappedDimMini, _primaryButton, _cardTitleStyle, _boxCaptionStyle, _warningMini, _warningStrip;

        /// <summary>
        /// A card's title: bold and a size up from the settings (13 px; 2.0.95, the owner: "everything reads as the
        /// same"). The hierarchy is card title 13 bold, box caption 11 bold, setting name 12, unit or count 10 grey.
        /// </summary>
        public static GUIStyle CardTitleStyle => _cardTitleStyle ??= new GUIStyle(EditorStyles.boldLabel)
        {
            fontSize = 13, alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip, padding = new RectOffset(0, 0, 0, 0),
            normal = { textColor = TitleText }, hover = { textColor = TitleText },
        };

        static GUIStyle _headingStyle;
        /// <summary>A heading above a run of cards (2.0.100): two sizes above a card's title, so the level shows before the words.</summary>
        public static GUIStyle HeadingStyle => _headingStyle ??= new GUIStyle(EditorStyles.boldLabel)
        {
            fontSize = 15, alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip, padding = new RectOffset(0, 0, 0, 0),
            normal = { textColor = TitleText }, hover = { textColor = TitleText },
        };

        /// <summary>A heading's row (2.0.100: 26 px; it was a card header's 22).</summary>
        public const float HeadingHeight = 26f;

        /// <summary>A box's caption, on its strip: bold and a size down from the settings in it.</summary>
        public static GUIStyle BoxCaptionStyle => _boxCaptionStyle ??= new GUIStyle(EditorStyles.boldLabel)
        {
            fontSize = 11, alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip, padding = new RectOffset(0, 0, 0, 0)
        };

        /// <summary>A short line in the warning colour: why something cannot be used.</summary>
        public static GUIStyle WarningMiniStyle => _warningMini ??= new GUIStyle(EditorStyles.miniLabel)
        {
            alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip, normal = { textColor = WarningText }
        };

        static GUIStyle WarningStripStyle => _warningStrip ??= new GUIStyle(EditorStyles.miniLabel)
        {
            wordWrap = true, padding = new RectOffset(24, 6, 3, 3), normal = { textColor = WarningText }
        };

        /// <summary>A section's or a mesh's name: bold, the most legible thing on its row.</summary>
        public static GUIStyle NameStyle => _nameStyle ??= new GUIStyle(EditorStyles.boldLabel)
        {
            alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip, padding = new RectOffset(0, 0, 0, 0)
        };

        /// <summary>A short grey reminder: counts, summaries, what a value means.</summary>
        public static GUIStyle DimMiniStyle => _dimMiniStyle ??= new GUIStyle(EditorStyles.miniLabel)
        {
            alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip, normal = { textColor = DimText }
        };

        public static GUIStyle DimMiniRightStyle => _dimMiniRightStyle ??= new GUIStyle(EditorStyles.miniLabel)
        {
            alignment = TextAnchor.MiddleRight, clipping = TextClipping.Clip, normal = { textColor = DimText }
        };

        /// <summary>A wrapped grey note under a setting: one sentence, never a wall of text.</summary>
        public static GUIStyle WrappedDimMiniStyle => _wrappedDimMini ??= new GUIStyle(EditorStyles.miniLabel)
        {
            wordWrap = true, normal = { textColor = DimText }
        };

        public static GUIStyle DimLabelStyle => _dimLabelStyle ??= new GUIStyle(EditorStyles.label)
        {
            alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip, normal = { textColor = DimText }
        };

        public static GUIStyle RowNameStyle => _rowNameStyle ??= new GUIStyle(EditorStyles.label)
        {
            alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip, padding = new RectOffset(2, 2, 0, 0)
        };

        public static GUIStyle RowNameBoldStyle => _rowNameBoldStyle ??= new GUIStyle(RowNameStyle) { fontStyle = FontStyle.Bold };

        public static GUIStyle BadgeStyle => _badgeStyle ??= new GUIStyle(EditorStyles.miniLabel)
        {
            alignment = TextAnchor.MiddleCenter, normal = { textColor = DimText }, padding = new RectOffset(0, 0, 0, 0)
        };

        /// <summary>A section: 1 px frame, no inner padding (the header bar touches the frame).</summary>
        public static GUIStyle FrameStyle => _frameStyle ??= new GUIStyle
        {
            padding = new RectOffset(1, 1, 1, 1), margin = new RectOffset(0, 0, 0, 0)
        };

        public static GUIStyle BodyStyle => _bodyStyle ??= new GUIStyle { padding = new RectOffset(6, 6, 4, 4) };

        public static GUIStyle CardCaptionStyle => _cardCaptionStyle ??= new GUIStyle(EditorStyles.boldLabel)
        {
            alignment = TextAnchor.MiddleLeft, padding = new RectOffset(0, 0, 0, 0)
        };

        public static GUIStyle PillToggle => _pillToggle ??= new GUIStyle(EditorStyles.miniButton)
        {
            alignment = TextAnchor.MiddleCenter, fixedHeight = 0, margin = new RectOffset(0, 0, 0, 0)
        };

        public static GUIStyle PillToggleOff => _pillToggleOff ??= new GUIStyle(PillToggle)
        {
            normal = { textColor = DimText }, hover = { textColor = DimText }
        };

        static GUIStyle _tabStyle, _insetStyle;

        /// <summary>Tabs: Unity's large segmented buttons, as the Lighting window uses (the Mesh Editor's tabs).</summary>
        public static GUIStyle TabStyle => _tabStyle ??= GUI.skin.FindStyle("LargeButton") != null
            ? new GUIStyle(GUI.skin.FindStyle("LargeButton"))
            : new GUIStyle(EditorStyles.miniButton) { fixedHeight = 0 };

        /// <summary>The Mesh Editor's recessed panel inside a card.</summary>
        public static GUIStyle InsetStyle => _insetStyle ??= new GUIStyle
        {
            padding = new RectOffset(8, 8, 5, 7), margin = new RectOffset(0, 0, 0, 0)
        };

        public static GUIStyle PillBadgeStyle => _pillBadgeStyle ??= new GUIStyle(EditorStyles.miniLabel)
        {
            alignment = TextAnchor.MiddleCenter, padding = new RectOffset(0, 0, 0, 0),
            fontStyle = FontStyle.Bold, normal = { textColor = DimText }
        };

        /// <summary>The one button a window is for (Transfer, Save): bold, a little taller.</summary>
        public static GUIStyle PrimaryButtonStyle => _primaryButton ??= new GUIStyle(GUI.skin.button)
        {
            fontStyle = FontStyle.Bold, fixedHeight = 0
        };

        // ── Rectangles and text ──

        /// <summary>A rectangle of the given height centred vertically in <paramref name="r"/>.</summary>
        public static Rect Middle(Rect r, float height) =>
            new Rect(r.x, r.y + Mathf.Floor((r.height - height) * 0.5f), r.width, height);

        /// <summary>The width a control needs for its text, plus room for decorations. CalcSize includes padding.</summary>
        public static float Fit(GUIStyle style, string text, float extra = 0f) =>
            Mathf.Ceil(style.CalcSize(new GUIContent(text)).x + extra);

        static readonly Dictionary<(string, int, GUIStyle), string> _ellipsized = new Dictionary<(string, int, GUIStyle), string>();

        /// <summary>The text shortened with an ellipsis so it fits <paramref name="width"/>.</summary>
        public static string Ellipsize(string text, GUIStyle style, float width)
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

        static readonly Dictionary<(string, int, GUIStyle), string> _ellipsizedStart = new Dictionary<(string, int, GUIStyle), string>();

        /// <summary>
        /// The text shortened at its start ("…/Outfit/Shirt separated 1") so it fits <paramref name="width"/>:
        /// for a path, whose last folders say the most.
        /// </summary>
        public static string EllipsizeStart(string text, GUIStyle style, float width)
        {
            if (string.IsNullOrEmpty(text) || width <= 0f) return string.Empty;
            var key = (text, (int)width, style);
            if (_ellipsizedStart.TryGetValue(key, out var cached)) return cached;
            string result = text;
            var content = new GUIContent(text);
            if (style.CalcSize(content).x > width)
            {
                int low = 0, high = text.Length;
                while (low < high)
                {
                    int mid = (low + high + 1) / 2;
                    content.text = "…" + text.Substring(text.Length - mid).TrimStart();
                    if (style.CalcSize(content).x <= width) low = mid; else high = mid - 1;
                }
                result = low == 0 ? "…" : "…" + text.Substring(text.Length - low).TrimStart();
            }
            if (_ellipsizedStart.Count > 2048) _ellipsizedStart.Clear();
            _ellipsizedStart[key] = result;
            return result;
        }

        /// <summary>
        /// A label shortened with "…" to its rectangle; the full text goes to the tooltip when it was
        /// shortened (or <paramref name="tooltip"/> when given).
        /// </summary>
        public static void FittedLabel(Rect r, string text, GUIStyle style, string tooltip = null)
        {
            string shown = Ellipsize(text, style, r.width);
            string tip = tooltip ?? (shown == text ? null : text);
            GUI.Label(r, Tip(r, tip == null ? new GUIContent(shown) : new GUIContent(shown, tip)), style);
        }

        // ── Frames, bars, rows ──

        public static void DrawFrame(Rect r)
        {
            if (Event.current.type != EventType.Repaint) return;
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 1f), FrameBorder);
            EditorGUI.DrawRect(new Rect(r.x, r.yMax - 1f, r.width, 1f), FrameBorder);
            EditorGUI.DrawRect(new Rect(r.x, r.y, 1f, r.height), FrameBorder);
            EditorGUI.DrawRect(new Rect(r.xMax - 1f, r.y, 1f, r.height), FrameBorder);
        }

        /// <summary>A card's panel (2.0.100): its body fill inside the 1 px frame, so the card stands off the window.</summary>
        public static void DrawCardPanel(Rect frame)
        {
            if (Event.current.type != EventType.Repaint) return;
            EditorGUI.DrawRect(new Rect(frame.x + 1f, frame.y + 1f, frame.width - 2f, frame.height - 2f), CardBodyFill);
            DrawFrame(frame);
        }

        /// <summary>A card's header bar: its fill, a highlight along the top, a bottom rule when the card is open.</summary>
        public static void DrawHeaderBar(Rect r, bool open)
        {
            if (Event.current.type != EventType.Repaint) return;
            EditorGUI.DrawRect(r, CardHeaderFill);
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 1f), CardHeaderLight);
            if (open) EditorGUI.DrawRect(new Rect(r.x, r.yMax - 1f, r.width, 1f), FrameBorder);
        }

        /// <summary>The foldout arrow of a header bar, cut from the left. Returns the new state.</summary>
        public static bool HeaderArrow(ref RowCutter row, bool open) =>
            EditorGUI.Foldout(Middle(row.Left(12f), LineHeight), open, GUIContent.none, true);

        // ── Hints in the window (2.0.94) ──
        // The save review is modal, and Unity's floating tooltips over a modal window stayed up after the
        // mouse left (the owner, 2.0.91; asked again in 2.0.94 to make sure it cannot happen). Inside a
        // HintScope these helpers give no control a tooltip: the tooltip of the control under the mouse is
        // kept in HintText, and the window draws it in a line of its own. No floating tooltip, none to stick.

        static int _hintDepth;
        static string _hint;

        /// <summary>Test hook: the event the hint helpers read in place of Event.current (which only a GUI pass sets).</summary>
        internal static Event EventOverride;
        static Event CurrentEvent => EventOverride ?? Event.current;

        /// <summary>Open a hint scope for one OnGUI pass; a repaint starts it with no hint.</summary>
        public static IDisposable HintScope()
        {
            _hintDepth++;
            Event e = CurrentEvent;
            if (e != null && e.type == EventType.Repaint) _hint = null;
            return new HintScopeEnd();
        }

        sealed class HintScopeEnd : IDisposable
        {
            bool _done;
            public void Dispose()
            {
                if (_done) return;
                _done = true;
                _hintDepth = Math.Max(0, _hintDepth - 1);
            }
        }

        /// <summary>True inside a <see cref="HintScope"/>: tooltips become the window's hint line.</summary>
        public static bool HintsInWindow => _hintDepth > 0;

        /// <summary>The tooltip of the control under the mouse at the last repaint, or null.</summary>
        public static string HintText => _hint;

        /// <summary>
        /// <paramref name="content"/> as given; inside a hint scope, without its tooltip, which becomes the
        /// hint while the mouse is over <paramref name="r"/>.
        /// </summary>
        public static GUIContent Tip(Rect r, GUIContent content)
        {
            if (_hintDepth == 0 || content == null || string.IsNullOrEmpty(content.tooltip)) return content;
            Hint(r, content.tooltip);
            return content.image != null ? new GUIContent(content.text, content.image) : new GUIContent(content.text);
        }

        /// <summary>Inside a hint scope: <paramref name="tip"/> is the hint while the mouse is over <paramref name="r"/>.</summary>
        public static void Hint(Rect r, string tip)
        {
            if (_hintDepth == 0 || string.IsNullOrEmpty(tip)) return;
            Event e = CurrentEvent;
            if (e != null && e.type == EventType.Repaint && r.Contains(e.mousePosition)) _hint = tip;
        }

        /// <summary>
        /// A header title, cut from the left, that toggles the section when clicked. Its own hit
        /// test consumes the event, so anything sharing the bar is drawn before it.
        /// </summary>
        public static bool HeaderTitle(ref RowCutter row, bool open, float titleWidth, GUIContent title, GUIStyle style)
        {
            Rect label = row.Left(titleWidth);
            GUI.Label(Middle(label, LineHeight), Tip(label, title), style);
            Event e = Event.current;
            if (e.type == EventType.MouseDown && e.button == 0 && label.Contains(e.mousePosition))
            {
                open = !open;
                e.Use();
            }
            return open;
        }

        /// <summary>Foldout arrow plus a clickable title, cut in that order. Returns the new open state.</summary>
        public static bool HeaderFoldout(ref RowCutter row, bool open, float titleWidth, GUIContent title, GUIStyle style)
        {
            open = HeaderArrow(ref row, open);
            return HeaderTitle(ref row, open, titleWidth, title, style);
        }

        /// <summary>Row background: a selection band for the active row, a faint rule otherwise.</summary>
        public static void DrawRowBackground(Rect row, bool selected)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (selected) EditorGUI.DrawRect(row, SelectedRow);
            EditorGUI.DrawRect(new Rect(row.x, row.yMax - 1f, row.width, 1f), RowSeparator);
        }

        static GUIContent _menuIcon;
        /// <summary>The ⋮ icon Unity uses for "more actions".</summary>
        public static GUIContent MenuIcon => _menuIcon ??= EditorGUIUtility.TrIconContent("_Menu", "More actions for this row");

        static GUIStyle _iconButton;
        static GUIStyle IconButtonStyle => _iconButton ??= new GUIStyle(EditorStyles.iconButton) { alignment = TextAnchor.MiddleCenter };

        /// <summary>The ⋮ at a row's right end (18 px). True when clicked: the caller shows its menu.</summary>
        public static bool RowMenuButton(Rect r, string tooltip = null)
        {
            var content = tooltip == null ? MenuIcon : new GUIContent(MenuIcon.image, tooltip);
            return GUI.Button(Middle(r, 16f), Tip(r, content), IconButtonStyle);
        }

        /// <summary>
        /// The first of Unity's built-in editor icons named in <paramref name="names"/> that this Unity has, or null. A name
        /// it lacks is skipped quietly: <c>IconContent</c> alone logs "Unable to load the icon" as an error (2026-11-28, Unity 6
        /// has no 'winbtn_win_close'). The image is <c>IconContent</c>'s, so the skin's and the screen's variant is used.
        /// Only for icons <c>FindTexture</c> finds (an asset type's icon, such as "Mesh Icon", it does not).
        /// </summary>
        public static Texture EditorIcon(params string[] names)
        {
            foreach (string name in names)
                if (!string.IsNullOrEmpty(name) && EditorGUIUtility.FindTexture(name) != null)
                    return EditorGUIUtility.IconContent(name).image;
            return null;
        }

        // 2.0.112 (the owner: a remove item in a drop-down menu is clunky, and few users know Del): a row's own remove
        // and bring-back buttons, 18 px, just left of its ⋮. Drawn icons, no colour (colour only for state).
        static Texture _removeIcon, _restoreIcon;
        // Unity 6 has no 'winbtn_win_close' (2026-11-28): its CrossIcon there; 2022 keeps the window close cross it had.
        static Texture RemoveIcon => _removeIcon ??= EditorIcon("winbtn_win_close", "CrossIcon");
        static Texture RestoreIcon => _restoreIcon ??= EditorGUIUtility.IconContent("Refresh").image;

        /// <summary>A row's ✕ (18 px; take the row off, or leave it out). True when clicked.</summary>
        public static bool RowRemoveButton(Rect r, string tooltip) => RowIconButton(r, RemoveIcon, "×", tooltip);

        /// <summary>A row's ↺ (18 px; bring back a row that was left out). True when clicked.</summary>
        public static bool RowRestoreButton(Rect r, string tooltip) => RowIconButton(r, RestoreIcon, "↺", tooltip);

        /// <summary>
        /// A framed button with Unity's refresh icon at its full 16 px (2.1.0, the owner: the Mask row's refresh icon
        /// "appears too small"; a mini button's padding shrank it to about 10 px). Give it about 24 by <see cref="LineHeight"/>.
        /// </summary>
        public static bool RefreshButton(Rect r, string tooltip)
        {
            bool clicked = GUI.Button(r, new GUIContent(string.Empty, tooltip), EditorStyles.miniButton);
            if (Event.current.type == EventType.Repaint && RestoreIcon != null)
                GUI.DrawTexture(new Rect(Mathf.Round(r.center.x - 8f), Mathf.Round(r.center.y - 8f), 16f, 16f), RestoreIcon, ScaleMode.ScaleToFit);
            return clicked;
        }

        // 2.1.0, Active shapes: a heading's + (Unity's own plus icon), beside its ⋮.
        static Texture _addIcon;
        static Texture AddIcon => _addIcon ??= EditorGUIUtility.IconContent("Toolbar Plus").image;

        /// <summary>A heading's + (18 px; opens a menu of things to add). True when clicked.</summary>
        public static bool RowAddButton(Rect r, string tooltip) => RowIconButton(r, AddIcon, "+", tooltip);

        static bool RowIconButton(Rect r, Texture icon, string fallback, string tooltip)
        {
            var content = icon != null ? new GUIContent(icon, tooltip) : new GUIContent(fallback, tooltip);
            return GUI.Button(Middle(r, 16f), Tip(r, content), IconButtonStyle);
        }

        // ── Sections ──

        /// <summary>
        /// Start a section (card): a header bar with a fold arrow and the title (13 px bold), at most a count at its
        /// right (a list's "5 of 40 ticked"; never a summary of settings, Docs/37 rule 5), and a framed body when
        /// open. Always pair with <see cref="EndSection"/>, passing the returned state.
        /// </summary>
        public static bool BeginSection(bool open, GUIContent title, string count = null) =>
            BeginSection(open, title, count, null);

        /// <param name="headerRight">
        /// Draws controls at the bar's right end (pull-downs, buttons, ⋮) by cutting from the right of the
        /// <see cref="RowCutter"/> it is given; drawn before the title, whose click test consumes the event.
        /// </param>
        /// <param name="headerLeft">Draws controls right of the arrow, before the title (a group's tick).</param>
        /// <param name="countIsProblem">The count is why something is skipped: drawn in the warning colour.</param>
        public static bool BeginSection(bool open, GUIContent title, string count, HeaderControls headerRight,
            HeaderControls headerLeft = null, bool countIsProblem = false)
        {
            ResetRows(_boxContext);   // a box never spans cards; a pass cut short (ExitGUI) must not leave one open
            _afterCard = false;
            Rect frame = EditorGUILayout.BeginVertical(FrameStyle);
            DrawCardPanel(frame);
            Rect bar = GUILayoutUtility.GetRect(0f, HeaderHeight, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint) LastHeaderRect = bar;
            DrawHeaderBar(bar, open);
            var row = new RowCutter(new Rect(bar.x + 4f, bar.y, bar.width - 10f, bar.height));
            headerRight?.Invoke(ref row);
            open = HeaderArrow(ref row, open);
            headerLeft?.Invoke(ref row);
            float titleWidth = Mathf.Min(Fit(CardTitleStyle, title.text, 2f), Mathf.Max(0f, row.Width - Gap));
            open = HeaderTitle(ref row, open, titleWidth, title, CardTitleStyle);
            if (!string.IsNullOrEmpty(count) && row.Width >= 40f)
                FittedLabel(Middle(row.Rest, LineHeight), count, countIsProblem ? Tinted(DimMiniRightStyle, WarningText) : HeaderCountStyle, count);
            if (open) EditorGUILayout.BeginVertical(BodyStyle);
            return open;
        }

        /// <summary>The header bar of the card begun last (at the last repaint): where a popup for it opens.</summary>
        public static Rect LastHeaderRect { get; private set; }

        /// <summary>Ends a section begun with <see cref="BeginSection(bool, GUIContent, string)"/>.</summary>
        public static void EndSection(bool open)
        {
            if (open) EditorGUILayout.EndVertical();
            EditorGUILayout.EndVertical();
            EditorGUILayout.Space(CardGap);
            ResetRows(_boxContext);
            _afterCard = true;
        }

        /// <summary>The space between two cards: wider than any space inside a card, so a card's end reads as its end (2.0.100: 8 px, was 6).</summary>
        public const float CardGap = 8f;

        /// <summary>The space a heading adds above itself after a card (2.0.100): a heading opens a run, the gap closes the last one.</summary>
        public const float HeadingGap = 8f;

        // A card or the window's rows ended last: the next heading takes HeadingGap above itself.
        static bool _afterCard;

        /// <summary>Header controls drawn at a section bar's right end.</summary>
        public delegate void HeaderControls(ref RowCutter row);

        /// <summary>A section that cannot fold: the bar and the framed body. Pair with <see cref="EndSection"/>(true).</summary>
        public static void BeginFixedSection(GUIContent title, string count = null, HeaderControls headerRight = null)
        {
            ResetRows(_boxContext);
            _afterCard = false;
            Rect frame = EditorGUILayout.BeginVertical(FrameStyle);
            DrawCardPanel(frame);
            Rect bar = GUILayoutUtility.GetRect(0f, HeaderHeight, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint) LastHeaderRect = bar;
            DrawHeaderBar(bar, true);
            var row = new RowCutter(new Rect(bar.x + 6f, bar.y, bar.width - 12f, bar.height));
            headerRight?.Invoke(ref row);
            float titleWidth = Mathf.Min(Fit(CardTitleStyle, title.text, 2f), row.Width);
            Rect titleRect = row.Left(titleWidth);
            GUI.Label(Middle(titleRect, LineHeight), Tip(titleRect, title), CardTitleStyle);
            if (!string.IsNullOrEmpty(count) && row.Width >= 40f)
                FittedLabel(Middle(row.Rest, LineHeight), count, HeaderCountStyle, count);
            EditorGUILayout.BeginVertical(BodyStyle);
        }

        /// <summary>How far a heading's or the master bar's controls stay off the right edge: a card header's inset, so
        /// they sit in the column of the cards' ⋮ (2.0.101; a review measured the heading's "?" 7 px right of it).</summary>
        public const float HeaderRightInset = 6f;

        /// <summary>
        /// A heading above a run of cards (the component's "Groups", a window's "Settings"): the title, controls at the
        /// right, and a rule under it; no frame, so the cards under it are not nested one level deeper.
        ///
        /// 2.0.101: no count (the owner: "loose with unnecessary information"; the cards under it show the same), the
        /// controls end in the column of the cards' ⋮, and sit 2 px lower so their text shares the title's baseline.
        /// </summary>
        public static void Heading(GUIContent title, HeaderControls right = null)
        {
            bool afterCard = _afterCard;
            ResetRows(_boxContext);
            // 2.0.100: a size above everything under it (15 px), more room above it than between two cards, and a light
            // rule under it, where it had a card's title style and a dark rule that read as another card's edge.
            if (afterCard) EditorGUILayout.Space(HeadingGap);
            Rect r = GUILayoutUtility.GetRect(0f, HeadingHeight, GUILayout.ExpandWidth(true));
            var controls = new RowCutter(new Rect(r.x, r.y + 2f, r.width - HeaderRightInset, r.height - 2f));
            right?.Invoke(ref controls);
            var titleRect = new Rect(r.x, r.y, Mathf.Min(Fit(HeadingStyle, title.text, 2f), controls.Width), r.height - 2f);
            GUI.Label(Middle(titleRect, HeadingHeight - 4f), Tip(titleRect, title), HeadingStyle);
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(new Rect(r.x, r.yMax - 1f, r.width, 1f), HeadingRule);
            EditorGUILayout.Space(4f);
        }

        static GUIStyle _subHeadingStyle;
        static GUIStyle SubHeadingStyle => _subHeadingStyle ??= new GUIStyle(EditorStyles.boldLabel) { fontSize = 12, normal = { textColor = TitleText } };

        /// <summary>
        /// A heading inside a card (2.1.0, twelfth round): the window's Settings and Result, a level under the card's title
        /// (12 px bold over the headings' light rule: a step above an 11 px box caption, a critic), for a component group, whose card holds what a window spreads over
        /// several cards. Rule 10: the card title stays the larger.
        /// </summary>
        public static void SubHeading(GUIContent title, HeaderControls right = null)
        {
            ResetRows(_boxContext);
            EditorGUILayout.Space(6f);
            Rect r = GUILayoutUtility.GetRect(0f, 18f, GUILayout.ExpandWidth(true));
            // Controls at the right (2.1.0: a component group's preset, as the window's Settings heading has it).
            var controls = new RowCutter(new Rect(r.x, r.y, r.width, r.height - 2f));
            right?.Invoke(ref controls);
            var titleRect = new Rect(r.x + 2f, r.y, Mathf.Min(Fit(SubHeadingStyle, title.text, 2f), Mathf.Max(0f, controls.Width - 2f)), r.height - 2f);
            GUI.Label(titleRect, Tip(titleRect, title), SubHeadingStyle);
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(new Rect(r.x, r.yMax - 1f, r.width, 1f), HeadingRule);
            EditorGUILayout.Space(3f);
        }

        /// <summary>The master bar's height: taller than a card header (22), so it is the first thing read.</summary>
        public const float MasterBarHeight = 30f;

        static GUIStyle _masterTitle, _masterSwitch, _masterStatus;
        static GUIStyle MasterTitleStyle => _masterTitle ??= new GUIStyle(CardTitleStyle) { clipping = TextClipping.Clip };
        // 1 px down: the review measured its text a pixel above the name's and the status's.
        static GUIStyle MasterSwitchStyle => _masterSwitch ??= new GUIStyle(PillToggle)
        {
            fontSize = 12, fontStyle = FontStyle.Bold, contentOffset = new Vector2(0f, 1f),
        };
        static GUIStyle MasterStatusStyle => _masterStatus ??= new GUIStyle(EditorStyles.label)
        {
            alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip, normal = { textColor = HeaderCountText },
        };

        /// <summary>The master switch's size: a size up from <see cref="SwitchWidth"/> × a line, used by the master bar only.</summary>
        public const float MasterSwitchWidth = 56f, MasterSwitchHeight = 22f;

        /// <summary>
        /// THE MASTER BAR (2.0.101, the owner: Run at build "looks too small … it is essentially the master switch that
        /// turns the build on/off"). The component's one switch that everything under it depends on, drawn a level above
        /// the cards:
        ///
        ///     ┌────────────────────────────────────────────────────────────────┐ 30 px, a card header's fill and highlight
        ///     │ Run at build        [  On  ]  Runs 3 groups at upload         ?  │ 13 px bold, a 56 × 22 switch, the status
        ///     └────────────────────────────────────────────────────────────────┘
        ///
        /// | Part | Why |
        /// |---|---|
        /// | The name in a card's title style, in the label column | It names the whole component's state, not one setting |
        /// | A larger switch in the control column, not a wide button holding the name | Docs/37 rule 7: on/off is a switch; size sets it apart (rule 4) |
        /// | The status beside it, in the colour of <paramref name="state"/> | What the switch does now, in words: how many groups run, or that the upload transfers nothing |
        /// | The cards under it keep their brightness while off | Groups are edited while the build is off; dimming is for controls that cannot be used |
        ///
        /// <paramref name="right"/> cuts controls from the right end (the help), in the column of the cards' ⋮. Where the
        /// status does not fit (a narrow inspector) <paramref name="shortStatus"/> is shown, cut short with "…" when even
        /// that does not fit; the whole status is the tooltip.
        /// </summary>
        public static void MasterSwitchBar(SerializedProperty prop, GUIContent label, string status, StatusKind state,
            HeaderControls right = null, string shortStatus = null)
        {
            ResetRows(_boxContext);
            Rect r = GUILayoutUtility.GetRect(0f, MasterBarHeight, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(r, CardHeaderFill);
                EditorGUI.DrawRect(new Rect(r.x + 1f, r.y + 1f, r.width - 2f, 1f), CardHeaderLight);
                DrawFrame(r);
            }
            // The card's frame and body padding (1 + 6) on the left, a card header's inset on the right.
            var row = new RowCutter(new Rect(r.x + 7f, r.y + 1f, r.width - 7f - HeaderRightInset, r.height - 2f));
            right?.Invoke(ref row);
            Rect name = row.Left(Mathf.Min(LabelInBox(EditorGUIUtility.labelWidth), row.Width));
            GUI.Label(Middle(name, LineHeight), Tip(name, label), MasterTitleStyle);

            Rect sw = Middle(row.Left(Mathf.Min(MasterSwitchWidth, row.Width)), MasterSwitchHeight);
            // The name and the switch: a right-click on either gives the prefab's Revert / Apply.
            EditorGUI.BeginProperty(new Rect(name.x, sw.y, sw.xMax - name.x, sw.height), GUIContent.none, prop);
            EditorGUI.BeginChangeCheck();
            bool on = prop.boolValue;
            Color background = GUI.backgroundColor;
            if (on) GUI.backgroundColor = ToggleOnTint;
            bool now = GUI.Toggle(sw, on, Tip(sw, new GUIContent(on ? "On" : "Off", label.tooltip)), MasterSwitchStyle);
            GUI.backgroundColor = background;
            if (EditorGUI.EndChangeCheck()) prop.boolValue = now;
            EditorGUI.EndProperty();

            row.Left(8f);
            if (!string.IsNullOrEmpty(status) && row.Width >= 40f)
            {
                GUIStyle style = state switch
                {
                    StatusKind.Warning => Tinted(MasterStatusStyle, WarningText),
                    StatusKind.Error => Tinted(MasterStatusStyle, ErrorText),
                    StatusKind.Waiting => Tinted(MasterStatusStyle, DimText),
                    _ => MasterStatusStyle,
                };
                string shown = shortStatus != null && Fit(style, status) > row.Width ? shortStatus : status;
                FittedLabel(Middle(row.Rest, LineHeight), shown, style, status);
            }
            EditorGUILayout.Space(CardGap);
            ResetRows(_boxContext);
            _afterCard = true;
        }

        /// <summary>
        /// The bar pinned at a window's foot (one look for every transfer window): the status at the left, in the colour
        /// of <paramref name="state"/>, and the window's one primary button at the right. True when it was clicked.
        /// </summary>
        public static bool RunBar(Rect r, GUIContent button, bool enabled, string status, StatusKind state)
        {
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(r, HeaderFill);
                EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 1f), FrameBorder);
            }
            var row = new RowCutter(new Rect(r.x + 8f, r.y + 1f, r.width - 16f, r.height - 1f));
            Rect b = row.Right(Fit(PrimaryButtonStyle, button.text, 28f));
            bool clicked;
            using (new EditorGUI.DisabledScope(!enabled))
                clicked = GUI.Button(Middle(b, 22f), button, PrimaryButtonStyle);
            GUIStyle style = state switch
            {
                StatusKind.Done => EditorStyles.label,
                StatusKind.Warning => Tinted(DimLabelStyle, WarningText),
                StatusKind.Error => Tinted(DimLabelStyle, ErrorText),
                _ => DimLabelStyle,
            };
            FittedLabel(Middle(row.Rest, LineHeight), status ?? string.Empty, style, status);
            return clicked;
        }

        /// <summary>
        /// The run bar with several buttons at the right, in the order given (the last rightmost); <paramref name="primary"/>
        /// is drawn as the primary (blue) one, the others as plain buttons (2.0.108: Advanced Shape Transfer's
        /// Copy to Component…, Generate and Apply). Returns the index clicked, or -1.
        /// </summary>
        public static int RunBar(Rect r, GUIContent[] buttons, bool[] enabled, int primary, string status, StatusKind state) =>
            RunBar(r, null, false, buttons, enabled, primary, status, state, out _);

        /// <summary>
        /// The run bar with a plain button at its left end as well (2.1.0: Restore…, Docs/46; the owner: "a button on the bottom
        /// left bar"). Both ends are given their room first and the status gets the rest, so a button never sits on the
        /// status; a narrow window shows less of it (its tooltip has it whole). <paramref name="left"/> null: none.
        /// <paramref name="statusTooltip"/>: the status's tooltip; null, the status itself.
        /// </summary>
        /// <summary>
        /// Where the last <see cref="RunBar(Rect, GUIContent, bool, GUIContent[], bool[], int, string, StatusKind, out bool, string)"/>
        /// drew its buttons, in their order: a window's tutorial outlines Generate or Apply (<see cref="Tutorial.Mark"/>).
        /// </summary>
        public static readonly List<Rect> RunBarButtons = new List<Rect>();

        public static int RunBar(Rect r, GUIContent left, bool leftEnabled, GUIContent[] buttons, bool[] enabled, int primary,
            string status, StatusKind state, out bool leftClicked, string statusTooltip = null)
        {
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(r, HeaderFill);
                EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 1f), FrameBorder);
            }
            // Two lines (RunBarHeight gave the room): the status on its own line above the buttons, whole (2.1.0: a critic, a
            // window at its smallest width showed no status at all, so nothing said why Apply was grey; rule 13).
            bool twoLines = r.height >= TwoLineRunBarHeight - 1f;
            Rect statusLine = twoLines ? new Rect(r.x + 8f, r.y + 3f, r.width - 16f, LineHeight) : default;
            Rect buttonLine = twoLines ? new Rect(r.x, r.yMax - OneLineRunBarHeight, r.width, OneLineRunBarHeight) : r;
            var row = new RowCutter(new Rect(buttonLine.x + 8f, buttonLine.y + 1f, buttonLine.width - 16f, buttonLine.height - 1f));
            leftClicked = false;
            if (left != null)
            {
                Rect lb = row.Left(Fit(EditorStyles.miniButton, left.text, 16f));
                using (new EditorGUI.DisabledScope(!leftEnabled))
                    if (GUI.Button(Middle(lb, PlainButtonHeight), Tip(lb, left), EditorStyles.miniButton)) leftClicked = true;
                row.Left(8f);
            }
            int clicked = -1;
            RunBarButtons.Clear();
            for (int i = 0; i < buttons.Length; i++) RunBarButtons.Add(default);
            for (int i = buttons.Length - 1; i >= 0; i--)
            {
                GUIStyle style = i == primary ? PrimaryButtonStyle : EditorStyles.miniButton;
                Rect b = row.Right(Fit(style, buttons[i].text, 28f));
                RunBarButtons[i] = Middle(b, i == primary ? 22f : PlainButtonHeight);
                using (new EditorGUI.DisabledScope(!enabled[i]))
                    if (GUI.Button(Middle(b, i == primary ? 22f : PlainButtonHeight), Tip(b, buttons[i]), style)) clicked = i;
                row.Right(4f);
            }
            GUIStyle text = state switch
            {
                StatusKind.Done => EditorStyles.label,
                StatusKind.Warning => Tinted(DimLabelStyle, WarningText),
                StatusKind.Error => Tinted(DimLabelStyle, ErrorText),
                _ => DimLabelStyle,
            };
            FittedLabel(twoLines ? statusLine : Middle(row.Rest, LineHeight), status ?? string.Empty, text, statusTooltip ?? status);
            return clicked;
        }

        /// <summary>A run bar's height: one line.</summary>
        public const float OneLineRunBarHeight = 30f;
        /// <summary>A run bar's height with the status on a line of its own above the buttons.</summary>
        public const float TwoLineRunBarHeight = 52f;
        /// <summary>The least room a status needs beside the buttons to say something ("Generated 14:02").</summary>
        public const float LeastStatusRoom = 110f;

        /// <summary>
        /// The height a run bar needs at <paramref name="width"/>: one line while the status has <see cref="LeastStatusRoom"/>
        /// beside the buttons, else two (2.1.0). Measured with GUI styles: call it in OnGUI.
        /// </summary>
        public static float RunBarHeight(float width, GUIContent left, GUIContent[] buttons, int primary) =>
            width - RunBarButtonsWidth(left, buttons, primary) >= LeastStatusRoom ? OneLineRunBarHeight : TwoLineRunBarHeight;

        /// <summary>
        /// As <see cref="RunBarHeight"/>, and two lines also when <paramref name="shortestStatus"/>, the shortest status the window
        /// could show, would be cut beside the buttons (2.1.0: Weight Transfer's "4 bones missing (see Bones)" and Simple Shape
        /// Transfer's "No source shapes" were cut mid-word at narrow widths). Decide it on the Layout event.
        /// </summary>
        public static float RunBarHeightFor(float width, GUIContent left, GUIContent[] buttons, int primary, string shortestStatus)
        {
            float room = width - RunBarButtonsWidth(left, buttons, primary);
            float need = Mathf.Max(LeastStatusRoom, string.IsNullOrEmpty(shortestStatus) ? 0f : Fit(DimLabelStyle, shortestStatus, 4f));
            return room >= need ? OneLineRunBarHeight : TwoLineRunBarHeight;
        }

        /// <summary>
        /// A plain mini button's own height: it is drawn from the top of its rectangle, so a taller rectangle sat it high
        /// beside the primary (a critic, 2.1.0).
        /// </summary>
        public static float PlainButtonHeight => EditorStyles.miniButton.fixedHeight > 0f ? EditorStyles.miniButton.fixedHeight : 20f;

        /// <summary>The width a run bar's buttons take (both ends, the gaps and the bar's margins): what a window's smallest width must hold.</summary>
        public static float RunBarButtonsWidth(GUIContent left, GUIContent[] buttons, int primary)
        {
            // Each cut of RunBar's RowCutter adds its gap (Gap) too: two cuts per button (a review, 2.1.0: the room was 8 px
            // per button too much, so a status picked as fitting was cut).
            float w = 16f;
            if (left != null) w += Fit(EditorStyles.miniButton, left.text, 16f) + 8f + 2f * Gap;
            for (int i = 0; i < buttons.Length; i++)
                w += Fit(i == primary ? PrimaryButtonStyle : EditorStyles.miniButton, buttons[i].text, 28f) + 4f + 2f * Gap;
            return w;
        }

        /// <summary>
        /// <see cref="Segments(Rect, int, GUIContent[])"/> with some options greyed: a greyed one cannot be chosen, and its
        /// tooltip says why (a button never moves or disappears). The widths follow the same rule.
        /// </summary>
        public static int Segments(Rect r, int selected, GUIContent[] items, bool[] enabled) => SegmentsCore(r, selected, items, enabled);

        /// <summary>What a run bar's status says: waiting (grey), done, done with some skipped (warning), failed (error).</summary>
        public enum StatusKind { Waiting, Done, Warning, Error }

        // ── Inside a section ──

        /// <summary>A one-line grey note under a setting; wrapped when the window is narrow.</summary>
        public static void Note(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            EditorGUILayout.LabelField(text, WrappedDimMiniStyle);
        }

        // ── Controls ──

        /// <summary>A pill toggle: pressed and tinted when on, dimmed when off. Returns the new state.</summary>
        public static bool PillToggleButton(Rect r, bool on, GUIContent content)
        {
            Color background = GUI.backgroundColor;
            if (on) GUI.backgroundColor = ToggleOnTint;
            bool result = GUI.Toggle(Middle(r, LineHeight), on, Tip(r, content), on ? PillToggle : PillToggleOff);
            GUI.backgroundColor = background;
            return result;
        }

        /// <summary>A small rounded label, such as "New", drawn inside a list row.</summary>
        public static void PillBadge(Rect r, string text) => PillBadge(r, text, DimText);

        /// <summary>A badge whose text carries a state colour (colour only for state).</summary>
        public static void PillBadge(Rect r, string text, Color textColor)
        {
            if (Event.current.type != EventType.Repaint) return;
            Rect badge = Middle(r, 14f);
            GUI.DrawTexture(badge, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, BadgeFill, 0f, 4f);
            Color previous = PillBadgeStyle.normal.textColor;
            PillBadgeStyle.normal.textColor = textColor;
            GUI.Label(badge, text, PillBadgeStyle);
            PillBadgeStyle.normal.textColor = previous;
        }

        public static float PillBadgeWidth(string text) => Fit(PillBadgeStyle, text, 10f);

        /// <summary>
        /// The button a window is for, full width and 28 px tall, bold. Disabled with
        /// <paramref name="why"/> as its tooltip when <paramref name="enabled"/> is false.
        /// </summary>
        public static bool PrimaryButton(GUIContent content, bool enabled = true, string why = null)
        {
            Rect r = GUILayoutUtility.GetRect(0f, 28f, GUILayout.ExpandWidth(true));
            var shown = !enabled && !string.IsNullOrEmpty(why) ? new GUIContent(content.text, why) : content;
            using (new EditorGUI.DisabledScope(!enabled))
                return GUI.Button(r, shown, PrimaryButtonStyle);
        }

        // ── Settings: two columns, rows set apart, boxes (2.0.91; restyled in 2.0.95) ──
        //
        // The owner (2.0.90): "everything is kind of misaligned … lacking segregation/clarity of what belongs to what";
        // (2.0.95): "Each element/option should have some clear segregation", "the fonts … should vary", "excessive
        // header information". So:
        //
        //     Method              [Surface Projection | Point Cloud Heat]
        //     ┌ ▾ Smooth far from the source ───────────── (On) ┐   ← caption strip: 11 px bold, a shade lighter
        //     │ Beyond              [0.01] m                     │
        //     │─────────────────────────────────────────────────│   ← a faint rule between two rows
        //     │ Passes              [====o=====] 2               │
        //     └─────────────────────────────────────────────────┘
        //
        // | Rule | Piece |
        // |---|---|
        // | A setting's name sits in the label column, its controls in the control column, which lines up inside boxes too | LabelRow |
        // | Two settings rows in a row are set apart by a faint rule; a list or a box ends the run | RowRect, EndRows |
        // | 4 px before and after a box, none between two rows; 6 px between cards (CardGap), more than inside one | BeforeBlock |
        // | On/off is a small On/Off switch in the control column, never a wide button holding the name | Switch |
        // | Two to four short options are joined buttons of one width; more, or long ones, a pull-down | Segments |
        // | Settings that work together sit in a box that folds (remembered); its caption strip carries its switch, nothing else | BeginBox, BeginFoldGroup, EndGroup |
        // | A caption never lists the values under it: the rows show them, the switch says on or off | BeginBox (no summary) |

        /// <summary>The width of an On/Off switch.</summary>
        public const float SwitchWidth = 46f;

        /// <summary>The width of every number field (a slider's field too): one column of values (2.0.95).</summary>
        public const float NumberFieldWidth = 56f;

        /// <summary>How far a box moves its content in (its border and padding), so the control column lines up.</summary>
        public const float GroupIndent = 7f;

        /// <summary>The label column of a settings card: 160 px, less in a narrow window (at most 42 % of it).</summary>
        public static float LabelColumnWidth(float preferred = 160f) =>
            Mathf.Max(110f, Mathf.Min(preferred, Mathf.Floor(EditorGUIUtility.currentViewWidth * 0.42f)));

        static int _groupDepth;
        const int MaxDepth = 8;
        // Per box depth: whether the last thing drawn there was a settings row (the next row draws a rule above itself),
        // whether anything was drawn there yet, and whether the last thing was a box (the next thing keeps 4 px off it).
        static readonly bool[] _afterRow = new bool[MaxDepth], _drawn = new bool[MaxDepth], _afterBox = new bool[MaxDepth];
        static int Depth => Mathf.Clamp(_groupDepth, 0, MaxDepth - 1);
        static string _boxContext = string.Empty;

        static GUIStyle _boxOpen, _boxFolded;
        static GUIStyle BoxOpenStyle => _boxOpen ??= new GUIStyle { padding = new RectOffset(6, 6, 1, 3), margin = new RectOffset(0, 0, 0, 0) };
        static GUIStyle BoxFoldedStyle => _boxFolded ??= new GUIStyle { padding = new RectOffset(6, 6, 1, 1), margin = new RectOffset(0, 0, 0, 0) };

        /// <summary>
        /// Start a window's settings afresh: no box open, no rule above the first row. A window calls it at the top of
        /// OnGUI with its <paramref name="context"/> ("ShapeTransfer", "WeightTransfer"), under which its boxes remember
        /// whether they are folded; cards call it between themselves.
        /// </summary>
        /// <summary>
        /// The context a box remembers its fold under, without resetting the rows (2.0.99: each of a component's groups
        /// has its own boxes, so opening one group's Spatial smoothing does not open every group's).
        /// </summary>
        public static void SetBoxContext(string context) => _boxContext = context ?? string.Empty;

        public static void ResetRows(string context)
        {
            _boxContext = context ?? string.Empty;
            // A window's pass starts here: nothing ended "last" yet (2.0.100; static state must not cross windows or events).
            _afterCard = false;
            ResetRows();
        }

        /// <summary>No box open, no rule above the next row (the context stays).</summary>
        public static void ResetRows()
        {
            _groupDepth = 0;
            Array.Clear(_afterRow, 0, MaxDepth);
            Array.Clear(_drawn, 0, MaxDepth);
            Array.Clear(_afterBox, 0, MaxDepth);
        }

        /// <summary>End a run of rows here: the next row draws no rule above itself (after a note, a gap).</summary>
        public static void EndRows() => _afterRow[Depth] = false;

        /// <summary>
        /// The spacing before a block: 4 px when a box follows anything or anything follows a box, none between two
        /// rows (their rule sets them apart). A list calls it before it draws (<see cref="FixedList"/>).
        /// </summary>
        public static void BeforeBlock(bool isBox = false)
        {
            int d = Depth;
            if (_drawn[d] && (isBox || _afterBox[d])) GUILayoutUtility.GetRect(0f, 4f, GUILayout.ExpandWidth(true));
            if (_afterBox[d]) _afterRow[d] = false;
            _drawn[d] = true;
            _afterBox[d] = false;
        }

        /// <summary>
        /// A settings row's rectangle, with a faint rule along its top when a row came just before it in the same box,
        /// so two settings never read as one.
        /// </summary>
        public static Rect RowRect(float height = RowHeight)
        {
            BeforeBlock();
            Rect r = GUILayoutUtility.GetRect(0f, height, GUILayout.ExpandWidth(true));
            if (_afterRow[Depth] && Event.current.type == EventType.Repaint)
                EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 1f), RowRule);
            _afterRow[Depth] = true;
            return r;
        }

        static GUIStyle _switchOff;
        /// <summary>An Off switch: neutral, its text as bright as an enabled label, so it never looks disabled.</summary>
        static GUIStyle SwitchOffStyle => _switchOff ??= new GUIStyle(PillToggle);

        /// <summary>
        /// A compact On/Off switch: blue while on, neutral while off (only a disabled switch is dim). Returns the new state.
        /// </summary>
        public static bool Switch(Rect r, bool on, string tooltip = null)
        {
            var box = Middle(new Rect(r.x, r.y, Mathf.Min(r.width, SwitchWidth), r.height), LineHeight);
            var content = new GUIContent(on ? "On" : "Off", tooltip);
            Color background = GUI.backgroundColor;
            if (on) GUI.backgroundColor = ToggleOnTint;
            bool result = GUI.Toggle(box, on, Tip(box, content), on ? PillToggle : SwitchOffStyle);
            GUI.backgroundColor = background;
            return result;
        }

        /// <summary>An On/Off switch bound to a serialized bool (prefab overrides show bold, Undo covers it).</summary>
        static bool Switch(Rect r, bool on, string tooltip, SerializedProperty prop)
        {
            if (prop == null) return Switch(r, on, tooltip);
            EditorGUI.BeginProperty(r, GUIContent.none, prop);
            bool now = Switch(r, on, tooltip);
            EditorGUI.EndProperty();
            return now;
        }

        static GUIContent _eyeOn, _eyeOff;
        static GUIContent EyeOn => _eyeOn ??= EditorGUIUtility.IconContent("scenevis_visible_hover");
        static GUIContent EyeOff => _eyeOff ??= EditorGUIUtility.IconContent("scenevis_hidden_hover");

        /// <summary>The width of an <see cref="EyeToggle"/>.</summary>
        public const float EyeWidth = 26f;

        /// <summary>
        /// A preview on the meshes, shown or not: an eye, blue while shown (2.0.95; it was a "Show" button that looked
        /// like an Off switch). Returns the new state.
        /// </summary>
        public static bool EyeToggle(Rect r, bool on, string tooltip) => EyeCore(r, on, tooltip, gestures: false, out _);

        /// <summary>What an eye in a list does besides a click, for its tooltip (2.1.0).</summary>
        public const string EyeGestures = "Drag across the eyes to show or hide several meshes. Ctrl+click to show only this mesh; Ctrl+click again to show all.";

        static bool _eyePainting, _eyePaintValue;
        static int _eyePaintHot;
        static readonly int EyeHint = "BaviGeometry.Eye".GetHashCode();

        /// <summary>
        /// The eye, with two ways to set many at once (2.1.0, the owner: "having to click each mesh each time is tedious"):
        ///
        /// | Gesture | Does |
        /// |---|---|
        /// | Click | Shows or hides this one |
        /// | Press and drag across other eyes | Sets each eye passed over the way the first click set its own, as Unity's Hierarchy does |
        /// | Ctrl+click (⌘ on a Mac) | Returns true in <paramref name="alone"/>: the caller shows this one alone (or all again when it already was) |
        ///
        /// Returns the new state (unchanged on a Ctrl+click). Only eyes drawn with this overload take part in a drag (a list's
        /// rows); the plain overload is a click only, so an eye elsewhere is never painted by a drag that passes it.
        /// </summary>
        public static bool EyeToggle(Rect r, bool on, string tooltip, out bool alone) => EyeCore(r, on, tooltip, gestures: true, out alone);

        static bool EyeCore(Rect r, bool on, string tooltip, bool gestures, out bool alone)
        {
            alone = false;
            r = Middle(new Rect(r.x, r.y, Mathf.Min(r.width, EyeWidth), r.height), LineHeight);
            int id = GUIUtility.GetControlID(EyeHint, FocusType.Passive, r);
            GUIContent icon = on ? EyeOn : EyeOff;
            var content = icon != null && icon.image != null ? new GUIContent(icon.image, tooltip) : new GUIContent(on ? "Shown" : "Show", tooltip);
            Event e = Event.current;
            switch (e.type)
            {
                case EventType.MouseDown:
                    if (e.button != 0 || !r.Contains(e.mousePosition))
                    {
                        _eyePainting = false;
                        break;
                    }
                    if (gestures && (e.control || e.command))
                    {
                        alone = true;
                        e.Use();
                        GUI.changed = true;
                        return on;
                    }
                    _eyePainting = gestures;
                    _eyePaintValue = !on;
                    GUIUtility.hotControl = _eyePaintHot = id;
                    e.Use();
                    GUI.changed = true;
                    return _eyePaintValue;
                case EventType.MouseDrag:
                    // Every eye the mouse passed over since the last event, so a fast drag skips none. Not used: each eye of
                    // the list sees the same drag.
                    if (!gestures || !_eyePainting || on == _eyePaintValue) break;
                    float y1 = e.mousePosition.y, y0 = y1 - e.delta.y;
                    if (r.yMax < Mathf.Min(y0, y1) || r.y > Mathf.Max(y0, y1) || e.mousePosition.x < r.x - 60f || e.mousePosition.x > r.xMax + 60f) break;
                    GUI.changed = true;
                    if (EditorWindow.focusedWindow != null) EditorWindow.focusedWindow.Repaint();
                    return _eyePaintValue;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl == _eyePaintHot && _eyePaintHot != 0) GUIUtility.hotControl = 0;
                    _eyePainting = false;
                    _eyePaintHot = 0;
                    break;
                case EventType.Repaint:
                    Color background = GUI.backgroundColor;
                    if (on) GUI.backgroundColor = ToggleOnTint;
                    PillToggle.Draw(r, Tip(r, content), id, on, r.Contains(e.mousePosition));
                    GUI.backgroundColor = background;
                    break;
            }
            return on;
        }

        /// <summary>
        /// A number in plain decimals ("0.00001", never "1E-05"), applied on Enter or when the field loses focus. Returns
        /// the value, changed when a number was typed.
        /// </summary>
        public static float NumberField(Rect r, float value, string tooltip = null) => (float)NumberField(r, (double)value, tooltip);

        public static double NumberField(Rect r, double value, string tooltip = null)
        {
            if (!string.IsNullOrEmpty(tooltip)) GUI.Label(r, new GUIContent(string.Empty, tooltip));
            string text = value.ToString("0.#########", System.Globalization.CultureInfo.InvariantCulture);
            EditorGUI.BeginChangeCheck();
            string typed = EditorGUI.DelayedTextField(r, text);
            if (!EditorGUI.EndChangeCheck()) return value;
            return double.TryParse(typed.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double parsed) ? parsed : value;
        }

        /// <summary>
        /// A row with its name in the label column (<paramref name="labelWidth"/> from the card's left edge; a box's
        /// indent is taken off, so the control column lines up inside boxes). The returned cutter holds the control
        /// column. <paramref name="indent"/> moves the name in under the row above (a dependent setting).
        /// </summary>
        public static RowCutter LabelRow(GUIContent label, float labelWidth, bool indent = false)
        {
            var row = new RowCutter(RowRect());
            Rect name = row.Left(LabelInBox(labelWidth));
            if (indent) name.xMin += 12f;
            FittedLabel(Middle(name, LineHeight), label.text, EditorStyles.label,
                string.IsNullOrEmpty(label.tooltip) ? null : label.tooltip);
            return row;
        }

        /// <summary>The label column's width inside the boxes open now.</summary>
        public static float LabelInBox(float labelWidth) => Mathf.Max(24f, labelWidth - _groupDepth * GroupIndent - Gap);

        /// <summary>
        /// A picked object (a source renderer, a root): its name, the object field, a ⋮ at the right when
        /// <paramref name="menu"/> is given. Returns the object in the field.
        /// </summary>
        public static UnityEngine.Object ObjectRow(GUIContent label, float labelWidth, UnityEngine.Object value, Type type, Action menu = null)
        {
            RowCutter row = LabelRow(label, labelWidth);
            Rect menuRect = menu != null ? row.Right(18f) : default;
            UnityEngine.Object picked = EditorGUI.ObjectField(Middle(row.Rest, LineHeight), value, type, true);
            if (menu != null && RowMenuButton(menuRect)) menu();
            return picked;
        }

        /// <summary>
        /// Why the row above cannot be used, in the warning colour under its control column (from the left edge with a
        /// <paramref name="labelWidth"/> of 0). Nothing when there is no problem: a row that works needs no line under it.
        /// </summary>
        public static void ProblemLine(float labelWidth, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            var row = new RowCutter(GUILayoutUtility.GetRect(0f, LineHeight, GUILayout.ExpandWidth(true)));
            if (labelWidth > 0f) row.Left(LabelInBox(labelWidth));
            FittedLabel(row.Rest, text, WarningMiniStyle, text);
        }

        static GUIContent _warnIcon;
        static GUIContent WarnIcon => _warnIcon ??= EditorGUIUtility.IconContent("console.warnicon.sml");

        /// <summary>A warning across the window in one tinted strip (wrapped when narrow): smaller than a help box.</summary>
        public static void WarningStrip(string text)
        {
            var content = new GUIContent(text);
            Rect r = GUILayoutUtility.GetRect(content, WarningStripStyle, GUILayout.ExpandWidth(true));
            if (Event.current.type != EventType.Repaint) return;
            EditorGUI.DrawRect(r, WarningFill);
            EditorGUI.DrawRect(new Rect(r.x, r.y, 2f, r.height), WarningText);
            if (WarnIcon != null && WarnIcon.image != null)
                // By the first line (a review: centred on a long strip it stood beside no sentence in particular).
                GUI.DrawTexture(new Rect(r.x + 6f, r.y + Mathf.Min(3f, Mathf.Floor((r.height - 16f) * 0.5f)), 16f, 16f), WarnIcon.image);
            WarningStripStyle.Draw(r, content, false, false, false, false);
        }

        /// <summary>
        /// A choice between a few short options as joined buttons of one width, the chosen one pressed and blue.
        /// Returns the chosen index. Alone on its row it spans the control column; sharing a row, cut it to
        /// <see cref="SegmentsWidth"/>. Text that does not fit is shortened (its tooltip keeps the whole).
        /// </summary>
        public static int Segments(Rect r, int selected, GUIContent[] items) => SegmentsCore(r, selected, items, null);

        static int SegmentsCore(Rect r, int selected, GUIContent[] items, bool[] enabled)
        {
            r = Middle(r, LineHeight);
            int n = items.Length;
            // One width for every button; when the longest text would not fit that, each takes room by its text
            // instead, so no label is cut while another button has room to spare.
            var fits = new float[n];
            float total = 0f, widest = 0f;
            for (int i = 0; i < n; i++)
            {
                fits[i] = Fit(EditorStyles.miniButtonMid, items[i].text, 10f);
                total += fits[i];
                widest = Mathf.Max(widest, fits[i]);
            }
            bool equal = widest * n <= r.width;
            float x = r.x;
            for (int i = 0; i < n; i++)
            {
                float w = i == n - 1 ? r.xMax - x : Mathf.Floor(equal ? r.width / n : r.width * fits[i] / Mathf.Max(1f, total));
                var cell = new Rect(x, r.y, w, r.height);
                GUIStyle style = n == 1 ? EditorStyles.miniButton
                    : i == 0 ? EditorStyles.miniButtonLeft
                    : i == n - 1 ? EditorStyles.miniButtonRight
                    : EditorStyles.miniButtonMid;
                string text = Ellipsize(items[i].text, style, cell.width - 6f);
                string tip = string.IsNullOrEmpty(items[i].tooltip) && text != items[i].text ? items[i].text : items[i].tooltip;
                bool on = i == selected;
                bool can = enabled == null || enabled[i];
                Color background = GUI.backgroundColor;
                if (on) GUI.backgroundColor = ToggleOnTint;
                using (new EditorGUI.DisabledScope(!can))
                    if (GUI.Toggle(cell, on, Tip(cell, new GUIContent(text, tip)), style) && !on && can)
                    {
                        selected = i;
                        GUI.changed = true;
                    }
                GUI.backgroundColor = background;
                x += w;
            }
            return selected;
        }

        /// <summary>
        /// Two to four action buttons joined into one bar, cut from the right of <paramref name="row"/> (2.0.101: the
        /// component's "+ Group | + Shape Toggles…", which were two loose buttons). Returns the index clicked, or -1.
        /// Unity's joined mini button images keep 2 px clear at a joined edge, which drew a gap: each one but the last is
        /// drawn 2 px wider, under the next, while its click area stays its own (a review found the first version's
        /// wider click area taking the next button's left edge).
        /// </summary>
        public static int JoinedButtons(ref RowCutter row, params GUIContent[] items)
        {
            int n = items.Length;
            var hits = new Rect[n];
            for (int i = n - 1; i >= 0; i--) hits[i] = Middle(row.Right(Fit(JoinedStyle(i, n), items[i].text, 14f)), LineHeight);
            Event e = Event.current;
            if (e.type == EventType.Repaint)
                for (int i = 0; i < n; i++)
                {
                    Rect drawn = hits[i];
                    if (i < n - 1) drawn.width += 2f;
                    bool hover = hits[i].Contains(e.mousePosition) && GUI.enabled;
                    JoinedStyle(i, n).Draw(drawn, new GUIContent(items[i].text), hover, hover && GUIUtility.hotControl != 0, false, false);
                }
            int clicked = -1;
            for (int i = 0; i < n; i++)
                if (GUI.Button(hits[i], Tip(hits[i], new GUIContent(string.Empty, items[i].tooltip)), GUIStyle.none)) clicked = i;
            return clicked;
        }

        static GUIStyle JoinedStyle(int i, int n) => n == 1 ? EditorStyles.miniButton
            : i == 0 ? EditorStyles.miniButtonLeft : i == n - 1 ? EditorStyles.miniButtonRight : EditorStyles.miniButtonMid;

        /// <summary>The width joined buttons need when they share a row: the widest text in every cell, 52 px at least.</summary>
        public static float SegmentsWidth(GUIContent[] items)
        {
            float widest = 52f;
            foreach (GUIContent item in items) widest = Mathf.Max(widest, Fit(EditorStyles.miniButtonMid, item.text, 10f));
            return widest * items.Length;
        }

        // ── Boxes ──

        static readonly Dictionary<string, bool> _boxOpenState = new Dictionary<string, bool>();

        static string BoxKey(string key) => "BaviGeometry.Box." + _boxContext + "." + key;

        /// <summary>Whether the box <paramref name="key"/> of this window is open (EditorPrefs, per user).</summary>
        public static bool IsBoxOpen(string key, bool openByDefault = true)
        {
            string k = BoxKey(key);
            if (!_boxOpenState.TryGetValue(k, out bool open)) _boxOpenState[k] = open = EditorPrefs.GetBool(k, openByDefault);
            return open;
        }

        public static void SetBoxOpen(string key, bool open)
        {
            string k = BoxKey(key);
            if (_boxOpenState.TryGetValue(k, out bool was) && was == open) return;
            _boxOpenState[k] = open;
            EditorPrefs.SetBool(k, open);
        }

        /// <summary>
        /// Start a box that folds and remembers it (under <paramref name="key"/>, the caption by default): a recessed
        /// panel headed by a caption strip (11 px bold, a shade lighter), <paramref name="captionRight"/> at the strip's
        /// right. Returns whether it is open; draw the content only then, and always end it with <see cref="EndGroup"/>.
        /// </summary>
        public static bool BeginBox(GUIContent caption, HeaderControls captionRight = null, string key = null, bool openByDefault = true)
        {
            bool none = false;
            return BeginBox(caption, ref none, false, captionRight, null, key, openByDefault);
        }

        /// <summary>
        /// A box that folds whose caption carries an On/Off switch (<paramref name="hasSwitch"/>), bound to
        /// <paramref name="switchProperty"/> when given. The switch stays in sight while the box is folded.
        /// </summary>
        public static bool BeginBox(GUIContent caption, ref bool on, bool hasSwitch, HeaderControls captionRight = null,
            SerializedProperty switchProperty = null, string key = null, bool openByDefault = true)
        {
            key ??= caption.text;
            bool open = BeginFoldGroup(IsBoxOpen(key, openByDefault), caption, ref on, hasSwitch, captionRight, switchProperty);
            SetBoxOpen(key, open);
            return open;
        }

        /// <summary>
        /// Start a box that folds, its open state kept by the caller: [▾] Caption ................ (On). The switch is
        /// drawn when <paramref name="hasSwitch"/>; <paramref name="captionRight"/> cuts more controls from the strip's
        /// right, left of the switch. Clicking the strip folds it. Returns whether it is open; always end it with
        /// <see cref="EndGroup"/>.
        /// </summary>
        public static bool BeginFoldGroup(bool open, GUIContent caption, ref bool on, bool hasSwitch = true, HeaderControls captionRight = null,
            SerializedProperty switchProperty = null)
        {
            var row = new RowCutter(OpenBox(open));
            if (hasSwitch) on = Switch(Middle(row.Right(SwitchWidth), LineHeight), on, caption.tooltip, switchProperty);
            captionRight?.Invoke(ref row);
            open = HeaderArrow(ref row, open);
            float width = Mathf.Min(Fit(BoxCaptionStyle, caption.text, 2f), row.Width);
            open = HeaderTitle(ref row, open, width, caption, BoxCaptionStyle);
            Event e = Event.current;
            if (e.type == EventType.MouseDown && e.button == 0 && row.Rest.Contains(e.mousePosition))
            {
                open = !open;
                e.Use();
            }
            if (open) EditorGUILayout.Space(1f);
            return open;
        }

        /// <summary>
        /// A box that does not fold (2.0.104, the Guide's Steps): the caption strip with no arrow, and the body. For the
        /// content a card is shown for, which a closed box would hide. Always end it with <see cref="EndGroup"/>.
        /// </summary>
        public static void BeginFixedBox(GUIContent caption, HeaderControls captionRight = null)
        {
            var row = new RowCutter(OpenBox(true));
            captionRight?.Invoke(ref row);
            row.Left(2f);
            Rect title = row.Left(Mathf.Min(Fit(BoxCaptionStyle, caption.text, 2f), row.Width));
            GUI.Label(Middle(title, LineHeight), Tip(title, caption), BoxCaptionStyle);
            EditorGUILayout.Space(1f);
        }

        /// <summary>Ends a box begun with <see cref="BeginBox(GUIContent, HeaderControls, string, bool)"/> or <see cref="BeginFoldGroup"/>.</summary>
        public static void EndGroup()
        {
            _groupDepth = Mathf.Max(0, _groupDepth - 1);
            EditorGUILayout.EndVertical();
            _afterRow[Depth] = false;
            _afterBox[Depth] = true;
        }

        /// <summary>Opens a box (fill, border, caption strip) and returns the caption strip, inside the box's padding.</summary>
        static Rect OpenBox(bool open)
        {
            BeforeBlock(isBox: true);
            Rect r = EditorGUILayout.BeginVertical(open ? BoxOpenStyle : BoxFoldedStyle);
            _groupDepth++;
            int d = Depth;
            _afterRow[d] = _drawn[d] = _afterBox[d] = false;
            Rect strip = GUILayoutUtility.GetRect(0f, CaptionHeight, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(r, BoxBodyFill);
                EditorGUI.DrawRect(new Rect(r.x + 1f, strip.y, r.width - 2f, strip.height), CaptionFill);
                if (open) EditorGUI.DrawRect(new Rect(r.x + 1f, strip.yMax, r.width - 2f, 1f), InsetBorder);
                EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 1f), InsetBorder);
                EditorGUI.DrawRect(new Rect(r.x, r.yMax - 1f, r.width, 1f), InsetBorder);
                EditorGUI.DrawRect(new Rect(r.x, r.y, 1f, r.height), InsetBorder);
                EditorGUI.DrawRect(new Rect(r.xMax - 1f, r.y, 1f, r.height), InsetBorder);
            }
            return strip;
        }

        // ── Styles in a colour ──

        static readonly Dictionary<(GUIStyle, Color), GUIStyle> _tinted = new Dictionary<(GUIStyle, Color), GUIStyle>();

        /// <summary>
        /// <paramref name="style"/> with its text in <paramref name="color"/>, made once. Never recolour a shared style in
        /// place: a GUI pass cut short between the change and the restore leaves every window in the wrong colour.
        /// </summary>
        public static GUIStyle Tinted(GUIStyle style, Color color)
        {
            if (_tinted.TryGetValue((style, color), out GUIStyle tinted)) return tinted;
            tinted = new GUIStyle(style) { normal = { textColor = color }, hover = { textColor = color } };
            if (_tinted.Count > 64) _tinted.Clear();
            _tinted[(style, color)] = tinted;
            return tinted;
        }
    }
}
