# Bavi Shape/Weight Import — Blender add-on

Companion to the Unity package **Bavi-Geometry**. It reads the export written by
*Tools ▸ Bavi-Geometry ▸ Export to Blender* (**Export JSON…**), **auto-aligns** the exported mesh
onto a mesh you are already working on, and **transfers** its shape keys / vertex groups onto it.

One-directional only (Unity → Blender). Nothing is written back to Unity.
**Exception:** *Shape Values* (§ 5) are bidirectional — Blender can save preset files that
Unity imports back.

Experimental: it may change in a later version. License: GPL-3.0-or-later, with the package.

## Files

Each export produces **two files that must stay together**:
- `name.bavimesh.json` — manifest (metadata + offsets).
- `name.bavimesh.bin` — binary blob (positions/normals/uv/triangles/deltas/weights as
  little-endian `float32`/`int32`). Read with numpy for fast loads at 300k+ verts.

## Install

Requires **Blender 4.2 LTS or newer** (it still runs on 3.x via compatibility fallbacks, but
4.2+ is the supported/tested target).

1. Blender ▸ Edit ▸ Preferences ▸ Add-ons ▸ top-right drop-down ▸ *Install from Disk…* → pick `bavi_blender_import.py`,
   enable **"Bavi Shape/Weight Import"**.
2. Open the 3D Viewport sidebar (**N**) → **Bavi** tab.

## Use

The panel is five steps, top to bottom:

1. **Source** — set the **File** path to the `.json` and click **Load** (the `.bin` is found
   next to it). Pick the mesh from the **Mesh** dropdown. **Reload** re-reads the files from
   disk if you re-export them in Unity. **Import (standalone)** drops just the reconstructed
   mesh — at the origin by default, or (with the **Align by name** toggle beside it) aligned
   onto the scene object with the exact same name (skipped if there's no unique match) — handy
   for inspection. A collapsible **About** note at the top of the panel explains why the imported
   mesh has a broken vertex order / no quads.
2. **Target** — pick the Blender mesh that should receive the shapes/weights.
3. **Align** — click **Build & Align**. The add-on builds the source as a managed object in a
   **`BAVI Transfer`** collection and computes the transform that overlays it onto the target,
   then reports a **residual** (`excellent` / `good` / `rough` / `poor`):
   - **Match Scale** (on) solves a uniform scale — handles cm/m unit mismatches.
   - **Snap Exact** (on) prefers an exact axis-aligned rotation + clean scale when the target
     is an FBX/import of the same asset, landing on values like `rot -90,0,0 · scale 1,1,1`
     instead of a noisy near-identity; falls back to a free fit otherwise.
   - **Refine** (on) runs ICP after the coarse fit — handles non-axis-aligned rotations.
   - **Re-detect** recomputes the fit against the current target (no rebuild).
   - **Unlock & adjust** unlocks the source so you can nudge it by hand, then re-lock.

   The status line and the **console** print the full result — mode (`axis-snapped` /
   `icp-snapped` / `icp-free`), the decomposed rotation/scale/position, and the residual — so
   the alignment is never a black box. The overlay is a depth-tested wireframe (edges poking
   through the target = surface clipping).
4. **Transfer** — pick a match mode + Shapes/Weights and click **Transfer**:
   - **Position** *(default)* — nearest source vertex in world space; exact once aligned.
     **Tolerance** only *gates* whether that nearest match is accepted (else the target vertex is
     left unmapped) — it never changes which vertex is picked, so a clean match is unaffected; it
     only matters where geometry differs. Auto-seeded to `max(2 × residual, 1e-5)`.
   - **UV** — match by UV. Use only when the UVs are clean (not stacked / abnormal).
   - **Vertex Order** — 1:1 by index; identical export only (see *Vertex counts*).

   The Transfer box holds both buttons — **Transfer (single)** and **Match & Transfer All by
   Name** — and they share these options:
   - **Shapes / Weights** — which data to transfer (shapes, weights, or both).
   - **Overwrite Shapes** *(off by default)* — when off, a target shape key with the same name is
     **skipped** (no `.001` duplicates); when on, it's **replaced in place**. (Vertex groups are
     always overwritten regardless.)
   - **Remove Source After Transfer** *(on by default)* — deletes the aligned overlay object(s)
     and the empty `BAVI Transfer` collection once done. Turn off to keep the overlay.

   Results show in a **popup** (and the console).
5. **Shape Values** — export / import blendshape slider values between Unity and Blender via a `.bsvalues.json` preset file. This is *values only* (the float slider values 0–100 in Unity / 0–1 in Blender), not geometry.
   - **Object** — pick a mesh that has shape keys.
   - **File** — path to the `.bsvalues.json` file.
   - **Load** reads the file and populates a **Preset** dropdown.
   - **◄ / ►** cycle through presets and auto-apply values to the selected object.
   - **Apply** applies the selected preset without cycling.
   - **Save Current** saves the object's current shape key values as a new named preset
     (appends to the file; creates the file if it doesn't exist).
   - **Delete Preset** (trash icon) removes the selected preset from the file.
   - **Reset All** sets every shape key value to 0.
   - **Include zeros** toggle — when off, zero-value shapes are omitted when saving.
   - Values are stored in Unity's 0–100 scale in the file; Blender converts to/from its own
     0–1 range automatically.

   On the **Unity** side the same presets are accessible in two places:
   - A **Skinned Mesh Renderer**'s ⋮ menu → *Bavi-Geometry ▸ Export Shape Values…* /
     *Import Shape Values (Last Preset)…* / *Reset All Shape Weights*.
   - The **Export to Blender** window's **Shape Values (presets)** foldout.

**Batch (match by name).** **Match & Transfer All by Name** does steps 2–4 in one click for
every mesh in the export: it finds the scene object with the **exact same name** and runs Build &
Align + Transfer onto it (using the same Match/Shapes/Weights/Overwrite options). A mesh with no
matching object — or more than one — is skipped with the reason. Matching is exact (no
case-folding / fuzzy), so rename objects to match, or use the single-mesh flow for the odd ones out.

## What transfers

| Channel | Becomes in Blender | Notes |
|---|---|---|
| Blendshapes | Shape keys (position-only) | Normals recomputed by Blender. **Transferred.** |
| Bone weights | Named vertex groups | Keyed by bone name from Unity. **Transferred.** |
| Normals | Custom split normals + smooth shading | Avoids the faceted look. |
| UV0–UV7 | UV layers (`UVMap`, `UV1`..`UV7`) | All populated channels. **Reconstruction only.** |
| Vertex colors | Color attribute | RGBA, per face-corner. **Reconstruction only.** |
| Materials | Material slots + per-face index | Submesh boundaries preserved. **Reconstruction only.** |
| Mask / custom groups | Named vertex groups | From the mesh's editor sidecar. **Reconstruction only.** |

"Transferred" channels land on the target during **Transfer**; "reconstruction only" channels
are rebuilt on the imported/source mesh (Import or Build & Align) but are not mapped onto a
different target.

## How alignment works

The exported source and your Blender target are the **same garment geometry**, but the vertex
order is scrambled (Unity split/weld), the UVs may be unreliable, and the rotation/scale offset
is unknown. **Build & Align** treats this as a point-set registration: it aligns centroids,
matches scale, and picks the rotation that minimizes nearest-neighbor distance (from the 24
axis-aligned candidates plus PCA principal-frame candidates). When the target is an FBX/import
of the same asset, **Snap Exact** locks that to a clean transform (exact 90° rotation, snapped
scale like 1.0) instead of a noisy near-identity; otherwise it refines with ICP. The
**residual** tells you whether the fit is trustworthy — a **poor** residual means the target is
probably wrong, not that you need to fiddle. Because the source object IS the alignment, you can
also **Unlock & adjust** it manually if needed; **Re-detect** re-runs the auto-fit.

## Why the vertex count differs (Unity vs Blender)

A Unity mesh stores **render vertices** — a point is split at every UV seam, hard edge,
and material boundary — so a model that is ~154k points in Blender shows ~238k in Unity.
They're the **same mesh**; Blender just keeps UVs/normals on face-corners instead of
duplicating vertices.

The Unity exporter's **"Weld vertices (match Blender count)"** option (default on) merges
those duplicates so the reconstructed mesh has Blender's ~154k count, with UVs and hard
edges preserved (they're carried per face-corner). Even welded, the *index order* still
differs from a Blender FBX import, so **Vertex Order matching remains unreliable** — use
**Position** (the default) or **UV**.

## Limitations

- Skinned meshes only on the Unity side. UV0–UV7, vertex colors, materials (submesh slots),
  and mask/custom vertex groups are included for reconstruction only (rebuilt on import,
  not mapped onto a different target). Tangents are not carried (Blender recomputes them from
  UV0 + custom normals).
- Batch matching is **exact name** only (no normalization/fuzzy); unmatched or ambiguous meshes
  are skipped with a reason. Re-running a transfer onto a target that already has the shape keys
  **skips** them by default (enable **Overwrite Shapes** to replace) — no `.001` duplicates.
- Old schema-4/5 exports still load (they simply lack the newer channels + the `binBytes`
  integrity stamp); re-export to pick those up.
- Alignment + Position matching build Python KD-trees; very large meshes take a few seconds.
