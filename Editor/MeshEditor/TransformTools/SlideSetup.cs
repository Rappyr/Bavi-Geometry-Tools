using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEngine;

namespace BaviGeometry.MeshEditor.TransformTools
{
    /// <summary>
    /// ONE EDGE SLIDE OR VERTEX SLIDE, ready to run: where each slide vertex starts, where it can
    /// go, and how the mouse turns into a slide factor.
    ///
    /// | Kind | Each slide vertex moves |
    /// |---|---|
    /// | Edge | From its start toward its side A landing (factor 0 to 1) or its side B landing (0 to -1), from <see cref="EdgeSlideSides"/> |
    /// | Vertex | From its start toward one chosen target (factor 0 to 1), usually the far end of one of its edges |
    ///
    /// The caller fills the fields (<see cref="Kind"/>, <see cref="Count"/>, <see cref="Welded"/>,
    /// <see cref="Start"/>, then the Edge or the Vertex fields) and calls <see cref="IndexWelded"/>.
    /// The modal then calls <see cref="BeginMouse"/> once, and per mouse move
    /// <see cref="Factor"/> and <see cref="Offsets"/>; <see cref="Guides"/> gives what to draw.
    ///
    /// The setup keeps a hidden screen line, from the place the slide began along the active
    /// vertex's slide direction on screen. <see cref="Factor"/> measures the mouse along it.
    /// </summary>
    internal sealed class SlideSetup
    {
        internal enum SlideKind { Edge, Vertex }

        const float FloatEpsilon = 1.1920929e-7f;
        const float ZeroLength = 1e-35f;
        /// <summary>A vertex whose two landings are closer than this on screen (squared pixels) cannot set the slide direction.</summary>
        const float ShortestOnScreen = 0.1f;
        /// <summary>The screen direction used when no vertex can set one: mouse down slides toward side A.</summary>
        static readonly Vector2 DirectionWhenNoneShows = new Vector2(0f, -100f);

        public SlideKind Kind;
        public int Count;
        public int[] Welded;
        public Vector3[] Start;

        // Edge Slide (null for Vertex Slide)
        public Vector3[] SideA, SideB;
        public float[] EdgeLength;
        public int[] Loop;
        public int LoopCount;

        // Vertex Slide (null for Edge Slide)
        public int[] TargetStart;
        public Vector3[] Targets;
        public int[] Chosen;

        public int Active;
        public int CurrentSide;

        Vector2 _lineFrom, _lineTo;
        Dictionary<int, int> _slideByWelded;

        public string Title => Kind == SlideKind.Edge ? "Edge Slide" : "Vertex Slide";

        /// <summary>The slide vertex with this welded key (the first one when several share it), or -1. Up to date as of the last <see cref="IndexWelded"/>.</summary>
        public int SlideOf(int welded) =>
            _slideByWelded != null && _slideByWelded.TryGetValue(welded, out int slide) ? slide : -1;

        internal void IndexWelded()
        {
            var lookup = new Dictionary<int, int>(Math.Max(Count, 0));
            for (int i = 0; i < Count; i++)
                if (!lookup.ContainsKey(Welded[i])) lookup.Add(Welded[i], i);
            _slideByWelded = lookup;
        }

        /// <summary>Screen position (GUI pixels) of slide vertex <c>slide</c>'s start moved by <c>offset</c> (edit space).</summary>
        internal delegate Vector2 Projector(int slide, Vector3 offset);

        // ------------------------------------------------------------------ the mouse

        /// <summary>
        /// Start the mouse. Edge: the active vertex is the one whose landings on screen pass
        /// nearest the mouse; every string whose screen direction runs against it has its sides
        /// exchanged, so the same mouse move slides every string the same way. Vertex: the
        /// active vertex is the one nearest the mouse on screen.
        /// </summary>
        internal void BeginMouse(Projector project, Func<int, bool> visible, Vector2 mouseStart, Vector2 mouseNow)
        {
            if (Kind == SlideKind.Vertex)
            {
                Active = NearestOnScreen(project, mouseNow);
                UpdateActiveEdges(project, mouseStart, mouseNow);
                UpdateVertexMouse(project, mouseStart, false, false);
                return;
            }

            var towardA = new Vector2[Count];
            var directions = new Vector2[Count];
            var distances = new float[Count];
            int nearest = -1;
            for (int i = 0; i < Count; i++)
            {
                Vector2 a = project(i, SideA[i]);
                Vector2 b = project(i, SideB[i]);
                towardA[i] = a;
                directions[i] = b - a;
                distances[i] = SquaredDistanceToSegment(mouseNow, a, b);

                bool readable = (visible == null || visible(i)) && directions[i].sqrMagnitude > ShortestOnScreen;
                if (readable && (nearest < 0 || distances[i] < distances[nearest])) nearest = i;
            }

            Vector2 direction = nearest >= 0 ? directions[nearest] : DirectionWhenNoneShows;
            Active = nearest >= 0 ? nearest : 0;
            if (nearest >= 0) TurnStringsAlong(direction, directions, distances);

            _lineFrom = mouseStart;
            _lineTo = mouseStart + direction / 2f;
        }

        /// <summary>Exchange the sides of every string whose screen direction, read at its point nearest the mouse, runs against <paramref name="direction"/>.</summary>
        void TurnStringsAlong(Vector2 direction, Vector2[] directions, float[] distances)
        {
            int strings = LoopCount;
            for (int i = 0; i < Count; i++) strings = Math.Max(strings, Loop[i] + 1);

            var closest = new int[strings];
            for (int k = 0; k < strings; k++) closest[k] = -1;
            for (int i = 0; i < Count; i++)
            {
                int k = Loop[i];
                if (closest[k] < 0 || distances[i] < distances[closest[k]]) closest[k] = i;
            }

            var against = new bool[strings];
            for (int k = 0; k < strings; k++)
                against[k] = closest[k] >= 0 && Vector2.Dot(directions[closest[k]], direction) < 0f;

            for (int i = 0; i < Count; i++)
            {
                if (!against[Loop[i]]) continue;
                Vector3 wasA = SideA[i];
                SideA[i] = SideB[i];
                SideB[i] = wasA;
            }
        }

        int NearestOnScreen(Projector project, Vector2 mouse)
        {
            int nearest = 0;
            float nearestDistance = 0f;
            for (int i = 0; i < Count; i++)
            {
                float distance = (project(i, Vector3.zero) - mouse).sqrMagnitude;
                if (i == 0 || distance < nearestDistance)
                {
                    nearest = i;
                    nearestDistance = distance;
                }
            }
            return nearest;
        }

        static float SquaredDistanceToSegment(Vector2 point, Vector2 a, Vector2 b)
        {
            Vector2 segment = b - a;
            float lengthSquared = segment.sqrMagnitude;
            if (lengthSquared <= 0f) return (point - a).sqrMagnitude;
            float t = Mathf.Clamp01(Vector2.Dot(point - a, segment) / lengthSquared);
            return (point - (a + segment * t)).sqrMagnitude;
        }

        /// <summary>
        /// Vertex Slide: each vertex with a choice of targets takes the one whose screen direction
        /// is closest to the mouse's direction since the slide began.
        /// </summary>
        internal void UpdateActiveEdges(Projector project, Vector2 mouseStart, Vector2 mouseNow)
        {
            if (Kind != SlideKind.Vertex) return;
            Vector2 mouseWay = Unit(mouseNow - mouseStart);
            for (int i = 0; i < Count; i++)
            {
                int first = TargetStart[i], choices = TargetStart[i + 1] - first;
                if (choices < 2) continue;

                Vector2 origin = project(i, Vector3.zero);
                int best = 0;
                float bestMatch = 0f;
                for (int j = 0; j < choices; j++)
                {
                    Vector2 targetWay = Unit(project(i, Targets[first + j] - Start[i]) - origin);
                    float match = Vector2.Dot(mouseWay, targetWay);
                    if (j == 0 || match > bestMatch)
                    {
                        best = j;
                        bestMatch = match;
                    }
                }
                Chosen[i] = best;
            }
        }

        /// <summary>
        /// Vertex Slide: lay the screen line along the active vertex's chosen edge, starting at the
        /// mouse's start; Even with Flipped lays it the other way round.
        /// </summary>
        internal void UpdateVertexMouse(Projector project, Vector2 mouseStart, bool even, bool flipped)
        {
            if (Kind != SlideKind.Vertex || Count <= 0) return;
            Vector2 from = project(Active, Vector3.zero);
            Vector2 to = project(Active, Destination(Active) - Start[Active]);
            Vector2 onScreen = to - from;
            if (even && flipped)
            {
                _lineFrom = mouseStart + onScreen;
                _lineTo = mouseStart;
            }
            else
            {
                _lineFrom = mouseStart;
                _lineTo = mouseStart + onScreen;
            }
        }

        /// <summary>
        /// How far the mouse is along the screen line. Edge: -1 to 1, positive toward side A.
        /// Vertex: 0 to 1. Zero while there is no line.
        /// </summary>
        internal float Factor(Vector2 mouse)
        {
            Vector2 line = _lineTo - _lineFrom;
            float lengthSquared = line.sqrMagnitude;
            if (lengthSquared <= 0f) return 0f;
            Vector2 moved = mouse - _lineFrom;
            if (Kind == SlideKind.Edge)
                return Mathf.Clamp(Vector2.Dot(moved, _lineFrom - _lineTo) / lengthSquared, -1f, 1f);
            return Mathf.Clamp01(Vector2.Dot(moved, line) / lengthSquared);
        }

        // ------------------------------------------------------------------ the offsets

        /// <summary>Each slide vertex's new position minus its start, for this factor (not clamped).</summary>
        internal void Offsets(float factor, bool even, bool flipped, Vector3[] offsets)
        {
            if (Kind == SlideKind.Vertex) VertexOffsets(factor, even, flipped, offsets);
            else EdgeOffsets(factor, even, flipped, offsets);
        }

        void EdgeOffsets(float factor, bool even, bool flipped, Vector3[] offsets)
        {
            CurrentSide = factor < 0f ? 1 : 0;
            if (Count <= 0) return;

            if (!even)
            {
                for (int i = 0; i < Count; i++)
                    offsets[i] = factor < 0f ? SideB[i] * Mathf.Abs(factor) : SideA[i] * factor;
                return;
            }

            // Even: every vertex keeps the same distance from the landing it starts from (A, or B
            // when flipped) as the active vertex, each along its own bent path through its start.
            float reach = EdgeLength[Active] * (flipped ? 1f + factor : 1f - factor) / 2f;
            for (int i = 0; i < Count; i++)
            {
                float length = EdgeLength[i];
                if (length <= FloatEpsilon)
                {
                    offsets[i] = Vector3.zero;
                    continue;
                }
                float t = Mathf.Min(length, reach) / length;
                Vector3 start = Start[i];
                Vector3 landingA = start + SideA[i], landingB = start + SideB[i];
                Vector3 moved = flipped
                    ? AlongBentPath(landingB, start, landingA, t)
                    : AlongBentPath(landingA, start, landingB, t);
                offsets[i] = moved - start;
            }
        }

        void VertexOffsets(float factor, bool even, bool flipped, Vector3[] offsets)
        {
            if (Count <= 0) return;

            if (!even)
            {
                for (int i = 0; i < Count; i++)
                    offsets[i] = (Destination(i) - Start[i]) * factor;
                return;
            }

            // Even: every vertex moves the same distance, the active vertex's share of its own edge.
            float distance = factor * (Start[Active] - Destination(Active)).magnitude;
            for (int i = 0; i < Count; i++)
            {
                Vector3 start = Start[i], destination = Destination(i);
                Vector3 edge = destination - start;
                float length = edge.magnitude;
                if (length <= float.Epsilon)
                {
                    offsets[i] = Vector3.zero;
                    continue;
                }
                Vector3 way = edge / length;
                Vector3 moved = flipped ? destination - way * distance : start + way * distance;
                offsets[i] = moved - start;
            }
        }

        Vector3 Destination(int i) => Targets[TargetStart[i] + Chosen[i]];

        /// <summary>
        /// The point at <paramref name="t"/> on the two-part path from <paramref name="from"/>
        /// through <paramref name="via"/> to <paramref name="to"/>. The bend sits at the fraction
        /// where <paramref name="via"/> projects onto the straight line from start to end.
        /// </summary>
        static Vector3 AlongBentPath(Vector3 from, Vector3 via, Vector3 to, float t)
        {
            Vector3 straight = to - from;
            float straightSquared = Vector3.Dot(straight, straight);
            float bend = straightSquared > 0f ? Vector3.Dot(via - from, straight) / straightSquared : 0f;

            if (t < bend)
                return Mathf.Abs(bend) < FloatEpsilon ? via : from + (via - from) * (t / bend);
            return Mathf.Abs(1f - bend) < FloatEpsilon ? to : via + (to - via) * ((t - bend) / (1f - bend));
        }

        static Vector2 Unit(Vector2 v)
        {
            float length = Mathf.Sqrt(Vector2.Dot(v, v));
            return length > ZeroLength ? v / length : Vector2.zero;
        }

        // ------------------------------------------------------------------ what to draw

        /// <summary>
        /// The lines to draw (edit-space positions) and an optional dot on the active vertex.
        /// <paramref name="markSlide"/> is -1 when there is no dot.
        /// </summary>
        internal void Guides(float factor, bool even, bool flipped, List<(int slide, Vector3 from, Vector3 to)> into,
                             out int markSlide, out Vector3 mark)
        {
            into.Clear();
            markSlide = -1;
            mark = Vector3.zero;
            if (Count <= 0) return;

            if (Kind == SlideKind.Vertex)
            {
                for (int i = 0; i < Count; i++) into.Add((i, Start[i], Destination(i)));
                markSlide = Active;
                mark = even && flipped ? Destination(Active) : Start[Active];
                return;
            }

            Vector3 start = Start[Active];
            if (!even)
            {
                into.Add((Active, start, start + (CurrentSide == 1 ? SideB[Active] : SideA[Active])));
                return;
            }

            if (SideA[Active] != Vector3.zero) into.Add((Active, start, start + SideA[Active]));
            if (SideB[Active] != Vector3.zero) into.Add((Active, start, start + SideB[Active]));
            markSlide = Active;
            mark = AlongBentPath(start + SideB[Active], start, start + SideA[Active], (factor + 1f) / 2f);
        }
    }
}
