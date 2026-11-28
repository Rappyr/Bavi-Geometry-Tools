using BaviGeometry.Common;
using System;
using UnityEngine;

namespace BaviGeometry.MeshEditor.UI.Shortcuts
{
    /// <summary>
    /// Immutable (KeyCode, modifiers) pair used as the identity of a shortcut
    /// binding. Only the four "real" chord modifiers (Control, Shift, Alt,
    /// Command) participate in equality — FunctionKey / Numeric / CapsLock are
    /// deliberately ignored so a binding defined as Ctrl+X works regardless
    /// of e.g. whether CapsLock happens to be on.
    /// </summary>
    [Serializable]
    public struct KeyCombo : IEquatable<KeyCombo>
    {
        public KeyCode Key;
        public EventModifiers Mods;

        /// <summary>Only these bits are kept when masking <see cref="Event.modifiers"/>.</summary>
        public const EventModifiers ModMask =
            EventModifiers.Control | EventModifiers.Shift | EventModifiers.Alt | EventModifiers.Command;

        public static readonly KeyCombo None = new KeyCombo { Key = KeyCode.None, Mods = 0 };

        public bool IsNone => Key == KeyCode.None;

        public static KeyCombo FromEvent(Event e)
        {
            return new KeyCombo { Key = e.keyCode, Mods = e.modifiers & ModMask };
        }

        public static KeyCombo Of(KeyCode key, EventModifiers mods = 0)
        {
            return new KeyCombo { Key = key, Mods = mods & ModMask };
        }

        public bool Equals(KeyCombo other) => Key == other.Key && Mods == other.Mods;
        public override bool Equals(object obj) => obj is KeyCombo kc && Equals(kc);
        public override int GetHashCode() => ((int)Key * 397) ^ (int)Mods;
        public override string ToString() => ToDisplay();
        public static bool operator ==(KeyCombo a, KeyCombo b) => a.Equals(b);
        public static bool operator !=(KeyCombo a, KeyCombo b) => !a.Equals(b);

        /// <summary>Human-readable "Ctrl+Shift+X" style label.</summary>
        public string ToDisplay()
        {
            if (IsNone) return "\u2014"; // em dash for "unbound"
            var sb = new System.Text.StringBuilder(16);
            if ((Mods & EventModifiers.Control) != 0) sb.Append("Ctrl+");
            if ((Mods & EventModifiers.Command) != 0) sb.Append("Cmd+");
            if ((Mods & EventModifiers.Alt) != 0) sb.Append("Alt+");
            if ((Mods & EventModifiers.Shift) != 0) sb.Append("Shift+");
            sb.Append(KeyToDisplay(Key));
            return sb.ToString();
        }

        /// <summary>Serialize to a canonical string for JSON persistence.</summary>
        public string ToPersistString()
        {
            if (IsNone) return "";
            var sb = new System.Text.StringBuilder(16);
            if ((Mods & EventModifiers.Control) != 0) sb.Append("Ctrl+");
            if ((Mods & EventModifiers.Command) != 0) sb.Append("Cmd+");
            if ((Mods & EventModifiers.Alt) != 0) sb.Append("Alt+");
            if ((Mods & EventModifiers.Shift) != 0) sb.Append("Shift+");
            sb.Append(Key.ToString());
            return sb.ToString();
        }

        /// <summary>Parse a persisted string. Returns <see cref="None"/> on failure.</summary>
        public static KeyCombo FromPersistString(string s)
        {
            if (string.IsNullOrEmpty(s)) return None;
            EventModifiers mods = 0;
            int idx = 0;
            while (true)
            {
                int plus = s.IndexOf('+', idx);
                if (plus < 0) break;
                string tok = s.Substring(idx, plus - idx);
                switch (tok)
                {
                    case "Ctrl":  mods |= EventModifiers.Control; break;
                    case "Cmd":   mods |= EventModifiers.Command; break;
                    case "Alt":   mods |= EventModifiers.Alt; break;
                    case "Shift": mods |= EventModifiers.Shift; break;
                    default: return None; // unknown prefix
                }
                idx = plus + 1;
            }
            string keyTok = s.Substring(idx);
            if (!System.Enum.TryParse(keyTok, out KeyCode k)) return None;
            return new KeyCombo { Key = k, Mods = mods };
        }

        static string KeyToDisplay(KeyCode k)
        {
            switch (k)
            {
                case KeyCode.None: return "\u2014";
                case KeyCode.Alpha0: return "0";
                case KeyCode.Alpha1: return "1";
                case KeyCode.Alpha2: return "2";
                case KeyCode.Alpha3: return "3";
                case KeyCode.Alpha4: return "4";
                case KeyCode.Alpha5: return "5";
                case KeyCode.Alpha6: return "6";
                case KeyCode.Alpha7: return "7";
                case KeyCode.Alpha8: return "8";
                case KeyCode.Alpha9: return "9";
                case KeyCode.KeypadPlus: return "Num+";
                case KeyCode.KeypadMinus: return "Num-";
                case KeyCode.BackQuote: return "`";
                case KeyCode.LeftBracket: return "[";
                case KeyCode.RightBracket: return "]";
                case KeyCode.Return: return "Enter";
                case KeyCode.Escape: return "Esc";
                default: return k.ToString();
            }
        }
    }
}
