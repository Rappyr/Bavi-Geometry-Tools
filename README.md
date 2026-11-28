# Bavi-Geometry Tools

Mesh tools for VRChat avatars inside the Unity editor. Copy body blendshapes onto clothing, transfer skin weights, and sculpt or edit meshes directly in the Scene view without overwriting your original model files.

**New to Bavi-Geometry Tools?** Read the [documentation](https://rappyr.github.io/Bavi-Geometry-Tools/) or open `Tools ▸ Bavi-Geometry ▸ Guide` in Unity.

## Install

- **VRChat Creator Companion (recommended):** Open https://rappyr.github.io/Bavi-Geometry-VPM/ and click **Add to VCC** (or add `https://rappyr.github.io/Bavi-Geometry-VPM/index.json` in *Settings ▸ Packages ▸ Add Repository*), then add **Bavi-Geometry Tools** to your project.
- **Manual install:** Download `com.bavi.geometry-<version>.zip` from [GitHub Releases](https://github.com/Rappyr/Bavi-Geometry-Tools/releases) and unzip it into `Packages/com.bavi.geometry`, or import the `.unitypackage`.
- **Blender add-on *(optional)*:** Download `bavi-blender-addon-<version>.zip` from the same release (or use `BlenderAddon/bavi_blender_import.py` inside the package). In Blender (*Edit ▸ Preferences ▸ Add-ons ▸ Install from Disk…*), pick it and enable **Bavi Shape/Weight Import**. It opens in the 3D Viewport sidebar (**N**) under **Bavi**.

## Tools

All tools are in `Tools ▸ Bavi-Geometry`:

| Tool | What it does |
|---|---|
| **Advanced Shape Transfer** | Copies body blendshapes onto clothing that already fits. Preview in the Viewer, then **Apply** (writes new mesh files) or **Copy to Component…** (runs automatically at upload without modifying project files). |
| **Simple Shape Transfer** | Copies blendshapes between two nearly identical versions of the same mesh (for example, a re-exported FBX). |
| **Weight Transfer** *(advanced)* | Copies bone weights from the body onto clothing while preserving unmatched bones (such as PhysBone skirts/hair) and locked hands/fingers. Inspect poses in the Viewer before applying. |
| **Mesh Editor** | Edits meshes directly in the Scene view: sculpt brushes (**Grab**, **Elastic Grab**), weight painting, blendshape editing, and delete/separate/join operations. |
| **Shape Toggle Setup** | Creates a shape transfer group and VRCFury menu toggles for selected body blendshapes. |
| **Export to Blender** *(experimental)* | Exports meshes, blendshapes, and bone weights to `.json` + `.bin` for the included Blender add-on. |

## Why edit meshes inside Unity?

Re-exporting an avatar FBX through Blender often breaks prefab mesh and bone references when export/import settings do not match the original creator's setup. Bavi-Geometry keeps your FBX and prefab intact: saved edits create versioned `.mesh` files in `Bavi-Generated`, and the upload-time component never changes project files.

Bavi-Geometry is built for quick fixes on clothing that already fits—it is not a tool for refitting outfits across different avatar bases or rigging from scratch.

## Requirements

| Requirement | Notes |
|---|---|
| Unity | 2022.3 (VRChat) and Unity 6 (6000.0) tested |
| Windows 64-bit | Required for Advanced Shape Transfer and Weight Transfer (`GeometrySolvers.dll`); only tested on Windows |
| [Visual C++ Redistributable 2015–2022 (x64)](https://aka.ms/vs/17/release/vc_redist.x64.exe) | Required by `GeometrySolvers.dll` (not bundled with Unity) |
| Hardware | Any 64-bit x86 CPU; compute-shader GPU for the Mesh Editor overlay (falls back to simple wireframe) |

**Optional integrations:** VRChat Avatars SDK (upload-time component), VRCFury (**Shape Toggle Setup** / toggles), Modular Avatar (reading Shape Changers in **Active Shapes**), Blender 4.2+ (Blender add-on).

## How the transfers work

Unlike live deformers (such as Blender's Surface Deform), **Advanced Shape Transfer** and **Weight Transfer** transfer values onto the clothing mesh in two stages:

1. **Match and fill:** Each clothing vertex samples the closest point on the body's surface. Distant vertices (such as loose skirt hems) are smoothly interpolated from their neighbors via a biharmonic solve over a non-manifold Laplacian (inspired by *Robust Skin Weights Transfer via Weight Inpainting*, SIGGRAPH Asia 2023).
2. **Post-processing:** Shape transfers optionally smooth offsets, solve an outfit's meshes together (**Outfit as one mesh**, on by default), and push intersecting vertices back out (**Correct penetration**). **Point Cloud Heat** is available as a fallback when surface projection struggles.

## Known limits

- **No cross-body refitting or rigging:** Clothing must already fit the body at rest. Use Blender to refit outfits made for other bases.
- **Weight Transfer sensitivity:** Always inspect loose or overlapping parts (breasts, pelvis, trouser legs) in the Viewer before applying. Keep **Lock** on **Hands and Fingers** (default) for gloves.
- **Bone name matching:** Weight Transfer pairs bones by exact name. Rename mismatched clothing bones in the **Bones** card (⋮ ▸ **Give the Target Bone the Source's Name**) or on the armature.
- **Single-layer measurement:** Advanced Shape Transfer measures each garment against the body, not other clothing layers. Fix multi-layer clipping afterward in the Mesh Editor.
- **Separate outfits & duplicate shapes:** **Outfit as one mesh** seals seams within one group; fix gaps between separate outfits in the Mesh Editor. Avoid assigning the same shape name to the same mesh across multiple component groups.
- **Smoothing & masks:** Smoothing can introduce clipping. In Weight Transfer, partial mask weights are treated as fully painted by Point Cloud Heat and **Smooth unmatched bones**.
- **Export to Blender (experimental):** Mostly one-way (only slider presets return to Unity). Blendshapes export only their final frame without normal/tangent deltas.
- **Vertex normals:** Mesh Editor preserves existing normals (large shape edits can look unevenly lit); **Recalculate normals** in transfers is off by default.
- **Play Mode & generated files:** Entering Play Mode exits the Mesh Editor and discards unsaved edits. Old `.mesh` versions in `Bavi-Generated` must be cleaned up manually.

## Plans

- Better round-trip editing back to Blender (or porting tools to Blender).
- Recalculating and editing vertex normals for large shape changes.

Questions? Ask in [Discussions](https://github.com/Rappyr/Bavi-Geometry-Tools/discussions). Found a bug? Open an [issue](https://github.com/Rappyr/Bavi-Geometry-Tools/issues/new/choose) with the output of `Tools ▸ Bavi-Geometry ▸ Diagnostics ▸ Copy Version` and the newest log from `Logs/Bavi-Geometry`. See [CHANGELOG.md](CHANGELOG.md) for release notes.

## Where the DLL comes from

`GeometrySolvers.dll` in each release is compiled by GitHub Actions from the C++ source in [`NativePlugins~/`](NativePlugins~/README.md), in the release's own **Build Release** run, and GitHub signs a build attestation for it. To check a copy (for example `Plugins/x86_64/GeometrySolvers.dll` from the release zip), run `gh attestation verify GeometrySolvers.dll -R Rappyr/Bavi-Geometry-Tools`.

To compile it yourself, you need Windows 10/11 (64-bit), Visual Studio 2022 (*Desktop development with C++*), and CMake 3.15+. See [NativePlugins~/README.md](NativePlugins~/README.md).

## License and credits

Guided by Bird and generated with AI (Claude Code). Licensed under GPL-3.0-or-later (see [LICENSE.md](LICENSE.md)), including the Blender add-on; your exported meshes remain yours.

`GeometrySolvers.dll` uses [geometry-central](https://github.com/nmwsharp/geometry-central) (MIT), [Polygon Laplacian](https://github.com/mbotsch/polygon-laplacian) (MIT), [robust-laplacians-py](https://github.com/nmwsharp/robust-laplacians-py) (MIT), [Eigen](https://eigen.tuxfamily.org) 3.4.1 (MPL-2.0), and [nanoflann](https://github.com/jlblancoc/nanoflann) 1.7.1 (BSD-2-Clause) — see [third-party notices](Plugins/x86_64/GeometrySolvers.THIRD-PARTY-NOTICES.md). Mesh Editor loop selection, mirroring, delete, and edge slide reference [Blender](https://www.blender.org) (GPL-2.0-or-later).
