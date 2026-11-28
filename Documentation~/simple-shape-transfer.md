# Simple Shape Transfer

[Documentation](README.md) · Simple Shape Transfer

**Simple Shape Transfer** copies blendshapes between two nearly identical versions of the **same** mesh (for example, a re-exported FBX or a lightly edited mesh). It matches vertices by **Vertex Order**, **UV**, or **Position**. *(For body-to-clothing transfers, use [Advanced Shape Transfer](advanced-shape-transfer.md).)*

## Steps

The first time you open the window, a tutorial walks you through these steps: the field each step is about is outlined in blue, with a bubble beside it saying what to do. It moves on by itself as you fill each field; a step you only need to look at has a **Next** button in its bubble. To start it again, click **Walk Me Through** on the **Meshes** header (or the **?** at the top right of the window).

1. Open `Tools ▸ Bavi-Geometry ▸ Simple Shape Transfer`.
2. Drop the mesh that **has** the blendshapes into **Source** (accepts a mesh asset, renderer, or scene object).
3. Drop the mesh that should **receive** them into **Target**.
4. Tick the blendshapes to copy in **Shapes**.
5. Click **Generate**, then pick a **Shape** and drag **Weight** in the Viewer to preview the result.
6. *(Optional)* If a piece matched wrong, select a mode in **Fix by hand** inside the Viewer (**Pair Pieces**, **Pair Vertices**, or **Exclude**), fix it, and click **Generate** again.
7. Click **Apply…**, review the changes, and click **Write File**.

▶ **Video:** [An example of Simple Shape Transfer](videos/simple-transfer-example.mp4)

<details>
<summary><b>Good to know (Match by, Unmatched vertices, Existing shapes &amp; Undo)</b></summary>

- **Match by:** Defaults to **Auto** (uses vertex order when identical, otherwise UV matching). If it reports the meshes do not match, use [Advanced Shape Transfer](advanced-shape-transfer.md) instead.
- **Unmatched vertices:** If the match summary lists **Unmatched** vertices, click **Show Next** to inspect them in the Viewer.
- **Existing shapes:** Matching shape names on the target are overwritten in-place. Turn on **Clear existing shapes** (under **Shapes**) to remove all existing target shapes first.
- **Mesh asset targets:** Dropping a `.mesh` asset (instead of a scene renderer) into **Target** writes a new `.mesh` file without assigning it to a renderer automatically.
- **Undo & safety:** The source mesh is never modified. Press **Ctrl+Z** (**Edit ▸ Undo**) right after **Write File** to undo, or click **Restore…** (bottom left) to switch a renderer back to its model-file mesh.

</details>
