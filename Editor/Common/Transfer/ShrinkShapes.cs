using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// SHRINK KEYS (2.1.0, the owner: "we should always ignore 'Shrink' shapes or whatever they are named depending on the
    /// base"). A shrink key pulls the body in under clothing; on while measuring, it moves the clothing onto a body that is
    /// not there, so a shrink key is never on while measuring. Ticked, it is transferred (2026-11-24, the owner: "a valid use
    /// case for stockings"). Two ways to find them, each a switch in Active Shapes ▸ Auto (2026-11-24, the owner: "a toggle
    /// … at least for debugging"): by name and by shape.
    ///
    /// BY NAME (<see cref="Find"/>). Checked on the owner's 25 reference bases (<c>tools/shrink-probe/README.md</c>):
    ///
    /// | # | Rule | Real names it catches |
    /// |---|---|---|
    /// | 1 | A divider: a word between two or more of <c>- _ = ~ * # :</c>, <c>─ ━ ― —</c>, <c>● ■ ◆ ★</c> or spaces on each side; one is enough when the word says "shrink" or 縮, or when both ends are the same mark other than <c>_</c>. Never listed | <c>--------Shrink--------</c>, <c>==Shrink_____縮ませる=====</c>, <c>=Shrink=</c>, <c>=Extra=</c>, <c>────Shrink division_縮ませ分割────</c>, <c>:::Shrink:::</c>, <c>●以下MAや貫通防止用●</c> |
    /// | 2 | Every shape after a divider whose word says "shrink", 縮, "delete" or 貫通 (penetration), up to the next divider or empty shape. Not one that moves along rather than in (under 60% inward, its edges kept) unless its first word is a section key's (Uruki's HighHeels is not one; Liloumois' S_Knees_L is). In the list's last section, such a shape ends it (a shape a transfer added later) | Lime's 21 (<c>Shoulder_OFF</c> …), Rurune's sections (<c>Neck_____首</c> …), Liloumois' 34 (<c>S_Neck_1</c> …), Moe's <c>===Body delete===</c> |
    /// | 3 | A name containing "shrink" | <c>Shrink_Clothes_on</c>, <c>Ribbon_shrink</c> |
    /// | 4 | A rule 2 or 3 name with <c>_L</c>, <c>_R</c>, <c>.L</c> or <c>.R</c> added | Lime's <c>Shoulder_OFF_L</c> … |
    ///
    /// BY SHAPE (<see cref="ByShape"/>, the owner: "identify when vertices collapse to a small point"). Chosen on Unity's own
    /// triangles of 23 bases, and no face, hair or clothing shape. A shape COLLAPSES when 10 or more vertices move, 90% of them
    /// inward (against the normal), and a quarter of its edges shrink to 35% of their length or less; it collapses LOOSELY at
    /// 65% inward (a foot or toes pulled to the ankle: part of them moves along the normal); it is MILDER at 90% inward and 80%
    /// of the edges. A BLOCK is a run of collapsing, loose or milder shapes in the list's order, at most 2 other shapes between
    /// two of them and no divider inside (rule 1, or an empty shape). A block of 10 or more collapsing shapes whose moved
    /// vertices span at least half the mesh gives its shapes from its first collapsing or loose one to its last. On a mesh
    /// with a block, any other shape that collapses and moves 1% of the mesh's size or more is one too (LONE).
    ///
    /// | Part | Keeps out |
    /// |---|---|
    /// | 90% inward | Heels, Breasts_big: they move out or along |
    /// | A quarter of the edges to 35% | Sliders that make a part smaller: Breast_small, Nipple_small (their edges shrink evenly). The quarter, not the median: when a ring of a triangle mesh collapses, its diagonals do not (Rurune's UpperArm: median 0.86, quarter 0.00) |
    /// | 10 in a block, half the mesh | The face's hide shapes (eyelash_x: blocks of 13 to 24 spanning 35 to 47% of the face), Stocking_option_1 to 7 |
    /// | Loose ones do not count toward the 10 | Rindo's underwear hide shapes (8 collapse, 3 loosely), SiuSiu's eye expressions |
    /// | First to last collapsing or loose | Midaris' BreastSarashi (a chest wrap slider) at its block's edge |
    /// | Lone: only with a block, 1% of the mesh | Nail_Hide (0.5%); every mesh but the bodies |
    ///
    /// | Missed before the owner's check of 2026-11-24 | Found by |
    /// |---|---|
    /// | Toes, feet: Milfy's Toe (69% inward), Velle's Toes, Lasyusha's Foot2, Lumina's Foot, Sio's OFF_Foot | Loose |
    /// | Velle's Glove and Breast after the toes | Loose (the toes no longer end the block) |
    /// | Sio's OFF_Chest_1 and 2 under "UPDATE"; Rurune's, Kaguya's and Chiyu's hiza, hizaura, waki | Lone |
    /// | Rurune's lowerleg1-1 (71% inward, edges kept), Lasyusha's Shoulder2, Lumina's Waki: they do not collapse | Rule 2: the last section runs to the end |
    ///
    /// EMPTY SHAPES (2026-11-24, the owner: "skip Empty shape keys since they do nothing"): a shape that moves nothing (its
    /// largest move under 0.01% of the mesh's size) is a divider whatever its name (<see cref="IsEmpty"/>): never listed,
    /// ticked, on or written.
    /// </summary>
    public static class ShrinkShapes
    {
        // ── By shape: the thresholds of tools/shrink-probe (Unity's triangles) ──
        const int MinMoved = 10;
        const float InwardShare = 0.9f;
        const float LooseInwardShare = 0.65f; // a foot or toes pulled to the ankle
        const float LoneMove = 0.01f;         // of the mesh's size: a lone collapsing shape moves at least this
        const float CollapseEdges = 0.35f;
        const float MilderEdges = 0.8f;
        const int MaxOthersBetween = 2;
        const int MinCollapsing = 10;
        const float MinSpan = 0.5f;           // of the mesh's size: a block's moved vertices span at least this
        const float MovedRelative = 1e-6f;    // of the mesh's size: a vertex below this does not move
        const float EmptyRelative = 1e-4f;    // of the mesh's size: a shape whose largest move is below this is empty

        sealed class Analysis
        {
            public int Count, Vertices;
            public string First, Last;
            public HashSet<string> Empty, Shape;
            public ShapeMeasure[] Measures;
            public Dictionary<string, int> Index;
        }

        static readonly Dictionary<int, Analysis> ShapeCache = new Dictionary<int, Analysis>();
        const string Seps = @"[\s\-_=~*#:─━―—●■◆★]";
        static readonly char[] SepChars = { ' ', '_', '-', '=', '~', '*', '#', ':', '─', '━', '―', '—', '●', '■', '◆', '★' };
        static readonly Regex MarkerPattern = new Regex("^" + Seps + "{2,}(?<word>.*?)" + Seps + "{2,}$", RegexOptions.CultureInvariant);
        static readonly Regex LooseMarkerPattern = new Regex("^" + Seps + "+(?<word>.*?)" + Seps + "+$", RegexOptions.CultureInvariant);
        static readonly Dictionary<int, (int count, string first, HashSet<string> shrink)> Cache = new Dictionary<int, (int, string, HashSet<string>)>();

        static bool SaysShrink(string word) =>
            word.IndexOf("shrink", StringComparison.OrdinalIgnoreCase) >= 0 || word.IndexOf('縮') >= 0;

        /// <summary>A divider's word that opens a section of shrink keys (rule 2): Moe's "Body delete", Sio's 貫通防止用.</summary>
        static bool OpensShrinkSection(string word) =>
            SaysShrink(word) || word.IndexOf("delete", StringComparison.OrdinalIgnoreCase) >= 0 || word.IndexOf("貫通", StringComparison.Ordinal) >= 0;

        /// <summary>The name is a divider (rule 1); <paramref name="word"/> is its word, trimmed.</summary>
        public static bool IsMarker(string name, out string word)
        {
            word = null;
            if (string.IsNullOrEmpty(name)) return false;
            Match m = MarkerPattern.Match(name);
            if (!m.Success)
            {
                m = LooseMarkerPattern.Match(name);
                // One mark a side: when the word says shrink (Velle's =Shrink=), or both ends are the same mark other than _
                // (Velle's face: =Extra=, =EYE=, which move a hair, so their emptiness does not make them dividers).
                bool sameEnds = name.Length > 2 && name[0] == name[name.Length - 1] && name[0] != '_' && !char.IsWhiteSpace(name[0]);
                if (!m.Success || !(SaysShrink(m.Groups["word"].Value) || sameEnds)) return false;
            }
            word = m.Groups["word"].Value.Trim(SepChars);
            return true;
        }

        public static bool IsMarker(string name) => IsMarker(name, out _);

        /// <summary>The shrink keys of <paramref name="mesh"/> by name (rules 2 to 4; dividers are not in it). Never null.</summary>
        public static HashSet<string> Of(Mesh mesh)
        {
            if (mesh == null || mesh.blendShapeCount == 0) return new HashSet<string>();
            int id = mesh.GetInstanceID();
            int count = mesh.blendShapeCount;
            string first = mesh.GetBlendShapeName(0);
            if (Cache.TryGetValue(id, out var hit) && hit.count == count && hit.first == first) return hit.shrink;

            var names = new string[count];
            for (int i = 0; i < count; i++) names[i] = mesh.GetBlendShapeName(i);
            // An empty shape ends a section; a shape that moves along, not in (Uruki's HighHeels: 54% inward, its edges kept), is
            // a slider unless its first word is the section's (rule 2).
            Analysis measured = Analyze(mesh);
            HashSet<string> shrink = Find(names, i => Empty(measured.Measures[i]), i => MovesAlong(mesh, i, measured.Measures[i]));
            if (Cache.Count > 256) Cache.Clear();
            Cache[id] = (count, first, shrink);
            return shrink;
        }

        /// <summary><paramref name="name"/> is a shrink key of <paramref name="mesh"/> by name.</summary>
        public static bool Is(Mesh mesh, string name) => !string.IsNullOrEmpty(name) && Of(mesh).Contains(name);

        /// <summary>A shape that moves nothing (<see cref="EmptyRelative"/>): a divider whatever its name.</summary>
        public static bool IsEmpty(Mesh mesh, string name) =>
            mesh != null && !string.IsNullOrEmpty(name) && mesh.GetBlendShapeIndex(name) >= 0 && Analyze(mesh).Empty.Contains(name);

        /// <summary>A divider: by its name (rule 1) or because it moves nothing. Never listed, ticked, on or written.</summary>
        public static bool IsDivider(Mesh mesh, string name) => IsMarker(name) || IsEmpty(mesh, name);

        /// <summary>A shape that is never on while measuring: a divider, or a shrink key by name.</summary>
        public static bool Ignored(Mesh mesh, string name) => IsDivider(mesh, name) || Is(mesh, name);

        /// <summary>
        /// A shrink key of <paramref name="mesh"/>: by name with <paramref name="byName"/>, by what it does with
        /// <paramref name="byShape"/> (Active Shapes ▸ Auto ▸ Shrink keys: Name, Shape).
        /// </summary>
        public static bool Is(Mesh mesh, string name, bool byName, bool byShape) =>
            !string.IsNullOrEmpty(name) && ((byName && Is(mesh, name)) || (byShape && ByShape(mesh).Contains(name)));

        /// <summary>By name, and by shape with <paramref name="byShape"/>.</summary>
        public static bool Is(Mesh mesh, string name, bool byShape) => Is(mesh, name, true, byShape);

        /// <summary>Never on while measuring: a divider, or a shrink key found the ways asked for.</summary>
        public static bool Ignored(Mesh mesh, string name, bool byName, bool byShape) => IsDivider(mesh, name) || Is(mesh, name, byName, byShape);

        /// <summary>By name, and by shape with <paramref name="byShape"/>.</summary>
        public static bool Ignored(Mesh mesh, string name, bool byShape) => Ignored(mesh, name, true, byShape);

        // ── By shape ──

        /// <summary>What one blendshape does to its mesh, as the block rule reads it.</summary>
        internal struct ShapeMeasure
        {
            public int Moved;           // vertices it moves
            public float Inward;        // the share of them that move against their normal
            public float EdgeQuarter;   // edges with both ends moved, length after ÷ before, the quarter mark; MaxValue when not measured
            public float MaxMove;       // its largest move ÷ the mesh's size
            public Vector3 Low, High;   // the box of the vertices it moves ÷ the mesh's size (measured with the edges)

            public ShapeMeasure(int moved, float inward, float edgeQuarter, float maxMove, Vector3 low = default, Vector3 high = default)
            {
                Moved = moved;
                Inward = inward;
                EdgeQuarter = edgeQuarter;
                MaxMove = maxMove;
                Low = low;
                High = high;
            }
        }

        static bool Collapses(ShapeMeasure m) => m.Moved >= MinMoved && m.Inward >= InwardShare && m.EdgeQuarter <= CollapseEdges;
        static bool CollapsesLoosely(ShapeMeasure m) => m.Moved >= MinMoved && m.Inward >= LooseInwardShare && m.EdgeQuarter <= CollapseEdges;
        static bool Milder(ShapeMeasure m) => m.Moved >= MinMoved && m.Inward >= InwardShare && m.EdgeQuarter <= MilderEdges;
        static bool InABlock(ShapeMeasure m) => Milder(m) || CollapsesLoosely(m);
        static bool Empty(ShapeMeasure m) => m.Moved == 0 || m.MaxMove < EmptyRelative;
        /// <summary>
        /// Moves along rather than in: under 60% inward with its edges kept (a quarter of them at 90% or more). Too few vertices
        /// to tell (under <see cref="MinMoved"/>) is not judged. The edges are measured here, for the few shapes it asks about.
        /// </summary>
        static bool MovesAlong(Mesh mesh, int shape, ShapeMeasure m) =>
            !Empty(m) && m.Moved >= MinMoved && m.Inward < 0.6f && Measure(mesh, shape)[shape].EdgeQuarter >= 0.9f;

        /// <summary>
        /// The shrink keys of <paramref name="mesh"/> found by what they do (the block rule above), whatever their names. Measured
        /// once per mesh and kept (about 40 ms for a body of 20,000 vertices and 600 shapes). Never null.
        /// </summary>
        public static HashSet<string> ByShape(Mesh mesh) => Analyze(mesh).Shape;

        static Analysis Analyze(Mesh mesh)
        {
            if (mesh == null || mesh.blendShapeCount == 0)
                return new Analysis { Empty = new HashSet<string>(), Shape = new HashSet<string>(), Measures = new ShapeMeasure[0], Index = new Dictionary<string, int>() };
            int id = mesh.GetInstanceID();
            int count = mesh.blendShapeCount;
            int vertexCount = mesh.vertexCount;
            string first = mesh.GetBlendShapeName(0), last = mesh.GetBlendShapeName(count - 1);
            if (ShapeCache.TryGetValue(id, out Analysis hit) && hit.Count == count && hit.Vertices == vertexCount && hit.First == first && hit.Last == last)
                return hit;

            var names = new string[count];
            for (int i = 0; i < count; i++) names[i] = mesh.GetBlendShapeName(i);
            ShapeMeasure[] measures = Measure(mesh);
            // Loose ones (65 to 90% inward) are measured only on a mesh that has a block: a body. Speed: a face has hundreds.
            HashSet<string> shape = FindBlocks(names, measures);
            if (shape.Count > 0)
            {
                MeasureInto(mesh, measures, s => measures[s].Moved >= MinMoved && measures[s].EdgeQuarter == float.MaxValue
                                                && measures[s].Inward >= LooseInwardShare, LooseInwardShare);
                shape = FindBlocks(names, measures);
            }
            var empty = new HashSet<string>();
            for (int i = 0; i < count; i++) if (Empty(measures[i])) empty.Add(names[i]);
            var index = new Dictionary<string, int>();
            for (int i = 0; i < count; i++) index[names[i]] = i;
            var result = new Analysis { Count = count, Vertices = vertexCount, First = first, Last = last, Empty = empty,
                Shape = shape, Measures = measures, Index = index };
            if (ShapeCache.Count > 64) ShapeCache.Clear();
            ShapeCache[id] = result;
            return result;
        }

        /// <summary>The block rule over a shape list in its order and what each shape does (tests read it without a mesh).</summary>
        internal static HashSet<string> FindBlocks(IReadOnlyList<string> names, IReadOnlyList<ShapeMeasure> measures)
        {
            var found = new HashSet<string>();
            var block = new List<int>();
            int others = 0;
            void Close()
            {
                int firstCollapsing = -1, lastCollapsing = -1, collapsing = 0;
                for (int k = 0; k < block.Count; k++)
                {
                    if (!CollapsesLoosely(measures[block[k]])) continue;
                    if (firstCollapsing < 0) firstCollapsing = k;
                    lastCollapsing = k;
                    if (Collapses(measures[block[k]])) collapsing++;
                }
                if (collapsing >= MinCollapsing)
                {
                    Vector3 low = Vector3.positiveInfinity, high = Vector3.negativeInfinity;
                    for (int k = firstCollapsing; k <= lastCollapsing; k++)
                    {
                        low = Vector3.Min(low, measures[block[k]].Low);
                        high = Vector3.Max(high, measures[block[k]].High);
                    }
                    if ((high - low).magnitude >= MinSpan)
                        for (int k = firstCollapsing; k <= lastCollapsing; k++) found.Add(names[block[k]]);
                }
                block.Clear();
            }
            for (int i = 0; i < names.Count && i < measures.Count; i++)
            {
                ShapeMeasure m = measures[i];
                if (IsMarker(names[i]) || Empty(m))
                {
                    Close();
                    others = 0;
                    continue;
                }
                if (InABlock(m))
                {
                    block.Add(i);
                    others = 0;
                }
                else if (++others > MaxOthersBetween && block.Count > 0) Close();
            }
            Close();
            // Lone: a body's other collapsing shapes (Sio's OFF_Chest_1 under "UPDATE", Rurune's hiza).
            if (found.Count > 0)
                for (int i = 0; i < names.Count && i < measures.Count; i++)
                    if (Collapses(measures[i]) && measures[i].MaxMove >= LoneMove && !IsMarker(names[i])) found.Add(names[i]);
            return found;
        }

        /// <summary>
        /// What each blendshape of <paramref name="mesh"/> does, from its last frame. With <paramref name="only"/>, that shape
        /// alone, its edges measured whatever its inward share.
        /// </summary>
        internal static ShapeMeasure[] Measure(Mesh mesh, int only = -1)
        {
            var result = new ShapeMeasure[mesh.blendShapeCount];
            if (only >= 0) MeasureInto(mesh, result, s => s == only, 0f);
            else MeasureInto(mesh, result, null, InwardShare);
            return result;
        }

        /// <summary>
        /// Measures the shapes <paramref name="include"/> picks (all when null) into <paramref name="result"/>; the edges and the
        /// box only of those at least <paramref name="edgesFrom"/> inward: the rest stay at MaxValue, which no rule reads as
        /// shrinking (most of a body's shapes, the face's above all, move less inward). Speed: 737 shapes in about 100 ms.
        /// </summary>
        static void MeasureInto(Mesh mesh, ShapeMeasure[] result, Func<int, bool> include, float edgesFrom)
        {
            int count = mesh.blendShapeCount;
            Vector3[] v = mesh.vertices;
            int n = v.Length;
            int[] triangles = mesh.triangles;
            Vector3[] normals = mesh.normals;
            if (normals == null || normals.Length != n) normals = NormalsOf(v, triangles);
            Edges(triangles, n, out int[] start, out int[] other);
            float size = mesh.bounds.size.magnitude;
            if (size <= 0f) size = 1f;
            float movedSq = MovedRelative * size * (MovedRelative * size);

            var deltas = new Vector3[n];
            var stamp = new int[n];        // shape + 1 on a vertex it moves: nothing to clear between shapes
            var moved = new int[n];
            var ratios = new List<float>(1024);
            for (int s = 0; s < count; s++)
            {
                if (include != null && !include(s)) continue;
                int frames = mesh.GetBlendShapeFrameCount(s);
                if (frames == 0) continue;
                mesh.GetBlendShapeFrameVertices(s, frames - 1, deltas, null, null);
                int movedCount = 0, inward = 0;
                float maxSq = 0f;
                for (int i = 0; i < n; i++)
                {
                    Vector3 d = deltas[i];
                    float m = d.x * d.x + d.y * d.y + d.z * d.z;
                    if (m > maxSq) maxSq = m;
                    if (m <= movedSq) continue;
                    stamp[i] = s + 1;
                    moved[movedCount++] = i;
                    if (d.x * normals[i].x + d.y * normals[i].y + d.z * normals[i].z < 0f) inward++;
                }
                float edgeQuarter = float.MaxValue;
                Vector3 low = default, high = default;
                if (movedCount >= MinMoved && inward >= edgesFrom * movedCount)
                {
                    ratios.Clear();
                    low = Vector3.positiveInfinity;
                    high = Vector3.negativeInfinity;
                    for (int k = 0; k < movedCount; k++)
                    {
                        int a = moved[k];
                        low = Vector3.Min(low, v[a]);
                        high = Vector3.Max(high, v[a]);
                        for (int e = start[a]; e < start[a + 1]; e++)
                        {
                            int b = other[e];
                            if (stamp[b] != s + 1) continue;
                            float before = (v[a] - v[b]).magnitude;
                            if (before <= 0f) continue;
                            ratios.Add((v[a] + deltas[a] - (v[b] + deltas[b])).magnitude / before);
                        }
                    }
                    low /= size;
                    high /= size;
                    if (ratios.Count > 0)
                    {
                        ratios.Sort();
                        edgeQuarter = ratios[Mathf.Min(ratios.Count - 1, ratios.Count / 4)];
                    }
                }
                result[s] = new ShapeMeasure(movedCount, movedCount > 0 ? inward / (float)movedCount : 0f, edgeQuarter,
                    Mathf.Sqrt(maxSq) / size, low, high);
            }
        }

        /// <summary>The mesh's edges, each once, from its lower vertex: vertex a's are <c>other[start[a]..start[a+1]]</c>.</summary>
        static void Edges(int[] triangles, int vertexCount, out int[] start, out int[] other)
        {
            var keys = new long[triangles.Length];
            for (int t = 0; t + 2 < triangles.Length; t += 3)
                for (int k = 0; k < 3; k++)
                {
                    int a = triangles[t + k], b = triangles[t + (k + 1) % 3];
                    keys[t + k] = a < b ? (long)a * vertexCount + b : (long)b * vertexCount + a;
                }
            Array.Sort(keys);
            start = new int[vertexCount + 1];
            var list = new List<int>(keys.Length / 2);
            long previous = -1;
            var lows = new List<int>(keys.Length / 2);
            foreach (long key in keys)
            {
                if (key == previous) continue;
                previous = key;
                int a = (int)(key / vertexCount), b = (int)(key % vertexCount);
                if (a == b) continue;
                lows.Add(a);
                list.Add(b);
            }
            foreach (int a in lows) start[a + 1]++;
            for (int i = 0; i < vertexCount; i++) start[i + 1] += start[i];
            other = list.ToArray();   // sorted by the lower vertex already
        }

        /// <summary>Area-weighted vertex normals, for a mesh without its own.</summary>
        static Vector3[] NormalsOf(Vector3[] v, int[] triangles)
        {
            var normals = new Vector3[v.Length];
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
                Vector3 face = Vector3.Cross(v[b] - v[a], v[c] - v[a]);
                normals[a] += face;
                normals[b] += face;
                normals[c] += face;
            }
            for (int i = 0; i < normals.Length; i++) normals[i] = normals[i].normalized;
            return normals;
        }

        /// <summary>The four rules over a shape list in its order, by the names alone (tests read it without a mesh).</summary>
        public static HashSet<string> Find(IReadOnlyList<string> names) => Find(names, null, null);

        /// <summary>
        /// The four rules over a shape list in its order. <paramref name="empty"/>: shape i moves nothing, so it ends a section
        /// like a divider. <paramref name="movesAlong"/>: shape i moves along, not in, so it is not a shrink key unless its first
        /// word is a section key's, and it ends the list's last section (a review: a section at the end of the list never
        /// ended, so a shape a transfer later added after it, Breasts_big on Knee-Socks, counted as a shrink key). Until
        /// 2026-11-24 the last section ended at a name unlike its first instead: it ended Rurune's, Lumina's and Lasyusha's
        /// after one to three keys (the owner's check).
        /// </summary>
        internal static HashSet<string> Find(IReadOnlyList<string> names, Func<int, bool> empty, Func<int, bool> movesAlong)
        {
            var shrink = new HashSet<string>();
            bool Divider(int i) => IsMarker(names[i]) || (empty != null && empty(i));
            int lastDivider = -1;
            for (int i = 0; i < names.Count; i++) if (!string.IsNullOrEmpty(names[i]) && Divider(i)) lastDivider = i;
            bool inShrinkSection = false;
            var sectionWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // the first words of the section's keys
            for (int i = 0; i < names.Count; i++)
            {
                string name = names[i];
                if (string.IsNullOrEmpty(name)) continue;
                if (Divider(i))
                {
                    inShrinkSection = IsMarker(name, out string word) && OpensShrinkSection(word);
                    sectionWords.Clear();
                    continue;
                }
                bool saysShrink = name.IndexOf("shrink", StringComparison.OrdinalIgnoreCase) >= 0;
                if (inShrinkSection && !saysShrink && movesAlong != null && !sectionWords.Contains(FirstWord(name)) && movesAlong(i))
                {
                    if (i > lastDivider) inShrinkSection = false;
                    continue;
                }
                if (inShrinkSection) sectionWords.Add(FirstWord(name));
                if (inShrinkSection || saysShrink) shrink.Add(name);
            }
            // Rule 4: the same key split by side.
            foreach (string name in names)
            {
                if (string.IsNullOrEmpty(name) || name.Length < 3 || shrink.Contains(name)) continue;
                string tail = name.Substring(name.Length - 2);
                if ((tail == "_L" || tail == "_R" || tail == ".L" || tail == ".R") && shrink.Contains(name.Substring(0, name.Length - 2)))
                    shrink.Add(name);
            }
            return shrink;
        }

        static readonly char[] WordBreaks = { '_', '.', '-', ' ' };

        /// <summary>The name's first word (Liloumois' S_Knees_L: "S").</summary>
        static string FirstWord(string name)
        {
            string[] words = name.Split(WordBreaks, StringSplitOptions.RemoveEmptyEntries);
            return words.Length > 0 ? words[0] : name;
        }

        /// <summary>
        /// The word of the section shape <paramref name="index"/> sits in (the nearest divider above it), or null: the
        /// menus group a long shape list by it.
        /// </summary>
        public static string SectionOf(Mesh mesh, int index)
        {
            if (mesh == null) return null;
            for (int i = Mathf.Min(index, mesh.blendShapeCount - 1); i >= 0; i--)
                if (IsMarker(mesh.GetBlendShapeName(i), out string word)) return i == index ? null : (string.IsNullOrEmpty(word) ? null : word);
            return null;
        }
    }
}
