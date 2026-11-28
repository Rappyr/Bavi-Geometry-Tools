using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Rendering;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// THE KEYS PRESSED (2.0.102, the owner: "a Shortcut/key display when we activate things within Mesh Editor session
    /// to help make tutorials so people can see which key you press … also … indicate to the user when they triggered
    /// something and what they triggered … especially … selection so users aren't left confused when they click a
    /// certain way"). While a session runs, each key or click the Mesh Editor acts on is shown for a moment in the
    /// Scene view: the keys as key caps, then what they did.
    ///
    ///     [Ctrl] + [Click]   Shortest path
    ///     [G]                Move
    ///     [Shift] + [X]      Delete  ×2
    ///
    /// | Rule | Why |
    /// |---|---|
    /// | Only what the Mesh Editor acted on, named by the code that acted (<see cref="Did"/>), else, for a press on the model, by the tool and the modifiers held (<see cref="MouseWhat"/>) | A click on a pill, a camera orbit (Alt, the right and middle buttons) or a key Unity took is not ours to name; a name guessed from the press alone would say "Box select" for a click that selected one vertex. A key taken but not named (one the move swallows, F with nothing to size) is not shown: it did nothing |
    /// | A later step of the same input may rename it (<see cref="Rename"/>: the second G of G G starts moving by mouse) | The first name in an event stands otherwise |
    /// | A key whose command cannot run now is shown in the warning colour with "not now"; the status bar says why | The key was taken; the user should see that it was, and that nothing happened |
    /// | The same input again within <see cref="MergeSeconds"/> counts up (×3) | A held key repeats; [ and ] are pressed many times |
    /// | At most <see cref="MaxShown"/> lines, the newest at the bottom; each shown <see cref="ShowSeconds"/> | A tutorial shows a short sequence; more would cover the model |
    /// | Above the row of the Help pill and the mask field, and above the notices over the status bar (asymmetry, layered shapes, guessed quads, hidden faces); centred in the room left between Adjust Last Operation (bottom left) and the weight panel (bottom right) when they are shown; lines that would reach the toolbars are left out; not drawn while the help panel is open in the middle | The bottom centre is the one place no panel or toolbar of ours or Unity's takes by default; it moves none of them (a review found the first version in the Help pill's row, over the mask field in a narrow view) |
    /// | No repaint of its own but one when the oldest line is due to go | A Scene view repaint can cost milliseconds on a big mesh; a fade would repaint many times a second |
    /// | View ▸ Keys Pressed turns it off (<see cref="OverlaySettings.ShowKeysPressed"/>; on by default) | A user who knows the keys may not want it |
    /// | Nothing allocated per event while nothing is shown; a line's caps and widths are measured once | <see cref="BeginEvent"/> runs for every event of the Scene view |
    /// </summary>
    internal static class KeyDisplay
    {
        internal const double ShowSeconds = 2.5;
        internal const double MergeSeconds = 1.5;
        internal const int MaxShown = 3;

        internal sealed class Line
        {
            public string[] Caps;     // "Ctrl", "Click"
            public bool Mouse;        // the last cap is a mouse button: drawn with a mouse
            public string Keys;       // "Ctrl+Click": the caps joined, to compare
            public string What;       // "Shortest path"; empty: the keys alone
            public bool Refused;
            public int Count = 1;
            public double Last;
            // Measured on the first draw.
            public float[] CapWidths;
            public string Shown;
            public float WhatWidth, Width;
            public int MeasuredCount;
        }

        static readonly List<Line> _lines = new List<Line>();
        internal static IReadOnlyList<Line> Lines => _lines;
        internal static bool Any => _lines.Count > 0;

        /// <summary>Test hook: the clock in place of the editor's.</summary>
        internal static double? NowOverride;
        static double Now => NowOverride ?? EditorApplication.timeSinceStartup;

        // ── One event: what was pressed (before the handler), what it did (named during it) ──

        static EventType _type = EventType.Ignore;
        static KeyCode _key;
        static EventModifiers _mods;
        static int _button, _clicks;
        static string _did;
        static bool _drag, _refused, _toolsSaw;

        /// <summary>Before the Scene view handler sees the event: what is pressed.</summary>
        internal static void BeginEvent(Event e)
        {
            _did = null;
            _drag = _refused = _toolsSaw = false;
            // rawType: Unity reports a mouse event outside the current GUI clip as Ignore (a test failed by it when run alone).
            _type = e.rawType;
            if (_type != EventType.KeyDown && _type != EventType.MouseDown && _type != EventType.MouseUp) { _type = EventType.Ignore; return; }
            _key = e.keyCode;
            _mods = e.modifiers & (EventModifiers.Control | EventModifiers.Shift | EventModifiers.Alt | EventModifiers.Command);
            _button = e.button;
            _clicks = e.clickCount;
        }

        /// <summary>The code that acted on the event names what it did (the first name in an event stands).</summary>
        internal static void Did(string what, bool drag = false)
        {
            if (_did != null || _type == EventType.Ignore) return;
            _did = what;
            _drag = drag;
        }

        /// <summary>A later step of the same event names it better (the double tap that starts a move by mouse).</summary>
        internal static void Rename(string what)
        {
            if (_type == EventType.Ignore) return;
            _did = what;
            _refused = false;
        }

        /// <summary>
        /// A key whose command cannot run now: shown in the warning colour with why, "Paint Average: no painted group"
        /// (2.0.102 visual review: "not now" said it was refused but not why), else "not available here".
        /// </summary>
        internal static void Refused(string what, string reason = null)
        {
            if (_did != null || _type == EventType.Ignore) return;
            _did = what + ": " + (string.IsNullOrEmpty(reason) ? "not available here" : reason.TrimEnd('.'));
            _refused = true;
        }

        /// <summary>The press reached the active tool (not a pill, a panel or a button before it).</summary>
        internal static void ToolsSaw(Event e)
        {
            if (e.type != EventType.Used && e.rawType == EventType.MouseDown && _type == EventType.MouseDown) _toolsSaw = true;
        }

        /// <summary>After the handler (also when it ended the GUI pass with ExitGUI, as a popup does): show what it acted on.</summary>
        internal static void EndEvent(MeshEditorSession session, Event e)
        {
            EventType type = _type;
            _type = EventType.Ignore;   // one record per event, and no name from outside an event
            if (type == EventType.Ignore || !OverlaySettings.ShowKeysPressed) return;
            switch (type)
            {
                case EventType.KeyDown:
                {
                    if (_key == KeyCode.None || IsModifier(_key)) return;
                    bool used = e != null && e.type == EventType.Used;
                    string what = _did ?? (used ? KeyWhat(_key) : null);
                    if (string.IsNullOrEmpty(what)) return;
                    string[] caps = ModCaps(_mods, UI.Shortcuts.KeyCombo.Of(_key).ToDisplay());
                    Record(caps, what, _refused);
                    return;
                }
                case EventType.MouseDown:
                case EventType.MouseUp:
                {
                    string what = _did;
                    bool drag = _drag;
                    if (what == null && type == EventType.MouseDown && _toolsSaw && _button == 0 && (_mods & EventModifiers.Alt) == 0 && session != null)
                        what = MouseWhat(session.ActiveTool, _mods, GUIUtility.hotControl != 0, out drag);
                    if (what == null) return;
                    Record(MouseCaps(_mods, _button, _clicks, drag), what, false, mouse: true);
                    return;
                }
            }
        }

        // ── Naming ──

        static bool IsModifier(KeyCode k) => k == KeyCode.LeftShift || k == KeyCode.RightShift || k == KeyCode.LeftControl
            || k == KeyCode.RightControl || k == KeyCode.LeftAlt || k == KeyCode.RightAlt || k == KeyCode.LeftCommand
            || k == KeyCode.RightCommand || k == KeyCode.CapsLock;

        /// <summary>A key the Mesh Editor took that no code named: Esc and Enter end what is in progress; any other is left out.</summary>
        internal static string KeyWhat(KeyCode key) => key switch
        {
            KeyCode.Escape => "Cancel",
            KeyCode.Return or KeyCode.KeypadEnter => "Confirm",
            _ => null,
        };

        /// <summary>The modifier caps, then <paramref name="last"/>: built apart, so a key whose name holds '+' ("Num+") stays one cap.</summary>
        internal static string[] ModCaps(EventModifiers mods, string last)
        {
            var caps = new List<string>(4);
            if ((mods & EventModifiers.Control) != 0) caps.Add("Ctrl");
            if ((mods & EventModifiers.Command) != 0) caps.Add("Cmd");
            if ((mods & EventModifiers.Alt) != 0) caps.Add("Alt");
            if ((mods & EventModifiers.Shift) != 0) caps.Add("Shift");
            caps.Add(last);
            return caps.ToArray();
        }

        /// <summary>"Ctrl", "Click"; "Shift", "Double-click"; "Shift", "Right-click"; "Drag".</summary>
        internal static string[] MouseCaps(EventModifiers mods, int button, int clicks, bool drag) =>
            ModCaps(mods, drag ? "Drag" : button == 1 ? "Right-click" : button == 2 ? "Middle-click" : clicks >= 2 ? "Double-click" : "Click");

        /// <summary>
        /// A press on the model that no code named: what the active tool does with it, in the words of the status bar's
        /// hint (<see cref="MeshEditorSceneViewHandler.ToolHint"/>), and whether it is a drag (a stroke, a gizmo handle).
        /// Box Select names its own on the release (click or box); the transform tools name a click on the model, and a
        /// press that took a gizmo handle is a drag of it.
        /// </summary>
        internal static string MouseWhat(EditorTool tool, EventModifiers mods, bool tookHandle, out bool drag)
        {
            bool ctrl = (mods & EventModifiers.Control) != 0, shift = (mods & EventModifiers.Shift) != 0;
            drag = true;
            switch (tool)
            {
                case EditorTool.Move: return tookHandle ? "Move" : null;
                case EditorTool.Rotate: return tookHandle ? "Rotate" : null;
                case EditorTool.Scale: return tookHandle ? "Scale" : null;
                case EditorTool.BoxSelect: return null;
                case EditorTool.CircleSelect: return ctrl ? "Circle deselect" : "Circle select";
                case EditorTool.SculptGrab: return ctrl ? "Grab: push / pull" : "Grab";
                case EditorTool.SculptElasticGrab: return ctrl ? "Elastic Grab: push / pull" : "Elastic Grab";
                case EditorTool.SculptSmooth: return "Shape Smooth";
                case EditorTool.SculptErase: return "Undo Brush";
                case EditorTool.SculptBlendshapeErase: return "Shape Erase";
                case EditorTool.WeightPaintDraw: return ctrl ? "Paint: subtract" : "Paint";
                case EditorTool.WeightPaintSmooth: return ctrl ? "Paint Smooth: erase" : shift ? "Paint Smooth: all groups" : "Paint Smooth";
                case EditorTool.WeightPaintAverage: return ctrl ? "Paint Average: erase" : shift ? "Paint Average: all groups" : "Paint Average";
                case EditorTool.WeightPaintSmoothAll: return ctrl ? "Smooth All: erase" : "Smooth All Groups";
                case EditorTool.WeightPaintRestore: return "Paint Restore";
                case EditorTool.WeightGradientFill: return ctrl ? "Gradient Fill: subtract" : "Gradient Fill";
            }
            drag = false;
            switch (tool)
            {
                case EditorTool.WeightLineFill: return ctrl ? "Line Fill: subtract" : shift ? "Line Fill: add a point" : "Line Fill: place";
                case EditorTool.WeightFloodFill: return ctrl ? "Flood Fill: subtract" : shift ? "Flood Fill: every island" : "Flood Fill";
                default: return null;
            }
        }

        // ── The lines ──

        /// <summary>Add a line, or count up the newest when it is the same input within <see cref="MergeSeconds"/>.</summary>
        internal static void Record(string[] caps, string what, bool refused, bool mouse = false)
        {
            double now = Now;
            Prune(now);
            string keys = string.Join("+", caps);
            what ??= string.Empty;
            Line last = _lines.Count > 0 ? _lines[_lines.Count - 1] : null;
            if (last != null && last.Keys == keys && last.What == what && last.Refused == refused && now - last.Last <= MergeSeconds)
            {
                last.Count++;
                last.Last = now;
            }
            else
            {
                _lines.Add(new Line { Caps = caps, Keys = keys, What = what, Refused = refused, Mouse = mouse, Last = now });
                while (_lines.Count > MaxShown) _lines.RemoveAt(0);
            }
            Schedule();
            SceneView.RepaintAll();
        }

        /// <summary>Drop the lines shown long enough. True when any was dropped.</summary>
        internal static bool Prune(double now)
        {
            bool dropped = false;
            for (int i = _lines.Count - 1; i >= 0; i--)
                if (now - _lines[i].Last >= ShowSeconds) { _lines.RemoveAt(i); dropped = true; }
            return dropped;
        }

        internal static void Clear() => _lines.Clear();

        static bool _scheduled;

        static void Schedule()
        {
            if (_scheduled) return;
            _scheduled = true;
            EditorApplication.update += Tick;
        }

        static void Tick()
        {
            if (Prune(Now)) SceneView.RepaintAll();
            if (_lines.Count > 0) return;
            EditorApplication.update -= Tick;
            _scheduled = false;
        }

        // ── Drawing ──
        //
        // 2.0.102 visual review (for a tutorial video scaled to 1080p or less): text a size up (13 px, caps 12 px bold);
        // every line's pill opaque, only an older line's caps and words dimmed, the newest framed brighter; caps with a
        // lip under them, square for one character, so they read as keys; a mouse drawn in a mouse cap; the lines
        // left-aligned in one block, so the caps stand in a column; 12 px above the notices; two lines in a short view.

        const float LineHeight = 26f, CapHeight = 20f, Gap = 4f, PlusWidth = 14f, Pad = 10f, MouseGlyph = 13f;
        static GUIStyle _capStyle, _capDimStyle, _whatStyle, _whatDimStyle, _refusedStyle, _plusStyle, _countStyle;
        static readonly Color CapText = new Color(0.95f, 0.95f, 0.97f), CapTextDim = new Color(0.66f, 0.66f, 0.70f);
        static readonly Color WhatText = new Color(0.88f, 0.88f, 0.90f), WhatTextDim = new Color(0.62f, 0.62f, 0.66f);
        static GUIStyle CapStyle => _capStyle ??= new GUIStyle(EditorStyles.label)
        {
            fontSize = 12, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, padding = new RectOffset(7, 7, 0, 1),
            normal = { textColor = CapText },
        };
        static GUIStyle CapDimStyle => _capDimStyle ??= new GUIStyle(CapStyle) { normal = { textColor = CapTextDim } };
        static GUIStyle WhatStyle => _whatStyle ??= new GUIStyle(EditorStyles.label)
        {
            fontSize = 13, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(0, 0, 0, 0), normal = { textColor = WhatText },
        };
        static GUIStyle WhatDimStyle => _whatDimStyle ??= new GUIStyle(WhatStyle) { normal = { textColor = WhatTextDim } };
        static GUIStyle RefusedStyle => _refusedStyle ??= new GUIStyle(WhatStyle) { normal = { textColor = BaviGui.WarningText } };
        static GUIStyle PlusStyle => _plusStyle ??= new GUIStyle(EditorStyles.label)
        {
            fontSize = 12, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, padding = new RectOffset(0, 0, 0, 1),
            normal = { textColor = new Color(0.78f, 0.78f, 0.80f) },
        };
        static GUIStyle CountStyle => _countStyle ??= new GUIStyle(EditorStyles.label)
        {
            fontSize = 12, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(0, 0, 0, 0),
            normal = { textColor = WhatText },
        };
        static readonly GUIContent Scratch = new GUIContent();

        static float WidthOf(GUIStyle style, string text)
        {
            Scratch.text = text;
            return style.CalcSize(Scratch).x;
        }

        /// <summary>The lines shown at once: <see cref="MaxShown"/>, two in a Scene view under 600 px tall (they would reach the model).</summary>
        internal static int ShownFor(float viewHeight) => viewHeight < 600f ? 2 : MaxShown;

        /// <summary>
        /// The lines, stacked up from <paramref name="aboveY"/> (above the Help pill's row and the notices), as one block
        /// centred over the bar (<paramref name="barLeft"/> to <paramref name="barRight"/>, as the notices are) and moved
        /// only as far as needed to stay between <paramref name="left"/> and <paramref name="right"/> (the panels at the
        /// bottom corners, the help panel); the lines are left-aligned in it. A line that would rise above
        /// <paramref name="topY"/> (the toolbars) is left out. Call inside Handles.BeginGUI.
        /// </summary>
        internal static void Draw(float aboveY, float barLeft, float barRight, float left, float right, float topY, int shown)
        {
            if (Event.current.type != EventType.Repaint || _lines.Count == 0 || !OverlaySettings.ShowKeysPressed) return;
            Prune(Now);
            int first = Mathf.Max(0, _lines.Count - shown);
            float width = 0f;
            for (int i = first; i < _lines.Count; i++)
            {
                Measure(_lines[i]);
                width = Mathf.Max(width, _lines[i].Width);
            }
            float x = barLeft + (barRight - barLeft - width) * 0.5f;
            x = Mathf.Max(left, Mathf.Min(x, right - width));
            float y = aboveY - 12f;
            for (int i = _lines.Count - 1; i >= first; i--)
            {
                y -= LineHeight;
                if (y < topY) break;
                DrawLine(_lines[i], x, y, i == _lines.Count - 1);
                y -= Gap;
            }
        }

        static float CapWidth(Line line, int c)
        {
            float w = WidthOf(CapStyle, line.Caps[c]);
            if (line.Mouse && c == line.Caps.Length - 1) w += MouseGlyph - 2f;
            return line.Caps[c].Length == 1 ? Mathf.Max(CapHeight, w) : w;
        }

        static void Measure(Line line)
        {
            if (line.CapWidths != null && line.MeasuredCount == line.Count) return;
            line.CapWidths ??= new float[line.Caps.Length];
            float width = Pad;
            for (int c = 0; c < line.Caps.Length; c++)
            {
                line.CapWidths[c] = CapWidth(line, c);
                width += line.CapWidths[c] + (c > 0 ? PlusWidth : 0f);
            }
            line.Shown = line.What;
            line.WhatWidth = line.Shown.Length > 0 ? WidthOf(WhatStyle, line.Shown) : 0f;
            if (line.WhatWidth > 0f) width += 12f + line.WhatWidth;
            if (line.Count > 1) width += 8f + WidthOf(CountStyle, "\u00D7" + line.Count);
            line.Width = width + Pad;
            line.MeasuredCount = line.Count;
        }

        static void DrawLine(Line line, float px, float y, bool newest)
        {
            var pill = new Rect(px, y, line.Width, LineHeight);
            // Opaque for every line, so an older one keeps its contrast over a light mesh; the newest framed brighter.
            EditorGUI.DrawRect(new Rect(pill.x - 1f, pill.y - 1f, pill.width + 2f, pill.height + 2f),
                newest ? new Color(0.45f, 0.45f, 0.50f, 0.95f) : new Color(0.26f, 0.26f, 0.32f, 0.95f));
            EditorGUI.DrawRect(pill, new Color(0.08f, 0.08f, 0.11f, 0.92f));

            float x = pill.x + Pad;
            for (int c = 0; c < line.Caps.Length; c++)
            {
                if (c > 0)
                {
                    GUI.Label(new Rect(x, pill.y, PlusWidth, LineHeight), "+", PlusStyle);
                    x += PlusWidth;
                }
                var cap = new Rect(x, pill.y + (LineHeight - CapHeight) * 0.5f - 1f, line.CapWidths[c], CapHeight);
                // The key's lip: a darker band under its face, so it reads as a key and not a tag.
                GUI.DrawTexture(new Rect(cap.x, cap.y + 2f, cap.width, cap.height), Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f,
                    new Color(0.17f, 0.17f, 0.20f, 1f), 0f, 3f);
                GUI.DrawTexture(cap, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f,
                    newest ? new Color(0.34f, 0.34f, 0.38f, 1f) : new Color(0.24f, 0.24f, 0.27f, 1f), 0f, 3f);
                Rect text = cap;
                if (line.Mouse && c == line.Caps.Length - 1)
                {
                    DrawMouse(new Rect(cap.x + 7f, cap.y + (CapHeight - MouseGlyph) * 0.5f, 9f, MouseGlyph), line.Caps[c], newest);
                    text.xMin += MouseGlyph - 2f;
                }
                GUI.Label(text, line.Caps[c], newest ? CapStyle : CapDimStyle);
                x += cap.width;
            }
            if (line.WhatWidth > 0f)
            {
                x += 12f;
                GUI.Label(new Rect(x, pill.y, line.WhatWidth, LineHeight), line.Shown, line.Refused ? RefusedStyle : newest ? WhatStyle : WhatDimStyle);
                x += line.WhatWidth;
            }
            if (line.Count > 1) GUI.Label(new Rect(x + 8f, pill.y, 40f, LineHeight), "\u00D7" + line.Count, CountStyle);
        }

        /// <summary>A mouse, 9 × 13: an outline with the pressed button filled (left; right for a right-click; the wheel for the middle).</summary>
        static void DrawMouse(Rect r, string cap, bool newest)
        {
            Color line = newest ? CapText : CapTextDim;
            GUI.DrawTexture(r, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, line, 1f, 4f);
            float half = Mathf.Floor(r.width * 0.5f);
            Rect press = cap == "Right-click" ? new Rect(r.x + half, r.y, r.width - half, r.height * 0.45f)
                       : cap == "Middle-click" ? new Rect(r.x + half - 1f, r.y + 2f, 2f, r.height * 0.3f)
                       : new Rect(r.x, r.y, half + 0.5f, r.height * 0.45f);
            GUI.DrawTexture(press, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, line, 0f, 2f);
            EditorGUI.DrawRect(new Rect(r.x + 1f, r.y + r.height * 0.45f, r.width - 2f, 1f), line);
        }
    }
}
