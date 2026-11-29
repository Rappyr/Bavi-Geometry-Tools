using BaviGeometry.Common;
using System.Collections.Generic;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.SculptTools
{
    /// <summary>
    /// THE WEIGHT BRUSHES: Draw, Smooth, Average, Smooth All (also Smooth with Shift), Average All
    /// (Average with Shift, 2026-11-22), Restore (every bone group it touches since 2026-11-29; the
    /// active group alone with Shift, see <see cref="RestoresAllBones"/>). One
    /// instance per mode; with several meshes, one per mode
    /// per mesh, each run inside its mesh's own view (MeshEditorSceneViewHandler.Owners.cs).
    ///
    /// WHAT A TICK PAINTS (stage 5, Docs/21-two-spaces.md). The brush does not measure. Its reach
    /// is the session's <see cref="WeightBrushReach"/>: the vertices drawn inside the ring, in
    /// world units, and the vertices that take their weight across each live mirror plane,
    /// carried through the session's maps, cut per mesh. A tick walks this mesh's share
    /// (<see cref="WeightParts"/>): the direct part, then each carried part, in that order.
    ///
    /// | Session | Who measures the reach |
    /// |---|---|
    /// | One mesh | This brush: Begin and Measure at the press, Measure on every drag, End at the release, as Erase does |
    /// | Several meshes | The dispatcher, once per pointer event, before any mesh view opens; each mesh's brush reads its own share |
    ///
    /// WHAT DID NOT MOVE. The value code of every mode, the pass order, the copies each pass reads
    /// (Smooth and Average read the weights from the start of the tick; the counterpart group is
    /// copied at its own pass), the counterpart choice and its locked fallback, the normalisation
    /// sets and their order, the time step, undo, the Restore reference, and what a stroke's end
    /// commits. Each pass walks a part where it used to measure a ball; the golden master
    /// (WeightBrushGoldenMasterTests, GM-2) feeds this walk the old brush's balls and gets the old
    /// brush's weights bit for bit.
    ///
    /// WHAT MOVED ON PURPOSE AFTER STAGE 5 (the owner's decision D-d, 2026-10-16; page 21's D4
    /// and D5). Two quirks the golden master's legacy copy still records were fixed:
    ///
    /// | Quirk | Before | Now |
    /// |---|---|---|
    /// | Q2 | A mirrored Restore pulled the counterpart group toward the ACTIVE group's reference, which overwrote the counterpart's weights with the other side's | The counterpart goes back toward its own reference (<see cref="RestoreReferenceOf"/>) |
    /// | Q4 | On one mesh, Smooth All and Restore All under a mask group changed bone groups, yet the stroke's end and a cancel never committed them, so the skin the save writes kept the old weights | The end commits the bones whenever the stroke wrote them (<see cref="EndStroke"/>), and a single-mesh cancel ends the stroke as its release would (<see cref="CancelDrag(MeshEditorSession)"/>) |
    /// | Q7 (2026-11-28, the owner) | Where the stroke and a mirror part both reached a vertex, each part painted and normalized after the other: a center bone was painted twice, and of an L/R pair the mirrored side won ("the mirrored side takes dominance … instead of blending/averaging") | Parts into the same group are merged, each vertex once at its stronger strength; an L/R pair is normalized together where both sides reach (the owner's "Blend both"). Average All keeps its two averages, one per side |
    ///
    /// FAILING CLOSED. A press that finds no measured reach paints nothing, records no undo step
    /// and starts no stroke, with one [Mesh Editor] line: inside a mesh view when the dispatcher
    /// measured nothing for this press, or on a session of several meshes outside the views. The
    /// old fallback, a ball in the mesh's own bind space around a hit carried in rigidly, is the
    /// defect stage 5 removes (rows B8 and B11).
    /// </summary>
    public class WeightPaintBrushTool
    {
        const double ContinuousSmoothTickInterval = 1d / 60d;
        const float DefaultBrushDeltaTime = 1f / 60f;

        readonly WeightPaintMode _mode;
        WeightPaintMode _effectiveMode; // resolved per-stroke (Smooth + Shift => SmoothAll); Restore's groups: RestoresAllBones
        internal bool IsDragging => _isDragging;
        bool _isDragging;

        // Whether this stroke has reached the mesh yet: some tick's parts held a vertex of it. A
        // mesh the brush never reached took no writes, so its stroke end must not rebuild its skin
        // or mark it unsaved. A mesh whose box the ring touches with no vertex inside it is not
        // reached (quirk Q6 of the old box test).
        bool _strokeReached;
        bool _captureRestoreOnReach;
        // One mesh: this stroke began the session's reach, so it measures every drag and ends the
        // reach at its release. With several meshes the dispatcher does both.
        bool _measuresTheReach;

        // Restore brush: reference weights to revert toward. _restoreSnapshot is
        // the active group's reference; _restoreAllSnapshots (every bone group: RestoresAllBones) is
        // the whole name-keyed dictionary. Both come from session.PaintRestoreSnapshots, and so
        // does the X counterpart's own reference, looked up at its pass (RestoreReferenceOf).
        float[] _restoreSnapshot;
        Dictionary<string, float[]> _restoreAllSnapshots;

        bool _lastCtrlHeld;
        double _lastPaintTime = -1d;

        public WeightPaintBrushTool(WeightPaintMode mode) { _mode = mode; _effectiveMode = mode; }

        public void CancelDrag()
        {
            // The reach is the session's: every cancel site drops it too
            // (MeshEditorSceneViewHandler.CancelOwnerWeightDrags), for one mesh as for several.
            ClearStrokeState();
        }

        /// <summary>
        /// The single-mesh cancel (MeshEditorSceneViewHandler.CancelAllDrags and
        /// CancelAllDragsExceptLineFill: focus loss, a key, the mouse leaving the Scene view). A
        /// cancelled stroke keeps what it painted, so it ends as its release would and commits what
        /// it wrote; dropped without that, its bone groups would disagree with the skin the save
        /// writes, and nothing would mark them (Q4). With several meshes the dispatcher marks a
        /// cancelled stroke's skin itself (CancelOwnerWeightDrags), and its brushes take
        /// <see cref="CancelDrag()"/>. With no session, or no stroke, this only forgets the stroke.
        /// </summary>
        internal void CancelDrag(MeshEditorSession session)
        {
            VertexGroup group = session?.VertexGroups?.ActiveGroup;
            if (_isDragging && group != null) EndStroke(session, group);
            else ClearStrokeState();
        }

        public void OnSceneGUI(MeshEditorSession session, SceneView sceneView, Event evt)
        {
            var group = session.VertexGroups?.ActiveGroup;
            if (group == null || group.IsLocked) return;

            var brush = session.SculptBrush;

            if (brush.IsAdjusting)
            {
                HandleAdjustMode(session, sceneView, evt, brush);
                return;
            }

            // Auto-enable weight visualization
            if (!session.ShowGroupWeights)
            {
                session.ShowGroupWeights = true;
                session.MarkOverlayDirty();
            }

            if (_isDragging && IsContinuousSmoothMode() && evt.type == EventType.Repaint)
            {
                RepaintTick(session, EditorClock.Now());
                sceneView?.Repaint();
                return;
            }

            if (evt.type == EventType.MouseDown && evt.button == 0 && !evt.alt)
            {
                BVHHit hit = session.RaycastWeightBrush(evt.mousePosition, sceneView);
                if (hit.Valid)
                {
                    Press(session, hit, evt.shift, evt.control, EditorClock.Now());
                    evt.Use();
                    sceneView?.Repaint();
                }
                return;
            }

            if (evt.type == EventType.MouseDrag && _isDragging)
            {
                BVHHit hit = session.RaycastWeightBrush(evt.mousePosition, sceneView);
                if (hit.Valid)
                    Drag(session, hit, evt.control, EditorClock.Now());
                evt.Use();
                sceneView?.Repaint();
                return;
            }

            if (evt.type == EventType.MouseUp && evt.button == 0 && _isDragging)
            {
                Release(session);
                sceneView?.Repaint();
                evt.Use();
            }
        }

        // ── The stroke, after the raycast ──
        // OnSceneGUI above is the editor's only caller; the multi-mesh dispatcher's test seam
        // (MeshEditorSceneViewHandler.WeightBrushEvent) calls the same four methods, so a test or
        // benchmark runs exactly what a mouse event runs. The hit is what RaycastWeightBrush
        // returns. On one mesh it is the session's raycast of the picture, and the brush measures
        // its reach around it. Inside a mesh view it is the dispatcher's hit carried into the mesh:
        // the combined surface's with "Paint across meshes" on; with it off, at a press this mesh's
        // own raycast of its surface (no hit is shared then), on a drag the stroking mesh's own
        // surface, raycast once by the dispatcher for the reach. Either way it only says that the
        // cursor is on the surface: the dispatcher has already measured.

        /// <summary>The press. Shift turns Smooth into Smooth All and Average into Average All; for Restore see <see cref="RestoresAllBones"/>.</summary>
        internal void Press(MeshEditorSession session, BVHHit hit, bool shift, bool ctrl, double now)
        {
            if (!HasPaintableGroup(session)) return;
            WeightBrushReach reach = session.WeightBrushReach;
            bool oneMesh = !session.InOwnerContext && session.EditSet.Owners.Count < 2;
            if (!oneMesh && !(session.InOwnerContext && reach.IsLive))
            {
                RefuseThePress(session);
                return;
            }
            if (oneMesh)
            {
                // One mesh is a session of one mesh: the brush makes the dispatcher's calls itself,
                // as Erase does. Before the undo step, so a press Begin refuses records none;
                // Begin writes its own line when it refuses.
                if (!reach.Begin(session)) return;
                reach.Measure(session, hit);
            }
            PressWith(session, PartsHere(session), shift, ctrl, now);
            _measuresTheReach = oneMesh;
        }

        /// <summary>One mouse-move of a running stroke.</summary>
        internal void Drag(MeshEditorSession session, BVHHit hit, bool ctrl, double now)
        {
            if (!_isDragging) return;
            // A miss keeps the last tick's parts, as the dispatcher's does.
            if (_measuresTheReach) session.WeightBrushReach.Measure(session, hit);
            DragWith(session, PartsHere(session), ctrl, now);
        }

        /// <summary>
        /// A repaint while a Smooth stroke is held still: it keeps smoothing the last tick's
        /// parts, with the held time step. It never measures: the cursor has not moved.
        /// </summary>
        internal void RepaintTick(MeshEditorSession session, double now)
        {
            if (HeldTickDue(now, out float heldDt))
                ApplyPaint(session, PartsHere(session), _lastCtrlHeld, heldDt);
        }

        /// <summary>The release.</summary>
        internal void Release(MeshEditorSession session)
        {
            if (!_isDragging) return;
            bool measured = _measuresTheReach;
            var group = session.VertexGroups?.ActiveGroup;
            if (group == null) ClearStrokeState();
            else EndStroke(session, group);
            // One mesh: the stroke's reach ends with it and its copy of the picture goes back to
            // the session. With several meshes the dispatcher ends it after every brush released.
            if (measured) session.WeightBrushReach.End();
        }

        void EndStroke(MeshEditorSession session, VertexGroup group)
        {
            bool reached = _strokeReached;
            // Before ClearStrokeState, which forgets the mode and Restore All's reference.
            bool wroteAllBones = WritesAllBones;
            ClearStrokeState();
            // Every mesh's dabs are done by now: the first brush released says it for the whole stroke.
            session.ReportNormalizeKept();
            if (!reached) return;

            // Smooth All and Restore All write every unlocked bone group whatever the active group
            // is, so under a mask group they commit the bones too. Committing only for an active
            // bone group left the skin the save writes on the old weights, never marked (Q4).
            if (group.Type == VertexGroupType.Bone || wroteAllBones)
                session.CommitBoneWeightChanges();
            if (group.Type != VertexGroupType.Bone)
                session.VertexGroups.IsDirty = true;

            session.MarkOverlayDirty();
        }

        /// <summary>
        /// This stroke writes every unlocked bone group: Smooth All (the tool, or Smooth pressed
        /// with Shift), Average All (Average pressed with Shift) or Restore of every bone group
        /// (<see cref="RestoresAllBones"/>, with a reference to restore to).
        /// </summary>
        bool WritesAllBones => _effectiveMode == WeightPaintMode.SmoothAll
            || _effectiveMode == WeightPaintMode.AverageAll
            || (_effectiveMode == WeightPaintMode.Restore && _restoreAllSnapshots != null);

        /// <summary>A stroke is running and has reached this mesh at least once.</summary>
        internal bool StrokeReached => _isDragging && _strokeReached;

        /// <summary>The running stroke's mode (Average pressed with Shift is Average All): the dispatcher pools its averages.</summary>
        internal WeightPaintMode EffectiveMode => _effectiveMode;

        void ClearStrokeState()
        {
            _isDragging = false;
            _restoreSnapshot = null;
            _restoreAllSnapshots = null;
            _lastPaintTime = -1d;
            _strokeReached = false;
            _captureRestoreOnReach = false;
            _measuresTheReach = false;
        }

        bool IsContinuousSmoothMode()
        {
            return _effectiveMode == WeightPaintMode.Smooth
                || _effectiveMode == WeightPaintMode.SmoothAll;
        }

        /// <summary>An active group that is not locked: without one the brush ignores every event, its adjust branch included.</summary>
        internal static bool HasPaintableGroup(MeshEditorSession session)
        {
            var group = session.VertexGroups?.ActiveGroup;
            return group != null && !group.IsLocked;
        }

        /// <summary>
        /// This mesh's share of the stroke's last measured tick: the session's reach cut for the
        /// mesh whose view is open, or all of it on one mesh. Empty (nothing to paint) when no
        /// reach is live.
        /// </summary>
        static WeightParts PartsHere(MeshEditorSession session)
        {
            WeightBrushReach reach = session.WeightBrushReach;
            int owner = session.InOwnerContext ? session.FocusedOwnerId : 0;
            return reach.IsLive && owner < reach.MeshCount ? reach.PartsOf(owner) : default;
        }

        /// <summary>
        /// One line, once per weight event of several meshes, for a press that finds no reach:
        /// the same press reaches every mesh's brush, and one refusal is enough to say why.
        /// </summary>
        static void RefuseThePress(MeshEditorSession session)
        {
            if (!session.FirstWeightRefusalOfThisEvent()) return;
            Debug.LogWarning(session.InOwnerContext
                ? "[Mesh Editor] A weight brush was pressed inside a mesh view with no reach measured for this press, so it paints nothing. A weight stroke's reach is measured once over every mesh, before the mesh views open."
                : $"[Mesh Editor] A weight brush was pressed on a session of {session.EditSet.Owners.Count} meshes outside the mesh views, so it paints nothing. Each mesh's brush runs in its own view and paints the reach measured over every mesh.");
        }

        // ── The steps of a stroke, shared with the test seam below ──

        /// <summary>The press after its reach: the mode, the undo step, the Restore setup, then the first tick.</summary>
        void PressWith(MeshEditorSession session, WeightParts parts, bool shift, bool ctrl, double now)
        {
            var group = session.VertexGroups.ActiveGroup;

            // Shift+LMB in Smooth mode => smooth all bone groups
            // Shift+LMB in Average mode => average all bone groups (2026-11-22)
            // Restore: every bone group it touches, Shift the active group alone (RestoresAllBones, 2026-11-29)
            _effectiveMode = _mode;
            if (_mode == WeightPaintMode.Smooth && shift)
                _effectiveMode = WeightPaintMode.SmoothAll;
            if (_mode == WeightPaintMode.Average && shift)
                _effectiveMode = WeightPaintMode.AverageAll;

            session.RecordUndo(_effectiveMode switch
            {
                WeightPaintMode.Draw => "Paint Weight Draw",
                WeightPaintMode.Average => "Paint Weight Average",
                WeightPaintMode.AverageAll => "Paint Weight Average All",
                WeightPaintMode.SmoothAll => "Paint Weight Smooth All",
                WeightPaintMode.Restore => "Paint Weight Restore",
                _ => "Paint Weight Smooth"
            });

            // Non-Restore modes: capture original weights ONCE as the restore
            // reference so the Restore brush always reverts to the pristine state.
            // Taken when the brush first reaches this mesh, still before any write:
            // with several meshes most of them are never reached by a given stroke.
            _restoreSnapshot = null;
            _restoreAllSnapshots = null;
            _captureRestoreOnReach = _mode != WeightPaintMode.Restore;
            if (_mode == WeightPaintMode.Restore)
            {
                // Restore mode: read reference from session (name-keyed).
                if (session.PaintRestoreSnapshots != null)
                {
                    if (RestoresAllBones(group, shift) && session.VertexGroups != null)
                    {
                        _restoreAllSnapshots = session.PaintRestoreSnapshots;
                    }
                    else
                    {
                        _restoreSnapshot = RestoreReferenceOf(session, group);
                    }
                }
            }

            _isDragging = true;
            _lastCtrlHeld = ctrl;
            ApplyPaint(session, parts, ctrl, ConsumePaintDeltaTime(now));
        }

        /// <summary>
        /// Does a Restore press put back every unlocked bone group it touches, or only the active group (and, across X, its
        /// partner)? The owner (2026-11-29): Restore should restore "the entirety of what it touches ... unless very
        /// intentionally used in a single group because otherwise normalization will be combatting you": restoring one
        /// bone while Auto-normalize keeps the vertex summing to 1 could not take back weight a fill or a stroke gave it
        /// (a lone 1 stayed). So with a bone group active, Restore restores every bone group and Shift the active one
        /// alone; with a mask or another non-bone group active, Restore restores that group and Shift the bones, as before.
        /// </summary>
        internal static bool RestoresAllBones(VertexGroup active, bool shift)
            => active != null && active.Type == VertexGroupType.Bone ? !shift : shift;

        void DragWith(MeshEditorSession session, WeightParts parts, bool ctrl, double now)
        {
            _lastCtrlHeld = ctrl;
            ApplyPaint(session, parts, ctrl, ConsumePaintDeltaTime(now));
        }

        bool HeldTickDue(double now, out float heldDt)
        {
            heldDt = 0f;
            return _isDragging && IsContinuousSmoothMode() && TryConsumeContinuousPaintDeltaTime(now, out heldDt);
        }

        /// <summary>Which step of a stroke <see cref="ApplyPartsForTest"/> runs.</summary>
        internal enum TestStep { Press, Drag, Repaint }

        /// <summary>
        /// GM-2's seam (stage 5, Tests/Editor/MeshEditor/WeightBrushGoldenMasterTests.cs): one step
        /// of a stroke exactly as <see cref="Press"/>, <see cref="Drag"/> or
        /// <see cref="RepaintTick"/> runs it — the group check, the mode, the undo step and the
        /// Restore setup at the press, the time step, the reached flag and the Restore capture —
        /// over parts the test hands in instead of the session's reach. Fed the old brush's balls
        /// (Tests/Fixtures/LegacyWeightParts), it must paint what the old brush painted, bit for
        /// bit: that proves the value code moved unchanged, whatever the reach now measures.
        /// </summary>
        internal void ApplyPartsForTest(MeshEditorSession session, TestStep step, WeightParts parts, bool shift, bool ctrl, double now)
        {
            switch (step)
            {
                case TestStep.Press:
                    if (HasPaintableGroup(session)) PressWith(session, parts, shift, ctrl, now);
                    break;
                case TestStep.Drag:
                    if (_isDragging) DragWith(session, parts, ctrl, now);
                    break;
                default:
                    if (HeldTickDue(now, out float heldDt)) ApplyPaint(session, parts, _lastCtrlHeld, heldDt);
                    break;
            }
        }

        float ConsumePaintDeltaTime(double now)
        {
            if (_lastPaintTime < 0d)
            {
                _lastPaintTime = now;
                return DefaultBrushDeltaTime;
            }

            float dt = Mathf.Clamp((float)(now - _lastPaintTime), 0.005f, 0.05f);
            _lastPaintTime = now;
            return dt;
        }

        bool TryConsumeContinuousPaintDeltaTime(double now, out float dt)
        {
            dt = 0f;
            double elapsed = _lastPaintTime < 0d ? ContinuousSmoothTickInterval : now - _lastPaintTime;
            if (elapsed < ContinuousSmoothTickInterval)
                return false;

            _lastPaintTime = now;
            dt = Mathf.Clamp((float)elapsed, 0.005f, 0.05f);
            return true;
        }

        // ── One tick ──
        //
        // Every pass below is the old pass with its ball replaced by a part. Each part entry is a
        // vertex of this mesh (its own welded index) with its falloff weight: inside the ring for
        // the direct part, the direct weight of the vertex it takes the mirror from for a carried
        // part. Side Lock X has already dropped the far side from every part. Every entry is
        // written, so the set a pass writes is its part, which is also the set the Taubin μ pass
        // walks (it used to walk the tick's written set filtered by distance to the pass's centre:
        // the same vertices). An index outside this mesh's groups is skipped; the cut per mesh
        // never makes one (FootprintSlices.Split).

        void ApplyPaint(MeshEditorSession session, WeightParts parts, bool ctrlHeld, float dt)
        {
            var group = session.VertexGroups?.ActiveGroup;
            if (group == null || group.IsLocked) return;

            // Reached: a vertex of this mesh is in this tick's reach. Not the old box test, which
            // also counted a mesh whose box the ring touched with no vertex inside it (Q6).
            if (parts.IsEmpty) return;
            _strokeReached = true;
            if (_captureRestoreOnReach)
            {
                _captureRestoreOnReach = false;
                if (session.PaintRestoreSnapshots == null)
                    session.PaintRestoreSnapshots = WeightPaintBlendUtility.CaptureRestoreSnapshots(session);
            }
            EditableMeshData data = session.EditData;
            SculptBrushSettings brush = session.SculptBrush;
            float strength = brush.Strength;

            // For smooth/average modes, snapshot weights before applying
            float[] snapshot = null;
            if (_effectiveMode == WeightPaintMode.Smooth || _effectiveMode == WeightPaintMode.Average)
                snapshot = (float[])group.Weights.Clone();

            // For SmoothAll mode, snapshot all unlocked bone groups
            Dictionary<VertexGroup, float[]> allSnapshots = null;
            List<VertexGroup> smoothAllGroups = null;
            if (_effectiveMode == WeightPaintMode.SmoothAll && session.VertexGroups != null)
            {
                allSnapshots = new Dictionary<VertexGroup, float[]>();
                smoothAllGroups = new List<VertexGroup>();
                foreach (var g in session.VertexGroups.Groups)
                {
                    if (g.Type == VertexGroupType.Bone && !g.IsLocked)
                    {
                        allSnapshots[g] = (float[])g.Weights.Clone();
                        smoothAllGroups.Add(g);
                    }
                }
            }

            // Track affected vertices for bone normalization
            var affected = new HashSet<int>();
            _lowered.Clear();

            if (_effectiveMode == WeightPaintMode.Restore && _restoreAllSnapshots != null)
            {
                // Restore of every bone group (RestoresAllBones): restore all bone groups toward their pre-stroke
                // snapshots. Resolve the live VertexGroup objects whose names are
                // in the (name-keyed) snapshot dictionary.
                var restoreGroups = new List<VertexGroup>();
                if (session.VertexGroups != null)
                {
                    foreach (var g in session.VertexGroups.Groups)
                    {
                        // A bone group missing from the reference was added after it, at zero (RestoreReferenceOf).
                        if (g != null && g.Type == VertexGroupType.Bone && !g.IsLocked
                            && !string.IsNullOrEmpty(g.Name))
                            restoreGroups.Add(g);
                    }
                }
                // The parts carried across each live plane go to the same groups: merged with the direct part, each
                // vertex restored once at its stronger strength (2026-11-28; before, a vertex two parts reached went twice).
                if (CombineMirrorPartsOneAfterAnother)
                    foreach (Footprint part in PartsOneAfterAnother(parts))
                        PaintRestoreAllPart(part, restoreGroups, _restoreAllSnapshots, data, strength, dt, session, affected);
                else
                    PaintRestoreAllPart(MergedWithEveryCarried(parts), restoreGroups, _restoreAllSnapshots, data,
                        strength, dt, session, affected);

                if (session.AutoNormalize && affected.Count > 0)
                    NormalizeBoneWeights(session, affected);
            }
            else if (_effectiveMode == WeightPaintMode.AverageAll)
            {
                // AverageAll: every unlocked bone group toward its own average under the brush
                var averageGroups = new List<VertexGroup>();
                if (session.VertexGroups != null)
                    foreach (var g in session.VertexGroups.Groups)
                        if (g.Type == VertexGroupType.Bone && !g.IsLocked) averageGroups.Add(g);
                PaintAverageAllParts(parts, averageGroups, data, strength, dt, ctrlHeld, session, affected);

                // Normalize all affected, no group first: every group took its own share
                if (session.AutoNormalize && affected.Count > 0)
                    NormalizeBoneWeights(session, affected);
            }
            else if (_effectiveMode == WeightPaintMode.SmoothAll && smoothAllGroups != null)
            {
                // SmoothAll: smooth every unlocked bone group simultaneously
                // The parts carried across each live plane go to the same groups: merged with the direct part, each
                // vertex smoothed once at its stronger strength (2026-11-28; before, a vertex two parts reached went twice).
                if (CombineMirrorPartsOneAfterAnother)
                    foreach (Footprint part in PartsOneAfterAnother(parts))
                        PaintSmoothAllPart(part, smoothAllGroups, allSnapshots, data, strength, dt, ctrlHeld, session, affected);
                else
                    PaintSmoothAllPart(MergedWithEveryCarried(parts), smoothAllGroups, allSnapshots, data,
                        strength, dt, ctrlHeld, session, affected);

                // Normalize all affected
                if (session.AutoNormalize && affected.Count > 0)
                    NormalizeBoneWeights(session, affected);
            }
            else if (CombineMirrorPartsOneAfterAnother)
                PaintGroupPartsOneAfterAnother(session, parts, group, snapshot, data, strength, dt, ctrlHeld, brush, affected);
            else
            {
                // Where the stroke and its mirror meet (2026-11-28, the owner: "the mirrored side takes dominance overriding
                // the overlapping section instead of blending/averaging between the two sides"; the owner's pick "Blend
                // both"). Until then each part was painted and normalized after the other: a center bone was painted twice
                // where its two parts met, and a left/right pair was normalized side by side, the mirror's first, so the
                // active bone then kept only what was left (UpperLeg.L 0.158, UpperLeg.R 0.283 on the center line).
                //
                // | Part | Now |
                // |---|---|
                // | The mirror into the active group itself (Y, Z; X for a center bone, its own mirror) | Merged with the direct part: each vertex once, at the stronger of its two strengths, as by one brush |
                // | The X mirror into the active bone's partner | Painted into the partner, as before; where both sides reach a vertex, the two bones are normalized together (both kept, the others make room) |
                SplitSingleGroupParts(session.VertexGroups, parts, _ownGroupParts, out VertexGroup pairGroup, out Footprint pairPart);

                PaintPart(Merged(parts.Direct, _ownGroupParts), group, snapshot, _restoreSnapshot, data,
                    strength, dt, ctrlHeld, brush, session, affected, PooledAverages.OwnSlot);

                HashSet<int> pairAffected = null;
                if (pairPart != null)
                {
                    float[] pairSnapshot = (_effectiveMode == WeightPaintMode.Smooth || _effectiveMode == WeightPaintMode.Average)
                        ? (float[])pairGroup.Weights.Clone() : null;
                    // Restore takes the counterpart back toward ITS OWN reference. The active group's, read here until
                    // D-d, pulled it toward the other side's weights and lost its own (Q2).
                    float[] pairReference = _effectiveMode == WeightPaintMode.Restore ? RestoreReferenceOf(session, pairGroup) : null;
                    pairAffected = new HashSet<int>();
                    PaintPart(pairPart, pairGroup, pairSnapshot, pairReference, data,
                        strength, dt, ctrlHeld, brush, session, pairAffected, PooledAverages.PartnerSlot);
                }

                if (session.AutoNormalize)
                {
                    bool ownBone = group.Type == VertexGroupType.Bone;
                    bool pairBone = pairGroup != null && pairGroup.Type == VertexGroupType.Bone && pairAffected.Count > 0;
                    if (ownBone && pairBone)
                    {
                        // Each vertex once: by the side that reached it, or by both together.
                        _both.Clear();
                        foreach (int w in affected) if (pairAffected.Contains(w)) _both.Add(w);
                        affected.ExceptWith(_both);
                        pairAffected.ExceptWith(_both);
                        if (affected.Count > 0) NormalizeBoneWeights(session, affected, group, _lowered);
                        if (pairAffected.Count > 0) NormalizeBoneWeights(session, pairAffected, pairGroup, _lowered);
                        if (_both.Count > 0) NormalizeBoneWeightsTogether(session, _both, group, pairGroup, _lowered);
                        affected.UnionWith(_both);
                    }
                    else
                    {
                        if (ownBone && affected.Count > 0) NormalizeBoneWeights(session, affected, group, _lowered);
                        if (pairBone) NormalizeBoneWeights(session, pairAffected, pairGroup, _lowered);
                    }
                }
            }

            // Mark GPU dirty for live feedback
            session.MarkOverlayDirty();
        }

        /// <summary>
        /// One part into one group: Draw, Smooth, Average or Restore (the old PaintAtCenter, its
        /// ball replaced by <paramref name="part"/>; the value code is the old code).
        /// <paramref name="restoreReference"/> is <paramref name="group"/>'s own Restore
        /// reference, or null for none: Restore then leaves the weight where it is.
        /// </summary>
        void PaintPart(Footprint part, VertexGroup group, float[] snapshot, float[] restoreReference,
            EditableMeshData data, float strength, float dt, bool ctrlHeld, SculptBrushSettings brush,
            MeshEditorSession session, HashSet<int> affected, int poolSlot = -1)
        {
            int count = part != null ? part.Count : 0;
            int limit = Mathf.Min(group.Weights.Length, data.Weld.WeldedCount);
            WeightBlendMode blendMode = WeightPaintBlendUtility.ResolveMode(brush, ctrlHeld);

            // Average mode: two-pass — gather weighted average, then apply
            if (_effectiveMode == WeightPaintMode.Average)
            {
                float weightedSum = 0f, falloffSum = 0f;
                var hits = new List<(int w, float falloff)>();

                // In the part's entry order: the sum's last bits depend on it.
                for (int i = 0; i < count; i++)
                {
                    int w = part.Welded[i];
                    if ((uint)w >= (uint)limit) continue;
                    float f = part.Weight[i];
                    weightedSum += snapshot[w] * f;
                    falloffSum += f;
                    hits.Add((w, f));
                }

                if (falloffSum < 1e-6f || hits.Count == 0) return;
                float avg = weightedSum / falloffSum;
                // Several meshes: the average of every mesh under the brush (PooledAverages), not this mesh's alone.
                if (poolSlot >= 0 && PooledHere(session) is PooledAverages pooled && pooled.TryAverage(group, poolSlot, out float everyMesh))
                    avg = everyMesh;

                float brushSpeed = session.WeightPaintBrushSpeed;
                for (int j = 0; j < hits.Count; j++)
                {
                    int w = hits[j].w;
                    float f = hits[j].falloff;
                    float current = group.Weights[w];
                    float target = ctrlHeld ? 0f : avg;
                    float written = WeightPaintBlendUtility.ComputeBrushApproach(current, target, f, strength, dt, brushSpeed);
                    group.SetWeight(w, written);
                    if (written < current - 1e-6f) _lowered.Add(w);
                    affected.Add(w);
                }
                return;
            }

            for (int i = 0; i < count; i++)
            {
                int w = part.Welded[i];
                if ((uint)w >= (uint)limit) continue;
                float falloff = part.Weight[i];

                float current = group.Weights[w];
                float newVal;

                switch (_effectiveMode)
                {
                    case WeightPaintMode.Draw:
                        // Replace mode uses framerate-independent exponential approach
                        // with snap-to-target so the brush reaches the exact TargetWeight
                        // in ~5 ticks at default speed. Add/Subtract/Multiply convert the
                        // exponential alpha into an opacity argument to ComposeBrush so
                        // their additive semantics survive but per-frame decay is no
                        // longer asymptotic.
                        float drawSpeed = session.WeightPaintBrushSpeed;
                        if (blendMode == WeightBlendMode.Replace)
                        {
                            newVal = WeightPaintBlendUtility.ComputeBrushApproach(
                                current, brush.TargetWeight, falloff, strength, dt, drawSpeed);
                        }
                        else
                        {
                            float alphaOpacity = 1f - Mathf.Exp(-falloff * strength * dt * drawSpeed);
                            newVal = WeightPaintBlendUtility.ComposeBrush(
                                current, brush.TargetWeight, alphaOpacity, blendMode);
                        }
                        break;
                    case WeightPaintMode.Restore:
                        // Framerate-independent exponential approach toward the
                        // pre-stroke snapshot, with snap-to-target inside epsilon
                        // so values reach exact 0/1 instead of asymptoting at ~0.001.
                        float restoreTarget = restoreReference != null && (uint)w < (uint)restoreReference.Length
                            ? restoreReference[w] : current;
                        newVal = WeightPaintBlendUtility.ComputeBrushApproach(
                            current, restoreTarget, falloff, strength, dt, session.WeightPaintBrushSpeed);
                        break;
                    default: // Smooth
                        if (ctrlHeld)
                        {
                            newVal = Mathf.Lerp(current, 0f,
                                ComputeSmoothBlend(falloff, strength, dt, session.WeightPaintSmoothSpeed));
                        }
                        else
                        {
                            var algo = session.SmoothAlgorithm;
                            float sigmaRSq = 1f / (2f * session.BilateralSigmaRange * session.BilateralSigmaRange);
                            float avg = ComputeSmoothTarget(w, snapshot, data, algo, sigmaRSq);
                            newVal = Mathf.Lerp(current, avg,
                                ComputeSmoothBlend(falloff, strength, dt, session.WeightPaintSmoothSpeed));
                        }
                        break;
                }

                group.SetWeight(w, newVal);
                if (newVal < current - 1e-6f) _lowered.Add(w);
                affected.Add(w);
            }

            // Taubin μ (inflate) pass: apply to every vertex this part wrote
            if (session.SmoothAlgorithm == WeightSmoothAlgorithm.Taubin
                && !ctrlHeld && affected.Count > 0)
            {
                // Snapshot after λ step for the μ pass
                float[] muSnapshot = (float[])group.Weights.Clone();
                float mu = session.TaubinMu;
                float absMu = Mathf.Abs(mu);
                float sign = mu >= 0f ? 1f : -1f;

                for (int i = 0; i < count; i++)
                {
                    int w = part.Welded[i];
                    if ((uint)w >= (uint)limit) continue;
                    float avg = ComputeNeighborAverage(w, muSnapshot, data);
                    float current = group.Weights[w];
                    // Apply μ step with same brush-local blend factor
                    float falloff = part.Weight[i];
                    float blend = ComputeSmoothBlend(falloff, strength, dt, session.WeightPaintSmoothSpeed);
                    float delta = sign * absMu * (avg - current);
                    group.SetWeight(w, current + delta * blend);
                }
            }
        }

        /// <summary>
        /// Smooth ALL unlocked bone groups simultaneously over one part.
        /// Each group's weights are smoothed toward their own neighbor average,
        /// ensuring no single group is prioritized.
        /// </summary>
        void PaintSmoothAllPart(Footprint part, List<VertexGroup> groups,
            Dictionary<VertexGroup, float[]> snapshots, EditableMeshData data,
            float strength, float dt, bool ctrlHeld, MeshEditorSession session, HashSet<int> affected)
        {
            int count = part != null ? part.Count : 0;
            int limit = WritableCount(data, groups);

            for (int i = 0; i < count; i++)
            {
                int w = part.Welded[i];
                if ((uint)w >= (uint)limit) continue;
                float falloff = part.Weight[i];

                float blend = ComputeSmoothBlend(falloff, strength, dt, session.WeightPaintSmoothSpeed);

                var algo = session.SmoothAlgorithm;
                float sigmaRSq = 1f / (2f * session.BilateralSigmaRange * session.BilateralSigmaRange);

                for (int g = 0; g < groups.Count; g++)
                {
                    var grp = groups[g];
                    var snap = snapshots[grp];
                    float current = grp.Weights[w];
                    float newVal;

                    if (ctrlHeld)
                    {
                        newVal = Mathf.Lerp(current, 0f, blend);
                    }
                    else
                    {
                        float avg = ComputeSmoothTarget(w, snap, data, algo, sigmaRSq);
                        newVal = Mathf.Lerp(current, avg, blend);
                    }
                    grp.SetWeight(w, newVal);
                }
                affected.Add(w);
            }

            // Taubin μ (inflate) pass for all groups
            if (session.SmoothAlgorithm == WeightSmoothAlgorithm.Taubin
                && !ctrlHeld && affected.Count > 0)
            {
                // Snapshot all groups after λ step
                var muSnapshots = new Dictionary<VertexGroup, float[]>();
                for (int g = 0; g < groups.Count; g++)
                    muSnapshots[groups[g]] = (float[])groups[g].Weights.Clone();

                float mu = session.TaubinMu;
                float absMu = Mathf.Abs(mu);
                float sign = mu >= 0f ? 1f : -1f;

                for (int i = 0; i < count; i++)
                {
                    int w = part.Welded[i];
                    if ((uint)w >= (uint)limit) continue;
                    float falloff = part.Weight[i];
                    float blend = ComputeSmoothBlend(falloff, strength, dt, session.WeightPaintSmoothSpeed);

                    for (int g = 0; g < groups.Count; g++)
                    {
                        var grp = groups[g];
                        var muSnap = muSnapshots[grp];
                        float avg = ComputeNeighborAverage(w, muSnap, data);
                        float current = grp.Weights[w];
                        float delta = sign * absMu * (avg - current);
                        grp.SetWeight(w, current + delta * blend);
                    }
                }
            }
        }

        /// <summary>
        /// AVERAGE ALL (Average pressed with Shift; the owner, 2026-11-22). Average moves the painted group toward its
        /// own average under the brush. With Auto-normalize, a vertex wholly in that group cannot go down, because no
        /// other group there takes the rest: a border between groups stays hard, and each group had to be averaged in
        /// turn. This moves every unlocked bone group toward its own average over the part at once, so the vertices
        /// under the brush take the mix of groups found there.
        ///
        /// | Rule | Why |
        /// |---|---|
        /// | Every part's averages are read before any part is written | The weights the tick began with, as Average reads its snapshot |
        /// | One average per part: the direct part, then each part carried across a live plane | As Average; the other side's groups (UpperLeg_R) average among themselves, so no L/R swap is needed |
        /// | A group with no weight in a part is not written there | It would stay 0; writing it costs a pass over every bone |
        /// | Locked groups are left alone; normalizing (Auto-normalize) takes them as fixed | As Smooth All |
        /// | Ctrl moves every group toward 0, as Smooth All's Ctrl does | One rule for the all-groups brushes |
        /// </summary>
        void PaintAverageAllParts(WeightParts parts, List<VertexGroup> groups, EditableMeshData data,
            float strength, float dt, bool ctrlHeld, MeshEditorSession session, HashSet<int> affected)
        {
            if (groups.Count == 0) return;
            int limit = WritableCount(data, groups);
            Footprint direct = parts.Direct, carriedX = parts.Carried(0), carriedY = parts.Carried(1), carriedZ = parts.Carried(2);
            // Several meshes: each group's average over every mesh under the brush (PooledAverages), not this mesh's alone.
            PooledAverages pooled = PooledHere(session);
            float[] averageDirect = Pooled(AveragesOver(direct, groups, limit), groups, 0, pooled);
            float[] averageX = Pooled(AveragesOver(carriedX, groups, limit), groups, 1, pooled);
            float[] averageY = Pooled(AveragesOver(carriedY, groups, limit), groups, 2, pooled);
            float[] averageZ = Pooled(AveragesOver(carriedZ, groups, limit), groups, 3, pooled);
            float speed = session.WeightPaintBrushSpeed;
            ApproachAverages(direct, averageDirect, groups, limit, strength, dt, speed, ctrlHeld, affected);
            ApproachAverages(carriedX, averageX, groups, limit, strength, dt, speed, ctrlHeld, affected);
            ApproachAverages(carriedY, averageY, groups, limit, strength, dt, speed, ctrlHeld, affected);
            ApproachAverages(carriedZ, averageZ, groups, limit, strength, dt, speed, ctrlHeld, affected);
        }

        /// <summary>
        /// <paramref name="own"/> (this mesh's averages over part <paramref name="slot"/>) with every group the pool holds
        /// replaced by its average over every mesh. Null stays null: this mesh has nothing of that part to write.
        /// </summary>
        static float[] Pooled(float[] own, List<VertexGroup> groups, int slot, PooledAverages pooled)
        {
            if (own == null || pooled == null) return own;
            for (int g = 0; g < groups.Count; g++)
                if (pooled.TryAverageAll(groups[g], slot, out float everyMesh)) own[g] = everyMesh;
            return own;
        }

        /// <summary>
        /// The averages gathered over every mesh for the tick running now (several meshes, the dispatcher's event), or null:
        /// one mesh, and the golden masters' seam (<see cref="ApplyPartsForTest"/>), take their own.
        /// </summary>
        static PooledAverages PooledHere(MeshEditorSession session)
        {
            if (!session.InOwnerContext) return null;
            PooledAverages pooled = session.WeightBrushReach.Pooled;
            return pooled.IsLive ? pooled : null;
        }

        /// <summary>
        /// Each group's average over <paramref name="part"/>, weighted by the falloff as Average's is; NaN for a group
        /// with no weight in the part; null for a part with no falloff.
        /// </summary>
        internal static float[] AveragesOver(Footprint part, List<VertexGroup> groups, int limit)
        {
            int count = part != null ? part.Count : 0;
            float falloffSum = 0f;
            for (int i = 0; i < count; i++)
                if ((uint)part.Welded[i] < (uint)limit) falloffSum += part.Weight[i];
            if (falloffSum < 1e-6f) return null;
            var average = new float[groups.Count];
            for (int g = 0; g < groups.Count; g++)
            {
                float[] weights = groups[g].Weights;
                float sum = 0f;
                for (int i = 0; i < count; i++)
                {
                    int w = part.Welded[i];
                    if ((uint)w < (uint)limit) sum += weights[w] * part.Weight[i];
                }
                average[g] = sum > 0f ? sum / falloffSum : float.NaN;
            }
            return average;
        }

        /// <summary>Every vertex of <paramref name="part"/> moves each group toward its average, at Average's rate.</summary>
        static void ApproachAverages(Footprint part, float[] average, List<VertexGroup> groups, int limit,
            float strength, float dt, float speed, bool ctrlHeld, HashSet<int> affected)
        {
            if (part == null || average == null) return;
            for (int i = 0; i < part.Count; i++)
            {
                int w = part.Welded[i];
                if ((uint)w >= (uint)limit) continue;
                float falloff = part.Weight[i];
                for (int g = 0; g < groups.Count; g++)
                {
                    if (float.IsNaN(average[g])) continue;
                    VertexGroup group = groups[g];
                    group.SetWeight(w, WeightPaintBlendUtility.ComputeBrushApproach(
                        group.Weights[w], ctrlHeld ? 0f : average[g], falloff, strength, dt, speed));
                }
                affected.Add(w);
            }
        }

        /// <summary>
        /// Restore ALL bone groups toward their pre-stroke snapshot values over one part.
        /// </summary>
        void PaintRestoreAllPart(Footprint part, List<VertexGroup> groups,
            Dictionary<string, float[]> snapshots, EditableMeshData data,
            float strength, float dt, MeshEditorSession session, HashSet<int> affected)
        {
            int count = part != null ? part.Count : 0;
            int limit = WritableCount(data, groups);

            for (int i = 0; i < count; i++)
            {
                int w = part.Welded[i];
                if ((uint)w >= (uint)limit) continue;
                float falloff = part.Weight[i];

                float restoreSpeed = session.WeightPaintBrushSpeed;
                for (int g = 0; g < groups.Count; g++)
                {
                    var grp = groups[g];
                    if (grp == null) continue;
                    float current = grp.Weights[w];
                    // A group the reference does not hold was added after it, with no weight then: back to zero.
                    float restoreTarget = !snapshots.TryGetValue(grp.Name, out var snap) ? 0f
                        : (uint)w < (uint)snap.Length ? snap[w] : current;
                    grp.SetWeight(w, WeightPaintBlendUtility.ComputeBrushApproach(
                        current, restoreTarget, falloff, strength, dt, restoreSpeed));
                }
                affected.Add(w);
            }
        }

        /// <summary>
        /// <paramref name="group"/>'s own Restore reference, by name, from the session's (inside a
        /// mesh view, the mesh's own), as the press reads the active group's; null when there is no
        /// reference, or the group is not a bone group the reference holds. A bone group the reference
        /// does not hold was added after it (Add Missing Bone Groups; the reference holds every bone
        /// group, CaptureRestoreSnapshots), so its reference is zero everywhere (2026-11-29).
        /// </summary>
        static float[] RestoreReferenceOf(MeshEditorSession session, VertexGroup group)
        {
            Dictionary<string, float[]> references = session.PaintRestoreSnapshots;
            if (references == null || group == null || string.IsNullOrEmpty(group.Name)) return null;
            if (references.TryGetValue(group.Name, out float[] reference)) return reference;
            return group.Type == VertexGroupType.Bone ? Zeros(group.Weights.Length) : null;
        }

        // One array of zeros, never written, grown to the largest group asked for: the reference of a group added after it.
        static float[] _zeros = new float[0];
        static float[] Zeros(int length)
        {
            if (_zeros.Length < length) _zeros = new float[length];
            return _zeros;
        }

        /// <summary>The welded indices every one of <paramref name="groups"/> can be written at: this mesh's vertices.</summary>
        static int WritableCount(EditableMeshData data, List<VertexGroup> groups)
        {
            int limit = data.Weld.WeldedCount;
            for (int g = 0; g < groups.Count; g++)
                if (groups[g] != null) limit = Mathf.Min(limit, groups[g].Weights.Length);
            return limit;
        }

        // Map brush strength to a per-second smoothing rate so the stroke feels
        // consistent across editor repaint cadence.
        static float ComputeSmoothBlend(float falloff, float strength, float dt, float smoothSpeed)
        {
            float clampedFalloff = Mathf.Clamp01(falloff);
            float clampedStrength = Mathf.Clamp01(strength);
            float clampedSpeed = Mathf.Clamp(smoothSpeed, 0.001f, 0.5f);
            if (clampedFalloff <= 0f || clampedStrength <= 0f || dt <= 0f)
                return 0f;

            float referenceOpacity = clampedSpeed * clampedStrength;
            float rate = -60f * Mathf.Log(Mathf.Max(1f - referenceOpacity, 1e-4f));
            float opacity = 1f - Mathf.Exp(-rate * Mathf.Clamp(dt, 0f, 0.25f));
            return clampedFalloff * Mathf.Clamp01(opacity);
        }

        static float ComputeNeighborAverage(int w, float[] weights, EditableMeshData data)
        {
            var offsets = data.AdjOffsets;
            if (offsets == null) return weights[w];
            int start = offsets[w], end = offsets[w + 1];
            if (start == end) return weights[w];

            var adjNb = data.AdjNeighbors;
            var cotW = data.AdjCotWeights;
            float sum = 0f;
            float totalW = 0f;
            for (int n = start; n < end; n++)
            {
                sum += weights[adjNb[n]] * cotW[n];
                totalW += cotW[n];
            }
            return totalW > 1e-6f ? sum / totalW : weights[w];
        }

        static float ComputeNeighborAverageBilateral(int w, float[] weights, EditableMeshData data,
            float invTwoSigmaRangeSq)
        {
            var offsets = data.AdjOffsets;
            if (offsets == null) return weights[w];
            int start = offsets[w], end = offsets[w + 1];
            if (start == end) return weights[w];

            var adjNb = data.AdjNeighbors;
            var cotW = data.AdjCotWeights;
            float selfVal = weights[w];
            float weightedSum = 0f;
            float totalGw = 0f;

            for (int n = start; n < end; n++)
            {
                float nbVal = weights[adjNb[n]];
                float diff = nbVal - selfVal;
                float gw = cotW[n] * Mathf.Exp(-diff * diff * invTwoSigmaRangeSq);
                weightedSum += nbVal * gw;
                totalGw += gw;
            }
            return totalGw > 1e-6f ? weightedSum / totalGw : weights[w];
        }

        static readonly List<float> _medianBuf = new List<float>(12);

        static float ComputeNeighborMedian(int w, float[] weights, EditableMeshData data)
        {
            var offsets = data.AdjOffsets;
            if (offsets == null) return weights[w];
            int start = offsets[w], end = offsets[w + 1];
            if (start == end) return weights[w];

            var adjNb = data.AdjNeighbors;
            _medianBuf.Clear();
            for (int n = start; n < end; n++)
                _medianBuf.Add(weights[adjNb[n]]);
            if (_medianBuf.Count == 0) return weights[w];

            _medianBuf.Sort();
            int mid = _medianBuf.Count / 2;
            return (_medianBuf.Count % 2 == 1)
                ? _medianBuf[mid]
                : (_medianBuf[mid - 1] + _medianBuf[mid]) * 0.5f;
        }

        /// <summary>
        /// Compute the smooth target for a vertex based on the selected algorithm.
        /// </summary>
        static float ComputeSmoothTarget(int w, float[] snapshot, EditableMeshData data,
            WeightSmoothAlgorithm algorithm, float invTwoSigmaRangeSq)
        {
            switch (algorithm)
            {
                case WeightSmoothAlgorithm.Bilateral:
                    return ComputeNeighborAverageBilateral(w, snapshot, data, invTwoSigmaRangeSq);
                case WeightSmoothAlgorithm.Median:
                    return ComputeNeighborMedian(w, snapshot, data);
                default: // Laplacian and Taubin (Taubin λ step uses same average)
                    return ComputeNeighborAverage(w, snapshot, data);
            }
        }

        /// <summary>
        /// Normalize bone weights on the affected vertices so they sum to 1
        /// (after locked groups take their share). Delegates the per-vertex math
        /// to <see cref="VertexGroupCollection.NormalizeBoneWeightsAtVertex"/>.
        ///
        /// When <paramref name="activeGroup"/> is a non-locked bone group — i.e.
        /// a single-group paint (Draw / Smooth / Average) — that group's painted
        /// weight is authoritative (preserved verbatim, others fill the
        /// remaining budget), so painting toward 1/0 actually reaches 1/0.
        /// When null (Restore-All, Smooth-All) plain proportional normalize runs.
        /// </summary>
        internal static void NormalizeBoneWeights(MeshEditorSession session, HashSet<int> affectedWelded,
            VertexGroup activeGroup = null, HashSet<int> lowered = null)
        {
            var vgroups = session.VertexGroups;
            var lockedGroups = new List<VertexGroup>();
            var unlockedGroups = new List<VertexGroup>();
            foreach (var g in vgroups.Groups)
            {
                if (g.Type != VertexGroupType.Bone) continue;
                if (g.IsLocked) lockedGroups.Add(g);
                else unlockedGroups.Add(g);
            }

            if (unlockedGroups.Count == 0) return;

            bool hasActive = activeGroup != null
                && activeGroup.Type == VertexGroupType.Bone
                && !activeGroup.IsLocked
                && unlockedGroups.Contains(activeGroup);
            VertexGroup active = hasActive ? activeGroup : null;

            // A weight the stroke lowered with no other bone to take the rest is put back; the stroke says so at its end (Docs/51).
            // Only where this dab lowered it (<paramref name="lowered"/>): a weight raised and then topped up to 1 (an imported
            // lone 0.9999, a first touch) is no failure, and counting it made a tap warn (2026-11-27).
            foreach (int w in affectedWelded)
                if (VertexGroupCollection.NormalizeBoneWeightsAtVertex(w, lockedGroups, unlockedGroups, active)
                    && (lowered == null || lowered.Contains(w)))
                    session.NoteNormalizeKept(w);
        }

        /// <summary>
        /// Normalizes the vertices both sides of a mirrored stroke reached (2026-11-28, the owner's "Blend both"): the
        /// active bone <paramref name="a"/> and its partner <paramref name="b"/> keep what each side painted, side by side,
        /// and the other bones make room (<see cref="VertexGroupCollection.NormalizeBoneWeightsTogetherAtVertex"/>). With
        /// either one locked or not a bone, each is normalized on its own, as one side's vertices are.
        /// </summary>
        internal static void NormalizeBoneWeightsTogether(MeshEditorSession session, HashSet<int> bothWelded,
            VertexGroup a, VertexGroup b, HashSet<int> lowered = null)
        {
            var lockedGroups = new List<VertexGroup>();
            var unlockedGroups = new List<VertexGroup>();
            foreach (var g in session.VertexGroups.Groups)
            {
                if (g.Type != VertexGroupType.Bone) continue;
                if (g.IsLocked) lockedGroups.Add(g);
                else unlockedGroups.Add(g);
            }
            if (!unlockedGroups.Contains(a) || !unlockedGroups.Contains(b))
            {
                NormalizeBoneWeights(session, bothWelded, a, lowered);
                return;
            }
            foreach (int w in bothWelded)
                if (VertexGroupCollection.NormalizeBoneWeightsTogetherAtVertex(w, lockedGroups, unlockedGroups, a, b)
                    && (lowered == null || lowered.Contains(w)))
                    session.NoteNormalizeKept(w);
        }

        /// <summary>
        /// Test seam, for the golden master only (WeightBrushGoldenMasterTests): combine a tick's mirror parts one after the
        /// other, each painted and normalized on its own, as the brush did until 2026-11-28. The golden master compares
        /// this brush with a copy of the old one to prove the reach; the combine moved on purpose that day (the owner's
        /// "Blend both"), and WeightBrushMirrorOverlapTests pins it. Never set outside a test.
        /// </summary>
        internal static bool CombineMirrorPartsOneAfterAnother;

        static IEnumerable<Footprint> PartsOneAfterAnother(WeightParts parts)
        {
            yield return parts.Direct;
            for (int axis = 0; axis < 3; axis++)
            {
                Footprint carried = parts.Carried(axis);
                if (carried != null) yield return carried;
            }
        }

        /// <summary>The single-group combine until 2026-11-28 (<see cref="CombineMirrorPartsOneAfterAnother"/>), unchanged.</summary>
        void PaintGroupPartsOneAfterAnother(MeshEditorSession session, WeightParts parts, VertexGroup group, float[] snapshot,
            EditableMeshData data, float strength, float dt, bool ctrlHeld, SculptBrushSettings brush, HashSet<int> affected)
        {
            PaintPart(parts.Direct, group, snapshot, _restoreSnapshot, data, strength, dt, ctrlHeld, brush, session, affected);
            for (int axis = 0; axis < 3; axis++)
            {
                Footprint carried = parts.Carried(axis);
                if (carried == null) continue;
                VertexGroup mirrorGroup = group;
                float[] mirrorSnapshot = snapshot;
                float[] mirrorReference = _restoreSnapshot;
                HashSet<int> mirrorAffected = affected;
                if (axis == 0)
                {
                    int counterIdx = session.VertexGroups.MirrorGroupIndex(session.VertexGroups.ActiveIndex);
                    if (counterIdx < 0) continue;
                    if (counterIdx != session.VertexGroups.ActiveIndex)
                    {
                        var cg = session.VertexGroups.Groups[counterIdx];
                        mirrorGroup = cg;
                        mirrorSnapshot = (_effectiveMode == WeightPaintMode.Smooth || _effectiveMode == WeightPaintMode.Average)
                            ? (float[])cg.Weights.Clone() : null;
                        mirrorReference = _effectiveMode == WeightPaintMode.Restore ? RestoreReferenceOf(session, cg) : null;
                        mirrorAffected = new HashSet<int>();
                    }
                }
                PaintPart(carried, mirrorGroup, mirrorSnapshot, mirrorReference, data, strength, dt, ctrlHeld, brush, session, mirrorAffected);
                if (mirrorGroup != group && mirrorGroup.Type == VertexGroupType.Bone && session.AutoNormalize && mirrorAffected.Count > 0)
                    NormalizeBoneWeights(session, mirrorAffected, mirrorGroup, _lowered);
            }
            if (group.Type == VertexGroupType.Bone && session.AutoNormalize && affected.Count > 0)
                NormalizeBoneWeights(session, affected, group, _lowered);
        }

        // The vertices this tick's dab lowered in the group it painted (Docs/51).
        readonly HashSet<int> _lowered = new HashSet<int>();

        // A tick's mirror parts that paint the active group itself, the vertices both sides of a pair reached, and the
        // merged footprint (reused tick after tick, as the reach's own footprints are).
        readonly List<Footprint> _ownGroupParts = new List<Footprint>(3);
        readonly HashSet<int> _both = new HashSet<int>();
        readonly Footprint _merged = new Footprint();
        readonly Dictionary<int, int> _mergedAt = new Dictionary<int, int>();

        /// <summary>
        /// <paramref name="direct"/> with <paramref name="more"/> added: each vertex once, at the strongest of its strengths,
        /// in the direct part's order and then each added part's (Average sums in entry order). The direct part itself
        /// when nothing is added, so a stroke without a mirror paints exactly as before.
        /// </summary>
        Footprint Merged(Footprint direct, List<Footprint> more) => MergeParts(direct, more, _merged, _mergedAt);

        /// <summary><see cref="Merged"/> into the caller's buffers (PooledAverages composes each mesh's part as the brush does).</summary>
        internal static Footprint MergeParts(Footprint direct, List<Footprint> more, Footprint into, Dictionary<int, int> at)
        {
            if (more.Count == 0) return direct;
            into.Clear();
            at.Clear();
            Append(direct, into, at);
            foreach (Footprint part in more) Append(part, into, at);
            return into;
        }

        /// <summary>
        /// The single-group modes' parts: the carried parts that paint the painted group itself (Y, Z; X for a center bone
        /// or a locked partner) into <paramref name="ownParts"/>, and the X part that paints the partner. A bone on one side
        /// with no partner (a pocket, a bag strap): its X part paints nothing. One rule for the brush and PooledAverages.
        /// </summary>
        internal static void SplitSingleGroupParts(VertexGroupCollection groups, WeightParts parts, List<Footprint> ownParts,
            out VertexGroup pairGroup, out Footprint pairPart)
        {
            pairGroup = null;
            pairPart = null;
            ownParts.Clear();
            for (int axis = 0; axis < 3; axis++)
            {
                Footprint carried = parts.Carried(axis);
                if (carried == null) continue;
                if (axis == 0)
                {
                    int counterIdx = groups.MirrorGroupIndex(groups.ActiveIndex);
                    if (counterIdx < 0) continue;
                    if (counterIdx != groups.ActiveIndex)
                    {
                        pairGroup = groups.Groups[counterIdx];
                        pairPart = carried;
                        continue;
                    }
                }
                ownParts.Add(carried);
            }
        }

        /// <summary>The direct part with every carried part (the all-bones modes, whose parts all paint the same groups).</summary>
        Footprint MergedWithEveryCarried(WeightParts parts)
        {
            _ownGroupParts.Clear();
            for (int axis = 0; axis < 3; axis++)
            {
                Footprint carried = parts.Carried(axis);
                if (carried != null) _ownGroupParts.Add(carried);
            }
            return Merged(parts.Direct, _ownGroupParts);
        }

        static void Append(Footprint part, Footprint merged, Dictionary<int, int> mergedAt)
        {
            if (part == null) return;
            for (int i = 0; i < part.Count; i++)
            {
                int w = part.Welded[i];
                if (mergedAt.TryGetValue(w, out int at))
                {
                    if (part.Weight[i] > merged.Weight[at]) merged.Weight[at] = part.Weight[i];
                }
                else
                {
                    mergedAt[w] = merged.Count;
                    merged.Add(w, part.DistanceWorld[i], part.Weight[i], part.Source[i]);
                }
            }
        }

        void HandleAdjustMode(MeshEditorSession session, SceneView sceneView, Event evt,
            SculptBrushSettings brush)
        {
            WeightPaintAdjustUtility.HandleBrushAdjust(sceneView, evt, brush);
        }
    }
}
