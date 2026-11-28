using BaviGeometry.Common;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    public class MeshIsland
    {
        public HashSet<int> VertexIndices;
        public int MatchedCount;
        public int TotalCount;
        public float MatchCoverage;
    }

    public static class IslandDetection
    {
        public static List<MeshIsland> DetectIslands(int[] triangles, int vertexCount, bool[] isMatched)
        {
            var adjacency = new List<int>[vertexCount];
            for (int i = 0; i < vertexCount; i++)
                adjacency[i] = new List<int>();

            int triCount = triangles.Length / 3;
            for (int t = 0; t < triCount; t++)
            {
                int i0 = triangles[t * 3];
                int i1 = triangles[t * 3 + 1];
                int i2 = triangles[t * 3 + 2];
                AddEdge(adjacency, i0, i1);
                AddEdge(adjacency, i0, i2);
                AddEdge(adjacency, i1, i2);
            }

            var visited = new bool[vertexCount];
            var islands = new List<MeshIsland>();

            for (int start = 0; start < vertexCount; start++)
            {
                if (visited[start]) continue;

                var island = new HashSet<int>();
                var queue = new Queue<int>();
                queue.Enqueue(start);
                visited[start] = true;

                while (queue.Count > 0)
                {
                    int v = queue.Dequeue();
                    island.Add(v);

                    foreach (int neighbor in adjacency[v])
                    {
                        if (!visited[neighbor])
                        {
                            visited[neighbor] = true;
                            queue.Enqueue(neighbor);
                        }
                    }
                }

                int matched = 0;
                foreach (int idx in island)
                    if (isMatched[idx]) matched++;

                islands.Add(new MeshIsland
                {
                    VertexIndices = island,
                    MatchedCount = matched,
                    TotalCount = island.Count,
                    MatchCoverage = island.Count > 0 ? (float)matched / island.Count : 0f
                });
            }

            return islands;
        }

        private static void AddEdge(List<int>[] adj, int a, int b)
        {
            if (!adj[a].Contains(b)) adj[a].Add(b);
            if (!adj[b].Contains(a)) adj[b].Add(a);
        }

        public static bool HasPoorlyMatchedIslands(
            List<MeshIsland> islands, float coverageThreshold = 0.1f)
        {
            foreach (var island in islands)
                if (island.TotalCount > 3 && island.MatchCoverage < coverageThreshold)
                    return true;
            return false;
        }

        public static void ApplyNearestDisplacementToIslands(
            List<MeshIsland> islands,
            Vector3[] targetVertices,
            Vector3[] fullDisplacements,
            bool[] isMatched,
            float coverageThreshold = 0.1f)
        {
            foreach (var island in islands)
            {
                if (island.MatchCoverage >= coverageThreshold || island.TotalCount <= 3)
                    continue;

                Vector3 centroid = Vector3.zero;
                foreach (int idx in island.VertexIndices)
                    centroid += targetVertices[idx];
                centroid /= island.TotalCount;

                float bestDist = float.MaxValue;
                int bestIdx = -1;
                for (int i = 0; i < targetVertices.Length; i++)
                {
                    if (!isMatched[i]) continue;
                    float d = Vector3.SqrMagnitude(targetVertices[i] - centroid);
                    if (d < bestDist) { bestDist = d; bestIdx = i; }
                }

                if (bestIdx < 0) continue;

                Vector3 disp = fullDisplacements[bestIdx];
                foreach (int idx in island.VertexIndices)
                    if (!isMatched[idx])
                        fullDisplacements[idx] = disp;
            }
        }
    }
}
