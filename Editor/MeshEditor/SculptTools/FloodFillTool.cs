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
                        int mirrorStart = xMap.GetMirror(startWelded);
                        if (mirrorStart >= 0)
                            partnerRegion = mirrorStart == startWelded || region.Contains(mirrorStart) ? region : FloodFillBFS(mirrorStart, data);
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

                // -1 is the vertex having no mirror on this axis.
                int mirrorStart = map.GetMirror(startWelded);
                if (mirrorStart < 0 || mirrorStart == startWelded || region.Contains(mirrorStart)) continue;

                foreach (int w in FloodFillBFS(mirrorStart, data))
                    if (writes.Own.Add(w))
                        group.SetWeight(w, WeightPaintBlendUtility.ComposeBrush(group.Weights[w], targetWeight, opacity, blendMode));
            }
        }
    }
}
