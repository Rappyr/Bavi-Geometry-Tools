using System;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>Bone slots are local to a renderer; other group IDs are local to the edit set.</summary>
    public readonly struct OwnerGroupReference : IEquatable<OwnerGroupReference>
    {
        public readonly int OwnerId;
        public readonly int BoneIndex;
        public readonly Guid GroupId;
        public readonly bool IsValid;
        internal OwnerGroupReference(int ownerId, int boneIndex, Guid groupId)
        { OwnerId = ownerId; BoneIndex = boneIndex; GroupId = groupId; IsValid = true; }
        public bool Equals(OwnerGroupReference other) => IsValid == other.IsValid && OwnerId == other.OwnerId && BoneIndex == other.BoneIndex && GroupId == other.GroupId;
        public override bool Equals(object obj) => obj is OwnerGroupReference other && Equals(other);
        public override int GetHashCode() => unchecked((OwnerId * 397 ^ BoneIndex) * 397 ^ GroupId.GetHashCode());
    }
}
