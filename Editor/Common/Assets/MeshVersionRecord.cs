using System;
using System.Collections.Generic;

namespace BaviGeometry.Common
{
    /// <summary>
    /// ONE WRITTEN VERSION, as its lineage records it (Docs/24, lineage schema 2). The safe writer
    /// (<see cref="SafeMeshWriter"/>) adds one for every version it writes.
    ///
    /// | Field | What | Why |
    /// |---|---|---|
    /// | <see cref="Version"/>, <see cref="MeshGuid"/> | The number in the file name, the file's GUID | A save joins a lineage only from one of its recorded versions (rule 8) |
    /// | <see cref="Operation"/> | What made it | The review and the run log; a later tool can tell a topology version from an edit |
    /// | <see cref="SplitVertexCount"/>, <see cref="TopologyHash"/> | The version's split vertex count and <see cref="MeshTopologyHash.V1(UnityEngine.Mesh)"/> | Identity without opening the mesh |
    /// | <see cref="GroupsGuid"/> | The vertex-group file this version uses, or "" for none | Group files are written once and shared by every version whose groups and topology did not change |
    /// | <see cref="Parents"/> | The meshes it was made from | A Join has several; links survive renames |
    /// | <see cref="WrittenUtc"/>, <see cref="PackageVersion"/> | When, and by which Bavi-Geometry | Support |
    /// | <see cref="Migrated"/> | Made when a schema 1 lineage was read: counts, hash and parents are unknown (0, empty) | Nothing is guessed |
    /// </summary>
    [Serializable]
    public sealed class MeshVersionRecord
    {
        public int Version;
        public string MeshGuid = "";
        public MeshOperation Operation;
        public int SplitVertexCount;
        public ulong TopologyHash;
        public string GroupsGuid = "";
        public List<MeshVersionLink> Parents = new List<MeshVersionLink>();
        public string WrittenUtc = "";
        public string PackageVersion = "";
        public bool Migrated;

        /// <summary>True when one of <see cref="Parents"/> is <paramref name="meshGuid"/> (and <paramref name="localId"/>, when both are known).</summary>
        public bool HasParent(string meshGuid, long localId)
        {
            if (string.IsNullOrEmpty(meshGuid) || Parents == null) return false;
            foreach (MeshVersionLink link in Parents)
                if (link != null && string.Equals(link.MeshGuid, meshGuid, StringComparison.OrdinalIgnoreCase)
                    && (link.LocalId == 0 || localId == 0 || link.LocalId == localId))
                    return true;
            return false;
        }
    }
}
