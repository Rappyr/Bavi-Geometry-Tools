#pragma once

#include "geometrycentral/surface/embedded_geometry_interface.h"

namespace geometrycentral {
namespace surface {

// Helper functions for Bunge et al. "Polygon Laplacian Made Simple" (2020).
// Copyright (C) 2020 Astrid Bunge, Philipp Herholz, Misha Kazhdan, Mario Botsch, MIT license
// (Modified to work in geometry-central. Original code can be found here:
// https://github.com/mbotsch/polygon-laplacian)

Eigen::VectorXd simplePolygonVirtualVertex(const Eigen::MatrixXd& poly);

// Helper functions for de Goes et al. "Discrete Differential Operators on Polygonal Meshes" (2020).
// Bavi-Geometry local change (2026-11-06): upstream's implementation was adapted from DGtal's LGPL-3.0
// PolygonalCalculus.h. This copy keeps only the declarations; polygon_mesh_helpers.cpp defines them as
// functions that throw (see NativePlugins/GeometrySolvers/deps/VERSIONS.md).

Eigen::MatrixXd polygonAveragingMatrix(const Face& f);

Eigen::MatrixXd polygonDerivativeMatrix(const Face& f);

// helpers to the helper functions: generic linear algebra stuff, though probably wouldn't find much use elsewhere
// so keeping them here -- also they use Eigen::Vectors here for matrix-multiply compatibility.
Eigen::Matrix3d bracket(const Eigen::Vector3d& n);

Eigen::Vector3d project(const Eigen::Vector3d& u, const Eigen::Vector3d& n);

Eigen::MatrixXd kroneckerWithI2(const Eigen::MatrixXd& M);

} // namespace surface
} // namespace geometrycentral