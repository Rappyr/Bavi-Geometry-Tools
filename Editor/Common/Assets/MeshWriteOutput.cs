using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// One output of a save as <see cref="SafeMeshWriter"/> planned and (when <see cref="Written"/>)
    /// wrote it. Every path here was checked free before anything was written.
    /// </summary>
    public sealed class MeshWriteOutput
    {
        /// <summary>The request this output answers.</summary>
        public MeshWriteRequest Request;

        /// <summary>The mesh file reached the disk and passed its check. Its group file and lineage record may still have failed: see <see cref="Complete"/>.</summary>
        public bool Written;

        /// <summary>
        /// Every file of this output was written and checked: the mesh, its group file and its
        /// lineage record. Only a complete output counts as saved. A written but incomplete mesh is
        /// an orphan file (listed in <see cref="MeshWriteResult.WrittenPaths"/>): its groups and its
        /// record are not on disk, so a caller that took it for saved would mark unsaved work as saved.
        /// </summary>
        public bool Complete;

        /// <summary>The planned (or written) mesh file: <c>{Directory}/{stem}_v{Version}.mesh</c>.</summary>
        public string AssetPath;

        /// <summary>The written mesh asset; null until written.</summary>
        public Mesh Mesh;

        /// <summary>The version number in the file name.</summary>
        public int Version;

        /// <summary>The lineage's base name: the one asked for, or a name of its own when that lineage belongs to another mesh (rule 8).</summary>
        public string LineageBaseName;

        /// <summary>The lineage file, and whether this save creates it.</summary>
        public string LineagePath;
        public bool NewLineage;

        /// <summary>The lineage object (the saved asset once written).</summary>
        public MeshLineage Lineage;

        /// <summary>The group file this version uses: a new one this save writes, an existing one it reuses, or null for none.</summary>
        public string GroupsPath;
        public bool NewGroupsFile;
    }
}
