using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.MeshEditor.SculptTools;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    public static partial class MeshEditorSceneViewHandler
    {
        sealed class OwnerWeightTools
        {
            public readonly WeightPaintBrushTool Draw = new WeightPaintBrushTool(WeightPaintMode.Draw);
            public readonly WeightPaintBrushTool Smooth = new WeightPaintBrushTool(WeightPaintMode.Smooth);
            public readonly WeightPaintBrushTool Average = new WeightPaintBrushTool(WeightPaintMode.Average);
            public readonly WeightPaintBrushTool SmoothAll = new WeightPaintBrushTool(WeightPaintMode.SmoothAll);
            public readonly WeightPaintBrushTool Restore = new WeightPaintBrushTool(WeightPaintMode.Restore);
            public readonly GradientFillTool Gradient = new GradientFillTool();
            public readonly LineFillTool Line = new LineFillTool();
            public readonly FloodFillTool Flood = new FloodFillTool();
            // Shift at stroke start turns Smooth / Restore into all-bones modes, which write bone
            // groups even when the active group is a mask. Since Q4's fix their release commits
            // the bones itself (WeightPaintBrushTool.EndStroke), but a cancel reaches these brushes
            // with no session (CancelDrag()), so CancelOwnerWeightDrags reads this to mark the skin.
            public bool StrokeWritesAllBones;

            public bool AnyStrokeActive =>
                Draw.IsDragging || Smooth.IsDragging || Average.IsDragging || SmoothAll.IsDragging ||
                Restore.IsDragging || Gradient.IsDragging;

            // A running stroke that has written this mesh. Brushes start on every mesh in reach
            // but only write the ones they reach; a gradient writes every mesh it runs on.
            public bool AnyStrokeReached =>
                Draw.StrokeReached || Smooth.StrokeReached || Average.StrokeReached ||
                SmoothAll.StrokeReached || Restore.StrokeReached || Gradient.IsDragging;

            public WeightPaintBrushTool BrushFor(EditorTool tool) => tool switch
            {
                EditorTool.WeightPaintDraw => Draw,
                EditorTool.WeightPaintSmooth => Smooth,
                EditorTool.WeightPaintAverage => Average,
                EditorTool.WeightPaintSmoothAll => SmoothAll,
                EditorTool.WeightPaintRestore => Restore,
                _ => null
            };
        }
        // The session the per-mesh weight tools were made for; both are let go at the session's
        // end (DropToolsAfterSession), or the ended session stays reachable from this static.
        static MeshEditorSession _weightOwnersSession;
        static readonly Dictionary<int, OwnerWeightTools> _ownerWeightTools = new Dictionary<int, OwnerWeightTools>();

        static void CancelOwnerWeightDrags(bool includeLine)
        {
            var session = _weightOwnersSession;
            bool live = session != null && MeshEditorSession.Instance == session;
            foreach (var pair in _ownerWeightTools)
            {
                var tools = pair.Value;
                // A cancelled stroke keeps what it already painted. Without a commit its bone
                // groups would disagree with the mesh skin that saving reads, so mark it.
                if (live && tools.AnyStrokeReached) MarkStrokeBones(session, pair.Key, tools);
                tools.Draw.CancelDrag(); tools.Smooth.CancelDrag(); tools.Average.CancelDrag();
                tools.SmoothAll.CancelDrag(); tools.Restore.CancelDrag(); tools.Gradient.CancelDrag();
                if (includeLine) tools.Line.CancelDrag(); else tools.Line.CancelMouseLeave();
                tools.StrokeWritesAllBones = false;
            }
            // Every cancel comes through here: CancelAllDrags (focus loss, a key, the session's
            // start) and CancelAllDragsExceptLineFill (the mouse leaving the Scene view). The weight
            // brushes' reach is the session's, for one mesh as for several, so a cancelled stroke
            // gives it back here, buffers too: the next press measures its own and can never paint
            // from this one's. When the session has ended, its Exit already dropped it.
            if (MeshEditorSession.IsActive) MeshEditorSession.Instance.WeightBrushReach.Drop();
            if (live) session.FlushOwnerSkinSync();
            // The groups the cancelled strokes' presses added settle once every tool is cancelled (SettleAddedGroups).
        }

        static void MarkStrokeBones(MeshEditorSession session, int ownerId, OwnerWeightTools tools)
        {
            if (ownerId < 0 || ownerId >= session.EditSet.Owners.Count) return;
            var owner = session.EditSet.Owners[ownerId];
            if (!(owner.Renderer is SkinnedMeshRenderer)) return;
            var active = owner.Groups.ActiveGroup;
            if (tools.StrokeWritesAllBones || (active != null && active.Type == VertexGroupType.Bone))
                owner.SkinSyncPending = true;
        }

        static bool HandleOwnerLineKeys(MeshEditorSession session, Event evt)
        {
            if (session.ActiveTool != EditorTool.WeightLineFill || session.EditSet.Owners.Count == 1) return false;
            if (evt.keyCode != KeyCode.F && evt.keyCode != KeyCode.T && evt.keyCode != KeyCode.Escape && evt.keyCode != KeyCode.Return) return false;
            if (evt.control || evt.shift || evt.alt) return false;
            bool handled = false;
            session.BeginOwnerWeightEvent();
            try {
            foreach (var pair in _ownerWeightTools)
            {
                var line = pair.Value.Line;
                if (!line.HasActivePoints) continue;
                session.RunForOwner(pair.Key, () =>
                {
                    switch (evt.keyCode)
                    {
                        case KeyCode.F:
                            KeyDisplay.Did(line.IsAdjustingRadius ? "Set radius" : "Line radius");
                            if (line.IsAdjustingRadius) line.EndRadiusAdjust(); else line.BeginRadiusAdjust(evt.mousePosition, false);
                            handled = true; break;
                        case KeyCode.T: KeyDisplay.Did("Soft Tips"); line.ToggleSoftTips(session); handled = true; break;
                        case KeyCode.Escape:
                            if (line.IsAdjustingRadius) line.CancelRadiusAdjust(session); else line.CancelDrag();
                            handled = true; break;
                        case KeyCode.Return:
                            if (line.IsAdjustingRadius) { line.EndRadiusAdjust(); handled = true; }
                            break;
                    }
                });
            }
            } finally
            {
                session.EndOwnerWeightEvent();
                session.FlushOwnerSkinSync();
                if (MissingBoneGroups.Pending && !WeightToolOpen(session)) MissingBoneGroups.AfterStroke(session);
            }
            if (handled) evt.Use();
            return handled;
        }

        internal static void DispatchOwnerWeights(MeshEditorSession session, SceneView sceneView, Event evt)
        {
            if (_weightOwnersSession != session) { _ownerWeightTools.Clear(); _weightOwnersSession = session; }
            // None of the weight tools read Layout (they draw and apply on Repaint, and take
            // input on mouse events) and none use control IDs, so a Layout pass would open an
            // owner view per mesh for nothing.
            if (evt.type == EventType.Layout) return;
            var input = new Event(evt);
            EditorTool tool = session.ActiveTool;
            bool brush = IsWeightBrush(tool);
            bool underCursorOnly = MeshEditorSession.PaintUnderCursorOnly && (brush || tool == EditorTool.WeightFloodFill);
            bool needsHit = NeedsSharedHit(input, brush, underCursorOnly);
            // A Gradient or Line Fill press needs the ray too: its hit on the combined surface decides the painted side.
            bool fillPress = input.type == EventType.MouseDown && IsFillWithSides(tool);
            Ray worldRay = needsHit || fillPress ? HandleUtility.GUIPointToWorldRay(input.mousePosition) : default;
            // A Gradient, Line or Flood Fill press that starts a fill: it adds the missing groups (MissingBoneGroups). Not
            // a click on a line already placed, nor one that confirms a brush adjustment.
            bool startsFill = !brush && input.type == EventType.MouseDown && input.button == 0 && !input.alt
                && !session.SculptBrush.IsAdjusting && !WeightToolOpen(session);

            bool consumed = RunOwnerWeightEvent(session, input.type == EventType.MouseDown, needsHit, worldRay, input.shift,
                tools =>
                {
                    var localEvent = new Event(input);
                    switch (session.ActiveTool)
                    {
                        case EditorTool.WeightPaintDraw: tools.Draw.OnSceneGUI(session, sceneView, localEvent); break;
                        case EditorTool.WeightPaintSmooth: tools.Smooth.OnSceneGUI(session, sceneView, localEvent); break;
                        case EditorTool.WeightPaintAverage: tools.Average.OnSceneGUI(session, sceneView, localEvent); break;
                        case EditorTool.WeightPaintSmoothAll: tools.SmoothAll.OnSceneGUI(session, sceneView, localEvent); break;
                        case EditorTool.WeightPaintRestore: tools.Restore.OnSceneGUI(session, sceneView, localEvent); break;
                        case EditorTool.WeightGradientFill: tools.Gradient.OnSceneGUI(session, sceneView, localEvent); break;
                        case EditorTool.WeightLineFill: tools.Line.OnSceneGUI(session, sceneView, localEvent); break;
                        case EditorTool.WeightFloodFill: tools.Flood.OnSceneGUI(session, sceneView, localEvent); break;
                    }
                    return localEvent.type == EventType.Used;
                }, startsFill, input.control);
            if (consumed && evt.type != EventType.Layout && evt.type != EventType.Repaint) evt.Use();
        }

        /// <summary>What a weight-brush pointer event is, for <see cref="WeightBrushEvent"/>.</summary>
        internal enum WeightBrushPhase { Press, Drag, Repaint, Release }

        /// <summary>
        /// One pointer event of the active weight BRUSH across every mesh, from a world ray — the
        /// dispatcher above, run without an input event. Tests and benchmarks call this; the
        /// editor's mouse events go through <see cref="DispatchOwnerWeights"/>. Both run
        /// <see cref="RunOwnerWeightEvent"/>; only the call into each mesh's brush differs (the
        /// brush's Press, Drag, RepaintTick or Release instead of its OnSceneGUI, which batch mode
        /// cannot drive because it reports a constructed mouse event as Ignore).
        /// </summary>
        internal static void WeightBrushEvent(MeshEditorSession session, WeightBrushPhase phase, Ray worldRay,
            bool shift = false, bool ctrl = false)
        {
            EditorTool tool = session.ActiveTool;
            if (!IsWeightBrush(tool)) throw new System.InvalidOperationException("The active tool is not a weight brush: " + tool);
            // The Scene view handler's first word on a left click: it only confirms an adjustment
            // of the brush (F, Shift+F, Ctrl+F) if one is running, and no mesh sees it.
            if (phase == WeightBrushPhase.Press && ConfirmsBrushAdjust(session)) return;
            // The same rule as NeedsSharedHit: a press, or a drag while a stroke runs. With "Paint
            // across meshes" off a drag needs the ray too, for the reach on the stroking mesh.
            bool needsHit = phase == WeightBrushPhase.Press
                || (phase == WeightBrushPhase.Drag && AnyOwnerStrokeActive());
            double now = EditorClock.Now();

            RunOwnerWeightEvent(session, phase == WeightBrushPhase.Press, needsHit, worldRay, shift, tools =>
            {
                WeightPaintBrushTool brushTool = tools.BrushFor(tool);
                switch (phase)
                {
                    case WeightBrushPhase.Press:
                    {
                        BVHHit hit = session.RaycastWeightBrush(worldRay);
                        if (hit.Valid) brushTool.Press(session, hit, shift, ctrl, now);
                        return hit.Valid;
                    }
                    case WeightBrushPhase.Drag:
                    {
                        if (!brushTool.IsDragging) return false;
                        BVHHit hit = session.RaycastWeightBrush(worldRay);
                        if (hit.Valid) brushTool.Drag(session, hit, ctrl, now);
                        return true;
                    }
                    case WeightBrushPhase.Repaint:
                        brushTool.RepaintTick(session, now);
                        return false;
                    default:
                        if (!brushTool.IsDragging) return false;
                        brushTool.Release(session);
                        return true;
                }
            }, false, ctrl);
        }

        static bool AnyOwnerStrokeActive()
        {
            foreach (var tools in _ownerWeightTools.Values)
                if (tools.AnyStrokeActive) return true;
            return false;
        }

        /// <summary>
        /// A weight tool is still open, on one mesh or several: a stroke or a Gradient drag, or, with Line Fill the active
        /// tool, a line with points placed on a mesh that still paints a group. The groups a press added
        /// (MissingBoneGroups) wait for it. A line left behind when another tool was picked from the menu, or on a mesh
        /// whose painted group went, does not count: it would keep every later press from adding (the review, 2026-11-29).
        /// </summary>
        internal static bool WeightToolOpen(MeshEditorSession session)
        {
            if (session?.EditSet == null) return false;
            bool lines = session.ActiveTool == EditorTool.WeightLineFill;
            if (_weightOwnersSession == session)
                foreach (var pair in _ownerWeightTools)
                {
                    if (pair.Value.AnyStrokeActive) return true;
                    if (lines && pair.Value.Line.HasActivePoints && PaintsAGroup(session, pair.Key)) return true;
                }
            if (_wpDraw.IsDragging || _wpSmooth.IsDragging || _wpAverage.IsDragging || _wpSmoothAll.IsDragging
                || _wpRestore.IsDragging || _gradientFill.IsDragging) return true;
            return lines && _lineFill.HasActivePoints && session.EditSet.Owners.Count == 1 && PaintsAGroup(session, 0);
        }

        static bool PaintsAGroup(MeshEditorSession session, int ownerId)
        {
            if ((uint)ownerId >= (uint)session.EditSet.Owners.Count) return false;
            VertexGroup painted = session.EditSet.Owners[ownerId].Groups?.ActiveGroup;
            return painted != null && !painted.IsLocked;
        }

        /// <summary>
        /// After a cancel (CancelAllDrags, CancelAllDragsExceptLineFill), one mesh or several: the groups the cancelled
        /// stroke's press added settle as at its end, through the live session (the review, 2026-11-29: one mesh forgot
        /// them, as its dispatcher session is never set). A line kept across the mouse leaving keeps its groups. With no
        /// session active the list is only forgotten.
        /// </summary>
        static void SettleAddedGroups()
        {
            if (!MissingBoneGroups.Pending) return;
            MeshEditorSession session = MeshEditorSession.IsActive ? MeshEditorSession.Instance : null;
            if (session != null && WeightToolOpen(session)) return;
            MissingBoneGroups.AfterStroke(session);
        }

        /// <summary>
        /// The body of one weight-tool event across every mesh: one raycast of the combined
        /// surface, the weight brushes' reach (<see cref="MeasureWeightReach"/>), then each
        /// editable, visible mesh in its own view, then the bone and skin bookkeeping.
        /// <paramref name="runInMesh"/> runs inside each mesh's view and says whether it used the
        /// event. <paramref name="needsHit"/> without <paramref name="isPress"/> is a drag of a
        /// running brush stroke (<see cref="NeedsSharedHit"/>, <see cref="WeightBrushEvent"/>).
        /// </summary>
        static bool RunOwnerWeightEvent(MeshEditorSession session, bool isPress, bool needsHit, Ray worldRay, bool shift,
            System.Func<OwnerWeightTools, bool> runInMesh, bool startsFill = false, bool ctrl = false)
        {
            if (_weightOwnersSession != session) { _ownerWeightTools.Clear(); _weightOwnersSession = session; }
            bool consumed = false;
            EditorTool tool = session.ActiveTool;
            bool brush = IsWeightBrush(tool);
            bool underCursorOnly = MeshEditorSession.PaintUnderCursorOnly && (brush || tool == EditorTool.WeightFloodFill);
            // With "Paint across meshes" off a drag follows the stroking mesh's own surface, raycast
            // in that mesh's own buffer (RaycastPictureOfMesh); the combined surface is not asked
            // (D2 = i). After the option was switched off mid-stroke several meshes may be stroking,
            // and then there is no one surface to follow: the combined one is measured, as with it on.
            int strokingMesh = brush && needsHit && !isPress && underCursorOnly ? TheStrokingMesh(tool) : -1;

            // One raycast of the combined surface per pointer event. Every mesh's brush paints
            // around that point, so a stroke reaches each mesh within the radius, not only the
            // one under the cursor. The option below keeps strokes to the mesh under the cursor.
            int hitOwner = -1;
            bool sharedHit = false;
            BVHHit sessionHit = default;
            if (needsHit && strokingMesh < 0)
            {
                sessionHit = MeshRaycast.RaycastWorld(session.EditData, worldRay, session.UseDisplayPositions);
                hitOwner = sessionHit.Valid ? session.EditSet.OwnerOfSplit(sessionHit.NearestVertexOriginal) : -1;
            }
            // A Gradient or Line Fill press: the combined surface's hit decides the painted side for every mesh
            // (MeshEditorSession.SetFillPress).
            // The ray is the press's (DispatchOwnerWeights builds it for a fill press too).
            bool fillPress = isPress && IsFillWithSides(tool);
            if (fillPress)
                session.SetFillPress(FillPressHit(session, needsHit && strokingMesh < 0 ? sessionHit : MeshRaycast.RaycastWorld(session.EditData, worldRay, session.UseDisplayPositions), worldRay));
            // Before any view opens and before the shared hit is set: the reach is measured over
            // the whole session, which no mesh view has.
            bool ownSurfaceRaycast = false;
            BVHHit ownHit = default;
            if (brush && needsHit) ownSurfaceRaycast = MeasureWeightReach(session, isPress, sessionHit, strokingMesh, worldRay, out ownHit);
            // The hit each mesh's brush takes in its view (RaycastWeightBrush). With "Paint across
            // meshes" on, the combined surface's. With it off, a drag's is the stroking mesh's own,
            // raycast once just above for the reach: that brush is the only one stroking, and it only
            // asks whether the cursor is on its surface, so it does not raycast the surface again. A
            // press with the option off shares none: only the mesh under the cursor runs, and its
            // brush raycasts its own surface.
            if (needsHit && brush && (strokingMesh < 0 ? !underCursorOnly : ownSurfaceRaycast))
            {
                session.SetSharedBrushHit(strokingMesh < 0 ? sessionHit : ownHit);
                sharedHit = true;
            }
            // Add Missing Bone Groups (MissingBoneGroups): a weight tool's press gives the meshes without the painted bone
            // its group, before any mesh's tool records the press's undo step, so the step holds them at zero. A brush at
            // a press that hit; a fill at the press that starts it ("Paint across meshes" off: Flood Fill on the mesh hit).
            if (brush ? isPress && sessionHit.Valid && session.WeightBrushReach.IsLive
                      : isPress && startsFill && (!underCursorOnly || hitOwner >= 0))
                MissingBoneGroups.AddAtPress(session, underCursorOnly ? hitOwner : -1);
            // Average and Average All: the average of every mesh under the brush (PooledAverages), gathered before any mesh
            // writes; Average All also gives the reached meshes the bones it holds that they lack. Before the views open.
            bool pooled = brush && needsHit && tool == EditorTool.WeightPaintAverage && GatherAverages(session, isPress, shift, ctrl, underCursorOnly, hitOwner);
            // A left click while the brush size, strength or target is adjusted (F, Shift+F, Ctrl+F)
            // never gets here: the Scene view handler confirms it first (ConfirmsBrushAdjust).
            session.BeginOwnerWeightEvent();
            try
            {
                foreach (var owner in session.EditSet.Owners)
                {
                    if (!owner.Editable || !owner.Visible) continue;
                    if (!_ownerWeightTools.TryGetValue(owner.Id, out var tools))
                        _ownerWeightTools[owner.Id] = tools = new OwnerWeightTools();
                    bool wasStroking = tools.AnyStrokeActive;
                    bool wasReached = tools.AnyStrokeReached;
                    // In that mode only the mesh under the cursor may start a stroke or a fill.
                    if (underCursorOnly && isPress && owner.Id != hitOwner) continue;
                    session.OwnerWeightMayChange = isPress || wasStroking || tools.Line.HasActivePoints;
                    bool used = false;
                    session.RunForOwner(owner.Id, () => used = runInMesh(tools));
                    consumed |= used;

                    bool isStroking = tools.AnyStrokeActive;
                    if (!wasStroking && isStroking)
                        tools.StrokeWritesAllBones = session.ActiveTool == EditorTool.WeightPaintSmoothAll ||
                            (shift && (session.ActiveTool == EditorTool.WeightPaintSmooth ||
                                       session.ActiveTool == EditorTool.WeightPaintAverage)) ||
                            (session.ActiveTool == EditorTool.WeightPaintRestore
                             && WeightPaintBrushTool.RestoresAllBones(owner.Groups?.ActiveGroup, shift));   // this mesh's painted group
                    if (wasStroking && !isStroking)
                    {
                        // Every brush reports its commit at its release, the all-bones modes under
                        // a mask group too since Q4's fix; this mark sets the same pending flag
                        // again and is kept as a backstop. Both are flushed once, below.
                        if (tools.StrokeWritesAllBones && wasReached) MarkStrokeBones(session, owner.Id, tools);
                        tools.StrokeWritesAllBones = false;
                    }
                }
            }
            finally
            {
                session.EndOwnerWeightEvent();
                if (sharedHit) session.ClearSharedBrushHit();
                if (fillPress) session.ClearFillPress();
                if (pooled) session.WeightBrushReach.Pooled.Clear();
                // A stroke that ended this event, or a press no mesh took (every active group
                // locked, say), leaves no reach behind: the snapshot goes back now, and the next
                // press measures its own.
                if (brush && session.WeightBrushReach.IsLive && !AnyOwnerStrokeActive()) session.WeightBrushReach.End();
                // The stroke or fill over (or none started): the groups it added and left empty go again.
                if (MissingBoneGroups.Pending && !WeightToolOpen(session)) MissingBoneGroups.AfterStroke(session);
                // Every owner whose stroke finished this event is rebuilt once, here.
                session.FlushOwnerSkinSync();
            }
            return consumed;
        }

        /// <summary>
        /// THE WEIGHT BRUSHES' REACH (stage 5, SculptTools/WeightBrushReach.cs), measured once per
        /// pointer event over every mesh, here, before any mesh view opens. Each mesh's brush runs
        /// in its own view, where only that mesh's indices exist, so it cannot measure the session's
        /// picture itself; it reads its share instead.
        ///
        /// | Event | What is measured |
        /// |---|---|
        /// | A press with a hit | Begin, then the ball around the hit on the combined surface |
        /// | A drag, "Paint across meshes" on | The ball around the hit on the combined surface; a miss keeps the last tick's parts |
        /// | A drag, "Paint across meshes" off | The ball around the hit on the stroking mesh's own surface, raycast as its view would raycast it (D2 = i; <see cref="MeshEditorSession.RaycastPictureOfMesh"/>); a miss keeps the last parts. That hit is returned, and the stroking mesh's brush takes it instead of raycasting again |
        /// | A held repaint, a release, anything else | Nothing: a held Smooth repeats the last tick's parts |
        ///
        /// One mesh is left to its brush, which makes the same calls itself, as Erase does. A click
        /// while the brush radius, strength or target is being adjusted (F) only confirms the
        /// adjustment, and the Scene view handler takes it before this dispatcher runs
        /// (<see cref="ConfirmsBrushAdjust"/>), so nothing is measured for it.
        /// </summary>
        /// <returns>Whether the stroking mesh's own surface was raycast (<paramref name="ownHit"/>, hit or miss).</returns>
        static bool MeasureWeightReach(MeshEditorSession session, bool isPress, BVHHit sessionHit, int strokingMesh, Ray worldRay, out BVHHit ownHit)
        {
            ownHit = default;
            if (session.EditSet.Owners.Count < 2 || session.SculptBrush.IsAdjusting) return false;
            WeightBrushReach reach = session.WeightBrushReach;
            if (isPress)
            {
                // A press that hits nothing starts no stroke, and a stroke still running keeps its reach.
                if (sessionHit.Valid && reach.Begin(session)) reach.Measure(session, sessionHit);
                return false;
            }
            if (!reach.IsLive) return false;
            if (strokingMesh < 0)
            {
                reach.Measure(session, sessionHit);
                return false;
            }
            ownHit = session.RaycastPictureOfMesh(strokingMesh, worldRay);
            reach.Measure(session, ownHit);
            return true;
        }

        static readonly List<int> _averaging = new List<int>();

        /// <summary>
        /// The tick's averages over every mesh whose Average brush runs it (PooledAverages): at a press, every mesh that paints
        /// a group ("Paint across meshes" off: the mesh hit); on a drag, every mesh whose stroke runs. Average All (Shift at
        /// the press) also adds the bones the average holds to the reached meshes that lack them, but not with Ctrl, which
        /// takes every group to 0. False when nothing ran.
        /// </summary>
        static bool GatherAverages(MeshEditorSession session, bool isPress, bool shift, bool ctrl, bool underCursorOnly, int hitOwner)
        {
            WeightBrushReach reach = session.WeightBrushReach;
            if (!PooledAverages.AcrossMeshes || !reach.IsLive || session.EditSet.Owners.Count < 2) return false;
            if (isPress) reach.Pooled.BeginStroke();
            bool all = isPress && shift;
            _averaging.Clear();
            foreach (MeshEditOwner owner in session.EditSet.Owners)
            {
                if (!owner.Editable || !owner.Visible || owner.Id >= reach.MeshCount || !PaintsAGroup(session, owner.Id)) continue;
                if (isPress)
                {
                    if (underCursorOnly && owner.Id != hitOwner) continue;
                }
                else
                {
                    if (!_ownerWeightTools.TryGetValue(owner.Id, out OwnerWeightTools tools) || !tools.Average.IsDragging) continue;
                    all = tools.Average.EffectiveMode == WeightPaintMode.AverageAll;
                }
                _averaging.Add(owner.Id);
            }
            if (_averaging.Count == 0) return false;
            reach.Pooled.Gather(session, all, _averaging, reach);
            if (all && !ctrl) reach.Pooled.AddMissing(session, _averaging, reach);
            return true;
        }

        /// <summary>The one mesh whose brush for <paramref name="tool"/> is stroking, or -1 when none or several are.</summary>
        static int TheStrokingMesh(EditorTool tool)
        {
            int stroking = -1;
            foreach (var pair in _ownerWeightTools)
            {
                WeightPaintBrushTool brushTool = pair.Value.BrushFor(tool);
                if (brushTool == null || !brushTool.IsDragging) continue;
                if (stroking >= 0) return -1;
                stroking = pair.Key;
            }
            return stroking;
        }

        /// <summary>The weight brush of <paramref name="ownerId"/>'s mesh for the active tool, once a stroke has created it. For tests.</summary>
        internal static WeightPaintBrushTool OwnerWeightBrush(int ownerId, EditorTool tool)
            => _ownerWeightTools.TryGetValue(ownerId, out var tools) ? tools.BrushFor(tool) : null;

        /// <summary>The weight tools that paint around a brush hit.</summary>
        internal static bool IsWeightBrush(EditorTool tool) =>
            tool == EditorTool.WeightPaintDraw || tool == EditorTool.WeightPaintSmooth ||
            tool == EditorTool.WeightPaintAverage || tool == EditorTool.WeightPaintSmoothAll ||
            tool == EditorTool.WeightPaintRestore;

        // A press that can start a stroke, or a brush drag while one is running. Presses with Alt
        // orbit the camera and other buttons never paint, so they need no raycast. With "Paint
        // across meshes" off a drag still needs the ray: the brushes' reach is measured on the
        // stroking mesh's own surface (RunOwnerWeightEvent then skips the combined raycast).
        /// <summary>
        /// Where a fill press lands, in edit space: its hit on the combined surface, or, a press beside every mesh (a Gradient
        /// is often started off the surface), the point of the ray nearest the meshes' middle, so the side of the screen it
        /// was pressed on still decides for every mesh (the review, 2026-11-29: each mesh fell back to its own side).
        /// </summary>
        static BVHHit FillPressHit(MeshEditorSession session, BVHHit hit, Ray worldRay)
        {
            if (hit.Valid) return hit;
            EditableMeshData data = session.EditData;
            if (data?.WeldedPositions == null || data.Weld == null || data.Weld.WeldedCount == 0) return hit;
            var bounds = new Bounds(data.WeldedPositions[0], Vector3.zero);
            for (int w = 1; w < data.Weld.WeldedCount; w++) bounds.Encapsulate(data.WeldedPositions[w]);
            Vector3 middle = data.LocalToWorld.MultiplyPoint3x4(bounds.center);
            float along = Vector3.Dot(middle - worldRay.origin, worldRay.direction);
            Vector3 nearest = worldRay.origin + worldRay.direction * Mathf.Max(0f, along);
            return new BVHHit { Valid = true, ClosestPoint = data.WorldToLocal.MultiplyPoint3x4(nearest), TriangleIndex = -1, NearestVertexOriginal = -1 };
        }

        /// <summary>Gradient and Line Fill: they paint the side their press lands on and mirror the other (MeshEditorSession.SetFillPress).</summary>
        static bool IsFillWithSides(EditorTool tool) => tool == EditorTool.WeightGradientFill || tool == EditorTool.WeightLineFill;

        static bool NeedsSharedHit(Event input, bool brush, bool underCursorOnly)
        {
            if (!brush && !underCursorOnly) return false;
            if (input.type == EventType.MouseDown) return input.button == 0 && !input.alt;
            if (input.type != EventType.MouseDrag || !brush) return false;
            return AnyOwnerStrokeActive();
        }
    }
}
