# Take changes into Blender

[Documentation](README.md) · Into Blender

Export meshes, blendshapes, and bone weights from Unity and transfer them onto your working model in **Blender 4.2 or newer** *(experimental)*.

## 1. Export from Unity

<!-- video: T7 · take Unity changes into Blender: export, install the add-on, import -->

1. Open `Tools ▸ Bavi-Geometry ▸ Export to Blender`.
2. Pick the **Root** (avatar or outfit) and tick the meshes and data channels to export. *(If FBX meshes are hidden, untick **Only standalone mesh assets (skip meshes inside FBX files)**.)*
3. Click **Export JSON…** and keep the `.json` and `.bin` files in the same folder.

## 2. Install the Blender add-on (once)

Download `bavi-blender-addon-<version>.zip` from the [release page](https://github.com/Rappyr/Bavi-Geometry-Tools/releases/latest). The same add-on is also `bavi_blender_import.py` inside the package's `BlenderAddon/` folder (`Packages/com.bavi.geometry/BlenderAddon/`, or under `Assets/` if installed via `.unitypackage`).

1. In Blender, open **Edit ▸ Preferences ▸ Add-ons** ▸ top-right drop-down ▸ **Install from Disk…**, and pick the `.zip` (or `bavi_blender_import.py`).
2. Enable **Bavi Shape/Weight Import**.
3. In the 3D Viewport, press **N** to open the sidebar and select the **Bavi** tab.

## 3. Copy onto your Blender model

Open the matching `.blend` model in Blender, then run steps 1–4 in the **Bavi** panel:

1. **1 · Source:** Pick the `.json` file, click **Load**, and choose a **Mesh**.
2. **2 · Target:** Pick your Blender mesh.
3. **3 · Align:** Click **Build & Align**. *(A **poor** fit residual usually means the wrong target mesh was selected.)*
4. **4 · Transfer:** Choose **Shapes** and/or **Weights**, then click **Transfer (single)**. *(Or use **Match & Transfer All by Name** to run all meshes with matching Blender object names at once.)*

<!-- screenshot: P10 · the Bavi tab in Blender's sidebar with steps 1 to 4 -->

<details>
<summary><b>Sync blendshape slider values both ways (Optional)</b></summary>

You can save and load blendshape *slider values* (not geometry) as `.bsvalues.json` presets:

- **Unity:** Skinned Mesh Renderer ⋮ menu ▸ `Bavi-Geometry ▸ Export Shape Values…` / `Import Shape Values (Last Preset)…` *(or **Shape Values (presets)** inside the Export to Blender window)*.
- **Blender:** **5 · Shape Values** in the **Bavi** sidebar panel.

</details>

<details>
<summary><b>Good to know (one-way limits &amp; overwriting)</b></summary>

- **One-way geometry:** Meshes, blendshapes (*shape keys*), and bone weights (*vertex groups*) transfer Unity → Blender only. Only slider presets return to Unity.
- **Blendshape frames:** Each blendshape exports only its final frame (in-between frames and normal/tangent deltas are dropped).
- **Overwriting in Blender:** Existing shape keys are skipped unless **Overwrite Shapes** is on. Bone weights overwrite matching vertex groups—save your `.blend` file first.
- **Overlay cleanup:** **Remove Source After Transfer** (on by default) removes the temporary aligned object when done.

</details>
