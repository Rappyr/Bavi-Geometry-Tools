# Advanced Shape Transfer

[Documentation](README.md) · Advanced Shape Transfer

**Advanced Shape Transfer** copies the body's blendshapes (like *Belly*) onto clothing that already fits so they move together. *(For two versions of the same mesh, use [Simple Shape Transfer](simple-shape-transfer.md).)*

## Advanced Shape Transfer -Window Version

1. Open up the Window version of Advanced Shape Transfer by going to the top bar **Tools>Bavi-Geometry>Advanced Shape Transfer**
2. **Select** the **Source Mesh** (The body) preferably drag it from the hierarchy into the slot and do the same for the **Target** (The clothes).
3. Optionally untick the target meshes you don't want to transfer to just in case.
4. Set the correct **Active Shapes** in the category below if it doesn't look correct in the viewer. By default **Auto** mode likely will look correct but switch to **manual** to select.
5. In **Transfer Shapes** you select the shapes you wish to transfer from the source to the target.
6. Click the bottom right button **Generate** then view the result inside the **Viewer** to check for any clipping.
7. If the result looks good in the viewer you have two options: **Apply** or **Copy to Component**. If you want a completely non-destructive approach **Copy to Component** will transfer with identical settings upon upload/build. Additionally it will setup a toggle for the shape optionally.
8. Optionally if you Applied it you can take it to Mesh Editor to fix/modify the generated result.

- Depending on what you are transferring you may want to consider the Preset settings for the transfer but generally you get good results with default. Just keep in mind if you want specific settings for Skin-Tight or Breasts try to avoid transferring it to the entire outfit.

▶ **Video:** [](videos/advance-shape-transfer.mp4)

## Advanced Shape Transfer -Component Version

- The component works the same as the window. It's honestly even better if you want to save specific setups with the settings even if you don't transfer at build/upload.

1. To begin you have two options either add it manually or utilize the window version to configure and preview and then **Copy to Component**. I recommend the latter.
2. To add it manually pick/create a GameObject to hold the component and **Add Component** and search for **Bavi Advanced Shape Transfer**
3. The settings and general setup is similar to the Window version just in the form of groups and optionally only transfers upon upload.

▶ **Video:** [](videos/advance-shape-transfer-component-manual-example.mp4)

<details>
<summary><b>Shrink keys: how each base's are found</b></summary>

Shrink keys pull the body in so it stays hidden under clothing. The transfers keep them at 0 while measuring: a shrink key left on would fit the clothing to a body that is pulled in, so on the real body the clothing sinks in and clips.

You can still transfer one: tick it in **Transfer Shapes**, for stockings or tights that should hide along with the body. **All** leaves them unticked.

In **Active Shapes ▸ Auto**, the **Shrink keys** row has two buttons, both on by default:

| Button | Finds shrink keys | Example |
|---|---|---|
| **Name** | Named "shrink", or under a divider that says "Shrink", 縮, "Delete" or 貫通, up to the next divider | `Shrink_Hip`; `==Shrink_____縮ませる==` then `Neck_____首`, `Chest1_____胸_首元`, … |
| **Shape** | By what they do: ten or more blendshapes in a row that each pull a body part in, whatever their names, and any other blendshape on that body that collapses a part | Airi's `Upper arm_L`, `Knee_L`; Milfy's `Toe`; Sio's `OFF_Chest_1` |

A divider is a blendshape that only names a section, like `--------Shrink--------`, `=Shrink=` or `────Shrink────`. Dividers and empty blendshapes (ones that move nothing) are skipped: they are not listed and never copied.

Both were checked on 25 bases: together they find the shrink keys of every one, and catch no body slider such as *Breast_small* or *HighHeels*. Turn one off if it ever keeps a shape at 0 that you need on.

In **Transfer Shapes** a shrink key's row says **shrink key**. **Copy From the Scene…** counts them as *shrink keys left at 0*.

**When a base does it differently:**

| What you see | What to do |
|---|---|
| A base's shrink keys are not found | They count as ordinary blendshapes. Keep them out of **Active Shapes**: set them to 0 in the body's Inspector before **Generate**, or switch to **Manual**. Report the base's name ([Report a bug](problems.md#report-a-bug)). |
| A body slider is taken for a shrink key, so it stays at 0 while measuring | Tick it in **Transfer Shapes** to transfer it anyway. To have it on while measuring, turn off the **Shrink keys** button that found it (**Name** or **Shape**), or switch **Active Shapes** to **Manual**. Report it either way. |

</details>
