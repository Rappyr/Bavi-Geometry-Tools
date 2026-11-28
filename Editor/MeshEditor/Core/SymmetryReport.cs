using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// WHAT <see cref="SymmetryMeasure"/> FOUND for one mesh about one plane (Docs/34): per vertex,
    /// how far its mirror image lies from the nearest surface that faces the same way; per mesh,
    /// the area-weighted shares and percentiles of that distance; per island, the same; and, when
    /// asked, the plane that fits the mesh best and whether it differs from the plane measured.
    ///
    /// Every length is in the units of the positions measured (mesh units at the bind pose). Every
    /// share is a share of surface AREA, not of vertices, so a dense region does not outvote a
    /// sparse one.
    /// </summary>
    internal sealed class SymmetryReport
    {
        // ── Inputs as measured ──
        internal int Axis;
        internal float PlaneOffset;
        internal int VertexCount;
        internal int TriangleCount;
        internal float AverageEdge;
        internal float BoundsDiagonal;
        internal float Cap;
        internal float TotalArea;

        // ── Per vertex (welded index) ──

        /// <summary>Distance from the vertex's mirror image to the nearest compatible surface; +∞ when none within <see cref="Cap"/>.</summary>
        internal float[] Distance;

        /// <summary>
        /// <see cref="Distance"/> with a sign: positive when the mirror image lies outside the
        /// surface it lands on (this side stands out further than the other), negative inside.
        /// </summary>
        internal float[] SignedDistance;

        /// <summary>
        /// Distance from the mirror image to the nearest VERTEX near where it lands: what a
        /// vertex-to-vertex pairing sees. Larger than <see cref="Distance"/> where the two sides
        /// are the same shape but triangulated differently.
        /// </summary>
        internal float[] PointDistance;

        /// <summary>The triangle the mirror image lands on, -1 when none; and where on it.</summary>
        internal int[] Triangle;
        internal Vector3[] Barycentric;

        /// <summary>A third of the area of every triangle around the vertex.</summary>
        internal float[] Area;

        /// <summary>The connected piece of surface (island) each vertex belongs to.</summary>
        internal int[] Island;

        // ── The whole mesh ──

        /// <summary>The distances the shares are taken at, ascending, with their labels.</summary>
        internal readonly List<float> ShareTolerances = new List<float>();
        internal readonly List<string> ShareLabels = new List<string>();

        /// <summary>Share of area whose mirror image lies within each tolerance of the surface.</summary>
        internal readonly List<float> Shares = new List<float>();

        internal float P50, P90, P95, P99;
        internal float Rms;
        internal float Mean;

        /// <summary>The largest distance over the vertices and the triangle centres that reached a surface.</summary>
        internal float Hausdorff;

        /// <summary>
        /// The largest distance over the vertices alone. Beside <see cref="Hausdorff"/>, because a
        /// triangle whose mirror twin is wound the other way finds no surface facing its way nearby,
        /// and its centre can then read far more than any vertex (the S1 harness: 109 mm against
        /// 8.9 mm on one skirt).
        /// </summary>
        internal float LargestAtVertices;

        /// <summary>Share of area whose mirror image found no compatible surface within <see cref="Cap"/>.</summary>
        internal float UnreachedShare;

        /// <summary>
        /// Share of area that is the same shape on both sides but triangulated differently: the
        /// mirror image is on the surface (within 0.1 average edges) but more than half an average
        /// edge from any vertex. A vertex pairing misses these; a surface measure does not.
        /// </summary>
        internal float TessellationShare;

        internal readonly List<IslandResult> Islands = new List<IslandResult>();

        // ── The plane fit (when asked) ──
        internal bool PlaneFitted;
        internal Vector3 FittedNormal;
        internal float FittedOffset;
        internal float FitAngleDegrees;
        /// <summary>How far the fitted plane is from the measured one, along the measured plane's normal, at the mesh's centre.</summary>
        internal float FitShift;
        internal float FitResidualBefore, FitResidualAfter;
        internal int FitIterations;
        /// <summary>True only when the fitted plane is better by more than its extra freedom explains, and visibly different.</summary>
        internal bool PlaneLooksOff;

        internal sealed class IslandResult
        {
            internal int Index;
            internal int VertexCount;
            internal float Area;
            /// <summary>Share of the island's area within half an average edge.</summary>
            internal float ShareWithinHalfEdge;
            internal float UnreachedShare;
            internal float P95;
            /// <summary>The island's centre, in the units measured.</summary>
            internal Vector3 Centre;
        }

        /// <summary>The share at the first tolerance not smaller than <paramref name="tolerance"/>, or -1.</summary>
        internal float ShareAt(float tolerance)
        {
            for (int i = 0; i < ShareTolerances.Count; i++)
                if (ShareTolerances[i] >= tolerance * 0.999f) return Shares[i];
            return -1f;
        }

        /// <summary>Plain lines for the Console, the run log and the harness report.</summary>
        internal string Describe(string name, float unitsToMillimetres = 1000f)
        {
            var c = CultureInfo.InvariantCulture;
            string Mm(float v) => float.IsInfinity(v) ? "none" : (v * unitsToMillimetres).ToString("0.###", c) + " mm";
            string Edges(float v) => AverageEdge > 0f && !float.IsInfinity(v) ? (v / AverageEdge).ToString("0.##", c) + " edges" : "-";
            string Pct(float v) => (v * 100f).ToString("0.##", c) + "%";
            var sb = new StringBuilder();
            sb.Append(name).Append(": ").Append(VertexCount).Append(" vertices, ").Append(TriangleCount)
              .Append(" triangles, average edge ").Append(Mm(AverageEdge)).Append(", plane ")
              .Append("XYZ"[Axis]).Append(" = ").Append(PlaneOffset.ToString("0.#####", c)).AppendLine();
            sb.Append("  Mirror image to surface: P50 ").Append(Mm(P50)).Append(", P90 ").Append(Mm(P90))
              .Append(", P95 ").Append(Mm(P95)).Append(" (").Append(Edges(P95)).Append("), P99 ").Append(Mm(P99))
              .Append(", RMS ").Append(Mm(Rms)).Append(", largest ").Append(Mm(LargestAtVertices)).Append(" at a vertex, ")
              .Append(Mm(Hausdorff)).Append(" with the triangle centers").AppendLine();
            sb.Append("  Share of area within:");
            for (int i = 0; i < Shares.Count; i++)
                sb.Append(i == 0 ? " " : ", ").Append(ShareLabels[i]).Append(' ').Append(Pct(Shares[i]));
            sb.AppendLine();
            sb.Append("  No surface within ").Append(Mm(Cap)).Append(": ").Append(Pct(UnreachedShare))
              .Append(". Same shape, other triangles: ").Append(Pct(TessellationShare)).AppendLine();
            int oneSided = 0;
            foreach (IslandResult island in Islands) if (island.ShareWithinHalfEdge < 0.5f) oneSided++;
            sb.Append("  Islands: ").Append(Islands.Count).Append(", of which ").Append(oneSided)
              .Append(" mostly without a mirror (under half their area within half an edge)").AppendLine();
            if (PlaneFitted)
            {
                sb.Append("  Best plane: ").Append(FitAngleDegrees.ToString("0.###", c)).Append("° from the measured one, shifted ")
                  .Append(Mm(FitShift)).Append(" (").Append(Edges(Mathf.Abs(FitShift))).Append("); residual ")
                  .Append(Mm(FitResidualBefore)).Append(" -> ").Append(Mm(FitResidualAfter)).Append(". ")
                  .Append(PlaneLooksOff ? "The measured plane looks off." : "The measured plane fits.").AppendLine();
            }
            return sb.ToString();
        }
    }
}
