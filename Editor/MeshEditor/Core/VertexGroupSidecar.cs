using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// The Mesh Editor's view of a mesh's vertex-group file (<see cref="VertexGroupAsset"/>): read
    /// into a <see cref="VertexGroupCollection"/>, folded onto the session's welded vertices.
    /// Keeps the collection-specific rules (loaded groups go to the front of the list, active index
    /// defaults to 0) in one place.
    ///
    /// Reading only. A session's groups are written with its next version, by the safe writer
    /// (<see cref="SafeMeshWriter"/>), into a group file of their own; no file is ever rewritten
    /// or deleted (Docs/24). A file that does not belong to the mesh is refused with the reason in
    /// the Console, and the session starts without its groups: never padded, never cut to fit.
    /// </summary>
    public static class VertexGroupSidecar
    {
        /// <summary>
        /// Load the groups of <paramref name="mesh"/> into <paramref name="collection"/>, one weight
        /// per welded vertex of <paramref name="weld"/> (the session's weld of that mesh). Each
        /// loaded group is inserted at index 0, so the file's order ends up reversed in the
        /// collection; this matches the behaviour users have always seen. Returns what was found.
        /// </summary>
        public static VertexGroupLoad Load(VertexGroupCollection collection, Mesh mesh, WeldMap weld)
        {
            if (collection == null || mesh == null || weld == null) return new VertexGroupLoad();

            VertexGroupLoad load = VertexGroupAsset.Read(mesh);
            if (load.Refused)
            {
                Debug.LogWarning($"[Mesh Editor] The vertex groups of '{mesh.name}' were not loaded: {load.Problem}. " +
                                 "The file was left as it is; relink it (Vertex Groups menu) if it belongs to this mesh.");
                return load;
            }
            if (load.Groups.Count == 0) return load;
            if (weld.OriginalToWelded.Length != mesh.vertexCount)
            {
                load.Problem = $"the session's weld covers {weld.OriginalToWelded.Length} vertices; the mesh has {mesh.vertexCount}";
                load.Groups.Clear();
                Debug.LogWarning($"[Mesh Editor] The vertex groups of '{mesh.name}' were not loaded: {load.Problem}.");
                return load;
            }

            List<VertexGroup> loaded = VertexGroupAsset.ToWelded(load.Groups, weld);
            VertexGroup painted = collection.ActiveGroup;
            foreach (VertexGroup group in loaded)
                collection.Groups.Insert(0, group);
            collection.ActiveIndex = painted != null ? collection.Groups.IndexOf(painted) : -1;
            return load;
        }

        /// <summary>
        /// As <see cref="Load(VertexGroupCollection, Mesh, WeldMap)"/> for a caller without the
        /// session's weld: the groups are folded onto the mesh's own weld by today's rule (0.1 ×
        /// the shortest edge), which is the weld a session on the mesh would build.
        /// <paramref name="weldedCount"/> is what the caller expected; when the mesh welds into
        /// another count (a sculpt put two vertices on one point) the groups keep the mesh's count,
        /// which the file's split vertices determine. Nothing is padded or cut to the caller's number.
        /// </summary>
        public static VertexGroupLoad Load(VertexGroupCollection collection, Mesh mesh, int weldedCount)
        {
            if (collection == null || mesh == null) return new VertexGroupLoad();
            WeldMap weld = VertexGroupAsset.LegacyWeld(mesh);
            if (weld.WeldedCount != weldedCount)
                Debug.Log($"[Mesh Editor] '{mesh.name}' welds into {weld.WeldedCount} vertices (not {weldedCount}); " +
                          "its vertex groups are loaded onto that weld.");
            return Load(collection, mesh, weld);
        }

        /// <summary>
        /// The groups of an orphaned file, for the relink tool, as a fresh collection. Writes
        /// nothing (<see cref="VertexGroupAsset.Relink"/>): the session's next save keeps them.
        /// </summary>
        public static bool Relink(VertexGroupAsset source, Mesh targetMesh, int weldedCount, out VertexGroupCollection result)
        {
            result = null;
            if (!VertexGroupAsset.Relink(source, targetMesh, weldedCount, out List<VertexGroup> groups))
                return false;

            result = new VertexGroupCollection();
            result.Groups.AddRange(groups);
            return true;
        }
    }
}
