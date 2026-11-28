using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace BaviGeometry.Common
{
    /// <summary>
    /// The names a bone's partner on the other side may have, most likely first (tools/bone-side-probe, round 3).
    ///
    /// | Order | Rule | Example |
    /// |---|---|---|
    /// | 1 | Blender 4.3's own rule (described below) | <c>Hand.L</c> → <c>Hand.R</c>, <c>Shoes ribbon_L.001.L</c> → <c>…L.001.R</c> |
    /// | 2 | The same, without an <c>_end</c> at the end | <c>Thumb_L_end</c> → <c>Thumb_R_end</c> |
    /// | 3 | One side word at a time, the last first: L, R, Left, Right as a word (split at <c>. _ - space</c>, at lower→upper case, at digits) | <c>Left arm</c> → <c>Right arm</c>, <c>Breast_L_Root</c>, <c>LeftEye</c> |
    /// | 4 | L or R joined to digits | <c>Ribbon_L1</c> → <c>Ribbon_R1</c> |
    /// | 5 | L or R joined to capitals after a separator | <c>Dress_LA_01</c> → <c>Dress_RA_01</c> |
    ///
    /// A last capital that is one letter of a series in the same armature is not a side: <c>Hair_LongL</c> next to
    /// <c>Hair_LongA</c> … <c>Hair_LongY</c> (Lasyusha).
    ///
    /// Blender's rule, in our words: names under 3 bytes never flip. A trailing ".digits" number is set aside and put
    /// back. Then the first of these that applies: a separator and L/R at the very end; L/R and a separator at the very
    /// start; "left" or "right" (any case, the first one found) at the very start or the very end, written back in the
    /// case it had (left, Left, LEFT).
    /// </summary>
    internal static class BoneSideNames
    {
        static readonly Regex Word = new Regex(@"[A-Z]+(?=[A-Z][a-z])|[A-Z]?[a-z]+|[A-Z]+|\d+|[^\W\d_]+", RegexOptions.CultureInvariant);
        static readonly Regex SeriesName = new Regex(@"^(.*[a-z])([A-Z])((?:[._]\d+)?(?:_end)?)$", RegexOptions.CultureInvariant);
        static readonly Regex SeriesSide = new Regex(@"^(.*[a-z])([LR])((?:[._]\d+)?)$", RegexOptions.CultureInvariant);
        static readonly Regex SideDigits = new Regex(@"(?<![A-Za-z])([LR])(?=\d)", RegexOptions.CultureInvariant);
        static readonly Regex SideCapitals = new Regex(@"(?<=[_.\- ])([LR])(?=[A-Z]+(?:[_.\- ]|$))", RegexOptions.CultureInvariant);

        /// <summary>Name stems that end in one capital letter, and the letters each has (Hair_Long → A … Y).</summary>
        public static Dictionary<string, HashSet<char>> SeriesStems(IEnumerable<string> names)
        {
            var stems = new Dictionary<string, HashSet<char>>();
            foreach (string n in names)
            {
                if (string.IsNullOrEmpty(n)) continue;
                Match m = SeriesName.Match(n);
                if (!m.Success) continue;
                if (!stems.TryGetValue(m.Groups[1].Value, out var set)) stems[m.Groups[1].Value] = set = new HashSet<char>();
                set.Add(m.Groups[2].Value[0]);
            }
            return stems;
        }

        /// <summary>The partner names to look up, most likely first. Never the name itself.</summary>
        public static List<string> Candidates(string name, Dictionary<string, HashSet<char>> stems)
        {
            var output = new List<string>();
            if (string.IsNullOrEmpty(name)) return output;
            void Add(string n) { if (!string.IsNullOrEmpty(n) && n != name && !output.Contains(n)) output.Add(n); }

            Add(FlipBlender(name));
            bool hasEnd = name.EndsWith("_end", System.StringComparison.Ordinal);
            string core = hasEnd ? name.Substring(0, name.Length - 4) : name;
            string end = hasEnd ? "_end" : "";
            if (hasEnd) Add(FlipBlender(core) + end);

            var spans = new List<(int start, int length)>();
            foreach (Match m in Word.Matches(core))
                if (FlipWord(m.Value) != null) spans.Add((m.Index, m.Length));
            Match series = SeriesSide.Match(core);
            if (series.Success && spans.Count > 0 && stems != null
                && stems.TryGetValue(series.Groups[1].Value, out var letters) && HasOtherThanSides(letters))
                spans.RemoveAt(spans.Count - 1);
            for (int i = spans.Count - 1; i >= 0; i--)
            {
                var (s, l) = spans[i];
                Add(core.Substring(0, s) + FlipWord(core.Substring(s, l)) + core.Substring(s + l) + end);
            }
            foreach (Match m in SideDigits.Matches(core)) Add(SwapLetter(core, m.Index) + end);
            foreach (Match m in SideCapitals.Matches(core)) Add(SwapLetter(core, m.Index) + end);
            return output;
        }

        static bool HasOtherThanSides(HashSet<char> letters)
        {
            foreach (char c in letters) if (c != 'L' && c != 'R') return true;
            return false;
        }

        static string SwapLetter(string s, int i) => s.Substring(0, i) + (s[i] == 'L' ? 'R' : 'L') + s.Substring(i + 1);

        /// <summary>L, R, Left, Right as a whole word, flipped in the same case; null for any other word.</summary>
        static string FlipWord(string w)
        {
            string low = w.ToLowerInvariant();
            string to = low == "l" ? "r" : low == "r" ? "l" : low == "left" ? "right" : low == "right" ? "left" : null;
            if (to == null) return null;
            if (w.Length == 1) return char.IsUpper(w[0]) ? to.ToUpperInvariant() : to;
            if (w == w.ToUpperInvariant()) return to.ToUpperInvariant();
            return char.IsUpper(w[0]) ? char.ToUpperInvariant(to[0]) + to.Substring(1) : to;
        }

        static bool IsSeparator(char c) => c == '.' || c == ' ' || c == '-' || c == '_';
        static bool IsSideLetter(char c) => c == 'l' || c == 'r' || c == 'L' || c == 'R';
        static char Opposite(char c) => c == 'l' ? 'r' : c == 'r' ? 'l' : c == 'L' ? 'R' : 'L';

        /// <summary>Blender 4.3's side flip (see the class comment). Returns the name unchanged when nothing flips.</summary>
        public static string FlipBlender(string name)
        {
            if (string.IsNullOrEmpty(name) || Encoding.UTF8.GetByteCount(name) < 3) return name;
            string core = name, number = "";
            if (char.IsDigit(name[name.Length - 1]) && name[name.Length - 1] < 128)
            {
                int dot = name.LastIndexOf('.');
                if (dot >= 0 && dot + 1 < name.Length && name[dot + 1] >= '0' && name[dot + 1] <= '9')
                {
                    number = name.Substring(dot);
                    core = name.Substring(0, dot);
                }
            }
            int n = core.Length;
            if (n > 1 && IsSeparator(core[n - 2]) && IsSideLetter(core[n - 1]))
                return core.Substring(0, n - 1) + Opposite(core[n - 1]) + number;
            if (n > 1 && IsSeparator(core[1]) && IsSideLetter(core[0]))
                return Opposite(core[0]) + core.Substring(1) + number;
            if (Encoding.UTF8.GetByteCount(core) > 5)
            {
                string low = LowerAscii(core);
                int i = low.IndexOf("right", System.StringComparison.Ordinal);
                if (i == 0 || (i >= 0 && i == n - 5))
                {
                    string to = core[i] == 'r' ? "left" : core[i + 1] == 'I' ? "LEFT" : "Left";
                    return core.Substring(0, i) + to + core.Substring(i + 5) + number;
                }
                i = low.IndexOf("left", System.StringComparison.Ordinal);
                if (i == 0 || (i >= 0 && i == n - 4))
                {
                    string to = core[i] == 'l' ? "right" : core[i + 1] == 'E' ? "RIGHT" : "Right";
                    return core.Substring(0, i) + to + core.Substring(i + 4) + number;
                }
            }
            return name;
        }

        static string LowerAscii(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char c in s) sb.Append(c >= 'A' && c <= 'Z' ? (char)(c + 32) : c);
            return sb.ToString();
        }
    }
}
