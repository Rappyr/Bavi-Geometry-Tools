using System;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// EDGE SLIDE'S TWO SIDES. For every selected point of a selection made of strings of edges,
    /// the two places the point can slide to: one on each side of its string. Edge Slide moves a
    /// point from where it is toward one of these two places.
    ///
    /// | Field | Holds, per slide vertex i |
    /// |---|---|
    /// | <see cref="Point"/> | The mesh point (ascending) |
    /// | <see cref="SideA"/>, <see cref="SideB"/> | Where the point lands on each side, as an offset from its position; zero when no polygon lies on that side |
    /// | <see cref="EdgeLength"/> | The distance between the two landings |
    /// | <see cref="Loop"/>, <see cref="LoopCount"/> | Which string the point is on, and how many strings there are |
    ///
    /// A selection that cannot slide gives null: nothing selected, a selected point with no
    /// selected edge or with three or more, or a selected edge with three or more polygons.
    /// The results match Blender's Edge Slide on the same mesh.
    /// </summary>
    public sealed class EdgeSlideSides
    {
        public int[] Point;
        public Vector3[] SideA, SideB;
        public float[] EdgeLength;
        public int[] Loop;
        public int LoopCount;

        public int Count => Point == null ? 0 : Point.Length;

        /// <summary>Exchange the two sides of one slide vertex; nothing else changes.</summary>
        public void SwapSides(int i)
        {
            Vector3 wasA = SideA[i];
            SideA[i] = SideB[i];
            SideB[i] = wasA;
        }

        /// <summary>
        /// Works out both landing places for each selected point. Returns null for a selection
        /// Edge Slide refuses (see the class notes). The edge callback is consulted for an edge
        /// only once both of its end points have passed the point callback.
        /// </summary>
        public static EdgeSlideSides Build(PolygonMesh mesh, Vector3[] positions, Func<int, bool> pointSelected, Func<int, bool> edgeSelected)
        {
            if (mesh == null) throw new ArgumentNullException(nameof(mesh));

            StringSet strings = StringSet.Read(mesh, pointSelected, edgeSelected);
            if (strings == null) return null;

            int count = strings.Points.Count;
            var result = new EdgeSlideSides
            {
                Point = strings.Points.ToArray(),
                SideA = new Vector3[count],
                SideB = new Vector3[count],
                EdgeLength = new float[count],
                Loop = new int[count],
                LoopCount = strings.Walks.Count,
            };

            var tracer = new LandingTracer(mesh, positions, result, strings.SlotOf);
            for (int k = 0; k < strings.Walks.Count; k++)
                tracer.Trace(strings.Walks[k], strings.IsRing[k], k);
            return result;
        }

        // ------------------------------------------------------------------ the selection as strings

        /// <summary>
        /// The selected points and the order in which each string of selected edges is walked.
        /// A ring's walk ends with its first point again.
        /// </summary>
        sealed class StringSet
        {
            public readonly List<int> Points = new List<int>();
            public int[] SlotOf;                  // per mesh point: its slide index, or -1
            public readonly List<List<int>> Walks = new List<List<int>>();
            public readonly List<bool> IsRing = new List<bool>();

            int[] _firstLink, _secondLink;        // per slide index: the string neighbours (mesh points), or -1

            public static StringSet Read(PolygonMesh mesh, Func<int, bool> pointSelected, Func<int, bool> edgeSelected)
            {
                var set = new StringSet { SlotOf = new int[mesh.PointCount] };
                for (int p = 0; p < mesh.PointCount; p++)
                {
                    if (pointSelected(p))
                    {
                        set.SlotOf[p] = set.Points.Count;
                        set.Points.Add(p);
                    }
                    else set.SlotOf[p] = -1;
                }
                if (set.Points.Count == 0) return null;
                if (!set.Link(mesh, edgeSelected)) return null;
                set.OrderWalks();
                return set;
            }

            /// <summary>Record each point's string neighbours. False when the selection does not form plain strings.</summary>
            bool Link(PolygonMesh mesh, Func<int, bool> edgeSelected)
            {
                int n = Points.Count;
                _firstLink = new int[n];
                _secondLink = new int[n];
                for (int i = 0; i < n; i++) { _firstLink[i] = -1; _secondLink[i] = -1; }

                for (int e = 0; e < mesh.EdgeCount; e++)
                {
                    int a = mesh.EdgeA(e), b = mesh.EdgeB(e);
                    if (SlotOf[a] < 0 || SlotOf[b] < 0) continue;
                    if (!edgeSelected(e)) continue;
                    if (mesh.EdgePolygonCount(e) >= 3) return false;
                    if (!AddLink(SlotOf[a], b) || !AddLink(SlotOf[b], a)) return false;
                }
                for (int i = 0; i < n; i++)
                    if (_firstLink[i] < 0) return false;
                return true;
            }

            bool AddLink(int slot, int neighbour)
            {
                if (_firstLink[slot] < 0) { _firstLink[slot] = neighbour; return true; }
                if (_secondLink[slot] < 0) { _secondLink[slot] = neighbour; return true; }
                return false;
            }

            /// <summary>The neighbour of <paramref name="point"/> along its string that is not <paramref name="cameFrom"/>; -1 at an end.</summary>
            int Onward(int point, int cameFrom)
            {
                int slot = SlotOf[point];
                return _firstLink[slot] != cameFrom ? _firstLink[slot] : _secondLink[slot];
            }

            /// <summary>
            /// The points met going from <paramref name="first"/> away from <paramref name="cameFrom"/>,
            /// up to an end of the string, or up to the point before <paramref name="first"/> when the
            /// string comes back round to it.
            /// </summary>
            List<int> Follow(int first, int cameFrom, out bool cameBack)
            {
                var walk = new List<int> { first };
                int previous = cameFrom, current = first;
                cameBack = false;
                while (true)
                {
                    int next = Onward(current, previous);
                    if (next < 0) break;
                    if (next == first) { cameBack = true; break; }
                    walk.Add(next);
                    previous = current;
                    current = next;
                }
                return walk;
            }

            /// <summary>
            /// Number the strings by their lowest point and fix where each walk starts and which way
            /// it goes: an open string from its end on the side of the lowest point's lower
            /// neighbour (or from the lowest point when that is an end); a ring from the lowest
            /// point's lower neighbour, heading away from the lowest point.
            /// </summary>
            void OrderWalks()
            {
                var done = new bool[Points.Count];
                foreach (int lowest in Points)
                {
                    if (done[SlotOf[lowest]]) continue;
                    int slot = SlotOf[lowest];
                    int one = _firstLink[slot], other = _secondLink[slot];

                    List<int> walk;
                    bool ring = false;
                    if (other < 0)
                    {
                        walk = Follow(lowest, -1, out _);
                    }
                    else
                    {
                        int lower = Math.Min(one, other);
                        List<int> towardHigher = Follow(lowest, lower, out ring);
                        if (ring)
                        {
                            walk = Follow(lower, lowest, out _);
                            walk.Add(lower);
                        }
                        else
                        {
                            walk = Follow(towardHigher[towardHigher.Count - 1], -1, out _);
                        }
                    }

                    foreach (int p in walk) done[SlotOf[p]] = true;
                    Walks.Add(walk);
                    IsRing.Add(ring);
                }
            }
        }

        // ------------------------------------------------------------------ landings along a string

        /// <summary>One point's two sides while its string is walked. Index 0 is side A, 1 is side B.</summary>
        sealed class PointSides
        {
            public readonly bool[] Taken = new bool[2];
            public readonly Vector3[] Landing = new Vector3[2];
            /// <summary>The mesh point last given to the side as a plain neighbour landing; -1 when it was a point across a polygon.</summary>
            public readonly int[] GivenNeighbour = { -1, -1 };
            /// <summary>The polygon of the edge behind this point that went to the side, and the neighbour it gave (-1 for a point across).</summary>
            public readonly int[] ArrivedPolygon = { -1, -1 };
            public readonly int[] ArrivedNeighbour = { -1, -1 };
        }

        /// <summary>Walks each string in its order and writes every point's two landings into the result.</summary>
        sealed class LandingTracer
        {
            const float FloatEpsilon = 1.1920929e-7f;
            const float ZeroLength = 1e-35f;
            const int SideOfA = 0, SideOfB = 1;

            readonly PolygonMesh _mesh;
            readonly Vector3[] _positions;
            readonly EdgeSlideSides _result;
            readonly int[] _slotOf;

            public LandingTracer(PolygonMesh mesh, Vector3[] positions, EdgeSlideSides result, int[] slotOf)
            {
                _mesh = mesh;
                _positions = positions;
                _result = result;
                _slotOf = slotOf;
            }

            /// <summary>
            /// Walk one string. Each point's sides arrive from the edge behind it (set while the
            /// point before was handled), then each polygon of the edge ahead picks a side for the
            /// point and passes its landing on to the next point.
            /// </summary>
            public void Trace(List<int> walk, bool ring, int stringNumber)
            {
                PointSides behind = null;
                var here = new PointSides();
                for (int step = 0; step < walk.Count; step++)
                {
                    int point = walk[step];
                    int ahead = PointOfWalk(walk, ring, step + 1);
                    int beyond = PointOfWalk(walk, ring, step + 2);
                    var next = new PointSides();
                    if (ahead >= 0) LookAhead(point, ahead, beyond, behind, here, next);
                    Store(point, here, stringNumber);
                    behind = here;
                    here = next;
                }
            }

            /// <summary>
            /// The point at a position of the walk; a ring repeats past its end, an open string has
            /// none there. So a ring's first point, met again at the end, looks along the ring's
            /// first edge once more, and that second visit's result is the one that stays.
            /// </summary>
            static int PointOfWalk(List<int> walk, bool ring, int position)
            {
                if (position < walk.Count) return walk[position];
                if (!ring) return -1;
                return walk[position % (walk.Count - 1)];
            }

            void LookAhead(int point, int ahead, int beyond, PointSides behind, PointSides here, PointSides next)
            {
                int edge = _mesh.FindEdge(point, ahead);
                bool pointHasTwoEdges = HasTwoInnerEdges(point);
                bool aheadHasTwoEdges = HasTwoInnerEdges(ahead);

                for (int k = 0; k < _mesh.EdgePolygonCount(edge); k++)
                {
                    int polygon = _mesh.EdgePolygon(edge, k);
                    int neighbour = NeighbourIn(polygon, point, ahead);
                    int side = PickSide(point, polygon, neighbour, edge, here, out bool crossLines);

                    if (!here.Taken[side])
                    {
                        here.Taken[side] = true;
                        here.Landing[side] = pointHasTwoEdges ? AcrossPolygon(polygon, point) : _positions[neighbour];
                        here.GivenNeighbour[side] = pointHasTwoEdges ? -1 : neighbour;
                    }

                    // The next point lands on the same side, across the polygon when the string
                    // turns inside it there or when that point only splits a long polygon side.
                    int aheadNeighbour = NeighbourIn(polygon, ahead, point);
                    bool across = aheadNeighbour == beyond || aheadHasTwoEdges;
                    next.Taken[side] = true;
                    next.Landing[side] = across ? AcrossPolygon(polygon, ahead) : _positions[aheadNeighbour];
                    next.GivenNeighbour[side] = across ? -1 : aheadNeighbour;
                    next.ArrivedPolygon[side] = polygon;
                    next.ArrivedNeighbour[side] = across ? -1 : aheadNeighbour;

                    if (crossLines)
                    {
                        Vector3 behindLanding = behind != null && behind.Taken[side] ? behind.Landing[side] : Vector3.zero;
                        here.Landing[side] = WhereLinesMeet(behindLanding, here.Landing[side], _positions[neighbour], next.Landing[side]);
                    }
                }
            }

            /// <summary>
            /// The side a polygon of the edge ahead belongs to at <paramref name="point"/>.
            /// <paramref name="crossLines"/> says whether the point's landing on that side then moves
            /// to where the landing lines before and after the point meet.
            /// </summary>
            int PickSide(int point, int polygon, int neighbour, int edgeAhead, PointSides here, out bool crossLines)
            {
                crossLines = false;

                // The same polygon, or the same neighbour, continues a side from the edge behind.
                for (int side = SideOfA; side <= SideOfB; side++)
                    if (here.ArrivedPolygon[side] == polygon ||
                        (here.ArrivedNeighbour[side] >= 0 && here.ArrivedNeighbour[side] == neighbour))
                        return side;

                // Otherwise go round the point until a polygon that arrived from behind is found.
                if (here.ArrivedPolygon[SideOfA] >= 0 || here.ArrivedPolygon[SideOfB] >= 0)
                {
                    int found = SideFoundGoingRound(point, polygon, neighbour, here);
                    if (found >= 0)
                    {
                        crossLines = true;
                        return found;
                    }
                }

                if (!here.Taken[SideOfA]) return SideOfA;
                if (!here.Taken[SideOfB]) return SideOfB;

                // Both sides are taken: prefer the side whose neighbour lies along an open edge,
                // else the side whose landing points more the way of this polygon's neighbour.
                crossLines = true;
                bool openA = JoinedByOpenEdge(point, here.GivenNeighbour[SideOfA]);
                bool openB = JoinedByOpenEdge(point, here.GivenNeighbour[SideOfB]);
                if (openA != openB) return openA ? SideOfA : SideOfB;

                Vector3 origin = _positions[point];
                Vector3 towardNeighbour = _positions[neighbour] - origin;
                float alongA = Vector3.Dot(Unit(here.Landing[SideOfA] - origin), towardNeighbour);
                float alongB = Vector3.Dot(Unit(here.Landing[SideOfB] - origin), towardNeighbour);
                return alongB > alongA ? SideOfB : SideOfA;
            }

            /// <summary>
            /// Step from polygon to polygon around <paramref name="point"/>, starting by crossing the
            /// start polygon's side toward <paramref name="neighbour"/>. Returns the side of the first
            /// polygon met that arrived from the edge behind, or -1 when the walk comes back round.
            /// </summary>
            int SideFoundGoingRound(int point, int startPolygon, int neighbour, PointSides here)
            {
                int through = _mesh.FindEdge(point, neighbour);
                int current = PolygonAfter(through, startPolygon);
                int limit = 2 * _mesh.PointPolygonCount(point) + 2;

                for (int crossings = 1; current >= 0; crossings++)
                {
                    if (crossings > 1 && current == startPolygon) return -1;
                    if (current == here.ArrivedPolygon[SideOfA]) return SideOfA;
                    if (current == here.ArrivedPolygon[SideOfB]) return SideOfB;
                    if (crossings >= limit) return -1;

                    int leaveBy = OtherSideAtPoint(current, point, through);
                    current = PolygonAfter(leaveBy, current);
                    through = leaveBy;
                }
                return -1;
            }

            /// <summary>
            /// Looks up <paramref name="polygon"/> among the edge's polygons and hands back the one
            /// listed after it, going back to the first after the last. An edge used by a single
            /// polygon therefore gives that same polygon back.
            /// </summary>
            int PolygonAfter(int edge, int polygon)
            {
                if (edge < 0) return -1;
                int count = _mesh.EdgePolygonCount(edge);
                for (int i = 0; i < count; i++)
                    if (_mesh.EdgePolygon(edge, i) == polygon)
                        return _mesh.EdgePolygon(edge, (i + 1) % count);
                return -1;
            }

            /// <summary>The polygon's side at <paramref name="point"/> that is not <paramref name="edge"/>.</summary>
            int OtherSideAtPoint(int polygon, int point, int edge)
            {
                int corner = CornerOf(polygon, point);
                int leaving = _mesh.CornerEdge(corner);
                int arriving = _mesh.CornerEdge(_mesh.PreviousCorner(corner));
                return leaving == edge ? arriving : leaving;
            }

            int CornerOf(int polygon, int point)
            {
                int first = _mesh.FirstCorner(polygon), size = _mesh.PolygonSize(polygon);
                for (int c = first; c < first + size; c++)
                    if (_mesh.CornerPoint(c) == point) return c;
                return -1;
            }

            /// <summary>The point next to <paramref name="point"/> around the polygon that is not <paramref name="notThis"/>.</summary>
            int NeighbourIn(int polygon, int point, int notThis)
            {
                int corner = CornerOf(polygon, point);
                int after = _mesh.CornerPoint(_mesh.NextCorner(corner));
                return after != notThis ? after : _mesh.CornerPoint(_mesh.PreviousCorner(corner));
            }

            bool HasTwoInnerEdges(int point)
            {
                if (_mesh.PointEdgeCount(point) != 2) return false;
                return !_mesh.IsOpenEdge(_mesh.PointEdge(point, 0)) && !_mesh.IsOpenEdge(_mesh.PointEdge(point, 1));
            }

            bool JoinedByOpenEdge(int point, int other)
            {
                if (other < 0) return false;
                int edge = _mesh.FindEdge(point, other);
                return edge >= 0 && _mesh.IsOpenEdge(edge);
            }

            /// <summary>
            /// The place straight across the polygon from <paramref name="point"/>: a quad's opposite
            /// corner; for any other polygon, the nearest place where the plane through the point,
            /// square to the polygon's outline there, cuts one of the far sides.
            /// </summary>
            Vector3 AcrossPolygon(int polygon, int point)
            {
                int corner = CornerOf(polygon, point);
                int size = _mesh.PolygonSize(polygon);
                if (size == 4)
                    return _positions[_mesh.CornerPoint(_mesh.NextCorner(_mesh.NextCorner(corner)))];

                Vector3 at = _positions[point];
                Vector3 before = _positions[_mesh.CornerPoint(_mesh.PreviousCorner(corner))];
                int afterCorner = _mesh.NextCorner(corner);
                Vector3 after = _positions[_mesh.CornerPoint(afterCorner)];
                Vector3 planeNormal = Unit(Unit(at - before) + Unit(after - at));

                bool found = false;
                Vector3 nearest = Vector3.zero;
                float nearestDistance = 0f;
                int from = afterCorner;
                for (int k = 0; k < size - 2; k++)
                {
                    int to = _mesh.NextCorner(from);
                    Vector3 u = _positions[_mesh.CornerPoint(from)];
                    Vector3 v = _positions[_mesh.CornerPoint(to)];
                    from = to;

                    Vector3 side = v - u;
                    float rise = Vector3.Dot(planeNormal, side);
                    if (Mathf.Abs(rise) <= FloatEpsilon) continue;

                    Vector3 hit = u + side * (Vector3.Dot(planeNormal, at - u) / rise);
                    float lengthSquared = Vector3.Dot(side, side);
                    float along = lengthSquared > 0f ? Vector3.Dot(hit - u, side) / lengthSquared : 0f;
                    if (!(along > -FloatEpsilon && along < 1f + FloatEpsilon)) continue;

                    float distance = (hit - at).sqrMagnitude;
                    if (!found || distance < nearestDistance)
                    {
                        found = true;
                        nearest = hit;
                        nearestDistance = distance;
                    }
                }
                return found ? nearest : (before + after) * 0.5f;
            }

            /// <summary>
            /// Where the line through <paramref name="a1"/> and <paramref name="a2"/> meets the line
            /// through <paramref name="b1"/> and <paramref name="b2"/>. Lines that do not quite meet
            /// give the middle of their closest points; parallel or degenerate lines give the middle
            /// of <paramref name="a2"/> and <paramref name="b1"/>.
            /// </summary>
            static Vector3 WhereLinesMeet(Vector3 a1, Vector3 a2, Vector3 b1, Vector3 b2)
            {
                Vector3 alongA = a2 - a1, alongB = b2 - b1;
                Vector3 square = Vector3.Cross(alongA, alongB);
                float squareLength = Vector3.Dot(square, square);
                if (squareLength == 0f) return (a2 + b1) * 0.5f;

                Vector3 gap = b1 - a1;
                Vector3 onA = a1 + alongA * (Vector3.Dot(Vector3.Cross(gap, alongB), square) / squareLength);
                if (Mathf.Abs(Vector3.Dot(gap, square)) <= FloatEpsilon) return onA;

                Vector3 onB = b1 + alongB * (Vector3.Dot(Vector3.Cross(gap, alongA), square) / squareLength);
                return (onA + onB) * 0.5f;
            }

            static Vector3 Unit(Vector3 v)
            {
                float length = Mathf.Sqrt(Vector3.Dot(v, v));
                return length > ZeroLength ? v / length : Vector3.zero;
            }

            void Store(int point, PointSides sides, int stringNumber)
            {
                int i = _slotOf[point];
                Vector3 at = _positions[point];
                if (sides.Taken[SideOfA]) _result.SideA[i] = sides.Landing[SideOfA] - at;
                if (sides.Taken[SideOfB]) _result.SideB[i] = sides.Landing[SideOfB] - at;
                _result.EdgeLength[i] = (_result.SideA[i] - _result.SideB[i]).magnitude;
                _result.Loop[i] = stringNumber;
            }
        }
    }
}
