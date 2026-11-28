using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// CHECK SYMMETRY (Docs/34, stage S4): the symmetry truth (<see cref="SymmetryMeasure"/>) on each
    /// mesh of an edit, about one plane of the edit's bind space, the plane the symmetry map pairs
    /// across. It answers the question a user has before trusting a mirror: how symmetric is this
    /// mesh really, where is it not, and is the plane itself off.
    ///
    /// EACH MESH ON ITS OWN. A vertex mirrors onto the surface of its own mesh only, as the pairing
    /// and the mirror never cross meshes; each mesh gets its own report and its own plane fit, so a
    /// shoe does not hide a skirt's asymmetry.
    ///
    /// THE BANDS (Symmetry ▸ Diagnostics ▸ Show Distance to the Mirror Surface) are measured in the pairing tolerance, half an average edge,
    /// the same tolerance <see cref="SymmetryMap"/> pairs by:
    ///
    /// | Band | Mirror image to the nearest surface facing the same way | What the mirror does there |
    /// |---|---|---|
    /// | Within | at most one pairing tolerance | position pairs are possible |
    /// | Near | up to four (the carry reach) | the shape is close; pairs mostly fail, mirror images still follow |
    /// | Beyond | farther | the two sides differ in shape |
    /// | No surface | none within the measure's cap | nothing over there to mirror onto |
    ///
    /// Pure: arrays in, a result out. The positions are the bind positions as they were when it ran
    /// (<see cref="IsCurrent"/> says whether an edit has finished since).
    /// </summary>
    internal sealed class SymmetryCheck
    {
        internal enum Band : byte { Within = 0, Near = 1, Beyond = 2, NoSurface = 3 }

        /// <summary>The Near band's outer edge, in pairing tolerances: the carry reach.</summary>
        internal const float NearTolerances = SymmetryMap.CarryReachTolerances;

        internal sealed class MeshResult
        {
            internal string Name;
            internal int Owner;
            internal SymmetryReport Report;
        }

        internal int Axis { get; private set; }
        internal EditableMeshData Data { get; private set; }
        internal int CommittedVersion { get; private set; }
        internal bool PlaneFitted { get; private set; }

        /// <summary>Per welded vertex: how far its mirror image lies from the nearest surface of its own mesh facing the same way (bind units); +∞ when none.</summary>
        internal float[] Distance { get; private set; }

        /// <summary>The pairing tolerance the bands are measured in (bind units).</summary>
        internal float Tolerance { get; private set; }

        internal float UnitsToMillimetres { get; private set; }
        internal readonly List<MeshResult> Meshes = new List<MeshResult>();
        internal double Milliseconds { get; private set; }

        /// <summary>Whether this result still describes <paramref name="data"/>: the same buffers, and no edit finished since.</summary>
        internal bool IsCurrent(EditableMeshData data)
            => data != null && ReferenceEquals(data, Data) && data.CommittedVersion == CommittedVersion;

        internal Band BandOf(int welded)
        {
            float d = (uint)welded < (uint)Distance.Length ? Distance[welded] : float.PositiveInfinity;
            if (float.IsInfinity(d) || float.IsNaN(d)) return Band.NoSurface;
            if (d <= Tolerance) return Band.Within;
            return d <= NearTolerances * Tolerance ? Band.Near : Band.Beyond;
        }

        /// <summary>
        /// Measure every mesh of <paramref name="data"/> about the plane through the origin normal to
        /// <paramref name="axis"/>. <paramref name="ownerNames"/> names each owner (index = owner id);
        /// <paramref name="fitPlane"/> also fits each mesh's best plane (slower: the distance view's
        /// re-measure after an edit leaves it out).
        /// </summary>
        internal static SymmetryCheck Run(EditableMeshData data, int axis, IReadOnlyList<string> ownerNames,
            float unitsToMillimetres, bool fitPlane)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            int n = data.Weld.WeldedCount;
            float avgEdge = data.AverageEdgeLength > 0f ? data.AverageEdgeLength : 0.001f;
            var check = new SymmetryCheck
            {
                Axis = Mathf.Clamp(axis, 0, 2),
                Data = data,
                CommittedVersion = data.CommittedVersion,
                PlaneFitted = fitPlane,
                Distance = new float[n],
                Tolerance = avgEdge * 0.5f,     // SymmetryMap.Build's own tolerance
                UnitsToMillimetres = unitsToMillimetres,
            };
            for (int w = 0; w < n; w++) check.Distance[w] = float.PositiveInfinity;

            // Welded triangles, each given to its first corner's mesh (a triangle never spans meshes).
            int[] split = data.Triangles;
            int[] toWelded = data.Weld.OriginalToWelded;
            int[] owners = data.WeldedOwners;
            int ownerCount = 1;
            if (owners != null) for (int w = 0; w < n; w++) ownerCount = Mathf.Max(ownerCount, owners[w] + 1);

            var local = new int[n];
            for (int o = 0; o < ownerCount; o++)
            {
                // This mesh's vertices, renumbered from 0, and its triangles.
                var positions = new List<Vector3>();
                var welded = new List<int>();
                for (int w = 0; w < n; w++)
                {
                    if (owners != null && owners[w] != o) { local[w] = -1; continue; }
                    local[w] = positions.Count;
                    positions.Add(data.WeldedPositions[w]);
                    welded.Add(w);
                }
                if (positions.Count == 0) continue;
                var triangles = new List<int>();
                for (int i = 0; i + 2 < split.Length; i += 3)
                {
                    int a = toWelded[split[i]], b = toWelded[split[i + 1]], c = toWelded[split[i + 2]];
                    if (local[a] < 0 || local[b] < 0 || local[c] < 0) continue;
                    triangles.Add(local[a]); triangles.Add(local[b]); triangles.Add(local[c]);
                }
                if (triangles.Count == 0) continue;

                SymmetryReport report = SymmetryMeasure.Measure(positions.ToArray(), triangles.ToArray(), new SymmetryMeasure.Options
                {
                    Axis = check.Axis,
                    FitPlane = fitPlane,
                    FaceSamples = fitPlane,     // the face samples only feed the report's largest distance
                });
                for (int k = 0; k < welded.Count; k++) check.Distance[welded[k]] = report.Distance[k];
                string name = ownerNames != null && o < ownerNames.Count && !string.IsNullOrEmpty(ownerNames[o]) ? ownerNames[o] : "Mesh " + o;
                check.Meshes.Add(new MeshResult { Name = name, Owner = o, Report = report });
            }
            check.Milliseconds = clock.Elapsed.TotalMilliseconds;
            return check;
        }

        /// <summary>Area shares of each band over the meshes measured.</summary>
        internal void BandShares(out float within, out float near, out float beyond, out float none)
        {
            double a0 = 0, a1 = 0, a2 = 0, a3 = 0;
            foreach (MeshResult mesh in Meshes)
            {
                SymmetryReport r = mesh.Report;
                for (int k = 0; k < r.Distance.Length; k++)
                {
                    float d = r.Distance[k], area = r.Area[k];
                    if (float.IsInfinity(d) || float.IsNaN(d)) a3 += area;
                    else if (d <= Tolerance) a0 += area;
                    else if (d <= NearTolerances * Tolerance) a1 += area;
                    else a2 += area;
                }
            }
            double total = a0 + a1 + a2 + a3;
            if (total <= 0) { within = near = beyond = none = 0f; return; }
            within = (float)(a0 / total); near = (float)(a1 / total); beyond = (float)(a2 / total); none = (float)(a3 / total);
        }

        /// <summary>The Console's and the run log's lines: the bands over every mesh, then each mesh's report.</summary>
        internal string Describe()
        {
            var c = CultureInfo.InvariantCulture;
            string Pct(float v) => (v * 100f).ToString("0.##", c) + "%";
            BandShares(out float within, out float near, out float beyond, out float none);
            var sb = new StringBuilder();
            sb.Append("[Mesh Editor] Check Symmetry, plane ").Append("XYZ"[Axis]).Append(" = 0 of the bind pose: ")
              .Append(Meshes.Count).Append(Meshes.Count == 1 ? " mesh" : " meshes").Append(", ")
              .Append(Milliseconds.ToString("0", c)).Append(" ms.").AppendLine();
            sb.Append("  Share of area whose mirror image lies within the pairing tolerance (half an average edge, ")
              .Append((Tolerance * UnitsToMillimetres).ToString("0.###", c)).Append(" mm): ").Append(Pct(within))
              .Append("; within four of them: ").Append(Pct(near)).Append("; farther: ").Append(Pct(beyond))
              .Append("; no surface facing the same way: ").Append(Pct(none)).Append('.').AppendLine();
            foreach (MeshResult mesh in Meshes) sb.Append(mesh.Report.Describe(mesh.Name, UnitsToMillimetres));
            return sb.ToString();
        }
    }
}
