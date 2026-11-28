# Mesh Editor

[Documentation](README.md) · Mesh Editor

The **Mesh Editor** lets you quickly sculpt vertices, paint weights, edit blendshapes, and delete, separate, or join mesh parts directly inside Unity's Scene view. It supports Multi-Editing along with Quads.

## #0. Getting Started Editing

1. Select one or more mesh objects in the Hierarchy.
2. While the meshes are selected move your mouse over the Scene view and press **Tab** to enter "Edit Mode". Alternatively open `Tools ▸ Bavi-Geometry ▸ Mesh Editor` and click "**Edit Hierarchy Selection (N)**".
3. While in "Edit Mode" the toolbar appears in the Scene view. Keep your mouse over the Scene view when you press keys to activate any relevant shortcuts to the tool.
4. Before you start modifying meshes within "Edit Mode" try opening the full menu via **Shift+right-click** while your mouse is within the Scene View. This menu is useful for seeing your different options and settings that you might be unaware of in the future. Even if you don't understand it now just be aware it exists.
5. Once you are done editing you can press **Tab** the same way to leave "Edit Mode".

## #1. Basic Tools: Grab & Elastic Grab brush

- **Grab** & **Elastic Grab** are the core essential tools for making quick edits to the geometry shape. For more precise edits Manual selection combined with Proportional Edit is preferred.
- To put it simply Grab is more preferred for precise/smaller edits over Elastic Grab but both function similar; you click hold and drag to move the mesh based on your view. Alternatively you can hold Ctrl while clicking to Push/Pull the selection along the direction of the surface you clicked.

1. When you start editing you automatically have **Grab** selected alternatively you can press the key **2** to switch to **Elastic Grab** and you can always press **1** to switch back to **Grab**.
2. You can adjust the **brush radius** by pressing **F** and moving your mouse Left or Right. Additionally pressing **Shift+F** adjusts the **brush strength** in a similar manner.

![](images/mesh-editor-grab.png)

▶ **Video:** [](videos/mesh-editor-clipping-fix-video.mp4)

## General Brush Settings

| Shortcut | Description |  |
|---|---|---|
| Brush Size (**F**) | Move the mouse to resize the brush, then click. |  |
| Brush Strength (**Shift+F**) | Move the mouse to adjust the brush strength then click. |  |
| General Falloff (**Shift+O**) | How the pull fades from the center of the brush to its edge. This setting isn't exclusive to Brushes. |  |
| **Connected Only** (**Ctrl+O**) | Connected Only Limits the mesh you modify to the one you click on or selected so it doesn't pull surrounding geometry. This setting isn't exclusive to Brushes. |  |

## #2. Navigating the UI

By default the blendshape list is similar to Blender's but with its unique twists.

- It's important to know which shape you are modifying by default it is the "New Shape" that is automatically added when you enter "Edit Mode". You can see the mouse hovering over the switch/toggle to select which shape you are actively modifying. 
- The other square toggle next to it enables other shapes allowing them to be visible/active while still modifying the selected shape. The strength of those other shapes can be adjusted with the slider and can even go above 100 or even negative if you type in the values.
- If you are coming to this with zero experience with Blender "Basis" is the shape of the mesh at rest before any shapes are turned on.

![](images/mesh-editor-shape-list-2.png)

- When you are editing multiple meshes each mesh will have its own list of shapes by default the selection will be synced unless disabled. For each Mesh the header will contain the context of which shape is selected for editing "Editing: New Shape".
- For Multi-Editing you can also disable which meshes that are being modified by toggling it in the header or opening the drop down selection button "Edits reach: All # meshes".
- You can also limit your edits to specific materials "All Materials".

![](images/mesh-editor-shape-list-multi.png)

- You can click the button for each shape that opens additional settings to do various things to a specific shape Rename, Delete, Move, Split, Mirror, Apply to Basis.

![](images/mesh-editor-shape-settings.png)

## #3. Clean-up Brushes: Undo & Shape Erase Brush

Undo Brush might be somewhat buggy but it serves purpose in which you if you make changes to a existing shape and wish you undo your specific changes to it this brush allows you to erase that that part without erasing the entire shape.

- You can utilize the **Undo** Brush to erase changes to the shape that you've made to the shape during the mesh editor session. 
- Then there is the **Shape Erase** Brush which specifically erases whatever is on the shape regardless of whether or not you modified it during the active session.

Ctrl+Z also works if the edit was recent.

▶ **Video:** [The Undo and Shape Erase brushes](videos/mesh-editor-shape-erase.mp4)

## #4. Shape Smooth Brush

Shape Smooth Brush in its current state attempts to smooth the shape spatially ignoring the mesh's topology. It's not perfect but it can help smooth in specific scenarios.

- Its usage is pretty straightforward you click and hold and it smooths but I recommend being cautious with higher poly meshes or densely packed geometry since it can get laggy.

▶ **Video:** [The Shape Smooth brush](videos/mesh-editor-shape-smooth.mp4)

## Manual Editing: Select and move vertices (proportional editing)

1. Click a vertex to select it. **Shift+click** adds, **B** is Box Select, **A** selects all or none.
2. Press **G** for the Move tool and drag its arrows (**R** rotates, **S** scales). Press **G** twice quickly to move with the mouse: click confirms, **Esc** cancels.
3. Press **O** to turn on **Proportional Editing**: nearby vertices move too, fading with distance. **Ctrl+Scroll** or **F** changes how far it reaches. **Connected Only** applies here too.

## Split,Delete,Separate,Merge

## Weight Painting

What the tool does, in one sentence.

## Common shortcuts

| Key | Action |
|---|---|
| **Tab** | Enter or exit (**Esc** cancels an active drag or tool first) |
| **Ctrl+Z** / **Ctrl+Y** | Undo / Redo |
| **1** / **2** / **3** / **4** | Grab / Elastic Grab / Undo Brush / Shape Smooth |
| **F** / **Shift+F** | Brush size / brush strength (move the mouse, then click) |
| **B** / **A** | Box Select (**Shift** adds, **Ctrl** removes) / select all or none |
| **G** / **R** / **S** | Move / Rotate / Scale tool (press twice quickly to move with the mouse) |
| **O** / **Ctrl+O** / **Shift+O** | Proportional Editing / Connected Only / next falloff |
| **X** | X-Ray: see and select through the mesh |
| **H** / **Ctrl+H** | Hide the selection / reveal hidden |
| **Shift+X** or **Delete** | Delete menu (vertices, edges or faces; never the GameObject) |
| **Ctrl+X** | X-axis symmetry |
| **Shift+right-click** | The full Mesh Editor menu |

To see every shortcut or change one, open `Tools ▸ Bavi-Geometry ▸ Mesh Editor Shortcuts`. **Help** at the bottom right of the Scene view lists them too.
