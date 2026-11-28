using System;
using System.Collections.Generic;
using BaviGeometry.Common;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// THE SESSION'S FACES (Docs/25): what face mode selects and what a face fill draws. A face is
    /// a polygon of the source file where the mesh's polygons are known (<see cref="PolygonData"/>),
    /// otherwise a triangle. A triangle that matched no polygon is a face of its own.
    ///
    /// | Id range | Faces |
    /// |---|---|
    /// | 0 to <see cref="PolygonFaceCount"/> - 1 | The polygons, mesh by mesh: mesh o's polygon p is OwnerPolygonOffsets[o] + p |
    /// | <see cref="PolygonFaceCount"/> and up | One face per triangle that has no polygon, in triangle order |
    ///
    /// DIAGONALS. Building the faces marks every edge that lies inside one polygon with
    /// <see cref="SurfaceTopology.EdgeDiagonal"/>: a triangle side is a polygon side when its two
    /// corners are neighbours round the polygon, and an edge is a diagonal when none of its sides
    /// is one. Corner slots decide it, not positions, so a quad with two corners at one point
    /// keeps its real sides. Edge ids do not move.
    ///
    /// Built once per session, after the topology. A polygon Unity dropped every triangle of keeps
    /// its id and owns no triangle.
    /// </summary>
    public sealed class SessionFaces
    {
        readonly int[] _faceOfTriangle;
        readonly int[] _faceTriangleStart;
        readonly int[] _faceTriangles;
        readonly int[] _ownerPolygonOffsets;
        readonly PolygonData[] _ownerPolygons;

        public int FaceCount => _faceTriangleStart.Length - 1;
        public int PolygonFaceCount { get; }
        public int TriangleCount => _faceOfTriangle.Length;

        /// <summary>True when at least one mesh of the session has its polygons.</summary>
        public bool HasPolygons => PolygonFaceCount > 0;

        /// <summary>How many edges are marked as diagonals.</summary>
        public int DiagonalCount { get; }

        public int FaceOfTriangle(int triangle) => _faceOfTriangle[triangle];
        public int FaceTriangleStart(int face) => _faceTriangleStart[face];
        public int FaceTriangleEnd(int face) => _faceTriangleStart[face + 1];
        public int FaceTriangleAt(int index) => _faceTriangles[index];
        public int FaceTriangleCount(int face) => _faceTriangleStart[face + 1] - _faceTriangleStart[face];

        /// <summary>Mesh <paramref name="owner"/>'s polygons, or null when they are not known.</summary>
        public PolygonData OwnerPolygons(int owner) => _ownerPolygons[owner];

        /// <summary>The face id of mesh <paramref name="owner"/>'s polygon 0.</summary>
        public int OwnerPolygonOffset(int owner) => _ownerPolygonOffsets[owner];

        /// <summary>Is <paramref name="face"/> a polygon of a file (rather than a lone triangle)?</summary>
        public bool IsPolygon(int face) => face < PolygonFaceCount;

        SessionFaces(int[] faceOfTriangle, int[] faceTriangleStart, int[] faceTriangles, int[] ownerPolygonOffsets,
            PolygonData[] ownerPolygons, int polygonFaceCount, int diagonalCount)
        {
            _faceOfTriangle = faceOfTriangle;
            _faceTriangleStart = faceTriangleStart;
            _faceTriangles = faceTriangles;
            _ownerPolygonOffsets = ownerPolygonOffsets;
            _ownerPolygons = ownerPolygons;
            PolygonFaceCount = polygonFaceCount;
            DiagonalCount = diagonalCount;
        }

        /// <summary>
        /// The faces of a session whose meshes have <paramref name="ownerPolygons"/> (one entry per
        /// mesh, null where unknown) over <paramref name="topology"/>, whose mesh o owns the triangles
        /// from <paramref name="ownerTriangleOffsets"/>[o]. Marks the diagonals in the topology.
        /// </summary>
        public static SessionFaces Build(SurfaceTopology topology, IReadOnlyList<PolygonData> ownerPolygons, int[] ownerTriangleOffsets)
        {
            if (topology == null) throw new ArgumentNullException(nameof(topology));
            int owners = ownerTriangleOffsets.Length - 1;
            if (ownerPolygons == null || ownerPolygons.Count != owners)
                throw new ArgumentException("One entry per mesh, null where its polygons are not known.", nameof(ownerPolygons));
            int triangles = topology.TriangleCount;
            if (ownerTriangleOffsets[owners] != triangles)
                throw new ArgumentException("The meshes' triangles do not cover the topology's.", nameof(ownerTriangleOffsets));

            var polygons = new PolygonData[owners];
            var polygonOffsets = new int[owners + 1];
            for (int o = 0; o < owners; o++)
            {
                PolygonData data = ownerPolygons[o];
                int ownerTriangles = ownerTriangleOffsets[o + 1] - ownerTriangleOffsets[o];
                if (data != null && data.TriangleCount != ownerTriangles)
                    throw new ArgumentException($"Mesh {o}'s polygons cover {data.TriangleCount} triangles; it has {ownerTriangles}.", nameof(ownerPolygons));
                polygons[o] = data;
                polygonOffsets[o + 1] = polygonOffsets[o] + (data?.PolygonCount ?? 0);
            }
            int polygonFaces = polygonOffsets[owners];

            // Face of every triangle: its polygon's face id, or a new face of its own.
            var faceOf = new int[triangles];
            int faces = polygonFaces;
            for (int o = 0; o < owners; o++)
            {
                PolygonData data = polygons[o];
                for (int t = ownerTriangleOffsets[o]; t < ownerTriangleOffsets[o + 1]; t++)
                {
                    int p = data != null ? data.TrianglePolygon[t - ownerTriangleOffsets[o]] : -1;
                    faceOf[t] = p >= 0 ? polygonOffsets[o] + p : faces++;
                }
            }

            // The faces' triangles, as one list sliced per face.
            var start = new int[faces + 1];
            for (int t = 0; t < triangles; t++) start[faceOf[t] + 1]++;
            for (int f = 0; f < faces; f++) start[f + 1] += start[f];
            var fill = new int[faces];
            var list = new int[triangles];
            for (int t = 0; t < triangles; t++)
            {
                int f = faceOf[t];
                list[start[f] + fill[f]++] = t;
            }

            int diagonals = MarkDiagonals(topology, polygons, ownerTriangleOffsets);
            return new SessionFaces(faceOf, start, list, polygonOffsets, polygons, polygonFaces, diagonals);
        }

        static int MarkDiagonals(SurfaceTopology topology, PolygonData[] polygons, int[] ownerTriangleOffsets)
        {
            int edges = topology.EdgeCount;
            for (int e = 0; e < edges; e++) topology.SetDiagonal(e, false);
            // 1: a polygon side runs along the edge; 2: only diagonal sides do.
            var state = new byte[edges];
            int[] cornerEdge = topology.CornerEdge;
            for (int o = 0; o < polygons.Length; o++)
            {
                PolygonData data = polygons[o];
                int first = ownerTriangleOffsets[o], end = ownerTriangleOffsets[o + 1];
                for (int t = first; t < end; t++)
                {
                    int local = t - first;
                    int p = data != null ? data.TrianglePolygon[local] : -1;
                    for (int k = 0; k < 3; k++)
                    {
                        int e = cornerEdge[t * 3 + k];
                        if (e < 0) continue;
                        bool side = true;
                        if (p >= 0)
                        {
                            int n = data.PolygonSize(p);
                            int a = data.CornerSlot[local * 3 + k], b = data.CornerSlot[local * 3 + (k + 1) % 3];
                            side = (b - a + n) % n == 1 || (a - b + n) % n == 1;
                        }
                        if (side) state[e] = 1;
                        else if (state[e] == 0) state[e] = 2;
                    }
                }
            }
            int count = 0;
            for (int e = 0; e < edges; e++)
                if (state[e] == 2) { topology.SetDiagonal(e, true); count++; }
            return count;
        }
    }
}
