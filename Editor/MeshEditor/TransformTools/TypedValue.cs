using System.Globalization;

namespace BaviGeometry.MeshEditor.TransformTools
{
    /// <summary>
    /// A typed value for a transform (Docs/31, T2): a number, or in advanced mode units and
    /// arithmetic, the owner's choice (2026-10-14) of Blender's expressions: "2cm", "1/3",
    /// "90+45", "(1+2)*0.5m". No functions or constants.
    ///
    /// | Unit | Means |
    /// |---|---|
    /// | m, cm, mm | A distance; plain numbers are metres |
    /// | deg, rad | An angle; plain numbers are degrees |
    ///
    /// Operators: + − * / and brackets, with the usual precedence; a leading minus negates.
    /// </summary>
    internal static class TypedValue
    {
        internal enum Kind { Distance, Angle, Factor }

        /// <summary>The value of <paramref name="text"/>, or false when it is not a whole expression (empty, a dangling operator, an unknown unit).</summary>
        internal static bool TryEvaluate(string text, Kind kind, out double value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            var parser = new Parser(text, kind);
            if (!parser.Expression(out value)) return false;
            parser.SkipSpaces();
            return parser.AtEnd && !double.IsNaN(value) && !double.IsInfinity(value);
        }

        struct Parser
        {
            readonly string _text;
            readonly Kind _kind;
            int _at;

            public Parser(string text, Kind kind) { _text = text; _kind = kind; _at = 0; }

            public bool AtEnd => _at >= _text.Length;

            public void SkipSpaces() { while (_at < _text.Length && char.IsWhiteSpace(_text[_at])) _at++; }

            char Peek() { SkipSpaces(); return _at < _text.Length ? _text[_at] : '\0'; }

            public bool Expression(out double value)
            {
                if (!Term(out value)) return false;
                while (true)
                {
                    char c = Peek();
                    if (c != '+' && c != '-') return true;
                    _at++;
                    if (!Term(out double right)) return false;
                    value = c == '+' ? value + right : value - right;
                }
            }

            bool Term(out double value)
            {
                if (!Factor(out value)) return false;
                while (true)
                {
                    char c = Peek();
                    if (c != '*' && c != '/') return true;
                    _at++;
                    if (!Factor(out double right)) return false;
                    if (c == '/' && right == 0) return false;
                    value = c == '*' ? value * right : value / right;
                }
            }

            bool Factor(out double value)
            {
                value = 0;
                char c = Peek();
                if (c == '-' || c == '+')
                {
                    _at++;
                    if (!Factor(out double inner)) return false;
                    value = c == '-' ? -inner : inner;
                    return true;
                }
                if (c == '(')
                {
                    _at++;
                    if (!Expression(out value)) return false;
                    if (Peek() != ')') return false;
                    _at++;
                    return Unit(ref value);
                }
                int start = _at;
                while (_at < _text.Length && (char.IsDigit(_text[_at]) || _text[_at] == '.')) _at++;
                if (_at == start) return false;
                if (!double.TryParse(_text.Substring(start, _at - start), NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return false;
                return Unit(ref value);
            }

            /// <summary>An optional unit after a number or a bracket, as a scale to metres or degrees.</summary>
            bool Unit(ref double value)
            {
                SkipSpaces();
                int start = _at;
                while (_at < _text.Length && char.IsLetter(_text[_at])) _at++;
                if (_at == start) return true;
                string unit = _text.Substring(start, _at - start).ToLowerInvariant();
                if (_kind == Kind.Distance)
                {
                    if (unit == "m") return true;
                    if (unit == "cm") { value *= 0.01; return true; }
                    if (unit == "mm") { value *= 0.001; return true; }
                    return false;
                }
                if (_kind == Kind.Angle)
                {
                    if (unit == "deg" || unit == "d") return true;
                    if (unit == "rad" || unit == "r") { value *= 180.0 / System.Math.PI; return true; }
                    return false;
                }
                return false;   // a factor has no unit
            }
        }
    }
}
