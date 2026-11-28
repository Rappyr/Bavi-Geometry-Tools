using System;
using System.Collections.Generic;
using System.Text;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.UI;
using BaviGeometry.MeshEditor.UI.Shortcuts;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// THE SEPARATE AND DUPLICATE ITEMS (P; Docs/24, "Keys and the Shift+right-click menu"): what each
    /// item is called, what it does, and what it would make now. P opens them in a panel at the cursor
    /// (<see cref="SeparatePanel"/>), which shows all of that before anything runs; the Shift+right-click
    /// menu lists them under "Separate or Duplicate (P)", greyed with the reason when they cannot run.
    ///
    /// | Group | Item | Does |
    /// |---|---|---|
    /// | Separate: the faces leave their mesh | Selection, By Material, By Loose Parts | <see cref="MeshEditorSession.SeparateSelected"/> |
    /// | Duplicate: their mesh stays as it is | Selection, By Material | The same, as copies |
    /// </summary>
    internal static class SeparateMenu
    {
        /// <summary>The shortcut's id in the registry.</summary>
        internal const string ShortcutId = "mesh.separate";

        /// <summary>One item: its words and its plan as it stands now.</summary>
        internal sealed class Item
        {
            public SeparateKind Kind;
            /// <summary>"Separate" or "Duplicate".</summary>
            public string Group;
            /// <summary>The item's full name: "Separate Selection", "Duplicate by Material".</summary>
            public string Name;
            /// <summary>What it does, in one short line.</summary>
            public string Description;
            /// <summary>The whole rule, for a tooltip.</summary>
            public string Explanation;
            /// <summary>The plan: what it would make now, or why it cannot run.</summary>
            public SeparateWork Work;
            public bool Enabled => Work.CanRun;
            /// <summary>Null when the item can run; otherwise why not.</summary>
            public string Reason => Work.CanRun ? null : Work.Refusal ?? "there is nothing to make a new mesh of";
        }

        /// <summary>Test seam: receives the panel P would open, in place of showing it. Tests set it and set it back.</summary>
        internal static Action<SeparatePanel> ShowProbe;

        internal static readonly SeparateKind[] Order =
        {
            SeparateKind.Selection, SeparateKind.ByMaterial, SeparateKind.ByLooseParts,
            SeparateKind.DuplicateSelection, SeparateKind.DuplicateByMaterial
        };

        internal static bool IsDuplicate(SeparateKind kind) => kind == SeparateKind.DuplicateSelection || kind == SeparateKind.DuplicateByMaterial;

        /// <summary>The group's header in the panel.</summary>
        internal static string GroupHeader(bool duplicate) => duplicate
            ? "Duplicate \u2014 copies faces; the mesh stays as it is"
            : "Separate \u2014 moves faces out of the mesh";

        /// <summary>What an item does, in one short line under its name in the panel.</summary>
        internal static string Description(SeparateKind kind)
        {
            switch (kind)
            {
                case SeparateKind.Selection: return "The selected faces become a new mesh.";
                case SeparateKind.ByMaterial: return "Each ticked material becomes its own mesh; the rest stays.";
                case SeparateKind.ByLooseParts: return "Each loose part becomes its own mesh; the largest stays.";
                case SeparateKind.DuplicateSelection: return "A copy of the selected faces becomes a new mesh.";
                default: return "A copy of each ticked material becomes its own mesh.";
            }
        }

        /// <summary>The whole rule, for the tooltip of an item's name and description.</summary>
        internal static string Explanation(SeparateKind kind)
        {
            switch (kind)
            {
                case SeparateKind.Selection:
                    return "The selected faces leave their mesh. Each mesh they are on gives one new mesh. Vertices on the cut are in both meshes.";
                case SeparateKind.ByMaterial:
                    return "The faces of each ticked material slot leave the mesh, as a new mesh named after its material. By default every slot " +
                           "after the first is ticked; the mesh keeps the rest and every slot entry. Every mesh whose Edits box is on takes part, whatever is selected.";
                case SeparateKind.ByLooseParts:
                    return "Each loose part except the largest leaves the mesh as a new mesh. A loose part is what Select Linked reaches, so a doubled shell counts as one part. Every mesh whose Edits box is on takes part, whatever is selected.";
                case SeparateKind.DuplicateSelection:
                    return "A copy of the selected faces becomes a new mesh, sitting on them until you move it (G). The meshes they are on do not change.";
                default:
                    return "A copy of each ticked material slot becomes a new mesh named after its material. By default every slot is ticked, the first too. " +
                           "The mesh does not change. Every mesh whose Edits box is on takes part, whatever is selected.";
            }
        }

        /// <summary>What every item has in common, at the foot of the panel.</summary>
        internal const string Footer = "Saved when you leave edit mode. Ctrl+Z undoes.";

        /// <summary>
        /// The six items for <paramref name="session"/> now, Separate first. <paramref name="slots"/> are
        /// the materials ticked per mesh for each By Material item (null: its defaults).
        /// </summary>
        internal static List<Item> Items(MeshEditorSession session,
            IReadOnlyDictionary<SeparateKind, IReadOnlyDictionary<int, IReadOnlyCollection<int>>> slots = null,
            Dictionary<int, (TopologyInput input, int[] faceOf)> meshes = null)
        {
            meshes ??= new Dictionary<int, (TopologyInput input, int[] faceOf)>();
            var items = new List<Item>(Order.Length);
            foreach (SeparateKind kind in Order)
            {
                IReadOnlyDictionary<int, IReadOnlyCollection<int>> picked = null;
                slots?.TryGetValue(kind, out picked);
                items.Add(new Item
                {
                    Kind = kind,
                    Group = IsDuplicate(kind) ? "Duplicate" : "Separate",
                    Name = MeshEditorSession.SeparateLabel(kind),
                    Description = Description(kind),
                    Explanation = Explanation(kind),
                    Work = session.PlanSeparate(kind, picked, meshes)
                });
            }
            return items;
        }

        /// <summary>
        /// What an item would make now, in one short line, whatever the number of meshes: "Shirt.001: 57
        /// faces from Shirt · Shirt keeps 327"; "136 new meshes, one per loose part, from Stockings, Shoes".
        /// The mesh-by-mesh list is the panel's opt-in details (<see cref="SeparateWork.Outcomes"/>).
        /// </summary>
        internal static string Summary(SeparateWork work)
        {
            var outcomes = work.Outcomes;
            if (outcomes.Count == 0) return "";
            bool duplicate = IsDuplicate(work.Kind);
            int made = 0, faces = 0;
            foreach (SeparateWork.Outcome o in outcomes)
                foreach (var m in o.NewMeshes) { made++; faces += m.Faces; }
            string sources = Sources(outcomes);
            bool one = outcomes.Count == 1;
            SeparateWork.Outcome first = outcomes[0];
            string kept = duplicate
                ? (one ? $"{first.Source} unchanged" : "unchanged")
                : work.Kind == SeparateKind.ByLooseParts
                    ? (one ? $"{first.Source} keeps the largest ({first.KeptFaces:N0} faces)" : "each keeps its largest part")
                    : (one ? $"{first.Source} keeps {first.KeptFaces:N0} {Plural(first.KeptFaces, "face", "faces")}" : null);
            string text;
            switch (work.Kind)
            {
                case SeparateKind.Selection:
                case SeparateKind.DuplicateSelection:
                    text = made == 1
                        ? $"{first.NewMeshes[0].Name}: {(duplicate ? "a copy of " : "")}{faces:N0} {Plural(faces, "face", "faces")} from {first.Source}"
                        : $"{made} new meshes{(duplicate ? ", copies" : "")} from {sources}, {faces:N0} faces";
                    break;
                case SeparateKind.ByLooseParts:
                    text = $"{made} new {Plural(made, "mesh", "meshes")}, one per loose part" + (one ? "" : $", from {sources}");
                    break;
                default:
                    text = $"{made} new {Plural(made, "mesh", "meshes")}, one per material" + (duplicate ? ", copies" : "") + (one ? "" : $", from {sources}");
                    break;
            }
            return kept != null ? text + " · " + kept : text;
        }

        /// <summary>The short count beside an item's name, which opens its list: "1 new mesh", "38 new meshes".</summary>
        internal static string CountLabel(SeparateWork work)
        {
            int made = work.Made.Count;
            return $"{made} new {Plural(made, "mesh", "meshes")}";
        }

        /// <summary>"Shoes"; "Stockings, Shoes"; "Stockings, Shoes and 3 more".</summary>
        static string Sources(List<SeparateWork.Outcome> outcomes)
        {
            if (outcomes.Count <= 2) return string.Join(", ", outcomes.ConvertAll(o => o.Source));
            return $"{outcomes[0].Source}, {outcomes[1].Source} and {outcomes.Count - 2} more";
        }

        static string Plural(int count, string one, string many) => count == 1 ? one : many;

        /// <summary>The menu label's key hint, "  (P)", from the registry (it is rebindable); empty when unbound.</summary>
        internal static string KeyHint()
        {
            ShortcutDef def = ShortcutRegistry.GetById(ShortcutId);
            return def == null || def.CurrentCombo.IsNone ? "" : "  (" + def.CurrentCombo.ToDisplay() + ")";
        }

        /// <summary>
        /// The Shift+right-click block: "Separate or Duplicate (P) ▸" with the six items by their full
        /// names, Separate first, greyed with the reason when they cannot run.
        /// </summary>
        internal static void AddTo(GenericMenu menu, MeshEditorSession session, string prefix)
        {
            List<Item> items = Items(session);
            for (int i = 0; i < items.Count; i++)
            {
                Item item = items[i];
                if (i > 0 && item.Group != items[i - 1].Group) menu.AddSeparator(prefix ?? "");
                string label = (prefix ?? "") + item.Name;
                if (!item.Enabled)
                {
                    menu.AddDisabledItem(new GUIContent(label + ": " + item.Reason));
                    continue;
                }
                SeparateKind kind = item.Kind;
                menu.AddItem(new GUIContent(label), false, () => Run(session, kind, null));
            }
        }

        /// <summary>
        /// P: the panel at the cursor. The key is used before this runs (<see cref="UI.Shortcuts.ShortcutRegistry.TryInvoke"/>):
        /// PopupWindow.Show ends the GUI pass by throwing, and a key left unused went on to Unity's own
        /// P, Stage/Enter Prefab Mode (the owner's report of 2026-10-11).
        /// </summary>
        internal static void Show(MeshEditorSession session, Vector2 guiPosition)
        {
            var panel = new SeparatePanel(session);
            if (ShowProbe != null) { ShowProbe(panel); return; }
            PopupWindow.Show(new Rect(guiPosition, Vector2.zero), panel);
        }

        /// <summary>Run <paramref name="kind"/> on the session it was asked of, with the materials ticked for it.</summary>
        internal static void Run(MeshEditorSession session, SeparateKind kind, IReadOnlyDictionary<int, IReadOnlyCollection<int>> slots)
        {
            // A menu or a panel answers on a later event: the session must still be the running one.
            if (MeshEditorSession.Instance != session) return;
            session.SeparateSelected(kind, slots);
            SceneView.RepaintAll();
        }
    }
}
