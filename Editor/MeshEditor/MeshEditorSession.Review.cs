using System.Collections.Generic;
using System.IO;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.MeshEditor.UI;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// THE EXIT REVIEW'S MESHES AND FILES (Docs/24, "The exit review"), beside the shape and group
    /// rows the review always had.
    ///
    /// | Section | Built from | Effect |
    /// |---|---|---|
    /// | A family per existing mesh with something to save, with the meshes made from it this session (Separate, Copy Selection to New Mesh): "Shirt (from Shirt.fbx): 2 meshes" | The meshes whose rows, group changes, shape order or topology would write a version | Unticked ("leave as it was"): nothing of it is written, whatever its rows say; its renderer keeps the mesh it had and its new objects are removed (<see cref="SaveChangesResult.LeftAsItWas"/>) |
    /// | Its Scene lines: "New object Shirt.001 next to Shirt" | Each new mesh | None: what the save does to the scene |
    /// | Its Geometry rows: "Shirt: Delete Faces -1,234 faces, -640 vertices" | <see cref="GeometryLines"/> | None: informational. Cancel, then Ctrl+Z, takes an operation back |
    /// | Files: every path the save creates | The safe writer's plan with nothing written (<see cref="PlanSaveFiles"/>), for the families still ticked | None |
    /// </summary>
    public partial class MeshEditorSession
    {
        /// <summary>The review's families and Files plan for the rows and group changes it shows; <paramref name="folder"/> is the save's output folder.</summary>
        internal SaveReview BuildReview(List<SaveDialogRow> rows, List<VertexGroupChange> groups, string folder)
        {
            rows ??= new List<SaveDialogRow>();
            groups ??= new List<VertexGroupChange>();
            var review = new SaveReview();
            var familyOf = new Dictionary<int, SaveReviewFamily>();
            foreach (MeshEditOwner owner in EditSet.Owners)
            {
                if (!OwnerHasSomethingToSave(owner, rows, groups)) continue;
                int head = owner.FamilyParentId >= 0 ? owner.FamilyParentId : owner.Id;
                if (!familyOf.TryGetValue(head, out SaveReviewFamily family))
                {
                    family = new SaveReviewFamily { OwnerId = head, Name = OwnerName(EditSet.Owners[head]) };
                    familyOf.Add(head, family);
                    review.Families.Add(family);
                }
                family.Members.Add(owner.Id);
                if (owner.WritesNewLineage)
                {
                    family.NewMemberIds.Add(owner.Id);
                    family.NewMeshes++;
                    if (owner.MadeBy == null || !owner.MadeBy.Confirmed) family.UnconfirmedNewMeshes++;
                }
                family.Geometry.AddRange(GeometryLinesOf(owner));
                if (owner.IsNew) family.Scene.Add(SceneLine(owner));
                if (owner.JoinedFrom.Length > 0)
                {
                    var hidden = new List<string>();
                    foreach (Renderer joined in owner.JoinedFrom) if (joined != null) hidden.Add(joined.name);
                    string off = $"{string.Join(", ", hidden)}: {(hidden.Count == 1 ? "renderer" : "renderers")} switched off (the objects stay; nothing is deleted)";
                    family.Scene.Add(off);
                    family.Scene.AddRange(owner.JoinNotes);
                    family.Notes.Add(off);
                    family.Notes.AddRange(owner.JoinNotes);
                }
            }
            foreach (SaveReviewFamily family in review.Families)
            {
                family.Header = FamilyHeader(EditSet.Owners[family.OwnerId], family.Members.Count);
                if (family.Scene.Count > 0)
                    family.Scene.Add("Animations and toggles that address an object by its path do not reach a new object.");
                BuildSummary(family);
            }
            review.PlanFiles = left =>
            {
                var ids = new List<int>();
                foreach (SaveReviewFamily family in review.Families)
                    if (left == null || !left.Contains(family.OwnerId)) ids.AddRange(family.Members);
                return PlanSaveFiles(ids, folder);
            };
            return review;
        }

        /// <summary>
        /// The card's few lines (2.0.93; the owner: "too much data is the problem"): the existing mesh's
        /// operations in one line, its new meshes in one. A mesh cut into 20 pieces showed 63 lines here.
        /// </summary>
        void BuildSummary(SaveReviewFamily family)
        {
            MeshEditOwner head = EditSet.Owners[family.OwnerId];
            List<TopologyOperationRecord> ops = head.UnsavedOperations;
            if (head.IsNew)
            {
                if (ops.Count > 0) family.Summary.Add($"{OwnerName(head)}: new mesh {ops[0].ReviewLine()}");
            }
            else
            {
                family.HeadOperations = ops.Count;
                if (ops.Count > 0) family.Summary.Add($"{OwnerName(head)}: {OperationsSummary(ops)}");
            }
            var pieces = new List<MeshEditOwner>();
            foreach (int id in family.NewMemberIds)
                if (id != family.OwnerId) pieces.Add(EditSet.Owners[id]);
            if (pieces.Count > 0) family.Summary.Add(PiecesSummary(pieces));
            if (family.NewMemberIds.Count > 0)
                family.Notes.Add("Animations and toggles that address an object by its path do not reach a new object.");
        }

        /// <summary>
        /// What an existing mesh's operations did to its faces, in plain words (2.0.94): "136 faces and 40
        /// vertices separated off · 12 faces and 6 vertices deleted · 8 faces split". Totals per kind.
        /// </summary>
        internal static string OperationsSummary(IReadOnlyList<TopologyOperationRecord> ops)
        {
            int sepFaces = 0, sepVertices = 0, delFaces = 0, delVertices = 0, split = 0;
            bool separated = false, deleted = false, splitAny = false;
            var other = new List<string>();
            foreach (TopologyOperationRecord op in ops)
            {
                int faces = op.FacesBefore - op.FacesAfter, vertices = op.WeldedBefore - op.WeldedAfter;
                switch (op.Operation)
                {
                    case MeshOperation.Separate: separated = true; sepFaces += faces; sepVertices += vertices; break;
                    case MeshOperation.Delete: deleted = true; delFaces += faces; delVertices += vertices; break;
                    case MeshOperation.Split: splitAny = true; split += op.FacesSplit; break;
                    default: other.Add(op.ReviewLine()); break;
                }
            }
            var parts = new List<string>();
            if (separated) parts.Add($"{TopologyOperationRecord.FacesAndVertices(sepFaces, sepVertices)} separated off");
            if (deleted) parts.Add($"{TopologyOperationRecord.FacesAndVertices(delFaces, delVertices)} deleted");
            if (splitAny) parts.Add($"{split:N0} {TopologyOperationRecord.Plural(split, "face", "faces")} split");
            parts.AddRange(other);
            return string.Join(" · ", parts);
        }

        /// <summary>"21 meshes separated, 2 duplicated: each a new object next to the mesh it came from".</summary>
        internal static string PiecesSummary(IReadOnlyList<MeshEditOwner> pieces)
        {
            int separated = 0, duplicated = 0;
            bool underPrefab = false;
            foreach (MeshEditOwner piece in pieces)
            {
                TopologyOperationRecord made = piece.UnsavedOperations.Count > 0 ? piece.UnsavedOperations[0] : null;
                if (made != null && made.Verb == "duplicated") duplicated++;
                else separated++;
                Transform parent = piece.Renderer != null ? piece.Renderer.transform.parent : null;
                if (parent != null && PrefabUtility.IsPartOfPrefabInstance(parent.gameObject)) underPrefab = true;
            }
            var parts = new List<string>();
            if (separated > 0) parts.Add($"{separated} {(separated == 1 ? "mesh" : "meshes")} separated");
            if (duplicated > 0) parts.Add(separated > 0 ? $"{duplicated} duplicated" : $"{duplicated} {(duplicated == 1 ? "mesh" : "meshes")} duplicated");
            string each = pieces.Count == 1 ? "a new object next to the mesh it came from" : "each a new object next to the mesh it came from";
            return $"{string.Join(", ", parts)}: {each}" + (underPrefab ? " (added to the prefab instance)" : "");
        }

        /// <summary>"New object Shirt.001 next to Shirt (added to the prefab instance)": what the save does to the scene for a new mesh.</summary>
        static string SceneLine(MeshEditOwner owner)
        {
            string from = owner.UnsavedOperations.Count > 0 ? owner.UnsavedOperations[0].PieceOf : null;
            Transform parent = owner.Renderer != null ? owner.Renderer.transform.parent : null;
            bool underPrefab = parent != null && PrefabUtility.IsPartOfPrefabInstance(parent.gameObject);
            return $"New object {OwnerName(owner)}" + (from != null ? $" next to {from}" : "") + (underPrefab ? " (added to the prefab instance)" : "");
        }

        /// <summary>
        /// Would a save with every row ticked write a version of <paramref name="owner"/>? The same
        /// question <see cref="ApplySaveDecisions"/> answers after the ticks: a shape row with
        /// something to save, a group change, a new shape order, or a topology operation.
        /// </summary>
        bool OwnerHasSomethingToSave(MeshEditOwner owner, List<SaveDialogRow> rows, List<VertexGroupChange> groups)
        {
            if (owner.TopologyChanged) return true;
            if (SaveDialogRowBuilder.HasAnythingToSave(rows.FindAll(r => r.OwnerId == owner.Id))) return true;
            if (groups.Exists(g => g.OwnerId == owner.Id)) return true;
            bool order = false;
            RunForOwner(owner.Id, () => order = OrderChanged);
            return order;
        }

        /// <summary>"Shirt (from AgentKrash_Milltina.fbx): 2 meshes": the existing mesh and the meshes made from it this session.</summary>
        static string FamilyHeader(MeshEditOwner owner, int meshes)
        {
            TopologyOperationRecord made = owner.IsNew && owner.UnsavedOperations.Count > 0 ? owner.UnsavedOperations[0] : null;
            if (made?.JoinedNames != null)
                return $"{OwnerName(owner)} (new, joined from {string.Join(", ", made.JoinedNames)}): {meshes} {(meshes == 1 ? "mesh" : "meshes")}";
            string path = owner.OriginMesh != null ? AssetDatabase.GetAssetPath(owner.OriginMesh) : null;
            string from = string.IsNullOrEmpty(path) ? "a mesh not saved in the project" : "from " + Path.GetFileName(path);
            return $"{OwnerName(owner)} ({from}): {meshes} {(meshes == 1 ? "mesh" : "meshes")}";
        }

        /// <summary>
        /// The files a save of <paramref name="ownerIds"/> would create, in the order it writes them:
        /// the safe writer's plan over the requests the save itself would make, each mesh's working
        /// mesh standing in for the clean mesh (same triangles and vertex count). Nothing is written
        /// and no folder is made.
        /// </summary>
        internal MeshWriteResult PlanSaveFiles(IReadOnlyCollection<int> ownerIds, string folder)
        {
            if (_instance != this || EditSet == null) return new MeshWriteResult { Failure = "the session has ended" };
            var requests = new List<MeshSaveRequest>();
            foreach (int id in ownerIds)
                RunForOwner(id, () => requests.Add(MeshEditorPersistence.BuildPlanRequest(this, folder)));
            if (requests.Count == 0) return new MeshWriteResult { Success = true };
            return MeshSaveService.PlanMeshVersions(requests);
        }
    }
}
