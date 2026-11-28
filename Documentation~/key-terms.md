# Key Terms

[Documentation](README.md) · Key Terms

## Key terms

| Term | Meaning |
|---|---|
| **Mesh** | The 3D geometry of an object (vertices connected into faces). |
| **Vertex** *(plural: vertices)* | A single point on a mesh. |
| **Face** | A flat surface between vertices. |
| **Blendshape** or **Shape** | A stored mesh deformation driven by a 0–100 slider (called a *shape key* in Blender). The word "Shape" can also be used interchangeably. |
| **Weights** | How strongly each bone moves each vertex. |
| **Clipping** | The body showing through the clothing. |
| **Renderer** | The *Skinned Mesh Renderer* component that displays a mesh on the avatar. |
| **UVs** | How a mesh's vertices map onto its 2D texture image. |
| **Source / Target** | **Source**: the mesh you copy from (usually the body). **Target**: the mesh you copy to (usually clothing). |
| **Target root** | The outfit (or avatar) whose child meshes are listed as targets. |
| **Active Shapes** | Blendshapes kept on while a transfer measures clothing on the body (**Auto**, the default, reads the scene's sliders; **Manual** uses the shapes you tick). |
| **Shrink key** | A blendshape that pulls part of the body inward so it stays hidden under clothing. The transfers keep them at 0 while measuring; how each base's are found is at the end of [Advanced Shape Transfer](advanced-shape-transfer.md). |
| **Mask** | A vertex group painted in the Mesh Editor to limit which part of a mesh a transfer changes. |
| **Build** | What the VRChat SDK runs when you click *Upload* or *Build & Test*. |
