# Problems and fixes

[Documentation](README.md) · Problems and fixes

Jump to: [Tool does not run](#a-tool-does-not-run) · [Mesh Editor](#mesh-editor) · [Transfer results](#transfer-results) · [Report a bug](#report-a-bug)

## A tool does not run

**Advanced Shape Transfer** and **Weight Transfer** require `GeometrySolvers.dll` (Windows 64-bit). If it fails to load, the Console shows `[Bavi-Geometry] Native solvers unavailable`:

| Cause / Message | Fix |
|---|---|
| `Windows could not load GeometrySolvers.dll` | Install [Visual C++ 2015–2022 Redistributable (x64)](https://aka.ms/vs/17/release/vc_redist.x64.exe) and restart Unity. |
| `GeometrySolvers.dll is out of date` | Reinstall the package and restart Unity. |
| macOS or Linux | `GeometrySolvers.dll` is Windows 64-bit only. |
| **Mesh is open in the Mesh Editor** | Exit the Mesh Editor first (**Tab** over the Scene view or **Exit and Save…**). |
| **Component did nothing on upload** | Verify **Run at Build** is On, the component header and group checkboxes are ticked, the VRChat Avatars SDK is installed, and each group has a **Source renderer**, **Targets**, and ticked **Shapes to Transfer**. |

## Mesh Editor

| Issue | Fix |
|---|---|
| **Edits vanished after pressing Play** | Entering Play Mode exits the Mesh Editor and discards unsaved edits. Exit and save (**Tab** ▸ **Save Ticked & Exit**) before entering Play Mode. |
| **Pressing Delete opened a menu** | While editing, **Delete** opens the mesh-element menu (vertices, edges, faces). Exit the Mesh Editor to delete GameObjects. |
| **A shortcut does nothing** | Keep the mouse over the Scene view. The Scene view status bar shows why an action was refused. |
| **Plain wireframe overlay** | Your GPU does not support compute shaders. Editing still works normally. |

## Transfer results

| Issue | Fix |
|---|---|
| **Shape Toggle Setup made no toggles** | Install VRCFury and make sure the **Toggle** card is On. |
| **Advanced Shape Transfer skipped a shape** | The target already has a blendshape of that name (*skipped on N targets*). Turn on **Replace existing shapes** under **Shapes to Transfer**. |
| **Body clips even at 0 on all sliders** | The outfit does not fit at rest—blendshape transfer cannot fix rest-pose fit. Push tight spots out in the [Mesh Editor](mesh-editor.md). |
| **Glove fingers web or bend together** | Set **Lock** (under **Matching**) to **Hands and Fingers** (default) or **Fingers** (requires a Humanoid Animator on Source). |
| **Breasts, pelvis, or trousers bend wrong** | Click **Revert Last Run**, try **Smoother** or **Skin-Tight** under **Preset**, or isolate the area with a **Mask**. |

<details>
<summary><b>Known quirks (Bavi-Generated cleanup &amp; Avatar Optimizer)</b></summary>

- **Old files in `Bavi-Generated`:** Each save writes a new versioned file. Delete old versions manually only after confirming no renderer still uses them.
- **Avatar Optimizer:** Merging meshes can leave duplicate vertex group names (masks or bone weights), which may cause tools looking up groups by name to pick the wrong one.

</details>

## Report a bug

1. Click `Tools ▸ Bavi-Geometry ▸ Diagnostics ▸ Copy Version`.
2. Click `Tools ▸ Bavi-Geometry ▸ Diagnostics ▸ Open Run Logs Folder` and attach the newest log for the tool you used.
3. Open an issue on [GitHub Issues](https://github.com/Rappyr/Bavi-Geometry-Tools/issues/new/choose) with what you did, expected, and saw.

Not sure it is a bug, or have a question? Ask in [Discussions](https://github.com/Rappyr/Bavi-Geometry-Tools/discussions).
