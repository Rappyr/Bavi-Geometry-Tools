using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// THE IN-MEMORY TOPOLOGY BASES AND WHO HOLDS THEM (Docs/24). A topology operation makes a new
    /// base for each mesh it changes; a mesh it does not change keeps its base, so the session it
    /// suspends and the session it starts hold the same base object. A base is destroyed when the
    /// last session holding it is disposed, never before: the suspended sessions on the topology
    /// stack, the running one, and the ones a budget drop or a save throws away all count.
    ///
    /// Only meshes the topology code made are kept here. An asset, or a mesh a caller made and
    /// handed to the session (a test's in-memory source), is never adopted, never destroyed.
    /// </summary>
    internal static class SessionMeshes
    {
        static readonly Dictionary<Mesh, int> _holders = new Dictionary<Mesh, int>();

        /// <summary>How many bases are alive (tests check that none is left behind).</summary>
        internal static int Count => _holders.Count;

        /// <summary>Take a mesh the topology code just made, with no holder yet.</summary>
        internal static void Adopt(Mesh mesh)
        {
            if (mesh != null && !_holders.ContainsKey(mesh)) _holders.Add(mesh, 0);
        }

        internal static bool IsHeld(Mesh mesh) => mesh != null && _holders.ContainsKey(mesh);

        internal static void Retain(Mesh mesh)
        {
            if (mesh != null && _holders.TryGetValue(mesh, out int count)) _holders[mesh] = count + 1;
        }

        /// <summary>One holder lets go; the last one destroys the mesh.</summary>
        internal static void Release(Mesh mesh)
        {
            if (mesh == null || !_holders.TryGetValue(mesh, out int count)) return;
            if (count > 1) { _holders[mesh] = count - 1; return; }
            _holders.Remove(mesh);
            Object.DestroyImmediate(mesh);
        }

        /// <summary>Destroy an adopted mesh nobody took (an operation that failed after making it).</summary>
        internal static void DropIfUnheld(Mesh mesh)
        {
            if (mesh == null || !_holders.TryGetValue(mesh, out int count) || count > 0) return;
            _holders.Remove(mesh);
            Object.DestroyImmediate(mesh);
        }
    }
}
