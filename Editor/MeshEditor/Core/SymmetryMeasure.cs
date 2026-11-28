using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BaviGeometry.Common;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// THE SYMMETRY TRUTH (Docs/34): how symmetric a mesh really is about a plane, measured on its
    /// surface, not on its vertex pairs. For every vertex, mirror it across the plane and find the
    /// nearest point of the mesh's surface that faces the same way; the distance is how far that
    /// part of the mesh is from being a mirror of itself.
    ///
    /// WHY THE SURFACE AND NOT THE NEAREST VERTEX. Two sides of the same shape can be triangulated
    /// differently. Then a mirrored vertex lands inside a triangle on the other side, up to about
    /// 0.58 of an edge from any vertex, although the surfaces coincide. A vertex measure calls that
    /// asymmetry; the surface measure does not (Golovinskiy, Podolak and Funkhouser 2009; Mitra,
    /// Pauly, Wand and Ceylan 2013, the integral measure). The vertex distance is kept beside it
    /// (<see cref="SymmetryReport.PointDistance"/>), because what a vertex pairing can match is
    /// exactly the difference.
    ///
    /// WHY "FACES THE SAME WAY". Clothing has layers: an inner lining a few millimetres under the
    /// outer cloth. Without the normal test, a mirrored outer vertex could land on the lining. A
    /// reflected normal stays outward on the reflected surface, so the nearest triangle whose
    /// normal is within 60 degrees of the mirrored vertex normal is the matching layer (Combès and
    /// Prima 2008 reject correspondences the same way).
    ///
    /// WHY AREA. Vertices are not spread evenly: a dense hand would outvote a sparse sleeve. Every
    /// share and percentile is weighted by the vertex's third of its triangles' area, the discrete
    /// form of the surface integral.
    ///
    /// For a reflection the measure needs one pass: the distance from the mesh to its mirror image
    /// equals the distance from the mirror image to the mesh, because a reflection is its own
    /// inverse and keeps distances and areas. So the one-sided numbers here are the two-sided ones.
    ///
    /// THE PLANE FIT (optional) asks whether the plane itself is off: robust iterative closest
    /// points with a Tukey weight, scale from the median, and a closed-form plane each step (the
    /// normal is the eigenvector of the smallest eigenvalue of the weighted cross-covariance of
    /// each point with its mirror match; Combès et al. 2008, Nagar 2021), then a damped
    /// point-to-plane refinement that can slide the plane along a sheet, kept only when it fits
    /// better (<see cref="RefineOnTangentPlanes"/>). It reports "off" only when the better fit
    /// beats what three extra degrees of freedom explain by themselves.
    ///
    /// Pure geometry: arrays in, a report out, no session. Positions are WELDED (one per point of
    /// the surface), triangles index them. Read-only on its inputs; runs its per-vertex pass on
    /// several threads, each vertex's result in its own slot, so the result does not depend on
    /// the thread count.
    /// </summary>
    internal static class SymmetryMeasure
    {
        internal sealed class Options
        {
            /// <summary>The plane's normal, as a mesh axis: 0 X, 1 Y, 2 Z.</summary>
            internal int Axis;

            /// <summary>The plane is axis = PlaneOffset.</summary>
            internal float PlaneOffset;

            /// <summary>The cosine of the largest angle between a mirrored vertex normal and the triangle it may land on.</summary>
            internal float CompatibleCos = 0.5f;

            /// <summary>The farthest a mirror image may be from the surface and still count as reached. 0: 5% of the bounds diagonal, at least eight average edges.</summary>
            internal float Cap;

            /// <summary>Also mirror each triangle's centre, so the largest distance covers the faces and not only the corners.</summary>
            internal bool FaceSamples = true;

            /// <summary>Fit the best plane and say whether the measured one is off.</summary>
            internal bool FitPlane;

            /// <summary>
            /// Optional: which group (mesh) each vertex belongs to. A vertex then mirrors only onto
            /// triangles of its own group, as the carry never crosses meshes. A triangle's group is
            /// its first corner's.
            /// </summary>
            internal int[] VertexGroup;

            /// <summary>More distances to report the share at, in the units measured, with their labels.</summary>
            internal float[] ExtraTolerances;
            internal string[] ExtraToleranceLabels;
        }

        /// <summary>Blender's exact-mirror threshold (KD_THRESH in mesh_mirror.cc), in Blender units.</summary>
        internal const float BlenderExact = 0.00002f;

        internal static SymmetryReport Measure(Vector3[] positions, int[] triangles, Options options = null)
        {
            options ??= new Options();
            int n = positions?.Length ?? 0;
            int tCount = triangles != null ? triangles.Length / 3 : 0;
            int axis = Mathf.Clamp(options.Axis, 0, 2);
            float offset = options.PlaneOffset;
            var report = new SymmetryReport
            {
                Axis = axis,
                PlaneOffset = offset,
                VertexCount = n,
                TriangleCount = tCount,
                Distance = new float[n],
                SignedDistance = new float[n],
                PointDistance = new float[n],
                Triangle = new int[n],
                Barycentric = new Vector3[n],
                Area = new float[n],
                Island = new int[n],
            };
            if (n == 0 || tCount == 0) return report;

            // ── Faces: normals and areas; vertices: area-weighted normals, a third of each face's area ──
            var faceNormal = new Vector3[tCount];
            var vertexNormal = new Vector3[n];
            float[] area = report.Area;
            double totalArea = 0;
            for (int t = 0; t < tCount; t++)
            {
                int a = triangles[3 * t], b = triangles[3 * t + 1], c = triangles[3 * t + 2];
                Vector3 cross = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
                float len = cross.magnitude;
                float faceArea = 0.5f * len;
                faceNormal[t] = len > 1e-20f ? cross / len : Vector3.zero;
                vertexNormal[a] += cross;
                vertexNormal[b] += cross;
                vertexNormal[c] += cross;
                area[a] += faceArea / 3f;
                area[b] += faceArea / 3f;
                area[c] += faceArea / 3f;
                totalArea += faceArea;
            }
            for (int v = 0; v < n; v++)
            {
                float len = vertexNormal[v].magnitude;
                vertexNormal[v] = len > 1e-20f ? vertexNormal[v] / len : Vector3.zero;
            }
            report.TotalArea = (float)totalArea;
            report.AverageEdge = AverageUniqueEdge(positions, triangles);
            var bounds = new Bounds(positions[0], Vector3.zero);
            for (int v = 1; v < n; v++) bounds.Encapsulate(positions[v]);
            report.BoundsDiagonal = bounds.size.magnitude;
            float avgEdge = report.AverageEdge > 0f ? report.AverageEdge : 1e-6f;
            float cap = options.Cap > 0f ? options.Cap : Mathf.Max(0.05f * report.BoundsDiagonal, 8f * avgEdge);
            report.Cap = cap;

            int[] group = options.VertexGroup != null && options.VertexGroup.Length >= n ? options.VertexGroup : null;
            int[] triangleGroup = null;
            if (group != null)
            {
                triangleGroup = new int[tCount];
                for (int t = 0; t < tCount; t++) triangleGroup[t] = group[triangles[3 * t]];
            }

            var tree = new BVHTree(positions, triangles);
            BuildAdjacency(n, triangles, out int[] adjStart, out int[] adjList);
            int islandCount = LabelIslands(n, triangles, report.Island);

            // ── Every vertex: its mirror image, the nearest compatible surface, the nearest vertex there ──
            float cos = options.CompatibleCos;
            Parallel.For(0, n, v =>
            {
                Vector3 image = Reflect(positions[v], axis, offset);
                Vector3 mirroredNormal = vertexNormal[v];
                mirroredNormal[axis] = -mirroredNormal[axis];
                int g = group != null ? group[v] : 0;
                BVHHit hit = tree.FindClosest(image, cap, Accept(faceNormal, triangleGroup, g, mirroredNormal, cos));
                if (!hit.Valid)
                {
                    report.Distance[v] = float.PositiveInfinity;
                    report.SignedDistance[v] = float.PositiveInfinity;
                    report.PointDistance[v] = float.PositiveInfinity;
                    report.Triangle[v] = -1;
                    return;
                }
                report.Distance[v] = hit.Distance;
                report.Triangle[v] = hit.TriangleIndex;
                report.Barycentric[v] = hit.Barycentric;
                report.SignedDistance[v] = Vector3.Dot(image - hit.ClosestPoint, faceNormal[hit.TriangleIndex]) >= 0f
                    ? hit.Distance : -hit.Distance;
                report.PointDistance[v] = NearestVertexAround(image, hit.TriangleIndex, triangles, positions, adjStart, adjList, group, g);
            });

            float hausdorff = 0f;
            for (int v = 0; v < n; v++)
                if (!float.IsInfinity(report.Distance[v]) && report.Distance[v] > hausdorff) hausdorff = report.Distance[v];
            report.LargestAtVertices = hausdorff;
            if (options.FaceSamples)
            {
                var faceDistance = new float[tCount];
                Parallel.For(0, tCount, t =>
                {
                    faceDistance[t] = -1f;
                    if (faceNormal[t].sqrMagnitude == 0f) return;
                    int a = triangles[3 * t], b = triangles[3 * t + 1], c = triangles[3 * t + 2];
                    Vector3 image = Reflect((positions[a] + positions[b] + positions[c]) / 3f, axis, offset);
                    Vector3 mirroredNormal = faceNormal[t];
                    mirroredNormal[axis] = -mirroredNormal[axis];
                    int g = triangleGroup != null ? triangleGroup[t] : 0;
                    BVHHit hit = tree.FindClosest(image, cap, Accept(faceNormal, triangleGroup, g, mirroredNormal, cos));
                    if (hit.Valid) faceDistance[t] = hit.Distance;
                });
                for (int t = 0; t < tCount; t++) if (faceDistance[t] > hausdorff) hausdorff = faceDistance[t];
            }
            report.Hausdorff = hausdorff;

            Summarise(report, avgEdge, options);
            SummariseIslands(report, islandCount, positions, avgEdge);

            if (options.FitPlane)
                FitPlane(report, positions, vertexNormal, faceNormal, triangleGroup, group, tree, bounds.center, avgEdge, cap, cos);
            return report;
        }

        /// <summary>The mirror of <paramref name="p"/> across the plane axis = offset.</summary>
        internal static Vector3 Reflect(Vector3 p, int axis, float offset)
        {
            p[axis] = 2f * offset - p[axis];
            return p;
        }

        static Func<int, bool> Accept(Vector3[] faceNormal, int[] triangleGroup, int group, Vector3 mirroredNormal, float cos)
        {
            bool anyNormal = mirroredNormal.sqrMagnitude == 0f;
            return t =>
            {
                if (triangleGroup != null && triangleGroup[t] != group) return false;
                Vector3 fn = faceNormal[t];
                return anyNormal || fn.sqrMagnitude == 0f || Vector3.Dot(mirroredNormal, fn) >= cos;
            };
        }

        static float NearestVertexAround(Vector3 image, int triangle, int[] triangles, Vector3[] positions,
            int[] adjStart, int[] adjList, int[] group, int g)
        {
            float best = float.PositiveInfinity;
            for (int k = 0; k < 3; k++)
            {
                int corner = triangles[3 * triangle + k];
                Consider(corner);
                for (int j = adjStart[corner]; j < adjStart[corner + 1]; j++) Consider(adjList[j]);
            }
            return Mathf.Sqrt(best);

            void Consider(int u)
            {
                if (group != null && group[u] != g) return;
                float sq = (positions[u] - image).sqrMagnitude;
                if (sq < best) best = sq;
            }
        }

        static void Summarise(SymmetryReport report, float avgEdge, Options options)
        {
            int n = report.VertexCount;
            float total = report.TotalArea > 0f ? report.TotalArea : 1f;

            var tolerances = new List<(float tol, string label)>
            {
                (BlenderExact, "2e-5 (Blender exact)"),
                (0.1f * avgEdge, "0.1 edge"),
                (0.25f * avgEdge, "0.25 edge"),
                (0.5f * avgEdge, "0.5 edge (pairing)"),
                (1f * avgEdge, "1 edge"),
                (2f * avgEdge, "2 edges (carry reach)"),
                (4f * avgEdge, "4 edges"),
            };
            if (options.ExtraTolerances != null)
                for (int i = 0; i < options.ExtraTolerances.Length; i++)
                    tolerances.Add((options.ExtraTolerances[i],
                        options.ExtraToleranceLabels != null && i < options.ExtraToleranceLabels.Length
                            ? options.ExtraToleranceLabels[i] : options.ExtraTolerances[i].ToString("0.#####")));
            tolerances.Sort((x, y) => x.tol.CompareTo(y.tol));
            var within = new double[tolerances.Count];

            var reached = new List<int>(n);
            double unreached = 0, tessellation = 0, sum = 0, sumSq = 0, reachedArea = 0;
            for (int v = 0; v < n; v++)
            {
                float a = report.Area[v];
                float d = report.Distance[v];
                if (float.IsInfinity(d)) { unreached += a; continue; }
                reached.Add(v);
                reachedArea += a;
                sum += a * d;
                sumSq += a * (double)d * d;
                for (int i = 0; i < tolerances.Count; i++) if (d <= tolerances[i].tol) within[i] += a;
                if (d <= 0.1f * avgEdge && report.PointDistance[v] > 0.5f * avgEdge) tessellation += a;
            }
            for (int i = 0; i < tolerances.Count; i++)
            {
                report.ShareTolerances.Add(tolerances[i].tol);
                report.ShareLabels.Add(tolerances[i].label);
                report.Shares.Add((float)(within[i] / total));
            }
            report.UnreachedShare = (float)(unreached / total);
            report.TessellationShare = (float)(tessellation / total);
            if (reachedArea > 0)
            {
                report.Mean = (float)(sum / reachedArea);
                report.Rms = (float)Math.Sqrt(sumSq / reachedArea);
            }
            reached.Sort((x, y) => report.Distance[x].CompareTo(report.Distance[y]));
            report.P50 = WeightedPercentile(reached, report.Distance, report.Area, reachedArea, 0.50);
            report.P90 = WeightedPercentile(reached, report.Distance, report.Area, reachedArea, 0.90);
            report.P95 = WeightedPercentile(reached, report.Distance, report.Area, reachedArea, 0.95);
            report.P99 = WeightedPercentile(reached, report.Distance, report.Area, reachedArea, 0.99);
        }

        /// <summary>The smallest value at which the area so far reaches <paramref name="q"/> of the whole; <paramref name="sorted"/> ascending by value.</summary>
        static float WeightedPercentile(List<int> sorted, float[] value, float[] weight, double totalWeight, double q)
        {
            if (sorted.Count == 0) return 0f;
            double target = q * totalWeight, run = 0;
            for (int i = 0; i < sorted.Count; i++)
            {
                run += weight[sorted[i]];
                if (run >= target) return value[sorted[i]];
            }
            return value[sorted[sorted.Count - 1]];
        }

        static void SummariseIslands(SymmetryReport report, int islandCount, Vector3[] positions, float avgEdge)
        {
            var members = new List<int>[islandCount];
            for (int i = 0; i < islandCount; i++) members[i] = new List<int>();
            for (int v = 0; v < report.VertexCount; v++) if (report.Island[v] >= 0) members[report.Island[v]].Add(v);
            for (int i = 0; i < islandCount; i++)
            {
                List<int> list = members[i];
                if (list.Count == 0) continue;
                double islandArea = 0, near = 0, unreached = 0, reachedArea = 0;
                Vector3 centre = Vector3.zero;
                var reached = new List<int>(list.Count);
                foreach (int v in list)
                {
                    float a = report.Area[v];
                    islandArea += a;
                    centre += positions[v] * a;
                    float d = report.Distance[v];
                    if (float.IsInfinity(d)) { unreached += a; continue; }
                    reached.Add(v);
                    reachedArea += a;
                    if (d <= 0.5f * avgEdge) near += a;
                }
                reached.Sort((x, y) => report.Distance[x].CompareTo(report.Distance[y]));
                double denominator = islandArea > 0 ? islandArea : 1;
                report.Islands.Add(new SymmetryReport.IslandResult
                {
                    Index = i,
                    VertexCount = list.Count,
                    Area = (float)islandArea,
                    ShareWithinHalfEdge = (float)(near / denominator),
                    UnreachedShare = (float)(unreached / denominator),
                    P95 = WeightedPercentile(reached, report.Distance, report.Area, reachedArea, 0.95),
                    Centre = islandArea > 0 ? centre / (float)islandArea : positions[list[0]],
                });
            }
        }

        // ── The plane fit ──

        const int FitMaxSamples = 20000;
        const int FitMaxIterations = 30;
        const float TukeyC = 4.685f;

        static void FitPlane(SymmetryReport report, Vector3[] positions, Vector3[] vertexNormal, Vector3[] faceNormal,
            int[] triangleGroup, int[] group, BVHTree tree, Vector3 centre, float avgEdge, float cap, float cos)
        {
            int n = positions.Length;
            int stride = Mathf.Max(1, Mathf.CeilToInt(n / (float)FitMaxSamples));
            var samples = new List<int>();
            for (int v = 0; v < n; v += stride) if (report.Area[v] > 0f) samples.Add(v);
            int m = samples.Count;
            if (m < 8) return;

            var axisNormal = Vector3.zero;
            axisNormal[report.Axis] = 1f;
            Vector3 normal = axisNormal;
            float planeD = report.PlaneOffset;
            var error = new float[m];
            var match = new Vector3[m];
            var valid = new bool[m];
            float truncation = 2f * avgEdge;

            double before = TruncatedResidual(positions, vertexNormal, faceNormal, triangleGroup, group, tree, samples, report.Area, normal, planeD, cap, cos, truncation, out double effective, out double medianBefore);
            int iterations = 0;
            for (; iterations < FitMaxIterations; iterations++)
            {
                Vector3 nCopy = normal;
                float dCopy = planeD;
                Parallel.For(0, m, i =>
                {
                    int v = samples[i];
                    Vector3 p = positions[v];
                    Vector3 image = p - 2f * (Vector3.Dot(nCopy, p) - dCopy) * nCopy;
                    Vector3 nv = vertexNormal[v];
                    Vector3 mirroredNormal = nv - 2f * Vector3.Dot(nCopy, nv) * nCopy;
                    int g = group != null ? group[v] : 0;
                    BVHHit hit = tree.FindClosest(image, cap, Accept(faceNormal, triangleGroup, g, mirroredNormal, cos));
                    valid[i] = hit.Valid;
                    if (!hit.Valid) return;
                    error[i] = hit.Distance;
                    match[i] = hit.ClosestPoint;
                });

                // Scale from the median of the errors (they are distances, so their own spread).
                var errs = new List<float>(m);
                for (int i = 0; i < m; i++) if (valid[i]) errs.Add(error[i]);
                if (errs.Count < 8) break;
                errs.Sort();
                float sigma = Mathf.Max(1.4826f * errs[errs.Count / 2], 0.05f * avgEdge);

                double sw = 0;
                Vector3d mid = default;
                var weights = new double[m];
                for (int i = 0; i < m; i++)
                {
                    if (!valid[i]) continue;
                    float u = error[i] / (TukeyC * sigma);
                    if (u >= 1f) continue;
                    double tukey = (1 - u * u) * (1 - u * u);
                    double w = report.Area[samples[i]] * tukey;
                    weights[i] = w;
                    sw += w;
                    mid += (Vector3d.From(positions[samples[i]]) + Vector3d.From(match[i])) * (0.5 * w);
                }
                if (sw <= 0) break;
                mid = mid * (1.0 / sw);
                var h = new double[3, 3];
                for (int i = 0; i < m; i++)
                {
                    double w = weights[i];
                    if (w == 0) continue;
                    Vector3d x = Vector3d.From(positions[samples[i]]) - mid;
                    Vector3d y = Vector3d.From(match[i]) - mid;
                    for (int r = 0; r < 3; r++)
                        for (int c = 0; c < 3; c++)
                            h[r, c] += 0.5 * w * (x[r] * y[c] + y[r] * x[c]);
                }
                Vector3 next = SmallestEigenvector(h);
                if (Vector3.Dot(next, normal) < 0f) next = -next;
                float nextD = (float)(next.x * mid.X + next.y * mid.Y + next.z * mid.Z);
                float turn = Vector3.Angle(next, normal);
                float shift = Mathf.Abs(nextD - planeD);
                normal = next;
                planeD = nextD;
                if (turn < 0.01f && shift < 0.01f * avgEdge) { iterations++; break; }
            }

            // Then on the tangent planes (RefineOnTangentPlanes): the step above cannot slide the
            // plane along a surface that faces across it. Kept only when it fits better.
            Vector3 closedNormal = normal;
            float closedD = planeD;
            int refinements = RefineOnTangentPlanes(positions, vertexNormal, faceNormal, triangleGroup, group, tree, samples,
                report.Area, avgEdge, cap, cos, ref normal, ref planeD);
            double after = TruncatedResidual(positions, vertexNormal, faceNormal, triangleGroup, group, tree, samples, report.Area, normal, planeD, cap, cos, truncation, out _, out double medianAfter);
            double afterClosed = TruncatedResidual(positions, vertexNormal, faceNormal, triangleGroup, group, tree, samples, report.Area, closedNormal, closedD, cap, cos, truncation, out _, out double medianClosed);
            if (afterClosed <= after)
            {
                normal = closedNormal;
                planeD = closedD;
                after = afterClosed;
                medianAfter = medianClosed;
            }
            else iterations += refinements;
            report.PlaneFitted = true;
            report.FittedNormal = normal;
            report.FittedOffset = planeD;
            report.FitIterations = iterations;
            report.FitAngleDegrees = Vector3.Angle(normal, axisNormal);
            // Where the fitted plane crosses the line through the mesh's centre along the axis.
            float along = normal[report.Axis];
            if (Mathf.Abs(along) > 1e-6f)
            {
                float t = (planeD - Vector3.Dot(normal, centre)) / along;
                report.FitShift = centre[report.Axis] + t - report.PlaneOffset;
            }
            report.FitResidualBefore = (float)Math.Sqrt(before);
            report.FitResidualAfter = (float)Math.Sqrt(after);
            // Three more degrees of freedom always fit a little better (Kanatani 1997); a geometric-AIC
            // style penalty of 2 x 3 x the residual says when the improvement is more than that, and a
            // visible floor keeps rounding from being reported. The constants are a design choice.
            bool significant = (before - after) * effective > 6.0 * after;
            bool visible = report.FitAngleDegrees > 0.1f || Mathf.Abs(report.FitShift) > 0.25f * avgEdge;
            // And the typical point must fit better, not only the worst: a one-sided feature (a bump,
            // a pocket) on an otherwise symmetric mesh lets a small turn meet its flank a little
            // better, which lowers the mean, while the median, set by the symmetric rest, was
            // already near zero and stays there. A plane that is really off spoils the rest too.
            bool typical = medianBefore > 0.005 * avgEdge && medianAfter < 0.75 * medianBefore;
            report.PlaneLooksOff = significant && visible && typical;
        }

        const int RefineMaxIterations = 20;

        /// <summary>
        /// The plane fit's second stage: Gauss-Newton on the point-to-plane error, damped
        /// (Levenberg-Marquardt), from the closed-form plane. Returns the iterations taken.
        ///
        /// WHY. The closed-form step matches each mirror image to its closest surface point, which
        /// lies straight across the surface from it. On a sheet whose normals all point across the
        /// plane's normal (the Offset sheet, a skirt panel), moving the plane along its own normal
        /// slides the images ALONG the surface: the closest points slide with them, and each step
        /// recovers only the share of the error that the normals' component along the plane's
        /// normal sees, about 0.07% a step there. The step then stops on its own threshold after
        /// two iterations, with the plane where it started (measured: 0.0084 mm of a 10 mm shift,
        /// SymmetryMeasureTests.Offset_TheFitFindsTheShiftedPlane_AndSaysTheMeasuredOneIsOff). The
        /// point-to-plane error (Chen and Medioni 1992) measures each image's distance to the
        /// tangent plane at its match, and a least-squares step on it moves the plane by the
        /// whole of what those normals see in one go. Damping keeps a direction no normal sees
        /// (a perfectly flat sheet) where it is.
        ///
        /// The plane n·x = d is turned by small angles a, b towards two directions u, w across n,
        /// and moved by c. The mirror image R(p) = p − 2 (n·p − d) n then moves by
        /// −2 [(u·p) n + (n·p − d) u] a, the same with w for b, and 2 n c.
        /// </summary>
        static int RefineOnTangentPlanes(Vector3[] positions, Vector3[] vertexNormal, Vector3[] faceNormal, int[] triangleGroup,
            int[] group, BVHTree tree, List<int> samples, float[] area, float avgEdge, float cap, float cos,
            ref Vector3 normal, ref float planeD)
        {
            int m = samples.Count;
            var distance = new float[m];
            var residual = new double[m];
            var matchNormal = new Vector3[m];
            var valid = new bool[m];
            int iterations = 0;
            for (; iterations < RefineMaxIterations; iterations++)
            {
                Vector3 nCopy = normal;
                float dCopy = planeD;
                Parallel.For(0, m, i =>
                {
                    int v = samples[i];
                    Vector3 p = positions[v];
                    Vector3 image = p - 2f * (Vector3.Dot(nCopy, p) - dCopy) * nCopy;
                    Vector3 nv = vertexNormal[v];
                    Vector3 mirroredNormal = nv - 2f * Vector3.Dot(nCopy, nv) * nCopy;
                    int g = group != null ? group[v] : 0;
                    BVHHit hit = tree.FindClosest(image, cap, Accept(faceNormal, triangleGroup, g, mirroredNormal, cos));
                    valid[i] = hit.Valid && faceNormal[hit.TriangleIndex].sqrMagnitude > 0f;
                    if (!valid[i]) return;
                    distance[i] = hit.Distance;
                    matchNormal[i] = faceNormal[hit.TriangleIndex];
                    residual[i] = Vector3.Dot(image - hit.ClosestPoint, matchNormal[i]);
                });

                // The same robust weights as the closed-form step: Tukey, scale from the median.
                var errs = new List<float>(m);
                for (int i = 0; i < m; i++) if (valid[i]) errs.Add(distance[i]);
                if (errs.Count < 8) break;
                errs.Sort();
                float sigma = Mathf.Max(1.4826f * errs[errs.Count / 2], 0.05f * avgEdge);

                Vector3 u = Vector3.Cross(normal, Mathf.Abs(normal.x) < 0.9f ? Vector3.right : Vector3.up).normalized;
                Vector3 w = Vector3.Cross(normal, u);
                var h = new double[3, 3];
                var gradient = new double[3];
                var j = new double[3];
                for (int i = 0; i < m; i++)
                {
                    if (!valid[i]) continue;
                    float t = distance[i] / (TukeyC * sigma);
                    if (t >= 1f) continue;
                    double weight = area[samples[i]] * (1 - t * t) * (1 - t * t);
                    Vector3 p = positions[samples[i]];
                    Vector3 fn = matchNormal[i];
                    double along = Vector3.Dot(normal, p) - planeD;
                    double fnN = Vector3.Dot(fn, normal);
                    j[0] = -2.0 * (Vector3.Dot(u, p) * fnN + along * Vector3.Dot(fn, u));
                    j[1] = -2.0 * (Vector3.Dot(w, p) * fnN + along * Vector3.Dot(fn, w));
                    j[2] = 2.0 * fnN;
                    for (int r = 0; r < 3; r++)
                    {
                        gradient[r] += weight * j[r] * residual[i];
                        for (int c = 0; c < 3; c++) h[r, c] += weight * j[r] * j[c];
                    }
                }
                double trace = h[0, 0] + h[1, 1] + h[2, 2];
                if (!(trace > 0)) break;
                for (int r = 0; r < 3; r++) h[r, r] += 1e-3 * h[r, r] + 1e-9 * trace;
                if (!Solve3(h, gradient, out double[] step)) break;
                // At most 3 degrees and two edges a step: a linear model is not trusted farther.
                double a = Clamp(-step[0], 0.05), b = Clamp(-step[1], 0.05), cShift = Clamp(-step[2], 2.0 * avgEdge);
                normal = (normal + (float)a * u + (float)b * w).normalized;
                planeD += (float)cShift;
                if (Math.Abs(a) < 1e-5 && Math.Abs(b) < 1e-5 && Math.Abs(cShift) < 1e-3 * avgEdge) { iterations++; break; }
            }
            return iterations;

            static double Clamp(double x, double limit) => Math.Max(-limit, Math.Min(limit, x));
        }

        /// <summary>Solve a 3x3 system by elimination with partial pivoting; false when it is singular.</summary>
        static bool Solve3(double[,] matrix, double[] rhs, out double[] x)
        {
            var a = (double[,])matrix.Clone();
            var b = (double[])rhs.Clone();
            x = new double[3];
            for (int col = 0; col < 3; col++)
            {
                int pivot = col;
                for (int r = col + 1; r < 3; r++) if (Math.Abs(a[r, col]) > Math.Abs(a[pivot, col])) pivot = r;
                if (Math.Abs(a[pivot, col]) < 1e-300) return false;
                if (pivot != col)
                {
                    for (int c = 0; c < 3; c++) (a[col, c], a[pivot, c]) = (a[pivot, c], a[col, c]);
                    (b[col], b[pivot]) = (b[pivot], b[col]);
                }
                for (int r = col + 1; r < 3; r++)
                {
                    double f = a[r, col] / a[col, col];
                    for (int c = col; c < 3; c++) a[r, c] -= f * a[col, c];
                    b[r] -= f * b[col];
                }
            }
            for (int r = 2; r >= 0; r--)
            {
                double s = b[r];
                for (int c = r + 1; c < 3; c++) s -= a[r, c] * x[c];
                x[r] = s / a[r, r];
            }
            return true;
        }

        /// <summary>
        /// Area-weighted mean of the squared mirror error, each capped at <paramref name="truncation"/>,
        /// the effective sample count, and the area-weighted median of the (capped) error itself.
        /// </summary>
        static double TruncatedResidual(Vector3[] positions, Vector3[] vertexNormal, Vector3[] faceNormal, int[] triangleGroup,
            int[] group, BVHTree tree, List<int> samples, float[] area, Vector3 normal, float planeD, float cap, float cos,
            float truncation, out double effective, out double median)
        {
            int m = samples.Count;
            var sq = new double[m];
            double capSq = (double)truncation * truncation;
            Parallel.For(0, m, i =>
            {
                int v = samples[i];
                Vector3 p = positions[v];
                Vector3 image = p - 2f * (Vector3.Dot(normal, p) - planeD) * normal;
                Vector3 nv = vertexNormal[v];
                Vector3 mirroredNormal = nv - 2f * Vector3.Dot(normal, nv) * normal;
                int g = group != null ? group[v] : 0;
                BVHHit hit = tree.FindClosest(image, cap, Accept(faceNormal, triangleGroup, g, mirroredNormal, cos));
                sq[i] = hit.Valid ? Math.Min((double)hit.Distance * hit.Distance, capSq) : capSq;
            });
            double sw = 0, sw2 = 0, sum = 0;
            for (int i = 0; i < m; i++)
            {
                double a = area[samples[i]];
                sw += a;
                sw2 += a * a;
                sum += a * sq[i];
            }
            effective = sw2 > 0 ? sw * sw / sw2 : 0;
            var order = new int[m];
            for (int i = 0; i < m; i++) order[i] = i;
            Array.Sort(order, (x, y) => sq[x].CompareTo(sq[y]));
            median = 0;
            double run = 0;
            for (int k = 0; k < m; k++)
            {
                run += area[samples[order[k]]];
                if (run >= 0.5 * sw) { median = Math.Sqrt(sq[order[k]]); break; }
            }
            return sw > 0 ? sum / sw : 0;
        }

        /// <summary>The unit eigenvector of the smallest eigenvalue of a symmetric 3x3 matrix (cyclic Jacobi).</summary>
        internal static Vector3 SmallestEigenvector(double[,] matrix)
        {
            var a = (double[,])matrix.Clone();
            var v = new double[3, 3] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
            for (int sweep = 0; sweep < 50; sweep++)
            {
                double off = a[0, 1] * a[0, 1] + a[0, 2] * a[0, 2] + a[1, 2] * a[1, 2];
                if (off < 1e-30) break;
                for (int p = 0; p < 2; p++)
                    for (int q = p + 1; q < 3; q++)
                    {
                        if (Math.Abs(a[p, q]) < 1e-300) continue;
                        double theta = (a[q, q] - a[p, p]) / (2 * a[p, q]);
                        double t = Math.Sign(theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                        if (theta == 0) t = 1;
                        double c = 1 / Math.Sqrt(t * t + 1), s = t * c;
                        for (int k = 0; k < 3; k++)
                        {
                            double akp = a[k, p], akq = a[k, q];
                            a[k, p] = c * akp - s * akq;
                            a[k, q] = s * akp + c * akq;
                        }
                        for (int k = 0; k < 3; k++)
                        {
                            double apk = a[p, k], aqk = a[q, k];
                            a[p, k] = c * apk - s * aqk;
                            a[q, k] = s * apk + c * aqk;
                        }
                        for (int k = 0; k < 3; k++)
                        {
                            double vkp = v[k, p], vkq = v[k, q];
                            v[k, p] = c * vkp - s * vkq;
                            v[k, q] = s * vkp + c * vkq;
                        }
                    }
            }
            int smallest = 0;
            for (int i = 1; i < 3; i++) if (a[i, i] < a[smallest, smallest]) smallest = i;
            var e = new Vector3((float)v[0, smallest], (float)v[1, smallest], (float)v[2, smallest]);
            return e.sqrMagnitude > 0f ? e.normalized : Vector3.right;
        }

        // ── Mesh helpers ──

        internal static float AverageUniqueEdge(Vector3[] positions, int[] triangles)
        {
            var seen = new HashSet<long>();
            double sum = 0;
            int count = 0;
            int n = positions.Length;
            for (int i = 0; i + 2 < triangles.Length; i += 3)
                for (int k = 0; k < 3; k++)
                {
                    int a = triangles[i + k], b = triangles[i + (k + 1) % 3];
                    if (a == b) continue;
                    long key = a < b ? (long)a * n + b : (long)b * n + a;
                    if (!seen.Add(key)) continue;
                    sum += Vector3.Distance(positions[a], positions[b]);
                    count++;
                }
            return count > 0 ? (float)(sum / count) : 0f;
        }

        static void BuildAdjacency(int n, int[] triangles, out int[] start, out int[] list)
        {
            var neighbours = new List<int>[n];
            for (int i = 0; i + 2 < triangles.Length; i += 3)
                for (int k = 0; k < 3; k++)
                {
                    int a = triangles[i + k], b = triangles[i + (k + 1) % 3];
                    if (a == b) continue;
                    (neighbours[a] ??= new List<int>(6)).Add(b);
                    (neighbours[b] ??= new List<int>(6)).Add(a);
                }
            start = new int[n + 1];
            for (int v = 0; v < n; v++) start[v + 1] = start[v] + (neighbours[v]?.Count ?? 0);
            list = new int[start[n]];
            for (int v = 0; v < n; v++)
                if (neighbours[v] != null) neighbours[v].CopyTo(list, start[v]);
        }

        /// <summary>Connected pieces of surface (joined through triangles); -1 for a vertex no triangle uses.</summary>
        static int LabelIslands(int n, int[] triangles, int[] island)
        {
            var parent = new int[n];
            for (int v = 0; v < n; v++) parent[v] = v;
            int Find(int x)
            {
                while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; }
                return x;
            }
            var used = new bool[n];
            for (int i = 0; i + 2 < triangles.Length; i += 3)
            {
                int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
                used[a] = used[b] = used[c] = true;
                int ra = Find(a), rb = Find(b), rc = Find(c);
                if (ra != rb) parent[rb] = ra;
                ra = Find(a);
                if (ra != rc) parent[rc] = ra;
            }
            var label = new Dictionary<int, int>();
            for (int v = 0; v < n; v++)
            {
                if (!used[v]) { island[v] = -1; continue; }
                int root = Find(v);
                if (!label.TryGetValue(root, out int id)) { id = label.Count; label.Add(root, id); }
                island[v] = id;
            }
            return label.Count;
        }

        /// <summary>Double-precision sums for the plane fit; Unity's Vector3 is float.</summary>
        struct Vector3d
        {
            internal double X, Y, Z;
            internal double this[int i] => i == 0 ? X : i == 1 ? Y : Z;
            internal static Vector3d From(Vector3 v) => new Vector3d { X = v.x, Y = v.y, Z = v.z };
            public static Vector3d operator +(Vector3d a, Vector3d b) => new Vector3d { X = a.X + b.X, Y = a.Y + b.Y, Z = a.Z + b.Z };
            public static Vector3d operator -(Vector3d a, Vector3d b) => new Vector3d { X = a.X - b.X, Y = a.Y - b.Y, Z = a.Z - b.Z };
            public static Vector3d operator *(Vector3d a, double s) => new Vector3d { X = a.X * s, Y = a.Y * s, Z = a.Z * s };
        }
    }
}
