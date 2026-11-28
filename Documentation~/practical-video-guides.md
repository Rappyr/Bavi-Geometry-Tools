# Practical Video Guides

[Documentation](README.md) · Practical Video Guides

**A collection of Video Guides that fixes real problems you may encounter**

- Disclaimer: There are multiple ways you can go about fixing issues the methods demonstrated in this video may not be 100% applicable to every circumstance. I cannot guarantee that the videos you watch are going to be the same issues you encounter.
- Each header lists the rough approximate skill range, some aspects might be beginner friendly while weight painting and so forth would require more of a complex understanding depending on the scenario.

## [Beginner] Fixing Clipping by Sculpting with the Grab brush

1. Select the clothing object in the Hierarchy.
2. Move your mouse over the Scene view and press **Tab** to open the **Mesh Editor**.
3. Press **1** for **Grab** (or **2** for **Elastic Grab** for a wider, softer pull).
4. Press **F**, move the mouse to size the brush circle, and click to set it.
5. Drag the clipping area outward over the body (**Ctrl+Z** undoes a stroke).
6. Press **Tab** again, review the changes, and click **Save Ticked & Exit**.

- In this video the outfit has **Clipping** with the base body for whichever clear reason, and we fix it with the **Grab brush**. Generally if the outfit is clipping because it is **missing** a Shape I'd recommend **Advanced Shape Transfer**

▶ **Video:** [Push clipping clothing out with the Grab brush's Push/Pull](videos/push-clipping-out.mp4)

## [Beginner-Advanced] Fixing Clipping Breasts by transferring weights and manual clean-up

- In this video, we fix Clipping for breasts in which the original author of the outfit may have weighted it poorly or the weights matched a different breast shape such as Big/Small causing a difference of weights that clip when animated.
- It's worth noting that depending on the base and the outfit you will be presented with unique challenges when transferring or fixing weights. You must know that **Weight Transfer** isn't magic. It copies weights from the surrounding area, so where parts overlap (like breasts) or leave a gap, the result may need clean-up or a specific approach. I can't show you every scenario but I can at least show some.
- If transferring weights gets bad results or requires a lot of manual clean-up you might be better off doing it in Blender.

<!-- video: PVG-2 · Video fixing weights for an outfit when breasts are clipping. -->

## [Beginner-Intermediate] How to create and setup a custom body shape the full process.

- In this scenario we will go over the process of creating a few different shapes on the body then we will demonstrate how we set it up in the component as a toggle that is non-destructive.

<!-- video: PVG-3 · Create custom shapes and Transfer them to outfits. -->

## [Beginner] How to transfer shapes for stockings that are missing body shapes.

- For this scenario we will work with stockings that were originally stuck in the "Heeled" shape and generate an Inverted shape and Apply it. Then we will transfer the body shapes that are commonly used to the stockings.

<!-- video: PVG-4 · Transfer to Stockings -->
