# Vendored dependencies

Everything the native build needs lives here so the build works offline and from any folder.
Update by replacing the folder and editing this table. The DLL ships under permissive licences only:
read "Licences" below before an update, and update `../THIRD-PARTY-NOTICES.md` with it.

| Folder | Project | Version / commit | Licence | Notes |
|---|---|---|---|---|
| `geometry-central/` | [geometry-central](https://github.com/nmwsharp/geometry-central) | commit `8579865362abd2185ef97d7ef0dae09338ab8ff1` (2025-10-13, "Preprocess curves for the signed heat method (#229)") | MIT | Was a git submodule; now a plain copy (git metadata removed). Two local changes, below. Brings nanoflann 1.7.1 (BSD-2-Clause), nanort and happly (MIT) under `deps/`. |
| `eigen/` | [Eigen](https://gitlab.com/libeigen/eigen) | 3.4.1 (2025-09-30), from `eigen-3.4.1.tar.gz`, SHA-256 `b93c667d1b69265cdb4d9f30ec21f8facbbe8b307cf34c0b9942834c6d4fdbe2` | MPL-2.0 | `Eigen/` and the licence files, byte-identical to the archive; `unsupported/` left out (unused; it holds Eigen's only remaining LGPL code). geometry-central is pointed at it through `GC_EIGEN_LOCATION` in the top-level CMakeLists so it never downloads its own copy. Was 3.3.9 until 2026-11-06. |

## Local changes to geometry-central

| File | Change | Why |
|---|---|---|
| `deps/CMakeLists.txt` | `COPY_ON_ERROR` on the nanoflann `file(CREATE_LINK ...)` | Windows without symlink rights fails the configure otherwise. |
| `src/surface/embedded_geometry_interface.cpp`, `src/surface/polygon_mesh_helpers.cpp` (and the comments in their two headers) | The de Goes et al. polygon DEC operators replaced by functions that throw (2026-11-06) | Upstream adapted them from DGtal's `PolygonalCalculus.h`, which is LGPL-3.0, and the linker kept them in the DLL (they are virtual). The DLL never calls them: only `PolygonMeshHeatSolver` does. The originals are upstream's, at the commit above. |

## Licences

| Rule | How it is kept |
|---|---|
| No GPL or LGPL code in the DLL | `EIGEN_MPL2_ONLY` (the compiler stops on any LGPL Eigen header), `SUITESPARSE` forced off (CHOLMOD is LGPL, UMFPACK is GPL), and the polygon-operator change above. All in `../CMakeLists.txt`. |
| Eigen at 3.4 or later | Eigen 3.3.x keeps the sparse Cholesky (LDL) and AMD ordering code under LGPL-2.1, and `EIGEN_MPL2_ONLY` then refuses to build `SimplicialLDLT`. From 3.4 that code is MPL-2.0. Eigen 5 needs C++14 and changes some APIs; test before moving to it. |
| A geometry-central update | Repeat the polygon-operator change, then search the new copy for `LGPL`, `GPL` and `DGtal` before building. |

Removed on 2026-09-04 (refactor): `spectra/` (never referenced by the build), `jc_voronoi/`
(empty), and `src/point_cloud_utilities.*` (only used by the deleted point-cloud Laplacian export).
