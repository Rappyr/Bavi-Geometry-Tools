#if UNITY_EDITOR
using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// WHAT APPLY ALL GROUPS NOW WILL WRITE, worked out before it runs (2.1.0; the owner: a review for the component's
    /// Apply, "simple and compact"). Nothing is computed or written: it reads the groups, their target meshes and the
    /// shape names, as <see cref="ComponentApply.Apply"/> and the upload take them. No shape data is read, so it is quick
    /// enough to build again whenever the review gets focus.
    ///
    /// | Per mesh | How it is known |
    /// |---|---|
    /// | The shapes it gets, from which groups | Each enabled group's ticked shapes on its source, less active and shrink shapes, in group order |
    /// | The ones it does not get | The mesh has a shape of the name already and the group's Replace existing shapes is off: the transfer keeps the mesh's own |
    /// | The mesh it starts from | What it shows; for a mesh of this component's last apply, what it showed before (Apply reverts it first). The upload starts from what the renderer shows too |
    ///
    /// A mesh of the last apply no group targets now is listed as reverted: Apply puts it back first. A source or target open
    /// in the Mesh Editor blocks the apply: <see cref="ShapeTransferService.Execute"/> stops that whole group, not only that mesh.
    ///
    /// Groups follow each other as Apply and the upload run them (page 47, M-1): a group's source holds the shapes the groups
    /// before it put on that mesh, so a chain (Body → Shirt, then Shirt → Jacket) is counted to its last mesh. A ticked shape
    /// that is not on its source at the group's turn is named (M-2) in <see cref="Turns"/> and on the review's bar.
    /// </summary>
    internal sealed class ComponentApplyPlan
    {
        /// <summary>One target renderer of the apply.</summary>
        internal sealed class MeshRow
        {
            public SkinnedMeshRenderer Renderer;
            public readonly List<string> Groups = new List<string>();
            /// <summary>Every shape a group transfers onto it, in order, once each.</summary>
            public readonly List<string> Shapes = new List<string>();
            /// <summary>Of <see cref="Shapes"/>: those not written, as the mesh has one of the name and Replace existing shapes is off.</summary>
            public readonly List<string> Kept = new List<string>();
            /// <summary>The mesh the apply starts from.</summary>
            public Mesh Start;
            /// <summary>Open in the Mesh Editor: its groups do not run.</summary>
            public bool Locked;
            public int Written => Shapes.Count - Kept.Count;
        }

        /// <summary>One enabled group at its turn: whether it runs, and the ticked shapes its source lacks then.</summary>
        internal sealed class GroupTurn
        {
            public int Index;
            public string Name;
            public string SourceName;
            public bool Runs;
            public readonly List<string> Missing = new List<string>();
            /// <summary>Why it does not run; null when it runs.</summary>
            public string Why;
        }

        public readonly List<MeshRow> Meshes = new List<MeshRow>();
        public readonly List<string> GroupsRun = new List<string>();
        public readonly List<GroupTurn> Turns = new List<GroupTurn>();
        /// <summary>Renderers the last apply changed that still show what it left: they go back first.</summary>
        public int PreviousApply;
        /// <summary>Of those, the ones no group targets now: the apply puts them back and writes nothing for them.</summary>
        public readonly List<SkinnedMeshRenderer> GoesBack = new List<SkinnedMeshRenderer>();
        /// <summary>A source or target open in the Mesh Editor, which stops its group; null when none is.</summary>
        public string Locked;
        /// <summary>The component was saved by a newer Bavi-Geometry, so nothing runs (<see cref="ShapeTransferUpgrade.NewerProblem"/>); null otherwise.</summary>
        public string Newer;
        public Transform Avatar;

        /// <summary>At least one mesh gets a shape, and nothing open in the Mesh Editor stops a group.</summary>
        public bool CanApply
        {
            get
            {
                if (Locked != null || Newer != null) return false;
                foreach (MeshRow m in Meshes) if (m.Written > 0) return true;
                return false;
            }
        }

        internal static ComponentApplyPlan For(ShapeTransferComponent comp)
        {
            var plan = new ComponentApplyPlan();
            if (comp == null) return plan;
            GameObject root = GroupTargets.AvatarRoot(comp);
            plan.Avatar = root != null ? root.transform : null;
            // Saved by a newer Bavi-Geometry: its groups are not read as this version's, so no row is worked out (Docs/48).
            plan.Newer = ShapeTransferUpgrade.NewerProblem(comp);
            if (plan.Newer != null) return plan;

            ComponentApply.Record previous = ComponentApply.For(comp);
            var before = new Dictionary<SkinnedMeshRenderer, Mesh>();
            if (previous != null)
                foreach (ComponentApply.Entry e in previous.Entries)
                    if (e.Renderer != null && e.Changed && e.Renderer.sharedMesh == e.After)
                    {
                        before[e.Renderer] = e.Before;
                        plan.PreviousApply++;
                    }

            var rows = new Dictionary<SkinnedMeshRenderer, MeshRow>();
            var names = new Dictionary<SkinnedMeshRenderer, HashSet<string>>();   // the names each mesh holds after the groups so far
            // What a mesh holds at this point: after the groups so far, else as the apply starts from it (the last apply reverted).
            HashSet<string> NamesOn(SkinnedMeshRenderer r) =>
                names.TryGetValue(r, out HashSet<string> held) ? held : ShapeNames(before.TryGetValue(r, out Mesh b0) && b0 != null ? b0 : r.sharedMesh);
            if (comp.groups == null) return plan;
            for (int g = 0; g < comp.groups.Length; g++)
            {
                TransferGroup group = comp.groups[g];
                if (group == null || !group.enabled) continue;
                string groupName = ShapeTransferService.GroupLabel(group, g);
                var turn = new GroupTurn { Index = g, Name = groupName };
                plan.Turns.Add(turn);
                SkinnedMeshRenderer source = group.sourceRenderer;
                if (source == null || source.sharedMesh == null) { turn.Why = "no source"; continue; }
                turn.SourceName = source.name;
                List<string> ticked = ShapeTransferService.TickedNames(group);
                if (ticked.Count == 0) { turn.Why = "no shapes ticked"; continue; }
                HashSet<string> available = NamesOn(source);
                foreach (string n in ticked) if (!available.Contains(n)) turn.Missing.Add(n);
                if (turn.Missing.Count == ticked.Count) { turn.Why = $"none of its ticked shapes is on {source.name}"; continue; }
                List<TargetInfo> targets = ShapeTransferService.ResolveGroupTargets(group, root);
                if (targets.Count == 0) { turn.Why = "no target mesh"; continue; }
                List<string> shapes = TransferredNames(group, targets, ticked.FindAll(n => available.Contains(n)));
                if (shapes.Count == 0) { turn.Why = "every ticked shape is active or a shrink key"; continue; }
                turn.Runs = true;
                plan.GroupsRun.Add(groupName);
                if (plan.Locked == null && IsOpen(source))
                    plan.Locked = $"The source {source.name} is open in the Mesh Editor.";

                foreach (TargetInfo target in targets)
                {
                    if (target == null || !target.IsEnabled || target.Renderer == null) continue;
                    SkinnedMeshRenderer renderer = target.Renderer;
                    bool open = IsOpen(renderer);
                    if (plan.Locked == null && open) plan.Locked = $"{renderer.name} is open in the Mesh Editor.";
                    if (!rows.TryGetValue(renderer, out MeshRow row))
                    {
                        row = new MeshRow
                        {
                            Renderer = renderer,
                            Start = before.TryGetValue(renderer, out Mesh b) && b != null ? b : renderer.sharedMesh,
                            Locked = open,
                        };
                        rows[renderer] = row;
                        plan.Meshes.Add(row);
                        if (!names.ContainsKey(renderer)) names[renderer] = ShapeNames(row.Start);
                    }
                    if (!row.Groups.Contains(groupName)) row.Groups.Add(groupName);
                    HashSet<string> holds = names[renderer];
                    foreach (string shape in shapes)
                    {
                        if (row.Shapes.Contains(shape))
                        {
                            // An earlier group of this apply named it: a replacing group writes it again, another keeps that one.
                            if (group.overrideExistingBlendshapes) row.Kept.Remove(shape);
                            continue;
                        }
                        row.Shapes.Add(shape);
                        if (holds.Contains(shape) && !group.overrideExistingBlendshapes) row.Kept.Add(shape);
                        holds.Add(shape);
                    }
                }
            }
            foreach (SkinnedMeshRenderer r in before.Keys) if (!rows.ContainsKey(r)) plan.GoesBack.Add(r);
            return plan;
        }

        /// <summary>
        /// Whether the enabled group at <paramref name="index"/> runs, counting the shapes the groups before it put on its source
        /// (the inspector's header asks when the source lacks its ticked shapes now: a chain).
        /// </summary>
        internal bool Runs(int index)
        {
            GroupTurn turn = Turns.Find(t => t.Index == index);
            return turn != null && turn.Runs;
        }

        static bool IsOpen(SkinnedMeshRenderer r) =>
            r != null && (EditSessionLock.IsLocked(r) || (r.sharedMesh != null && EditSessionLock.IsLocked(r.sharedMesh)));

        /// <summary>
        /// The shapes a group transfers: its ticked shapes its source holds at its turn (<paramref name="onSource"/>), less the
        /// active source shapes and shrink keys, as <see cref="ShapeTransferService.BuildRequestFromGroup"/> and the run take
        /// them (names only).
        /// </summary>
        static List<string> TransferredNames(TransferGroup group, List<TargetInfo> targets, List<string> onSource)
        {
            Mesh source = group.sourceRenderer.sharedMesh;
            var ticked = new List<string>(onSource);
            // Transfer Inverted (version 9): an inverted entry writes name + "_inverted" instead of the shape.
            var inverted = new HashSet<string>();
            foreach (BlendShapeEntry e in group.blendShapes ?? new BlendShapeEntry[0])
                if (e != null && e.inverted && !string.IsNullOrEmpty(e.name) && !ShrinkShapes.Ignored(source, e.name)) inverted.Add(e.name);
            ActiveShapes.Effective(group.sourceRenderer, targets.ConvertAll(t => t.Renderer), HeldShapes.FromGroup(group),
                HeldShapes.TargetsFromGroup(group), group.activeFromScene,
                out List<BlendShapeActivation> active, out _, group.shrinkByShape, group.shrinkByName);
            var held = new Dictionary<string, float>();
            foreach (BlendShapeActivation h in active) held[h.Name] = h.Weight;
            var names = new List<string>();
            foreach (string n in ticked)
            {
                if (ShrinkShapes.IsDivider(source, n)) continue;   // a ticked shrink key is written (2026-11-24)
                // Inverted: asked for, or ticked and on above 0 (the owner, 2026-11-21); on at 0: held, nothing written.
                if (inverted.Contains(n) || (held.TryGetValue(n, out float w) && w > 0f)) names.Add(n + ShapeTransferWindow.InvertedSuffix);
                else if (!held.ContainsKey(n)) names.Add(n);
            }
            return names;
        }

        static HashSet<string> ShapeNames(Mesh mesh)
        {
            var set = new HashSet<string>();
            if (mesh == null) return set;
            for (int i = 0; i < mesh.blendShapeCount; i++) set.Add(mesh.GetBlendShapeName(i));
            return set;
        }

        /// <summary>
        /// The review (<see cref="ChangeReviewWindow"/>), Copy to Component's look: the meshes under their outfit with how many
        /// shapes each gets (the tooltip names them), a mesh the apply reverts as "reverted", and the bar saying what Apply does
        /// or what blocks it.
        /// </summary>
        internal ChangeReview ToReview()
        {
            var review = new ChangeReview
            {
                WindowTitle = "Apply All Groups Now",
                ListTitle = new GUIContent("Meshes", "Target meshes updated by Apply, grouped by outfit."),
                Avatar = Avatar,
                Confirm = new GUIContent("Apply", "Runs all enabled groups and saves new mesh versions without overwriting existing " +
                                                  "files. Revert Last Apply, under Last Apply, puts the previous meshes back."),
            };
            // A mesh open in the Mesh Editor first, marked in its row (the Targets box marks a problem row so).
            foreach (MeshRow m in Meshes)
                if (m.Locked)
                    review.Rows.Add(new ChangeReview.Row
                    {
                        Renderer = m.Renderer,
                        Problem = "open in the Mesh Editor",
                        ProblemTooltip = "Save or close the edit there first: no group that writes this mesh can run while it is open.",
                    });
            foreach (MeshRow m in Meshes)
                if (!m.Locked)
                    review.Rows.Add(new ChangeReview.Row
                    {
                        Renderer = m.Renderer,
                        Count = Count(m.Written, "shape"),
                        CountTooltip = ShapesTooltip(m),
                        Shapes = m.Written,
                        Dimmed = m.Written == 0,
                    });
            foreach (SkinnedMeshRenderer r in GoesBack)
                review.Rows.Add(new ChangeReview.Row
                {
                    Renderer = r,
                    Badge = "reverted",
                    BadgeTooltip = $"No group targets {r.name} now: Apply puts back the mesh it had before the last apply.",
                });

            int written = 0;
            foreach (MeshRow m in Meshes) if (m.Written > 0) written++;
            review.Status = $"Writes new versions of {Count(written, "mesh")}" +
                            (GoesBack.Count == 1 ? $"; reverts {GoesBack[0].name}." : GoesBack.Count > 1 ? $"; reverts {Count(GoesBack.Count, "mesh")}." : ".");
            // A ticked shape on no source at its group's turn (M-2): said on the bar, in the warning colour; Apply runs the rest.
            List<GroupTurn> missing = Turns.FindAll(t => t.Missing.Count > 0);
            string missingWords = null;
            if (missing.Count > 0)
            {
                GroupTurn t = missing[0];
                missingWords = missing.Count > 1
                    ? $"Ticked shapes of {missing.Count} groups are not on their source: they are not transferred."
                    : t.Runs
                        ? $"{ShapeTransferService.And(t.Missing)} {(t.Missing.Count == 1 ? "is" : "are")} not on {t.SourceName}: " +
                          $"{(t.Missing.Count == 1 ? "it is" : "they are")} not transferred."
                        : $"'{t.Name}' does not run: none of its ticked shapes is on {t.SourceName}.";
            }
            review.Blocker = Newer ?? Locked
                ?? (Meshes.Count == 0 ? missingWords ?? "No group has a target mesh with ticked shapes."
                    : written == 0 ? "Every mesh has these shapes already, and Replace existing shapes is off." : null);
            if (review.Blocker == null && missingWords != null)
            {
                review.StatusIsWarning = true;
                review.Status = missingWords;
            }
            return review;
        }

        /// <summary>"Breathe, Waist_Thin, from Body to outfit. Hip_Wide is on the mesh already and stays (Replace existing shapes is off)."</summary>
        static string ShapesTooltip(MeshRow m)
        {
            var gets = new List<string>();
            foreach (string s in m.Shapes) if (!m.Kept.Contains(s)) gets.Add(s);
            string text = gets.Count > 0 ? $"{Names(gets)}, from {string.Join(", ", m.Groups)}." : $"No new shape, from {string.Join(", ", m.Groups)}.";
            if (m.Kept.Count > 0)
                text += $" {Names(m.Kept)} {(m.Kept.Count == 1 ? "is" : "are")} on the mesh already and {(m.Kept.Count == 1 ? "stays" : "stay")} (Replace existing shapes is off).";
            return text;
        }

        /// <summary>Up to twelve names, then "and N more".</summary>
        static string Names(List<string> names) =>
            names.Count <= 12 ? string.Join(", ", names) : string.Join(", ", names.GetRange(0, 12)) + $" and {names.Count - 12} more";

        static string Count(int n, string word) => $"{n} {(n == 1 ? word : word == "mesh" ? "meshes" : word + "s")}";
    }
}
#endif
