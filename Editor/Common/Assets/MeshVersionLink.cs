using System;

namespace BaviGeometry.Common
{
    /// <summary>
    /// A link from a version to a mesh it was made from (Docs/24, lineage schema 2). A version made
    /// from one mesh has one link; a Join has one per input. Links are by GUID, so they survive a
    /// rename or a move of either file.
    ///
    /// | Field | What |
    /// |---|---|
    /// | <see cref="LineageId"/> | The parent's lineage, or "" when the parent is in none (an imported model's own mesh, a mesh asset never saved by this package) |
    /// | <see cref="MeshGuid"/>, <see cref="LocalId"/> | The parent's file, and the mesh inside it: an FBX holds several meshes in one file |
    /// | <see cref="Version"/> | The parent's version number in its lineage, or 0 when it is not a version |
    /// </summary>
    [Serializable]
    public sealed class MeshVersionLink
    {
        public string LineageId = "";
        public string MeshGuid = "";
        public long LocalId;
        public int Version;

        internal MeshVersionLink Copy() => (MeshVersionLink)MemberwiseClone();

        /// <summary>One line for the run log: "Shirt v3 (lineage 1a2b…)" or the GUID.</summary>
        public string Describe() =>
            Version > 0 ? $"version {Version} of lineage {Short(LineageId)} (mesh {Short(MeshGuid)})" : $"mesh {Short(MeshGuid)}";

        static string Short(string guid) => string.IsNullOrEmpty(guid) ? "?" : guid.Length > 8 ? guid.Substring(0, 8) : guid;
    }
}
