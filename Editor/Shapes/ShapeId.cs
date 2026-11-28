using System;

namespace BaviGeometry.Shapes
{
    /// <summary>
    /// Stable in-session identity of a shape channel. Survives renames: a channel's
    /// <see cref="ShapeChannel.Name"/> can change, its id never does. Session-scoped
    /// monotonic int; nothing persists it (Unity blendshapes are name-keyed on disk, and a
    /// document is rebuilt every time a session starts).
    /// </summary>
    public readonly struct ShapeId : IEquatable<ShapeId>
    {
        public readonly int Value;
        public ShapeId(int value) { Value = value; }

        public bool IsValid => Value > 0;
        public static readonly ShapeId None = new ShapeId(0);

        public bool Equals(ShapeId other) => Value == other.Value;
        public override bool Equals(object obj) => obj is ShapeId other && Equals(other);
        public override int GetHashCode() => Value;
        public override string ToString() => $"ShapeId({Value})";
        public static bool operator ==(ShapeId a, ShapeId b) => a.Value == b.Value;
        public static bool operator !=(ShapeId a, ShapeId b) => a.Value != b.Value;
    }
}
