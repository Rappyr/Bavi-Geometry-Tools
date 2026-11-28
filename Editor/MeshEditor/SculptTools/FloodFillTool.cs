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

                // The painted group before the fill: only a vertex the fill lowered can be one Auto-normalize kept (Docs/51).
                float[] activeBefore = group.Type == VertexGroupType.Bone && session.AutoNormalize ? (float[])group.Weights.Clone() : null;

                if (evt.shift)
                {
                    // Shift+click: fill ALL vertices
                    session.RecordUndo("Flood Fill All");
                    for (int w = 0; w < group.Weights.Length; w++)
                    {
                        if (session.SideLockX)
                        {
                            // For fill-all with SideLockX, only fill the positive side
                            if (!SculptAxisLock.IsOnBrushSide(w, 1f, 0, data, session.SymmetryX))
                                continue;
                        }
                        group.SetWeight(w, WeightPaintBlendUtility.ComposeBrush(group.Weights[w], targetWeight, opacity, blendMode));
                    }

                    // Also fill counterpart L/R group when X symmetry is active
                    if (session.SymmetryXEnabled && session.SymmetryX != null && !session.SideLockX)
                    {
                        int counterIdx = session.VertexGroups.FindCounterpartGroup(session.VertexGroups.ActiveIndex);
                        if (counterIdx >= 0)
                        {
                            var cg = session.VertexGroups.Groups[counterIdx];
                            if (!cg.IsLocked)
                            {
                                for (int w = 0; w < cg.Weights.Length; w++)
                                    cg.SetWeight(w, WeightPaintBlendUtility.ComposeBrush(cg.Weights[w], targetWeight, opacity, blendMode));
                            }
                        }
                    }
                }
                else
                {
                    // Click: BFS flood fill connected island
                    BVHHit hit = session.RaycastPicture(evt.mousePosition);
                    if (!hit.Valid) return;

                    session.RecordUndo("Flood Fill Island");
                    int startWelded = FindNearestWelded(hit.ClosestPoint, data);
                    if (startWelded < 0) return;

                    float hitSign = hit.ClosestPoint.x >= 0 ? 1f : -1f;
                    var filled = FloodFillBFS(startWelded, data);
                    foreach (int w in filled)
                    {
                        if (session.SideLockX &&
                            !SculptAxisLock.IsOnBrushSide(w, hitSign, 0, data, session.SymmetryX))
                            continue;
                        group.SetWeight(w, WeightPaintBlendUtility.ComposeBrush(group.Weights[w], targetWeight, opacity, blendMode));
                    }

                    // Mirror fill
                    if (!session.SideLockX)
                        FloodFillMirrored(session, data, group, startWelded, targetWeight, blendMode, opacity);
                }

                if (group.Type == VertexGroupType.Bone)
                {
                    if (session.AutoNormalize)
                    {
                        int kept = session.VertexGroups.NormalizeAllBoneWeights(group, activeBefore);
                        session.ReportNormalizeKept(kept, command: false);
                    }
                    session.CommitBoneWeightChanges();
                }
                else
                    session.VertexGroups.IsDirty = true;

                session.MarkOverlayDirty();
                evt.Use();
                sceneView.Repaint();
            }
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

        void FloodFillMirrored(MeshEditorSession session, EditableMeshData data,
            VertexGroup group, int startWelded, float targetWeight, WeightBlendMode blendMode,
            float opacity)
        {
            for (int axis = 0; axis < 3; axis++)
            {
                SymmetryMap map = axis switch
                {
                    0 => session.SymmetryXEnabled ? session.SymmetryX : null,
                    1 => session.SymmetryYEnabled ? session.SymmetryY : null,
                    2 => session.SymmetryZEnabled ? session.SymmetryZ : null,
                    _ => null
                };
                if (map == null || !map.IsBuilt) continue;

                // -1 is the vertex having no mirror on this axis, which is what the dictionary
                // having no entry for it used to mean.
                int mirrorStart = map.GetMirror(startWelded);
                if (mirrorStart < 0) continue;
                if (mirrorStart == startWelded) continue;

                // For X-axis symmetry, try to fill into the counterpart L/R group
                VertexGroup mirrorGroup = group;
                if (axis == 0)
                {
                    // A bone on one side with no partner: the mirrored island stays as it is.
                    int counterIdx = session.VertexGroups.MirrorGroupIndex(session.VertexGroups.ActiveIndex);
                    if (counterIdx < 0) continue;
                    mirrorGroup = session.VertexGroups.Groups[counterIdx];
                }

                var mirrorFilled = FloodFillBFS(mirrorStart, data);
                foreach (int w in mirrorFilled)
                    mirrorGroup.SetWeight(w, WeightPaintBlendUtility.ComposeBrush(mirrorGroup.Weights[w], targetWeight, opacity, blendMode));
            }
        }
    }
}
