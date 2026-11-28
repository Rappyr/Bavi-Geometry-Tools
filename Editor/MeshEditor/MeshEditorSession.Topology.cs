using System;
using System.Collections.Generic;
using System.Diagnostics;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.MeshEditor.Rendering;
using BaviGeometry.Shapes;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// TOPOLOGY EDITS: ONE OPERATION, BY RE-ENTRY (Docs/24, "How it works"). Delete, Split Faces,
    /// Separate and Join all come here with one plan per mesh they change. The operation builds new
    /// in-memory meshes, carries the session's semantic state across through pure gathers, suspends
    /// this session on the topology stack (<see cref="MeshEditorTopologyStack"/>) and starts a new
    /// session on the new meshes. Nothing is written to disk.
    ///
    /// | Step | What | Where |
    /// |---|---|---|
    /// | 1 | Refuse during a stroke, a modal transform, a mesh view or in Prefab Mode; end every drag | <see cref="TopologyRefusal"/> |
    /// | 2 | Capture: every cursor into its document, deferred skin syncs flushed, each mesh's panel stored | <see cref="ApplyTopology"/> |
    /// | 3 | The plans, checked against the meshes they name | The caller (<c>TopologyPlanner</c>), checked here |
    /// | 4 | Each changed mesh's topology base and working mesh, byte for byte (<c>TopologyRemap</c>); untouched meshes copy their working mesh | <see cref="BuildOwnerState"/> |
    /// | 5 | The gathers: document, baseline, groups, polygons, slots, positions, clean positions, selection, panels | <see cref="BuildOwnerState"/>, <see cref="GatherCarry"/> |
    /// | 6 | Suspend this session: its renderers are taken over, its caches given back, its history kept | <see cref="SuspendForSwitch"/> |
    /// | 7 | Start the new session from the carry | <see cref="Start"/> |
    /// | 8 | One status line and one run-log line | <see cref="ReportStatus"/> |
    ///
    /// A failure in steps 3 to 5 changes nothing. A failure in step 7 disposes what was made and
    /// resumes this session, so the user is exactly where they were.
    /// </summary>
    public partial class MeshEditorSession
    {
        /// <summary>
        /// Raised when the running session is replaced by another of the same chain (a topology
        /// operation, or Ctrl+Z and Ctrl+Y across one): everything that keeps a session or buffers of
        /// its size outside it lets go, as on <see cref="Ended"/> (Docs/24, step 6). Static, like Ended.
        /// </summary>
        internal static event Action Switching;

        /// <summary>The last status line a topology operation, an undo across one or the budget gave (tests read it).</summary>
        internal static string LastStatus { get; private set; }

        /// <summary>
        /// Test seam: called with each step's name ("build", "gather", "suspend", "start", "attached",
        /// "stack", and "resume" when a suspended session runs again); a throw there is a failure of
        /// that step.
        /// </summary>
        internal static Action<string> TopologyStepProbe;

        /// <summary>Test seam: true while Prefab Mode is open. Null asks Unity.</summary>
        internal static Func<bool> PrefabModeProbe;

        /// <summary>What a topology operation would interrupt, in plain words, or null when it may run.</summary>
        internal string TopologyRefusal()
        {
            string busy = SwitchRefusal();
            if (busy != null) return busy;
            bool prefabMode = PrefabModeProbe != null ? PrefabModeProbe() : PrefabStageUtility.GetCurrentPrefabStage() != null;
            if (prefabMode) return "topology edits are not available in Prefab Mode";
            return null;
        }

        /// <summary>What replacing this session now would interrupt (an operation, or Ctrl+Z and Ctrl+Y across one), or null.</summary>
        internal string SwitchRefusal()
        {
            if (_instance != this) return "the Mesh Editor session it was asked of is not the running one";
            if (InOwnerContext) return "a mesh view is open; finish what it is doing first";
            string busy = MeshEditorSceneViewHandler.TopologyBusyReason();
            if (busy != null) return busy + "; finish it first";
            if (ToolDragActive) return "a stroke is running; finish it first";
            return MissingRenderer();
        }

        /// <summary>
        /// A mesh of this session whose object was deleted from the scene, in plain words, or null.
        /// A switch to or from this session would fail at its first step and could not come back
        /// (review of 2026-10-10), so operations and undo across them are refused while one is gone.
        /// </summary>
        internal string MissingRenderer()
        {
            if (EditSet == null) return "the session has ended";
            foreach (MeshEditOwner owner in EditSet.Owners)
                if (owner.Renderer == null)
                    return $"a mesh of this session ('{(owner.OriginMesh != null ? owner.OriginMesh.name : "a mesh")}') is no longer in the scene";
            return null;
        }

        /// <summary>
        /// THE ONE ENTRY POINT of the topology edits (Docs/24, "One operation, step by step"). Each
        /// plan names a mesh of this session and where each of its new vertices, triangles and slots
        /// comes from; meshes without a plan are not touched. <paramref name="label"/> is the
        /// operation's name for the status line, the review and the undo question ("Delete Faces");
        /// <paramref name="operation"/> is what the saved version's record will say.
        /// </summary>
        internal TopologyEditResult ApplyTopology(IReadOnlyList<OwnerTopologyPlan> plans, string label, MeshOperation operation) =>
            ApplyTopology(plans, null, label, operation);

        /// <summary>
        /// As above, and the operation also makes new meshes (<paramref name="newMeshes"/>: Separate,
        /// Copy Selection to New Mesh; Docs/24 phase 4). Each gets a provisional object next to the
        /// mesh it is made from (<see cref="ProvisionalObjects"/>) and an owner appended after the
        /// session's meshes, so every existing mesh keeps its id.
        /// </summary>
        internal TopologyEditResult ApplyTopology(IReadOnlyList<OwnerTopologyPlan> plans, IReadOnlyList<NewMeshTopologyPlan> newMeshes,
            string label, MeshOperation operation) => ApplyTopology(plans, newMeshes, null, label, operation);

        /// <summary>
        /// As above, or a Join (<paramref name="join"/>, Docs/24 phase 5): the meshes it names leave the
        /// session and one new mesh made of them all takes their place, appended after the meshes that
        /// stay (which keep their order). The joined meshes' renderers are hidden while the new
        /// session runs (<see cref="MeshEditOwner.JoinedFrom"/>).
        /// </summary>
        internal TopologyEditResult ApplyTopology(IReadOnlyList<OwnerTopologyPlan> plans, IReadOnlyList<NewMeshTopologyPlan> newMeshes,
            JoinTopologyRequest join, string label, MeshOperation operation)
        {
            var clock = Stopwatch.StartNew();
            var steps = new Dictionary<string, double>();
            double lap = 0;
            void Lap(string step) { double now = clock.Elapsed.TotalMilliseconds; steps[step] = now - lap; lap = now; }
            // 1. Refusals.
            string refusal = TopologyRefusal() ?? (join != null ? CheckJoin(join, plans, newMeshes) : CheckPlans(plans, newMeshes));
            if (refusal != null)
            {
                string text = $"{label} was not done: {refusal}.";
                ReportStatus(text);
                return TopologyEditResult.Refused(text);
            }
            MeshEditorSceneViewHandler.CancelAllDrags();

            // 2. Capture.
            StoreOwnerPanel();
            CaptureCursor();
            FlushOwnerSkinSync();
            Lap("capture");

            // 3 to 5. Plans, meshes, gathers. Nothing has changed if any of it throws.
            int existing = EditSet.Owners.Count, made = newMeshes?.Count ?? 0;
            var planOf = new TopologyPlan[existing];
            if (plans != null) foreach (OwnerTopologyPlan plan in plans) planOf[plan.OwnerId] = plan.Plan;
            var states = new OwnerTopologyState[join != null ? 0 : existing + made];
            TopologyCarry carry;
            try
            {
                TopologyStepProbe?.Invoke("build");
                _operationOrigins.Clear();   // one folder per source mesh for this operation (Docs/36)
                if (join != null) states = BuildJoinStates(join, label, operation, steps);
                else
                {
                    for (int o = 0; o < existing; o++)
                        states[o] = BuildOwnerState(EditSet.Owners[o], planOf[o], label, operation, steps);
                    for (int n = 0; n < made; n++)
                        states[existing + n] = BuildNewMeshState(newMeshes[n], label, operation, steps);
                }
                RemapFamilies(states);
                Lap("build");
                TopologyStepProbe?.Invoke("gather");
                carry = GatherCarry(states);
                Lap("carry");
            }
            catch (Exception e)
            {
                foreach (OwnerTopologyState state in states) state?.DisposeUnused();
                return Failed(label, "it stopped before anything changed", e);
            }

            // 6. Suspend. 7. Start. A failure here resumes this session as it was.
            MeshEditSet next = null;
            MeshEditorSession started;
            try
            {
                SuspendForSwitch();
                Lap("suspend");
                next = MeshEditSet.FromTopology(EditSet, states);
                Lap("set");
                TopologyStepProbe?.Invoke("start");
                started = Start(next, null, carry);
                Lap("start");
            }
            catch (Exception e)
            {
                if (next == null) foreach (OwnerTopologyState state in states) state?.DisposeUnused();
                else next.Dispose();
                try { ResumeFromSwitch(null); }
                catch (Exception resume)
                {
                    // Neither session can run: leave as Discard would, every renderer on its own
                    // mesh, rather than with a session half attached.
                    Debug.LogError("[Mesh Editor] The session before the operation could not be resumed either; edit mode ended. " +
                                   "Each renderer shows its own mesh again.\n" + resume);
                    EndAfterFailedSwitch();
                }
                return Failed(label, "it stopped while the new session started, so the session before it is back as it was", e);
            }

            // 8. The stack, the status line, the run log. The operation is done: a failure here keeps
            // the new session and lets go of this one (and the rest of the stack), so nothing is held
            // half way; it only costs the undo across (review of 2026-10-10).
            string status;
            try
            {
                TopologyStepProbe?.Invoke("stack");
                EditSet.ReleaseRenderersNotIn(started.EditSet);
                MeshEditorHistoryCoordinator.RecordNewAction();   // one new action: the redo side dies
                string dropped = MeshEditorTopologyStack.Push(this, label);
                Lap("stack");
                int firstNew = Array.FindIndex(states, s => s.IsNew);
                status = DescribeOperation(label, operation, started, carry.Rebuilt, firstNew < 0 ? states.Length : firstNew, clock.Elapsed.TotalSeconds);
                if (dropped != null) status += ". " + dropped;
            }
            catch (Exception e)
            {
                Debug.LogError($"[Mesh Editor] {label} was done, but keeping the session before it for Ctrl+Z failed ({e.GetType().Name}: {e.Message}); " +
                               "it cannot be undone across, and the sessions kept for undo were let go.\n" + e);
                status = $"{label} was done; it cannot be undone across: keeping the session before it failed ({e.GetType().Name}: {e.Message}).";
                bool kept = MeshEditorTopologyStack.Holds(this);
                MeshEditorTopologyStack.DisposeAll();
                if (!kept) DisposeSuspended();
            }
            clock.Stop();
            started.ReportStatus(status);
            started.Log?.Line("Topology operation steps (ms): " + string.Join(", ", System.Linq.Enumerable.Select(steps, s => $"{s.Key} {s.Value:F1}")));
            started.TakeShapeStamp();
            return new TopologyEditResult { Applied = true, Session = started, Status = status, Milliseconds = clock.Elapsed.TotalMilliseconds, Steps = steps };
        }

        /// <summary>
        /// Neither side of a failed switch could run (an operation, or Ctrl+Z or Ctrl+Y across one):
        /// end edit mode as Discard All would. This session becomes the running one for <see cref="Exit"/>,
        /// whose disposal gives every renderer still showing a working mesh its saved or origin mesh
        /// (rule 12), disposes every session on the topology stack and frees the lock.
        /// </summary>
        internal void EndAfterFailedSwitch()
        {
            _instance = this;
            Exit();
        }

        TopologyEditResult Failed(string label, string what, Exception e)
        {
            string text = $"{label} was not done: {what}. {e.GetType().Name}: {e.Message}";
            Debug.LogError("[Mesh Editor] " + text + "\n" + e);
            ReportStatus(text);
            return TopologyEditResult.Refused(text);
        }

        /// <summary>
        /// The plans name meshes of this session, once each, with their own counts, and leave every mesh
        /// some faces (Docs/24, S4); each new mesh is made from a mesh of this session, has faces and a name.
        /// </summary>
        string CheckPlans(IReadOnlyList<OwnerTopologyPlan> plans, IReadOnlyList<NewMeshTopologyPlan> newMeshes = null)
        {
            if ((plans?.Count ?? 0) + (newMeshes?.Count ?? 0) == 0) return "nothing to change";
            if (newMeshes != null)
                foreach (NewMeshTopologyPlan item in newMeshes)
                {
                    if (item?.Plan == null || item.SourceOwnerId < 0 || item.SourceOwnerId >= EditSet.Owners.Count) return "a new mesh names no mesh of this session";
                    MeshEditOwner source = EditSet.Owners[item.SourceOwnerId];
                    TopologyPlan plan = item.Plan;
                    if (plan.SourceCount != 1) return "joining meshes is not built yet";
                    if (plan.SourceVertexCounts[0] != source.LocalData.VertexCount || plan.SourceTriangleCounts[0] != source.LocalData.TriangleCount
                        || plan.SourceSubmeshCounts[0] != source.WorkingMesh.subMeshCount)
                        return $"the new mesh's plan for '{OwnerName(source)}' was made for another mesh";
                    if (plan.TriangleCount == 0) return $"a new mesh from '{OwnerName(source)}' would have no faces";
                    if (string.IsNullOrEmpty(item.Name)) return "a new mesh has no name";
                }
            if (plans == null) return null;
            var seen = new HashSet<int>();
            foreach (OwnerTopologyPlan item in plans)
            {
                if (item?.Plan == null || item.OwnerId < 0 || item.OwnerId >= EditSet.Owners.Count) return "a plan names no mesh of this session";
                if (!seen.Add(item.OwnerId)) return "a mesh has two plans";
                MeshEditOwner owner = EditSet.Owners[item.OwnerId];
                TopologyPlan plan = item.Plan;
                if (plan.SourceCount != 1) return "joining meshes is not built yet";
                if (plan.SourceVertexCounts[0] != owner.LocalData.VertexCount || plan.SourceTriangleCounts[0] != owner.LocalData.TriangleCount
                    || plan.SourceSubmeshCounts[0] != owner.WorkingMesh.subMeshCount)
                    return $"the plan for '{OwnerName(owner)}' was made for another mesh";
                if (plan.TriangleCount == 0) return $"it would leave '{OwnerName(owner)}' with no faces. Switch its renderer off instead";
            }
            return null;
        }

        static string OwnerName(MeshEditOwner owner) => owner.Renderer != null ? owner.Renderer.name : owner.OriginMesh != null ? owner.OriginMesh.name : "a mesh";

        /// <summary>
        /// Steps 4 and 5 for one mesh. Changed (<paramref name="plan"/> set): the base is the previous
        /// base cut by the plan and the working mesh the previous working mesh cut by it, both byte for
        /// byte without shape frames; the buffer is read from the new working mesh with the weld
        /// carried; the document, baseline, groups, polygons and slots are gathered. Untouched: the
        /// same base, a copy of the working mesh, the buffer sharing its topology, copies of the rest.
        /// </summary>
        OwnerTopologyState BuildOwnerState(MeshEditOwner owner, TopologyPlan plan, string label, MeshOperation operation,
            Dictionary<string, double> steps = null)
        {
            var state = new OwnerTopologyState();
            // Where the build's time goes, summed over the meshes, for the run log's step line and
            // the benchmarks (the experience review of 2026-10-10).
            var clock = Stopwatch.StartNew();
            void Lap(string part)
            {
                if (steps == null) return;
                double now = clock.Elapsed.TotalMilliseconds;
                steps.TryGetValue(part, out double sum);
                steps[part] = sum + now;
                clock.Restart();
            }
            try
            {
                if (plan == null)
                {
                    state.Base = owner.SourceMesh;
                    state.SavedPayload = owner.SavedPayload;
                    state.Working = CopyWorkingMesh(owner.WorkingMesh, owner.Shapes);
                    Lap("build kept: working mesh");
                    state.LocalData = EditableMeshData.ShareTopology(owner.LocalData);
                    state.Shapes = ShapeGather.Document(owner.Shapes, null, null, owner.Shapes.Weld);
                    state.Baseline = owner.Baseline;   // never changed in place: shared
                    Lap("build kept: buffer and shapes");
                    state.GroupOf = new Dictionary<VertexGroup, VertexGroup>();
                    state.Groups = owner.Groups.Gathered(null, state.GroupOf);
                    Lap("build kept: groups");
                    state.TriangleMaterialSlots = owner.TriangleMaterialSlots;
                    state.WeldedMaterialSlots = owner.WeldedMaterialSlots;
                    state.Polygons = owner.RealPolygons;
                    state.PolygonsGuessed = owner.RealPolygonsGuessed;
                    return state;
                }

                return BuildCutState(owner, plan, label, operation, Lap, null, null, state);
            }
            catch
            {
                state.DisposeUnused();
                throw;
            }
        }

        /// <summary>
        /// A mesh the operation makes (<paramref name="made"/>): its provisional object next to the
        /// mesh it comes from, with the slots it uses, then the same build as a cut mesh
        /// (<see cref="BuildCutState"/>) over the source mesh's data. Its record names the mesh it
        /// came from, and its family is that mesh's.
        /// </summary>
        OwnerTopologyState BuildNewMeshState(NewMeshTopologyPlan made, string label, MeshOperation operation, Dictionary<string, double> steps)
        {
            MeshEditOwner source = EditSet.Owners[made.SourceOwnerId];
            TopologyPlan plan = made.Plan;
            var materials = new Material[plan.SubmeshCount];
            var slotSource = new int[plan.SubmeshCount];
            for (int s = 0; s < plan.SubmeshCount; s++)
            {
                slotSource[s] = plan.SubmeshSourceSlot[s];
                materials[s] = source.Materials != null && slotSource[s] < source.Materials.Length ? source.Materials[slotSource[s]] : null;
            }
            var clock = Stopwatch.StartNew();
            void Lap(string part)
            {
                if (steps == null) return;
                steps.TryGetValue(part, out double sum);
                steps[part] = sum + clock.Elapsed.TotalMilliseconds;
                clock.Restart();
            }
            Renderer renderer = ProvisionalObjects.Create(source.Renderer, made.Name, materials);
            var state = new OwnerTopologyState
            {
                SourceOwner = made.SourceOwnerId,
                NewRenderer = renderer,
                NewMaterials = materials,
                NewSlotSource = slotSource,
                NewFrom = source.SavedMesh != null ? source.SavedMesh : source.IsNew ? source.NewFrom : source.OriginMesh,
                FamilyParentId = source.FamilyParentId,
                MadeBy = OriginForOperation(source, label, operation)
            };
            try
            {
                Lap("build new: object");
                BuildCutState(source, plan, label, operation, Lap, renderer, made.Name, state);
                TopologyOperationRecord record = state.Operation;
                record.PieceOf = OwnerName(source);
                record.FacesBefore = record.TrianglesBefore = record.VerticesBefore = record.WeldedBefore = 0;
                return state;
            }
            catch
            {
                state.DisposeUnused();
                throw;
            }
        }

        /// <summary>
        /// Steps 4 and 5 for a mesh the plan cuts, or for a new mesh made from <paramref name="owner"/>
        /// (<paramref name="newRenderer"/> set): the base is the previous base cut by the plan and the
        /// working mesh the previous working mesh cut by it, both byte for byte without shape frames;
        /// the buffer is read from the new working mesh with the weld carried; the document, baseline,
        /// groups, polygons and slots are gathered. Fills <paramref name="state"/>; the caller disposes
        /// it on a throw.
        /// </summary>
        OwnerTopologyState BuildCutState(MeshEditOwner owner, TopologyPlan plan, string label, MeshOperation operation,
            Action<string> Lap, Renderer newRenderer, string newName, OwnerTopologyState state)
        {
            {
                bool isNew = newRenderer != null;
                Renderer renderer = isNew ? newRenderer : owner.Renderer;
                Mesh[] bases = TopologyRemap.Apply(new[] { owner.SourceMesh }, new[] { plan }, withBlendShapes: false);
                state.Base = bases[0];
                string originName = isNew ? newName : owner.OriginMesh != null ? owner.OriginMesh.name : owner.IsNew ? OwnerName(owner) : owner.SourceMesh.name;
                state.Base.name = originName + " (topology base)";
                SessionMeshes.Adopt(state.Base);
                // A mesh this session already wrote (a partial batch save): the version written, cut
                // the same way, for the review's bone-weight revert. The saved asset keeps its own
                // triangles, so reading it after this operation would bring the deleted faces back
                // (review of 2026-10-10). A new mesh has no saved version.
                Mesh saved = isNew ? null : owner.SavedPayload != null ? owner.SavedPayload : owner.SavedMesh;
                if (saved != null)
                {
                    state.SavedPayload = TopologyRemap.Apply(new[] { saved }, new[] { plan }, withBlendShapes: false)[0];
                    state.SavedPayload.name = originName + " (saved version, topology)";
                    SessionMeshes.Adopt(state.SavedPayload);
                }
                state.Working = TopologyRemap.Apply(new[] { owner.WorkingMesh }, new[] { plan }, withBlendShapes: false)[0];
                state.Working.name = isNew ? newName + MeshNaming.EditingTag : owner.WorkingMesh.name;
                Lap("build cut: meshes");

                TopologyWeld weld = TopologyGather.Weld(owner.LocalData.Weld.OriginalToWelded, plan);
                state.SplitMap = plan.VertexSource;
                state.WeldedMap = weld.WeldedSource;
                state.TriangleMap = plan.TriangleSource;
                state.Shapes = ShapeGather.Document(owner.Shapes, plan.VertexSource, weld.WeldedSource, weld.Map);
                state.Baseline = ShapeGather.Snapshot(owner.Baseline, plan.VertexSource);
                state.GroupOf = new Dictionary<VertexGroup, VertexGroup>();
                state.Groups = owner.Groups.Gathered(weld.WeldedSource, state.GroupOf);
                state.Polygons = owner.RealPolygons != null ? TopologyGather.Polygons(owner.RealPolygons, plan) : null;
                state.PolygonsGuessed = owner.RealPolygonsGuessed;
                state.TriangleMaterialSlots = (int[])plan.TriangleSubmesh.Clone();
                Lap("build cut: gathers");

                // The working mesh holds the committed basis (as a first entry's does) and one empty
                // frame per shape, named, for the window and the shape keys: the frames themselves
                // stay in the document, read lazily from the origin (Docs/24, "the working mesh's shapes").
                ShapeMeshProjection.ApplyBasis(state.Shapes, state.Working);
                AddShapePlaceholders(state.Shapes, state.Working);
                Lap("build cut: basis and shape names");

                state.LocalData = EditableMeshData.FromMesh(state.Working, renderer.transform, weld.Map.OriginalToWelded);
                state.Shapes.ShareWeld(state.LocalData.Weld);
                state.LocalData.UpdateTransform(ComputeMeshToWorldMatrix(renderer, state.Base));
                // Frozen (Docs/24, row 12): the mesh's density as it was at entry, so its symmetry
                // tolerance and smoothing do not move because faces went.
                state.LocalData.AverageEdgeLength = owner.LocalData.AverageEdgeLength;
                state.WeldedMaterialSlots = MeshEditSet.WeldedMaterialSlotsOf(state.TriangleMaterialSlots, state.LocalData.Triangles, state.LocalData.Weld);
                state.Operation = new TopologyOperationRecord
                {
                    Label = label,
                    Operation = operation,
                    Time = DateTime.Now,
                    TrianglesBefore = owner.LocalData.TriangleCount,
                    TrianglesAfter = state.LocalData.TriangleCount,
                    VerticesBefore = owner.LocalData.VertexCount,
                    VerticesAfter = state.LocalData.VertexCount,
                    WeldedBefore = owner.LocalData.Weld.WeldedCount,
                    WeldedAfter = state.LocalData.Weld.WeldedCount,
                    FacesBefore = FaceCount(owner.Polygons, owner.LocalData.TriangleCount),
                    FacesAfter = FaceCount(state.Polygons, state.LocalData.TriangleCount),
                    FacesSplit = plan.SplitPiece != null ? FacesOf(plan.SplitPiece, state.Polygons) : 0
                };
                Lap("build cut: buffer");
                return state;
            }
        }

        /// <summary>
        /// Each mesh's family in the new session's ids (the exit review groups a mesh with the meshes
        /// made from it): an existing mesh keeps its family's head where that head stays; a new mesh
        /// joins its source's family; a mesh whose head left (a Join took it), and a Join result, head
        /// their own family.
        /// </summary>
        void RemapFamilies(OwnerTopologyState[] states)
        {
            var newOfOld = new Dictionary<int, int>();
            for (int i = 0; i < states.Length; i++)
                if (!states[i].IsNew) newOfOld[states[i].SourceOwner >= 0 ? states[i].SourceOwner : i] = i;
            for (int i = 0; i < states.Length; i++)
            {
                OwnerTopologyState state = states[i];
                int oldHead = state.IsNew ? state.FamilyParentId : EditSet.Owners[state.SourceOwner >= 0 ? state.SourceOwner : i].FamilyParentId;
                state.FamilyParentId = state.JoinedFrom == null && oldHead >= 0 && newOfOld.TryGetValue(oldHead, out int head) ? head : i;
            }
        }

        /// <summary>The faces <paramref name="triangles"/> marks: its polygons, and each triangle in none.</summary>
        static int FacesOf(bool[] triangles, PolygonData polygons)
        {
            var seen = new HashSet<int>();
            int lone = 0;
            for (int t = 0; t < triangles.Length; t++)
            {
                if (!triangles[t]) continue;
                int p = polygons != null && t < polygons.TrianglePolygon.Length ? polygons.TrianglePolygon[t] : -1;
                if (p < 0) lone++;
                else seen.Add(p);
            }
            return seen.Count + lone;
        }

        static int FaceCount(PolygonData polygons, int triangles)
        {
            if (polygons == null) return triangles;
            int lone = 0;
            foreach (int p in polygons.TrianglePolygon) if (p < 0) lone++;
            return polygons.PolygonCount + lone;
        }

        /// <summary>
        /// A working mesh for a mesh the operation did not touch: its own vertex streams, skin and
        /// triangles byte for byte (an identity plan through <c>TopologyRemap</c>), with named empty
        /// frames like every working mesh after an operation. The suspended session keeps its own.
        /// </summary>
        static Mesh CopyWorkingMesh(Mesh working, ShapeDocument shapes)
        {
            TopologyInput input = TopologyInput.FromMesh(working);
            TopologyPlan identity = TopologyPlanner.DeleteFaces(input, new bool[input.TriangleCount]);
            Mesh copy = TopologyRemap.Apply(new[] { working }, new[] { identity }, withBlendShapes: false)[0];
            try
            {
                copy.name = working.name;
                AddShapePlaceholders(shapes, copy);
                return copy;
            }
            catch
            {
                Object.DestroyImmediate(copy);
                throw;
            }
        }

        /// <summary>
        /// One empty frame per channel, at weight 100, under the channel's name. The window and the
        /// shape keys read the working mesh's shape names and count; nothing reads its frames during
        /// a session (every shape weight is zero, and the composite and the overlay read the
        /// document). An empty frame stores no vertex, so 100 of them cost almost nothing, where
        /// writing the real frames costs 0.3 to 2.4 s at 80k (Docs/24). The next shape command
        /// rewrites the frames from the document, as it always has; a save builds its mesh from the
        /// document too.
        /// </summary>
        static void AddShapePlaceholders(ShapeDocument shapes, Mesh mesh)
        {
            mesh.ClearBlendShapes();
            if (shapes.Channels.Count == 0) return;
            var zero = new Vector3[mesh.vertexCount];
            foreach (ShapeChannel channel in shapes.Channels)
                mesh.AddBlendShapeFrame(channel.Name, 100f, zero, null, null);
        }

        // ── The carry (Docs/24, "What is carried") ──

        /// <summary>
        /// Everything the new session takes from this one beyond its owners: the positions and the
        /// clean positions in edit space, the selection, each mesh's panel (its group baseline, its
        /// Restore reference, its sides), the focused mesh and the run log. Session settings are
        /// copied from <see cref="Previous"/> itself (<see cref="CarrySettingsFrom"/>).
        /// </summary>
        sealed class TopologyCarry
        {
            public MeshEditorSession Previous;
            public RunLog Log;
            public int FocusedOwnerId;
            /// <summary>Per new mesh: rebuilt (true) or kept (false).</summary>
            public bool[] Rebuilt;
            /// <summary>Per new mesh: its positions are read from the mesh, not carried (a Join result).</summary>
            public bool[] PositionsFromMesh;
            /// <summary>The new aggregate's welded positions, gathered (edit space).</summary>
            public Vector3[] WeldedPositions;
            /// <summary>The new aggregate's clean positions (the Erase brush's target), gathered.</summary>
            public Vector3[] CleanPositions;
            /// <summary>For each new aggregate welded vertex and triangle, the previous one.</summary>
            public int[] WeldedNewToOld, TriangleNewToOld;
            public ElementMode SelectMode;
            public HashSet<int> SelectedVertices;
            public int ActiveVertex;
            public HashSet<long> SelectedEdges;
            public long ActiveEdge = -1;
            public HashSet<int> SelectedTriangles;
            public int ActiveTriangle;
            public Dictionary<int, OwnerPanelState> Panels;
            /// <summary>What was hidden (Docs/30), in the previous ids; null when nothing was.</summary>
            public HashSet<int> HiddenVertices, HiddenTriangles;
            public HashSet<long> HiddenEdges;
            public bool HiddenIsolating;
        }

        /// <summary>Step 5's session half: the aggregate maps, then every gathered array, from this session's state.</summary>
        TopologyCarry GatherCarry(OwnerTopologyState[] states)
        {
            EditableMeshData old = EditSet.Data;
            int owners = states.Length;
            var splitOffsets = new int[owners + 1];
            var weldedOffsets = new int[owners + 1];
            var triangleOffsets = new int[owners + 1];
            for (int o = 0; o < owners; o++)
            {
                splitOffsets[o + 1] = splitOffsets[o] + states[o].LocalData.VertexCount;
                weldedOffsets[o + 1] = weldedOffsets[o] + states[o].LocalData.Weld.WeldedCount;
                triangleOffsets[o + 1] = triangleOffsets[o] + states[o].LocalData.TriangleCount;
            }
            // The focused mesh in the new ids: where it stays, itself; where a Join took it, the result.
            int focused = 0;
            for (int o = 0; o < owners; o++)
            {
                OwnerTopologyState s = states[o];
                if (!s.IsNew && (s.SourceOwner >= 0 ? s.SourceOwner : o) == FocusedOwnerId) { focused = o; break; }
                if (s.GlobalWeldedMap != null && s.JoinedSourceOwners != null && s.JoinedSourceOwners.Contains(FocusedOwnerId)) focused = o;
            }
            var carry = new TopologyCarry
            {
                Previous = this,
                Log = Log,
                FocusedOwnerId = focused,
                Rebuilt = new bool[owners],
                PositionsFromMesh = new bool[owners],
                WeldedNewToOld = new int[weldedOffsets[owners]],
                TriangleNewToOld = new int[triangleOffsets[owners]],
                WeldedPositions = new Vector3[weldedOffsets[owners]],
                CleanPositions = new Vector3[splitOffsets[owners]],
                Panels = new Dictionary<int, OwnerPanelState>()
            };
            for (int o = 0; o < owners; o++)
            {
                OwnerTopologyState state = states[o];
                // A new mesh's data is its source mesh's, through its maps; a kept mesh is its own.
                int src = state.SourceOwner >= 0 ? state.SourceOwner : o;
                carry.Rebuilt[o] = state.Operation != null;
                if (state.GlobalWeldedMap != null)
                {
                    // A Join result: its welded vertices and triangles map into several previous meshes.
                    // Its positions are read from the mesh, as an entry reads them: its parts may have
                    // had other edit frames, so carried edit-space positions would move its bytes.
                    Array.Copy(state.GlobalWeldedMap, 0, carry.WeldedNewToOld, weldedOffsets[o], weldedOffsets[o + 1] - weldedOffsets[o]);
                    Array.Copy(state.GlobalTriangleMap, 0, carry.TriangleNewToOld, triangleOffsets[o], triangleOffsets[o + 1] - triangleOffsets[o]);
                    carry.PositionsFromMesh[o] = true;
                    continue;
                }
                Compose(carry.WeldedNewToOld, weldedOffsets[o], weldedOffsets[o + 1] - weldedOffsets[o], state.WeldedMap, old.OwnerWeldedOffsets[src]);
                Compose(carry.TriangleNewToOld, triangleOffsets[o], triangleOffsets[o + 1] - triangleOffsets[o], state.TriangleMap, old.OwnerTriangleOffsets[src]);
                int splitCount = splitOffsets[o + 1] - splitOffsets[o];
                for (int s = 0; s < splitCount; s++)
                {
                    int from = old.OwnerSplitOffsets[src] + (state.SplitMap != null ? state.SplitMap[s] : s);
                    carry.CleanPositions[splitOffsets[o] + s] = _cleanPositions[from];
                }
                if (_ownerPanels.TryGetValue(EditSet.Owners[src].Id, out OwnerPanelState panel))
                    carry.Panels[o] = new OwnerPanelState
                    {
                        Baseline = GatherGroupSnapshot(panel.Baseline, state.WeldedMap),
                        Restore = GatherRestore(panel.Restore, state.WeldedMap),
                        Sides = panel.Sides
                    };
            }
            for (int w = 0; w < carry.WeldedPositions.Length; w++) carry.WeldedPositions[w] = old.WeldedPositions[carry.WeldedNewToOld[w]];
            // (A Join result's entries are not used: its positions come from its mesh.)

            // The selection as it stands: the vertex set, and the edges and faces of the select mode.
            carry.SelectMode = Elements != null ? Elements.Mode : ElementMode.Vertex;
            carry.SelectedVertices = new HashSet<int>(Selection.Selected);
            carry.ActiveVertex = Selection.ActiveVertex;
            if (Elements != null && carry.SelectMode != ElementMode.Vertex)
            {
                SurfaceTopology topology = Elements.Topology;
                carry.SelectedEdges = new HashSet<long>();
                for (int e = 0; e < topology.EdgeCount; e++)
                    if (Elements.IsEdgeSelected(e)) carry.SelectedEdges.Add(EdgeKey(topology.EdgeV0[e], topology.EdgeV1[e]));
                if (Elements.ActiveEdge >= 0) carry.ActiveEdge = EdgeKey(topology.EdgeV0[Elements.ActiveEdge], topology.EdgeV1[Elements.ActiveEdge]);
                carry.SelectedTriangles = new HashSet<int>();
                for (int t = 0; t < topology.TriangleCount; t++)
                    if (Elements.IsTriangleSelected(t)) carry.SelectedTriangles.Add(t);
                carry.ActiveTriangle = Elements.ActiveTriangle;
            }
            GatherCarriedHidden(carry);
            return carry;
        }

        static void Compose(int[] newToOld, int newStart, int count, int[] localMap, int oldStart)
        {
            for (int i = 0; i < count; i++) newToOld[newStart + i] = oldStart + (localMap != null ? localMap[i] : i);
        }

        static long EdgeKey(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;

        static VertexGroupSnapshot GatherGroupSnapshot(VertexGroupSnapshot snapshot, int[] weldedMap)
        {
            if (snapshot == null) return null;
            var gathered = new VertexGroupSnapshot();
            foreach (var item in snapshot.Entries)
                gathered.Entries[item.Key] = new VertexGroupSnapshot.Entry
                {
                    Type = item.Value.Type,
                    Weights = VertexGroupCollection.GatherWeights(item.Value.Weights, weldedMap) ?? Array.Empty<float>()
                };
            return gathered;
        }

        static Dictionary<string, float[]> GatherRestore(Dictionary<string, float[]> restore, int[] weldedMap)
        {
            if (restore == null) return null;
            var gathered = new Dictionary<string, float[]>(restore.Count, StringComparer.Ordinal);
            foreach (var item in restore) gathered[item.Key] = VertexGroupCollection.GatherWeights(item.Value, weldedMap);
            return gathered;
        }

        // ── Start's re-entry half ──

        /// <summary>The replaced session's positions and clean positions, gathered; written to every working mesh.</summary>
        void LoadCarriedPositions(TopologyCarry carry)
        {
            EditableMeshData data = EditData;
            for (int o = 0; o < EditSet.Owners.Count; o++)
            {
                int first = data.OwnerWeldedOffsets[o], end = data.OwnerWeldedOffsets[o + 1];
                if (carry.PositionsFromMesh != null && carry.PositionsFromMesh[o])
                {
                    // Read from the mesh, as an entry reads them; the clean positions are the same.
                    Array.Copy(data.Positions, data.OwnerSplitOffsets[o], carry.CleanPositions, data.OwnerSplitOffsets[o],
                        data.OwnerSplitOffsets[o + 1] - data.OwnerSplitOffsets[o]);
                    continue;
                }
                Array.Copy(carry.WeldedPositions, first, data.WeldedPositions, first, end - first);
                for (int w = first; w < end; w++)
                {
                    Vector3 position = data.WeldedPositions[w];
                    foreach (int s in data.Weld.WeldedToOriginal[w]) data.Positions[s] = position;
                }
            }
            data.ApplyToMesh(ActiveMesh);
            data.MarkBVHDirty();
            _cleanPositions = carry.CleanPositions;
            NoteCleanWritten();
            Proportional?.MarkDirty();
            ConfigureSmrWeightsForEdit();
        }

        /// <summary>The carried polygons, as faces (no file is read).</summary>
        void UseCarriedPolygons()
        {
            var clock = Stopwatch.StartNew();
            GuessMissingPolygons();
            ApplyGuessEverywhere();
            SessionFaces faces = EditSet.BuildFaces();
            Elements?.SetFaces(faces);
            _walks.Clear();
            PolygonSummary = $"Faces: {faces.PolygonFaceCount} polygons and {faces.FaceCount - faces.PolygonFaceCount} lone triangles; " +
                $"{faces.DiagonalCount} diagonals; polygons carried through the operation; in all {clock.Elapsed.TotalMilliseconds:F0} ms";
            Log?.Line(PolygonSummary);
        }

        /// <summary>The groups are the owners' (gathered); the panels and the focused mesh's group state come from the carry.</summary>
        void UseCarriedVertexGroups(TopologyCarry carry)
        {
            MeshEditOwner first = EditSet.Owners[0];
            VertexGroups = first.Groups;
            foreach (var item in carry.Panels) _ownerPanels[EditSet.Owners[item.Key].Id] = item.Value;
            if (_ownerPanels.TryGetValue(first.Id, out OwnerPanelState panel) && panel.Baseline != null)
            {
                _vertexGroupSnapshot = panel.Baseline;
                PaintRestoreSnapshots = panel.Restore;
                _humanoidBoneSides = panel.Sides;
            }
            else
            {
                if (ActiveRenderer is SkinnedMeshRenderer smr) _humanoidBoneSides = HumanoidBoneSideResolver.Build(smr);
                _vertexGroupSnapshot = VertexGroupSnapshot.Capture(VertexGroups);
            }
            _lastVertexGroupsVersion = VertexGroups.WeightsVersion;
            ToolMaskIndex = first.ToolMaskIndex;
            ToolMaskInvert = first.ToolMaskInvert;
            MaskGroupIndex = first.WeightOperationMaskIndex;
            MixerMaskGroupIndex = first.MixerMaskIndex;
            MixerMaskInvert = first.MixerMaskInvert;
            _maskPreviewGroupIndex = first.PreviewMaskIndex;
        }

        /// <summary>
        /// The selection through the maps: the primary set of the select mode (vertices, edges or
        /// faces) where it survived, the vertex set following it as everywhere (flush down), the active
        /// element where it survived. Edge and face ids are the new topology's.
        /// </summary>
        void LoadCarriedSelection(TopologyCarry carry)
        {
            if (Elements == null) return;
            var vertices = new List<int>();
            int active = -1;
            for (int w = 0; w < carry.WeldedNewToOld.Length; w++)
            {
                int old = carry.WeldedNewToOld[w];
                if (!carry.SelectedVertices.Contains(old)) continue;
                vertices.Add(w);
                if (active < 0 && old == carry.ActiveVertex) active = w;
            }
            var edges = new List<int>();
            int activeEdge = -1;
            var triangles = new List<int>();
            int activeTriangle = -1;
            if (carry.SelectMode == ElementMode.Edge && carry.SelectedEdges != null && carry.SelectedEdges.Count > 0)
            {
                SurfaceTopology topology = EditSet.Topology;
                for (int e = 0; e < topology.EdgeCount; e++)
                {
                    long key = EdgeKey(carry.WeldedNewToOld[topology.EdgeV0[e]], carry.WeldedNewToOld[topology.EdgeV1[e]]);
                    if (!carry.SelectedEdges.Contains(key)) continue;
                    edges.Add(e);
                    if (activeEdge < 0 && key == carry.ActiveEdge) activeEdge = e;
                }
            }
            if (carry.SelectMode == ElementMode.Face && carry.SelectedTriangles != null && carry.SelectedTriangles.Count > 0)
            {
                for (int t = 0; t < carry.TriangleNewToOld.Length; t++)
                {
                    int old = carry.TriangleNewToOld[t];
                    if (!carry.SelectedTriangles.Contains(old)) continue;
                    triangles.Add(t);
                    if (activeTriangle < 0 && old == carry.ActiveTriangle) activeTriangle = t;
                }
            }
            Elements.LoadCarried(carry.SelectMode, vertices, active, edges, activeEdge, triangles, activeTriangle);
        }

        /// <summary>
        /// The session settings, from <paramref name="other"/> (Docs/24, row 11): tool, brush, pivot,
        /// orientation, symmetry and Side Lock X, proportional settings, display toggles, the weight
        /// tools' rates. Run by a re-entry and by a resume, so settings never jump on Ctrl+Z: as in
        /// Blender, they are not part of undo. The reflection test holds this list complete.
        /// </summary>
        internal void CarrySettingsFrom(MeshEditorSession other)
        {
            if (other == null || other == this) return;
            ActiveTool = other.ActiveTool;
            _previousTool = other._previousTool;
            Pivot = other.Pivot;
            Orientation = other.Orientation;
            SymmetryTolerance = other.SymmetryTolerance;
            MirrorReference = other.MirrorReference;
            XRayMode = other.XRayMode;
            ShowAllVertices = other.ShowAllVertices;
            GroupWeightsView = other.GroupWeightsView;
            GroupWeightsShownView = other.GroupWeightsShownView;
            ShowWireframe = other.ShowWireframe;
            HideUnityGizmo = other.HideUnityGizmo;
            ShowWeightInfo = other.ShowWeightInfo;
            ShowMirrorDebug = other.ShowMirrorDebug;
            MirrorDebugMode = other.MirrorDebugMode;
            UseSkinnedDisplay = other.UseSkinnedDisplay;
            ProportionalSymmetryMode = other.ProportionalSymmetryMode;
            SculptBrush = other.SculptBrush;
            ShowGroupWeights = other.ShowGroupWeights;
            AutoNormalize = other.AutoNormalize;
            WeightPaintSmoothSpeed = other.WeightPaintSmoothSpeed;
            WeightPaintBrushSpeed = other.WeightPaintBrushSpeed;
            SyncShapeSelectionByName = other.SyncShapeSelectionByName;
            SyncActiveGroupByName = other.SyncActiveGroupByName;
            _mixerCompositeShapes.Clear();
            _mixerCompositeShapes.AddRange(other._mixerCompositeShapes);
            ClaimedOperationFolders.UnionWith(other.ClaimedOperationFolders);   // never reuse a folder number (Docs/36)
            OperationFoldersThisSave.UnionWith(other.OperationFoldersThisSave);   // one save's operations share a folder
            if (Proportional != null && other.Proportional != null)
            {
                Proportional.Enabled = other.Proportional.Enabled;
                Proportional.Radius = other.Proportional.Radius;
                Proportional.Falloff = other.Proportional.Falloff;
                Proportional.ConnectedOnly = other.Proportional.ConnectedOnly;
                Proportional.SoftEnds = other.Proportional.SoftEnds;
                Proportional.MarkDirty();
            }
            Array.Copy(other._mirrorFidelityVerdict, _mirrorFidelityVerdict, _mirrorFidelityVerdict.Length);
            // Symmetry: the axes in use get their maps (built now, over this session's geometry, as
            // a toggle would build them); the others give theirs back. No fidelity line: the
            // verdicts came along.
            _symmetryXEnabled = other._symmetryXEnabled;
            _symmetryYEnabled = other._symmetryYEnabled;
            _symmetryZEnabled = other._symmetryZEnabled;
            _sideLockX = other._sideLockX;
            for (int k = 0; k < 3; k++)
            {
                var axis = (SymmetryAxis)k;
                if (SymmetryAxisInUse(axis)) EnsureSymmetryMap(axis);
                else ReleaseSymmetryMapIfUnused(axis);
            }
        }

        // ── Suspend and resume ──

        /// <summary>
        /// Step aside for another session of the chain (Docs/24, step 6): the tools let go of this
        /// session (<see cref="Switching"/>), its set releases the renderers' lock without touching
        /// them, and what is cheap to rebuild is given back (raycast trees, GPU buffers, skinned
        /// display). Its history, selection, documents, groups and working meshes stay exactly.
        /// </summary>
        internal void SuspendForSwitch()
        {
            RaiseSwitching();
            WeightBrushReach.Drop();
            _gesture = null;
            EditSet.Suspend();
            GPURenderer?.Dispose();
            GPURenderer = null;
            Overlay?.Dispose();
            Overlay = null;
            SkinnedDisplay?.Dispose();
            SkinnedDisplay = null;
            if (_instance == this) _instance = null;
            TopologyStepProbe?.Invoke("suspend");
        }

        /// <summary>
        /// Become the running session again (Ctrl+Z or Ctrl+Y across an operation, or a failed
        /// operation): the renderers show this session's working meshes, the lock and the scene-save
        /// guard are taken, the GPU parts and the picture are rebuilt. With <paramref name="settingsFrom"/>
        /// the session settings follow the session it replaces (<see cref="CarrySettingsFrom"/>).
        /// </summary>
        internal void ResumeFromSwitch(MeshEditorSession settingsFrom)
        {
            EditSet.Attach(zeroNativeShapeWeights: true, switching: true);
            try
            {
                TopologyStepProbe?.Invoke("resume");
                CreateDotRenderer();
                CreateOverlay();
                if (ActiveRenderer is SkinnedMeshRenderer) SkinnedDisplay = new SkinnedDisplayProvider();
                CarrySettingsFrom(settingsFrom);
                _hiddenSyncedVersion = int.MinValue;   // its hidden elements decide the renderers again
                SyncHiddenState();
                MarkOverlayDirty();
                Proportional?.MarkDirty();
                RebuildDisplayComposite();
                _instance = this;
                SceneView.RepaintAll();
            }
            catch
            {
                SuspendForSwitch();
                throw;
            }
        }

        /// <summary>
        /// Dispose a session the topology stack lets go of (a budget drop, a save, Discard, a new
        /// action after a resume). It is suspended, so no renderer is touched; its working meshes are
        /// destroyed and its holds on the topology bases released.
        /// </summary>
        internal void DisposeSuspended()
        {
            OnEnter = null;
            OnExit = null;
            OnSelectionChanged = null;
            OnMeshModified = null;
            GPURenderer?.Dispose();
            GPURenderer = null;
            Overlay?.Dispose();
            Overlay = null;
            SkinnedDisplay?.Dispose();
            SkinnedDisplay = null;
            EditSet?.Dispose();
            ClippingDetector.Clear();
            ContextMeshes.Clear();
            ClearHistory();
            Selection?.ClearUndoHistory();
            WeightBrushReach.Drop();
            Elements = null;
            _gesture = null;
        }

        static void RaiseSwitching()
        {
            Action switching = Switching;
            if (switching == null) return;
            foreach (Action listener in switching.GetInvocationList())
            {
                try { listener(); }
                catch (Exception e)
                {
                    Debug.LogError("[Mesh Editor] Letting go of the replaced session failed in "
                        + listener.Method.DeclaringType?.Name + "." + listener.Method.Name + ".\n" + e);
                }
            }
        }

        // ── Status ──

        /// <summary>One line for the user: the Scene view's notification and the run log (Docs/24, step 8).</summary>
        internal void ReportStatus(string text)
        {
            LastStatus = text;
            Log?.Line(text);
            SceneView view = SceneView.lastActiveSceneView;
            if (view != null) view.ShowNotification(new GUIContent(text), 3.0);
        }

        /// <summary>
        /// A selection's line: the status bar shows it for a few seconds, and the Scene view's centre
        /// stays clear. Selecting comes in quick runs, and a bubble over the mesh at every click got
        /// in the way (the owner, 2.0.48).
        /// </summary>
        internal void ReportSelectStatus(string text)
        {
            LastStatus = text;
            Log?.Line(text);
            MeshEditorSceneViewHandler.ShowBarMessage(text);
        }

        /// <summary>
        /// A tool did not do what was asked: said where it cannot be missed. The Scene view's notification, the
        /// status bar in the warning color for longer, and a Console warning. The bar's gray line alone went
        /// unseen (the owner, 2026-11-27, Docs/51).
        /// </summary>
        internal void ReportWarning(string text, bool full = true)
        {
            // The notification may break the text in two lines; the bar, the run log and the Console get one.
            string line = text.Replace("\n", " ");
            LastStatus = line;
            Log?.Line(line);
            MeshEditorSceneViewHandler.ShowBarMessage(line, warning: true);
            // Not full: the bar's line only (a first tap, or past WarningPacer's few a minute).
            if (!full) return;
            SceneView view = SceneView.lastActiveSceneView;
            if (view != null) view.ShowNotification(new GUIContent(text), 5.0);
            Debug.LogWarning("[Mesh Editor] " + line);
        }

        /// <summary>
        /// The status line (Docs/24, step 8). A Delete says what went, as page 24 has it: "Deleted
        /// 1,204 faces and 640 vertices on Shirt · 0.62 s", one part per mesh. Other operations:
        /// "Split Faces on Shirt: +0 faces, +96 vertices · 0.40 s".
        /// </summary>
        static string DescribeOperation(string label, MeshOperation operation, MeshEditorSession started, bool[] rebuilt, int firstNew, double seconds)
        {
            if (firstNew < started.EditSet.Owners.Count) return DescribeNewMeshes(label, started, firstNew, seconds);
            var parts = new List<string>();
            var names = new List<string>();
            var removed = new TopologyOperationRecord();
            foreach (MeshEditOwner owner in started.EditSet.Owners)
            {
                if (!rebuilt[owner.Id] || owner.UnsavedOperations.Count == 0) continue;
                TopologyOperationRecord last = owner.UnsavedOperations[owner.UnsavedOperations.Count - 1];
                names.Add(OwnerName(owner));
                removed.FacesBefore += last.FacesBefore;
                removed.FacesAfter += last.FacesAfter;
                removed.WeldedBefore += last.WeldedBefore;
                removed.WeldedAfter += last.WeldedAfter;
                parts.Add(operation == MeshOperation.Delete
                    ? $"{last.DescribeRemoved()} on {OwnerName(owner)}"
                    : $"{OwnerName(owner)}: {last.Describe().Substring(label.Length).Trim()}");
            }
            if (operation != MeshOperation.Delete) return $"{label} on {string.Join("; ", parts)} · {seconds:F2} s";
            if (parts.Count <= MeshesNamedInTheStatus) return $"Deleted {string.Join(", ", parts)} · {seconds:F2} s";
            // Many meshes at once (a box across the outfit): the totals and the names, so the line
            // still fits the Scene view; every mesh's counts are in the run log (the experience
            // review of 2026-10-10).
            started.Log?.Line($"{label}, each mesh: {string.Join(", ", parts)}");
            string shown = string.Join(", ", names.GetRange(0, MeshesNamedInTheStatus)) + $" and {names.Count - MeshesNamedInTheStatus} more";
            return $"Deleted {removed.DescribeRemoved()} on {names.Count} meshes ({shown}) · {seconds:F2} s";
        }

        /// <summary>A Delete's status line names each mesh with its counts up to this many meshes; beyond, the totals.</summary>
        internal const int MeshesNamedInTheStatus = 3;

        /// <summary>
        /// The status line of an operation that made meshes: "Separated 1,204 faces of Shirt into
        /// Shirt.001 · 0.52 s"; "Duplicated ..." for a Duplicate. Beyond three new meshes,
        /// the count and the first names; every one is in the run log.
        /// </summary>
        static string DescribeNewMeshes(string label, MeshEditorSession started, int firstNew, double seconds)
        {
            var parts = new List<string>();
            var names = new List<string>();
            for (int o = firstNew; o < started.EditSet.Owners.Count; o++)
            {
                MeshEditOwner owner = started.EditSet.Owners[o];
                TopologyOperationRecord record = owner.UnsavedOperations.Count > 0 ? owner.UnsavedOperations[owner.UnsavedOperations.Count - 1] : null;
                if (record == null) continue;
                names.Add(OwnerName(owner));
                parts.Add(record.JoinedNames != null
                    ? $"{string.Join(", ", record.JoinedNames)} into {OwnerName(owner)} ({record.FacesAfter:N0} {(record.FacesAfter == 1 ? "face" : "faces")})"
                    : $"{record.FacesAfter:N0} {(record.FacesAfter == 1 ? "face" : "faces")} of {record.PieceOf} into {OwnerName(owner)}");
            }
            string verb = label == JoinLabel ? "Joined" : label.StartsWith("Duplicate", StringComparison.Ordinal) ? "Duplicated" : "Separated";
            if (parts.Count <= MeshesNamedInTheStatus) return $"{verb} {string.Join("; ", parts)} · {seconds:F2} s";
            started.Log?.Line($"{label}, each new mesh: {string.Join("; ", parts)}");
            return $"{verb} into {parts.Count} new meshes ({string.Join(", ", names.GetRange(0, MeshesNamedInTheStatus))} and {parts.Count - MeshesNamedInTheStatus} more) · {seconds:F2} s";
        }

        // ── What a cross-undo would also take back (Docs/24, D4) ──

        sealed class ShapeStamp
        {
            public string Owner;
            public List<(ShapeId id, string name, int frameVersion)> Channels = new List<(ShapeId, string, int)>();
            public int BasisVersion;
            public List<string> Groups = new List<string>();
        }

        ShapeStamp[] _shapeStamp;

        /// <summary>The shape and group structure as this session starts: what its later commands are measured against.</summary>
        internal void TakeShapeStamp()
        {
            _shapeStamp = new ShapeStamp[EditSet.Owners.Count];
            for (int o = 0; o < _shapeStamp.Length; o++)
            {
                MeshEditOwner owner = EditSet.Owners[o];
                var stamp = new ShapeStamp { Owner = OwnerName(owner), BasisVersion = owner.Shapes.Basis.Version };
                foreach (ShapeChannel c in owner.Shapes.Channels) stamp.Channels.Add((c.Id, c.Name, c.FrameVersion));
                foreach (VertexGroup g in owner.Groups.Groups) if (g != null) stamp.Groups.Add(g.Type + ":" + g.Name);
                _shapeStamp[o] = stamp;
            }
        }

        /// <summary>
        /// The commands this session ran on shapes and groups since it started, which no history step
        /// takes back: rename, add, delete, reorder, Apply To Basis and the like, and group adds and
        /// deletes. Empty when there are none. A Ctrl+Z across the operation that started this session
        /// would take them back too, so it asks first.
        /// </summary>
        internal List<string> CommandsSinceStart()
        {
            var said = new List<string>();
            if (_shapeStamp == null) return said;
            bool several = EditSet.Owners.Count > 1;
            for (int o = 0; o < _shapeStamp.Length && o < EditSet.Owners.Count; o++)
            {
                ShapeStamp stamp = _shapeStamp[o];
                MeshEditOwner owner = EditSet.Owners[o];
                string on = several ? $" on {stamp.Owner}" : "";
                var before = new Dictionary<ShapeId, (string name, int frameVersion)>();
                var order = new List<ShapeId>();
                foreach (var c in stamp.Channels) { before[c.id] = (c.name, c.frameVersion); order.Add(c.id); }
                var survivors = new List<ShapeId>();
                foreach (ShapeChannel c in owner.Shapes.Channels)
                {
                    if (!before.TryGetValue(c.Id, out var was)) { said.Add($"add {c.Name}{on}"); continue; }
                    survivors.Add(c.Id);
                    if (was.name != c.Name) said.Add($"rename {was.name} → {c.Name}{on}");
                    if (was.frameVersion != c.FrameVersion) said.Add($"new frames of {c.Name}{on}");
                }
                foreach (var c in stamp.Channels) if (owner.Shapes.FindById(c.id) == null) said.Add($"delete {c.name}{on}");
                var kept = order.FindAll(id => survivors.Contains(id));
                for (int i = 0; i < kept.Count; i++) if (kept[i] != survivors[i]) { said.Add($"the shape order{on}"); break; }
                if (owner.Shapes.Basis.Version != stamp.BasisVersion) said.Add($"a change of the basis (Apply To Basis){on}");
                var groupsNow = new List<string>();
                foreach (VertexGroup g in owner.Groups.Groups) if (g != null) groupsNow.Add(g.Type + ":" + g.Name);
                foreach (string g in groupsNow) if (!stamp.Groups.Contains(g)) said.Add($"add group {g.Substring(g.IndexOf(':') + 1)}{on}");
                foreach (string g in stamp.Groups) if (!groupsNow.Contains(g)) said.Add($"delete group {g.Substring(g.IndexOf(':') + 1)}{on}");
            }
            return said;
        }
    }
}
