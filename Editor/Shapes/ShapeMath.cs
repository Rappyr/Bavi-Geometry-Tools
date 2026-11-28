using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEngine;

namespace BaviGeometry.Shapes
{
    /// <summary>Mirror direction in document space (X axis).</summary>
    public enum ShapeMirrorDirection
    {
        LeftToRight,
        RightToLeft,
        BothSides
    }

    /// <summary>
    /// One shape's worth of per-vertex deltas (split space). Arrays are non-null; "no data"
    /// is a zero-filled array, matching what the Unity blendshape API expects.
    /// </summary>
    public readonly struct DeltaSet
    {
        public readonly Vector3[] DV;
        public readonly Vector3[] DN;
        public readonly Vector3[] DT;

        public DeltaSet(Vector3[] dv, Vector3[] dn, Vector3[] dt)
        {
            DV = dv;
            DN = dn;
            DT = dt;
        }

        public static DeltaSet Zero(int vertexCount)
            => new DeltaSet(new Vector3[vertexCount], new Vector3[vertexCount], new Vector3[vertexCount]);

        public static DeltaSet FromFrame(ShapeFrame frame, int vertexCount)
        {
            if (frame == null) return Zero(vertexCount);
            return new DeltaSet(
                frame.DeltaVertices ?? new Vector3[vertexCount],
                frame.DeltaNormalsOrZero(vertexCount),
                frame.DeltaTangentsOrZero(vertexCount));
        }

        public ShapeFrame ToFrame(float weight = 100f) => new ShapeFrame(weight, DV, DN, DT);

        public bool HasDisplacement(float sqrEpsilon = 1e-10f) => !ShapeFrame.IsZero(DV, sqrEpsilon);
    }

    /// <summary>Result of <see cref="ShapeMath.ApplyToBasis"/>.</summary>
    public readonly struct ApplyToBasisResult
    {
        /// <summary>basis + δ, freshly allocated.</summary>
        public readonly Vector3[] NewBasisPositions;
        /// <summary>basisNormals + δn, or null when the input had no usable normals.</summary>
        public readonly Vector3[] NewBasisNormals;
        /// <summary>The exact inverse frame (-δ) that undoes the application at weight 100.</summary>
        public readonly DeltaSet Inverse;

        public ApplyToBasisResult(Vector3[] newPositions, Vector3[] newNormals, DeltaSet inverse)
        {
            NewBasisPositions = newPositions;
            NewBasisNormals = newNormals;
            Inverse = inverse;
        }
    }

    /// <summary>
    /// Pure blendshape math: every operation maps delta arrays plus basis positions to new
    /// delta arrays. No Unity <see cref="Mesh"/> reads, no session awareness. The caller
    /// (normally <see cref="ShapeCommands"/>) is responsible for sourcing inputs from the
    /// right reference frame.
    /// </summary>
    public static class ShapeMath
    {
        // ──────────────────────────────────────────────────
        // Mirror
        // ──────────────────────────────────────────────────

        /// <summary>
        /// Mirror a shape's deltas across the X axis. LeftToRight / RightToLeft auto-detect
        /// which side of the axis holds the source data (by accumulated squared magnitude
        /// over <paramref name="baseVerts"/>) and mirror onto the opposite side; the two
        /// directions exist so callers can pick the output name. Centre vertices
        /// (|x| ≤ tolerance) have their X component zeroed so the centerline stays on the
        /// symmetry plane. BothSides averages own + mirrored-partner contributions.
        /// </summary>
        public static DeltaSet Mirror(
            Vector3[] dv, Vector3[] dn, Vector3[] dt,
            Vector3[] baseVerts, float tolerance, ShapeMirrorDirection direction)
        {
            int vertCount = baseVerts.Length;
            int[] mirrorMap = BuildVertexMirrorMap(baseVerts, tolerance);

            bool sourceIsPositiveX = true;
            if (direction != ShapeMirrorDirection.BothSides)
            {
                float magPosX = 0f, magNegX = 0f;
                for (int i = 0; i < vertCount; i++)
                {
                    float x = baseVerts[i].x;
                    if (x > tolerance) magPosX += dv[i].sqrMagnitude;
                    else if (x < -tolerance) magNegX += dv[i].sqrMagnitude;
                }
                sourceIsPositiveX = magPosX >= magNegX;
            }

            var resultVerts = new Vector3[vertCount];
            var resultNorms = new Vector3[vertCount];
            var resultTans = new Vector3[vertCount];

            for (int i = 0; i < vertCount; i++)
            {
                int mirror = mirrorMap[i];
                float x = baseVerts[i].x;

                if (mirror == i)
                {
                    bool isMirrorAxisX = direction == ShapeMirrorDirection.LeftToRight
                                      || direction == ShapeMirrorDirection.RightToLeft;
                    if (isMirrorAxisX)
                    {
                        resultVerts[i] = new Vector3(0f, dv[i].y, dv[i].z);
                        resultNorms[i] = new Vector3(0f, dn[i].y, dn[i].z);
                        resultTans[i] = new Vector3(0f, dt[i].y, dt[i].z);
                    }
                    else
                    {
                        resultVerts[i] = dv[i];
                        resultNorms[i] = dn[i];
                        resultTans[i] = dt[i];
                    }
                    continue;
                }

                switch (direction)
                {
                    case ShapeMirrorDirection.LeftToRight:
                    case ShapeMirrorDirection.RightToLeft:
                    {
                        bool isSourceSide = sourceIsPositiveX ? (x > tolerance) : (x < -tolerance);
                        if (isSourceSide)
                        {
                            resultVerts[i] = dv[i];
                            resultNorms[i] = dn[i];
                            resultTans[i] = dt[i];
                        }
                        else if (mirror >= 0)
                        {
                            resultVerts[i] = new Vector3(-dv[mirror].x, dv[mirror].y, dv[mirror].z);
                            resultNorms[i] = new Vector3(-dn[mirror].x, dn[mirror].y, dn[mirror].z);
                            resultTans[i] = new Vector3(-dt[mirror].x, dt[mirror].y, dt[mirror].z);
                        }
                        else
                        {
                            resultVerts[i] = dv[i];
                            resultNorms[i] = dn[i];
                            resultTans[i] = dt[i];
                        }
                        break;
                    }

                    case ShapeMirrorDirection.BothSides:
                        if (mirror >= 0)
                        {
                            resultVerts[i] = CombineSymmetric(dv[i], MirrorX(dv[mirror]));
                            resultNorms[i] = CombineSymmetric(dn[i], MirrorX(dn[mirror]));
                            resultTans[i] = CombineSymmetric(dt[i], MirrorX(dt[mirror]));
                        }
                        else
                        {
                            resultVerts[i] = dv[i];
                            resultNorms[i] = dn[i];
                            resultTans[i] = dt[i];
                        }
                        break;
                }
            }

            return new DeltaSet(resultVerts, resultNorms, resultTans);
        }

        public static DeltaSet Mirror(DeltaSet source, Vector3[] baseVerts, float tolerance, ShapeMirrorDirection direction)
            => Mirror(source.DV, source.DN, source.DT, baseVerts, tolerance, direction);

        static Vector3 MirrorX(Vector3 v) => new Vector3(-v.x, v.y, v.z);

        // Average when both sides carry data, otherwise take whichever has more.
        static Vector3 CombineSymmetric(Vector3 own, Vector3 partnerMirrored)
        {
            float ownMag = own.sqrMagnitude;
            float partMag = partnerMirrored.sqrMagnitude;
            if (ownMag > 1e-10f && partMag > 1e-10f)
                return (own + partnerMirrored) * 0.5f;
            return ownMag > partMag ? own : partnerMirrored;
        }

        // ──────────────────────────────────────────────────
        // Merge L + R
        // ──────────────────────────────────────────────────

        /// <summary>
        /// Merge two shapes (typically L/R variants) into one symmetric shape. Which input
        /// owns +X is decided by accumulated delta magnitude over <paramref name="baseVerts"/>;
        /// each vertex takes the delta from the shape owning its side, with smooth blending
        /// inside the <paramref name="centerFalloff"/> band around x = 0.
        /// </summary>
        public static DeltaSet MergeLR(
            Vector3[] dvA, Vector3[] dnA, Vector3[] dtA,
            Vector3[] dvB, Vector3[] dnB, Vector3[] dtB,
            Vector3[] baseVerts, float centerFalloff)
        {
            int vertCount = baseVerts.Length;

            float magPosA = 0f, magPosB = 0f;
            for (int i = 0; i < vertCount; i++)
            {
                float x = baseVerts[i].x;
                if (x > centerFalloff)
                {
                    magPosA += dvA[i].sqrMagnitude;
                    magPosB += dvB[i].sqrMagnitude;
                }
            }

            Vector3[] dvLeft, dnLeft, dtLeft, dvRight, dnRight, dtRight;
            if (magPosA >= magPosB)
            {
                dvLeft = dvA; dnLeft = dnA; dtLeft = dtA;
                dvRight = dvB; dnRight = dnB; dtRight = dtB;
            }
            else
            {
                dvLeft = dvB; dnLeft = dnB; dtLeft = dtB;
                dvRight = dvA; dnRight = dnA; dtRight = dtA;
            }

            var mergedV = new Vector3[vertCount];
            var mergedN = new Vector3[vertCount];
            var mergedT = new Vector3[vertCount];

            float invFalloff = centerFalloff > 0f ? 1f / centerFalloff : 0f;

            for (int i = 0; i < vertCount; i++)
            {
                float x = baseVerts[i].x;

                if (centerFalloff > 0f && Mathf.Abs(x) <= centerFalloff)
                {
                    float t = x * invFalloff;
                    float leftWeight = (t + 1f) * 0.5f;
                    float rightWeight = 1f - leftWeight;
                    mergedV[i] = dvLeft[i] * leftWeight + dvRight[i] * rightWeight;
                    mergedN[i] = dnLeft[i] * leftWeight + dnRight[i] * rightWeight;
                    mergedT[i] = dtLeft[i] * leftWeight + dtRight[i] * rightWeight;
                }
                else if (x > 0f)
                {
                    mergedV[i] = dvLeft[i];
                    mergedN[i] = dnLeft[i];
                    mergedT[i] = dtLeft[i];
                }
                else
                {
                    mergedV[i] = dvRight[i];
                    mergedN[i] = dnRight[i];
                    mergedT[i] = dtRight[i];
                }
            }

            return new DeltaSet(mergedV, mergedN, mergedT);
        }

        public static DeltaSet MergeLR(DeltaSet a, DeltaSet b, Vector3[] baseVerts, float centerFalloff)
            => MergeLR(a.DV, a.DN, a.DT, b.DV, b.DN, b.DT, baseVerts, centerFalloff);

        // ──────────────────────────────────────────────────
        // Split L + R
        // ──────────────────────────────────────────────────

        /// <summary>
        /// Split one shape into Left and Right halves. Left is +X unless <paramref name="leftSign"/>
        /// is negative (an avatar whose left is −X in the mesh, the usual Unity import: see
        /// AvatarLeftSide). With zero falloff the split is a hard partition at x = 0, x = 0 going
        /// to the −X half whichever it is named, as Merge L+R takes it from there (so a split
        /// merges back exactly; before 2.0.60 it went to the +X half and the merge lost it); with falloff the weights cross-fade linearly inside the band. The
        /// two halves always sum exactly to the source.
        /// </summary>
        public static (DeltaSet left, DeltaSet right) SplitLR(
            Vector3[] dv, Vector3[] dn, Vector3[] dt,
            Vector3[] baseVerts, float centerFalloff, float leftSign = 1f)
        {
            int vertCount = baseVerts.Length;

            var dvL = new Vector3[vertCount]; var dnL = new Vector3[vertCount]; var dtL = new Vector3[vertCount];
            var dvR = new Vector3[vertCount]; var dnR = new Vector3[vertCount]; var dtR = new Vector3[vertCount];

            float sign = leftSign < 0f ? -1f : 1f;
            for (int i = 0; i < vertCount; i++)
            {
                float x = baseVerts[i].x * sign;
                float lWeight;

                if (centerFalloff <= 0f)
                    lWeight = (baseVerts[i].x > 0f) == (sign > 0f) ? 1f : 0f;
                else
                    lWeight = Mathf.Clamp01((x + centerFalloff) / (2f * centerFalloff));

                float rWeight = 1f - lWeight;

                dvL[i] = dv[i] * lWeight;
                dnL[i] = dn[i] * lWeight;
                dtL[i] = dt[i] * lWeight;

                dvR[i] = dv[i] * rWeight;
                dnR[i] = dn[i] * rWeight;
                dtR[i] = dt[i] * rWeight;
            }

            return (new DeltaSet(dvL, dnL, dtL), new DeltaSet(dvR, dnR, dtR));
        }

        public static (DeltaSet left, DeltaSet right) SplitLR(DeltaSet source, Vector3[] baseVerts, float centerFalloff, float leftSign = 1f)
            => SplitLR(source.DV, source.DN, source.DT, baseVerts, centerFalloff, leftSign);

        // ──────────────────────────────────────────────────
        // Apply to basis
        // ──────────────────────────────────────────────────

        /// <summary>
        /// Fold a shape's deltas into the basis at 100% weight. The inputs must share one
        /// reference frame: <paramref name="basisPositions"/> is the basis and
        /// <paramref name="dv"/> is measured against it, never a display buffer. Returns fresh
        /// arrays; inputs are not mutated. Normals are folded only when
        /// <paramref name="basisNormals"/> matches the vertex count.
        /// </summary>
        public static ApplyToBasisResult ApplyToBasis(
            Vector3[] basisPositions, Vector3[] basisNormals,
            Vector3[] dv, Vector3[] dn, Vector3[] dt)
        {
            int vertCount = basisPositions.Length;

            var newVerts = new Vector3[vertCount];
            for (int i = 0; i < vertCount; i++)
                newVerts[i] = basisPositions[i] + dv[i];

            Vector3[] newNorms = null;
            if (basisNormals != null && basisNormals.Length == vertCount)
            {
                newNorms = new Vector3[vertCount];
                for (int i = 0; i < vertCount; i++)
                    newNorms[i] = basisNormals[i] + dn[i];
            }

            var invVerts = new Vector3[vertCount];
            var invNorms = new Vector3[vertCount];
            var invTans = new Vector3[vertCount];
            for (int i = 0; i < vertCount; i++)
            {
                invVerts[i] = -dv[i];
                invNorms[i] = -dn[i];
                invTans[i] = -dt[i];
            }

            return new ApplyToBasisResult(newVerts, newNorms, new DeltaSet(invVerts, invNorms, invTans));
        }

        // ──────────────────────────────────────────────────
        // Mix
        // ──────────────────────────────────────────────────

        /// <summary>
        /// Accumulate scaled shape deltas: result = Σ contribution.deltas × scale.
        /// Scale is the normalized weight (slider weight / 100).
        /// </summary>
        public static DeltaSet Mix(IReadOnlyList<(DeltaSet deltas, float scale)> contributions, int vertexCount)
        {
            var combined = DeltaSet.Zero(vertexCount);

            for (int c = 0; c < contributions.Count; c++)
            {
                (DeltaSet deltas, float scale) = contributions[c];
                for (int i = 0; i < vertexCount; i++)
                {
                    combined.DV[i] += deltas.DV[i] * scale;
                    combined.DN[i] += deltas.DN[i] * scale;
                    combined.DT[i] += deltas.DT[i] * scale;
                }
            }

            return combined;
        }

        /// <summary>Multiply every delta by a per-split-vertex mask in place.</summary>
        public static void ApplyMask(DeltaSet deltas, float[] maskSplit)
        {
            if (maskSplit == null) return;
            int n = Mathf.Min(maskSplit.Length, deltas.DV.Length);
            for (int i = 0; i < n; i++)
            {
                float m = maskSplit[i];
                deltas.DV[i] *= m;
                deltas.DN[i] *= m;
                deltas.DT[i] *= m;
            }
        }

        // ──────────────────────────────────────────────────
        // Vertex mirror map (split-vertex meshes)
        // ──────────────────────────────────────────────────

        /// <summary>
        /// Build a per-split-vertex mirror map across the X axis via spatial hashing.
        /// mirrorMap[i] = partner index, i itself for centre vertices (|x| ≤ tolerance),
        /// or -1 when unmatched.
        /// </summary>
        public static int[] BuildVertexMirrorMap(Vector3[] vertices, float tolerance)
        {
            int count = vertices.Length;
            int[] map = new int[count];
            for (int i = 0; i < count; i++) map[i] = -1;

            float tolSq = tolerance * tolerance;
            float cellSize = Mathf.Max(tolerance * 2f, 0.002f);
            float invCell = 1f / cellSize;

            var buckets = new Dictionary<long, List<int>>(count, new LongKeyComparer());
            for (int i = 0; i < count; i++)
            {
                Vector3 p = vertices[i];
                long key = HashCell(
                    Mathf.FloorToInt(p.x * invCell),
                    Mathf.FloorToInt(p.y * invCell),
                    Mathf.FloorToInt(p.z * invCell));
                if (!buckets.TryGetValue(key, out var list))
                {
                    list = new List<int>();
                    buckets[key] = list;
                }
                list.Add(i);
            }

            for (int i = 0; i < count; i++)
            {
                if (map[i] >= 0) continue;

                Vector3 p = vertices[i];

                if (Mathf.Abs(p.x) <= tolerance)
                {
                    map[i] = i;
                    continue;
                }

                Vector3 mirrored = new Vector3(-p.x, p.y, p.z);
                int mx = Mathf.FloorToInt(mirrored.x * invCell);
                int my = Mathf.FloorToInt(mirrored.y * invCell);
                int mz = Mathf.FloorToInt(mirrored.z * invCell);

                int best = -1;
                float bestDistSq = tolSq;

                for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                for (int dz = -1; dz <= 1; dz++)
                {
                    long key = HashCell(mx + dx, my + dy, mz + dz);
                    if (!buckets.TryGetValue(key, out var list)) continue;

                    for (int j = 0; j < list.Count; j++)
                    {
                        int other = list[j];
                        if (other == i) continue;
                        float dSq = (vertices[other] - mirrored).sqrMagnitude;
                        if (dSq < bestDistSq)
                        {
                            bestDistSq = dSq;
                            best = other;
                        }
                    }
                }

                if (best >= 0)
                {
                    map[i] = best;
                    map[best] = i;
                }
            }

            return map;
        }

        static long HashCell(int x, int y, int z)
        {
            unchecked
            {
                return (long)x * 73856093L ^ (long)y * 19349663L ^ (long)z * 83492791L;
            }
        }
    }
}
