using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// A WINDOW'S TUTORIAL (2.1.0, the owner, 2026-11-21: "make the steps inside of the transfer windows a guide/tutorial
    /// … conditionally highlight certain areas the user needs to fill or address and allow them to progress"). The
    /// window's steps, one at a time: a blue bar at the window's top says which step ("Step 2 of 7 · Target root") with
    /// Back, Next or Skip, and Exit; the row or box the step is about gets a blue outline and the step's number, and the
    /// step's text stands in a blue note right beside it.
    ///
    ///     ┃ Step 2 of 7 · Target root                    [Back] [Skip] [Exit]   the bar, above the scroll view
    ///       Source renderer   [Body                     ]
    ///     ❷┏━Target root━━━━━[None (Game Object)━━━━━━━]┓                       the outline and the number
    ///      ┃ ▲ Pick the outfit's own root object. Its meshes are listed under it. ┃   the note, in the layout
    ///
    /// | Rule | Why (the owner's answers, ROADMAP "The transfer windows' tutorial") |
    /// |---|---|
    /// | Runs by itself the first time on this machine, in the tip bar's place, and stays on while under way in that Unity session; never by itself again (the owner, 2026-11-21); Walk Me Through (the first card's header, the "?" card) starts it again; Exit, Close or Finish ends it | A newcomer gets it without looking for it; it never comes back to annoy anyone |
    /// | A step the window sees done moves on by itself; a step with nothing to detect (look at the Viewer) has Next (the primary button); Back and Skip always | No click for what the window can see |
    /// | A done step that comes undone (the source cleared, a setting changed after Generate) is the step again | The outline is always on what is missing now |
    /// | After Back the step waits for Next: it does not move on although it is done | Back is for reading a step again |
    /// | A blue frame and the number, nothing dimmed; the window opens the step's box and scrolls it into view | Calm, everything stays usable (page 37) |
    /// | The step's text beside the outline (the owner: "the Step text to follow alongside the blue outline"): in the layout under or over a row of the cards (<see cref="Note"/>), so it never covers the next field; floating beside a button of the bottom bar or the Viewer pane (<see cref="FloatingNote"/>) | The eye is on the outline; the bar only counts the steps |
    /// | The bar's buttons act on the next layout event | A click changes which rows have a note; the rest of that click's pass must lay out as its layout did |
    ///
    /// The window gives the steps (from <see cref="ToolGuides"/>, the card's <see cref="HelpCard.Content.TutorialSteps"/>)
    /// and a done test per id (null: nothing to detect); calls <see cref="Update"/> on its layout event; draws
    /// <see cref="DrawBar"/> above its scroll view; calls <see cref="Mark"/> with the rect of each row a step is about and
    /// <see cref="Note"/> beside it; and <see cref="FloatingNote"/> last.
    /// </summary>
    public sealed class Tutorial
    {
        /// <summary>One step: the id the window marks its row with, its short title (in the bar) and what it says (the note).</summary>
        public readonly struct Step
        {
            public readonly string Id, Title, Text;
            public Step(string id, string title, string text) { Id = id; Title = title; Text = text; }
        }

        readonly HelpCard.Content _help;
        readonly Step[] _steps;
        readonly Func<string, bool?> _done;
        int _index;
        bool _held, _finished;
        int _shownIndex = -1;

        enum Pending { None, Back, Next, End }
        Pending _pending;

        /// <param name="done">True when the window sees the step with this id done; null when it cannot see it (Next).</param>
        public Tutorial(HelpCard.Content help, Step[] steps, Func<string, bool?> done)
        {
            _help = help;
            _steps = steps ?? Array.Empty<Step>();
            _done = done;
        }

        /// <summary>The window's tutorial from its card's <see cref="HelpCard.Content.TutorialSteps"/>.</summary>
        public Tutorial(HelpCard.Content help, Func<string, bool?> done) : this(help, help?.TutorialSteps, done) { }

        // ── Where it runs ──

        static readonly HashSet<string> RestartAsked = new HashSet<string>();

        /// <summary>The card's window has a tutorial: the "?" card offers Walk Me Through.</summary>
        public static bool Has(HelpCard.Content c) =>
            c != null && !string.IsNullOrEmpty(c.Id) && c.TutorialSteps != null && c.TutorialSteps.Length > 0;

        /// <summary>The EditorPrefs key that remembers Exit or the last step (per machine).</summary>
        public static string EndedKey(HelpCard.Content c) => "BaviGeometry_Tutorial_v1_" + c.Id + "_Ended";

        /// <summary>The EditorPrefs key that remembers the tutorial started by itself once on this machine (it never does again).</summary>
        public static string SeenKey(HelpCard.Content c) => "BaviGeometry_Tutorial_v1_" + c.Id + "_Seen";

        /// <summary>The SessionState key of a tutorial under way in this Unity session (a script reload or a new inspector keeps it on).</summary>
        static string UnderWayKey(HelpCard.Content c) => "BaviGeometry_Tutorial_" + c.Id + "_UnderWay";

        /// <summary>"Walk Me Through": the tutorial again, from its first step, in the window that has it.</summary>
        public static void Restart(HelpCard.Content c)
        {
            if (c == null || string.IsNullOrEmpty(c.Id)) return;
            RestartAsked.Add(c.Id);
            InternalEditorUtility.RepaintAllViews();
        }

        /// <summary>
        /// It shows now (the owner, 2026-11-21: "disable the walk through appearing multiple/after the first time … The button
        /// is always a option"): by itself only the first time on this machine, and then while it is under way in this Unity
        /// session; after Exit, Close or Finish only by Walk Me Through. Hide All on the tip bars stops it too. A capture's
        /// ordinary shots never show it (SuppressFirstOpen); its forced shots always do.
        /// </summary>
        public bool Running
        {
            get
            {
                if (_steps.Length == 0 || _help == null || string.IsNullOrEmpty(_help.Id)) return false;
                if (_endedHere && !RestartAskedHere) return false;
                if (HelpCard.SuppressFirstOpen) return false;
                if (HelpCard.ForceFirstOpen || RestartAskedHere || SessionState.GetBool(UnderWayKey(_help), false)) return true;
                return !EditorPrefs.GetBool(SeenKey(_help), false) && !EditorPrefs.GetBool(EndedKey(_help), false) &&
                       !EditorPrefs.GetBool(HelpCard.HideAllKey, false);
            }
        }

        /// <summary>Shown: remembered as seen on this machine and under way in this session (not in a capture's forced shot).</summary>
        internal void MarkShown()
        {
            if (_help == null || string.IsNullOrEmpty(_help.Id) || HelpCard.ForceFirstOpen) return;
            if (!EditorPrefs.GetBool(SeenKey(_help), false)) EditorPrefs.SetBool(SeenKey(_help), true);
            if (!SessionState.GetBool(UnderWayKey(_help), false)) SessionState.SetBool(UnderWayKey(_help), true);
        }

        /// <summary>Ended in this window (Exit, Finish, Close): off at once, also where nothing is remembered (a capture).</summary>
        bool _endedHere;
        bool RestartAskedHere => _help != null && !string.IsNullOrEmpty(_help.Id) && RestartAsked.Contains(_help.Id);

        // ── The step ──

        public int Count => _steps.Length;
        /// <summary>The current step's index; <see cref="Count"/> once every step is done.</summary>
        public int Index => _finished ? _steps.Length : _index;
        public bool Finished => _finished;
        public bool Held => _held;
        /// <summary>The current step's id, or null once finished.</summary>
        public string CurrentId => _finished || _steps.Length == 0 ? null : _steps[_index].Id;
        /// <summary>The current step can only be passed by Next: nothing to detect, or held after Back.</summary>
        public bool NeedsNext => !_finished && (_held || Done(_index) == null);

        bool? Done(int i) => _done?.Invoke(_steps[i].Id);

        /// <summary>
        /// On the window's layout event: the bar's click, a Walk Me Through, then a step done by now moves on (skipping
        /// steps already done) and a done step that came undone is the step again.
        /// </summary>
        public void Update()
        {
            if (_steps.Length == 0) return;
            Pending pending = _pending;
            _pending = Pending.None;
            if (pending == Pending.Back) Back();
            else if (pending == Pending.Next) Next();
            else if (pending == Pending.End) End();
            if (_help != null && RestartAsked.Remove(_help.Id))
            {
                _endedHere = false;
                if (!HelpCard.ForceFirstOpen) SessionState.SetBool(UnderWayKey(_help), true);   // on until it ends again
                _index = 0;
                _held = _finished = false;
                MoveOn();
            }
            if (_held) return;
            // The first earlier step that came undone (a detectable one; Next steps stay passed).
            for (int i = 0; i < Math.Min(_index, _steps.Length); i++)
                if (Done(i) == false)
                {
                    _index = i;
                    _finished = false;
                    return;
                }
            if (_finished)
            {
                // The last step undone again (Apply undone): back on it.
                if (Done(_steps.Length - 1) == false) { _finished = false; _index = _steps.Length - 1; }
                return;
            }
            MoveOn();
        }

        /// <summary>Past every step from here that is done; a Next step stops it.</summary>
        void MoveOn()
        {
            while (_index < _steps.Length && Done(_index) == true) _index++;
            if (_index >= _steps.Length) { _index = _steps.Length - 1; _finished = true; }
        }

        /// <summary>Next or Skip: the step after this one (and on past done ones).</summary>
        public void Next()
        {
            if (_finished) return;
            _held = false;
            _index++;
            if (_index >= _steps.Length) { _index = _steps.Length - 1; _finished = true; return; }
            MoveOn();
        }

        /// <summary>Back: the step before, held there until Next.</summary>
        public void Back()
        {
            if (_finished) { _finished = false; _held = true; return; }
            if (_index == 0) return;
            _index--;
            _held = true;
        }

        /// <summary>Exit, or Close after the last step: not shown again on this machine (Walk Me Through brings it back).</summary>
        public void End()
        {
            _endedHere = true;
            if (_help == null || string.IsNullOrEmpty(_help.Id) || HelpCard.ForceFirstOpen) return;
            EditorPrefs.SetBool(EndedKey(_help), true);
            SessionState.EraseBool(UnderWayKey(_help));
            HelpCard.Dismiss(_help);   // the tip bar it stood in for does not come back either
        }

        /// <summary>The step changed since the last call: the window opens its box and scrolls to it.</summary>
        public bool TakeEntered(out string id)
        {
            id = CurrentId;
            int now = Index;
            if (now == _shownIndex) return false;
            _shownIndex = now;
            _scrollAsked = true;
            return id != null;
        }

        // ── Drawing ──

        /// <summary>The blue of the outline, the number, the bar's edge and the notes.</summary>
        public static Color Accent => EditorGUIUtility.isProSkin ? new Color(0.30f, 0.58f, 0.88f) : new Color(0.10f, 0.42f, 0.78f);
        /// <summary>The notes' and the bar's fill: the card fill tinted with the blue, so they stand apart from every card.</summary>
        static Color Tint => Color.Lerp(BaviGui.CaptionFill, Accent, EditorGUIUtility.isProSkin ? 0.28f : 0.18f);

        Rect _markRect;
        bool _hasMark, _scrollAsked;
        /// <summary>This repaint's marks outside the scroll view (screen space): the floating note points at each.</summary>
        readonly List<Rect> _floating = new List<Rect>();
        /// <summary>The floating note and its button as last drawn (window space), for the next events' clicks.</summary>
        Rect _floatBox, _floatButton;
        bool _floatShown, _floatHasButton, _floatIsFinish;

        /// <summary>
        /// Where the window draws the row or box a step is about: the current step's gets the outline (on Repaint) and is
        /// remembered for the scroll and the floating note. <paramref name="inScroll"/>: the rect is in the scroll view's
        /// content (its note is in the layout, <see cref="Note"/>); else the floating note points at it, and a step may
        /// mark several (Apply and Copy to Component…).
        /// </summary>
        public void Mark(string id, Rect r, bool inScroll = true)
        {
            if (id == null || id != CurrentId || Event.current.type != EventType.Repaint || !Running) return;
            if (inScroll)
            {
                _markRect = r;
                _hasMark = true;
            }
            else _floating.Add(GUIUtility.GUIToScreenRect(r));
            DrawOutline(r, Index + 1);
        }

        /// <summary>The bubble's button: Next on a step the window cannot see done, Finish on the last step; else none.</summary>
        internal GUIContent BubbleButton =>
            _finished ? null
            : _index == _steps.Length - 1 ? FinishContent
            : NeedsNext ? NextContent
            : null;

        static readonly GUIContent FinishContent = new GUIContent("Finish", "End the tutorial: every step is done. The ? at the top right has Walk Me Through to start it again.");

        /// <summary>Marks what the last GUILayout call drew (<see cref="GUILayoutUtility.GetLastRect"/>).</summary>
        public void MarkLast(string id, bool inScroll = true)
        {
            if (id != CurrentId || Event.current.type != EventType.Repaint || !Running) return;
            Mark(id, GUILayoutUtility.GetLastRect(), inScroll);
        }

        /// <summary>
        /// The step's text in a blue note, in the layout right under (or, <paramref name="above"/>, over) the row marked
        /// <paramref name="id"/>, its arrow pointing at the row. Draws nothing unless it is the current step.
        /// </summary>
        /// <param name="text">The bubble's own text, when a step has two (the component's Run at Build and Apply); else the step's.</param>
        /// <param name="button">False: no Next or Finish in this bubble (the step's other bubble has it).</param>
        public void Note(string id, bool above = false, string text = null, bool button = true)
        {
            if (id == null || id != CurrentId || !Running) return;
            text ??= _steps[_index].Text;
            const float padX = 8f, padY = 5f, arrow = 6f;
            GUIContent shown = button ? BubbleButton : null;
            float buttonW = shown != null ? BaviGui.Fit(BaviGui.PrimaryButtonStyle, shown.text, 18f) + 8f : 0f;
            // Measured by the layout at the width the bubble really gets (a card's body in the component is narrower than
            // the inspector): the style's padding holds the margins and the button's room.
            GUIStyle wrap = NoteLayoutStyle(buttonW);
            var content = new GUIContent(text);
            if (!above) EditorGUILayout.Space(arrow);
            // No MinHeight: given one, the layout takes it instead of the measured height and cuts the lines (the Preview
            // step's three lines showed two); one line and the margins are taller than the button anyway.
            Rect r = GUILayoutUtility.GetRect(content, wrap, GUILayout.ExpandWidth(true));
            if (above) EditorGUILayout.Space(arrow + 2f);
            else EditorGUILayout.Space(2f);
            // Under a mark drawn just before it (this pass), the arrow points at the mark's middle: a small control at the
            // right (Weight Transfer's preset) is pointed at, not the row's start.
            float arrowX = !above && _hasMark ? Mathf.Clamp(_markRect.center.x, r.x + 14f, r.xMax - 14f) : r.x + 22f;
            if (Event.current.type == EventType.Repaint) DrawNoteBox(r, above ? -1 : 1, new[] { arrowX });
            GUI.Label(r, content, wrap);
            if (shown != null)
            {
                var b = new Rect(r.xMax - padX - buttonW + 8f, r.y + padY, buttonW - 8f, 20f);
                if (GUI.Button(b, BaviGui.Tip(b, shown), BaviGui.PrimaryButtonStyle)) _pending = shown == FinishContent ? Pending.End : Pending.Next;
            }
        }

        /// <summary>
        /// First in the window's GUI pass: a click on the floating note (drawn last, over the window) is its own, never the
        /// control under it; its button acts at the next layout.
        /// </summary>
        public void TakeFloatingClick()
        {
            Event e = Event.current;
            if (!_floatShown || !Running || !e.isMouse || !_floatBox.Contains(e.mousePosition)) return;
            if (e.type == EventType.MouseDown && e.button == 0 && _floatHasButton && _floatButton.Contains(e.mousePosition))
            {
                _pending = _floatIsFinish ? Pending.End : Pending.Next;
                GUI.changed = true;
            }
            e.Use();
        }

        /// <summary>
        /// Last in the window's GUI pass: the bubble for marks the layout has no room by (the bottom bar's buttons, the
        /// Viewer beside the cards), with an arrow at each: above them near the window's foot, else inside the mark under
        /// its first rows. Its button is drawn here and clicked through <see cref="TakeFloatingClick"/>.
        /// <paramref name="footTop"/>: the top of the window's bottom bar; a bubble for its buttons stands above all of it,
        /// so the bar's status stays readable.
        /// </summary>
        public void FloatingNote(Rect window, float footTop)
        {
            if (!Running || _finished) { _floatShown = false; return; }
            if (Event.current.type == EventType.Repaint)
            {
                _floatShown = _floating.Count > 0;
                if (!_floatShown) return;
                var marks = new List<Rect>();
                Rect span = default;
                foreach (Rect s in _floating)
                {
                    Rect m = GUIUtility.ScreenToGUIRect(s);
                    span = marks.Count == 0 ? m : Rect.MinMaxRect(Mathf.Min(span.xMin, m.xMin), Mathf.Min(span.yMin, m.yMin),
                        Mathf.Max(span.xMax, m.xMax), Mathf.Max(span.yMax, m.yMax));
                    marks.Add(m);
                }
                string text = _steps[_index].Text;
                const float padX = 8f, padY = 5f;
                GUIContent button = BubbleButton;
                float buttonW = button != null ? BaviGui.Fit(BaviGui.PrimaryButtonStyle, button.text, 18f) + 8f : 0f;
                bool nearFoot = span.y > window.yMax - 80f;
                // Above buttons at the foot it may span them all; inside a mark it stays within the mark.
                float w = nearFoot ? Mathf.Min(Mathf.Max(320f, span.width + 20f), window.width - 16f)
                    : Mathf.Max(160f, Mathf.Min(420f, span.width - 24f));
                float h = Mathf.Max(button != null ? 20f : 0f, NoteStyle.CalcHeight(new GUIContent(text), w - padX * 2f - buttonW)) + padY * 2f;
                float x = nearFoot ? span.xMax - w + 6f : span.x + 10f;
                x = nearFoot ? Mathf.Clamp(x, window.x + 8f, window.xMax - w - 8f) : Mathf.Clamp(x, span.x + 12f, Mathf.Max(span.x + 12f, span.xMax - w - 12f));
                // Inside a tall mark (the Viewer), under its first rows: its Shape and Weight rows are what the step names.
                float y = nearFoot ? Mathf.Min(span.y, footTop) - h - 9f : Mathf.Max(span.y, window.y) + Mathf.Min(186f, span.height * 0.35f);   // under the Viewers' rows: about 115 px (Advanced), 170 (Weight Transfer)
                _floatBox = new Rect(x, y, w, h);
                _floatHasButton = button != null;
                _floatIsFinish = button == FinishContent;
                _floatButton = button != null ? new Rect(_floatBox.xMax - padX - buttonW + 8f, _floatBox.y + padY, buttonW - 8f, 20f) : default;
                // A shadow, so the bubble reads as lying over the window.
                EditorGUI.DrawRect(new Rect(_floatBox.x + 2f, _floatBox.y + 2f, _floatBox.width, _floatBox.height), new Color(0f, 0f, 0f, 0.35f));
                var arrows = new float[marks.Count];
                for (int i = 0; i < marks.Count; i++) arrows[i] = Mathf.Clamp(marks[i].center.x, _floatBox.x + 14f, _floatBox.xMax - 14f);
                DrawNoteBox(_floatBox, nearFoot ? -1 : 0, arrows);
                GUI.Label(new Rect(_floatBox.x + padX, _floatBox.y + padY, _floatBox.width - padX * 2f - buttonW, _floatBox.height - padY * 2f), text, NoteStyle);
                if (button != null) BaviGui.PrimaryButtonStyle.Draw(_floatButton, button, _floatButton.Contains(Event.current.mousePosition), false, false, false);
            }
        }

        /// <summary>The note: the tinted fill, a blue frame, and an arrow at each of <paramref name="arrowXs"/> (1 up, -1 down, 0 none).</summary>
        static void DrawNoteBox(Rect r, int arrowDir, float[] arrowXs)
        {
            Color a = Accent;
            EditorGUI.DrawRect(r, Tint);
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 1f), a);
            EditorGUI.DrawRect(new Rect(r.x, r.yMax - 1f, r.width, 1f), a);
            EditorGUI.DrawRect(new Rect(r.x, r.y, 1f, r.height), a);
            EditorGUI.DrawRect(new Rect(r.xMax - 1f, r.y, 1f, r.height), a);
            if (arrowDir != 0)
            {
                // A small triangle on the edge toward each outlined row or button, filled with the frame's blue.
                float baseY = arrowDir > 0 ? r.y : r.yMax, tipY = baseY - arrowDir * 6f;
                Color was = Handles.color;
                Handles.color = a;
                foreach (float x in arrowXs)
                    Handles.DrawAAConvexPolygon(new Vector3(x - 6f, baseY, 0f), new Vector3(x + 6f, baseY, 0f), new Vector3(x, tipY, 0f));
                Handles.color = was;
            }
        }

        /// <summary>
        /// After the scroll view: when the step changed, the scroll that shows its row whole (or its top, when taller than
        /// the view). True when <paramref name="scroll"/> changed.
        /// </summary>
        public bool TakeScroll(float viewHeight, ref Vector2 scroll)
        {
            if (!_scrollAsked || Event.current.type != EventType.Repaint) return false;
            _scrollAsked = false;
            if (!_hasMark) return false;   // a mark outside the scroll view (the bottom bar, the Viewer beside the cards)
            const float noteRoom = 64f;   // the bubble under or over the row stays in sight too
            float top = _markRect.y - noteRoom, bottom = _markRect.yMax + noteRoom;
            float y = scroll.y;
            if (bottom - top > viewHeight || top < y) y = top;
            else if (bottom > y + viewHeight) y = bottom - viewHeight;
            y = Mathf.Max(0f, y);
            if (Mathf.Approximately(y, scroll.y)) return false;
            scroll.y = y;
            return true;
        }

        static Texture2D _dot;

        /// <summary>A white anti-aliased disc, tinted when drawn (the step's number sits on it).</summary>
        static Texture2D Dot
        {
            get
            {
                if (_dot != null) return _dot;
                const int n = 32;
                _dot = new Texture2D(n, n, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear };
                var px = new Color[n * n];
                float c = (n - 1) * 0.5f, rad = n * 0.5f - 1f;
                for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float d = Mathf.Sqrt((x - c) * (x - c) + (y - c) * (y - c));
                    px[y * n + x] = new Color(1f, 1f, 1f, Mathf.Clamp01(rad - d + 0.5f));
                }
                _dot.SetPixels(px);
                _dot.Apply();
                return _dot;
            }
        }

        static GUIStyle _number, _stepStyle, _titleStyle, _note;
        static GUIStyle NumberStyle => _number ??= new GUIStyle(EditorStyles.boldLabel)
        {
            alignment = TextAnchor.MiddleCenter, fontSize = 10, padding = new RectOffset(0, 0, 0, 1), normal = { textColor = Color.white },
        };
        /// <summary>"Step 2 of 7" in the blue, a size up from the cards' titles (the owner: the bar should "pop out").</summary>
        static GUIStyle StepStyle => _stepStyle ??= new GUIStyle(EditorStyles.boldLabel)
        {
            fontSize = 13, alignment = TextAnchor.MiddleLeft, normal = { textColor = EditorGUIUtility.isProSkin ? new Color(0.55f, 0.76f, 1f) : Accent },
        };
        static GUIStyle TitleStyle => _titleStyle ??= new GUIStyle(EditorStyles.boldLabel)
        {
            fontSize = 13, alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip, normal = { textColor = BaviGui.TitleText },
        };
        static GUIStyle NoteStyle => _note ??= new GUIStyle(EditorStyles.label)
        {
            wordWrap = true, alignment = TextAnchor.UpperLeft, padding = new RectOffset(0, 0, 0, 0), normal = { textColor = BaviGui.TitleText },
        };

        static readonly Dictionary<int, GUIStyle> _noteLayout = new Dictionary<int, GUIStyle>();

        /// <summary>The bubble's text style with its margins (8 px, 5 px) and the button's room at the right, for the layout to measure.</summary>
        static GUIStyle NoteLayoutStyle(float buttonW)
        {
            int key = Mathf.RoundToInt(buttonW);
            if (_noteLayout.TryGetValue(key, out GUIStyle style)) return style;
            _noteLayout[key] = style = new GUIStyle(NoteStyle)
            {
                padding = new RectOffset(8, 8 + key, 5, 5), margin = new RectOffset(0, 0, 0, 0), clipping = TextClipping.Overflow,
            };
            return style;
        }

        /// <summary>The 2 px blue frame round <paramref name="r"/> and its number on the frame's left edge.</summary>
        static void DrawOutline(Rect r, int number)
        {
            Color a = Accent;
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 2f), a);
            EditorGUI.DrawRect(new Rect(r.x, r.yMax - 2f, r.width, 2f), a);
            EditorGUI.DrawRect(new Rect(r.x, r.y, 2f, r.height), a);
            EditorGUI.DrawRect(new Rect(r.xMax - 2f, r.y, 2f, r.height), a);
            const float d = 15f;
            var dot = new Rect(r.x - d * 0.5f + 1f, r.y + Mathf.Min(r.height, 20f) * 0.5f - d * 0.5f, d, d);
            Color was = GUI.color;
            GUI.color = a;
            GUI.DrawTexture(dot, Dot);
            GUI.color = was;
            GUI.Label(dot, number.ToString(), NumberStyle);
        }

        static readonly GUIContent BackContent = new GUIContent("Back", "The step before this one");
        static readonly GUIContent NextContent = new GUIContent("Next", "On to the next step");
        static readonly GUIContent SkipContent = new GUIContent("Skip", "Leave this step for now and go on to the next one");
        static readonly GUIContent ExitContent = new GUIContent("Exit", "End the tutorial. The ? at the top right has Walk Me Through to start it again.");
        static readonly GUIContent CloseContent = new GUIContent("Close", "End the tutorial. The ? at the top right has Walk Me Through to start it again.");
        internal const string FinishedTitle = "Every step is done";

        /// <summary>The bar's height: one row of the larger title and the buttons.</summary>
        const float BarHeight = 30f;

        /// <summary>
        /// The bar at the window's top, above its scroll view: "Step 2 of 7 · Target root" with Back, Next (the primary
        /// button) or Skip, and Exit; "Every step is done" with Back and Close at the end. The step's text is in its note,
        /// and in the bar's tooltip. Draws nothing when not <see cref="Running"/>. Returns the height it took, its space
        /// under it included.
        /// </summary>
        public float DrawBar(float width)
        {
            if (!Running) return 0f;
            if (Event.current.type == EventType.Repaint)
            {
                // This pass's marks come after the bar.
                _hasMark = false;
                _floating.Clear();
            }
            MarkShown();
            const float padX = 8f, gap = 4f;
            bool finished = _finished;
            GUIContent[] buttons = finished ? new[] { BackContent, CloseContent }
                : new[] { BackContent, NeedsNext ? NextContent : SkipContent, ExitContent };
            Rect box = GUILayoutUtility.GetRect(0f, BarHeight, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(box, Tint);
                Color a = Accent;
                EditorGUI.DrawRect(new Rect(box.x, box.y, box.width, 1f), a);
                EditorGUI.DrawRect(new Rect(box.x, box.yMax - 1f, box.width, 1f), a);
                EditorGUI.DrawRect(new Rect(box.xMax - 1f, box.y, 1f, box.height), a);
                EditorGUI.DrawRect(new Rect(box.x, box.y, 4f, box.height), a);
            }
            var row = new RowCutter(new Rect(box.x + padX + 2f, box.y, box.width - padX * 2f - 2f, box.height));
            int clicked = -1;
            for (int i = buttons.Length - 1; i >= 0; i--)
            {
                bool primary = buttons[i] == NextContent || buttons[i] == CloseContent;
                GUIStyle style = primary ? BaviGui.PrimaryButtonStyle : EditorStyles.miniButton;
                Rect b = BaviGui.Middle(row.Right(BaviGui.Fit(style, buttons[i].text, 18f)), primary ? 20f : BaviGui.LineHeight);
                bool enabled = !(buttons[i] == BackContent && _index == 0 && !finished);
                using (new EditorGUI.DisabledScope(!enabled))
                    if (GUI.Button(b, BaviGui.Tip(b, buttons[i]), style)) clicked = i;
                row.Right(gap);
            }
            row.Right(4f);
            string step = finished ? "Done" : $"Step {_index + 1} of {_steps.Length}";
            string title = finished ? FinishedTitle : _steps[_index].Title;
            Rect s = row.Left(Mathf.Min(row.Width, BaviGui.Fit(StepStyle, step, 2f)));
            string tip = finished ? "The ? at the top right has these steps, and Walk Me Through starts this again." : _steps[_index].Text;
            GUI.Label(s, new GUIContent(step, tip), StepStyle);
            if (row.Width > 30f)
            {
                Rect t = row.Rest;
                GUI.Label(t, new GUIContent("·  " + BaviGui.Ellipsize(title, TitleStyle, t.width - 14f), tip), TitleStyle);
            }
            EditorGUILayout.Space(6f);
            if (clicked >= 0)
            {
                // Acted on at the next layout event (Update): this pass's notes and rows stay as laid out.
                GUIContent pressed = buttons[clicked];
                _pending = pressed == BackContent ? Pending.Back
                    : pressed == NextContent || pressed == SkipContent ? Pending.Next
                    : Pending.End;
                GUI.changed = true;
            }
            return box.height + 6f;
        }
    }
}
