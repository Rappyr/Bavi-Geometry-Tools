using System;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE "?" OF EVERY TOOL (2.0.90, the owner: one Help button on each transfer tool, like the Mesh
    /// Editor's): a small card with what the tool does, when to use it, and its few steps. The text of each tool is in
    /// <see cref="ToolGuides"/> (2.0.103, from the owner's own descriptions).
    ///
    /// | Where | How |
    /// |---|---|
    /// | A window's title bar | The window implements <c>void ShowButton(Rect r)</c> and calls <see cref="TitleBarButton"/>; Unity draws it beside the tab's ⋮ |
    /// | Inside a window or an inspector | <see cref="Button"/> in a rectangle the caller cuts |
    /// | A window's first open (2.0.103) | <see cref="FirstOpen"/>: the same text as a card at the top of the window, until "Got it" |
    ///
    /// The first open is a card in the window, not the pop-up opened by itself: a newcomer's first move is a click in
    /// the Hierarchy, which closes a pop-up (it closes when it loses focus), so the help would go just when it is read.
    /// </summary>
    public sealed class HelpCard : PopupWindowContent
    {
        /// <summary>What a card says. Keep each line concise and direct.</summary>
        public sealed class Content
        {
            /// <summary>Names the first-open record (<see cref="FirstOpenKey"/>); a tool without one has no first-open card.</summary>
            public string Id;
            public string Title;
            /// <summary>What the tool does, in one concise sentence.</summary>
            public string Summary;
            /// <summary>The numbered instructions.</summary>
            public string[] Steps = Array.Empty<string>();
            /// <summary>Optional warnings shown after Steps.</summary>
            public string[] Warnings = Array.Empty<string>();
            /// <summary>Optional tips shown after Steps.</summary>
            public string[] Tips = Array.Empty<string>();
            /// <summary>An optional button at the foot ("Customize Shortcuts…") and what it does; without one, Open the Guide….</summary>
            public string ActionLabel;
            public Action Action;
            /// <summary>An "Experimental" badge on the tool's card in the Guide (2.0.104: Weight Transfer's was only in its note).</summary>
            public bool Experimental;
            /// <summary>
            /// An "Advanced" badge instead (2.1.0, the owner on Weight Transfer: "not exactly experimental", but for advanced
            /// users, to use with care).
            /// </summary>
            public bool Advanced;

            /// <summary>The card carries a badge.</summary>
            public bool HasBadge => Experimental || Advanced;

            /// <summary>
            /// The documentation page that explains it in full, from the package's root ("Documentation~/advanced-shape-transfer.md",
            /// "README.md#known-limits"): "Documentation…" on the card opens it (<see cref="OpenDocs"/>; the Guide review,
            /// 2026-11-20: the depth and the pictures are there, the cards route and start).
            /// </summary>
            public string DocPage;

            /// <summary>The steps of the window's tutorial (<see cref="BaviGeometry.Common.Tutorial"/>), or null when it has none.</summary>
            public Tutorial.Step[] TutorialSteps;
        }

        const float Width = 400f;   // 2.1.0: three buttons at the foot (Open Guide…, Walk Me Through, Documentation…); was 360
        const float MaxHeight = 420f;
        const float Pad = 10f;

        readonly Content _content;
        Vector2 _scroll;

        public HelpCard(Content content) { _content = content ?? new Content(); }

        static GUIContent _icon;
        static GUIContent Icon => _icon ??= new GUIContent(EditorGUIUtility.IconContent("_Help").image, "Quick steps and documentation");

        static GUIStyle _iconButton;
        static GUIStyle IconButton => _iconButton ??= new GUIStyle(EditorStyles.iconButton) { alignment = TextAnchor.MiddleCenter };

        /// <summary>The "?" in a window's title bar, from the window's <c>ShowButton(Rect)</c>.</summary>
        public static void TitleBarButton(Rect r, Content content)
        {
            if (GUI.Button(r, Icon, IconButton)) PopupWindow.Show(r, new HelpCard(content));
        }

        /// <summary>The "?" anywhere else, 16 px square, centred in <paramref name="r"/>. True when it opened the card.</summary>
        public static bool Button(Rect r, Content content)
        {
            Rect square = new Rect(r.x + Mathf.Floor((r.width - 16f) * 0.5f), r.y + Mathf.Floor((r.height - 16f) * 0.5f), 16f, 16f);
            if (!GUI.Button(square, Icon, IconButton)) return false;
            PopupWindow.Show(square, new HelpCard(content));
            return true;
        }

        // ── Styles ──

        static GUIStyle _title, _body, _number, _label;
        static GUIStyle TitleStyle => _title ??= new GUIStyle(BaviGui.CardTitleStyle) { wordWrap = false, clipping = TextClipping.Clip };
        static GUIStyle BodyStyle => _body ??= new GUIStyle(EditorStyles.label) { wordWrap = true, richText = false, alignment = TextAnchor.UpperLeft };
        static GUIStyle NumberStyle => _number ??= new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.UpperRight };
        static GUIStyle RowLabelStyle => _label ??= new GUIStyle(EditorStyles.boldLabel) { wordWrap = true, normal = { textColor = BaviGui.DimText } };

        // ── The pop-up ──

        public override Vector2 GetWindowSize()
        {
            float bodyH = MeasureBody(Width - Pad * 2f);
            float footerH = BaviGui.LineHeight + Pad * 2f + 4f;
            float total = BaviGui.HeaderHeight + Pad + bodyH + footerH;
            return new Vector2(Width, Mathf.Ceil(Mathf.Min(MaxHeight, total)));
        }

        public override void OnGUI(Rect rect)
        {
            BaviGui.DrawCardPanel(rect);

            Rect header = new Rect(rect.x + 1f, rect.y + 1f, rect.width - 2f, BaviGui.HeaderHeight);
            BaviGui.DrawHeaderBar(header, open: true);
            if (!string.IsNullOrEmpty(_content.Title))
            {
                float badgeW = _content.HasBadge ? BaviGui.PillBadgeWidth(BadgeText(_content)) + 8f : 0f;
                float titleMax = Mathf.Max(40f, header.width - 14f - badgeW);
                float titleW = Mathf.Min(titleMax, BaviGui.Fit(TitleStyle, _content.Title, 4f));
                GUI.Label(new Rect(header.x + 8f, header.y + 2f, titleW, header.height - 2f), _content.Title, TitleStyle);
                if (_content.HasBadge)
                    Badge(new Rect(header.x + 8f + titleW + 4f, header.y, badgeW, header.height), _content);
            }

            float footerH = BaviGui.LineHeight + Pad + 4f;
            float footerY = rect.yMax - footerH;
            if (Event.current.type == EventType.Repaint)
                EditorGUI.DrawRect(new Rect(rect.x + 1f, footerY - 1f, rect.width - 2f, 1f), BaviGui.FrameBorder);
            var footRow = new RowCutter(new Rect(rect.x + Pad, footerY + 3f, rect.width - Pad * 2f, BaviGui.LineHeight));
            if (!string.IsNullOrEmpty(_content.DocPage))
            {
                Rect docsRect = footRow.Right(BaviGui.Fit(EditorStyles.miniButton, DocsContent.text, 16f));
                if (GUI.Button(docsRect, BaviGui.Tip(docsRect, DocsContent), EditorStyles.miniButton))
                {
                    editorWindow?.Close();
                    OpenDocs(_content);
                }
            }
            string leftText = _content.Action != null ? _content.ActionLabel ?? "More…" : "Open Guide…";
            Rect leftRect = footRow.Left(Mathf.Min(footRow.Width, BaviGui.Fit(EditorStyles.miniButton, leftText, 16f)));
            if (GUI.Button(leftRect, leftText, EditorStyles.miniButton))
            {
                editorWindow?.Close();
                if (_content.Action != null) _content.Action();
                else OpenGuide(_content);
            }
            if (Tutorial.Has(_content))
            {
                // 2.1.0 (the owner, 2026-11-21): the window's tutorial again, from its first step; it stands in for Show Bar.
                footRow.Left(BaviGui.Gap);
                Rect walkRect = footRow.Left(Mathf.Min(footRow.Width, BaviGui.Fit(EditorStyles.miniButton, WalkContent.text, 16f)));
                if (GUI.Button(walkRect, BaviGui.Tip(walkRect, WalkContent), EditorStyles.miniButton))
                {
                    editorWindow?.Close();
                    Tutorial.Restart(_content);
                }
            }
            else if (_content.Action == null && !string.IsNullOrEmpty(_content.Id) && EditorPrefs.GetBool(FirstOpenKey(_content), false))
            {
                footRow.Left(BaviGui.Gap);
                Rect barRect = footRow.Left(Mathf.Min(footRow.Width, BaviGui.Fit(EditorStyles.miniButton, "Show Bar", 12f)));
                if (barRect.width >= 56f && GUI.Button(barRect, BaviGui.Tip(barRect, new GUIContent("Show Bar", "Show the quick next-step bar at the top of this window")), EditorStyles.miniButton))
                {
                    ResetDismissed(_content);
                    editorWindow?.Close();
                }
            }

            float viewY = header.yMax + 2f;
            float viewH = Mathf.Max(0f, footerY - viewY - 2f);
            float innerW = rect.width - Pad * 2f;
            float contentH = MeasureBody(innerW);
            bool needsScroll = contentH > viewH;
            float drawW = needsScroll ? innerW - 14f : innerW;
            if (needsScroll) contentH = MeasureBody(drawW);
            _scroll = GUI.BeginScrollView(new Rect(rect.x, viewY, rect.width, viewH), _scroll, new Rect(0f, 0f, rect.width - (needsScroll ? 16f : 0f), contentH));
            DrawPopupBody(Pad, 6f, drawW);
            GUI.EndScrollView();
        }

        float MeasureBody(float w)
        {
            float y = 6f;
            if (!string.IsNullOrEmpty(_content.Summary)) y += BodyStyle.CalcHeight(new GUIContent(_content.Summary), w) + 8f;
            for (int i = 0; i < _content.Steps.Length; i++)
            {
                if (i > 0) y += 5f;
                y += BodyStyle.CalcHeight(new GUIContent(_content.Steps[i]), w - 22f) + 4f;
            }
            bool hasNotes = (_content.Warnings != null && _content.Warnings.Length > 0) || (_content.Tips != null && _content.Tips.Length > 0);
            if (hasNotes)
            {
                y += 6f + RowLabelStyle.CalcHeight(new GUIContent("Good to know"), w) + 2f;
                foreach (string[] list in new[] { _content.Warnings, _content.Tips })
                {
                    if (list == null) continue;
                    for (int i = 0; i < list.Length; i++)
                        y += BodyStyle.CalcHeight(new GUIContent(list[i]), w - 22f) + 4f;
                }
            }
            return y + 6f;
        }

        void DrawPopupBody(float x, float y, float w)
        {
            if (!string.IsNullOrEmpty(_content.Summary))
            {
                float sh = BodyStyle.CalcHeight(new GUIContent(_content.Summary), w);
                GUI.Label(new Rect(x, y, w, sh), _content.Summary, BodyStyle);
                y += sh + 8f;
            }
            for (int i = 0; i < _content.Steps.Length; i++)
            {
                if (i > 0)
                {
                    EditorGUI.DrawRect(new Rect(x, y, w, 1f), BaviGui.RowRule);
                    y += 5f;
                }
                GUI.Label(new Rect(x, y, 18f, BaviGui.LineHeight), (i + 1) + ".", NumberStyle);
                float h = BodyStyle.CalcHeight(new GUIContent(_content.Steps[i]), w - 22f);
                GUI.Label(new Rect(x + 22f, y, w - 22f, h), _content.Steps[i], BodyStyle);
                y += h + 4f;
            }
            bool hasNotes = (_content.Warnings != null && _content.Warnings.Length > 0) || (_content.Tips != null && _content.Tips.Length > 0);
            if (hasNotes)
            {
                y += 6f;
                float hh = RowLabelStyle.CalcHeight(new GUIContent("Good to know"), w);
                GUI.Label(new Rect(x, y, w, hh), "Good to know", RowLabelStyle);
                y += hh + 2f;
                foreach (string[] list in new[] { _content.Warnings, _content.Tips })
                {
                    if (list == null) continue;
                    for (int i = 0; i < list.Length; i++)
                    {
                        GUI.Label(new Rect(x, y, 18f, BaviGui.LineHeight), "•", RowLabelStyle);
                        float h = BodyStyle.CalcHeight(new GUIContent(list[i]), w - 22f);
                        GUI.Label(new Rect(x + 22f, y, w - 22f, h), list[i], BodyStyle);
                        y += h + 4f;
                    }
                }
            }
        }

        // ── Experimental and Advanced ──

        public const string ExperimentalText = "Experimental";
        public const string ExperimentalTip = "Experimental: works, but may change. Check the result and keep a backup.";
        public const string AdvancedText = "Advanced";
        public const string AdvancedTip = "For advanced users: use with care, check the result, and keep a backup.";

        static string BadgeText(Content c) => c.Experimental ? ExperimentalText : AdvancedText;
        static string BadgeTip(Content c) => c.Experimental ? ExperimentalTip : AdvancedTip;

        /// <summary>
        /// The card's badge (Experimental or Advanced) at the left of <paramref name="r"/>, centred in its height (2.0.105:
        /// said once, here, on the pop-up, the first-open card and the Guide; it was a badge, a note and a Watch out line on
        /// one card).
        /// </summary>
        public static void Badge(Rect r, Content c)
        {
            if (c == null || !c.HasBadge) return;
            string text = BadgeText(c);
            var badge = new Rect(r.x, r.y, BaviGui.PillBadgeWidth(text), r.height);
            BaviGui.PillBadge(badge, text);
            GUI.Label(badge, BaviGui.Tip(badge, new GUIContent(string.Empty, BadgeTip(c))));
        }

        /// <summary>
        /// The badge just after a card header's <paramref name="title"/>, from the header's controls (drawn before the
        /// title, which starts at the bar's left); left out when it would reach them.
        /// </summary>
        public static void BadgeAfterTitle(ref RowCutter row, string title, Content c, GUIStyle titleStyle = null)
        {
            if (c == null || !c.HasBadge) return;
            // The title's own style measures it (2026-11-21: the Guide's heading is larger than a card title, and the
            // badge measured with the card's sat on "Weight Transfer").
            float x = row.Rest.x + BaviGui.Fit(titleStyle ?? BaviGui.CardTitleStyle, title, 2f) + 6f;
            if (x + BaviGui.PillBadgeWidth(BadgeText(c)) > row.Rest.xMax - 4f) return;
            Badge(new Rect(x, row.Rest.y, row.Rest.xMax - x, row.Rest.height), c);
        }

        // ── The documentation (the Guide review, 2026-11-20) ──

        /// <summary>The button that opens a card's documentation page.</summary>
        /// <summary>The "?" card's button that starts the window's tutorial again (<see cref="Tutorial.Restart"/>).</summary>
        public static readonly GUIContent WalkContent = new GUIContent("Walk Me Through",
            "Start this window's step-by-step tutorial again: each step outlines the field it is about.");

        public static readonly GUIContent DocsContent = new GUIContent("Documentation…",
            "Opens the illustrated documentation page in your browser.");

        /// <summary>Opens <paramref name="c"/>'s documentation page (<see cref="DocsUrl"/>); nothing when it has none.</summary>
        public static void OpenDocs(Content c)
        {
            if (c == null || string.IsNullOrEmpty(c.DocPage)) return;
            var info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(HelpCard).Assembly);
            PackageUrls urls = ReadPackageUrls(info?.resolvedPath);
            string url = DocsUrl(c.DocPage, urls?.documentationUrl ?? info?.documentationUrl, urls?.changelogUrl, info?.resolvedPath,
                Application.internetReachability == NetworkReachability.NotReachable);
            if (url != null) Application.OpenURL(url);
            else Debug.Log("[Bavi-Geometry] The documentation page " + c.DocPage + " was not found.");
        }

        /// <summary>package.json's addresses, read from the file: Unity's PackageInfo left changelogUrl empty for a local package (2026-11-28).</summary>
        [Serializable]
        internal sealed class PackageUrls
        {
            public string documentationUrl;
            public string changelogUrl;
        }

        /// <summary>The addresses in <paramref name="packageRoot"/>'s package.json, or null when it cannot be read.</summary>
        internal static PackageUrls ReadPackageUrls(string packageRoot)
        {
            if (string.IsNullOrEmpty(packageRoot)) return null;
            try
            {
                string file = System.IO.Path.Combine(packageRoot, "package.json");
                return System.IO.File.Exists(file) ? JsonUtility.FromJson<PackageUrls>(System.IO.File.ReadAllText(file)) : null;
            }
            catch (Exception) { return null; }
        }

        const string DocsFolder = "Documentation~/";
        const string ChangelogFile = "CHANGELOG.md";

        /// <summary>
        /// Where <paramref name="page"/> opens. Online, a documentation page (<c>Documentation~/x.md#part</c>) opens on the
        /// documentation website, <paramref name="documentationUrl"/> (package.json's, the site's root): <c>x.html#part</c>,
        /// the start page <c>index.html</c> (2026-11-28, the owner: a proper site instead of Markdown on GitHub, whose
        /// videos had to be uploaded to an issue). Any other file of the repository (<c>README.md#known-limits</c>) opens on
        /// GitHub beside <paramref name="changelogUrl"/> (package.json's, <c>…/blob/main/CHANGELOG.md</c>). Offline, or
        /// without those addresses, the copy installed with the package. Null when neither is there.
        /// </summary>
        internal static string DocsUrl(string page, string documentationUrl, string changelogUrl, string packageRoot, bool offline)
        {
            if (string.IsNullOrEmpty(page)) return null;
            string local = null;
            if (!string.IsNullOrEmpty(packageRoot))
            {
                string file = System.IO.Path.Combine(packageRoot, page.Split('#')[0]);
                if (System.IO.File.Exists(file)) local = "file:///" + file.Replace('\\', '/');
            }
            if (offline && local != null) return local;
            int hash = page.IndexOf('#');
            string path = hash < 0 ? page : page.Substring(0, hash);
            string part = hash < 0 ? "" : page.Substring(hash);
            if (path.StartsWith(DocsFolder, StringComparison.Ordinal) && path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrEmpty(documentationUrl) && documentationUrl.StartsWith("http", StringComparison.Ordinal))
            {
                string name = path.Substring(DocsFolder.Length, path.Length - DocsFolder.Length - 3);
                if (string.Equals(name, "README", StringComparison.OrdinalIgnoreCase)) name = "index";
                return documentationUrl.TrimEnd('/') + "/" + name + ".html" + part;
            }
            if (!string.IsNullOrEmpty(changelogUrl) && changelogUrl.EndsWith(ChangelogFile, StringComparison.Ordinal))
                return changelogUrl.Substring(0, changelogUrl.Length - ChangelogFile.Length) + page;
            return local;
        }

        // ── The Guide ──

        const string GuideLabel = "Not sure this is the right tool? Open the Guide…";

        /// <summary>
        /// Opens the Bavi-Geometry Guide after this GUI pass (a window opened in the middle of a layout can take its focus), at
        /// <paramref name="from"/>'s place in the guide when given, so Back walks to the questions that lead to it.
        /// </summary>
        public static void OpenGuide(Content from = null) => EditorApplication.delayCall += () => GuideWindow.OpenAt(from);

        // ── The first open (2.0.103) ──

        /// <summary>Test and capture hooks: never show the first-open card (the capture's ordinary shots), or always (its own shot).</summary>
        public static bool SuppressFirstOpen, ForceFirstOpen;

        /// <summary>The EditorPrefs key that remembers "Got it" (per machine; versioned, so changed help can be shown again).</summary>
        public static string FirstOpenKey(Content c) => "BaviGeometry_FirstOpen_v1_" + c.Id;

        /// <summary>
        /// How many Unity sessions a card shows in before it stops by itself (the owner, 2026-11-17: the cards "keep coming
        /// back"; each tool's card showed until its own Got it was pressed).
        /// </summary>
        public const int FirstOpenSessions = 3;

        /// <summary>The EditorPrefs key of "Hide All": no first-open card in any window on this machine.</summary>
        public const string HideAllKey = "BaviGeometry_FirstOpen_HideAll";

        /// <summary>The EditorPrefs key counting the Unity sessions a card has shown in (SessionState marks the session counted).</summary>
        public static string SessionsKey(Content c) => FirstOpenKey(c) + "_Sessions";

        static int SessionsShown(Content c) => EditorPrefs.GetInt(SessionsKey(c), 0);
        static bool CountedThisSession(Content c) => SessionState.GetBool(SessionsKey(c), false);

        /// <summary>
        /// The card is due: a guide with an Id whose "Got it" was not pressed on this machine, with Hide All not pressed,
        /// shown in fewer than <see cref="FirstOpenSessions"/> Unity sessions (or in this one already).
        /// </summary>
        public static bool IsFirstOpen(Content c) =>
            !SuppressFirstOpen && c != null && !string.IsNullOrEmpty(c.Id) &&
            (ForceFirstOpen || (!EditorPrefs.GetBool(FirstOpenKey(c), false) && !EditorPrefs.GetBool(HideAllKey, false) &&
                                (SessionsShown(c) < FirstOpenSessions || CountedThisSession(c))));

        /// <summary>The card was shown: count this Unity session once (never for a capture's forced shot).</summary>
        public static void CountShown(Content c)
        {
            if (ForceFirstOpen || c == null || string.IsNullOrEmpty(c.Id) || CountedThisSession(c)) return;
            SessionState.SetBool(SessionsKey(c), true);
            EditorPrefs.SetInt(SessionsKey(c), SessionsShown(c) + 1);
        }

        /// <summary>"Got it": the bar does not come back on this machine; "?" still shows the steps.</summary>
        public static void Dismiss(Content c)
        {
            if (c != null && !string.IsNullOrEmpty(c.Id)) EditorPrefs.SetBool(FirstOpenKey(c), true);
        }

        /// <summary>Re-shows the quick step bar for <paramref name="c"/>.</summary>
        public static void ResetDismissed(Content c)
        {
            if (c == null || string.IsNullOrEmpty(c.Id)) return;
            EditorPrefs.DeleteKey(FirstOpenKey(c));
            EditorPrefs.DeleteKey(SessionsKey(c));
            SessionState.EraseBool(SessionsKey(c));
        }

        /// <summary>"Hide All": no first-open bar in any Bavi-Geometry window on this machine; every "?" still works.</summary>
        public static void HideAll() => EditorPrefs.SetBool(HideAllKey, true);

        static readonly GUIContent DismissContent = new GUIContent("×", "Hide this bar (click ? anytime for steps)");
        static readonly GUIContent QuickStepsContent = new GUIContent("?", "Show full quick steps");

        /// <summary>
        /// Slim, calm next-step bar shown at the top of a tool window until dismissed (or after 3 sessions).
        /// Displays <paramref name="nextStep"/> when given (driven by window state), else <see cref="Content.Summary"/>.
        /// </summary>
        public static void FirstOpen(Content c, string nextStep = null)
        {
            if (!IsFirstOpen(c)) return;
            CountShown(c);
            string text = !string.IsNullOrEmpty(nextStep) ? nextStep : c.Summary ?? string.Empty;
            bool hasDocs = !string.IsNullOrEmpty(c.DocPage);
            const float padX = 8f, padY = 5f, closeW = 20f, helpW = 22f;
            float docsW = hasDocs ? BaviGui.Fit(EditorStyles.miniButton, DocsContent.text, 16f) : 0f;   // 2026-11-21: was fitted to "Docs…" and showed "umentati"
            float rightW = closeW + BaviGui.Gap + helpW + (hasDocs ? BaviGui.Gap + docsW : 0f);
            float avail = Mathf.Max(120f, EditorGUIUtility.currentViewWidth - 28f - padX * 2f - rightW - 8f);
            float textH = Mathf.Max(BaviGui.LineHeight, BodyStyle.CalcHeight(new GUIContent(text), avail));
            Rect box = GUILayoutUtility.GetRect(0f, textH + padY * 2f, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(box, BaviGui.InsetFill);
                BaviGui.DrawFrame(box);
            }
            var row = new RowCutter(new Rect(box.x + padX, box.y + padY, box.width - padX * 2f, box.height - padY * 2f));
            Rect close = BaviGui.Middle(row.Right(closeW), BaviGui.LineHeight);
            bool dismiss = GUI.Button(close, BaviGui.Tip(close, DismissContent), EditorStyles.miniButton);
            row.Right(BaviGui.Gap);
            Rect help = BaviGui.Middle(row.Right(helpW), BaviGui.LineHeight);
            if (GUI.Button(help, BaviGui.Tip(help, QuickStepsContent), EditorStyles.miniButton)) PopupWindow.Show(help, new HelpCard(c));
            if (hasDocs)
            {
                row.Right(BaviGui.Gap);
                Rect docs = BaviGui.Middle(row.Right(docsW), BaviGui.LineHeight);
                if (GUI.Button(docs, BaviGui.Tip(docs, DocsContent), EditorStyles.miniButton)) OpenDocs(c);
            }
            row.Right(6f);
            GUI.Label(row.Rest, text, BodyStyle);
            EditorGUILayout.Space(4f);
            if (dismiss) Dismiss(c);
        }

        /// <summary>Draws calm Good to know bullet items after steps, omitting empty sections.</summary>
        public static void DrawSections(Content c)
        {
            bool hasNotes = (c.Warnings != null && c.Warnings.Length > 0) || (c.Tips != null && c.Tips.Length > 0);
            if (!hasNotes) return;
            EditorGUILayout.Space(4f);
            GUILayout.Label("Good to know", RowLabelStyle);
            DrawBulletItems(c.Warnings);
            DrawBulletItems(c.Tips);
        }

        static void DrawBulletItems(string[] items)
        {
            if (items == null) return;
            for (int i = 0; i < items.Length; i++)
            {
                EditorGUILayout.BeginHorizontal();
                GUILayout.Label("•", RowLabelStyle, GUILayout.Width(18f));
                GUILayout.Label(items[i], BodyStyle);
                EditorGUILayout.EndHorizontal();
            }
        }

        /// <summary>The numbered steps with subtle separators, in the layout of the window they are drawn in.</summary>
        public static void DrawSteps(Content c)
        {
            for (int i = 0; i < c.Steps.Length; i++)
            {
                if (i > 0)
                {
                    Rect line = GUILayoutUtility.GetRect(0f, 1f, GUILayout.ExpandWidth(true));
                    if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(line, BaviGui.RowRule);
                    EditorGUILayout.Space(2f);
                }
                EditorGUILayout.BeginHorizontal();
                GUILayout.Label((i + 1) + ".", NumberStyle, GUILayout.Width(18f));
                GUILayout.Label(c.Steps[i], BodyStyle);
                EditorGUILayout.EndHorizontal();
            }
        }
    }
}
