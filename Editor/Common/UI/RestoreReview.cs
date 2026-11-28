using System;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE RESTORE TO ORIGINAL POP-UP (2.1.0, Docs/46), the same from every transfer window and the component: the Apply
    /// review's window (<see cref="ChangeReviewWindow"/>) with a tick on each mesh that can go back.
    ///
    ///     ┌ Restore to Original ─────────────────────────────────┐
    ///     │ ☑ ▾ Outfit [prefab]                       3 meshes ⋮ │   the outfit's tick: all its meshes that can go back
    ///     │   ☑ Shirt                                          ⋮ │   tooltip: "Shirt_v4 → Shirt in Outfit.fbx"
    ///     │   ☑ Gloves                                  (mask) ⋮ │   restored and marked: its masks stay with the version
    ///     │     Sleeves                             (new mesh) ⋮ │   no tick, dimmed; the badge's tooltip says why
    ///     └──────────────────────────────────────────────────────┘
    ///     2 meshes back to original: every change goes.   [Cancel] [Restore]
    ///
    /// | Rule | Why |
    /// |---|---|
    /// | A mesh already on its original is left out; with none left, the list says "Every mesh here is already its original mesh." | The owner: show the ones "We can't restore"; a mesh that needs nothing is neither |
    /// | Rows that cannot go back are dimmed with a one-word grey badge (a problem the user can fix: the warning colour), after those that can | RS-4, RS-5; rule 6 (grey for a short state) and rule 11 (the warning colour for a problem) |
    /// | A mesh whose version holds masks is restored and marked "mask" in the warning colour; the bar says how many lose their masks | RS-12, the owner: "Revert it but warn and mark it when a mesh has a mask" |
    /// | The bar says it goes back to the original and that every change goes; the tooltip names what goes and that nothing is deleted | RS-10, the owner: Restore "restores it fully to the original Mesh and should be made clear in the confirmation" |
    /// | Restore asks the rule again on the ticked renderers | The pop-up is not modal: the scene may have changed |
    /// </summary>
    public static class RestoreReview
    {
        /// <summary>The button every transfer window and the component shows.</summary>
        public static readonly GUIContent ButtonContent = new GUIContent("Restore…",
            "Restore meshes to their original mesh: the one in the " +
            "model file, before any change. A list to tick opens first.");

        const string Tooltip =
            "Restores each ticked renderer to its original model or mesh asset, " +
            "removing all Mesh Editor edits, weights, and transferred shapes. No files " +
            "are deleted; generated versions stay in Bavi-Generated. Ctrl+Z undoes.";

        /// <summary>
        /// Open the pop-up. <paramref name="renderers"/> is asked again whenever the pop-up is built again (the scene may
        /// change while it is open); null closes it. <paramref name="startsTicked"/>: a row's tick when it opens (null: all).
        /// <paramref name="extraTooltip"/>: added to the bar's tooltip (the component's: the groups add their shapes again).
        /// <paramref name="afterRestore"/> runs after the meshes went back, with how many.
        /// </summary>
        public static ChangeReviewWindow Open(Func<IReadOnlyList<Renderer>> renderers, Func<Transform> avatar,
            Func<Renderer, bool> startsTicked = null, string extraTooltip = null, Action<int> afterRestore = null, string noMeshes = null)
        {
            ChangeReview Build()
            {
                IReadOnlyList<Renderer> list = renderers();
                return list == null ? null : ToReview(list, avatar?.Invoke(), startsTicked, extraTooltip, noMeshes);
            }
            ChangeReview first = Build();
            if (first == null) return null;
            return ChangeReviewWindow.ShowTicked(first, Build, ticked =>
            {
                int restored = OriginalMesh.Restore(ticked);
                afterRestore?.Invoke(restored);
            });
        }

        /// <summary>The pop-up's contents for <paramref name="renderers"/> (each once), by <see cref="OriginalMesh.FindAll"/>.</summary>
        /// <param name="noMeshes">The list's line when there is no mesh to ask about at all (the entry's own words; a review,
        /// 2.1.0: "Every mesh here is already its original mesh" was said of an empty list).</param>
        public static ChangeReview ToReview(IReadOnlyList<Renderer> renderers, Transform avatar, Func<Renderer, bool> startsTicked = null,
            string extraTooltip = null, string noMeshes = null)
        {
            var review = new ChangeReview
            {
                WindowTitle = "Restore to Original",
                ListTitle = new GUIContent("Meshes", "The meshes that are not on their original mesh, under their outfit. Ticked: Restore puts it back."),
                Avatar = avatar,
                Confirm = new GUIContent("Restore", "Put the ticked meshes back on their original mesh. Ctrl+Z undoes."),
                Ticks = true,
                EmptyText = "Every mesh here is already its original mesh.",
                NothingTicked = "Tick a mesh to restore.",
                StatusTooltip = Tooltip + (string.IsNullOrEmpty(extraTooltip) ? "" : " " + extraTooltip),
            };
            var unique = new List<Renderer>();
            var seen = new HashSet<Renderer>();
            if (renderers != null)
                foreach (Renderer r in renderers) if (r != null && seen.Add(r)) unique.Add(r);
            var restorable = new List<ChangeReview.Row>();
            var problems = new List<ChangeReview.Row>();
            var kept = new List<ChangeReview.Row>();
            foreach (OriginalMeshAnswer a in OriginalMesh.FindAll(unique))
            {
                switch (a.Verdict)
                {
                    case OriginalMeshVerdict.AlreadyOriginal:
                        continue;
                    case OriginalMeshVerdict.Restore:
                        restorable.Add(new ChangeReview.Row
                        {
                            Renderer = a.Renderer,
                            Tickable = true,
                            StartsTicked = startsTicked == null || startsTicked(a.Renderer),
                            Original = a.Original,
                            NameTooltip = a.Why,
                            Badge = a.Masks != null ? "mask" : null,
                            BadgeIsWarning = a.Masks != null,
                            BadgeTooltip = a.Masks != null ? MaskWords(a) : null,
                        });
                        break;
                    default:
                        var row = new ChangeReview.Row { Renderer = a.Renderer, Dimmed = true, CountTooltip = a.Why };
                        if (!string.IsNullOrEmpty(a.Problem))
                        {
                            row.Problem = a.Problem;
                            row.ProblemTooltip = a.Why;
                            problems.Add(row);
                        }
                        else
                        {
                            row.Badge = a.Badge;
                            row.BadgeTooltip = a.Why;
                            kept.Add(row);
                        }
                        break;
                }
            }
            review.Rows.AddRange(restorable);
            review.Rows.AddRange(problems);
            review.Rows.AddRange(kept);
            if (unique.Count == 0) review.EmptyText = noMeshes ?? "No mesh to list.";
            if (restorable.Count == 0)
                review.Blocker = review.Rows.Count == 0 ? "Nothing to restore." : "No mesh here can be restored: point at a row to see why.";
            review.TickedStatus = Status;
            return review;
        }

        /// <summary>The bar for the ticked rows: back to the original, and every change goes; or how many lose their masks.</summary>
        static (string status, bool warning) Status(IReadOnlyList<ChangeReview.Row> ticked)
        {
            int n = ticked.Count, masked = 0;
            foreach (ChangeReview.Row row in ticked) if (row.BadgeIsWarning) masked++;
            // Short enough for the pop-up's 480 px bar beside Cancel and Restore (about 50 characters, measured in the captures),
            // and "original" in every form (RS-10; a critic: "fully" alone read as "all of them"). The tooltip says what goes.
            string meshes = n == 1 ? "1 mesh" : $"{n} meshes";
            if (masked == 0) return ($"{meshes} back to original: all edits will be discarded.", false);
            return ($"{meshes} back to original; {masked} {(masked == 1 ? "loses its masks" : "lose their masks")}.", true);
        }

        static string MaskWords(OriginalMeshAnswer a)
        {
            string shown = a.Shown != null ? a.Shown.name : "its version";
            string names = string.Join(", ", a.Masks);
            return $"{shown} has the {(a.Masks.Length == 1 ? "mask" : "masks")} {names}. The original has " +
                   $"none: they stay with {shown} in Bavi-Generated. After Restore, a group or window that " +
                   "masks this mesh transfers onto all of it (or skips it, with Skip meshes without it on).";
        }
    }
}
