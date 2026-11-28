using System;

namespace BaviGeometry.SimpleTransfer
{
    /// <summary>
    /// Minimum-cost one-to-one assignment (Hungarian method, O(n²·m)). The piece vote uses it so
    /// that a group of look-alike pieces (belt loops, pleats) is matched as a whole instead of
    /// each piece grabbing the nearest copy.
    /// </summary>
    public static class OptimalAssignment
    {
        /// <summary>
        /// For each row, the column it gets, or -1 when there are more rows than columns and the
        /// row was left over. Every column goes to at most one row.
        /// </summary>
        public static int[] Solve(double[,] cost)
        {
            int rows = cost.GetLength(0), cols = cost.GetLength(1);
            if (rows == 0 || cols == 0)
            {
                var none = new int[rows];
                for (int i = 0; i < rows; i++) none[i] = -1;
                return none;
            }
            if (rows <= cols) return SolveWide(cost, rows, cols);

            var flipped = new double[cols, rows];
            for (int i = 0; i < rows; i++)
                for (int j = 0; j < cols; j++) flipped[j, i] = cost[i, j];
            int[] columnRow = SolveWide(flipped, cols, rows);
            var result = new int[rows];
            for (int i = 0; i < rows; i++) result[i] = -1;
            for (int j = 0; j < cols; j++) if (columnRow[j] >= 0) result[columnRow[j]] = j;
            return result;
        }

        // rows <= cols. Potentials version, 1-based internally.
        static int[] SolveWide(double[,] cost, int n, int m)
        {
            var u = new double[n + 1];
            var v = new double[m + 1];
            var p = new int[m + 1];
            var way = new int[m + 1];
            var minv = new double[m + 1];
            var used = new bool[m + 1];
            for (int i = 1; i <= n; i++)
            {
                p[0] = i;
                int j0 = 0;
                for (int j = 0; j <= m; j++) { minv[j] = double.PositiveInfinity; used[j] = false; }
                do
                {
                    used[j0] = true;
                    int i0 = p[j0], j1 = 0;
                    double delta = double.PositiveInfinity;
                    for (int j = 1; j <= m; j++)
                    {
                        if (used[j]) continue;
                        double current = cost[i0 - 1, j - 1] - u[i0] - v[j];
                        if (current < minv[j]) { minv[j] = current; way[j] = j0; }
                        if (minv[j] < delta) { delta = minv[j]; j1 = j; }
                    }
                    for (int j = 0; j <= m; j++)
                    {
                        if (used[j]) { u[p[j]] += delta; v[j] -= delta; }
                        else minv[j] -= delta;
                    }
                    j0 = j1;
                } while (p[j0] != 0);
                do
                {
                    int j1 = way[j0];
                    p[j0] = p[j1];
                    j0 = j1;
                } while (j0 != 0);
            }
            var result = new int[n];
            for (int i = 0; i < n; i++) result[i] = -1;
            for (int j = 1; j <= m; j++) if (p[j] != 0) result[p[j] - 1] = j - 1;
            return result;
        }
    }
}
