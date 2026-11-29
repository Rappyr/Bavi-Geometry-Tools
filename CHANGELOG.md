# Changelog

Changes to Bavi-Geometry that users notice, newest first. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [2.1.2] - 2026-11-29

**Updating is highly recommended: this release fixes the Mesh Editor's symmetry.** An unnoticed change made before
2.1.0 stopped asymmetric details from being mirrored correctly. On a mesh that is not an exact mirror (an asymmetric
outfit, a model exported slightly off center), the mirrored side moved the wrong points, missed some, or was not
painted at all.

### Fixed

- Mesh Editor, symmetry (Grab, Elastic Grab, Undo Brush, Shape Erase, Shape Smooth, the weight brushes and
  proportional editing): the mirrored side now moves exactly where the mirror image of the stroke lands. Before, a
  point without an exact partner took the nearest point within half an edge, which tore, creased, skipped points or
  made spikes. A part with nothing across the center line (one strap of a pair, a pocket) now follows the stroke.
  Where the brush and its mirror overlap on the center line, they average (Center Line Soft); Undo Brush and Shape
  Erase take the stronger side once.
- Mesh Editor, Connected Only with symmetry on (Grab, Elastic Grab, proportional editing): the mirror no longer moves
  other parts. A chain or tie lying on a shirt moved bits of the shirt around it, which looked spiky. The mirror now
  moves only the part pressed and its mirror image (a left strap moves the right strap).
- Gradient and Line Fill with symmetry: a point without an exact partner takes the fill's value at its mirror image.
  With several meshes, the side you press decides for every mesh, so a separate mesh on the other side (the second
  leg strap) takes the mirror instead of the fill as drawn. Flood Fill finds the mirrored island at the clicked
  point's mirror image, and only fills an island that mirrors the clicked one.
- Weight painting over several meshes: a mesh without the painted group (a strap weighted only to its own leg) was
  skipped by every weight tool except Draw, its mirrored half included. **Add missing bone groups** (Mesh Editor
  Settings, on by default) now works for every weight tool: Draw, Smooth, Average, Smooth All, Restore, Gradient,
  Line and Flood Fill. With Symmetry X it also adds the partner bone's group, on one mesh too. Ctrl+Z removes the
  groups it added and Ctrl+Y brings them back; a group taken back no longer marks a mesh as changed.
- Average and Average All over several meshes now average everything under the brush, not each mesh on its own: a
  strap lying on the body blends with the body. Average All gives a mesh the bones it lacks (when its skin lists
  them), so the strap can take the body's blend.
- Paint Restore takes a group that was added after the restore point back to zero, so the mesh's own bones come back
  with Auto-normalize on.
- The "Pose not mirrored" note can judge meshes that have few exactly mirrored points.

### Changed

- Paint Restore restores every unlocked bone group under the brush, so Auto-normalize no longer fights it (a lone 1
  left by a fill used to stay). Shift+Restore restores only the painted group. With a mask painted it is the other
  way round, as before.
- Select Mirror and the vertex group commands Flip, Mirror Across and Copy Mirrored pair only points that mirror
  exactly. On a mesh that is not an exact mirror, a point without an exact partner keeps its selection or its weights.
- The package no longer carries the documentation's pages and pictures (`Documentation~`): Documentation… opens the
  website's page, https://rappyr.github.io/Bavi-Geometry-Tools/, also when offline (before, offline opened a local
  copy without the videos).

## [2.1.1] - 2026-11-28

### Fixed

- Mesh Editor, weight painting with symmetry: where a stroke and its mirror meet near the center line, the mirrored
  side no longer wins. Left and right bones now blend there (equal on the center line), and a center bone such as Hips
  is painted once, not twice.
- Mesh Editor, Gradient, Line and Flood Fill with symmetry: the mirrored side is now an exact mirror image. Line's
  mirror no longer comes out wider; vertices on the center line take both bones; Gradient and Line follow
  Auto-normalize; Flood Fill gives the mirrored island its own bone at full value, splits an island that crosses the
  center line (and Shift's whole mesh) into left and right, and fills a center bone once.
- Unity 6: the remove button on the Advanced Shape Transfer Viewer's rows logged "Unable to load the icon:
  'winbtn_win_close'" (Unity 6 no longer has that icon).

## [2.1.0] - 2026-11-28

The first public release, as **Bavi-Geometry Tools** (the package id stays `com.bavi.geometry`).

- The documentation is a website: https://rappyr.github.io/Bavi-Geometry-Tools/ (the Documentation… buttons in Unity
  open its pages; offline, the copy inside the package).
- `GeometrySolvers.dll` is compiled from the source in this repository by GitHub Actions, with a build attestation you
  can check (README, "Where the DLL comes from").
- The Blender add-on is also its own download on each release page (`bavi-blender-addon-<version>.zip`).
- Install with VCC from its own listing: https://rappyr.github.io/Bavi-Geometry-VPM/

### Added

- Restore to Original, in every transfer window and the component: puts the ticked meshes back on the mesh of the
  model file, from before any change, after a short list that says which meshes cannot go back and why. One Ctrl+Z
  undoes it; nothing is deleted.
- Advanced Shape Transfer: a window (Generate, compare in the Viewer, Apply, Revert Last Run) and a component that runs at
  every upload. The component's Apply All Groups Now shows a short review first (the meshes and how many shapes each
  gets), and its result is what the upload makes. Groups can be chained (body → shirt, then shirt → jacket); a ticked
  shape that is not on its source is named instead of skipped silently.
- Advanced Shape Transfer: presets (Default, Smooth, Breasts, Breasts Center Smoothed, Skin-Tight) in the window and
  each component group; lengths shown in centimeters or millimeters. The component is named Bavi Advanced Shape
  Transfer, so a search for "Bavi" finds it.
- Active Shapes on Auto (from the scene) include the shapes a Modular Avatar Shape Changer turns on, by outfit: the outfits a
  transfer writes count as worn, the avatar's other outfits do not, at upload too. Modular Avatar 1.18 and 1.19 are both
  read.
- The Advanced Shape Transfer component has an on/off checkbox in its header, as Unity 6 gives every component:
  unticked, the upload leaves it out, as with Run at Build Off.
- Advanced Shape Transfer: Legs Spread (off by default), so clothing between the thighs follows its own leg; Smooth far
  from the source with a start and a full-strength distance on one slider, measured to the body's surface; the viewer's
  View menu shows how each vertex got its offset, its distance to the body and what the smoothing moved. Weight
  Transfer's Anchors view is now Copied or Filled In.
- Simple Shape Transfer, Weight Transfer (for advanced users), Shape Toggle Setup, Export to Blender (experimental)
  with its Blender add-on.
- Simple Shape Transfer: Generate, look at the shapes on the target in the viewer, then Apply…, as in the other
  transfers. How the two meshes matched is shown right under them.
- Active Shapes, in both transfers: which blendshapes of the body and of each outfit are on while a transfer measures
  (every other is at 0), filled from the scene in one go. Shrink keys stay at 0. On Auto, the Shrink keys row finds them by Name (dividers
  such as `==Shrink==`, `=Shrink=` or `────Shrink────` and the shapes under them) and by Shape (ten or more shapes in a row
  that each pull a body part in, toes and feet included, and any other shape that collapses a part of that body), both on
  by default. Empty blendshapes and dividers are no longer listed. A shrink key ticked in Shapes is transferred, for stockings that hide along with the body.
  Advanced Shape Transfer components saved before keep their result: Shape starts off in them, and a shrink key
  they had ticked (which was skipped) is unticked.
- Advanced Shape Transfer: Outfit as one mesh (on by default) processes an outfit's meshes together, so seams between
  them stay closed; the Viewer leaves meshes out of a transfer with one click.
- Weight Transfer: Generate and Apply, with a Viewer (how each vertex got its weights, bone weights, what each step
  changed, clipping in test animations, with Full range of motion one click away), and a warning when the outfit names
  the body's bones differently or lacks bones the body's weights use (the bones named, in the Bones card, which lists only
  the bones the meshes' weights use; missing toe joints that fall back to a toe bone are only noted). Four presets:
  Default, Smoother, Smoothest and Skin-Tight. The Auto anchor distance is never below 5 mm, so clothing on the skin
  copies the body's weights instead of being filled in. Center smoothing (on by default) evens the weights out where
  clothing crosses the center line; Keep weights on their side (on by default) removes the other leg's weight from a
  trouser leg's inner face, and leaves clothing that spans both sides (a crotch) with the weights it got; the tear check (on by default) and the normal check fill in matches that jump
  between body parts. The Viewer stays smooth on outfits of 300,000 vertices. For gloves: **Lock** (Hands and Fingers by default) keeps the weights of
  the bones you choose (Fingers, Hands, Toes, or single bones) exactly as the outfit has them. The Viewer's finger tests (Fist, Fingers spread,
  Fingers curl one at a time) show a glove's fingers moving, and *Hands bend and turn* tests its wrist. Full range of motion
  moves every joint: the upper arms, wrists, forearms, fingers, head, toes and ankles too.
- A mask in both transfers writes where it is painted (Invert: where it is not), as its row says.
- The Mesh Editor: brushes, weight painting, blendshape editing, selection, typed moves, symmetry, delete, separate,
  split and join. Its window shows how to start: select meshes in the Hierarchy, then press Tab in the Scene view.
- Weight painting: **Lock Selected** and **Lock Unselected** lock the group each mesh is painting, or every other group,
  on every mesh at once; with Sync groups by name on, a group's own lock follows on every mesh too. Shift with the
  Average brush (Average All) averages every unlocked bone group under the brush together, so a border between two
  bones blends in one stroke.
- Weight painting with X symmetry pairs each left bone with its right one by the humanoid rig, by name (`Left arm`,
  `Breast_L_Root`, `Hand.L`) where the two bones also sit mirrored, and by exactly mirrored places; an outfit's bones pair
  through the avatar it sits under. A bone with no partner, such as a pocket on one side, is not painted across; its row
  is marked, except on a mesh that lies on one side only (a strap per leg), where nothing is mirrored anyway.
  Sym ▾ → Bone Pairs: Strict (the default), By Name, Off.
- Editing several meshes, no weight group is painted until you choose one: each mesh shows zero weights instead of whatever
  group came first, and the painted group no longer jumps to another when rows are removed. Press **D** over the mesh to
  paint the strongest bone there (D again for the next). **Group Weights** on the toolbar cycles how the painted group is
  drawn: shaded faces and dots, dots only, or off to see the mesh's own material. Weight Info is now **Vertex Weights**.
- Editing several meshes, the Bones and Masks views show **One list**: a section for the avatar and one for each outfit,
  with one row per bone instead of a list per mesh. Clicking a row paints that bone on every mesh that uses it. An
  outfit's own bones follow only with Sync groups by name on. Switch it off in the options bar.
- Expand All and Collapse All above the mesh sections fold or open every mesh at once. Editing meshes of an avatar and
  its outfits, the Blendshapes lists sit under a heading for the avatar and one for each outfit, as in One list; a
  heading folds its meshes away. A heading's box ticks all its meshes and its ⋮ has Tick Only These Meshes; one search
  above the lists filters every mesh's shapes or groups at once. **Shift+D** shows the mesh under the cursor in the
  list, and D scrolls to the bone it picks. Options ▸ Sync Targets Within Each Heading keeps shape sync inside one
  avatar or outfit.
- A mesh exported as triangles with a few quads left now gets its quads guessed like the rest (an outfit's socks and
  shirt stayed triangles while its other meshes were guessed).
- With Auto-normalize on, lowering or removing a vertex's only bone weight shows a warning in the Scene view saying why
  it stays: no other bone has weight there to take it.
- Painting across several meshes, a mesh that has no group for the painted bone gets one when the stroke starts, if its
  skin uses that bone; a group the stroke leaves empty is removed again. Switch it off in Mesh Editor Settings ▸ Add
  missing bone groups.
- Files from a newer Bavi-Geometry are safe with an older one. When a later version changes how it stores mesh
  versions, masks or the Advanced Shape Transfer component, this version leaves those files as they are and does not
  run such a component; it says so and asks you to update. The Blender add-on (1.10.2) does the same with a shape values
  file, and never replaces one it cannot read. Files this version writes stay readable by every later one.
  Do not save an avatar's scene with an older Bavi-Geometry than the one that set it up: Unity then drops the settings
  the older version does not know.
- The Bavi-Geometry Guide (`Tools ▸ Bavi-Geometry ▸ Guide`): what you see or want, each opening its documentation page,
  and every tool to open; and a help card in the main tool windows.
- A walkthrough in Advanced Shape Transfer, its component, Simple Shape Transfer and Weight Transfer: the first time
  one opens, each step outlines the field it is about, with a bubble saying what to do, and moves on by itself as you
  fill it in. **Walk Me Through** starts it again: on the Meshes header in the windows, on the Run at Build bar in the
  component.
- Active Shapes' two modes are named **Auto** (the scene's sliders) and **Manual** (the shapes you tick).
- A body shape on in Active Shapes and ticked in Shapes to Transfer stays on, and is transferred inverted: for clothing
  made for it (tights made for heels), the clothing gets `<shape>_inverted` at the shape's weight (a heel at 45 stays 45),
  which takes it back to the body with the shape at 0. A mesh with its own shape of that name keeps it and gets none. For a shape that is off, choose Transfer
  Inverted in its ⋮ in Shapes to Transfer (measured at 100). Components saved with it are data version 9; an older Bavi-Geometry does not run them and says so.
- A new component group starts with no target meshes (Chosen Meshes and a Name Pattern): drop the outfit's meshes in,
  or pick them.
- User documentation in `Documentation~`.
