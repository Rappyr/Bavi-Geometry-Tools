using System;

namespace BaviGeometry.MeshEditor
{
    /// <summary>Kind of vertex-group change tracked by the save-changes dialog.</summary>
    public enum VertexGroupChangeKind
    {
        Added,
        Modified,
        Removed,
        BoneWeightsChanged,
    }

    /// <summary>One vertex-group or bone-weight change shown in the save-changes dialog.</summary>
    [Serializable]
    public struct VertexGroupChange { public int OwnerId; public string OwnerName;
        public VertexGroupChangeKind Kind;
        public string Name;
    }
}
