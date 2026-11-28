using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.SimpleTransfer
{
    /// <summary>
    /// One mesh as the matcher sees it: the arrays read once from a <see cref="Mesh"/> (split
    /// space, bind pose) plus what is derived from them. Never changes after it is built.
    /// </summary>
    /// <remarks>
    /// Derived data:
    /// <list type="bullet">
    ///   <item><b>Points</b>: split vertices with exactly the same position (seams, hard edges).</item>
    ///   <item><b>Winding</b>: the turning direction of a vertex's UV triangles. A mirrored copy
    ///   or a solidified inner skin turns the other way, even with identical UVs.</item>
    ///   <item><b>Pieces</b>: triangles joined where they share a point with the same UV and turn
    ///   the same way. A piece is a UV island, split where a mirrored half meets its original.</item>
    /// </list>
    /// </remarks>
    public sealed class MatchMesh
    {
        public readonly string Name;
        public readonly Vector3[] PositionsSplit;
        public readonly Vector3[] NormalsSplit;
        public readonly Vector2[] Uvs;
        public readonly bool HasUvs;
        public readonly int[] Triangles;

        public readonly Vector3 Centre;
        /// <summary>Length of the bounding box diagonal. Distances are reported relative to it.</summary>
        public readonly float Size;

        public readonly int[] PointOf;
        public readonly int[][] PointVertices;
        public readonly int[][] PointNeighbours;

        /// <summary>+1 or -1 when all of a vertex's UV triangles turn one way, 0 when mixed or unused.</summary>
        public readonly sbyte[] Winding;

        public readonly int[] PieceOf;
        public readonly int[] TrianglePiece;
        public readonly int[][] PieceVertices;
        public readonly Vector3[] PieceCentres;

        public int VertexCount => PositionsSplit.Length;
        public int PointCount => PointVertices.Length;
        public int PieceCount => PieceVertices.Length;
        public int TriangleCount => Triangles.Length / 3;

        /// <summary>Reads positions, normals, UV channel 0 and all submesh triangles.</summary>
        public static MatchMesh FromMesh(Mesh mesh)
        {
            var uvs = new List<Vector2>();
            mesh.GetUVs(0, uvs);
            return new MatchMesh(mesh.name, mesh.vertices, mesh.normals, uvs.ToArray(), mesh.triangles);
        }

        public MatchMesh(string name, Vector3[] positionsSplit, Vector3[] normalsSplit, Vector2[] uvs, int[] triangles)
        {
            Name = name ?? "";
            PositionsSplit = positionsSplit ?? new Vector3[0];
            int n = PositionsSplit.Length;
            NormalsSplit = normalsSplit != null && normalsSplit.Length == n ? normalsSplit : new Vector3[n];
            HasUvs = uvs != null && uvs.Length == n && n > 0;
            Uvs = HasUvs ? uvs : new Vector2[n];
            Triangles = triangles ?? new int[0];

            if (n > 0)
            {
                var bounds = new Bounds(PositionsSplit[0], Vector3.zero);
                for (int i = 1; i < n; i++) bounds.Encapsulate(PositionsSplit[i]);
                Centre = bounds.center;
                Size = Mathf.Max(bounds.size.magnitude, 1e-6f);
            }
            else Size = 1f;

            BuildPoints(out PointOf, out PointVertices);
            PointNeighbours = BuildPointNeighbours();
            BuildWindingAndPieces(out Winding, out PieceOf, out TrianglePiece, out PieceVertices);
            PieceCentres = new Vector3[PieceVertices.Length];
            for (int p = 0; p < PieceVertices.Length; p++)
            {
                Vector3 sum = Vector3.zero;
                foreach (int v in PieceVertices[p]) sum += PositionsSplit[v];
                PieceCentres[p] = PieceVertices[p].Length > 0 ? sum / PieceVertices[p].Length : Vector3.zero;
            }
        }

        void BuildPoints(out int[] pointOf, out int[][] pointVertices)
        {
            int n = PositionsSplit.Length;
            pointOf = new int[n];
            var map = new Dictionary<Vector3, int>(n);
            var members = new List<List<int>>();
            for (int i = 0; i < n; i++)
            {
                Vector3 p = PositionsSplit[i];
                // Adding zero turns -0 into +0, so both land in one bucket.
                var key = new Vector3(p.x + 0f, p.y + 0f, p.z + 0f);
                if (!map.TryGetValue(key, out int point))
                {
                    point = members.Count;
                    map[key] = point;
                    members.Add(new List<int>(2));
                }
                pointOf[i] = point;
                members[point].Add(i);
            }
            pointVertices = new int[members.Count][];
            for (int i = 0; i < members.Count; i++) pointVertices[i] = members[i].ToArray();
        }

        int[][] BuildPointNeighbours()
        {
            var sets = new HashSet<int>[PointVertices.Length];
            for (int i = 0; i < sets.Length; i++) sets[i] = new HashSet<int>();
            for (int t = 0; t < Triangles.Length; t += 3)
                for (int k = 0; k < 3; k++)
                {
                    int a = PointOf[Triangles[t + k]], b = PointOf[Triangles[t + (k + 1) % 3]];
                    if (a == b) continue;
                    sets[a].Add(b);
                    sets[b].Add(a);
                }
            var result = new int[sets.Length][];
            for (int i = 0; i < sets.Length; i++)
            {
                result[i] = new int[sets[i].Count];
                sets[i].CopyTo(result[i]);
            }
            return result;
        }

        /// <summary>
        /// A UV triangle wider than this (in UV units, more than the whole sheet) is broken or
        /// thrown aside, and says nothing reliable about its turn.
        /// </summary>
        const float LargestTurnSpan = 1.5f;

        internal static sbyte UvTurn(Vector2 a, Vector2 b, Vector2 c)
        {
            float area = (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
            if (Mathf.Abs(area) < 1e-12f) return 0;
            Vector2 lo = Vector2.Min(a, Vector2.Min(b, c)), hi = Vector2.Max(a, Vector2.Max(b, c));
            if ((hi - lo).magnitude > LargestTurnSpan) return 0;
            return (sbyte)(area > 0f ? 1 : -1);
        }

        void BuildWindingAndPieces(out sbyte[] winding, out int[] pieceOf, out int[] trianglePiece, out int[][] pieceVertices)
        {
            int n = PositionsSplit.Length, triCount = Triangles.Length / 3;
            var turn = new sbyte[triCount];
            var positive = new int[n];
            var negative = new int[n];
            for (int t = 0; t < triCount; t++)
            {
                int a = Triangles[t * 3], b = Triangles[t * 3 + 1], c = Triangles[t * 3 + 2];
                turn[t] = HasUvs ? UvTurn(Uvs[a], Uvs[b], Uvs[c]) : (sbyte)0;
                if (turn[t] == 0) continue;
                for (int k = 0; k < 3; k++)
                {
                    int v = Triangles[t * 3 + k];
                    if (turn[t] > 0) positive[v]++; else negative[v]++;
                }
            }
            // A clear majority decides, so one damaged triangle does not hide a vertex's side;
            // a fold where a mirrored half meets its original has both turns and stays mixed.
            winding = new sbyte[n];
            for (int v = 0; v < n; v++)
                winding[v] = (sbyte)(positive[v] > 2 * negative[v] ? 1 : negative[v] > 2 * positive[v] ? -1 : 0);

            // Join triangles that share a point with the same UV and turn the same way.
            // Flat (zero-area) UV triangles join whichever neighbour they touch first.
            var parent = new int[triCount];
            for (int t = 0; t < triCount; t++) parent[t] = t;
            var keys = new Dictionary<(int, long, long, sbyte), int>(triCount);
            for (int pass = 0; pass < 2; pass++)
                for (int t = 0; t < triCount; t++)
                {
                    bool flat = turn[t] == 0;
                    if (flat != (pass == 1)) continue;
                    for (int k = 0; k < 3; k++)
                    {
                        int v = Triangles[t * 3 + k];
                        long u = (long)System.Math.Round(Uvs[v].x * 1e6), w = (long)System.Math.Round(Uvs[v].y * 1e6);
                        if (!flat)
                        {
                            var key = (PointOf[v], u, w, turn[t]);
                            if (keys.TryGetValue(key, out int other)) Union(parent, t, other); else keys[key] = t;
                        }
                        else if (keys.TryGetValue((PointOf[v], u, w, (sbyte)1), out int up)) Union(parent, t, up);
                        else if (keys.TryGetValue((PointOf[v], u, w, (sbyte)-1), out int down)) Union(parent, t, down);
                        else
                        {
                            // Flat triangles with no turning neighbour still join each other.
                            var flatKey = (PointOf[v], u, w, (sbyte)0);
                            if (keys.TryGetValue(flatKey, out int other)) Union(parent, t, other); else keys[flatKey] = t;
                        }
                    }
                }

            var label = new Dictionary<int, int>();
            trianglePiece = new int[triCount];
            for (int t = 0; t < triCount; t++)
            {
                int root = Find(parent, t);
                if (!label.TryGetValue(root, out int id)) { id = label.Count; label[root] = id; }
                trianglePiece[t] = id;
            }
            int pieces = label.Count;
            pieceOf = new int[n];
            for (int v = 0; v < n; v++) pieceOf[v] = -1;
            for (int t = 0; t < triCount; t++)
                for (int k = 0; k < 3; k++)
                {
                    int v = Triangles[t * 3 + k];
                    if (pieceOf[v] < 0 && (winding[v] == 0 || turn[t] == 0 || winding[v] == turn[t]))
                        pieceOf[v] = trianglePiece[t];
                }
            // Vertices no triangle uses each get a piece of their own.
            for (int v = 0; v < n; v++) if (pieceOf[v] < 0) pieceOf[v] = pieces++;

            var lists = new List<int>[pieces];
            for (int p = 0; p < pieces; p++) lists[p] = new List<int>();
            for (int v = 0; v < n; v++) lists[pieceOf[v]].Add(v);
            pieceVertices = new int[pieces][];
            for (int p = 0; p < pieces; p++) pieceVertices[p] = lists[p].ToArray();
        }

        static int Find(int[] parent, int x)
        {
            while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; }
            return x;
        }

        static void Union(int[] parent, int a, int b)
        {
            a = Find(parent, a); b = Find(parent, b);
            if (a != b) parent[a] = b;
        }
    }
}
