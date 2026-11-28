using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.WeightTransfer
{
    /// <summary>
    /// WEIGHT TRANSFER EXPERIMENTS (2.1.0, seventeenth round; the owner: "experiment and see how we can generate smoother, more
    /// accurate weights ... Don't commit to anything. Simply have an experimental feature that you toggle on or off"). Each
    /// runs only behind its own switch. Surface Projection only. Measured by <c>WeightTransferExperimentBenchmark</c>; page 06,
    /// "Experimental". Since the twentieth round (page 44, built) the tear check (on, 5×), the normal check (off, 60°) and the
    /// fill smoothing are core settings (Matching ▸ Surface Projection; Weight smoothing); soft anchors and the four-bone limit
    /// have no row in the window (they changed nothing measured) and stay here for an outfit that shows the need.
    ///
    /// | Experiment | Does | From |
    /// |---|---|---|
    /// | <see cref="NormalCheck"/> | A vertex matched to a body point whose surface faces another way (more than the angle, either side) is filled in instead | Robust Skin Weights Transfer via Weight Inpainting (Abdrashitov et al. 2023): distance and normal angle, 35° |
    /// | <see cref="TearCheck"/> | Where two neighbouring vertices land on body points far apart (the match tears), both and their neighbours are filled in | The match is discontinuous there, so its weights jump |
    /// | <see cref="SoftLambda"/> | A match counts fully to half the anchor distance and fades to none at it | No hard seam where matched turns to filled |
    /// | <see cref="SmoothFilled"/> | The filled-in vertices and a band round them (within the anchor distance of one, along the mesh) smoothed, 10 × 0.2 | The paper's optional smoothing of the inpainted region |
    /// | <see cref="ContinuousCut"/> | Before the four-bone limit, the first dropped bone's weight is taken off the kept ones, so a bone reaches 0 where it is dropped | No crease where the 4th and 5th bones change places |
    /// </summary>
    internal static class WeightExperiments
    {
        /// <summary>Area-weighted vertex normals (not normalised to unit length where a vertex has no area).</summary>
        static Vector3[] VertexNormals(Vector3[] positions, int count, int[] tris)
        {
            var n = new Vector3[count];
            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                int a = tris[t], b = tris[t + 1], c = tris[t + 2];
                if (a >= count || b >= count || c >= count) continue;
                Vector3 face = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
                n[a] += face;
                n[b] += face;
                n[c] += face;
            }
            // Divided by the length (2.1.0, page 45): Unity's .normalized gives zero below 1e-5, so a one-ring under 5 mm²
            // had no normal and kept its match whatever it faced.
            for (int i = 0; i < count; i++)
            {
                float m = n[i].magnitude;
                n[i] = m > 1e-30f ? n[i] / m : Vector3.zero;
            }
            return n;
        }

        /// <summary>
        /// The normal check: each matched vertex (λ &gt; 0) whose normal and its body point's normal (the closest face's
        /// vertex normals by the barycentrics) differ by more than <paramref name="degrees"/>, either way round (so a lining
        /// facing the body passes), is filled in (λ = 0). Returns how many were.
        /// </summary>
        internal static int NormalCheck(double[] lambdas, Vector3[] targetPos, int[] targetTris, Vector3[] sourcePos, int[] sourceTris,
            int[] faces, double[] bary, float degrees)
        {
            Vector3[] nt = VertexNormals(targetPos, targetPos.Length, targetTris);
            Vector3[] ns = VertexNormals(sourcePos, sourcePos.Length, sourceTris);
            float cos = Mathf.Cos(Mathf.Clamp(degrees, 1f, 89f) * Mathf.Deg2Rad);
            int dropped = 0;
            for (int i = 0; i < lambdas.Length && i < targetPos.Length; i++)
            {
                if (lambdas[i] <= 0.0 || nt[i] == Vector3.zero) continue;
                int f = faces[i];
                if (f < 0 || f * 3 + 2 >= sourceTris.Length) continue;
                Vector3 n = (float)bary[i * 3] * ns[sourceTris[f * 3]] + (float)bary[i * 3 + 1] * ns[sourceTris[f * 3 + 1]]
                            + (float)bary[i * 3 + 2] * ns[sourceTris[f * 3 + 2]];
                float length = n.magnitude;
                if (!(length > 1e-30f)) continue;
                if (Mathf.Abs(Vector3.Dot(nt[i], n / length)) >= cos) continue;
                lambdas[i] = 0.0;
                dropped++;
            }
            return dropped;
        }

        /// <summary>
        /// The tear check: for each edge of the target, how much farther apart its two vertices' body points are than the
        /// vertices themselves; past <paramref name="stretch"/> both ends, and the ring round them, are filled in (λ = 0).
        /// Returns how many were.
        /// </summary>
        internal static int TearCheck(double[] lambdas, Vector3[] targetPos, int[] targetTris, Vector3[] sourcePos, int[] sourceTris,
            int[] faces, double[] bary, float stretch)
        {
            int n = targetPos.Length;
            var closest = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                int f = faces[i];
                if (f < 0 || f * 3 + 2 >= sourceTris.Length) { closest[i] = targetPos[i]; continue; }
                closest[i] = (float)bary[i * 3] * sourcePos[sourceTris[f * 3]] + (float)bary[i * 3 + 1] * sourcePos[sourceTris[f * 3 + 1]]
                             + (float)bary[i * 3 + 2] * sourcePos[sourceTris[f * 3 + 2]];
            }
            var torn = new bool[n];
            var neighbours = Neighbours(n, targetTris);
            for (int i = 0; i < n; i++)
                foreach (int j in neighbours[i])
                {
                    if (j < i) continue;
                    float along = Vector3.Distance(targetPos[i], targetPos[j]);
                    if (Vector3.Distance(closest[i], closest[j]) > stretch * Mathf.Max(along, 1e-6f)) torn[i] = torn[j] = true;
                }
            var grown = (bool[])torn.Clone();
            for (int i = 0; i < n; i++) if (torn[i]) foreach (int j in neighbours[i]) grown[j] = true;
            int dropped = 0;
            for (int i = 0; i < n && i < lambdas.Length; i++)
                if (grown[i] && lambdas[i] > 0.0) { lambdas[i] = 0.0; dropped++; }
            return dropped;
        }

        /// <summary>
        /// Soft anchors: a match within half the anchor distance counts fully; from there it fades to none at the anchor
        /// distance, as the cube of a smoothstep (the native solve weighs λ a hundredfold, so a small λ still holds).
        /// </summary>
        internal static double SoftLambda(double sqrDist, double anchorSq)
        {
            if (sqrDist > anchorSq || anchorSq <= 0.0) return 0.0;
            double a = System.Math.Sqrt(anchorSq), d = System.Math.Sqrt(sqrDist);
            double x = System.Math.Min(1.0, System.Math.Max(0.0, (a - d) / (0.5 * a)));
            double s = x * x * (3.0 - 2.0 * x);
            double l = s * s * s;
            return l < 1e-4 ? 0.0 : l;
        }

        /// <summary>
        /// Smoothing of the filled-in vertices (λ = 0, not masked out, not a loose part) and of every vertex within
        /// <paramref name="reach"/> of one along the mesh: <paramref name="passes"/> × (1 − α) w + α · the neighbours' average,
        /// in place (each vertex sees its neighbours' newest weights). The weights stay summed to what they were. Returns
        /// how many vertices it smoothed.
        /// </summary>
        internal static int SmoothFilled(float[] weights, int boneCount, Vector3[] positions, int[] tris, double[] lambdas,
            bool[] looseParts, bool[] maskedOut, float reach, int passes = 10, float alpha = 0.2f)
        {
            int n = positions.Length;
            var neighbours = Neighbours(n, tris);
            // A band: from each filled-in vertex, along the mesh, to the vertices within the reach of it.
            var seedOf = new int[n];
            for (int i = 0; i < n; i++) seedOf[i] = -1;
            var queue = new Queue<int>();
            for (int i = 0; i < n && i < lambdas.Length; i++)
            {
                if (lambdas[i] > 0.0 || (looseParts != null && looseParts[i]) || (maskedOut != null && maskedOut[i])) continue;
                seedOf[i] = i;
                queue.Enqueue(i);
            }
            if (queue.Count == 0) return 0;
            float reachSq = reach * reach;
            while (queue.Count > 0)
            {
                int v = queue.Dequeue();
                Vector3 seed = positions[seedOf[v]];
                foreach (int j in neighbours[v])
                {
                    if (seedOf[j] >= 0 || (maskedOut != null && maskedOut[j]) || (looseParts != null && looseParts[j])) continue;
                    if ((positions[j] - seed).sqrMagnitude >= reachSq) continue;
                    seedOf[j] = seedOf[v];
                    queue.Enqueue(j);
                }
            }
            var band = new List<int>();
            for (int i = 0; i < n; i++) if (seedOf[i] >= 0 && neighbours[i].Count > 0) band.Add(i);
            var avg = new float[boneCount];
            for (int pass = 0; pass < passes; pass++)
                foreach (int v in band)
                {
                    System.Array.Clear(avg, 0, boneCount);
                    foreach (int j in neighbours[v])
                    {
                        int oj = j * boneCount;
                        for (int b = 0; b < boneCount; b++) avg[b] += weights[oj + b];
                    }
                    float inv = 1f / neighbours[v].Count;
                    int ov = v * boneCount;
                    for (int b = 0; b < boneCount; b++) weights[ov + b] = (1f - alpha) * weights[ov + b] + alpha * avg[b] * inv;
                }
            return band.Count;
        }

        /// <summary>
        /// The four-bone limit made continuous, on the final weights (one row of <paramref name="boneCount"/> per vertex of the
        /// mesh): with k slots left after the preserved bones (4 less those with weight), the (k+1)-th largest other weight is
        /// taken off the k largest and the rest set to 0, then they are scaled to what the preserved bones leave. Kept
        /// vertices (<paramref name="locked"/>) are not touched. Returns how many vertices changed.
        /// </summary>
        internal static int ContinuousCut(float[] weights, int vertexCount, int boneCount, HashSet<int> preserved, bool[] locked,
            float minWeight = 0.001f)
        {
            int changed = 0;
            var order = new List<int>(16);
            for (int v = 0; v < vertexCount; v++)
            {
                if (locked != null && v < locked.Length && locked[v]) continue;
                int o = v * boneCount;
                int slots = 4;
                float preservedSum = 0f;
                order.Clear();
                for (int b = 0; b < boneCount; b++)
                {
                    float w = weights[o + b];
                    if (w < minWeight) continue;
                    if (preserved != null && preserved.Contains(b)) { slots--; preservedSum += w; }
                    else order.Add(b);
                }
                slots = Mathf.Max(0, slots);
                if (order.Count <= slots) continue;
                order.Sort((a, b) => weights[o + b].CompareTo(weights[o + a]));
                float cut = weights[o + order[slots]];
                float kept = 0f;
                for (int i = 0; i < slots; i++) kept += Mathf.Max(0f, weights[o + order[i]] - cut);
                // Bones tied at the cut: nothing would be left; the vertex keeps today's cut (the writer's).
                if (kept <= 1e-8f) continue;
                float k = Mathf.Max(0f, 1f - preservedSum) / kept;
                for (int i = 0; i < order.Count; i++)
                {
                    int b = order[i];
                    weights[o + b] = i < slots ? Mathf.Max(0f, weights[o + b] - cut) * k : 0f;
                }
                changed++;
            }
            return changed;
        }

        static List<int>[] Neighbours(int n, int[] tris)
        {
            var list = new List<int>[n];
            for (int i = 0; i < n; i++) list[i] = new List<int>(6);
            for (int t = 0; t + 2 < tris.Length; t += 3)
                for (int k = 0; k < 3; k++)
                {
                    int a = tris[t + k], b = tris[t + (k + 1) % 3];
                    if (a == b || a >= n || b >= n) continue;
                    if (!list[a].Contains(b)) list[a].Add(b);
                    if (!list[b].Contains(a)) list[b].Add(a);
                }
            return list;
        }
    }
}
