using System;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// SHORTEST PATH AND FILL REGION over a <see cref="PathGraph"/> (Docs/27, B): Blender 4.3's Pick
    /// Shortest Path and Select Shortest Path, described from its manual, with the owner's research
    /// note's costs as options (section 2.4).
    ///
    /// | Option | Each step costs |
    /// |---|---|
    /// | Blender's (none) | Its length |
    /// | Topology Distance (Blender's) | 1: the fewest steps, whatever their length |
    /// | Prefer Straight α (ours) | × (1 + α (1 − cos turn)): the turn from the step before |
    /// | Avoid Creases β (ours) | × (1 + β (1 − cos face angle)): the face angle the step crosses |
    ///
    /// With both ours, a step costs length × (1 + α (1 − cos turn) + β (1 − cos face angle)), the
    /// note's formula. Prefer Straight needs the step before, so the search then runs over entries
    /// (a node and the step that reached it) instead of nodes; off, it is the plain Dijkstra.
    ///
    /// FILL REGION (Blender's) takes every node on any path with the fewest steps between the two:
    /// those whose step count from the start plus from the end equals the count between them. On a
    /// grid of quads that is the rectangle the two corners span.
    ///
    /// Ties go to the node or entry with the lower id, so a path is the same each time.
    /// </summary>
    public static class ShortestPath
    {
        /// <summary>The nodes of the cheapest path from <paramref name="from"/> to <paramref name="to"/>, both included, in order; null when none joins them.</summary>
        public static int[] Find(PathGraph graph, int from, int to, bool topologyDistance, float straight, float crease)
        {
            if (graph == null) throw new ArgumentNullException(nameof(graph));
            if (from == to) return new[] { from };
            return straight > 0f
                ? FindByEntry(graph, from, to, topologyDistance, straight, crease)
                : FindByNode(graph, from, to, topologyDistance, crease);
        }

        static float StepCost(PathGraph g, int entry, bool topologyDistance, float crease) =>
            (topologyDistance ? 1f : g.EntryLength[entry]) * (1f + crease * g.EntryCrease[entry]);

        static int[] FindByNode(PathGraph g, int from, int to, bool topologyDistance, float crease)
        {
            var cost = new float[g.NodeCount];
            var previous = new int[g.NodeCount];
            for (int n = 0; n < cost.Length; n++) { cost[n] = float.PositiveInfinity; previous[n] = -1; }
            var heap = new MinHeap();
            cost[from] = 0f;
            heap.Push(0f, from);
            while (heap.Count > 0)
            {
                heap.Pop(out float c, out int node);
                if (c > cost[node]) continue;
                if (node == to) break;
                for (int k = g.EntryStart[node]; k < g.EntryStart[node + 1]; k++)
                {
                    int next = g.EntryTarget[k];
                    float through = c + StepCost(g, k, topologyDistance, crease);
                    if (through < cost[next]) { cost[next] = through; previous[next] = node; heap.Push(through, next); }
                }
            }
            if (float.IsPositiveInfinity(cost[to])) return null;
            var path = new List<int>();
            for (int n = to; n >= 0; n = previous[n]) path.Add(n);
            path.Reverse();
            return path.ToArray();
        }

        static int[] FindByEntry(PathGraph g, int from, int to, bool topologyDistance, float straight, float crease)
        {
            int entries = g.EntryTarget.Length;
            var cost = new float[entries];
            var previous = new int[entries];
            for (int k = 0; k < entries; k++) { cost[k] = float.PositiveInfinity; previous[k] = -1; }
            var heap = new MinHeap();
            for (int k = g.EntryStart[from]; k < g.EntryStart[from + 1]; k++)
            {
                cost[k] = StepCost(g, k, topologyDistance, crease);
                heap.Push(cost[k], k);
            }
            int reached = -1;
            while (heap.Count > 0)
            {
                heap.Pop(out float c, out int entry);
                if (c > cost[entry]) continue;
                int node = g.EntryTarget[entry];
                if (node == to) { reached = entry; break; }
                Vector3 before = Direction(g, entry);
                for (int k = g.EntryStart[node]; k < g.EntryStart[node + 1]; k++)
                {
                    float turn = 1f - Vector3.Dot(before, Direction(g, k));
                    float step = (topologyDistance ? 1f : g.EntryLength[k]) * (1f + straight * turn + crease * g.EntryCrease[k]);
                    float through = c + step;
                    if (through < cost[k]) { cost[k] = through; previous[k] = entry; heap.Push(through, k); }
                }
            }
            if (reached < 0) return null;
            var path = new List<int> { to };
            for (int k = reached; k >= 0; k = previous[k]) path.Add(g.EntrySource[k]);
            path.Reverse();
            return path.ToArray();
        }

        /// <summary>The step's direction at length 1 (by hand: Unity's <c>normalized</c> gives zero below a length of 1e-5).</summary>
        static Vector3 Direction(PathGraph g, int entry)
        {
            Vector3 d = g.Positions[g.EntryTarget[entry]] - g.Positions[g.EntrySource[entry]];
            float length = d.magnitude;
            return length > 1e-30f ? d / length : Vector3.zero;
        }

        /// <summary>Fill Region: every node on a path with the fewest steps between the two (see the class summary); null when none joins them.</summary>
        public static List<int> Region(PathGraph graph, int from, int to)
        {
            if (graph == null) throw new ArgumentNullException(nameof(graph));
            int[] fromStart = Steps(graph, from), fromEnd = Steps(graph, to);
            int between = fromStart[to];
            if (between < 0) return null;
            var region = new List<int>();
            for (int n = 0; n < graph.NodeCount; n++)
                if (fromStart[n] >= 0 && fromEnd[n] >= 0 && fromStart[n] + fromEnd[n] == between) region.Add(n);
            return region;
        }

        /// <summary>The fewest steps from <paramref name="start"/> to each node; -1 where none reaches.</summary>
        static int[] Steps(PathGraph g, int start)
        {
            var steps = new int[g.NodeCount];
            for (int n = 0; n < steps.Length; n++) steps[n] = -1;
            var queue = new Queue<int>();
            steps[start] = 0;
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                int node = queue.Dequeue();
                for (int k = g.EntryStart[node]; k < g.EntryStart[node + 1]; k++)
                {
                    int next = g.EntryTarget[k];
                    if (steps[next] >= 0) continue;
                    steps[next] = steps[node] + 1;
                    queue.Enqueue(next);
                }
            }
            return steps;
        }

        /// <summary>A binary min-heap of (cost, id); equal costs pop the lower id first.</summary>
        sealed class MinHeap
        {
            readonly List<float> _cost = new List<float>();
            readonly List<int> _id = new List<int>();
            public int Count => _id.Count;

            bool Less(int i, int j) => _cost[i] < _cost[j] || (_cost[i] == _cost[j] && _id[i] < _id[j]);

            void Swap(int i, int j)
            {
                (_cost[i], _cost[j]) = (_cost[j], _cost[i]);
                (_id[i], _id[j]) = (_id[j], _id[i]);
            }

            public void Push(float cost, int id)
            {
                _cost.Add(cost); _id.Add(id);
                for (int i = _id.Count - 1; i > 0;)
                {
                    int parent = (i - 1) / 2;
                    if (!Less(i, parent)) break;
                    Swap(i, parent);
                    i = parent;
                }
            }

            public void Pop(out float cost, out int id)
            {
                cost = _cost[0]; id = _id[0];
                int last = _id.Count - 1;
                Swap(0, last);
                _cost.RemoveAt(last); _id.RemoveAt(last);
                for (int i = 0; ;)
                {
                    int l = 2 * i + 1, r = l + 1, smallest = i;
                    if (l < _id.Count && Less(l, smallest)) smallest = l;
                    if (r < _id.Count && Less(r, smallest)) smallest = r;
                    if (smallest == i) break;
                    Swap(i, smallest);
                    i = smallest;
                }
            }
        }
    }
}
