using System.Collections.Generic;

namespace BaviGeometry.Common
{
    /// <summary>
    /// What <see cref="VertexGroupAsset.Read"/> found for a mesh: its custom and mask groups, one
    /// weight per SPLIT vertex, or why the file was refused.
    ///
    /// | Case | <see cref="Path"/> | <see cref="Problem"/> | <see cref="Groups"/> |
    /// |---|---|---|---|
    /// | No group file for this mesh | null | null | empty |
    /// | A file that belongs to the mesh | the file | null | its groups, per split vertex |
    /// | A file that does not (another vertex count, other triangles, another weld) | the file | why, in plain words | empty: never padded, never cut to fit |
    /// | The mesh's lineage, or the file, was written by a newer Bavi-Geometry (Docs/48) | null, or the file | why, and "Update Bavi-Geometry" | empty: a newer format is never guessed at |
    /// </summary>
    public sealed class VertexGroupLoad
    {
        /// <summary>The groups, one weight per split vertex of the mesh. Fresh copies: the caller owns them.</summary>
        public List<VertexGroupAsset.SerializedGroup> Groups = new List<VertexGroupAsset.SerializedGroup>();

        /// <summary>The file read, or null when the mesh has none.</summary>
        public string Path;

        /// <summary>The file's asset GUID, or null.</summary>
        public string Guid;

        /// <summary>The file's schema: 1 = one weight per welded vertex, shared by a whole lineage; 2 = per split vertex, one file per change.</summary>
        public int Schema;

        /// <summary>Where the file was found, for the run log: "its version record" or "the lineage's shared file".</summary>
        public string FoundThrough;

        /// <summary>Why the file was not used, or null.</summary>
        public string Problem;

        /// <summary>A file was found and used.</summary>
        public bool Loaded => Path != null && Problem == null;

        /// <summary>A file was found and refused.</summary>
        public bool Refused => Problem != null;
    }
}
