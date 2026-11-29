using BaviGeometry.Common;
using System.Collections.Generic;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.SculptTools
{
    /// <summary>
    /// Flood fill: click a vertex → BFS fills all connected vertices on the same island with TargetWeight.
    /// Hold Shift to fill ALL vertices instead.
    /// </summary>
    public class FloodFillTool
    {
        public void OnSceneGUI(MeshEditorSession session, SceneView sceneView, Event evt)
        {
            var group = session.VertexGroups?.ActiveGroup;
            if (group == null || group.IsLocked) return;

            var brush = session.SculptBrush;
            var data = session.EditData;

            if (brush.IsAdjusting)
            {
                WeightPaintAdjustUtility.HandleBrushAdjust(sceneView, evt, brush);
                return;
            }

            // Auto-enable weight visualization
            if (!session.ShowGroupWeights)
            {
                session.ShowGroupWeights = true;
                session.MarkOverlayDirty();
            }

            if (evt.type == EventType.MouseDown && evt.button == 0 && !evt.alt)
            {
                float targetWeight = brush.TargetWeight;
                float opacity = brush.Strength;
                WeightBlendMode blendMode = WeightPaintBlendUtility.ResolveMode(brush, evt.control);

                // Capture restore reference so Paint Restore brush can revert to pre-flood state
                if (session.PaintRestoreSnapshots == null && session.VertexGroups != null)
                    session.PaintRestoreSnapshots = WeightPaintBlendUtility.CaptureRestoreSnapshots(session);

                int startWelded = -1;
                float hitSign = 1f;
                if (evt.shift) session.RecordUndo("Flood Fill All");
                else
                {
                    BVHHit hit = session.RaycastPicture(evt.mousePosition);
                    if (!hit.Valid) return;
                    session.RecordUndo("Flood Fill Island");
                    startWelded = FindNearestWelded(hit.ClosestPoint, data);
                    if (startWelded < 0) return;
                    hitSign = hit.ClosestPoint.x >= 0 ? 1f : -1f;
                }
                Fill(session, group, startWelded, hitSign, targetWeight, blendMode, opacity);
                evt.Use();
                sceneView.Repaint();
            }
        }

        /// <summary>
        /// One fill (the click's effect, also the tests' seam): the island of <paramref name="startWelded"/>, or every vertex
        /// for -1 (Shift), into <paramref name="group"/>, with the live mirror planes; then normalized and committed.
        /// <paramref name="hitSign"/> is the side of the plane the click was on.
        /// </summary>
        /// <remarks>
        /// THE MIRROR (2026-11-28, the owner: "Check and fix Gradient, fill, line paint tools"). The fill is read on the
        /// clicked side (Shift's whole mesh: +x) and mirrored, as Gradient and Line do:
        ///
        /// | Where | Takes |
        /// |---|---|
        /// | The clicked island, on the clicked side | The painted bone |
        /// | The mirror island (the same island when it crosses the line), on the other side | The partner bone, at the same value |
        /// | Either, on the line | Both, normalized together, equal (as the brush gives it) |
        /// | A center bone (its own mirror) | Filled once |
        /// | A bone on one side with no partner | Its whole island, and no mirror |
        ///
        /// Until then the clicked island and the mirror island were filled whole, one after the other: an island across the
        /// line (or Shift's whole mesh) took both bones everywhere and then the painted one only; a center bone there was
        /// filled twice; and Auto-normalize favored the painted bone on the mirror island too, so its partner bone came out
        /// lower (0.588 for 1 on a vertex that had 30% of it). Normalizing now touches only the vertices the fill wrote.
        ///
        /// The mirror island is the island at the clicked vertex's mirror image (<see cref="MirrorStart"/>, 2026-11-29),
        /// across X, Y and Z alike: its exact twin's island, or, with no twin, the island of its mesh nearest to the
        /// reflection of its bind position. Until then it was the twin's island only, and a click on a vertex with no twin
        /// filled no mirror.
        /// </remarks>
        internal static void Fill(MeshEditorSession session, VertexGroup group, int startWelded, float hitSign,
            float targetWeight, WeightBlendMode blendMode, float opacity)
        {
            EditableMeshData data = session.EditData;
            int count = group.Weights.Length;
            bool normalize = group.Type == VertexGroupType.Bone && session.AutoNormalize;
            // The painted group before the fill: only a vertex the fill lowered can be one Auto-normalize kept (Docs/51).
            float[] activeBefore = normalize ? (float[])group.Weights.Clone() : null;
            var writes = new WeightPaintSymmetryUtility.Writes();
            float sourceSign = startWelded < 0 ? 1f : hitSign;

            // What the click reaches: its island, or every vertex (Shift).
            HashSet<int> region;
            if (startWelded < 0)
            {
                region = new HashSet<int>();
                for (int w = 0; w < count; w++) region.Add(w);
            }
            else region = FloodFillBFS(startWelded, data);

            // The X mirror: the partner bone and the region it covers.
            SymmetryMap xMap = session.SymmetryXEnabled && !session.SideLockX && session.SymmetryX != null && session.SymmetryX.IsBuilt
                ? session.SymmetryX : null;
            VertexGroup partner = null;
            HashSet<int> partnerRegion = null;
            if (xMap != null)
            {
                int counterIdx = session.VertexGroups.MirrorGroupIndex(session.VertexGroups.ActiveIndex);
                if (counterIdx >= 0)
                {
                    partner = session.VertexGroups.Groups[counterIdx];
                    if (startWelded < 0) partnerRegion = region;
                    else
                    {
                        int mirrorStart = MirrorStart(session, data, xMap, startWelded);
                        if (mirrorStart >= 0)
                        {
                            HashSet<int> island = mirrorStart == startWelded || region.Contains(mirrorStart) ? region : FloodFillBFS(mirrorStart, data);
                            // Only an island that mirrors the clicked one (the review, 2026-11-29: a pocket's mirror image
                            // lies near the shirt, and the shirt's far half took the partner bone).
                            if (ReferenceEquals(island, region) || IslandsMirror(region, island, xMap, data)) partnerRegion = island;
                        }
                    }
                }
            }
            VertexSide sourceSide = sourceSign >= 0f ? VertexSide.Positive : VertexSide.Negative;
            VertexSide otherSide = sourceSign >= 0f ? VertexSide.Negative : VertexSide.Positive;
            VertexSide SideOf(int w) => xMap != null && xMap.SideLabels != null && (uint)w < (uint)xMap.SideLabels.Length
                ? xMap.SideLabels[w] : VertexSide.Center;

            foreach (int w in region)
            {
                if (session.SideLockX && !SculptAxisLock.IsOnBrushSide(w, sourceSign, 0, data, session.SymmetryX)) continue;
                if (partnerRegion != null && SideOf(w) == otherSide) continue;   // the mirror's side: written below
                group.SetWeight(w, WeightPaintBlendUtility.ComposeBrush(group.Weights[w], targetWeight, opacity, blendMode));
                writes.Own.Add(w);
            }
            if (partnerRegion != null)
                foreach (int w in partnerRegion)
                {
                    if (SideOf(w) == sourceSide) continue;   // the other side, and the line
                    if (partner == group)
                    {
                        if (!writes.Own.Add(w)) continue;   // a center bone: once
                    }
                    else writes.Partner.Add(w);
                    partner.SetWeight(w, WeightPaintBlendUtility.ComposeBrush(partner.Weights[w], targetWeight, opacity, blendMode));
                }

            // Y and Z: the click's mirror island across each, into the same group, each vertex once.
            if (startWelded >= 0 && !session.SideLockX)
                FloodFillMirroredYZ(session, data, group, startWelded, region, targetWeight, blendMode, opacity, writes);

            if (group.Type == VertexGroupType.Bone)
            {
                if (normalize)
                {
                    var lowered = new HashSet<int>();
                    foreach (int w in writes.Own) if (group.Weights[w] < activeBefore[w] - 1e-6f) lowered.Add(w);
                    WeightFill.NormalizeBySide(session, group, partner ?? group, writes, lowered);
                    session.ReportNormalizeKept();
                }
                session.CommitBoneWeightChanges();
            }
            else
                session.VertexGroups.IsDirty = true;

            session.MarkOverlayDirty();
        }

        /// <summary>
        /// Where the mirror island starts across <paramref name="map"/>'s plane: the clicked vertex's exact twin, or, when it
        /// has none, the vertex of its own mesh nearest to its mirror image (its bind position reflected across the plane),
        /// on the other side or on the plane, within the mirror reach the brushes give a mirror image (at least two average
        /// edges). -1 when nothing of its mesh is there: no mirror island.
        /// </summary>
        /// <remarks>
        /// WHY (2026-11-29). The twins are exact mirrors only (SymmetryMap.PerfectTwinShare), so on a sloppy export the
        /// clicked vertex usually has none, and the mirror island, found from the twin until then, was silently not filled
        /// (or, on an island across the line, its far side took the painted bone). This only chooses which island is the
        /// mirror; every vertex of it takes the fill's own value, so no value is copied from a vertex found by nearness.
        /// </remarks>
        static int MirrorStart(MeshEditorSession session, EditableMeshData data, SymmetryMap map, int startWelded)
        {
            int twin = map.GetMirror(startWelded);
            if (twin >= 0) return twin;
            VertexSide[] sides = map.SideLabels;
            if (sides == null || (uint)startWelded >= (uint)sides.Length) return -1;
            VertexSide side = sides[startWelded];
            if (side == VertexSide.Center) return startWelded;   // on the plane: its own mirror

            int axis = (int)map.Axis;
            Vector3 image = data.WeldedPositions[startWelded];
            image[axis] = -image[axis];
            int[] owners = data.WeldedOwners;
            int owner = owners != null && (uint)startWelded < (uint)owners.Length ? owners[startWelded] : 0;
            float reach = Mathf.Max(session.MirrorReachInBindUnits(), map.CarryReach);
            float bestSq = reach * reach;
            int best = -1;
            int count = Mathf.Min(data.Weld.WeldedCount, sides.Length);
            for (int w = 0; w < count; w++)
            {
                if (sides[w] == side) continue;   // the other side, or the plane
                if (owners != null && (uint)w < (uint)owners.Length && owners[w] != owner) continue;
                float sq = (data.WeldedPositions[w] - image).sqrMagnitude;
                if (sq <= bestSq && (best < 0 || sq < bestSq)) { bestSq = sq; best = w; }
            }
            return best;
        }

        static int FindNearestWelded(Vector3 localPoint, EditableMeshData data)
        {
            int best = -1;
            float bestDistSq = float.MaxValue;
            for (int w = 0; w < data.Weld.WeldedCount; w++)
            {
                float dSq = (data.WeldedPositions[w] - localPoint).sqrMagnitude;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    best = w;
                }
            }
            return best;
        }

        /// <summary>
        /// Is island <paramref name="b"/> the mirror of island <paramref name="a"/> across <paramref name="map"/>'s plane?
        /// At least half of each island's points have a point of the other within half an average edge of their mirror
        /// image (SymmetryMap.PieceMatchTolerance): the rule Connected Only uses for mirror pieces (MirrorPieces). It only
        /// decides whether the island is filled; the values written are the fill's own. A pocket or a chain on one side
        /// has no mirror island, so the surface it lies on is never taken for one (the cold review, 2026-11-29).
        /// </summary>
        static bool IslandsMirror(HashSet<int> a, HashSet<int> b, SymmetryMap map, EditableMeshData data)
        {
            if (a == null || b == null || a.Count == 0 || b.Count == 0) return false;
            float tolerance = map.PieceMatchTolerance;
            if (!(tolerance > 0f)) return false;
            return LandShare(a, b, (int)map.Axis, tolerance, data) >= 0.5f && LandShare(b, a, (int)map.Axis, tolerance, data) >= 0.5f;
        }

        /// <summary>The share of <paramref name="from"/>'s points whose mirror image has a point of <paramref name="onto"/> within <paramref name="tolerance"/>.</summary>
        static float LandShare(HashSet<int> from, HashSet<int> onto, int axis, float tolerance, EditableMeshData data)
        {
            Vector3[] p = data.WeldedPositions;
            var tree = new KDTree();
            tree.Build(p, new List<int>(onto));
            float toleranceSq = tolerance * tolerance;
            int landed = 0;
            foreach (int w in from)
            {
                Vector3 image = p[w];
                image[axis] = -image[axis];
                if (tree.FindNearest(image, toleranceSq, out _) >= 0) landed++;
            }
            return (float)landed / from.Count;
        }

        static HashSet<int> FloodFillBFS(int start, EditableMeshData data)
        {
            var visited = new HashSet<int> { start };
            var queue = new Queue<int>();
            queue.Enqueue(start);

            while (queue.Count > 0)
            {
                int current = queue.Dequeue();
                var neighbors = data.WeldedAdjacency[current];
                if (neighbors == null) continue;

                for (int i = 0; i < neighbors.Count; i++)
                {
                    int nb = neighbors[i];
                    if (visited.Add(nb))
                        queue.Enqueue(nb);
                }
            }
            return visited;
        }

        /// <summary>
        /// The click's mirror island across Y and across Z (each into the painted group itself), each vertex at most once
        /// with what was already written: an island that is its own mirror is not filled a second time.
        /// </summary>
        static void FloodFillMirroredYZ(MeshEditorSession session, EditableMeshData data, VertexGroup group, int startWelded,
            HashSet<int> region, float targetWeight, WeightBlendMode blendMode, float opacity, WeightPaintSymmetryUtility.Writes writes)
        {
            for (int axis = 1; axis < 3; axis++)
            {
                SymmetryMap map = axis == 1
                    ? (session.SymmetryYEnabled ? session.SymmetryY : null)
                    : (session.SymmetryZEnabled ? session.SymmetryZ : null);
                if (map == null || !map.IsBuilt) continue;

                // -1 is nothing of the vertex's mesh at its mirror image on this axis.
                int mirrorStart = MirrorStart(session, data, map, startWelded);
                if (mirrorStart < 0 || mirrorStart == startWelded || region.Contains(mirrorStart)) continue;
                HashSet<int> island = FloodFillBFS(mirrorStart, data);
                if (!IslandsMirror(region, island, map, data)) continue;   // a one-sided island has no mirror island

                foreach (int w in island)
                    if (writes.Own.Add(w))
                        group.SetWeight(w, WeightPaintBlendUtility.ComposeBrush(group.Weights[w], targetWeight, opacity, blendMode));
            }
        }
    }
}
