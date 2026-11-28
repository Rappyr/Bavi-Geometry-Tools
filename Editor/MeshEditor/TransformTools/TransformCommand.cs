using BaviGeometry.MeshEditor.Core;
using UnityEngine;

namespace BaviGeometry.MeshEditor.TransformTools
{
    /// <summary>
    /// ONE MOVE, ROTATE OR SCALE BY VALUE (Docs/31, T1): what a typed G/R/S, the Adjust Last
    /// Transform panel, a test or (later) a script or AI agent asks for, with the settings it runs
    /// with. <see cref="MeshEditorSession.RunTransform"/> runs it on the selection through the
    /// same path as a drag (<see cref="DragCache"/>: symmetry, proportional editing, the tool mask,
    /// hidden vertices, the skin frame on a posed rig) and records one undo step.
    ///
    /// | Operation | <see cref="Value"/> |
    /// |---|---|
    /// | Move | Metres along the orientation's X, Y and Z |
    /// | Rotate | <c>x</c>: degrees, positive clockwise looking along the axis (Unity's sign, as its Rotate tool) |
    /// | Scale | Factors along the orientation's X, Y and Z |
    /// | Slide | <c>x</c>: Blender's factor: Edge Slide −1 (side B) to 1 (side A), Vertex Slide 0 to 1 (Docs/32) |
    /// </summary>
    internal sealed class TransformCommand
    {
        internal enum Operation { Move, Rotate, Scale, Slide }

        /// <summary>The rotation's axis: the view's (into the screen), the orientation's X, Y or Z, or a free one (a gizmo's trackball).</summary>
        internal enum Axis { View, X, Y, Z, Free }

        public Operation Op;
        public Vector3 Value;
        public Axis RotateAxis = Axis.View;
        /// <summary>The world axis for <see cref="Axis.View"/> and <see cref="Axis.Free"/>, taken when the transform was made.</summary>
        public Vector3 WorldAxis = Vector3.forward;

        public TransformOrientation Orientation = TransformOrientation.Global;
        public PivotMode Pivot = PivotMode.Median;
        public bool Proportional;
        public FalloffType Falloff = FalloffType.Smooth;
        public float Radius = 0.1f;
        public bool ConnectedOnly;
        public bool SoftEnds = true;

        /// <summary>
        /// A Move whose <see cref="Value"/> is an offset in the mesh's own coordinates (mesh
        /// <see cref="MeshSpaceOwner"/>), written as it is: no orientation, no pose. The Position
        /// panel's Local values (Docs/31, T4), so "x = 0" is exactly 0 in the mesh.
        /// </summary>
        public bool MeshSpace;
        public int MeshSpaceOwner;

        // A slide's own settings (Docs/32).
        public bool Even;
        public bool Flipped;
        public SlideSetup.SlideKind SlideKind;
        /// <summary>
        /// The slide its modal made: the sides turned toward the mouse and the vertex the mouse read,
        /// so the Adjust panel slides the same way again. Null for a slide asked for by value, which
        /// then builds its own (<see cref="MeshEditorSession.RunTransform"/>).
        /// </summary>
        internal SlideSetup Setup;

        public string Title => Op == Operation.Move ? "Move" : Op == Operation.Rotate ? "Rotate" : Op == Operation.Scale ? "Scale"
            : SlideKind == SlideSetup.SlideKind.Vertex ? "Vertex Slide" : "Edge Slide";

        /// <summary>The undo step's name, as the drags name theirs.</summary>
        public string UndoLabel => Op == Operation.Slide ? Title : Title + " Vertices";

        /// <summary>A command of <paramref name="op"/> with the session's settings as they stand (orientation, pivot, proportional editing).</summary>
        internal static TransformCommand WithSessionSettings(MeshEditorSession session, Operation op, Vector3 value)
        {
            ProportionalEdit p = session.Proportional;
            return new TransformCommand
            {
                Op = op,
                Value = value,
                Orientation = session.Orientation,
                Pivot = session.Pivot,
                Proportional = p.Enabled,
                Falloff = p.Falloff,
                Radius = p.Radius,
                ConnectedOnly = p.ConnectedOnly,
                SoftEnds = p.SoftEnds,
            };
        }

        internal TransformCommand Clone() => (TransformCommand)MemberwiseClone();

        /// <summary>The orientation, pivot and proportional settings of <paramref name="other"/>: a drag records those it started with.</summary>
        internal TransformCommand WithSettingsOf(TransformCommand other)
        {
            Orientation = other.Orientation;
            Pivot = other.Pivot;
            Proportional = other.Proportional;
            Falloff = other.Falloff;
            Radius = other.Radius;
            ConnectedOnly = other.ConnectedOnly;
            SoftEnds = other.SoftEnds;
            return this;
        }

        /// <summary>Take the session's proportional settings as they stand (Keep adjusting with the gizmo carries a transform on with them).</summary>
        internal void AdoptProportionalOf(MeshEditorSession session)
        {
            ProportionalEdit p = session.Proportional;
            Proportional = p.Enabled;
            Falloff = p.Falloff;
            Radius = p.Radius;
            ConnectedOnly = p.ConnectedOnly;
            SoftEnds = p.SoftEnds;
        }

        /// <summary>The axis about which a rotation turns, in the world, for the orientation frame <paramref name="frame"/>.</summary>
        internal Vector3 RotationAxisWorld(Quaternion frame)
        {
            switch (RotateAxis)
            {
                case Axis.X: return frame * Vector3.right;
                case Axis.Y: return frame * Vector3.up;
                case Axis.Z: return frame * Vector3.forward;
                default: return WorldAxis.sqrMagnitude > 1e-12f ? WorldAxis : Vector3.forward;
            }
        }

        /// <summary>The value in words for the status line: "Move (0.25, 0, 0) m", "Rotate 90° about X", "Scale 2×".</summary>
        public string Describe()
        {
            switch (Op)
            {
                case Operation.Move:
                    return $"Move ({F(Value.x)}, {F(Value.y)}, {F(Value.z)}) m, {(MeshSpace ? "in the mesh's own coordinates" : Orientation.ToString())}";
                case Operation.Slide:
                    return $"{Title} {F(Value.x)}{(Even ? ", Even" : "")}{(Even && Flipped ? ", Flipped" : "")}";
                case Operation.Rotate:
                    return $"Rotate {F(Value.x)}° about {(RotateAxis == Axis.View ? "the view" : RotateAxis == Axis.Free ? "the gizmo's axis" : RotateAxis + " (" + Orientation + ")")}";
                default:
                    return Value.x == Value.y && Value.y == Value.z
                        ? $"Scale {F(Value.x)}×"
                        : $"Scale ({F(Value.x)}, {F(Value.y)}, {F(Value.z)}), {Orientation}";
            }
        }

        static string F(float v) => v.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
    }
}
