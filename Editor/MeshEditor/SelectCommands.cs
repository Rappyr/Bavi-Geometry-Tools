using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;
using SelectionMode = BaviGeometry.MeshEditor.Core.SelectionMode;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// The select-by-trait commands (Docs/26), one instance each so their options are remembered.
    /// Defaults are Blender 4.3's: Sharp Edges 30°, Linked Flat Faces 1°, Faces by Sides 4 and Equal,
    /// Non Manifold with every kind, Select Mirror on X in place of the selection.
    ///
    /// | Command | Options |
    /// |---|---|
    /// | Select Sharp Edges | Sharpness (degrees), Extend |
    /// | Select Seams (UV Borders), Select Hard Edges (Split Normals) | Extend |
    /// | Select Linked (Ctrl+L), Pick Linked (L) | Delimit: Seam, Sharp, Material |
    /// | Linked Flat Faces | Sharpness (degrees) |
    /// | Non Manifold | Boundaries, Multiple Faces, Non Contiguous, Vertices, Extend |
    /// | Loose Geometry, Interior Faces, Ungrouped Vertices | Extend |
    /// | Faces by Sides | Number of Vertices, Type, Extend |
    /// | Select Mirror | Axis, Extend |
    /// | Select Loop (double-click), after an edge loop | Continue Past Poles, Max Turn, Crease Guard (Docs/27, C) |
    /// | Pick Shortest Path (Ctrl+click), Select Shortest Path | Face Stepping, Topology Distance, Fill Region, Checker Deselect; ours: Prefer Straight, Avoid Creases (Docs/27, B) |
    /// </summary>
    internal static class SelectCommands
    {
        internal static readonly SharpEdges SelectSharpEdges = new SharpEdges();
        internal static readonly EdgesWith SelectSeams = new EdgesWith(true);
        internal static readonly EdgesWith SelectHardEdges = new EdgesWith(false);
        internal static readonly Linked SelectLinked = new Linked();
        internal static readonly LinkedPick PickLinked = new LinkedPick();
        internal static readonly LinkedFlat LinkedFlatFaces = new LinkedFlat();
        internal static readonly NonManifold SelectNonManifold = new NonManifold();
        internal static readonly ExtendOnly LooseGeometry = new ExtendOnly("Loose Geometry", (s, x) => s.SelectLooseGeometry(x));
        internal static readonly ExtendOnly InteriorFaces = new ExtendOnly("Interior Faces", (s, x) => s.SelectInteriorFaces(x));
        internal static readonly ExtendOnly UngroupedVertices = new ExtendOnly("Ungrouped Vertices", (s, x) => s.SelectUngroupedVertices(x));
        internal static readonly BySides FacesBySides = new BySides();
        internal static readonly Mirror SelectMirror = new Mirror();
        internal static readonly LoopSelect EdgeLoop = new LoopSelect();
        internal static readonly PathSelect PickShortestPath = new PathSelect(true);
        internal static readonly PathSelect ShortestPath = new PathSelect(false);

        /// <summary>Every command's options back to Blender's defaults (tests).</summary>
        internal static void ResetOptions()
        {
            SelectSharpEdges.Sharpness = 30f; SelectSharpEdges.Extend = true;
            SelectSeams.Extend = SelectHardEdges.Extend = true;
            SelectLinked.Delimit = PickLinked.Delimit = SelectDelimit.None;
            LinkedFlatFaces.Sharpness = 1f;
            SelectNonManifold.Boundaries = SelectNonManifold.MultipleFaces = SelectNonManifold.NonContiguous = SelectNonManifold.Vertices = true;
            SelectNonManifold.Extend = true;
            LooseGeometry.Extend = InteriorFaces.Extend = UngroupedVertices.Extend = true;
            FacesBySides.Number = 4; FacesBySides.Compare = SidesCompare.Equal; FacesBySides.Extend = true;
            SelectMirror.Axis = SymmetryAxis.X; SelectMirror.Extend = false;
            EdgeLoop.ContinuePastPoles = false; EdgeLoop.MaxTurn = 30f; EdgeLoop.CreaseGuard = 30f;
            PickShortestPath.ResetOptions();
            ShortestPath.ResetOptions();
        }

        internal sealed class SharpEdges : SelectCommand
        {
            public float Sharpness = 30f;
            public bool Extend = true;
            public override string Title => "Select Sharp Edges";
            public override string Run(MeshEditorSession s) => s.SelectSharpEdges(Sharpness, Extend);
            public override bool DrawOptions() =>
                Angle("Sharpness", "Edges whose two faces meet at more than this angle.", ref Sharpness, 0.01f) | ExtendToggle(ref Extend);
        }

        internal sealed class EdgesWith : SelectCommand
        {
            readonly bool _seams;
            public bool Extend = true;
            public EdgesWith(bool seams) => _seams = seams;
            public override string Title => _seams ? "Select Seams (UV Borders)" : "Select Hard Edges (Split Normals)";
            public override string Run(MeshEditorSession s) => _seams ? s.SelectSeams(Extend) : s.SelectHardEdges(Extend);
            public override bool DrawOptions() => ExtendToggle(ref Extend);
        }

        internal sealed class Linked : SelectCommand
        {
            public SelectDelimit Delimit = SelectDelimit.None;
            public override string Title => "Select Linked";
            public override string Run(MeshEditorSession s) => s.SelectLinkedFromSelection(Delimit);
            public override bool DrawOptions() => DrawDelimit(ref Delimit);
        }

        /// <summary>L: what is joined to the element under the cursor, found when the key was pressed.</summary>
        internal sealed class LinkedPick : SelectCommand
        {
            public SelectDelimit Delimit = SelectDelimit.None;
            public int Vertex = -1, Triangle = -1;
            public override string Title => "Pick Linked";
            public override string Run(MeshEditorSession s) => s.SelectLinkedPick(Vertex, Triangle, Delimit);
            public override bool DrawOptions() => DrawDelimit(ref Delimit);
        }

        static bool DrawDelimit(ref SelectDelimit delimit)
        {
            EditorGUILayout.LabelField("Delimit", EditorStyles.miniBoldLabel);
            SelectDelimit before = delimit;
            delimit = Flag(delimit, SelectDelimit.Seam, "Seam (UV border)", "Stop at UV-island borders: one UV island, such as a sleeve.");
            delimit = Flag(delimit, SelectDelimit.Sharp, "Sharp (hard edge)", "Stop where the normals are split.");
            delimit = Flag(delimit, SelectDelimit.Material, "Material", "Stop where the material slot changes.");
            return delimit != before;
        }

        static SelectDelimit Flag(SelectDelimit value, SelectDelimit flag, string label, string tooltip)
        {
            bool on = (value & flag) != 0;
            bool now = EditorGUILayout.ToggleLeft(new GUIContent(label, tooltip), on);
            return now == on ? value : now ? value | flag : value & ~flag;
        }

        internal sealed class LinkedFlat : SelectCommand
        {
            public float Sharpness = 1f;
            public override string Title => "Linked Flat Faces";
            public override string Run(MeshEditorSession s) => s.SelectLinkedFlatFaces(Sharpness);
            public override bool DrawOptions() =>
                Angle("Sharpness", "Join faces whose angle to their neighbor is at most this.", ref Sharpness, 0.01f);
        }

        internal sealed class NonManifold : SelectCommand
        {
            public bool Boundaries = true, MultipleFaces = true, NonContiguous = true, Vertices = true, Extend = true;
            public override string Title => "Non Manifold";
            public override string Run(MeshEditorSession s) => s.SelectNonManifold(Boundaries, MultipleFaces, NonContiguous, Vertices, Extend);
            public override bool DrawOptions()
            {
                bool changed = ExtendToggle(ref Extend);
                changed |= Toggle("Boundaries", "Edges with one face: borders and holes.", ref Boundaries);
                changed |= Toggle("Multiple Faces", "Edges with a third face (a fin).", ref MultipleFaces);
                changed |= Toggle("Non Contiguous", "Edges whose two faces are wound opposite ways (flipped normals).", ref NonContiguous);
                changed |= Toggle("Vertices", "Vertices no face uses, and the vertices of fins.", ref Vertices);
                return changed;
            }
        }

        static bool Toggle(string label, string tooltip, ref bool value)
        {
            bool now = EditorGUILayout.Toggle(new GUIContent(label, tooltip), value);
            if (now == value) return false;
            value = now;
            return true;
        }

        internal sealed class ExtendOnly : SelectCommand
        {
            readonly string _title;
            readonly System.Func<MeshEditorSession, bool, string> _run;
            public bool Extend = true;
            public ExtendOnly(string title, System.Func<MeshEditorSession, bool, string> run) { _title = title; _run = run; }
            public override string Title => _title;
            public override string Run(MeshEditorSession s) => _run(s, Extend);
            public override bool DrawOptions() => ExtendToggle(ref Extend);
        }

        internal sealed class BySides : SelectCommand
        {
            public int Number = 4;
            public SidesCompare Compare = SidesCompare.Equal;
            public bool Extend = true;
            public override string Title => "Faces by Sides";
            public override string Run(MeshEditorSession s) => s.SelectFacesBySides(Number, Compare, Extend);
            public override bool DrawOptions()
            {
                int number = EditorGUILayout.IntSlider(new GUIContent("Number of Vertices", "The side count to compare with."), Number, 3, 32);
                var compare = (SidesCompare)EditorGUILayout.EnumPopup(new GUIContent("Type", "How each face's side count is compared against the target number."), Compare);
                bool changed = number != Number || compare != Compare;
                Number = number;
                Compare = compare;
                return changed | ExtendToggle(ref Extend);
            }
        }

        internal sealed class Mirror : SelectCommand
        {
            public SymmetryAxis Axis = SymmetryAxis.X;
            public bool Extend;
            public override string Title => "Select Mirror";
            public override string Run(MeshEditorSession s) => s.SelectMirror(Axis, Extend);
            public override bool DrawOptions()
            {
                var axis = (SymmetryAxis)EditorGUILayout.EnumPopup(new GUIContent("Axis", "The plane to mirror across."), Axis);
                bool changed = axis != Axis;
                Axis = axis;
                return changed | ExtendToggle(ref Extend);
            }
        }

        /// <summary>
        /// The double-click loop (Docs/25) as a command, so the panel can offer Continue Past Poles
        /// (Docs/27, C; not Blender's, off by default). The panel shows only after an edge loop from
        /// an inner edge, the one walk the option changes.
        /// </summary>
        internal sealed class LoopSelect : SelectCommand
        {
            public bool ContinuePastPoles;
            public float MaxTurn = 30f, CreaseGuard = 30f;

            // The click, kept so the panel can run it again.
            public int Edge = -1;
            public SelectionMode Op;
            public bool Ring;
            public MeshEditorSession.PickGesture Gesture;
            public Vector2 Gui;
            public LoopWalkKind Kind;

            internal void Set(int edge, SelectionMode op, bool ring, MeshEditorSession.PickGesture gesture, Vector2 gui)
            {
                Edge = edge; Op = op; Ring = ring; Gesture = gesture; Gui = gui;
                Kind = LoopWalkKind.None;
            }

            public override string Title => "Select Loop";
            public override bool HasOptions => Kind == LoopWalkKind.EdgeLoop;
            public override string Run(MeshEditorSession s) => s.ApplyLoop(this);
            public override bool DrawOptions()
            {
                bool changed = Toggle("Continue Past Poles",
                    "Where Blender's loop stops (a pole, a triangle), go on along the straightest edge. Not Blender's.", ref ContinuePastPoles);
                using (new EditorGUI.DisabledScope(!ContinuePastPoles))
                {
                    changed |= Angle("Max Turn", "The largest turn the loop takes past a pole, measured on the surface.", ref MaxTurn, 1f, 90f);
                    changed |= Angle("Crease Guard", "The largest change in face angle from one edge to the next; 180 turns the guard off.", ref CreaseGuard, 1f);
                }
                return changed;
            }
        }

        /// <summary>
        /// Shortest Path (Docs/27, B): Blender's options, then the research note's two costs (ours, 0 = off).
        /// The pick (Ctrl+click) keeps the two elements it joined; the menu's joins the two selected.
        /// </summary>
        internal sealed class PathSelect : SelectCommand
        {
            public PathSelect(bool picked) => Picked = picked;
            public bool Picked { get; }
            public int From = -1, To = -1;
            public bool FaceStepping, TopologyDistance, FillRegion;
            public int Deselected, Selected = 1, Offset;
            public float PreferStraight, AvoidCreases;

            internal void ResetOptions()
            {
                FaceStepping = TopologyDistance = FillRegion = false;
                Deselected = 0; Selected = 1; Offset = 0;
                PreferStraight = AvoidCreases = 0f;
            }

            public override string Title => Picked ? "Pick Shortest Path" : "Select Shortest Path";
            public override string Run(MeshEditorSession s) => s.SelectShortestPath(this);
            public override bool DrawOptions()
            {
                bool changed = Toggle("Face Stepping", "Step across faces: to any element of a face it shares (diagonals, edge rings).", ref FaceStepping);
                changed |= Toggle("Topology Distance", "The fewest steps, whatever their length.", ref TopologyDistance);
                changed |= Toggle("Fill Region", "Every element on the paths with the fewest steps between the two.", ref FillRegion);
                using (new EditorGUI.DisabledScope(FillRegion))
                {
                    EditorGUILayout.LabelField("Checker Deselect", EditorStyles.miniBoldLabel);
                    changed |= Int("Deselected", "How many to leave out in each repeat along the path.", ref Deselected, 0);
                    changed |= Int("Selected", "How many to keep in each repeat along the path.", ref Selected, 1);
                    changed |= Int("Offset", "Shift the repeat along the path.", ref Offset, -100);
                    EditorGUILayout.LabelField("Not Blender's", EditorStyles.miniBoldLabel);
                    changed |= Weight("Prefer Straight", "A cost on each turn: the path follows the line the eye expects instead of zig-zagging across triangles. 0: off.", ref PreferStraight);
                    changed |= Weight("Avoid Creases", "A cost on crossing a sharp face angle. 0: off.", ref AvoidCreases);
                }
                return changed;
            }

            static bool Int(string label, string tooltip, ref int value, int min)
            {
                int now = Mathf.Max(min, EditorGUILayout.IntField(new GUIContent(label, tooltip), value));
                if (now == value) return false;
                value = now;
                return true;
            }

            static bool Weight(string label, string tooltip, ref float value)
            {
                float now = EditorGUILayout.Slider(new GUIContent(label, tooltip), value, 0f, 10f);
                if (Mathf.Approximately(now, value)) return false;
                value = now;
                return true;
            }
        }
    }
}
