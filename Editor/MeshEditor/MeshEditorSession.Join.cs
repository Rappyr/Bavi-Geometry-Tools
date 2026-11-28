using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.Shapes;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// JOIN (Ctrl+J; Docs/24, "Join (Ctrl+J) in edit mode"): every mesh of the session whose Edits box
    /// is on goes into one new mesh, after a question that names them (the owner's answer of
    /// 2026-10-09). The new mesh gets an object next to the focused mesh, "Shirt_Joined", and the
    /// session goes on with it in place of the joined meshes.
    ///
    /// | Rule | Why |
    /// |---|---|
    /// | A new mesh, never one of the inputs overwritten | The owner's preference: non-destructive |
    /// | The inputs' objects stay: hidden while the session runs, switched off when the joined mesh is saved, back on if it is not. Never deleted, never deactivated | Two copies of one surface fight on screen; deactivating an object stops what hangs under it (PhysBones) |
    /// | Each input's edits so far go into the joined mesh (its document with every working delta committed, on a copy) | What the user sees is what is joined. The inputs' own files are not written (decision D12 is later work); the review says so |
    /// | Bones, skin, shapes by name, slots, groups by name, polygons and the weld: <see cref="MeshJoin"/> and the gathers | The parts never weld, loops keep the authors' polygons |
    /// | Ctrl+Z resumes the session before the Join: the inputs are back, editable, and the new object is hidden | The topology stack, as for every operation |
    /// | Refused: fewer than two meshes; skinned and static together; static meshes with different transforms; skins of more than four influences; two groups of one name | Not built yet (D13, D14), or would mix data up |
    ///
    /// The joined mesh's positions are read from it, as an entry reads them, not carried: its parts
    /// may have had other edit frames (page 21's case), and a carried edit-space position would be
    /// written back through another frame.
    /// </summary>
    public partial class MeshEditorSession
    {
        internal const string JoinLabel = "Join";

        /// <summary>Test seam: answers the Join question (title, message) → go on. Null shows Unity's dialog.</summary>
        internal static Func<string, string, bool> JoinConfirm;

        /// <summary>The meshes a Join takes: every mesh whose Edits box is on, the focused one first.</summary>
        internal List<int> JoinInputs()
        {
            var inputs = new List<int>();
            if (EditSet.Owners[FocusedOwnerId].Editable) inputs.Add(FocusedOwnerId);
            foreach (MeshEditOwner owner in EditSet.Owners)
                if (owner.Editable && owner.Id != FocusedOwnerId) inputs.Add(owner.Id);
            return inputs;
        }

        static bool IsSkinned(MeshEditOwner owner) =>
            owner.Renderer is SkinnedMeshRenderer smr && smr.bones != null && smr.bones.Length > 0 && owner.WorkingMesh.GetBonesPerVertex().Length > 0;

        /// <summary>Why Ctrl+J cannot run now, in the words its greyed menu item shows, or null.</summary>
        internal string JoinRefusal()
        {
            string busy = TopologyRefusal();
            if (busy != null) return busy;
            List<int> inputs = JoinInputs();
            if (inputs.Count < 2)
                return EditSet.Owners.Count < 2 ? "it needs two or more meshes in edit mode" : "it needs two or more meshes whose Edits box is on";
            MeshEditOwner first = EditSet.Owners[inputs[0]];
            bool skinned = IsSkinned(first);
            foreach (int o in inputs)
            {
                MeshEditOwner owner = EditSet.Owners[o];
                if (IsSkinned(owner) != skinned)
                    return "skinned and static meshes cannot be joined yet (binding a static mesh to a bone comes later)";
                if (!skinned && !owner.Renderer.transform.localToWorldMatrix.Equals(first.Renderer.transform.localToWorldMatrix))
                    return "static meshes in different places cannot be joined yet (moving one into the other's space comes later)";
                if (skinned && (owner.WorkingMesh.skinWeightBufferLayout == SkinWeights.Unlimited))
                    return $"'{OwnerName(owner)}' has vertices with more than four bone influences; joining such skins is not built yet";
                string duplicate = DuplicateGroupName(owner);
                if (duplicate != null)
                    return $"'{OwnerName(owner)}' has two vertex groups named '{duplicate}'; groups are joined by name, rename one first";
            }
            return null;
        }

        /// <summary>The joined mesh's name: "Shirt_Joined", numbered when taken next to it.</summary>
        string JoinName(MeshEditOwner active)
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Transform parent = active.Renderer.transform.parent;
            if (parent != null) foreach (Transform child in parent) used.Add(child.name);
            else foreach (GameObject root in active.Renderer.gameObject.scene.GetRootGameObjects()) used.Add(root.name);
            foreach (MeshEditOwner other in EditSet.Owners) used.Add(OwnerName(other));
            string name = OwnerName(active) + "_Joined";
            for (int k = 1; used.Contains(name); k++) name = $"{OwnerName(active)}_Joined.{k:000}";
            return name;
        }

        /// <summary>
        /// Ctrl+J: the question, then the Join (the class summary's rules). Returns what happened: the
        /// session it started (now the running one), or why nothing changed.
        /// </summary>
        internal TopologyEditResult JoinMeshes(bool ask = true)
        {
            string refusal = JoinRefusal();
            if (refusal != null) return Refuse(JoinLabel, refusal);
            List<int> inputs = JoinInputs();
            MeshEditOwner active = EditSet.Owners[inputs[0]];
            string name = JoinName(active);
            var names = inputs.ConvertAll(o => OwnerName(EditSet.Owners[o]));
            if (ask)
            {
                string list = names.Count == 2 ? $"{names[0]} and {names[1]}" : string.Join(", ", names.GetRange(0, names.Count - 1)) + " and " + names[names.Count - 1];
                string left = EditSet.Owners.Count > inputs.Count ? $"\n\nMeshes whose Edits box is off are left out ({EditSet.Owners.Count - inputs.Count})." : "";
                string message = $"Join {list} ({inputs.Count} meshes whose Edits box is on) into a new mesh, {name}?\n\n" +
                                 $"The new mesh gets an object next to {OwnerName(active)}. The joined meshes' objects stay in the scene: hidden while " +
                                 "you edit, switched off when the new mesh is saved. Nothing is deleted, and Ctrl+Z takes the Join back." + left;
                bool go = JoinConfirm != null ? JoinConfirm("Join Meshes", message) : EditorUtility.DisplayDialog("Join Meshes", message, "Join", "Cancel");
                if (!go) return Refuse(JoinLabel, "canceled");
            }
            var request = new JoinTopologyRequest { Inputs = inputs, Name = name };
            return ApplyTopology(null, null, request, JoinLabel, MeshOperation.Join);
        }

        /// <summary>A Join's request against this session: two or more distinct meshes of it, no other plan.</summary>
        string CheckJoin(JoinTopologyRequest join, IReadOnlyList<OwnerTopologyPlan> plans, IReadOnlyList<NewMeshTopologyPlan> newMeshes)
        {
            if ((plans?.Count ?? 0) + (newMeshes?.Count ?? 0) > 0) return "a Join is an operation of its own";
            if (join.Inputs == null || join.Inputs.Count < 2) return "it needs two or more meshes";
            var seen = new HashSet<int>();
            foreach (int o in join.Inputs)
                if (o < 0 || o >= EditSet.Owners.Count || !seen.Add(o)) return "the Join names a mesh twice, or one that is not in the session";
            if (string.IsNullOrEmpty(join.Name)) return "the joined mesh has no name";
            return null;
        }

        /// <summary>The states of a Join: the meshes that stay, untouched and in their order, then the joined mesh.</summary>
        OwnerTopologyState[] BuildJoinStates(JoinTopologyRequest join, string label, MeshOperation operation, Dictionary<string, double> steps)
        {
            var states = new List<OwnerTopologyState>();
            var inputs = new HashSet<int>(join.Inputs);
            try
            {
                for (int o = 0; o < EditSet.Owners.Count; o++)
                {
                    if (inputs.Contains(o)) continue;
                    OwnerTopologyState kept = BuildOwnerState(EditSet.Owners[o], null, label, operation, steps);
                    kept.SourceOwner = o;
                    states.Add(kept);
                }
                states.Add(BuildJoinedState(join, label, operation));
                return states.ToArray();
            }
            catch
            {
                foreach (OwnerTopologyState state in states) state.DisposeUnused();
                throw;
            }
        }

        /// <summary>
        /// The joined mesh's state: each input's mesh with its edits (<see cref="JoinInputMesh"/>), joined
        /// by <see cref="MeshJoin"/>; its object next to the active mesh; its document read from it as an
        /// entry reads one; its weld, polygons and groups gathered from the inputs'; its maps into the
        /// previous session's aggregate, for the selection.
        /// </summary>
        OwnerTopologyState BuildJoinedState(JoinTopologyRequest join, string label, MeshOperation operation)
        {
            List<MeshEditOwner> owners = join.Inputs.ConvertAll(o => EditSet.Owners[o]);
            MeshEditOwner active = owners[0];
            var cleans = new Mesh[owners.Count];
            MeshJoin.Result joined = null;
            var state = new OwnerTopologyState
            {
                SourceOwner = join.Inputs[0],
                PositionsFromMesh = true,
                JoinedSourceOwners = new List<int>(join.Inputs)
            };
            try
            {
                var inputs = new List<MeshJoin.Input>();
                for (int m = 0; m < owners.Count; m++)
                {
                    cleans[m] = JoinInputMesh(owners[m]);
                    inputs.Add(new MeshJoin.Input
                    {
                        Mesh = cleans[m],
                        Bones = owners[m].Renderer is SkinnedMeshRenderer smr && smr.bones != null ? smr.bones : Array.Empty<Transform>(),
                        Materials = owners[m].Materials ?? Array.Empty<Material>(),
                        Name = OwnerName(owners[m])
                    });
                }
                joined = MeshJoin.Join(inputs, join.Name);
                TopologyPlan plan = joined.Plan;

                Renderer renderer = ProvisionalObjects.Create(active.Renderer, join.Name, joined.Materials);
                state.NewRenderer = renderer;
                if (renderer is SkinnedMeshRenderer joinedSmr) joinedSmr.bones = joined.Bones;
                state.NewMaterials = joined.Materials;
                state.NewBones = joined.Bones;
                state.NewBindPoses = joined.Mesh.bindposes;
                state.NewFrom = active.SavedMesh != null ? active.SavedMesh : active.IsNew ? active.NewFrom : active.OriginMesh;
                state.MadeBy = OriginForOperation(active, label, MeshOperation.Join);

                state.Base = joined.Mesh;
                joined.Mesh = null;
                state.Base.name = join.Name + " (topology base)";
                SessionMeshes.Adopt(state.Base);

                TopologyWeld weld = TopologyGather.Weld(owners.ConvertAll(o => o.LocalData.Weld.OriginalToWelded), plan);
                state.Shapes = ShapeDocument.FromMesh(state.Base, weld.Map);
                state.Baseline = state.Shapes.TakeSnapshot();
                state.Working = CopyWorkingMesh(state.Base, state.Shapes);
                state.Working.name = join.Name + MeshNaming.EditingTag;
                state.LocalData = EditableMeshData.FromMesh(state.Working, renderer.transform, weld.Map.OriginalToWelded);
                state.Shapes.ShareWeld(state.LocalData.Weld);
                state.LocalData.UpdateTransform(ComputeMeshToWorldMatrix(renderer, state.Base));
                state.LocalData.AverageEdgeLength = active.LocalData.AverageEdgeLength;

                state.Groups = JoinedGroups(owners, weld, state.Base, renderer, state.LocalData.Weld, out state.GroupOf);
                state.Polygons = TopologyGather.Polygons(owners.ConvertAll(o => o.RealPolygons), plan, out _);
                // A join with a guessed part is guessed as a whole: the save writes no polygons for it.
                state.PolygonsGuessed = owners.Exists(o => o.RealPolygonsGuessed);
                state.TriangleMaterialSlots = (int[])plan.TriangleSubmesh.Clone();
                state.WeldedMaterialSlots = MeshEditSet.WeldedMaterialSlotsOf(state.TriangleMaterialSlots, state.LocalData.Triangles, state.LocalData.Weld);

                // Where each welded vertex and triangle was in the previous session, for the selection.
                EditableMeshData old = EditSet.Data;
                state.GlobalWeldedMap = new int[weld.WeldedCount];
                for (int w = 0; w < weld.WeldedCount; w++)
                    state.GlobalWeldedMap[w] = old.OwnerWeldedOffsets[join.Inputs[weld.SourceMeshOfWelded(w)]] + weld.WeldedSource[w];
                state.GlobalTriangleMap = new int[plan.TriangleCount];
                for (int t = 0; t < plan.TriangleCount; t++)
                    state.GlobalTriangleMap[t] = old.OwnerTriangleOffsets[join.Inputs[plan.SourceMeshOfTriangle(t)]] + plan.TriangleSource[t];

                // Hidden while the result is edited: the inputs that are objects of the scene, and what
                // they themselves had joined. A provisional input hides with the session that has it.
                var hidden = new List<Renderer>();
                var hiddenMeshes = new List<Mesh>();
                var edited = new List<string>();
                var weights = new Dictionary<string, float>(StringComparer.Ordinal);
                foreach (MeshEditOwner owner in owners)
                {
                    if (!owner.IsNew && owner.Renderer != null) hidden.Add(owner.Renderer);
                    hidden.AddRange(owner.JoinedFrom);
                    // Their saved meshes, for the joined mesh's record (2.1.0, Docs/46): what each input goes back to when it leaves.
                    Mesh saved = owner.SavedMesh != null ? owner.SavedMesh : owner.OriginMesh;
                    if (!owner.IsNew && saved != null && !hiddenMeshes.Contains(saved)) hiddenMeshes.Add(saved);
                    foreach (Mesh m in owner.JoinedFromMeshes) if (m != null && !hiddenMeshes.Contains(m)) hiddenMeshes.Add(m);
                    if (!owner.IsNew && (owner.TopologyChanged || owner.Groups.IsDirty || ShapeChangeLog.HasChangesToSave(owner.Shapes, owner.Baseline)))
                        edited.Add(OwnerName(owner));
                    // By each shape's name now, through its id (2.1.0, Docs/46): a shape renamed before the Join (Smile at 30,
                    // renamed Grin) kept its value only under the old name, and the joined Grin started at 0. The first input wins.
                    foreach (ShapeChannel channel in owner.Shapes.Channels)
                        if (owner.OriginalPreview.TryGetValue(channel.Id, out float value) && !weights.ContainsKey(channel.Name))
                            weights.Add(channel.Name, value);
                }
                state.JoinedFrom = hidden.ToArray();
                state.JoinedFromMeshes = hiddenMeshes.ToArray();
                state.ShapeWeightsByName = weights;
                state.JoinNotes = new List<string>(joined.Notes);
                if (edited.Count > 0)
                    state.JoinNotes.Add($"Edits made to {string.Join(", ", edited)} before the Join are saved in {join.Name} only; their own files stay as they were.");

                var names = owners.ConvertAll(OwnerName).ToArray();
                state.Operation = new TopologyOperationRecord
                {
                    Label = label,
                    Operation = operation,
                    Time = DateTime.Now,
                    PieceOf = names[0],
                    JoinedNames = names,
                    TrianglesAfter = state.LocalData.TriangleCount,
                    VerticesAfter = state.LocalData.VertexCount,
                    WeldedAfter = state.LocalData.Weld.WeldedCount,
                    FacesAfter = FaceCount(state.Polygons, state.LocalData.TriangleCount)
                };
                return state;
            }
            catch
            {
                state.DisposeUnused();
                if (joined?.Mesh != null) Object.DestroyImmediate(joined.Mesh);
                throw;
            }
            finally
            {
                foreach (Mesh clean in cleans) if (clean != null) Object.DestroyImmediate(clean);
            }
        }

        /// <summary>
        /// One input of a Join as it looks now: its document copied, every working delta committed on
        /// the copy (the session before the Join keeps its own document as it was, for Ctrl+Z), built
        /// into a clean mesh with every shape on it, over its working mesh's streams and skin.
        /// </summary>
        static Mesh JoinInputMesh(MeshEditOwner owner)
        {
            ShapeDocument copy = ShapeGather.Document(owner.Shapes, null, null, owner.Shapes.Weld);
            ShapeCommands.CommitBasisWorking(copy);
            foreach (ShapeChannel channel in copy.Channels)
                if (channel.HasWorkingDelta) ShapeCommands.CommitWorking(copy, channel.Id);
            Mesh clean = ShapeMeshProjection.BuildPersistMesh(copy, owner.WorkingMesh);
            clean.name = OwnerName(owner);
            return clean;
        }

        /// <summary>
        /// The joined mesh's groups: its bones as bone groups, read from its skin as an entry reads them;
        /// then every custom and mask group by name, the active mesh's first, each input's weights on
        /// its own vertices and zero where an input has no such group.
        /// </summary>
        static VertexGroupCollection JoinedGroups(List<MeshEditOwner> owners, TopologyWeld weld, Mesh joinedBase, Renderer renderer,
            WeldMap sessionWeld, out Dictionary<VertexGroup, VertexGroup> groupOf)
        {
            var groups = new VertexGroupCollection();
            groupOf = new Dictionary<VertexGroup, VertexGroup>();
            if (renderer is SkinnedMeshRenderer smr)
            {
                groups.PopulateBoneGroups(joinedBase, smr, sessionWeld);
                groups.ApplyBonePairs(smr, BonePairs.Cached(smr));
            }
            var merged = new Dictionary<string, VertexGroup>(StringComparer.Ordinal);
            var perInput = new List<Dictionary<string, VertexGroup>>();
            foreach (MeshEditOwner owner in owners)
            {
                var own = new Dictionary<string, VertexGroup>(StringComparer.Ordinal);
                foreach (VertexGroup group in owner.Groups.Groups)
                {
                    if (group == null || group.Type == VertexGroupType.Bone) continue;
                    string key = group.Type + ":" + group.Name;
                    own[key] = group;
                    if (!merged.TryGetValue(key, out VertexGroup into))
                    {
                        into = new VertexGroup(group.Name, group.Type, weld.WeldedCount) { IsLocked = group.IsLocked };
                        merged.Add(key, into);
                        groups.Groups.Add(into);
                    }
                    groupOf[group] = into;
                }
                perInput.Add(own);
            }
            foreach (var item in merged)
                for (int w = 0; w < weld.WeldedCount; w++)
                    item.Value.Weights[w] = perInput[weld.SourceMeshOfWelded(w)].TryGetValue(item.Key, out VertexGroup from) ? from.Weights[weld.WeldedSource[w]] : 0f;
            // The active mesh's painted group stays painted on the joined mesh (exactly one of its name and type), else none.
            VertexGroup painted = owners.Count > 0 ? owners[0].Groups?.ActiveGroup : null;
            groups.ActiveIndex = painted != null ? groups.IndexOfOnly(painted.Name, painted.Type) : -1;
            return groups;
        }
    }
}
