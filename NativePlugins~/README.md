# GeometrySolvers.dll source

The C++ source of `Plugins/x86_64/GeometrySolvers.dll`, the native helper Bavi-Geometry calls for the heavy geometry
work: closest point on a mesh, the mesh Laplacian, the biharmonic solve that fills unmatched vertices, the point-cloud
heat solve, and ray occlusion. Everything else in the package is C#.

It is published here because the package is GPL-3.0-or-later and the DLL contains Eigen (MPL-2.0). Users do not need
it: the release ships the built DLL.

## Requirements for building

| | |
|---|---|
| Windows | 10 or 11, 64-bit |
| Visual Studio 2022 | Community is enough, with the workload *Desktop development with C++* |
| CMake | 3.15 or newer. Visual Studio's *C++ CMake tools for Windows* component includes it |
| Network | None. Every dependency is in `GeometrySolvers/deps/`; the build downloads nothing |

The build works from any folder. The DLL keeps no path from the machine that built it: source file names in it are
relative to `GeometrySolvers/`.

## Build

```powershell
cd GeometrySolvers
cmake -S . -B build -G "Visual Studio 17 2022" -A x64
cmake --build build --config Release --target GeometrySolvers
```

The DLL is `build/bin/Release/GeometrySolvers.dll`. Copy it to the package's `Plugins/x86_64/` and restart Unity
(Unity keeps a loaded DLL until it closes).

## Licenses

`GeometrySolvers/THIRD-PARTY-NOTICES.md` lists every part compiled into the DLL and its license (MIT, BSD-2-Clause,
MPL-2.0); `GeometrySolvers/deps/VERSIONS.md` lists the upstream versions and the local changes. The build refuses GPL
and LGPL code (see `CMakeLists.txt`). Every library under `deps/` may be copied and shared, also offline, as long as its license text goes with it; each keeps its own (`deps/eigen/COPYING.*`, `deps/geometry-central/LICENSE`, and the
headers of nanoflann, nanort and happly). geometry-central's `docs/` and `test/` folders are left out of this copy;
they are not part of the build.
