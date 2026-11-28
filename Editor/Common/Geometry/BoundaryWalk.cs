using System;
using System.Collections.Generic;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE WHOLE BOUNDARY of an open edge (Docs/25's rules, 4.2, WB1): every open edge joined to it
    /// through shared points, repeated until none is left. What a second double-click on an open
    /// edge selects when its loop is already wholly selected (<see cref="LoopClick"/>, CK3).
    ///
    /// | Case | Result |
    /// |---|---|
    /// | A flat panel's border | The whole border, corners included (the loop stops at outer corners) |
    /// | Two rims touching at one point (a bowtie) | Both rims: it runs through any point |
    /// | A closed rim (a hem, a cuff, a hole) | The same rim again |
    /// | The clicked edge is not open | Nothing |
    ///
    /// Results are edge ids in the order they were reached, the clicked edge first.
    /// </summary>
    public static class BoundaryWalk
    {
        public static int[] Walk(PolygonMesh mesh, int edge)
        {
            if (mesh == null) throw new ArgumentNullException(nameof(mesh));
            mesh.CheckEdge(edge, nameof(edge));
            if (!mesh.IsOpenEdge(edge)) return Array.Empty<int>();

            var taken = new HashSet<int> { edge };
            var result = new List<int> { edge };
            for (int next = 0; next < result.Count; next++)
            {
                int current = result[next];
                for (int end = 0; end < 2; end++)
                {
                    int point = end == 0 ? mesh.EdgeA(current) : mesh.EdgeB(current);
                    for (int i = 0; i < mesh.PointEdgeCount(point); i++)
                    {
                        int other = mesh.PointEdge(point, i);
                        if (mesh.IsOpenEdge(other) && taken.Add(other)) result.Add(other);
                    }
                }
            }
            return result.ToArray();
        }
    }
}
