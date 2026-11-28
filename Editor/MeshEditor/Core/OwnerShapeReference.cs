using System;
using BaviGeometry.Shapes;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>A channel ID is local to its document. Pair it with its renderer owner.</summary>
    public readonly struct OwnerShapeReference : IEquatable<OwnerShapeReference>
    {
        public readonly int OwnerId;
        public readonly ShapeId ShapeId;
        public OwnerShapeReference(int ownerId, ShapeId shapeId) { OwnerId = ownerId; ShapeId = shapeId; }
        public bool Equals(OwnerShapeReference other) => OwnerId == other.OwnerId && ShapeId.Equals(other.ShapeId);
        public override bool Equals(object obj) => obj is OwnerShapeReference other && Equals(other);
        public override int GetHashCode() => unchecked(OwnerId * 397 ^ ShapeId.GetHashCode());
    }
}
