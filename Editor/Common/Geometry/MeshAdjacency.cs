using BaviGeometry.Common;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    public class MeshAdjacency
    {
        public readonly int VertexCount;
        public readonly int[][] Neighbors;

        public MeshAdjacency(int[] triangles, int vertexCount)
        {
            VertexCount = vertexCount;
            var adj = new List<int>[vertexCount];
            for (int i = 0; i < vertexCount; i++)
                adj[i] = new List<int>(6);

            int triCount = triangles.Length / 3;
            for (int t = 0; t < triCount; t++)
            {
                int i0 = triangles[t * 3];
                int i1 = triangles[t * 3 + 1];
                int i2 = triangles[t * 3 + 2];
                AddEdge(adj, i0, i1);
                AddEdge(adj, i0, i2);
                AddEdge(adj, i1, i2);
            }

            Neighbors = new int[vertexCount][];
            for (int i = 0; i < vertexCount; i++)
                Neighbors[i] = adj[i].ToArray();
        }

        private static void AddEdge(List<int>[] adj, int a, int b)
        {
            if (!adj[a].Contains(b)) adj[a].Add(b);
            if (!adj[b].Contains(a)) adj[b].Add(a);
        }
    }
}
