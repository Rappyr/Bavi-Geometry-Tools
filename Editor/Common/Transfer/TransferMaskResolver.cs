using BaviGeometry.Common;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace BaviGeometry.Common
{
    /// <summary>
    /// Per-target resolver that converts a <see cref="TransferMaskSpec"/> into
    /// the unwelded <c>float[targetVertexCount]</c> that
    /// <see cref="WeightTransferService"/> and friends already consume.
    /// </summary>
    /// <remarks>
    /// The transfer solvers take masks per render (split) vertex. The groups come from
    /// <see cref="VertexGroupAsset.Read"/>, which already gives one weight per split vertex:
    /// a schema 2 file stores them so, and a schema 1 file (one weight per welded vertex) is
    /// spread through the weld it was painted in. Until 2.0.30 this resolver rebuilt that weld
    /// itself, as the Blender export did; now one resolver serves every reader.
    /// </remarks>
    public static class TransferMaskResolver
    {
        /// <summary>
        /// Resolve <paramref name="spec"/> against <paramref name="renderer"/>.
        /// Returns an unwelded mask array of length <c>renderer.sharedMesh.vertexCount</c>,
        /// or <c>null</c> when the mask is missing / mismatched / empty.
        /// </summary>
        public static float[] Resolve(SkinnedMeshRenderer renderer, TransferMaskSpec spec, bool verbose)
        {
            if (renderer == null || renderer.sharedMesh == null) return null;
            return Resolve(renderer.sharedMesh, renderer.name, spec, verbose);
        }

        /// <summary>
        /// Resolve <paramref name="spec"/> against an explicit <paramref name="mesh"/>.
        /// Use this when the renderer's current <c>sharedMesh</c> may differ from the
        /// mesh whose sidecar holds the painted mask (e.g. the BlendShape transfer
        /// pipeline reverts the renderer to its FBX-original mesh before solving,
        /// but the user painted the mask on the previously-generated lineage variant).
        /// </summary>
        public static float[] Resolve(Mesh mesh, string rendererLabel, TransferMaskSpec spec, bool verbose, bool quiet = false)
        {
            if (mesh == null) return null;
            if (spec == null || string.IsNullOrEmpty(spec.MaskName)) return null;

            string meshPath = UnityEditor.AssetDatabase.GetAssetPath(mesh);
            string meshLabel = string.IsNullOrEmpty(meshPath) ? mesh.name : $"{mesh.name} @ {meshPath}";
            string rendererName = string.IsNullOrEmpty(rendererLabel) ? mesh.name : rendererLabel;
            // The one resolver (VertexGroupAsset.Read): the file the mesh's version record names,
            // or the lineage's shared schema 1 file, checked against this mesh and spread onto its
            // split vertices. A file that does not fit is refused there, with the reason.
            VertexGroupLoad load = VertexGroupAsset.Read(mesh);
            if (load.Refused)
            {
                if (!quiet) Debug.LogWarning(
                    $"[TransferMask] '{rendererName}': mask '{spec.MaskName}' unavailable: {load.Problem}. " +
                    "Re-paint the mask on the current mesh asset.");
                return null;
            }
            if (!load.Loaded)
            {
                if (!quiet) Debug.LogWarning(
                    $"[TransferMask] '{rendererName}': no vertex groups found for mesh '{meshLabel}' " +
                    $"— mask '{spec.MaskName}' unavailable. " +
                    "Paint the mask on this exact mesh asset, or run the transfer once to " +
                    "generate a versioned mesh whose group file carries forward.");
                return null;
            }

            VertexGroupAsset.SerializedGroup match = null;
            int maskGroupCount = 0;
            var availableMaskNames = new System.Collections.Generic.List<string>();
            foreach (var sg in load.Groups)
            {
                if (sg == null) continue;
                if (sg.Type != VertexGroupType.Mask) continue;
                maskGroupCount++;
                if (!string.IsNullOrEmpty(sg.Name)) availableMaskNames.Add(sg.Name);
                if (sg.Name == spec.MaskName) { match = sg; break; }
            }
            if (match == null || match.Weights == null || match.Weights.Length == 0)
            {
                if (!quiet) Debug.LogWarning(
                    $"[TransferMask] '{rendererName}': mask '{spec.MaskName}' not found in " +
                    $"the groups of '{meshLabel}' ({maskGroupCount} mask group(s) present: " +
                    $"[{string.Join(", ", availableMaskNames)}]).");
                return null;
            }

            int n = mesh.vertexCount;
            var unwelded = new float[n];
            float[] perSplit = match.Weights;   // one per split vertex: Read checked the length

            // Diagnostic counters: how many painted vs total vertices.
            int paintedSplit = 0;
            for (int v = 0; v < n; v++)
                if (perSplit[v] > 0f) paintedSplit++;

            // Mask semantic (2.1.0, glove-finger build; the owner: "consistent with wording and functionality"): the painted
            // region is WRITTEN, as the Mask row and the vocabulary say ("limits where the transfer writes"); the rest keeps
            // what it has. Until then the code did the opposite (painted = kept) and the tooltips said this.
            // Convention used downstream (the transfer amount):
            //   mask[v] == 0  → fully keep existing weights / shape (fast lock path)
            //   mask[v] == 1  → fully transfer
            //   mask[v] ∈ (0,1) → soft blend: lerp(existing, transferred, mask[v])
            // The painted brush strength is the transfer amount. We snap to the endpoints with
            // small epsilons so soft-brush edges of 0.001 don't waste a blend
            // and so unpainted verts hit the strict mask<=0 lock.
            // Invert: written where NOT painted (the painted vertices keep what they have).
            const float SnapEps = 1e-3f;
            int lockedUnwelded = 0;   // mask == 0 (kept)
            int blendedUnwelded = 0;  // mask ∈ (0, 1) (soft blend)
            for (int v = 0; v < n; v++)
            {
                float src = Mathf.Clamp01(perSplit[v]);
                float transferAmt = spec.Invert ? (1f - src) : src;
                if (transferAmt <= SnapEps) { transferAmt = 0f; lockedUnwelded++; }
                else if (transferAmt >= 1f - SnapEps) transferAmt = 1f;
                else blendedUnwelded++;
                unwelded[v] = transferAmt;
            }

            if (quiet) { }
            else if (verbose)
            {
                Debug.Log(
                    $"[TransferMask] '{rendererName}': mask '{spec.MaskName}' resolved — " +
                    $"{paintedSplit}/{n} vertices painted ({load.FoundThrough}), " +
                    $"{n - lockedUnwelded - blendedUnwelded}/{n} written, {lockedUnwelded}/{n} kept, " +
                    $"{blendedUnwelded}/{n} soft-blend" +
                    (spec.Invert ? " (inverted: written where not painted)" : "") + ".");
            }
            else
            {
                // Always log the headline — masking is a destructive setting
                // and the user needs visible confirmation it actually fired.
                Debug.Log(
                    $"[TransferMask] '{rendererName}': '{spec.MaskName}' " +
                    $"writes {n - lockedUnwelded - blendedUnwelded}/{n}, keeps {lockedUnwelded} (+{blendedUnwelded} blended)" +
                    (spec.Invert ? " (inverted: written where not painted)" : "") + ".");
            }

            return unwelded;
        }
    }
}
