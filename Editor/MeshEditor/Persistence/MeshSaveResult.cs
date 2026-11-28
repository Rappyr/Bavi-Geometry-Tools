using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// Result of a successful save of one mesh.
    /// </summary>
    public class MeshSaveResult
    {
        public string AssetPath;
        public Mesh SavedMesh;
        public MeshLineage Lineage;
        public int Version;

        /// <summary>The lineage's name: the original's, or a name of its own when that lineage belongs to another mesh (Docs/24, rule 8).</summary>
        public string LineageBaseName;

        /// <summary>The group file the version uses (new or shared), or null for none.</summary>
        public string GroupsPath;

        /// <summary>Records that could not be kept with the version, each with its reason.</summary>
        public List<string> Warnings = new List<string>();

        public bool Success => SavedMesh != null && !string.IsNullOrEmpty(AssetPath);
    }
}
