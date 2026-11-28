# Documentation

![Bavi-Geometry Tools: copy your avatar's blendshapes and bone weights onto its outfits, and fix clipping, inside Unity](images/bavi-geometry-tools.png)

Bavi-Geometry transfers blendshapes and bone weights onto clothing and lets you edit meshes directly in Unity's Scene view without overwriting your original model files.

New to 3D terms like *mesh* or *blendshape*? See [Key Terms](key-terms.md).

## Start Here

| What you see or want | Guide |
|---|---|
| Clothing does not follow a body slider (like *Belly*) | [Advanced Shape Transfer](advanced-shape-transfer.md) |
| Clothing clips or deforms wrong when a joint bends | [Weight Transfer](weight-transfer.md) |
| An updated or re-exported mesh lost its blendshapes | [Simple Shape Transfer](simple-shape-transfer.md) |
| Move, sculpt, delete, separate, or join mesh parts by hand | [Mesh Editor](mesh-editor.md) |
| Take Unity edits into Blender | [Take changes into Blender](into-blender.md) |
| Custom Body Shapes that you can adjust | [Practical Video Guides](practical-video-guides.md) |
| Video tutorials to follow along | [Practical Video Guides](practical-video-guides.md) |

In Unity, `Tools ▸ Bavi-Geometry ▸ Guide` lists the same topics, each opening its page here, and opens each tool.

## Install

1. **VRChat Creator Companion (recommended):** Open https://rappyr.github.io/Bavi-Geometry-VPM/ and click **Add to VCC** (or add `https://rappyr.github.io/Bavi-Geometry-VPM/index.json` under *Settings ▸ Packages ▸ Add Repository*), then add **Bavi-Geometry Tools** to your project.
2. **Manual install:** Download the `.zip` from [GitHub Releases](https://github.com/Rappyr/Bavi-Geometry-Tools/releases) and unzip it into `Packages/com.bavi.geometry`, or import the `.unitypackage`.
3. Open your project and check the Console. If you see a red `[Bavi-Geometry] Native solvers unavailable` error, see [Problems and fixes](problems.md#a-tool-does-not-run).

<details>
<summary><b>Requirements & tool status</b></summary>

| Requirement | Needed for |
|---|---|
| Unity 2022.3 (VRChat) or Unity 6 (6000.0) | All tools |
| Windows 64-bit | Advanced Shape Transfer and Weight Transfer (`GeometrySolvers.dll`); only tested on Windows |
| [Visual C++ Redistributable (x64)](https://aka.ms/vs/17/release/vc_redist.x64.exe) | Running `GeometrySolvers.dll` (installed on most PCs, not bundled with Unity) |
| VRChat Avatars SDK *(optional)* | Automatic upload-time transfers via the **Bavi Advanced Shape Transfer** component |
| VRCFury *(optional)* | Menu toggles created by **Shape Toggle Setup** or **Copy to Component…** |
| Modular Avatar *(optional)* | Reading MA Shape Changers in **Active Shapes** (**Auto**) |
| Blender 4.2 or newer *(optional)* | The **Bavi Shape/Weight Import** Blender add-on |

- **Model files stay untouched:** Edits save as new `.mesh` files in `Bavi-Generated`, or run in memory at upload when using the component.
- **Status:** **Weight Transfer** is **Advanced** (check poses in the Viewer before applying). **Export to Blender** is **Experimental**. All other tools are ready to use.

</details>
