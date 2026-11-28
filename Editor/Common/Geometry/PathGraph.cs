using System;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE GRAPH A SHORTEST PATH WALKS (<see cref="ShortestPath"/>; Docs/27, B). Nodes are the select
    /// mode's elements (vertices, edges or faces), each with a position (a vertex's, an edge's middle,
    /// a face's centre). A link joins two nodes one step apart; it is stored once per direction, as
    /// an ENTRY, so each direction can carry its own crease (the edge stepped along, or onto).
    ///
    /// | Member | Holds |
    /// |---|---|
    /// | <see cref="EntryStart"/> | Per node, where its entries begin (one past the last node: the count) |
    /// | <see cref="EntrySource"/>, <see cref="EntryTarget"/> | Each entry's two ends |
    /// | <see cref="EntryLength"/> | The distance between the ends' positions |
    /// | <see cref="EntryCrease"/> | 1 − cos of the face angle the step crosses, 0 for flat (the research's 1 − n·n) |
    ///
    /// Build with <see cref="Builder"/>; immutable once built.
    /// </summary>
    public sealed class PathGraph
    {
        public int NodeCount { get; }
        public Vector3[] Positions { get; }
        public int[] EntryStart { get; }
        public int[] EntrySource { get; }
        public int[] EntryTarget { get; }
        public float[] EntryLength { get; }
        public float[] EntryCrease { get; }

        PathGraph(int nodeCount, Vector3[] positions, int[] start, int[] source, int[] target, float[] length, float[] crease)
        {
            NodeCount = nodeCount;
            Positions = positions;
            EntryStart = start;
            EntrySource = source;
            EntryTarget = target;
            EntryLength = length;
            EntryCrease = crease;
        }

        /// <summary>Gathers links, each once; <see cref="Build"/> lays them out by node.</summary>
        public sealed class Builder
        {
            readonly int _nodeCount;
            readonly Vector3[] _positions;
            readonly HashSet<long> _seen = new HashSet<long>();
            readonly List<int> _from = new List<int>(), _to = new List<int>();
            readonly List<float> _crease = new List<float>();

            /// <param name="positions">Each node's position; not copied.</param>
            public Builder(int nodeCount, Vector3[] positions)
            {
                _nodeCount = nodeCount;
                _positions = positions ?? throw new ArgumentNullException(nameof(positions));
            }

            /// <summary>Join <paramref name="a"/> and <paramref name="b"/>, unless they are one node or already joined.</summary>
            /// <param name="creaseToB">The crease of the step from a to b.</param>
            /// <param name="creaseToA">The crease of the step from b to a.</param>
            public void Link(int a, int b, float creaseToB = 0f, float creaseToA = 0f)
            {
                if (a == b) return;
                long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                if (!_seen.Add(key)) return;
                _from.Add(a); _to.Add(b); _crease.Add(creaseToB);
                _from.Add(b); _to.Add(a); _crease.Add(creaseToA);
            }

            public PathGraph Build()
            {
                int entries = _from.Count;
                var start = new int[_nodeCount + 1];
                foreach (int a in _from) start[a + 1]++;
                for (int n = 0; n < _nodeCount; n++) start[n + 1] += start[n];
                var fill = (int[])start.Clone();
                var source = new int[entries];
                var target = new int[entries];
                var length = new float[entries];
                var crease = new float[entries];
                for (int i = 0; i < entries; i++)
                {
                    int k = fill[_from[i]]++;
                    source[k] = _from[i];
                    target[k] = _to[i];
                    length[k] = Vector3.Distance(_positions[_from[i]], _positions[_to[i]]);
                    crease[k] = _crease[i];
                }
                return new PathGraph(_nodeCount, _positions, start, source, target, length, crease);
            }
        }
    }
}
