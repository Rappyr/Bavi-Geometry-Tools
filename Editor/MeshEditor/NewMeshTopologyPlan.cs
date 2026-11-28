using BaviGeometry.Common;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// One mesh a topology operation makes (Docs/24, Separate and Copy Selection to New Mesh): the
    /// session mesh it is made from, by its owner id, the plan that says where each of its vertices,
    /// triangles and slots comes from in that mesh (<see cref="TopologyPlanner"/>), and the name its
    /// object and lineage take ("Shirt.001").
    /// </summary>
    internal sealed class NewMeshTopologyPlan
    {
        public int SourceOwnerId;
        public TopologyPlan Plan;
        public string Name;

        public NewMeshTopologyPlan(int sourceOwnerId, TopologyPlan plan, string name)
        {
            SourceOwnerId = sourceOwnerId;
            Plan = plan;
            Name = name;
        }
    }
}
