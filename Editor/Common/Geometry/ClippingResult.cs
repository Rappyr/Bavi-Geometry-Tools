using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// What a clipping check found on one clothing mesh (2.0.107, Docs/38), per welded vertex: inside the body or not,
    /// how deep, and whether it was already inside with the shape at 0; the inside vertices joined into areas over the
    /// mesh's edges, largest first.
    /// </summary>
    public sealed class ClippingResult
    {
        /// <summary>One clipping area: its welded vertices, centre, radius and deepest point.</summary>
        public struct Area
        {
            public int[] Vertices;
            public Vector3 Centre;
            public float Radius;
            public float Depth;
        }

        /// <summary>Why a vertex inside the body does not count (<see cref="ClippingFilters"/>): <see cref="LeftOutStill"/> or <see cref="LeftOutFront"/>.</summary>
        public const byte LeftOutNone = 0, LeftOutStill = 1, LeftOutFront = 2, LeftOutHidden = 3;

        public bool[] Inside;
        /// <summary>How far inside, in metres (0 where outside), for the vertices that count.</summary>
        public float[] Depth;
        /// <summary>Per vertex: inside the body but left out by a filter, and by which (null when no filter was on).</summary>
        public byte[] LeftOut;
        /// <summary>How many vertices each filter left out.</summary>
        public int LeftOutStillCount, LeftOutFrontCount, LeftOutHiddenCount;
        /// <summary>Every vertex's signed distance to the body (below zero: inside); only when <see cref="ClippingFilters.KeepSigned"/>.</summary>
        public float[] Signed;
        /// <summary>Inside with the shape at 0 (null until checked): a fitting problem, not the shape's.</summary>
        public bool[] InsideAtZero;
        public List<Area> Areas = new List<Area>();
        public int InsideCount;
        public float Deepest;
        /// <summary>How long the check took, in milliseconds.</summary>
        public double Milliseconds;

        /// <summary>A vertex counts: inside, and not only there already at 0 when those are left out.</summary>
        public bool Counts(int vertex, bool includeAtZero) =>
            Inside[vertex] && (includeAtZero || InsideAtZero == null || !InsideAtZero[vertex]);

        /// <summary>Why <paramref name="vertex"/> is inside the body but not counted (<see cref="LeftOutNone"/> when it is not left out).</summary>
        public byte LeftOutOf(int vertex) => LeftOut != null && vertex >= 0 && vertex < LeftOut.Length ? LeftOut[vertex] : LeftOutNone;

        /// <summary>
        /// The same vertices counted with nothing inside (2026-11-18, Weight Transfer's Check Clipping: a mesh the pose moved as one
        /// piece with the body around it, with Leave Out Clipping of the Matching Pose on: nothing went deeper).
        /// </summary>
        public static ClippingResult None(int vertexCount) =>
            new ClippingResult { Inside = new bool[vertexCount], Depth = new float[vertexCount] };
    }
}
