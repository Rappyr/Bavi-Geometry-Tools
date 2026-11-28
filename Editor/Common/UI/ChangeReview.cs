using System;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// What a <see cref="ChangeReviewWindow"/> shows: the meshes a tool will change, listed as the tools list meshes (under
    /// their outfit, a grey count, a ⋮), and the bar with what the button does or why it cannot.
    ///
    /// With <see cref="Ticks"/> on (Restore to Original, 2.1.0, Docs/46), each row that can be changed has a tick and the
    /// button acts on the ticked rows only; the Apply review has none.
    /// </summary>
    public sealed class ChangeReview
    {
        /// <summary>One mesh.</summary>
        public sealed class Row
        {
            /// <summary>A SkinnedMeshRenderer, or a MeshRenderer (Simple Shape Transfer writes those).</summary>
            public Renderer Renderer;
            /// <summary>A count with its noun, grey at the right ("3 shapes"); its tooltip says what it counts.</summary>
            public string Count;
            public string CountTooltip;
            /// <summary>How many shapes it gets, for a folded outfit's line ("3 shapes each"); -1 when it is not a count of shapes.</summary>
            public int Shapes = -1;
            /// <summary>A one-word grey state ("reverted"), with its tooltip.</summary>
            public string Badge;
            public string BadgeTooltip;
            /// <summary>The badge in the warning colour: something the user should know before the button ("mask").</summary>
            public bool BadgeIsWarning;
            /// <summary>Why this mesh stops the work ("open in the Mesh Editor"), in the warning colour in place of the count.</summary>
            public string Problem;
            public string ProblemTooltip;
            /// <summary>Its name dimmed: the work writes nothing for it (its count's tooltip says why).</summary>
            public bool Dimmed;
            /// <summary>The name's tooltip when it is not dimmed; null: the name.</summary>
            public string NameTooltip;
            /// <summary>With <see cref="Ticks"/>: the row has a tick (the work can change it).</summary>
            public bool Tickable;
            /// <summary>With <see cref="Ticks"/>: its tick when the review opens.</summary>
            public bool StartsTicked = true;
            /// <summary>The mesh the work puts on it, for the row's ⋮ ▸ Show Original Mesh; null: none.</summary>
            public Mesh Original;
        }

        public string WindowTitle = "Review";
        public GUIContent ListTitle = new GUIContent("Meshes");
        public readonly List<Row> Rows = new List<Row>();
        /// <summary>The avatar the meshes are under: their outfit headings are read from it.</summary>
        public Transform Avatar;
        public GUIContent Confirm = new GUIContent("Apply");
        /// <summary>What the button does, on the bar.</summary>
        public string Status;
        /// <summary>The bar's tooltip; null: the status itself.</summary>
        public string StatusTooltip;
        /// <summary>The status says something the user should know (in the warning colour); the button still works.</summary>
        public bool StatusIsWarning;
        /// <summary>Why the button is greyed, on the bar in the warning colour; null when it can be pressed.</summary>
        public string Blocker;
        /// <summary>The list's line when it has no rows; null: "No mesh is changed."</summary>
        public string EmptyText;

        /// <summary>Rows have ticks (<see cref="Row.Tickable"/>); the button acts on the ticked ones.</summary>
        public bool Ticks;
        /// <summary>With <see cref="Ticks"/>: the bar for this many ticked rows (1 or more): its words, and whether they warn.</summary>
        public Func<IReadOnlyList<Row>, (string status, bool warning)> TickedStatus;
        /// <summary>With <see cref="Ticks"/>: the bar's blocker while nothing is ticked.</summary>
        public string NothingTicked = "Tick a mesh.";
    }
}
