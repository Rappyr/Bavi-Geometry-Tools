using System;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE BAVI-GEOMETRY GUIDE (2.0.103 as "Start Here"; 2.0.105 renamed, the owner: "people might not even understand
    /// that it is the bavi tool Guide"). Opened once by itself after the package is installed, and from
    /// Tools ▸ Bavi-Geometry ▸ Guide and each tool's "Open Guide…".
    ///
    /// 2026-11-27, the owner: "make the guide point to the documentation instead since we are retiring the old guide
    /// questionnaire", and then of the first build (a framed card per topic with a line and its page, every tool's card
    /// below): "too lengthy the whole point was making it simplistic and letting the documentation do the work … a long
    /// list isn't suitable people won't even see half of it". So it is one screen:
    ///
    ///     Bavi-Geometry Guide
    ///     ┌ The documentation explains every tool with pictures and videos.  [Documentation…] ┐
    ///     What do you want to do?
    ///     ┌ Clothing lacks the body's blendshapes                                          ↗ ┐  one line a topic; its
    ///     ┌ Clothing clips or deforms when a joint bends                                   ↗ ┐  explanation and page in
    ///     …                                                                                     the tooltip
    ///     Open a Tool
    ///     [Advanced Shape Transfer] [Simple Shape Transfer] [Weight Transfer] [Mesh Editor] [Export to Blender]
    ///
    /// | Rule | Why |
    /// |---|---|
    /// | Everything fits the window as it opens (600 × 480; about 430 px of content, 440 px at the narrowest), no scrolling | The owner: people do not see half of a long list; the documentation has the detail |
    /// | One line a topic, opening its documentation page (↗), never a tool; what it means and which page in its tooltip | The documentation explains with pictures and videos; ↗ says a web page, not a next step (a blind review read › as "expands the row") |
    /// | The topics follow the documentation's Start Here table (<see cref="ToolGuides.Topics"/>) | The Guide and the documentation route the same way; a test compares them |
    /// | The tools as one wrapped row of buttons; what each does, and Advanced or Experimental, in its tooltip | Who knows the tools opens one directly; the cards' summaries made the list long. The component is reached from the window's Copy to Component… and its documentation page |
    /// | The window's name stands at the top | A docked tab can hide its title, and a blind review found nothing inside the window saying whose it is |
    /// | The column is 540 px at most, centered | Lines of about 75 characters, not a wall of text across a wide window |
    /// | Opened by itself once per machine, a few seconds after the editor starts, and marked shown only once it was drawn; never in batch mode or a scripted editor (-executeMethod: the tests, the captures) | A window opened before the layout is restored can be dropped by it, and would then never come back; a scripted editor would mark it shown before the owner saw it |
    /// | Opens the tools through their menu items (<see cref="BaviMenu"/>), after the GUI pass | Common may not reference the tools' assemblies (page 02); a window opened in the middle of a GUI pass breaks the pass |
    /// </summary>
    public sealed class GuideWindow : EditorWindow
    {
        // The key keeps its 2.0.103 name: renamed, the Guide would open by itself again on a machine that saw it.
        internal const string ShownKey = "BaviGeometry_StartHereShown_v1";
        internal const string Title = "Bavi-Geometry Guide";
        /// <summary>The column's widest, inside its padding: lines of about 75 characters.</summary>
        const float ColumnMax = 540f;
        const float ScrollbarRoom = 14f;
        /// <summary>The size it opens at: everything fits (a test of the captures, 2026-11-27).</summary>
        internal static readonly Vector2 OpenSize = new Vector2(600f, 480f);

        [MenuItem(BaviMenu.Guide, priority = BaviMenu.GuidePriority)]
        public static void Open() => OpenAt(null);

        /// <summary>Opens the Guide (a tool's "Open Guide…" passes the tool: the whole Guide is one screen, so it opens as it is).</summary>
        public static void OpenAt(HelpCard.Content tool)
        {
            bool fresh = !HasOpenInstances<GuideWindow>();
            var window = GetWindow<GuideWindow>(Title);
            window.minSize = new Vector2(440f, 420f);
            if (fresh)
            {
                Rect main = EditorGUIUtility.GetMainWindowPosition();
                window.position = new Rect(main.center - OpenSize * 0.5f, OpenSize);
            }
            window._scroll = Vector2.zero;
            window.Repaint();
        }

        /// <summary>The first time the package loads on this machine: the Guide, once, when the editor has settled.</summary>
        [InitializeOnLoadMethod]
        static void OpenOnce()
        {
            if (!ShouldOpenByItself(Application.isBatchMode, Environment.GetCommandLineArgs(), EditorPrefs.GetBool(ShownKey, false))) return;
            EditorApplication.update += OpenWhenSettled;
        }

        static void OpenWhenSettled()
        {
            // A few seconds in: the window layout is restored by then and does not drop the new window.
            if (EditorApplication.timeSinceStartup < 4.0 || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            EditorApplication.update -= OpenWhenSettled;
            if (!EditorPrefs.GetBool(ShownKey, false)) Open();
        }

        /// <summary>Not in batch mode, not in an editor a script drives (-executeMethod), and not once it was shown.</summary>
        internal static bool ShouldOpenByItself(bool batchMode, string[] args, bool shown)
        {
            if (batchMode || shown) return false;
            foreach (string a in args) if (string.Equals(a, "-executeMethod", StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        /// <summary>Runs <paramref name="menu"/> after this GUI pass.</summary>
        static void OpenLater(string menu)
        {
            if (menu != null) EditorApplication.delayCall += () => EditorApplication.ExecuteMenuItem(menu);
        }

        Vector2 _scroll;
        /// <summary>The content's height at the last repaint: the captures check it fits <see cref="OpenSize"/>.</summary>
        internal float ContentHeight { get; private set; }

        void OnEnable() => wantsMouseMove = true;

        // ── Styles ──

        static GUIStyle _outer, _topic, _arrow, _docsLine;
        static GUIStyle OuterStyle => _outer ??= new GUIStyle { padding = new RectOffset(8, 8, 6, 8) };
        static GUIStyle DocsLineStyle => _docsLine ??= new GUIStyle(EditorStyles.label) { wordWrap = true, alignment = TextAnchor.MiddleLeft };
        /// <summary>A topic's words: the card title's size and weight, one line.</summary>
        static GUIStyle TopicStyle => _topic ??= new GUIStyle(BaviGui.CardTitleStyle) { alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip };
        /// <summary>The ↗ that says a topic opens a web page: bold and bright.</summary>
        static GUIStyle ArrowStyle => _arrow ??= new GUIStyle(EditorStyles.boldLabel)
        {
            fontSize = 14, alignment = TextAnchor.MiddleCenter, padding = new RectOffset(0, 0, 0, 0),
            normal = { textColor = BaviGui.TitleText },
        };

        static readonly GUIContent TopicsHeading = new GUIContent("What do you want to do?");
        static readonly GUIContent ToolsHeading = new GUIContent("Open a Tool");

        static readonly HelpCard.Content[] Tools =
        {
            ToolGuides.AdvancedShapeTransfer, ToolGuides.SimpleShapeTransfer, ToolGuides.WeightTransfer,
            ToolGuides.MeshEditor, ToolGuides.ExportToBlender,
        };

        // ── The window ──

        float _column = ColumnMax + 16f;
        /// <summary>The column's width inside its padding.</summary>
        float Inner => _column - 16f;

        void OnGUI()
        {
            Event e = Event.current;
            // Shown once it was drawn: an auto-opened window the layout dropped is opened again next time.
            if (e.type == EventType.Repaint && !EditorPrefs.GetBool(ShownKey, false)) EditorPrefs.SetBool(ShownKey, true);
            // The width is set here, for the layout and the events after it alike.
            if (e.type == EventType.Layout) _column = Mathf.Min(ColumnMax + 16f, position.width - ScrollbarRoom);

            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = BaviGui.LabelColumnWidth();
            BaviGui.ResetRows("StartHere");
            _scroll = EditorGUILayout.BeginScrollView(_scroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUIStyle.none);
            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            EditorGUILayout.BeginVertical(OuterStyle, GUILayout.Width(_column));
            try
            {
                BaviGui.Heading(new GUIContent(Title));
                DrawDocsLine();
                BaviGui.Heading(TopicsHeading);
                foreach (ToolGuides.Topic t in ToolGuides.Topics)
                    if (TopicButton(t)) HelpCard.OpenDocs(t.AsCard());
                EditorGUILayout.Space(6f);
                BaviGui.Heading(ToolsHeading);
                DrawTools();
            }
            finally
            {
                EditorGUILayout.EndVertical();
                if (e.type == EventType.Repaint) ContentHeight = GUILayoutUtility.GetLastRect().yMax;
                GUILayout.FlexibleSpace();
                EditorGUILayout.EndHorizontal();
                EditorGUILayout.EndScrollView();
                EditorGUIUtility.labelWidth = labelWidth;
            }
            if (e.type == EventType.MouseMove) Repaint();
        }

        // ── The documentation line ──

        /// <summary>The documentation's start page, for the line at the top.</summary>
        internal static readonly HelpCard.Content DocsStart = new HelpCard.Content { Title = "Documentation", DocPage = "Documentation~/README.md" };
        internal const string DocsLine = "The documentation explains every tool with pictures and videos.";

        /// <summary>
        /// The owner (2026-11-21): the Guide's first page says the documentation has the visual, in-depth examples (pictures
        /// and videos), with a button to it. Since 2026-11-27 every topic opens a page of it.
        /// </summary>
        void DrawDocsLine()
        {
            const float padX = 8f, padY = 5f;
            float buttonW = BaviGui.Fit(EditorStyles.miniButton, HelpCard.DocsContent.text, 16f);
            float textW = Mathf.Max(80f, Inner - padX * 2f - buttonW - 8f);
            float textH = Mathf.Max(BaviGui.LineHeight, DocsLineStyle.CalcHeight(new GUIContent(DocsLine), textW));
            Rect box = GUILayoutUtility.GetRect(0f, textH + padY * 2f, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(box, BaviGui.CaptionFill);
                EditorGUI.DrawRect(new Rect(box.x + 1f, box.y + 1f, box.width - 2f, 1f), BaviGui.CardHeaderLight);
                BaviGui.DrawFrame(box);
            }
            var row = new RowCutter(new Rect(box.x + padX, box.y + padY, box.width - padX * 2f, box.height - padY * 2f));
            Rect b = BaviGui.Middle(row.Right(buttonW), BaviGui.LineHeight);
            if (GUI.Button(b, BaviGui.Tip(b, HelpCard.DocsContent), EditorStyles.miniButton)) HelpCard.OpenDocs(DocsStart);
            row.Right(8f);
            GUI.Label(row.Rest, DocsLine, DocsLineStyle);
            EditorGUILayout.Space(8f);
        }

        // ── A topic ──

        /// <summary>The lighter gray of a topic's frame under the mouse.</summary>
        static Color HoverFrame => EditorGUIUtility.isProSkin ? new Color(0.50f, 0.50f, 0.50f) : new Color(0.45f, 0.45f, 0.45f);

        /// <summary>The tooltip: what the topic means, and the page it opens.</summary>
        internal static string TopicTip(ToolGuides.Topic t) => t.Line + " Opens the " + t.PageTitle + " page of the documentation.";

        /// <summary>One topic: a framed one-line button, the reader's words in bold and ↗ at the right.</summary>
        bool TopicButton(ToolGuides.Topic t)
        {
            const float padX = 10f, arrow = 16f, height = 24f;
            Rect r = GUILayoutUtility.GetRect(0f, height, GUILayout.ExpandWidth(true));
            Event e = Event.current;
            bool hover = GUI.enabled && r.Contains(e.mousePosition);
            if (e.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(r, hover ? BaviGui.CardHeaderFill : BaviGui.CaptionFill);
                EditorGUI.DrawRect(new Rect(r.x + 1f, r.y + 1f, r.width - 2f, 1f), BaviGui.CardHeaderLight);
                if (hover)
                {
                    Color f = HoverFrame;
                    EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 1f), f);
                    EditorGUI.DrawRect(new Rect(r.x, r.yMax - 1f, r.width, 1f), f);
                    EditorGUI.DrawRect(new Rect(r.x, r.y, 1f, r.height), f);
                    EditorGUI.DrawRect(new Rect(r.xMax - 1f, r.y, 1f, r.height), f);
                }
                else BaviGui.DrawFrame(r);
            }
            Rect words = new Rect(r.x + padX, r.y, r.width - padX * 2f - arrow, r.height);
            GUI.Label(words, BaviGui.Ellipsize(t.Title, TopicStyle, words.width), TopicStyle);
            // ↗, not ›: it opens a web page, not a next step (a blind review read › as "expands the row", 2026-11-27).
            GUI.Label(new Rect(r.xMax - padX - arrow + 2f, r.y, arrow, r.height), "↗", ArrowStyle);
            EditorGUIUtility.AddCursorRect(r, MouseCursor.Link);
            bool clicked = GUI.Button(r, BaviGui.Tip(r, new GUIContent(string.Empty, TopicTip(t))), GUIStyle.none);
            EditorGUILayout.Space(3f);
            return clicked;
        }

        // ── The tools ──

        static string MenuOf(HelpCard.Content t) =>
            t == ToolGuides.AdvancedShapeTransfer ? BaviMenu.AdvancedShapeTransfer
            : t == ToolGuides.SimpleShapeTransfer ? BaviMenu.SimpleShapeTransfer
            : t == ToolGuides.MeshEditor ? BaviMenu.MeshEditor
            : t == ToolGuides.WeightTransfer ? BaviMenu.WeightTransfer
            : t == ToolGuides.ExportToBlender ? BaviMenu.ExportToBlender
            : null;

        /// <summary>A tool button's tooltip: what it does, and its status where it has one.</summary>
        internal static string ToolTip(HelpCard.Content t) =>
            t.Summary + (t.Experimental ? " Experimental." : t.Advanced ? " For advanced users." : "");

        /// <summary>The tools as buttons, wrapped onto as many rows as the width needs.</summary>
        void DrawTools()
        {
            const float gap = 4f, h = 22f;
            float x = 0f;
            int rows = 1;
            foreach (HelpCard.Content t in Tools)
            {
                float w = BaviGui.Fit(GUI.skin.button, t.Title, 20f);
                if (x > 0f && x + w > Inner) { rows++; x = 0f; }
                x += w + gap;
            }
            Rect area = GUILayoutUtility.GetRect(0f, rows * h + (rows - 1) * gap, GUILayout.ExpandWidth(true));
            x = 0f;
            float y = 0f;
            foreach (HelpCard.Content tool in Tools)
            {
                HelpCard.Content t = tool;
                float w = BaviGui.Fit(GUI.skin.button, t.Title, 20f);
                if (x > 0f && x + w > area.width) { y += h + gap; x = 0f; }
                Rect b = new Rect(area.x + x, area.y + y, w, h);
                if (GUI.Button(b, BaviGui.Tip(b, new GUIContent(t.Title, ToolTip(t)))))
                {
                    HelpCard.ResetDismissed(t);
                    OpenLater(MenuOf(t));
                }
                x += w + gap;
            }
        }
    }
}
