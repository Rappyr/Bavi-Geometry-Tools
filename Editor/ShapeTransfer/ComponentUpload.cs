#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// THE UPLOAD'S TRANSFER, on the SDK's copy of the avatar: every enabled group of every component, in order, on
    /// in-memory meshes. <see cref="ShapeTransferBuildHook"/> calls it (it needs the VRChat SDK); tests call it without.
    /// It never stops an upload: what did not run, and why, comes back as lines for one warning at the end.
    ///
    /// | Rule | Why |
    /// |---|---|
    /// | Each group's request is built at its turn (<see cref="ShapeTransferService.RequestAtItsTurn"/>), after the groups before it have written | A chain of groups (Body → Shirt, then Shirt → Jacket) reaches its last mesh (2.1.0, page 47, M-1). Until then every request was built first, and the second group read the Shirt before the first had written to it |
    /// | Each group runs as one request with its own settings, shapes and Outfit as one mesh | The owner: each group is "processed a specific way ... and processed as one to avoid clipping" |
    /// | Each target's mesh is noted before any group writes, for the masks | A mask file is kept with the mesh the user painted on (2.1.0, a test: the upload ran a second group unmasked) |
    /// | A ticked shape not on its source at its group's turn, and a group that does not run, are named | Nothing is left out without a word (M-2) |
    /// | A component saved by a newer Bavi-Geometry is left out, and named | Its settings may mean something else there (<see cref="ShapeTransferUpgrade.NewerProblem"/>, Docs/48) |
    /// | A component unticked in its header is left out, as with Run at Build Off | Unity 6 draws the checkbox on every component; unticking it did nothing (U6-4, 2026-11-20) |
    /// </summary>
    internal static class ComponentUpload
    {
        /// <summary>
        /// Run the components on <paramref name="avatar"/>. <paramref name="progress"/> (label, 0..1) returns true to cancel
        /// the rest; null runs without. Returns the lines for the end warning.
        /// </summary>
        internal static List<string> Run(GameObject avatar, IReadOnlyList<ShapeTransferComponent> components, Func<string, float, bool> progress)
        {
            var notes = new List<string>();
            var running = new List<ShapeTransferComponent>();
            foreach (ShapeTransferComponent component in components)
            {
                if (component == null) continue;
                if (!component.enableAtBuild)
                {
                    Debug.Log($"[Shape Transfer] Skipping '{component.gameObject.name}': build generation disabled.");
                    continue;
                }
                // Unticked in its header: off, as Run at Build Off (U6-4, 2026-11-20; Unity 6 draws the checkbox on every component).
                if (!component.enabled)
                {
                    Debug.Log($"[Shape Transfer] Skipping '{component.gameObject.name}': the component is off (its checkbox).");
                    continue;
                }
                // Saved by a newer Bavi-Geometry: its settings may mean something else there, and nothing reviews an upload (Docs/48).
                string newer = ShapeTransferUpgrade.NewerProblem(component);
                if (newer != null)
                {
                    notes.Add(newer);
                    continue;
                }
                ShapeTransferUpgrade.Apply(component, recordUndo: false);   // an older component's data, on the build's copy (2.0.98)
                running.Add(component);
            }

            Dictionary<SkinnedMeshRenderer, Mesh> maskMeshes = MeshesBeforeAnyGroup(running, avatar);

            bool cancelled = false;
            foreach (ShapeTransferComponent component in running)
            {
                int ran = 0;
                for (int g = 0; g < (component.groups?.Length ?? 0); g++)
                {
                    TransferGroup group = component.groups[g];
                    if (group == null || !group.enabled) continue;
                    if (cancelled)
                    {
                        notes.Add($"'{ShapeTransferService.GroupLabel(group, g)}': not run (Cancel)");
                        continue;
                    }
                    TransferRequest request = ShapeTransferService.RequestAtItsTurn(group, g, component, avatar, isBuildMode: true, notes);
                    if (request == null) continue;
                    ran++;
                    string source = request.SourceRenderer.name;
                    request.MaskMeshOverrides = maskMeshes;
                    if (progress != null)
                        request.Progress = (target, done) =>
                        {
                            if (progress($"{source} → {target}", done)) cancelled = true;
                            return cancelled;
                        };
                    TransferResult result = ShapeTransferService.Execute(request);
                    int totalShapes = 0;
                    foreach (TargetTransferResult r in result.Results) totalShapes += r.ShapesWritten;
                    if (result.Success)
                        Debug.Log($"[Shape Transfer] Done: {result.Results.Count} mesh(es), {totalShapes} shape(s) transferred in {result.ElapsedMs}ms.");
                    else
                        notes.AddRange(result.Failures);
                }
                if (ran == 0) Debug.LogWarning($"[Shape Transfer] No transfer group ran on '{component.gameObject.name}'.");
            }
            return notes;
        }

        /// <summary>
        /// Every target renderer of every enabled group, with the mesh it shows before any group writes: the meshes the masks
        /// are read from (and, in Apply, what Revert puts back).
        /// </summary>
        internal static Dictionary<SkinnedMeshRenderer, Mesh> MeshesBeforeAnyGroup(IEnumerable<ShapeTransferComponent> components, GameObject avatar)
        {
            var meshes = new Dictionary<SkinnedMeshRenderer, Mesh>();
            foreach (ShapeTransferComponent component in components)
            {
                if (component?.groups == null) continue;
                foreach (TransferGroup group in component.groups)
                {
                    if (group == null || !group.enabled || group.sourceRenderer == null) continue;
                    foreach (TargetInfo t in ShapeTransferService.ResolveGroupTargets(group, avatar))
                        if (t?.Renderer != null && !meshes.ContainsKey(t.Renderer)) meshes[t.Renderer] = t.Renderer.sharedMesh;
                }
            }
            return meshes;
        }
    }
}
#endif
