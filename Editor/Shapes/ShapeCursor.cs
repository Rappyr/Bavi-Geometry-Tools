using System;

namespace BaviGeometry.Shapes
{
    public enum ShapeCursorKind
    {
        /// <summary>Editing the basis (rest positions).</summary>
        Basis,
        /// <summary>Editing one shape channel.</summary>
        Channel
    }

    /// <summary>
    /// What the Mesh Editor is editing right now: the basis, or one channel. Brushes write to
    /// the cursor target; switching the cursor captures the outgoing target's working delta.
    /// </summary>
    public readonly struct ShapeCursor : IEquatable<ShapeCursor>
    {
        public readonly ShapeCursorKind Kind;
        public readonly ShapeId Id;

        ShapeCursor(ShapeCursorKind kind, ShapeId id) { Kind = kind; Id = id; }

        public static readonly ShapeCursor Basis = new ShapeCursor(ShapeCursorKind.Basis, ShapeId.None);
        public static ShapeCursor Channel(ShapeId id) => new ShapeCursor(ShapeCursorKind.Channel, id);

        public bool IsBasis => Kind == ShapeCursorKind.Basis;
        public bool IsChannel => Kind == ShapeCursorKind.Channel;

        public bool Equals(ShapeCursor other) => Kind == other.Kind && Id == other.Id;
        public override bool Equals(object obj) => obj is ShapeCursor c && Equals(c);
        public override int GetHashCode() => ((int)Kind * 397) ^ Id.GetHashCode();
        public static bool operator ==(ShapeCursor a, ShapeCursor b) => a.Equals(b);
        public static bool operator !=(ShapeCursor a, ShapeCursor b) => !a.Equals(b);
        public override string ToString() => IsBasis ? "Cursor(Basis)" : $"Cursor({Id})";
    }
}
