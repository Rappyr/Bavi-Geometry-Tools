# Weight Transfer

[Documentation](README.md) · Weight Transfer

**Weight Transfer** copies bone weights from the body onto clothing so both bend the same way. It does not reshape or refit clothing.

## Steps

The first time you open the window, a tutorial walks you through these steps: the field each step is about is outlined in blue, with a bubble beside it saying what to do. It moves on by itself as you fill each field; a step you only need to look at has a **Next** button in its bubble. To start it again, click **Walk Me Through** on the **Meshes** header (or the **?** at the top right of the window).

1. Open `Tools ▸ Bavi-Geometry ▸ Weight Transfer`.
2. Pick the body as the **Source renderer**.
3. Pick the outfit's root object as the **Target root**, then tick only the meshes that bend wrong.
4. *(Optional)* Pick a **Mask** (painted in the Mesh Editor) to limit which vertices change.
5. Choose a **Preset** beside the **Settings** heading (**Default** for most clothing, **Skin-Tight** for bodysuits/stockings, **Smoother** / **Smoothest** for loose outfits).
6. Click **Generate** (writes nothing yet). In the **Viewer**, pick a looping test like **Full range of motion** under **Animation**, switch **View** to **Clipping**, and click **Check Clipping**.
7. Click **Apply** to write new `.mesh` files *(or touch up small remaining spots with Mesh Editor weight painting)*.

Under the Viewer, each mesh's row says what clips at the moment shown: **new vertices clip** is clipping only the Generated weights bring; **clip, with Current too** is clipping the outfit's own weights have as well, such as a sleeve's cuff that **Lock** keeps as it was.

▶ **Video:** [A simple clipping fix with Weight Transfer](videos/weight-transfer-clipping-simple-fix.mp4)

<details>
<summary><b>Limit changes to one area with a Mask</b></summary>

1. Open the clothing in the [Mesh Editor](mesh-editor.md).
2. Switch to the **Masks** tab, click **+ New Mask…**, enter a name, and click **Create**.
3. Press **Ctrl+1** (**Paint Draw**) and paint the vertices you want Weight Transfer to update.
4. Press **Tab** over the Scene view, then click **Save Ticked & Exit**.
5. Back in Weight Transfer, click the refresh button (**↻**) beside **Mask** if needed and select your mask.

</details>

<details>
<summary><b>Troubleshooting &amp; notes (missing bones, PhysBones, gloves, undo)</b></summary>

<!-- video: T4 · Weight Transfer says "bones missing": give the target bone the source's name -->

| Issue | What to do |
|---|---|
| **Clips even in Matching Pose** | Make sure **Active Shapes** has the body blendshape the outfit expects (like *Heels* at 100): **Auto** reads the scene's sliders, **Manual** uses the shapes you tick. Then click **Generate** again. |
| **Bottom bar says "bones missing"** | Open **Bones ▸ Missing**. For any row with an *other name* badge, open its ⋮ menu ▸ **Give the Target Bone the Source's Name**, then click **Generate** again. Gray toe-joint rows are safe to ignore. |
| **Breasts, pelvis, or trousers deform wrong** | Fixing one area can affect another. Click **Revert Last Run**, try **Smoother** / **Smoothest** or **Skin-Tight**, or isolate the problem area with a **Mask**. |
| **Sharp borders on skirts, hair, or coat tails** | Unmatched bones (such as PhysBone chains) keep their original weights unsmoothed by default. Untick that mesh, or turn on **Smooth unmatched bones** under **Smoothing ▸ Weight smoothing** and click **Generate** again. |
| **Glove fingers stick together** | **Lock** (under **Matching**) defaults to **Hands and Fingers** when the source has a Humanoid Animator so gloves keep their own finger weights. Touch up poor built-in glove weights in Mesh Editor weight painting. |
| **Apply is grayed out** | Something changed since **Generate** (shown in the bottom status bar). Click **Generate** again. |
| **Undo or switch back** | Use **Last Run ▸ Revert Last Run** to undo the last Apply, or **Restore…** (bottom left) to switch back to model meshes. |
| **Tool does not run** | Requires `GeometrySolvers.dll` (Windows 64-bit). See [Problems and fixes](problems.md#a-tool-does-not-run). |

</details>
