using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// WHICH MESH IS THIS, as the project knows it: its file's GUID and its local id inside the
    /// file. An FBX holds several meshes in one file, so the GUID alone does not name a mesh.
    /// A mesh that is not saved (a working mesh, a mesh made in memory) has no identity.
    /// Lineages and version records join by identity, never by name (Docs/24, rule 8).
    /// </summary>
    internal static class MeshIdentity
    {
        /// <summary>The mesh's file GUID and local id; false for a mesh that is not saved in the project.</summary>
        internal static bool TryGet(Mesh mesh, out string guid, out long localId)
        {
            guid = null;
            localId = 0;
            if (mesh == null || !EditorUtility.IsPersistent(mesh)) return false;
            if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out guid, out localId) || string.IsNullOrEmpty(guid))
            {
                guid = null;
                localId = 0;
                return false;
            }
            return true;
        }

        /// <summary>
        /// The link a new version records to the mesh it was made from: the mesh's lineage and
        /// version when it is a recorded version of one, otherwise its file alone. Null for a mesh
        /// that is not saved.
        /// </summary>
        internal static MeshVersionLink LinkTo(Mesh mesh)
        {
            if (!TryGet(mesh, out string guid, out long localId)) return null;
            var link = new MeshVersionLink { MeshGuid = guid, LocalId = localId };
            MeshLineage lineage = MeshLineage.FindRecordOf(mesh, out MeshVersionRecord record);
            if (lineage != null && record != null)
            {
                link.LineageId = lineage.LineageId ?? "";
                link.Version = record.Version;
            }
            return link;
        }

        /// <summary>
        /// The mesh with this identity: the one with <paramref name="localId"/> in the file, or the file's first mesh when
        /// <paramref name="localId"/> is 0 (an old link). Null when the file or the mesh is gone.
        /// </summary>
        internal static Mesh Load(string guid, long localId)
        {
            if (string.IsNullOrEmpty(guid)) return null;
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(path)) return null;
            Mesh any = null;
            foreach (Object o in AssetDatabase.LoadAllAssetsAtPath(path))
            {
                if (!(o is Mesh m)) continue;
                any ??= m;
                if (localId == 0) return m;
                if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(m, out _, out long l) && l == localId) return m;
            }
            return localId == 0 ? any : null;
        }
    }
}
