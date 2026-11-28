// geometry_solvers_api.cpp
// Exported C API of GeometrySolvers.dll, the native helper used by Bavi-Geometry (Unity).
// Everything here wraps geometry-central + Eigen. Every exported function is prefixed
// GeometrySolvers_ and is mirrored one-to-one by Native/GeometrySolversNative.cs on the C# side.
//
// Contents, in order:
//   1. Tufted mesh Laplacian (COO output)
//   2. Point-cloud heat solver (one-shot, and handle-based "factorize once, solve many")
//   3. Closest point on mesh (AABB BVH)
//   4. Constrained harmonic solver (handle-based)
//   5. Soft biharmonic solver (handle-based)
//   6. Ray-mesh occlusion (BVH + brute-force reference)
//   7. GeometrySolvers_Free, which releases every buffer this DLL hands out
//   8. GeometrySolvers_Version / GeometrySolvers_BuildStamp, so logs can name the exact DLL
//
// Adding a function: write it here with the GeometrySolvers_ prefix, mirror the signature in
// GeometrySolversNative.cs, rebuild with tools/build-native.ps1.


#include "geometrycentral/numerical/linear_algebra_utilities.h"
#include "geometrycentral/surface/edge_length_geometry.h"
#include "geometrycentral/surface/intrinsic_mollification.h"
#include "geometrycentral/surface/simple_polygon_mesh.h"
#include "geometrycentral/surface/surface_mesh.h"
#include "geometrycentral/surface/surface_mesh_factories.h"
#include "geometrycentral/surface/tufted_laplacian.h"
#include "geometrycentral/surface/vertex_position_geometry.h"

#include "geometrycentral/pointcloud/point_cloud.h"
#include "geometrycentral/pointcloud/point_position_geometry.h"
#include "geometrycentral/pointcloud/point_cloud_heat_solver.h"

#include "Eigen/Dense"
#include "Eigen/Sparse"
#include "Eigen/SparseCholesky"

#include <cstring>
#include <limits>
#include <memory>
#include <numeric>
#include <tuple>
#include <vector>
#include <algorithm>

using namespace geometrycentral;
using namespace geometrycentral::surface;

// ============================================================================
// Internal helpers
// ============================================================================

// The Laplacian path (reindexForUnreferenced and GeometrySolvers_MeshLaplacian) is adapted from
// robust-laplacians-py's buildMeshLaplacian, Copyright (c) 2020 Nicholas Sharp, MIT License
// (https://github.com/nmwsharp/robust-laplacians-py); see THIRD-PARTY-NOTICES.md.
// Parameters for unreferenced vertices (matching robust-laplacians-py behavior)
static const double LAPLACIAN_REPLACE_VAL = 1.0;
static const double MASS_REPLACE_VAL = -1e-3;

// Extract COO triplets from an Eigen sparse matrix.
// Allocates output arrays that must be freed via GeometrySolvers_Free.
static void extractCOO(const SparseMatrix<double>& mat,
                       int** outRows, int** outCols, double** outVals, int* outNnz) {
    int nnz = static_cast<int>(mat.nonZeros());
    *outNnz = nnz;

    int* rows = new int[nnz];
    int* cols = new int[nnz];
    double* vals = new double[nnz];

    int idx = 0;
    for (int k = 0; k < mat.outerSize(); ++k) {
        for (SparseMatrix<double>::InnerIterator it(mat, k); it; ++it) {
            rows[idx] = static_cast<int>(it.row());
            cols[idx] = static_cast<int>(it.col());
            vals[idx] = it.value();
            idx++;
        }
    }

    *outRows = rows;
    *outCols = cols;
    *outVals = vals;
}

// Re-index matrices to account for unreferenced vertices that were stripped.
// For any unreferenced verts, creates an identity row/col in L and small positive diagonal in M.
static void reindexForUnreferenced(SparseMatrix<double>& L, SparseMatrix<double>& M,
                                   const std::vector<size_t>& oldToNewMap,
                                   size_t nOrigVerts, size_t nUsedVerts) {
    bool anyUnreferenced = false;
    for (const size_t& ind : oldToNewMap) {
        if (ind == INVALID_IND) { anyUnreferenced = true; break; }
    }
    if (!anyUnreferenced) return;

    // Invert the map
    std::vector<size_t> newToOldMap(nUsedVerts);
    for (size_t iOld = 0; iOld < oldToNewMap.size(); iOld++) {
        if (oldToNewMap[iOld] != INVALID_IND) {
            newToOldMap[oldToNewMap[iOld]] = iOld;
        }
    }
    size_t N = oldToNewMap.size();

    { // Update the Laplacian
        std::vector<Eigen::Triplet<double>> triplets;
        for (int k = 0; k < L.outerSize(); k++) {
            for (SparseMatrix<double>::InnerIterator it(L, k); it; ++it) {
                triplets.emplace_back(
                    static_cast<int>(newToOldMap[it.row()]),
                    static_cast<int>(newToOldMap[it.col()]),
                    it.value());
            }
        }
        for (size_t iOld = 0; iOld < oldToNewMap.size(); iOld++) {
            if (oldToNewMap[iOld] == INVALID_IND) {
                triplets.emplace_back(static_cast<int>(iOld), static_cast<int>(iOld), LAPLACIAN_REPLACE_VAL);
            }
        }
        L = SparseMatrix<double>(N, N);
        L.setFromTriplets(triplets.begin(), triplets.end());
    }

    { // Update the mass matrix
        std::vector<Eigen::Triplet<double>> triplets;
        double smallestVal = std::numeric_limits<double>::infinity();
        for (int k = 0; k < M.outerSize(); k++) {
            for (SparseMatrix<double>::InnerIterator it(M, k); it; ++it) {
                triplets.emplace_back(
                    static_cast<int>(newToOldMap[it.row()]),
                    static_cast<int>(newToOldMap[it.col()]),
                    it.value());
                smallestVal = std::fmin(smallestVal, std::abs(it.value()));
            }
        }
        double newMassVal = MASS_REPLACE_VAL < 0 ? -MASS_REPLACE_VAL * smallestVal : MASS_REPLACE_VAL;
        for (size_t iOld = 0; iOld < oldToNewMap.size(); iOld++) {
            if (oldToNewMap[iOld] == INVALID_IND) {
                triplets.emplace_back(static_cast<int>(iOld), static_cast<int>(iOld), newMassVal);
            }
        }
        M = SparseMatrix<double>(N, N);
        M.setFromTriplets(triplets.begin(), triplets.end());
    }
}

// ============================================================================
// Exported C API
// ============================================================================

#ifdef _WIN32
#define EXPORT extern "C" __declspec(dllexport)
#else
#define EXPORT extern "C" __attribute__((visibility("default")))
#endif

// Build the robust Laplacian for a triangle mesh.
// Input:
//   verts     - flat array of vertex positions [x0,y0,z0, x1,y1,z1, ...], length = nVerts*3
//   nVerts    - number of vertices
//   faces     - flat array of triangle indices [i0,j0,k0, i1,j1,k1, ...], length = nFaces*3
//   nFaces    - number of triangles
//   mollifyFactor - mollification parameter (1e-5 recommended, 0 to disable)
// Output (caller must free via GeometrySolvers_Free):
//   outRowsL, outColsL, outValsL, outNnzL  - COO triplets for Laplacian L
//   outRowsM, outColsM, outValsM, outNnzM  - COO triplets for mass matrix M
//   outN - matrix dimension (NxN)
// Returns 0 on success, non-zero on error.
EXPORT int GeometrySolvers_MeshLaplacian(
    const double* verts, int nVerts,
    const int* faces, int nFaces,
    double mollifyFactor,
    int** outRowsL, int** outColsL, double** outValsL, int* outNnzL,
    int** outRowsM, int** outColsM, double** outValsM, int* outNnzM,
    int* outN)
{
    try {
        // Build SimplePolygonMesh from raw arrays
        SimplePolygonMesh simpleMesh;
        simpleMesh.vertexCoordinates.resize(nVerts);
        for (int i = 0; i < nVerts; i++) {
            simpleMesh.vertexCoordinates[i] = Vector3{verts[i * 3], verts[i * 3 + 1], verts[i * 3 + 2]};
        }
        simpleMesh.polygons.resize(nFaces);
        for (int i = 0; i < nFaces; i++) {
            simpleMesh.polygons[i] = {
                static_cast<size_t>(faces[i * 3]),
                static_cast<size_t>(faces[i * 3 + 1]),
                static_cast<size_t>(faces[i * 3 + 2])};
        }

        // Strip unused vertices
        std::vector<size_t> oldToNewMap = simpleMesh.stripUnusedVertices();

        // Build surface mesh (general SurfaceMesh, not ManifoldSurfaceMesh — handles non-manifold)
        std::unique_ptr<SurfaceMesh> mesh;
        std::unique_ptr<VertexPositionGeometry> geometry;
        std::tie(mesh, geometry) = makeSurfaceMeshAndGeometry(simpleMesh.polygons, simpleMesh.vertexCoordinates);

        // Build tufted Laplacian
        SparseMatrix<double> L, M;
        std::tie(L, M) = buildTuftedLaplacian(*mesh, *geometry, mollifyFactor);

        // Re-index for any unreferenced vertices
        reindexForUnreferenced(L, M, oldToNewMap, nVerts, simpleMesh.nVertices());

        *outN = static_cast<int>(L.rows());

        // Extract COO
        extractCOO(L, outRowsL, outColsL, outValsL, outNnzL);
        extractCOO(M, outRowsM, outColsM, outValsM, outNnzM);

        return 0;
    } catch (...) {
        return -1;
    }
}






// Extend scalar channels from source points to all points using PointCloudHeatSolver.
// Uses geometry-central's production PointCloudHeatSolver which internally builds
// a tufted cover and uses the heat method for scalar extension.
// Input:
//   points       - flat [x0,y0,z0, ...], length = nPoints*3  (merged source+target positions)
//   nPoints      - total number of points
//   srcIndices   - indices into points[] that have known values, length = nSources
//   srcValues    - flat double[nSources * nChannels], row-major (srcValues[i*nCh + ch])
//   nSources     - number of source points with known values
//   nChannels    - number of scalar channels to extend
//   nNeighbors   - KNN neighborhood size for point cloud construction (30 recommended)
//   tCoef        - time coefficient for heat solver (1.0 recommended)
// Output (caller must free via GeometrySolvers_Free):
//   outResult    - flat double[nPoints * nChannels], column-major (outResult[ch*nPoints + pt])
EXPORT int GeometrySolvers_PointCloudExtendScalars(
    const double* points, int nPoints,
    const int* srcIndices, const double* srcValues,
    int nSources, int nChannels,
    int nNeighbors, double tCoef,
    double** outResult)
{
    using namespace geometrycentral::pointcloud;
    try {
        // Build point cloud and geometry
        PointCloud cloud(static_cast<size_t>(nPoints));
        PointData<Vector3> positions(cloud);
        for (int i = 0; i < nPoints; i++) {
            positions[cloud.point(i)] = Vector3{points[i*3], points[i*3+1], points[i*3+2]};
        }
        PointPositionGeometry geom(cloud, positions);
        geom.kNeighborSize = static_cast<unsigned int>(nNeighbors);

        // Create the heat solver
        PointCloudHeatSolver solver(cloud, geom, tCoef);

        // Allocate output: column-major [nChannels * nPoints]
        double* result = new double[nPoints * nChannels]();

        // Extend each channel independently
        for (int ch = 0; ch < nChannels; ch++) {
            // Build source list for this channel
            std::vector<std::tuple<Point, double>> sources;
            sources.reserve(nSources);
            for (int i = 0; i < nSources; i++) {
                Point p = cloud.point(static_cast<size_t>(srcIndices[i]));
                double val = srcValues[i * nChannels + ch];
                sources.emplace_back(p, val);
            }

            // Solve
            PointData<double> extended = solver.extendScalars(sources);

            // Copy to output (column-major)
            for (int pt = 0; pt < nPoints; pt++) {
                result[ch * nPoints + pt] = extended[cloud.point(pt)];
            }
        }

        *outResult = result;
        return 0;
    } catch (...) {
        return -1;
    }
}

// ============================================================================
// PointCloudHeatSolver — handle-based reuse
// ============================================================================
//
// Same algorithm as GeometrySolvers_PointCloudExtendScalars, but factorize the
// PointCloudHeatSolver once per point cloud and back-substitute per shape.
// Eliminates the dominant O(N log N) tufted-cover + Laplacian factorization
// cost when many shapes are extended over the same merged source/target cloud
// (BlendShape transfer's heat path).

struct PointCloudHeatSolverData {
    std::unique_ptr<geometrycentral::pointcloud::PointCloud>             cloud;
    std::unique_ptr<geometrycentral::pointcloud::PointPositionGeometry>  geom;
    std::unique_ptr<geometrycentral::pointcloud::PointCloudHeatSolver>   solver;
    int nPoints;
    bool valid;
};

// Build (and factorize) a PointCloudHeatSolver bound to the given point cloud.
// Returns an opaque handle; free via GeometrySolvers_FreePointCloudHeatSolver.
EXPORT void* GeometrySolvers_CreatePointCloudHeatSolver(
    const double* points, int nPoints,
    int nNeighbors, double tCoef)
{
    using namespace geometrycentral::pointcloud;
    try {
        auto* data = new PointCloudHeatSolverData();
        try {
            data->nPoints = nPoints;
            data->valid   = false;

            data->cloud.reset(new PointCloud(static_cast<size_t>(nPoints)));
            PointData<Vector3> positions(*data->cloud);
            for (int i = 0; i < nPoints; i++) {
                positions[data->cloud->point(i)] =
                    Vector3{points[i*3], points[i*3+1], points[i*3+2]};
            }

            data->geom.reset(new PointPositionGeometry(*data->cloud, positions));
            data->geom->kNeighborSize = static_cast<unsigned int>(nNeighbors);

            // Constructing the solver triggers tufted cover build + factorization.
            data->solver.reset(new PointCloudHeatSolver(*data->cloud, *data->geom, tCoef));

            data->valid = true;
            return data;
        } catch (...) {
            delete data;
            return nullptr;
        }
    } catch (...) {
        return nullptr;
    }
}

// Solve scalar extension against an already-factorized solver handle.
// Layout matches GeometrySolvers_PointCloudExtendScalars:
//   srcValues  : row-major double[nSources * nChannels]   (srcValues[i*nCh+ch])
//   *outResult : column-major double[nPoints  * nChannels] (caller frees via GeometrySolvers_Free)
EXPORT int GeometrySolvers_SolvePointCloudExtendScalars(
    void* solverHandle,
    const int* srcIndices, const double* srcValues,
    int nSources, int nChannels,
    double** outResult)
{
    using namespace geometrycentral::pointcloud;
    try {
        auto* data = static_cast<PointCloudHeatSolverData*>(solverHandle);
        if (!data || !data->valid || !data->solver) return -1;

        int nPoints = data->nPoints;
        double* result = new double[nPoints * nChannels]();

        for (int ch = 0; ch < nChannels; ch++) {
            std::vector<std::tuple<Point, double>> sources;
            sources.reserve(nSources);
            for (int i = 0; i < nSources; i++) {
                Point p = data->cloud->point(static_cast<size_t>(srcIndices[i]));
                double val = srcValues[i * nChannels + ch];
                sources.emplace_back(p, val);
            }

            PointData<double> extended = data->solver->extendScalars(sources);

            for (int pt = 0; pt < nPoints; pt++) {
                result[ch * nPoints + pt] = extended[data->cloud->point(pt)];
            }
        }

        *outResult = result;
        return 0;
    } catch (...) {
        return -1;
    }
}

// Free a point-cloud heat-solver handle.
EXPORT void GeometrySolvers_FreePointCloudHeatSolver(void* solverHandle) {
    delete static_cast<PointCloudHeatSolverData*>(solverHandle);
}

// ============================================================================
// AABB BVH for closest-point-on-mesh queries
// ============================================================================

namespace {

struct AABB {
    Eigen::Vector3d lo, hi;
    AABB()
        : lo(Eigen::Vector3d::Constant( std::numeric_limits<double>::infinity())),
          hi(Eigen::Vector3d::Constant(-std::numeric_limits<double>::infinity())) {}
    void expand(const Eigen::Vector3d& p) { lo = lo.cwiseMin(p); hi = hi.cwiseMax(p); }
    void expand(const AABB& o) { lo = lo.cwiseMin(o.lo); hi = hi.cwiseMax(o.hi); }
    double sqDistTo(const Eigen::Vector3d& p) const {
        double d2 = 0;
        for (int i = 0; i < 3; i++) {
            if (p[i] < lo[i])      d2 += (lo[i] - p[i]) * (lo[i] - p[i]);
            else if (p[i] > hi[i]) d2 += (p[i] - hi[i]) * (p[i] - hi[i]);
        }
        return d2;
    }
};

// Closest point on triangle ABC to point P (Ericson, Real-Time Collision Detection)
// Returns (closest_point, barycentric_coords_uvw)
static std::pair<Eigen::Vector3d, Eigen::Vector3d>
closestPointOnTri(const Eigen::Vector3d& p,
                  const Eigen::Vector3d& a,
                  const Eigen::Vector3d& b,
                  const Eigen::Vector3d& c)
{
    Eigen::Vector3d ab = b - a, ac = c - a, ap = p - a;
    double d1 = ab.dot(ap), d2 = ac.dot(ap);
    if (d1 <= 0 && d2 <= 0) return {a, {1, 0, 0}};

    Eigen::Vector3d bp = p - b;
    double d3 = ab.dot(bp), d4 = ac.dot(bp);
    if (d3 >= 0 && d4 <= d3) return {b, {0, 1, 0}};

    double vc = d1 * d4 - d3 * d2;
    if (vc <= 0 && d1 >= 0 && d3 <= 0) {
        double v = d1 / (d1 - d3);
        return {a + v * ab, {1 - v, v, 0}};
    }

    Eigen::Vector3d cp_ = p - c;
    double d5 = ab.dot(cp_), d6 = ac.dot(cp_);
    if (d6 >= 0 && d5 <= d6) return {c, {0, 0, 1}};

    double vb = d5 * d2 - d1 * d6;
    if (vb <= 0 && d2 >= 0 && d6 <= 0) {
        double w = d2 / (d2 - d6);
        return {a + w * ac, {1 - w, 0, w}};
    }

    double va = d3 * d6 - d5 * d4;
    if (va <= 0 && (d4 - d3) >= 0 && (d5 - d6) >= 0) {
        double w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
        return {b + w * (c - b), {0, 1 - w, w}};
    }

    double denom = 1.0 / (va + vb + vc);
    double v = vb * denom, w = vc * denom;
    return {a + v * ab + w * ac, {1 - v - w, v, w}};
}

struct BVHNode {
    AABB box;
    int left, right;       // child indices (-1 for leaves)
    int triStart, triCount; // leaf triangle range in sorted index array
};

// Forward declarations for helpers defined later in this TU.
static bool rayTriIntersect(const Eigen::Vector3d& origin, const Eigen::Vector3d& dir,
                            const Eigen::Vector3d& v0, const Eigen::Vector3d& v1,
                            const Eigen::Vector3d& v2, double maxT, double& outT);
static bool rayAABBTest(const AABB& box, const Eigen::Vector3d& origin,
                        const Eigen::Vector3d& invDir, double maxT);

class TriangleBVH {
public:
    TriangleBVH(const double* verts, int nVerts, const int* faces, int nFaces)
        : verts_(verts), faces_(faces), nFaces_(nFaces)
    {
        triIdx_.resize(nFaces);
        std::iota(triIdx_.begin(), triIdx_.end(), 0);
        triCen_.resize(nFaces);
        triBox_.resize(nFaces);
        for (int i = 0; i < nFaces; i++) {
            Eigen::Vector3d a = vtx(faces[i*3+0]), b = vtx(faces[i*3+1]), c = vtx(faces[i*3+2]);
            triCen_[i] = (a + b + c) / 3.0;
            triBox_[i].expand(a); triBox_[i].expand(b); triBox_[i].expand(c);
        }
        nodes_.reserve(4 * nFaces + 1);
        build(0, nFaces);
    }

    void query(const Eigen::Vector3d& p, int& bestFace, double& bestD2,
               Eigen::Vector3d& bestPt, Eigen::Vector3d& bestBary) const {
        bestD2 = std::numeric_limits<double>::infinity();
        bestFace = -1;
        recurse(0, p, bestFace, bestD2, bestPt, bestBary);
    }

    // Iterative stack-based any-hit ray traversal.
    // Returns true if any triangle is hit at t in (epsilon, maxT).
    bool any_hit(const Eigen::Vector3d& origin, const Eigen::Vector3d& dir,
                 double maxT) const {
        if (nodes_.empty()) return false;
        // Precompute reciprocal direction; replace zeros with large finite value
        // so the slab test handles axis-aligned rays without producing NaN.
        Eigen::Vector3d invDir;
        for (int d = 0; d < 3; d++) {
            double dd = dir[d];
            invDir[d] = (std::abs(dd) > 1e-30) ? (1.0 / dd)
                                               : ((dd >= 0) ? 1e30 : -1e30);
        }

        // Small fixed-size stack — BVH depth is O(log F); 64 covers ~10^19 tris.
        int stack[64];
        int sp = 0;
        stack[sp++] = 0;

        while (sp > 0) {
            int ni = stack[--sp];
            const BVHNode& nd = nodes_[ni];
            if (!rayAABBTest(nd.box, origin, invDir, maxT)) continue;

            if (nd.left == -1) {
                // Leaf
                for (int i = nd.triStart; i < nd.triStart + nd.triCount; i++) {
                    int ti = triIdx_[i];
                    Eigen::Vector3d v0 = vtx(faces_[ti*3+0]);
                    Eigen::Vector3d v1 = vtx(faces_[ti*3+1]);
                    Eigen::Vector3d v2 = vtx(faces_[ti*3+2]);
                    double t;
                    if (rayTriIntersect(origin, dir, v0, v1, v2, maxT, t))
                        return true;
                }
            } else {
                if (sp + 2 <= (int)(sizeof(stack) / sizeof(stack[0]))) {
                    stack[sp++] = nd.left;
                    stack[sp++] = nd.right;
                }
            }
        }
        return false;
    }

private:
    Eigen::Vector3d vtx(int i) const {
        return Eigen::Vector3d(verts_[i*3], verts_[i*3+1], verts_[i*3+2]);
    }

    int build(int start, int count) {
        int idx = static_cast<int>(nodes_.size());
        nodes_.push_back({});
        AABB box;
        for (int i = start; i < start + count; i++) box.expand(triBox_[triIdx_[i]]);
        nodes_[idx].box = box;

        if (count <= 4) {
            nodes_[idx].triStart = start;
            nodes_[idx].triCount = count;
            nodes_[idx].left = nodes_[idx].right = -1;
            return idx;
        }

        // Split along longest axis of centroid range
        AABB cenBox;
        for (int i = start; i < start + count; i++) cenBox.expand(triCen_[triIdx_[i]]);
        Eigen::Vector3d ext = cenBox.hi - cenBox.lo;
        int axis = 0;
        if (ext[1] > ext[axis]) axis = 1;
        if (ext[2] > ext[axis]) axis = 2;

        int mid = start + count / 2;
        std::nth_element(
            triIdx_.begin() + start, triIdx_.begin() + mid, triIdx_.begin() + start + count,
            [&](int a, int b) { return triCen_[a][axis] < triCen_[b][axis]; });

        nodes_[idx].triStart = -1;
        nodes_[idx].triCount = 0;
        int L = build(start, mid - start);
        int R = build(mid, start + count - mid);
        nodes_[idx].left = L;
        nodes_[idx].right = R;
        return idx;
    }

    void recurse(int ni, const Eigen::Vector3d& p, int& bestFace, double& bestD2,
                 Eigen::Vector3d& bestPt, Eigen::Vector3d& bestBary) const {
        const BVHNode& nd = nodes_[ni];
        if (nd.box.sqDistTo(p) >= bestD2) return;
        if (nd.left == -1) {
            for (int i = nd.triStart; i < nd.triStart + nd.triCount; i++) {
                int ti = triIdx_[i];
                auto [cp, bary] = closestPointOnTri(
                    p, vtx(faces_[ti*3+0]), vtx(faces_[ti*3+1]), vtx(faces_[ti*3+2]));
                double d2 = (p - cp).squaredNorm();
                if (d2 < bestD2) { bestD2 = d2; bestFace = ti; bestPt = cp; bestBary = bary; }
            }
            return;
        }
        double dL = nodes_[nd.left].box.sqDistTo(p);
        double dR = nodes_[nd.right].box.sqDistTo(p);
        int first = nd.left, second = nd.right;
        if (dR < dL) std::swap(first, second);
        recurse(first, p, bestFace, bestD2, bestPt, bestBary);
        recurse(second, p, bestFace, bestD2, bestPt, bestBary);
    }

    const double* verts_;
    const int* faces_;
    int nFaces_;
    std::vector<int> triIdx_;
    std::vector<Eigen::Vector3d> triCen_;
    std::vector<AABB> triBox_;
    std::vector<BVHNode> nodes_;
};

} // anonymous namespace

// For each query point, find the closest point on a triangle mesh.
// Output arrays are allocated by this function; free via GeometrySolvers_Free.
//   outSqrDist  - double[numQueries]
//   outFaceIdx  - int[numQueries]
//   outBary     - double[numQueries*3]  (u,v,w per query)
EXPORT int GeometrySolvers_ClosestPointOnMesh(
    const double* queryPoints, int numQueries,
    const double* meshVerts, int numMeshVerts,
    const int* meshFaces, int numFaces,
    double** outSqrDist, int** outFaceIdx, double** outBary)
{
    try {
        if (!queryPoints || !meshVerts || !meshFaces || numQueries <= 0 || numFaces <= 0)
            return -1;

        TriangleBVH bvh(meshVerts, numMeshVerts, meshFaces, numFaces);

        double* sqrDist = new double[numQueries];
        int* faceIdx    = new int[numQueries];
        double* bary    = new double[numQueries * 3];

        for (int i = 0; i < numQueries; i++) {
            Eigen::Vector3d q(queryPoints[i*3], queryPoints[i*3+1], queryPoints[i*3+2]);
            Eigen::Vector3d bestPt, bestBary;
            int bestFace;
            double bestD2;
            bvh.query(q, bestFace, bestD2, bestPt, bestBary);
            sqrDist[i] = bestD2;
            faceIdx[i] = bestFace;
            bary[i*3+0] = bestBary[0];
            bary[i*3+1] = bestBary[1];
            bary[i*3+2] = bestBary[2];
        }

        *outSqrDist = sqrDist;
        *outFaceIdx = faceIdx;
        *outBary    = bary;
        return 0;
    } catch (...) {
        return -1;
    }
}

// ============================================================================
// Constrained Harmonic Solver (handle-based: factorize once, solve many)
// ============================================================================

struct HarmonicSolverData {
    Eigen::SimplicialLDLT<SparseMatrix<double>> factorization;
    SparseMatrix<double> L_uk;          // unknown-known submatrix for RHS
    std::vector<int> unknownIndices;    // full-matrix indices of unknown verts
    std::vector<int> knownIndices;      // full-matrix indices of known verts
    int N;
    int numKnown;
    int numUnknown;
    bool valid;
};

// Create a pre-factored harmonic solver.
// L is provided as COO triplets (same format as GeometrySolvers_MeshLaplacian output).
// knownIndices are the vertices with known values (constraints).
// Returns an opaque handle; free via GeometrySolvers_FreeHarmonicSolver.
EXPORT void* GeometrySolvers_CreateHarmonicSolver(
    const int* rowsL, const int* colsL, const double* valsL, int nnzL, int N,
    const int* knownIndices, int numKnown)
{
    try {
        auto* solver = new HarmonicSolverData();
        try {
        solver->N = N;
        solver->numKnown = numKnown;
        solver->valid = false;

        // Build full→sub index maps
        std::vector<int> fullToKnown(N, -1);
        std::vector<int> fullToUnknown(N, -1);
        solver->knownIndices.assign(knownIndices, knownIndices + numKnown);

        for (int i = 0; i < numKnown; i++)
            fullToKnown[knownIndices[i]] = i;

        int numUnknown = 0;
        for (int i = 0; i < N; i++) {
            if (fullToKnown[i] == -1) {
                solver->unknownIndices.push_back(i);
                fullToUnknown[i] = numUnknown++;
            }
        }
        solver->numUnknown = numUnknown;

        if (numUnknown == 0) { solver->valid = true; return solver; }

        // Extract L_uu and L_uk submatrices from COO triplets
        std::vector<Eigen::Triplet<double>> tripletsUU, tripletsUK;
        for (int t = 0; t < nnzL; t++) {
            int r = rowsL[t], c = colsL[t];
            double v = valsL[t];
            int ru = fullToUnknown[r], cu = fullToUnknown[c];
            int ck = fullToKnown[c];

            if (ru >= 0 && cu >= 0) tripletsUU.emplace_back(ru, cu, v);
            if (ru >= 0 && ck >= 0) tripletsUK.emplace_back(ru, ck, v);
        }

        SparseMatrix<double> L_uu(numUnknown, numUnknown);
        L_uu.setFromTriplets(tripletsUU.begin(), tripletsUU.end());

        solver->L_uk.resize(numUnknown, numKnown);
        solver->L_uk.setFromTriplets(tripletsUK.begin(), tripletsUK.end());

        // Tikhonov regularization for numerical stability
        for (int i = 0; i < numUnknown; i++)
            L_uu.coeffRef(i, i) += 1e-8;

        solver->factorization.compute(L_uu);
        solver->valid = (solver->factorization.info() == Eigen::Success);

        return solver;
        } catch (...) {
            delete solver;
            return nullptr;
        }
    } catch (...) {
        return nullptr;
    }
}

// Solve the constrained harmonic system using a pre-factored solver.
// knownX/Y/Z are the known displacement values (length = numKnown from creation).
// outX/Y/Z are the full solution (length = N); free each via GeometrySolvers_Free.
EXPORT int GeometrySolvers_SolveHarmonic(
    void* solverHandle,
    const double* knownX, const double* knownY, const double* knownZ,
    double** outX, double** outY, double** outZ)
{
    try {
        auto* solver = static_cast<HarmonicSolverData*>(solverHandle);
        if (!solver || !solver->valid) return -1;

        int N = solver->N;
        int nK = solver->numKnown;
        int nU = solver->numUnknown;

        double* rx = new double[N]();
        double* ry = new double[N]();
        double* rz = new double[N]();

        // Stamp known values
        for (int i = 0; i < nK; i++) {
            int vi = solver->knownIndices[i];
            rx[vi] = knownX[i];
            ry[vi] = knownY[i];
            rz[vi] = knownZ[i];
        }

        if (nU > 0) {
            // Solve L_uu * x_u = -L_uk * x_k for each axis
            const double* knownAxes[3] = { knownX, knownY, knownZ };
            double* outAxes[3] = { rx, ry, rz };

            for (int ax = 0; ax < 3; ax++) {
                Eigen::Map<const Eigen::VectorXd> xk(knownAxes[ax], nK);
                Eigen::VectorXd rhs = -(solver->L_uk) * xk;
                Eigen::VectorXd xu = solver->factorization.solve(rhs);
                if (solver->factorization.info() != Eigen::Success) {
                    delete[] rx; delete[] ry; delete[] rz;
                    return -2;
                }
                for (int i = 0; i < nU; i++)
                    outAxes[ax][solver->unknownIndices[i]] = xu[i];
            }
        }

        *outX = rx;
        *outY = ry;
        *outZ = rz;
        return 0;
    } catch (...) {
        return -1;
    }
}

// Free a harmonic solver handle.
EXPORT void GeometrySolvers_FreeHarmonicSolver(void* solverHandle) {
    delete static_cast<HarmonicSolverData*>(solverHandle);
}

// ============================================================================
// Soft-Constraint Biharmonic Solver (L² + Λ)
// ============================================================================
//
// Solves:  min_x  x^T L² x  +  Σ λ_i ||x_i - p_i||²
// Normal equations:  (L² + Λ + εI) x = Λ p
// where Λ = diag(λ₁,...,λₙ) are per-vertex confidence weights.
// Factorize once per target, back-substitute per shape.

struct SoftBiharmonicSolverData {
    Eigen::SimplicialLDLT<SparseMatrix<double>> factorization;
    std::vector<double> lambdas;
    int N;
    bool valid;
};

// Create a pre-factored soft biharmonic solver.
// L is provided as COO triplets. lambdas is a per-vertex confidence weight array of length N.
// Returns an opaque handle; free via GeometrySolvers_FreeSoftBiharmonicSolver.
EXPORT void* GeometrySolvers_CreateSoftBiharmonicSolver(
    const int* rowsL, const int* colsL, const double* valsL, int nnzL, int N,
    const double* lambdas)
{
    try {
        auto* data = new SoftBiharmonicSolverData();
        try {
        data->N = N;
        data->valid = false;
        data->lambdas.assign(lambdas, lambdas + N);

        // Rebuild L from COO
        std::vector<Eigen::Triplet<double>> tripletsL;
        tripletsL.reserve(nnzL);
        for (int i = 0; i < nnzL; i++)
            tripletsL.emplace_back(rowsL[i], colsL[i], valsL[i]);

        SparseMatrix<double> L(N, N);
        L.setFromTriplets(tripletsL.begin(), tripletsL.end());

        // L² = L * L (biharmonic energy — thin-plate, C¹ smooth)
        SparseMatrix<double> L2 = L * L;

        // Auto-scale λ_max so anchored vertices actually pin relative to mesh scale.
        // λ_max = α · trace(L²) / N, with α = 100.
        double traceL2 = 0.0;
        for (int i = 0; i < N; i++)
            traceL2 += L2.coeff(i, i);
        double lambdaScale = (N > 0 && traceL2 > 1e-12)
            ? 100.0 * traceL2 / N
            : 1.0;

        // Build diagonal Λ with scaled lambdas
        std::vector<Eigen::Triplet<double>> lambdaTrips;
        lambdaTrips.reserve(N);
        for (int i = 0; i < N; i++) {
            double scaledLambda = lambdas[i] * lambdaScale;
            data->lambdas[i] = scaledLambda;
            lambdaTrips.emplace_back(i, i, scaledLambda);
        }

        SparseMatrix<double> Lambda(N, N);
        Lambda.setFromTriplets(lambdaTrips.begin(), lambdaTrips.end());

        // System: A = L² + Λ + εI  (Tikhonov for regularity)
        SparseMatrix<double> reg(N, N);
        reg.setIdentity();
        reg *= 1e-8;

        SparseMatrix<double> A = L2 + Lambda + reg;
        A.makeCompressed();

        data->factorization.compute(A);
        if (data->factorization.info() != Eigen::Success) {
            delete data;
            return nullptr;
        }

        data->valid = true;
        return data;
        } catch (...) {
            delete data;
            return nullptr;
        }
    } catch (...) {
        return nullptr;
    }
}

// Solve the soft biharmonic system: (L² + Λ)x = Λp for each axis.
// projX/Y/Z are the projected displacements for ALL N vertices.
// outX/Y/Z are the full solution (length = N); free each via GeometrySolvers_Free.
EXPORT int GeometrySolvers_SolveSoftBiharmonic(
    void* solverHandle,
    const double* projX, const double* projY, const double* projZ,
    double** outX, double** outY, double** outZ)
{
    try {
        auto* data = static_cast<SoftBiharmonicSolverData*>(solverHandle);
        if (!data || !data->valid) return -1;

        int N = data->N;

        double* rx = new double[N];
        double* ry = new double[N];
        double* rz = new double[N];

        const double* projAxes[3] = { projX, projY, projZ };
        double* outAxes[3] = { rx, ry, rz };

        for (int ax = 0; ax < 3; ax++) {
            // RHS = Λ * p
            Eigen::VectorXd rhs(N);
            for (int i = 0; i < N; i++)
                rhs(i) = data->lambdas[i] * projAxes[ax][i];

            Eigen::VectorXd x = data->factorization.solve(rhs);
            if (data->factorization.info() != Eigen::Success) {
                delete[] rx; delete[] ry; delete[] rz;
                return -2;
            }

            std::memcpy(outAxes[ax], x.data(), N * sizeof(double));
        }

        *outX = rx;
        *outY = ry;
        *outZ = rz;
        return 0;
    } catch (...) {
        return -1;
    }
}

// Free a soft biharmonic solver handle.
EXPORT void GeometrySolvers_FreeSoftBiharmonicSolver(void* solverHandle) {
    delete static_cast<SoftBiharmonicSolverData*>(solverHandle);
}

// ============================================================================
// Ray-Mesh Occlusion (visibility filtering)
// ============================================================================
//
// For each (origin, closest_point) pair, cast a ray from origin toward closest_point
// through the source mesh. If any triangle is hit closer than tolerance × distance,
// the projection is occluded.

namespace {

// Möller-Trumbore ray-triangle intersection
static bool rayTriIntersect(const Eigen::Vector3d& origin, const Eigen::Vector3d& dir,
                            const Eigen::Vector3d& v0, const Eigen::Vector3d& v1,
                            const Eigen::Vector3d& v2, double maxT, double& outT)
{
    Eigen::Vector3d e1 = v1 - v0, e2 = v2 - v0;
    Eigen::Vector3d h = dir.cross(e2);
    double a = e1.dot(h);
    if (std::abs(a) < 1e-12) return false;

    double f = 1.0 / a;
    Eigen::Vector3d s = origin - v0;
    double u = f * s.dot(h);
    if (u < 0.0 || u > 1.0) return false;

    Eigen::Vector3d q = s.cross(e1);
    double v = f * dir.dot(q);
    if (v < 0.0 || u + v > 1.0) return false;

    double t = f * e2.dot(q);
    if (t > 1e-6 && t < maxT) {
        outT = t;
        return true;
    }
    return false;
}

// Ray-AABB slab test
static bool rayAABBTest(const AABB& box, const Eigen::Vector3d& origin,
                        const Eigen::Vector3d& invDir, double maxT)
{
    double tmin = 0.0, tmax = maxT;
    for (int d = 0; d < 3; d++) {
        double t1 = (box.lo[d] - origin[d]) * invDir[d];
        double t2 = (box.hi[d] - origin[d]) * invDir[d];
        if (t1 > t2) std::swap(t1, t2);
        tmin = std::max(tmin, t1);
        tmax = std::min(tmax, t2);
        if (tmin > tmax) return false;
    }
    return true;
}

} // anonymous namespace

// For each query pair, test for occlusion.
// origins/closestPoints: [N*3] row-major xyz
// meshVerts/meshFaces: source mesh geometry
// tolerance: fraction (e.g. 0.95) — hit at t < tolerance * dist means occluded
// outOccluded: [N] int, caller-allocated. 1=occluded, 0=visible
EXPORT int GeometrySolvers_RayMeshOcclusion(
    const double* origins, const double* closestPoints,
    const double* meshVerts, int numMeshVerts,
    const int* meshFaces, int numFaces,
    int N, double tolerance,
    int* outOccluded)
{
    try {
        if (!origins || !closestPoints || !meshVerts || !meshFaces || !outOccluded)
            return -1;
        if (N <= 0 || numFaces <= 0)
            return -1;

        // Build BVH for ray traversal — O(F log F) once, then O(log F) per ray.
        TriangleBVH bvh(meshVerts, numMeshVerts, meshFaces, numFaces);

        // Parallelize over rays. any_hit is read-only on the BVH so this is safe.
        #pragma omp parallel for schedule(dynamic, 256)
        for (int i = 0; i < N; i++) {
            Eigen::Vector3d o(origins[i*3], origins[i*3+1], origins[i*3+2]);
            Eigen::Vector3d c(closestPoints[i*3], closestPoints[i*3+1], closestPoints[i*3+2]);

            Eigen::Vector3d diff = c - o;
            double dist = diff.norm();

            if (dist < 1e-10) {
                outOccluded[i] = 0;
                continue;
            }

            Eigen::Vector3d dir = diff / dist;
            double maxT = dist * tolerance;

            outOccluded[i] = bvh.any_hit(o, dir, maxT) ? 1 : 0;
        }

        return 0;
    } catch (...) {
        return -1;
    }
}

// Brute-force ray-mesh occlusion (parallel over rays, linear over triangles).
// Reference implementation for verifying GeometrySolvers_RayMeshOcclusion (BVH variant).
// Same inputs/outputs as GeometrySolvers_RayMeshOcclusion.
EXPORT int GeometrySolvers_RayMeshOcclusionBruteForce(
    const double* origins, const double* closestPoints,
    const double* meshVerts, int numMeshVerts,
    const int* meshFaces, int numFaces,
    int N, double tolerance,
    int* outOccluded)
{
    try {
        if (!origins || !closestPoints || !meshVerts || !meshFaces || !outOccluded)
            return -1;
        if (N <= 0 || numFaces <= 0)
            return -1;

        auto vtx = [&](int i) {
            return Eigen::Vector3d(meshVerts[i*3], meshVerts[i*3+1], meshVerts[i*3+2]);
        };

        #pragma omp parallel for schedule(dynamic, 64)
        for (int i = 0; i < N; i++) {
            Eigen::Vector3d o(origins[i*3], origins[i*3+1], origins[i*3+2]);
            Eigen::Vector3d c(closestPoints[i*3], closestPoints[i*3+1], closestPoints[i*3+2]);

            Eigen::Vector3d diff = c - o;
            double dist = diff.norm();
            if (dist < 1e-10) { outOccluded[i] = 0; continue; }

            Eigen::Vector3d dir = diff / dist;
            double maxT = dist * tolerance;

            int hit = 0;
            for (int f = 0; f < numFaces; f++) {
                Eigen::Vector3d v0 = vtx(meshFaces[f*3+0]);
                Eigen::Vector3d v1 = vtx(meshFaces[f*3+1]);
                Eigen::Vector3d v2 = vtx(meshFaces[f*3+2]);
                // Inlined Möller-Trumbore (avoids anonymous-namespace linkage issues)
                Eigen::Vector3d e1 = v1 - v0, e2 = v2 - v0;
                Eigen::Vector3d h = dir.cross(e2);
                double a = e1.dot(h);
                if (std::abs(a) < 1e-12) continue;
                double finv = 1.0 / a;
                Eigen::Vector3d s = o - v0;
                double u = finv * s.dot(h);
                if (u < 0.0 || u > 1.0) continue;
                Eigen::Vector3d q = s.cross(e1);
                double v = finv * dir.dot(q);
                if (v < 0.0 || u + v > 1.0) continue;
                double t = finv * e2.dot(q);
                if (t > 1e-6 && t < maxT) { hit = 1; break; }
            }
            outOccluded[i] = hit;
        }

        return 0;
    } catch (...) {
        return -1;
    }
}

// Free memory allocated by any of the above functions.
EXPORT void GeometrySolvers_Free(void* ptr) {
    delete[] static_cast<char*>(ptr);
}

// ============================================================================
// Version and build stamp
// ============================================================================

// GEOMETRYSOLVERS_VERSION is passed in by CMakeLists.txt from project(... VERSION x.y.z).
// A build made without CMake gets the placeholder below.
#ifndef GEOMETRYSOLVERS_VERSION
#define GEOMETRYSOLVERS_VERSION "0.0.0-unversioned"
#endif

// Version of this DLL, e.g. "2.0.0". The C# side (NativeSolvers.Version) puts it in every run
// log header so a log can be tied to the DLL that produced it.
// The returned string is static: do NOT pass it to GeometrySolvers_Free.
EXPORT const char* GeometrySolvers_Version() {
    return GEOMETRYSOLVERS_VERSION;
}

// Compiler date and time of this DLL, to tell two builds of the same version apart while
// developing. Same rule: static string, never free it.
EXPORT const char* GeometrySolvers_BuildStamp() {
    return __DATE__ " " __TIME__;
}
