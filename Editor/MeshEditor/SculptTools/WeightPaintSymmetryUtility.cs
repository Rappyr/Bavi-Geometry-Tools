using BaviGeometry.Common;
using System.Collections.Generic;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.SculptTools
{
    static class WeightPaintSymmetryUtility
    {
        const float SpatialSampleEpsilon = 1e-6f;
        const int SpatialMinSupportSamples = 4;

        /// <summary>
        /// Which vertices a fill wrote into the painted group and which into its X partner, for the normalizing after it
        /// (<see cref="WeightFill.Apply"/>).
        /// </summary>
        internal sealed class Writes
        {
            internal readonly HashSet<int> Own = new HashSet<int>();
            internal readonly HashSet<int> Partner = new HashSet<int>();
        }

        public static float ResolveDominantSide(float[] values, SymmetryMap map)
        {
            if (values == null || map == null || map.SideLabels == null)
                return 1f;

            float positive = 0f;
            float negative = 0f;
            int count = Mathf.Min(values.Length, map.SideLabels.Length);

            for (int w = 0; w < count; w++)
            {
                float value = values[w];
                if (value < 1e-6f) continue;

                switch (map.SideLabels[w])
                {
                    case VertexSide.Positive:
                        positive += value;
                        break;
                    case VertexSide.Negative:
                        negative += value;
                        break;
                }
            }

            return positive >= negative ? 1f : -1f;
        }

        public static List<WeightPaintSymmetrySpec> BuildSpecs(MeshEditorSession session, float[] sourceSigns)
        {
            var specs = new List<WeightPaintSymmetrySpec>(3);
            AddSpec(specs, 0,
                !session.SideLockX && session.SymmetryXEnabled ? session.SymmetryX : null,
                !session.SideLockX && session.SymmetryXEnabled ? session.GetSpatialPaintSymmetry(SymmetryAxis.X) : null,
                sourceSigns[0]);
            AddSpec(specs, 1,
                session.SymmetryYEnabled ? session.SymmetryY : null,
                session.SymmetryYEnabled ? session.GetSpatialPaintSymmetry(SymmetryAxis.Y) : null,
                sourceSigns[1]);
            AddSpec(specs, 2,
                session.SymmetryZEnabled ? session.SymmetryZ : null,
                session.SymmetryZEnabled ? session.GetSpatialPaintSymmetry(SymmetryAxis.Z) : null,
                sourceSigns[2]);
            return specs;
        }

        static void AddSpec(List<WeightPaintSymmetrySpec> specs, int axis, SymmetryMap map,
            SpatialSymmetryMap spatialFallbackMap, float sourceSign)
        {
            bool hasExactMap = map != null && map.IsBuilt;
            if (!hasExactMap && spatialFallbackMap == null) return;

            specs.Add(new WeightPaintSymmetrySpec
            {
                Axis = axis,
                Map = hasExactMap ? map : null,
                SpatialFallbackMap = spatialFallbackMap,
                SourceSign = sourceSign >= 0f ? 1f : -1f
            });
        }

        public static bool HasAxis(List<WeightPaintSymmetrySpec> specs, int axis)
        {
            for (int i = 0; i < specs.Count; i++)
            {
                if (specs[i].Axis == axis)
                    return true;
            }

            return false;
        }

        public static VertexGroup ResolveXAxisMirrorGroup(MeshEditorSession session, VertexGroup sourceGroup)
        {
            var vgroups = session.VertexGroups;
            if (vgroups == null) return sourceGroup;

            int counterIdx = vgroups.MirrorGroupIndex(vgroups.ActiveIndex);
            return counterIdx < 0 ? NoMirror : vgroups.Groups[counterIdx];
        }

        /// <summary>
        /// Stands in for the X mirror group when the painted bone is on one side and has no partner: the mirrored
        /// part writes nothing (<see cref="VertexGroupCollection.MirrorGroupIndex"/>). Never written to.
        /// </summary>
        public static readonly VertexGroup NoMirror = new VertexGroup("(no mirror)", VertexGroupType.Custom, 0);

        public static float[] ResolveSnapshot(VertexGroup targetGroup, VertexGroup sourceGroup,
            float[] sourceSnapshot, Dictionary<VertexGroup, float[]> mirrorSnapshots)
        {
            if (targetGroup == sourceGroup)
                return sourceSnapshot;

            if (mirrorSnapshots != null && mirrorSnapshots.TryGetValue(targetGroup, out var snapshot))
                return snapshot;

            return null;
        }

        public static void RestoreSnapshots(VertexGroup sourceGroup, float[] sourceSnapshot,
            VertexGroup xMirrorGroup, float[] xMirrorSnapshot)
        {
            if (sourceSnapshot != null)
                System.Array.Copy(sourceSnapshot, sourceGroup.Weights, sourceSnapshot.Length);

            if (xMirrorGroup != null && xMirrorGroup != sourceGroup && xMirrorSnapshot != null)
                System.Array.Copy(xMirrorSnapshot, xMirrorGroup.Weights, xMirrorSnapshot.Length);
        }

        public static void ApplySymmetricDirectValues(float[] values, bool[] included, bool allowZeroValues,
            VertexGroup sourceGroup, float[] sourceSnapshot, VertexGroup xMirrorGroup,
            float[] xMirrorSnapshot, List<WeightPaintSymmetrySpec> specs, WeightBlendMode mode,
            float opacity, Writes writes = null)
        {
            var appliedWrites = new HashSet<long>();

            for (int w = 0; w < values.Length; w++)
            {
                if (included != null && !included[w]) continue;
                if (!allowZeroValues && values[w] < 1e-6f) continue;
                if (!IsCanonicalSourceVertex(w, specs)) continue;

                ApplyVariants(0, w, 0, values[w], sourceGroup, sourceSnapshot,
                    xMirrorGroup, xMirrorSnapshot, specs, mode, opacity, appliedWrites, writes);
            }
        }

        /// <summary>
        /// The mirror for Unpaired Points ▸ Follow Their Mirror Image. A vertex on the other side takes the value of its exact
        /// partner, as with Stay Still; only a vertex with no exact partner takes a value sampled around its mirror image
        /// (2026-11-28, the owner: Line came out "significantly" different across X, Gradient subtly: every vertex on the
        /// other side was sampled, a soft average over about six edges of the painted vertices around its image, so a Line's
        /// mirror came out wider and softer and a Gradient's slightly off).
        /// </summary>
        public static void ApplySpatiallyResampledDirectValues(float[] values, bool[] included,
            bool allowZeroValues, EditableMeshData data, VertexGroup sourceGroup,
            float[] sourceSnapshot, VertexGroup xMirrorGroup, float[] xMirrorSnapshot,
            List<WeightPaintSymmetrySpec> specs, WeightBlendMode mode, float opacity, Writes writes = null)
        {
            if (data == null || values == null || specs == null || specs.Count == 0)
                return;

            var sourceIndices = new List<int>(values.Length / 4);
            for (int w = 0; w < values.Length; w++)
            {
                if (included != null && !included[w]) continue;
                if (!allowZeroValues && values[w] < SpatialSampleEpsilon) continue;
                if (!IsCanonicalSourceVertex(w, specs)) continue;
                sourceIndices.Add(w);
            }

            if (sourceIndices.Count == 0)
            {
                ApplySymmetricDirectValues(values, included, allowZeroValues,
                    sourceGroup, sourceSnapshot, xMirrorGroup, xMirrorSnapshot, specs, mode, opacity, writes);
                return;
            }

            float avgEdge = data.AverageEdgeLength > 0f ? data.AverageEdgeLength : 0.001f;
            float toleranceHint = avgEdge * 2f;
            for (int i = 0; i < specs.Count; i++)
            {
                if (specs[i].SpatialFallbackMap != null && specs[i].SpatialFallbackMap.ToleranceUsed > 0f)
                    toleranceHint = Mathf.Max(toleranceHint, specs[i].SpatialFallbackMap.ToleranceUsed * 4f);
            }

            float cellSize = Mathf.Max(avgEdge * 1.5f, toleranceHint * 0.5f, 1e-5f);
            float invCell = 1f / cellSize;
            float maxDistance = Mathf.Max(avgEdge * 6f, toleranceHint * 2f);
            int maxRing = Mathf.Max(1, Mathf.CeilToInt(maxDistance * invCell));
            var sourceGrid = BuildSourceGrid(sourceIndices, data.WeldedPositions, invCell);

            for (int w = 0; w < values.Length; w++)
            {
                if (IsCanonicalSourceVertex(w, specs))
                {
                    if (included != null && !included[w]) continue;
                    if (!allowZeroValues && values[w] < SpatialSampleEpsilon) continue;

                    ApplyTargetValue(w, 0, values[w], sourceGroup, sourceSnapshot,
                        xMirrorGroup, xMirrorSnapshot, mode, opacity, appliedWrites: null, writes);
                    // On the X plane both sides reach the vertex: the partner bone too, as the brush gives it.
                    if (OnXPlane(specs, w))
                        ApplyTargetValue(w, 1, values[w], sourceGroup, sourceSnapshot,
                            xMirrorGroup, xMirrorSnapshot, mode, opacity, appliedWrites: null, writes);
                    continue;
                }

                Vector3 reflected = data.WeldedPositions[w];
                int xParity = 0;
                int driver = w;   // the exact partner chain, while every plane crossed has one
                for (int i = 0; i < specs.Count; i++)
                {
                    var side = GetSideLabel(specs[i], w);
                    if (side == VertexSide.Center) continue;

                    bool matchesSource = specs[i].SourceSign >= 0f
                        ? side == VertexSide.Positive
                        : side == VertexSide.Negative;
                    if (matchesSource)
                        continue;

                    reflected[specs[i].Axis] = -reflected[specs[i].Axis];
                    if (specs[i].Axis == 0)
                        xParity ^= 1;
                    if (driver >= 0)
                        driver = specs[i].Map != null ? specs[i].Map.GetMirror(driver) : -1;
                }

                if (driver >= 0)
                {
                    // An exact partner: its own value, as Stay Still writes it.
                    if (included != null && !included[driver]) continue;
                    if (!allowZeroValues && values[driver] < SpatialSampleEpsilon) continue;
                    ApplyTargetValue(w, xParity, values[driver], sourceGroup, sourceSnapshot,
                        xMirrorGroup, xMirrorSnapshot, mode, opacity, appliedWrites: null, writes);
                    continue;
                }

                if (!TrySampleSpatialValue(reflected, values, data.WeldedPositions, sourceGrid,
                    invCell, maxDistance, maxRing, out float sampledValue))
                    continue;

                ApplyTargetValue(w, xParity, sampledValue, sourceGroup, sourceSnapshot,
                    xMirrorGroup, xMirrorSnapshot, mode, opacity, appliedWrites: null, writes);
            }
        }

        /// <summary>Whether <paramref name="weldedIndex"/> lies on the live X plane.</summary>
        static bool OnXPlane(List<WeightPaintSymmetrySpec> specs, int weldedIndex)
        {
            for (int i = 0; i < specs.Count; i++)
                if (specs[i].Axis == 0) return GetSideLabel(specs[i], weldedIndex) == VertexSide.Center;
            return false;
        }

        static bool IsCanonicalSourceVertex(int weldedIndex, List<WeightPaintSymmetrySpec> specs)
        {
            for (int i = 0; i < specs.Count; i++)
            {
                var side = GetSideLabel(specs[i], weldedIndex);
                if (side == VertexSide.Center) continue;

                if (specs[i].SourceSign >= 0f)
                {
                    if (side != VertexSide.Positive)
                        return false;
                }
                else if (side != VertexSide.Negative)
                {
                    return false;
                }
            }

            return true;
        }

        static void ApplyVariants(int nextSpecIndex, int weldedIndex, int xParity, float value,
            VertexGroup sourceGroup, float[] sourceSnapshot, VertexGroup xMirrorGroup,
            float[] xMirrorSnapshot, List<WeightPaintSymmetrySpec> specs, WeightBlendMode mode,
            float opacity,
            HashSet<long> appliedWrites, Writes writes)
        {
            ApplyTargetValue(weldedIndex, xParity, value, sourceGroup, sourceSnapshot,
                xMirrorGroup, xMirrorSnapshot, mode, opacity, appliedWrites, writes);
            // On the X plane both sides reach the vertex: the partner bone too, as the brush gives it (2026-11-28; until
            // then a vertex on the line took only the painted bone). Every copy (Y, Z) of it is checked as well.
            if (OnXPlane(specs, weldedIndex))
                ApplyTargetValue(weldedIndex, xParity ^ 1, value, sourceGroup, sourceSnapshot,
                    xMirrorGroup, xMirrorSnapshot, mode, opacity, appliedWrites, writes);

            for (int i = nextSpecIndex; i < specs.Count; i++)
            {
                int mirror = GetMirror(specs[i], weldedIndex);
                if (mirror < 0 || mirror == weldedIndex) continue;

                ApplyVariants(i + 1, mirror,
                    specs[i].Axis == 0 ? xParity ^ 1 : xParity,
                    value,
                    sourceGroup,
                    sourceSnapshot,
                    xMirrorGroup,
                    xMirrorSnapshot,
                    specs,
                    mode,
                    opacity,
                    appliedWrites,
                    writes);
            }
        }

        static VertexSide GetSideLabel(WeightPaintSymmetrySpec spec, int weldedIndex)
        {
            if (spec.Map != null && spec.Map.SideLabels != null && (uint)weldedIndex < (uint)spec.Map.SideLabels.Length)
                return spec.Map.SideLabels[weldedIndex];

            if (spec.SpatialFallbackMap != null && spec.SpatialFallbackMap.SideLabels != null
                && (uint)weldedIndex < (uint)spec.SpatialFallbackMap.SideLabels.Length)
                return spec.SpatialFallbackMap.SideLabels[weldedIndex];

            return VertexSide.Center;
        }

        static int GetMirror(WeightPaintSymmetrySpec spec, int weldedIndex)
        {
            if (spec.Map != null)
            {
                int exactMirror = spec.Map.GetMirror(weldedIndex);
                if (exactMirror >= 0)
                    return exactMirror;
            }

            if (spec.SpatialFallbackMap != null && spec.SpatialFallbackMap.MirrorPairs != null
                && (uint)weldedIndex < (uint)spec.SpatialFallbackMap.MirrorPairs.Length)
                return spec.SpatialFallbackMap.MirrorPairs[weldedIndex];

            return -1;
        }

        static void ApplyTargetValue(int weldedIndex, int xParity, float value,
            VertexGroup sourceGroup, float[] sourceSnapshot, VertexGroup xMirrorGroup,
            float[] xMirrorSnapshot, WeightBlendMode mode, float opacity,
            HashSet<long> appliedWrites, Writes writes = null)
        {
            if ((xParity & 1) == 1 && xMirrorGroup == NoMirror) return;
            bool useMirrorGroup = xMirrorGroup != null && xMirrorGroup != sourceGroup && (xParity & 1) == 1;
            VertexGroup targetGroup = useMirrorGroup ? xMirrorGroup : sourceGroup;
            float[] targetSnapshot = useMirrorGroup ? xMirrorSnapshot : sourceSnapshot;
            long key = ((useMirrorGroup ? 1L : 0L) << 32) | (uint)weldedIndex;

            if (appliedWrites != null && !appliedWrites.Add(key))
                return;
            if (writes != null) (useMirrorGroup ? writes.Partner : writes.Own).Add(weldedIndex);

            float baseWeight = targetSnapshot != null && (uint)weldedIndex < (uint)targetSnapshot.Length
                ? targetSnapshot[weldedIndex]
                : targetGroup.Weights[weldedIndex];

            targetGroup.SetWeight(weldedIndex,
                WeightPaintBlendUtility.ComposeBrush(baseWeight, value, opacity, mode));
        }

        static Dictionary<long, List<int>> BuildSourceGrid(List<int> sourceIndices,
            Vector3[] positions, float invCell)
        {
            var grid = new Dictionary<long, List<int>>(sourceIndices.Count);
            for (int i = 0; i < sourceIndices.Count; i++)
            {
                int weldedIndex = sourceIndices[i];
                Vector3 pos = positions[weldedIndex];
                long key = HashCell(
                    Mathf.FloorToInt(pos.x * invCell),
                    Mathf.FloorToInt(pos.y * invCell),
                    Mathf.FloorToInt(pos.z * invCell));
                if (!grid.TryGetValue(key, out var bucket))
                {
                    bucket = new List<int>(4);
                    grid[key] = bucket;
                }
                bucket.Add(weldedIndex);
            }

            return grid;
        }

        static bool TrySampleSpatialValue(Vector3 queryPoint, float[] values, Vector3[] positions,
            Dictionary<long, List<int>> sourceGrid, float invCell, float maxDistance,
            int maxRing, out float sampledValue)
        {
            sampledValue = 0f;
            if (sourceGrid == null || sourceGrid.Count == 0)
                return false;

            int cx = Mathf.FloorToInt(queryPoint.x * invCell);
            int cy = Mathf.FloorToInt(queryPoint.y * invCell);
            int cz = Mathf.FloorToInt(queryPoint.z * invCell);
            float maxDistanceSq = maxDistance * maxDistance;
            float sigma = Mathf.Max(maxDistance * 0.35f, 1e-5f);
            float invTwoSigmaSq = 1f / (2f * sigma * sigma);

            float bestSq = float.PositiveInfinity;
            int bestIndex = -1;
            float weightedSum = 0f;
            float weightSum = 0f;
            int supportCount = 0;

            for (int ring = 0; ring <= maxRing; ring++)
            {
                for (int dx = -ring; dx <= ring; dx++)
                for (int dy = -ring; dy <= ring; dy++)
                for (int dz = -ring; dz <= ring; dz++)
                {
                    if (Mathf.Max(Mathf.Abs(dx), Mathf.Max(Mathf.Abs(dy), Mathf.Abs(dz))) != ring)
                        continue;

                    long key = HashCell(cx + dx, cy + dy, cz + dz);
                    if (!sourceGrid.TryGetValue(key, out var bucket))
                        continue;

                    for (int i = 0; i < bucket.Count; i++)
                    {
                        int sourceIndex = bucket[i];
                        float sq = (positions[sourceIndex] - queryPoint).sqrMagnitude;
                        if (sq < bestSq)
                        {
                            bestSq = sq;
                            bestIndex = sourceIndex;
                        }

                        if (sq > maxDistanceSq)
                            continue;

                        float weight = Mathf.Exp(-sq * invTwoSigmaSq);
                        weightedSum += values[sourceIndex] * weight;
                        weightSum += weight;
                        supportCount++;
                    }
                }

                if (supportCount >= SpatialMinSupportSamples)
                    break;
            }

            if (weightSum > 0f)
            {
                sampledValue = Mathf.Clamp01(weightedSum / weightSum);
                return true;
            }

            if (bestIndex >= 0)
            {
                sampledValue = values[bestIndex];
                return true;
            }

            return false;
        }

        static long HashCell(int x, int y, int z)
        {
            const long bias = 1L << 20;
            long lx = (x + bias) & 0x1FFFFF;
            long ly = (y + bias) & 0x1FFFFF;
            long lz = (z + bias) & 0x1FFFFF;
            return (lx << 42) | (ly << 21) | lz;
        }
    }
}
