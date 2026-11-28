cmake_minimum_required(VERSION 3.15)
project(GeometrySolvers VERSION 2.0.2 LANGUAGES CXX)

# GeometrySolvers.dll — native helper for the Bavi-Geometry Unity package.
# Build (from this folder; needs CMake 3.15+ and Visual Studio 2022 with "Desktop development with C++"):
#   cmake -S . -B build -G "Visual Studio 17 2022" -A x64
#   cmake --build build --config Release --target GeometrySolvers
# The DLL is build/bin/Release/GeometrySolvers.dll; copy it to the package's Plugins/x86_64/.
#
# Everything this project needs is vendored under deps/ (see deps/VERSIONS.md); no downloads, so it
# builds offline and from any folder.

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

# One C runtime for every target (our DLL and geometry-central's static lib): the DLL flavour,
# which is what Unity itself uses.
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>DLL")

# === Output locations ===
set(CMAKE_ARCHIVE_OUTPUT_DIRECTORY ${CMAKE_BINARY_DIR}/lib)
set(CMAKE_LIBRARY_OUTPUT_DIRECTORY ${CMAKE_BINARY_DIR}/lib)
set(CMAKE_RUNTIME_OUTPUT_DIRECTORY ${CMAKE_BINARY_DIR}/bin)

if(NOT CMAKE_BUILD_TYPE AND NOT CMAKE_CONFIGURATION_TYPES)
  set(CMAKE_BUILD_TYPE "Release" CACHE STRING "Build type" FORCE)
endif()

# === Compiler flags ===
if(MSVC)
  add_compile_options(/W3 /MP)
  # Keep the build machine's folders out of the DLL: geometry-central's error messages carry __FILE__,
  # which is then written relative to this folder (deps\geometry-central\src\...), not as a full path.
  file(TO_NATIVE_PATH "${CMAKE_CURRENT_SOURCE_DIR}/" GS_TRIM_PREFIX)
  add_compile_options("/d1trimfile:${GS_TRIM_PREFIX}")
  add_compile_definitions(NOMINMAX _USE_MATH_DEFINES _CRT_SECURE_NO_WARNINGS)
elseif("${CMAKE_CXX_COMPILER_ID}" MATCHES "Clang|GNU")
  add_compile_options(-Wall -Wextra -Wno-unused-parameter -Wno-unused-variable)
endif()

# === Licences: keep the DLL free of (L)GPL code ===
# The DLL must stay under permissive licences only (MIT, BSD, MPL-2.0, Apache-2.0; see
# THIRD-PARTY-NOTICES.md). Two switches enforce that on every machine that builds it:
#  - EIGEN_MPL2_ONLY makes the compiler stop with an error if any Eigen header with LGPL code is
#    included. Eigen 3.4 relicensed the sparse Cholesky (LDL) and AMD ordering code to MPL-2.0,
#    so SimplicialLDLT builds in this mode; with Eigen 3.3.x it does not. Applies to every target
#    below, geometry-central included.
#  - SUITESPARSE OFF: geometry-central would otherwise link SuiteSparse (CHOLMOD is LGPL, UMFPACK
#    is GPL) on any machine where CMake finds it. Forced, so a cached ON cannot bring it back.
add_compile_definitions(EIGEN_MPL2_ONLY)
set(SUITESPARSE OFF CACHE BOOL "SuiteSparse is (L)GPL: never linked into GeometrySolvers.dll" FORCE)

# === Dependencies (all vendored) ===
# Eigen: header-only copy under deps/eigen. geometry-central looks at GC_EIGEN_LOCATION first,
# so setting it here keeps it from trying to download anything.
set(GC_EIGEN_LOCATION "${CMAKE_CURRENT_SOURCE_DIR}/deps/eigen" CACHE STRING "Vendored Eigen" FORCE)
add_subdirectory(deps/geometry-central)
if(GC_HAVE_SUITESPARSE)
  message(FATAL_ERROR "geometry-central was configured with SuiteSparse, which is (L)GPL. Delete the build folder and configure again.")
endif()

# OpenMP parallelises the ray-occlusion loops. Optional.
find_package(OpenMP)

# === The DLL ===
add_library(GeometrySolvers SHARED
  src/geometry_solvers_api.cpp
)

target_include_directories(GeometrySolvers PRIVATE ${CMAKE_CURRENT_SOURCE_DIR}/src)
# The DLL reports its own version (GeometrySolvers_Version). One place to bump: the project() line.
target_compile_definitions(GeometrySolvers PRIVATE GEOMETRYSOLVERS_VERSION="${PROJECT_VERSION}")
target_link_libraries(GeometrySolvers PRIVATE geometry-central)

if(OpenMP_CXX_FOUND)
  target_link_libraries(GeometrySolvers PRIVATE OpenMP::OpenMP_CXX)
  message(STATUS "OpenMP enabled for GeometrySolvers")
else()
  message(WARNING "OpenMP not found: ray-mesh occlusion will run single-threaded")
endif()

set_target_properties(GeometrySolvers PROPERTIES
  OUTPUT_NAME "GeometrySolvers"
  WINDOWS_EXPORT_ALL_SYMBOLS OFF   # only the explicit EXPORT functions are exported
  POSITION_INDEPENDENT_CODE ON
)

install(TARGETS GeometrySolvers
  RUNTIME DESTINATION bin
  LIBRARY DESTINATION lib
  ARCHIVE DESTINATION lib
)
