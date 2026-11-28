using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// SEPARATE AND DUPLICATE (P; Docs/24, "Separate"): new meshes from the session's meshes, each with
    /// an object of its own at once (a provisional object until the exit review writes it,
    /// <see cref="ProvisionalObjects"/>). A Separate moves faces out of their mesh; a Duplicate copies
    /// them and leaves their mesh as it is (the owner's request of 2026-10-10). The panel
    /// (<see cref="UI.SeparatePanel"/>) shows each item's plan in names and counts before it runs
    /// (<see cref="PlanSeparate"/>).
    ///
    /// | Item | What it makes | The mesh it comes from |
    /// |---|---|---|
    /// | Separate Selection | One new mesh per mesh with selected faces: those faces (decision S8) | Keeps the rest, every slot entry, an emptied one too |
    /// | Separate by Material | For every mesh whose Edits box is on, whatever is selected (as Blender): one new mesh per chosen material (by default every material after the first), named after it | Keeps the other materials' faces and every slot entry |
    /// | Separate by Loose Parts | For the same meshes: one new mesh per piece but the largest; a piece is what Select Linked reaches, so a doubled shell stays one piece | Keeps the largest piece |
    /// | Duplicate Selection | One new mesh per mesh with selected faces: a copy of them | Unchanged |
    /// | Duplicate by Material | For the same meshes as By Material: a copy of each chosen material's faces (by default every material, the first too), named after it | Unchanged |
    ///
    /// | Rule | Why |
    /// |---|---|
    /// | Faces go whole: a known polygon is one face | As Delete and Split Faces |
    /// | Vertices on the cut are in both meshes, with identical bytes; the new mesh keeps every shape, every group by name, the bones and bind poses in the same order, and only the slots it uses | Rule 1; no bone index changes; transfers look groups up by name |
    /// | A mesh left with no faces is refused, as Delete refuses it (S4) | A Unity mesh needs a face |
    /// | A mesh with two custom or mask groups of one name is refused (an Avatar Optimizer merge) | Its groups are saved by name: the new mesh's would be mixed up |
    /// | More than <see cref="ManyNewMeshes"/> new meshes ask first | By Loose Parts on a mesh of many buttons makes an object per button |
    /// | The new meshes are selected afterwards, and nothing else, with no undo step | G moves the piece at once; the first Ctrl+Z resumes the session before the Separate |
    /// | Names: "Shirt.001" (the next free number among the objects next to it), "Shirt.Cloth" by material | Blender's habit; the lineage takes the same name, made unique in the output folder |
    ///
    /// Nothing is written: the exit review writes the new meshes' first versions and the changed
    /// meshes' next versions, and makes the objects part of the scene.
    /// </summary>
    public partial class MeshEditorSession
    {
        internal const string DuplicateSelectionLabel = "Duplicate Selection";

        /// <summary>Above this many new meshes in one operation, the user is asked first.</summary>
        internal const int ManyNewMeshes = 40;   // the owner's number (2.0.92; 20 until then)

        /// <summary>Test seam: answers the question before many new meshes (title, message) → go on. Null shows Unity's dialog.</summary>
        internal static Func<string, string, bool> SeparateConfirm;

        /// <summary>Test seam: shows the refusal of a Separate that would empty a mesh, as (title, message). Null shows Unity's dialog.</summary>
        internal static Action<string, string> SeparateRefusalDialog;

        /// <summary>The operation's name for menus, the status line, the review and the undo question.</summary>
        internal static string SeparateLabel(SeparateKind kind)
        {
            switch (kind)
            {
                case SeparateKind.Selection: return "Separate Selection";
                case SeparateKind.ByMaterial: return "Separate by Material";
                case SeparateKind.ByLooseParts: return "Separate by Loose Parts";
                case SeparateKind.DuplicateSelection: return DuplicateSelectionLabel;
                default: return "Duplicate by Material";
            }
        }

        /// <summary>
        /// The meshes By Material and By Loose Parts work on: every mesh whose Edits box is on, whatever
        /// is selected. Blender's Separate by Material and by Loose Parts take every mesh in edit mode and
        /// ignore the selection. Until 2.0.35 the selection chose the meshes, so with nothing selected
        /// only the focused mesh's materials were offered (the owner's report of 2026-10-11). The panel's
        /// material picker leaves a mesh out: untick its slots.
        /// </summary>
        internal List<int> SeparateScope()
        {
            var owners = new List<int>();
            for (int o = 0; o < EditSet.Owners.Count; o++)
                if (EditSet.Owners[o].Visible && EditSet.Owners[o].Editable) owners.Add(o);
            return owners;
        }

        /// <summary>Why By Material and By Loose Parts have no mesh to work on, or null when they have one.</summary>
        string ScopeRefusal(List<int> scope)
        {
            if (scope.Count > 0) return null;
            return EditSet.Owners.Count == 1 ? $"{OwnerName(EditSet.Owners[0])}'s Edits box is off" : "every mesh's Edits box is off";
        }

        /// <summary>Why <paramref name="kind"/> cannot run now, in the words its greyed row shows; null when it can.</summary>
        internal string SeparateRefusal(SeparateKind kind) => PlanSeparate(kind).Refusal;

        string NamesOf(List<int> owners)
        {
            var names = new List<string>();
            foreach (int o in owners) names.Add(OwnerName(EditSet.Owners[o]));
            return string.Join(", ", names);
        }

        /// <summary>
        /// Plan <paramref name="kind"/> as it would run now, without doing it: the plans, and per
        /// source mesh the new meshes (names, faces) and what it keeps. <paramref name="slots"/> are the
        /// material slots chosen per mesh (by owner id) for By Material; null takes the default: every
        /// material after the first for a Separate, every material for a Duplicate. The panel shows the
        /// result; <see cref="SeparateSelected"/> runs it. <paramref name="meshes"/>, when given, keeps
        /// each mesh's triangles and faces read once across several plans (the panel plans six items).
        /// </summary>
        internal SeparateWork PlanSeparate(SeparateKind kind, IReadOnlyDictionary<int, IReadOnlyCollection<int>> slots = null,
            Dictionary<int, (TopologyInput input, int[] faceOf)> meshes = null)
        {
            var work = new SeparateWork { Kind = kind, Label = SeparateLabel(kind) };
            work.Refusal = TopologyRefusal();
            if (work.Refusal != null) return work;

            bool duplicate = IsDuplicate(kind);
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            EditableMeshData data = EditSet.Data;
            List<int> owners;
            bool[] chosen = null;
            if (kind == SeparateKind.Selection || kind == SeparateKind.DuplicateSelection)
            {
                string refusal = SplitFacesRefusal(out chosen);
                if (refusal != null) { work.Refusal = refusal; return work; }
                owners = new List<int>();
                for (int o = 0; o < EditSet.Owners.Count; o++)
                {
                    int first = data.OwnerTriangleOffsets[o], end = data.OwnerTriangleOffsets[o + 1];
                    for (int t = first; t < end; t++) if (chosen[t]) { owners.Add(o); break; }
                }
            }
            else
            {
                owners = SeparateScope();
                work.Refusal = ScopeRefusal(owners);
                if (work.Refusal != null) return work;
            }

            foreach (int o in owners)
            {
                MeshEditOwner owner = EditSet.Owners[o];
                string twice = DuplicateGroupName(owner);
                if (twice != null)
                {
                    work.Refusal = $"'{OwnerName(owner)}' has two vertex groups named '{twice}' (as an Avatar Optimizer merge leaves them); " +
                                   "groups are saved by name, so rename one first";
                    return work;
                }
                // Each mesh's triangles and faces are read once for every item the panel plans.
                if (meshes == null || !meshes.TryGetValue(o, out var read))
                {
                    read = (TopologyInput.FromMesh(owner.WorkingMesh), owner.Polygons != null ? TopologyPlanner.FacesFromPolygons(owner.Polygons) : null);
                    meshes?.Add(o, read);
                }
                TopologyInput input = read.input;
                int[] faceOf = read.faceOf;
                var outcome = new SeparateWork.Outcome { OwnerId = o, Source = OwnerName(owner), SourceFaces = FaceCount(owner.Polygons, input.TriangleCount) };
                TopologyPlan parent = null;
                var pieces = new List<(TopologyPlan plan, string tag, string material)>();
                switch (kind)
                {
                    case SeparateKind.Selection:
                    case SeparateKind.DuplicateSelection:
                    {
                        int first = data.OwnerTriangleOffsets[o], end = data.OwnerTriangleOffsets[o + 1];
                        var selected = new bool[end - first];
                        Array.Copy(chosen, first, selected, 0, selected.Length);
                        bool[] faces = faceOf == null ? selected : TopologyPlanner.FacesOfTriangles(selected, faceOf, FaceCountOf(faceOf));
                        if (duplicate) pieces.Add((TopologyPlanner.CopyFaces(input, faces, faceOf), null, null));
                        else
                        {
                            outcome.Stays = "the other faces";
                            TopologyPlan[] two = TopologyPlanner.Separate(input, faces, faceOf);
                            parent = two[0];
                            pieces.Add((two[1], null, null));
                        }
                        break;
                    }
                    case SeparateKind.ByMaterial:
                    case SeparateKind.DuplicateByMaterial:
                    {
                        IEnumerable<int> asked = slots != null && slots.TryGetValue(o, out IReadOnlyCollection<int> picked) ? picked : DefaultMaterialSlots(owner, duplicate);
                        TopologyPlan[] all = duplicate ? TopologyPlanner.CopyByMaterial(input, asked) : TopologyPlanner.SeparateMaterials(input, asked);
                        if (!duplicate)
                        {
                            // The materials that stay, by name: what a Separate by Material leaves in the mesh.
                            var askedSet = new HashSet<int>(asked);
                            var staying = new List<string>();
                            foreach (int slot in UsedSlots(owner)) if (!askedSet.Contains(slot)) staying.Add(MaterialName(owner, slot));
                            outcome.Stays = staying.Count > 0 ? string.Join(", ", staying) : null;
                        }
                        int start = duplicate ? 0 : 1;
                        if (!duplicate) parent = all[0];
                        for (int i = start; i < all.Length; i++)
                        {
                            int slot = all[i].SubmeshSourceSlot[0];
                            pieces.Add((all[i], MaterialTag(owner, slot), MaterialName(owner, slot)));
                        }
                        break;
                    }
                    default:
                    {
                        TopologyPlan[] all = TopologyPlanner.ByLooseParts(input, owner.LocalData.Weld.OriginalToWelded, faceOf);
                        parent = all[0];
                        outcome.Stays = "the largest part";
                        for (int i = 1; i < all.Length; i++) pieces.Add((all[i], null, null));
                        break;
                    }
                }
                if (pieces.Count == 0) continue;
                outcome.KeptFaces = parent != null ? CountFaces(parent, faceOf) : outcome.SourceFaces;
                if (parent != null && parent.TriangleCount == 0) work.Emptied.Add(OwnerName(owner));
                if (parent != null) work.Plans.Add(new OwnerTopologyPlan(o, parent));
                foreach (var piece in pieces)
                {
                    string name = NextName(owner, piece.tag, taken);
                    work.Made.Add(new NewMeshTopologyPlan(o, piece.plan, name));
                    outcome.NewMeshes.Add((name, CountFaces(piece.plan, faceOf), piece.material));
                }
                work.Outcomes.Add(outcome);
            }

            if (work.Emptied.Count > 0)
            {
                bool one = work.Emptied.Count == 1;
                string names = string.Join(", ", work.Emptied);
                work.Refusal = kind == SeparateKind.Selection
                    ? $"every face of {names} is selected; a mesh needs one face ({DuplicateSelectionLabel} keeps {(one ? "it" : "them")})"
                    : $"{names} would keep no faces; untick a material";
            }
            else if (work.Made.Count == 0)
                work.Refusal = kind == SeparateKind.ByMaterial || kind == SeparateKind.DuplicateByMaterial
                    ? $"{NamesOf(owners)} {(owners.Count == 1 ? "has" : "have")} faces in one material only"
                    : kind == SeparateKind.ByLooseParts
                        ? $"{NamesOf(owners)} {(owners.Count == 1 ? "is" : "are")} one piece"
                        : "there is nothing to make a new mesh of";
            return work;
        }

        static bool IsDuplicate(SeparateKind kind) => kind == SeparateKind.DuplicateSelection || kind == SeparateKind.DuplicateByMaterial;

        /// <summary>The slots By Material takes when none are chosen: every used slot after the first for a Separate, every used slot for a Duplicate.</summary>
        internal static List<int> DefaultMaterialSlots(MeshEditOwner owner, bool duplicate)
        {
            var used = UsedSlots(owner);
            if (!duplicate && used.Count > 0) used.RemoveAt(0);
            return used;
        }

        /// <summary>The slots that have faces, ascending.</summary>
        internal static List<int> UsedSlots(MeshEditOwner owner)
        {
            var used = new SortedSet<int>();
            foreach (int slot in owner.TriangleMaterialSlots) used.Add(slot);
            return new List<int>(used);
        }

        /// <summary>A slot's material as the panel names it: its material's name, "Slot 2 (no material)" for a slot without one.</summary>
        internal static string MaterialName(MeshEditOwner owner, int slot)
        {
            Material material = owner.Materials != null && slot < owner.Materials.Length ? owner.Materials[slot] : null;
            return material != null ? material.name : $"Slot {slot} (no material)";
        }

        /// <summary>The part of a new mesh's name a slot gives: "Shirt.Lace"; "Shirt.Slot2" for a slot without a material.</summary>
        static string MaterialTag(MeshEditOwner owner, int slot)
        {
            Material material = owner.Materials != null && slot < owner.Materials.Length ? owner.Materials[slot] : null;
            return material != null ? material.name : "Slot" + slot;
        }

        /// <summary>The faces of a plan's output: its distinct source faces (polygons where known), otherwise its triangles.</summary>
        static int CountFaces(TopologyPlan plan, int[] faceOf)
        {
            if (faceOf == null) return plan.TriangleCount;
            var faces = new HashSet<int>();
            foreach (int t in plan.TriangleSource) faces.Add(faceOf[t]);
            return faces.Count;
        }

        /// <summary>
        /// Separate or Duplicate (the class summary's rules), as planned by <see cref="PlanSeparate"/>.
        /// Returns what happened: the session it started (now the running one), or why nothing changed,
        /// which the status line also says.
        /// </summary>
        internal TopologyEditResult SeparateSelected(SeparateKind kind, IReadOnlyDictionary<int, IReadOnlyCollection<int>> slots = null)
        {
            SeparateWork work = PlanSeparate(kind, slots);
            string label = work.Label;
            if (work.Emptied.Count > 0)
            {
                string text = $"{label} was not done: {work.Refusal}.";
                ReportStatus(text);
                ShowSeparateRefusal(label, text);
                return TopologyEditResult.Refused(text);
            }
            if (work.Refusal != null) return Refuse(label, work.Refusal);
            _operationConfirmed = false;
            if (work.Made.Count > ManyNewMeshes)
            {
                string sources = string.Join(", ", work.Outcomes.ConvertAll(x => x.Source));
                string title = label;
                string message = $"This makes {work.Made.Count} new meshes from {sources}, each its own object next to its source. " +
                                 "When you save, the meshes from each source go into one new folder beside that mesh's own. Ctrl+Z undoes.";
                string make = $"Make {work.Made.Count} Meshes";
                bool go = SeparateConfirm != null ? SeparateConfirm(title, message) : EditorUtility.DisplayDialog(title, message, make, "Cancel");
                if (!go) return Refuse(label, "canceled");
                _operationConfirmed = true;   // the review does not ask again for these
            }

            int before = EditSet.Owners.Count;
            TopologyEditResult result;
            try { result = ApplyTopology(work.Plans, work.Made, label, MeshOperation.Separate); }
            finally { _operationConfirmed = false; }
            if (result.Applied)
            {
                // The new meshes selected, and nothing else (no undo step).
                MeshEditorSession started = result.Session;
                EditableMeshData now = started.EditSet.Data;
                var triangles = new bool[now.OwnerTriangleOffsets[started.EditSet.Owners.Count]];
                for (int o = before; o < started.EditSet.Owners.Count; o++)
                    for (int t = now.OwnerTriangleOffsets[o]; t < now.OwnerTriangleOffsets[o + 1]; t++) triangles[t] = true;
                started.SelectFacesWithoutUndo(triangles);
            }
            return result;
        }

        TopologyEditResult Refuse(string label, string reason)
        {
            string text = $"{label} was not done: {reason}.";
            ReportStatus(text);
            return TopologyEditResult.Refused(text);
        }

        static void ShowSeparateRefusal(string title, string message)
        {
            if (SeparateRefusalDialog != null) { SeparateRefusalDialog(title, message); return; }
            EditorUtility.DisplayDialog(title, message, "OK");
        }

        /// <summary>A custom or mask group name that <paramref name="owner"/> has twice, or null. Bone groups come from the skin by index and are not saved by name.</summary>
        static string DuplicateGroupName(MeshEditOwner owner)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (VertexGroup group in owner.Groups.Groups)
            {
                if (group == null || group.Type == VertexGroupType.Bone) continue;
                if (!seen.Add(group.Name)) return group.Name;
            }
            return null;
        }

        static readonly Regex NumberSuffix = new Regex(@"\.\d{3,}$");

        /// <summary>
        /// The name of a new mesh made from <paramref name="owner"/>: "Shirt.001", the next number free
        /// among the objects next to it and this operation's other new meshes ("Shirt.001" gives
        /// "Shirt.002", as in Blender); "Shirt.Cloth" with a <paramref name="tag"/>, numbered only when taken.
        /// </summary>
        string NextName(MeshEditOwner owner, string tag, HashSet<string> taken)
        {
            string baseName = NumberSuffix.Replace(OwnerName(owner), "");
            var used = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
            Transform parent = owner.Renderer != null ? owner.Renderer.transform.parent : null;
            if (parent != null) foreach (Transform child in parent) used.Add(child.name);
            else if (owner.Renderer != null)
                foreach (GameObject root in owner.Renderer.gameObject.scene.GetRootGameObjects()) used.Add(root.name);
            foreach (MeshEditOwner other in EditSet.Owners) used.Add(OwnerName(other));
            string name;
            if (!string.IsNullOrEmpty(tag))
            {
                name = baseName + "." + tag;
                for (int k = 1; used.Contains(name); k++) name = $"{baseName}.{tag}.{k:000}";
            }
            else
            {
                int k = 1;
                do name = $"{baseName}.{k++:000}"; while (used.Contains(name));
            }
            taken.Add(name);
            return name;
        }
    }
}
