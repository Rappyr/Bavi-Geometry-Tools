using System.Collections.Generic;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// A Join as the topology entry point takes it (Docs/24, "Join"): which meshes of the session go
    /// into one new mesh, by owner id, the active one first (its bones, slots and shapes come first,
    /// its object is the one the new mesh's sits next to), and the new mesh's name.
    /// </summary>
    internal sealed class JoinTopologyRequest
    {
        public List<int> Inputs = new List<int>();
        public string Name;
    }
}
