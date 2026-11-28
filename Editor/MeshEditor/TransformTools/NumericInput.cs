using System.Text;
using UnityEngine;

namespace BaviGeometry.MeshEditor.TransformTools
{
    /// <summary>
    /// The numbers typed while G, R or S runs (Docs/31, T2): Blender's numeric input. Three fields,
    /// X, Y and Z; the transform reads them through <see cref="TryGet"/>.
    ///
    /// | Key | Simple mode | Advanced mode (after = or numpad *) |
    /// |---|---|---|
    /// | Digits, period | Typed into the field | Typed, with units and operators (<see cref="TypedValue"/>) |
    /// | Minus | Negates the field | Typed; Ctrl+Minus negates |
    /// | Slash | The reciprocal (2 / is 0.5) | Typed; Ctrl+Slash takes the reciprocal |
    /// | Tab, Ctrl+Tab | The next or previous field; the fields become separate (Scale is no longer uniform) | The same |
    /// | Backspace | Deletes a character; on an empty field, gives the transform back to the mouse | The same |
    /// | X, Y, Z | Axis lock (the transform's own keys) | Typed; Ctrl+X, Y, Z lock the axis |
    /// | Ctrl+= | | Back to simple mode |
    /// </summary>
    internal sealed class NumericInput
    {
        // Three strings, not an array or builders: the modal transform outlives the session and
        // must hold no buffers after it (SessionEndReleaseTests).
        string _x = "", _y = "", _z = "";

        string Get(int i) => i == 0 ? _x : i == 1 ? _y : _z;
        void Put(int i, string text) { if (i == 0) _x = text; else if (i == 1) _y = text; else _z = text; }

        /// <summary>True once anything was typed: the transform follows the fields, not the mouse.</summary>
        public bool Active { get; private set; }
        public bool Advanced { get; private set; }
        public int Index { get; private set; }
        /// <summary>Tab was used: each field stands for its own axis.</summary>
        public bool Separate { get; private set; }

        public void Reset()
        {
            _x = _y = _z = "";
            Active = Advanced = Separate = false;
            Index = 0;
        }

        public string Text(int field) => Get(field);

        /// <summary>Field <paramref name="field"/>'s value, or false when it is empty or not a whole expression (the transform uses the field's default then).</summary>
        public bool TryGet(int field, TypedValue.Kind kind, out float value)
        {
            value = 0f;
            if (!TypedValue.TryEvaluate(Text(field), kind, out double v)) return false;
            value = (float)v;
            return true;
        }

        /// <summary>A key while the transform runs. True when it was taken (the transform should apply the fields again).</summary>
        public bool HandleKey(Event e)
        {
            if (e == null || e.type != EventType.KeyDown) return false;
            bool ctrl = e.control || e.command;

            // In advanced mode the text arrives as characters, in their own events.
            if (e.keyCode == KeyCode.None)
            {
                if (!Advanced || ctrl || e.character == '\0') return false;
                char c = e.character;
                if (!char.IsLetterOrDigit(c) && "+-*/(). ".IndexOf(c) < 0) return false;
                Append(c);
                return true;
            }

            switch (e.keyCode)
            {
                case KeyCode.Backspace:
                    if (!Active) return false;
                    string field = Get(Index);
                    if (field.Length > 0) Put(Index, field.Substring(0, field.Length - 1));
                    else Reset();   // an empty field: back to the mouse
                    return true;
                case KeyCode.Tab:
                    Index = (Index + (e.shift || ctrl ? 2 : 1)) % 3;
                    Separate = true;
                    Active = true;
                    return true;
                case KeyCode.KeypadMultiply:
                case KeyCode.Equals when !(Advanced && e.shift):   // Shift+= is a typed plus in advanced mode
                    if (ctrl) Advanced = false;
                    else { Advanced = true; Active = true; }
                    return true;
            }

            if (Advanced)
            {
                if (ctrl && (e.keyCode == KeyCode.Minus || e.keyCode == KeyCode.KeypadMinus)) { Negate(); return true; }
                if (ctrl && (e.keyCode == KeyCode.Slash || e.keyCode == KeyCode.KeypadDivide)) { Reciprocal(); return true; }
                // The key's character comes next and is typed then; the key itself is taken here,
                // so X, Y and Z type letters (units) rather than lock an axis.
                return !ctrl && IsTextKey(e.keyCode);
            }

            int digit = Digit(e.keyCode);
            if (digit >= 0) { Append((char)('0' + digit)); return true; }
            switch (e.keyCode)
            {
                case KeyCode.Period:
                case KeyCode.KeypadPeriod:
                    if (Text(Index).IndexOf('.') < 0) Append('.');
                    return true;
                case KeyCode.Minus:
                case KeyCode.KeypadMinus:
                    Negate();
                    return true;
                case KeyCode.Slash:
                case KeyCode.KeypadDivide:
                    Reciprocal();
                    return true;
            }
            return false;
        }

        void Append(char c)
        {
            Put(Index, Get(Index) + c);
            Active = true;
        }

        void Negate()
        {
            string text = Get(Index);
            if (text.StartsWith("-(") && text.EndsWith(")")) text = text.Substring(2, text.Length - 3);
            else if (!Advanced && text.StartsWith("-")) text = text.Substring(1);
            else text = Advanced && text.Length > 0 ? "-(" + text + ")" : "-" + text;
            Put(Index, text);
            Active = true;
        }

        void Reciprocal()
        {
            string text = Get(Index);
            if (text.Length == 0) return;
            if (text.StartsWith("1/(") && text.EndsWith(")")) text = text.Substring(3, text.Length - 4);
            else if (text.StartsWith("1/")) text = text.Substring(2);
            else text = Advanced ? "1/(" + text + ")" : "1/" + text;
            Put(Index, text);
            Active = true;
        }

        static int Digit(KeyCode k)
        {
            if (k >= KeyCode.Alpha0 && k <= KeyCode.Alpha9) return k - KeyCode.Alpha0;
            if (k >= KeyCode.Keypad0 && k <= KeyCode.Keypad9) return k - KeyCode.Keypad0;
            return -1;
        }

        static bool IsTextKey(KeyCode k) =>
            Digit(k) >= 0 || (k >= KeyCode.A && k <= KeyCode.Z) || k == KeyCode.Period || k == KeyCode.KeypadPeriod
            || k == KeyCode.Minus || k == KeyCode.KeypadMinus || k == KeyCode.Plus || k == KeyCode.KeypadPlus
            || k == KeyCode.Slash || k == KeyCode.KeypadDivide || k == KeyCode.Space || k == KeyCode.Equals
            || k == KeyCode.LeftParen || k == KeyCode.RightParen;

        /// <summary>The fields for the status bar: the one being typed in brackets with a caret, "=" before them in advanced mode; "?" after a field that is not a whole value.</summary>
        public string Describe(string[] names, TypedValue.Kind kind, int count)
        {
            var sb = new StringBuilder();
            if (Advanced) sb.Append("= ");
            for (int i = 0; i < count; i++)
            {
                if (i > 0) sb.Append("   ");
                if (names != null && names[i] != null) sb.Append(names[i]).Append(": ");
                string text = Text(i);
                bool bad = text.Length > 0 && !TypedValue.TryEvaluate(text, kind, out _);
                if (i == Index) sb.Append('[').Append(text).Append("|]");
                else sb.Append(text.Length > 0 ? text : "–");
                if (bad) sb.Append(" ?");
            }
            return sb.ToString();
        }
    }
}
