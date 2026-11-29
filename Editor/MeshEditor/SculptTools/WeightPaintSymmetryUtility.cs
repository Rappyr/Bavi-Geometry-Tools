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

        /// <summary>
        /// The fill's value at a far-side point's own mirror image: <c>(vertex, image, crossed)</c>, with the image its bind
        /// position reflected across every plane it lies across, and <c>crossed</c> those planes, one bit per axis
        /// (<see cref="WeightFill.Apply"/> builds it).
        /// </summary>
        internal delegate float ValueAtImage(int weldedIndex, Vector3 imageBind, int crossedAxes);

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

        /// <summary>
        /// The live mirror planes of a fill, each with its map of exact twins. Since 2026-11-29 the fills read no nearest-
        /// vertex pairing (SpatialSymmetryMap, built with strictBijection, until then the fallback of
        /// <see cref="GetMirror"/>): "Loose pairing isn't acceptable as that creates false positives" (the owner).
        /// </summary>
        public static List<WeightPaintSymmetrySpec> BuildSpecs(MeshEditorSession session, float[] sourceSigns)
        {
            var specs = new List<WeightPaintSymmetrySpec>(3);
            AddSpec(specs, 0, !session.SideLockX && session.SymmetryXEnabled ? session.SymmetryX : null, sourceSigns[0]);
            AddSpec(specs, 1, session.SymmetryYEnabled ? session.SymmetryY : null, sourceSigns[1]);
            AddSpec(specs, 2, session.SymmetryZEnabled ? session.SymmetryZ : null, sourceSigns[2]);
            return specs;
        }

        static void AddSpec(List<WeightPaintSymmetrySpec> specs, int axis, SymmetryMap map, float sourceSign)
        {
            if (map == null || !map.IsBuilt) return;

            specs.Add(new WeightPaintSymmetrySpec
            {
                Axis = axis,
                Map = map,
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
        /// twin, as with Stay Still; a vertex with no exact twin takes the fill's own value at its mirror image (its bind
        /// position reflected across the plane, <paramref name="valueAtImage"/>), as the brushes measure it there.
        /// </summary>
        /// <remarks>
        /// Until 2026-11-29 a vertex with no exact partner took a soft average of the painted vertices within about six
        /// edges of its image, or the nearest one's value (2026-11-28, the owner: Line came out "significantly" different
        /// across X, Gradient subtly), and a partner could be a nearest-vertex pairing. Since the twins are exact mirrors
        /// only (SymmetryMap.PerfectTwinShare), most far-side vertices of a sloppy export have no twin, so that average
        /// would have drawn most of the mirror: "Loose pairing isn't acceptable as that creates false positives".
        /// </remarks>
        public static void ApplyMirrorImageValues(float[] values, bool[] included,
            bool allowZeroValues, EditableMeshData data, ValueAtImage valueAtImage, VertexGroup sourceGroup,
            float[] sourceSnapshot, VertexGroup xMirrorGroup, float[] xMirrorSnapshot,
            List<WeightPaintSymmetrySpec> specs, WeightBlendMode mode, float opacity, Writes writes = null)
        {
            if (data == null || values == null || specs == null || specs.Count == 0)
                return;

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
                int crossed = 0;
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
                    crossed |= 1 << specs[i].Axis;
                    if (specs[i].Axis == 0)
                        xParity ^= 1;
                    if (driver >= 0)
                        driver = specs[i].Map.GetMirror(driver);
                }

                if (driver >= 0)
                {
                    // An exact twin: its own value, as Stay Still writes it.
                    if (included != null && !included[driver]) continue;
                    if (!allowZeroValues && values[driver] < SpatialSampleEpsilon) continue;
                    ApplyTargetValue(w, xParity, values[driver], sourceGroup, sourceSnapshot,
                        xMirrorGroup, xMirrorSnapshot, mode, opacity, appliedWrites: null, writes);
                    continue;
                }

                // No exact twin: the fill at this vertex's own mirror image. Gradient writes it wherever it reaches the
                // vertex itself (Side Lock X keeps it off the locked side; no plane it crosses here moves it across X),
                // Line only where its value there is above zero, as on the painted side.
                if (valueAtImage == null) continue;
                float imageValue = valueAtImage(w, reflected, crossed);
                if (allowZeroValues ? (included != null && !included[w]) : imageValue < SpatialSampleEpsilon) continue;

                ApplyTargetValue(w, xParity, imageValue, sourceGroup, sourceSnapshot,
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

            return VertexSide.Center;
        }

        /// <summary>The exact twin of <paramref name="weldedIndex"/> across <paramref name="spec"/>'s plane, or -1.</summary>
        static int GetMirror(WeightPaintSymmetrySpec spec, int weldedIndex)
            => spec.Map != null ? spec.Map.GetMirror(weldedIndex) : -1;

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
    }
}
