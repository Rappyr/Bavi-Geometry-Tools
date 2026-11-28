using System;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// Pairs left and right bones of one armature from plain data (names, parents, places), so it can be tested without
    /// a scene. Measured on 24 bases and 14 outfits (tools/bone-side-probe, pairs-report.md).
    ///
    /// | Step | Rule |
    /// |---|---|
    /// | Side | From the place, never the name: within <see cref="CenterShare"/> of the height of x = 0 is the center |
    /// | Given pairs | The user's own pairs and, on an outfit, pairs through the avatar, first |
    /// | 1 Humanoid | LeftX ↔ RightX, Unity's map |
    /// | 2+3 One matching | Depth by depth from the root, one to one: name pairs first (<see cref="BoneSideNames"/>, confirmed by their places: <see cref="NameFits"/>), nearest first; then pairs with no name match that are exact mirrors and fit the skeleton (<see cref="Exact"/>, <see cref="FitsSkeleton"/>), nearest first |
    /// | Chains | A place-only pair stands only when everything below it pairs too |
    /// | Never | The first bone of the other side; a bone's own ancestor; anything in <see cref="BonePairMode.Names"/> mode beyond the names |
    ///
    /// A bone's children never decide whether it is an exact mirror: Airi's <c>Twist wrist_R</c> holds an accessory bone
    /// (<c>Bracelet.000</c>) its twin does not, Lime's <c>Sleeve_R_end</c> sits 9.6 mm off its mirror, and both pairs
    /// start at 0.00 mm. A bone's length (for <see cref="NameFits"/>) runs to its one child that carries weights.
    /// </summary>
    internal sealed class BonePairRule
    {
        /// <summary>Within this share of the height of x = 0, a bone is on the center line.</summary>
        public const float CenterShare = 0.004f;
        /// <summary>An exact mirror: its start and the bone from its parent each within this share of the height (0.3 mm on a 1.4 m avatar).</summary>
        public const float ExactShare = 0.0002f;
        /// <summary>A name pair that is not an exact mirror: starts within this share of the height…</summary>
        public const float NameNearShare = 0.005f;
        /// <summary>…and the two bones the same length within this share.</summary>
        public const float NameLengthShare = 0.03f;

        public int Count;
        public string[] Names;
        public int[] Parent;
        public int[] Depth;
        public Vector3[] Place;
        public string[] Human;
        public bool[] Weighted;
        public float Height;

        public int[] Partner;
        public BonePairStep[] Step;
        public int[] Side;          // 1 left, -1 right, 0 center

        List<int>[] _kids;
        HashSet<int>[] _named;
        float _h;

        public BonePairRule(int count)
        {
            Count = count;
            Names = new string[count];
            Parent = new int[count];
            Depth = new int[count];
            Place = new Vector3[count];
            Human = new string[count];
            Weighted = new bool[count];
            Partner = new int[count];
            Step = new BonePairStep[count];
            Side = new int[count];
        }

        /// <summary>
        /// Pair the bones. <paramref name="given"/>: pairs known before (the user's own, an outfit's through the avatar).
        /// <paramref name="extraNames"/>: more partner names for a bone (the user's L/R rules); may be null.
        /// </summary>
        public void Solve(BonePairMode mode, IList<(int a, int b, BonePairStep step)> given, Func<string, string> extraNames)
        {
            for (int i = 0; i < Count; i++) { Partner[i] = -1; Step[i] = BonePairStep.None; }
            _h = Height;
            if (_h <= 0f)
            {
                float lo = float.MaxValue, hi = float.MinValue;
                for (int i = 0; i < Count; i++) { lo = Mathf.Min(lo, Place[i].y); hi = Mathf.Max(hi, Place[i].y); }
                _h = hi > lo ? hi - lo : 1f;
            }

            int leftSign = -1;
            for (int i = 0; i < Count; i++)
                if (Human[i] == "LeftUpperArm" || Human[i] == "LeftUpperLeg") { leftSign = Place[i].x > 0f ? 1 : -1; break; }
            for (int i = 0; i < Count; i++)
                Side[i] = Mathf.Abs(Place[i].x) <= CenterShare * _h ? 0 : (Place[i].x * leftSign > 0f ? 1 : -1);

            _kids = new List<int>[Count];
            for (int i = 0; i < Count; i++) _kids[i] = new List<int>();
            for (int i = 0; i < Count; i++) if (Parent[i] >= 0) _kids[Parent[i]].Add(i);

            var byName = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            for (int i = 0; i < Count; i++)
            {
                if (Names[i] == null) continue;
                if (!byName.TryGetValue(Names[i], out var list)) byName[Names[i]] = list = new List<int>();
                list.Add(i);
            }
            var stems = BoneSideNames.SeriesStems(Names);
            _named = new HashSet<int>[Count];
            for (int i = 0; i < Count; i++)
            {
                _named[i] = new HashSet<int>();
                var names = BoneSideNames.Candidates(Names[i], stems);
                string extra = extraNames?.Invoke(Names[i]);
                if (!string.IsNullOrEmpty(extra) && extra != Names[i] && !names.Contains(extra)) names.Add(extra);
                foreach (string n in names)
                    if (byName.TryGetValue(n, out var hits)) foreach (int j in hits) if (j != i) _named[i].Add(j);
            }

            // A named twin at the exactly mirrored place has a side even inside the center band (Lazuli's Ribbon_L.003 sits
            // 5.2 mm from the center): otherwise its mirrored stroke would paint it onto its twin's side.
            for (int i = 0; i < Count; i++)
            {
                if (Side[i] != 0 || Mathf.Abs(Place[i].x) <= ExactShare * _h) continue;
                foreach (int j in _named[i])
                {
                    if (Place[i].x * Place[j].x >= 0f || Dist(i, j) * _h > ExactShare * _h) continue;
                    Side[i] = Place[i].x * leftSign > 0f ? 1 : -1;
                    break;
                }
            }

            if (given != null)
                foreach (var (a, b, step) in given)
                    if (a >= 0 && b >= 0 && a != b && Partner[a] < 0 && Partner[b] < 0) Link(a, b, step);

            if (mode == BonePairMode.Off) return;

            // 1 Humanoid
            var human = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < Count; i++) if (!string.IsNullOrEmpty(Human[i]) && !human.ContainsKey(Human[i])) human[Human[i]] = i;
            foreach (var kv in human)
            {
                if (!kv.Key.StartsWith("Left", StringComparison.Ordinal)) continue;
                if (!human.TryGetValue("Right" + kv.Key.Substring(4), out int b)) continue;
                if (Partner[kv.Value] < 0 && Partner[b] < 0 && kv.Value != b) Link(kv.Value, b, BonePairStep.Humanoid);
            }

            if (mode == BonePairMode.Names) { PairByNamesOnly(); return; }

            // 2+3 One matching, depth by depth
            var depths = new SortedDictionary<int, List<int>>();
            for (int i = 0; i < Count; i++)
            {
                if (Side[i] == 0) continue;
                if (!depths.TryGetValue(Depth[i], out var list)) depths[Depth[i]] = list = new List<int>();
                list.Add(i);
            }
            var candidates = new List<(int order, float dist, int a, int c, bool named)>();
            foreach (var level in depths.Values)
            {
                candidates.Clear();
                foreach (int a in level)
                {
                    if (Side[a] != 1 || Partner[a] >= 0) continue;
                    foreach (int c in level)
                    {
                        if (Side[c] != -1 || Partner[c] >= 0) continue;
                        if (Ancestor(a, c)) continue;
                        bool named = (_named[a].Contains(c) || _named[c].Contains(a)) && NameFits(a, c);
                        if (!named && !(FitsSkeleton(a, c) && Exact(a, c))) continue;
                        candidates.Add((named ? 0 : 1, Dist(a, c), a, c, named));
                    }
                }
                candidates.Sort((x, y) => x.order != y.order ? x.order.CompareTo(y.order) : x.dist.CompareTo(y.dist));
                foreach (var (_, _, a, c, named) in candidates)
                    if (Partner[a] < 0 && Partner[c] < 0) Link(a, c, named ? BonePairStep.NameAndPlace : BonePairStep.Place);
            }

            // A place-only pair stands only when the whole chain below it pairs too; undone from the tips up.
            bool changed = true;
            while (changed)
            {
                changed = false;
                for (int a = 0; a < Count; a++)
                {
                    if (Step[a] != BonePairStep.Place || Partner[a] < 0) continue;
                    int c = Partner[a];
                    if (ChildrenPair(a, c) && ChildrenPair(c, a)) continue;
                    Partner[a] = Partner[c] = -1;
                    Step[a] = Step[c] = BonePairStep.None;
                    changed = true;
                }
            }
        }

        /// <summary>Names mode: a name pair on opposite sides of the center line, whatever its places.</summary>
        void PairByNamesOnly()
        {
            for (int a = 0; a < Count; a++)
            {
                if (Partner[a] >= 0 || Side[a] == 0) continue;
                int best = -1;
                float bestDist = float.MaxValue;
                foreach (int c in _named[a])
                {
                    if (Partner[c] >= 0 || Side[c] != -Side[a] || Ancestor(a, c)) continue;
                    float d = Dist(a, c);
                    if (d < bestDist) { best = c; bestDist = d; }
                }
                if (best >= 0) Link(a, best, BonePairStep.Name);
            }
        }

        bool ChildrenPair(int a, int c)
        {
            foreach (int k in _kids[a]) if (Partner[k] < 0 || Parent[Partner[k]] != c) return false;
            return true;
        }

        void Link(int a, int b, BonePairStep step)
        {
            Partner[a] = b; Partner[b] = a;
            Step[a] = Step[b] = step;
        }

        /// <summary>The distance between a's mirrored start and c's start, as a share of the height.</summary>
        public float Dist(int a, int c)
        {
            Vector3 p = Place[a];
            return Vector3.Distance(new Vector3(-p.x, p.y, p.z), Place[c]) / _h;
        }

        bool Ancestor(int a, int c)
        {
            for (int p = Parent[a]; p >= 0; p = Parent[p]) if (p == c) return true;
            for (int p = Parent[c]; p >= 0; p = Parent[p]) if (p == a) return true;
            return false;
        }

        bool FitsSkeleton(int a, int c)
        {
            if (Depth[a] != Depth[c]) return false;
            int pa = Parent[a], pc = Parent[c];
            if (pa == pc) return true;
            if (pa < 0 || pc < 0) return false;
            if (Partner[pa] == pc) return true;
            return Side[pa] == 0 && Side[pc] == 0;
        }

        int WeightedChild(int b)
        {
            int found = -1;
            foreach (int k in _kids[b])
            {
                if (!Weighted[k]) continue;
                if (found >= 0) return -1;
                found = k;
            }
            return found;
        }

        float FromParent(int b) => Parent[b] >= 0 ? Vector3.Distance(Place[b], Place[Parent[b]]) : 0f;

        /// <summary>The bone's own length, start to end (its one weighted child); else from its parent.</summary>
        float OwnLength(int b)
        {
            int k = WeightedChild(b);
            return k >= 0 ? Vector3.Distance(Place[b], Place[k]) : FromParent(b);
        }

        /// <summary>An exact mirror: the start and the bone from its parent each within <see cref="ExactShare"/> of the height.</summary>
        public bool Exact(int a, int c)
        {
            if (Parent[a] < 0 || Parent[c] < 0) return false;
            Vector3 sa = Place[a] - Place[Parent[a]], sc = Place[c] - Place[Parent[c]];
            float tol = ExactShare * _h;
            return Dist(a, c) * _h <= tol && Vector3.Distance(new Vector3(-sa.x, sa.y, sa.z), sc) <= tol;
        }

        /// <summary>
        /// A name pair stands when it mirrors exactly, or when the two bones are the same length and their starts are
        /// close: Urara's Hair_Twin and MAYO's L_Side_8 (5 mm) pair; Midaris' jacket (12.6 mm) does not.
        /// </summary>
        public bool NameFits(int a, int c)
        {
            if (Exact(a, c)) return true;
            float la = OwnLength(a), lc = OwnLength(c);
            return Dist(a, c) <= NameNearShare && Mathf.Abs(la - lc) <= NameLengthShare * Mathf.Max(la, lc, 1e-9f);
        }
    }
}
