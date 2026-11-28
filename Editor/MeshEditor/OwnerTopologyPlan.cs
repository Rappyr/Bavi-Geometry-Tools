using BaviGeometry.Common;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// One mesh's part of a topology operation (Docs/24): which mesh of the session, by its owner id,
    /// and the plan that says where each of its new vertices, triangles and slots comes from
    /// (<see cref="TopologyPlanner"/>). A mesh with no plan is not touched.
    /// </summary>
    internal sealed class OwnerTopologyPlan
    {
        public int OwnerId;
        public TopologyPlan Plan;

        public OwnerTopologyPlan(int ownerId, TopologyPlan plan)
        {
            OwnerId = ownerId;
            Plan = plan;
        }
    }
}
