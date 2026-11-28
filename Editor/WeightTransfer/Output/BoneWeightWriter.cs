using BaviGeometry.Common;
using System.Collections.Generic;
using System.IO;
using Unity.Collections;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.WeightTransfer
{
    /// <summary>
    /// Tracks the relationship between original and weight-transferred mesh assets.
    /// </summary>
    public class WeightMeshAssetMapping
    {
        public SkinnedMeshRenderer Renderer;
        public Mesh OriginalMesh;
        public Mesh GeneratedMesh;
        public string GeneratedAssetPath;
    }

    /// <summary>
    /// Converts a dense weight matrix back to Unity's sparse BoneWeight format,
    /// enforces the 4-bone-per-vertex limit with physics bone priority,
    /// and writes the result to a cloned mesh asset.
    /// </summary>
    public static class BoneWeightWriter
    {
        private const int MaxBonesPerVertex = 4;
        private const float MinBoneWeight = 0.001f;

        /// <summary>
        /// Write transferred weights to a new mesh asset: always a new version, through the safe
        /// writer (<see cref="SafeMeshWriter"/>), which never overwrites or deletes a file and
        /// carries the source's polygon and weld records and vertex-group file. Returns null when
        /// the write failed; the renderer is then left as it was.
        /// </summary>
        public static WeightMeshAssetMapping WriteWeights(
            SkinnedMeshRenderer targetRenderer,
            float[] denseWeights,
            int vertexCount,
            int boneCount,
            HashSet<int> lockedBoneIndices,
            string outputFolder = null,
            Mesh baseMesh = null)
        {
            Mesh originalMesh = baseMesh != null ? baseMesh : targetRenderer.sharedMesh;

            Mesh newMesh = Object.Instantiate(originalMesh);
            // The serialized mesh name stays on the source lineage's base (the writer names it
            // after the lineage it joins), so a transfer output is told from a Mesh Editor save
            // even when the file name carries a renderer tag.
            newMesh.name = LineageTransferOutput.ResolveMeshObjectName(originalMesh);

            ApplyWeightsToMesh(newMesh, denseWeights, vertexCount, boneCount, lockedBoneIndices);

            MeshWriteResult written = LineageTransferOutput.Write(newMesh, originalMesh, outputFolder,
                targetRenderer.gameObject.name, includeRendererTag: true, objectNamedAfterLineage: true,
                markAsTransferOutput: true, MeshOperation.Transfer);
            if (!written.Success)
            {
                Debug.LogError($"[Weight Transfer] '{targetRenderer.gameObject.name}' was not written: {written.Failure}");
                if (!EditorUtility.IsPersistent(newMesh)) Object.DestroyImmediate(newMesh);
                return null;
            }

            Undo.RecordObject(targetRenderer, "Weight Transfer");
            targetRenderer.sharedMesh = newMesh;

            return new WeightMeshAssetMapping
            {
                Renderer = targetRenderer,
                OriginalMesh = originalMesh,
                GeneratedMesh = newMesh,
                GeneratedAssetPath = written.Outputs[0].AssetPath
            };
        }

        /// <summary>
        /// Write transferred weights in memory without creating asset files.
        /// Used during VRChat build where the hierarchy is a temporary clone.
        /// </summary>
        public static Mesh WriteWeightsInMemory(
            Mesh baseMesh,
            float[] denseWeights,
            int vertexCount,
            int boneCount,
            HashSet<int> lockedBoneIndices)
        {
            Mesh newMesh = Object.Instantiate(baseMesh);
            newMesh.name = LineageTransferOutput.ResolveMeshObjectName(baseMesh);

            ApplyWeightsToMesh(newMesh, denseWeights, vertexCount, boneCount, lockedBoneIndices);
            return newMesh;
        }

        /// <summary>
        /// Put the renderer back on the mesh the transfer started from, only while it still shows
        /// this transfer's output and the cached-original guard allows it
        /// (<see cref="LineageTransferOutput.MayReturnTo"/>). The generated file is kept: files are
        /// never deleted (Docs/24, rule 7); a Mesh Editor version may have been made from it since.
        /// </summary>
        public static void Revert(WeightMeshAssetMapping mapping)
        {
            if (mapping?.Renderer == null || mapping.OriginalMesh == null) return;
            if (mapping.Renderer.sharedMesh != mapping.GeneratedMesh)
            {
                Debug.Log($"[Weight Transfer] '{mapping.Renderer.name}' no longer shows the transfer's output " +
                          $"'{mapping.GeneratedAssetPath}', so it was left as it is.");
                return;
            }
            if (!LineageTransferOutput.MayReturnTo(mapping.GeneratedMesh, mapping.OriginalMesh, out string why))
            {
                Debug.Log($"[Weight Transfer] '{mapping.Renderer.name}' keeps '{mapping.GeneratedMesh.name}': {why}.");
                return;
            }
            Undo.RecordObject(mapping.Renderer, "Revert Weight Transfer");
            mapping.Renderer.sharedMesh = mapping.OriginalMesh;
        }

        /// <summary>
        /// Convert dense weight matrix to sparse BoneWeight1 format and apply to mesh.
        /// Enforces 4-bone limit with preserved bones getting priority slots.
        /// Falls back to original mesh weights when a vertex has no valid transferred weights.
        /// </summary>
        private static void ApplyWeightsToMesh(
            Mesh mesh, float[] denseWeights, int vertexCount, int boneCount,
            HashSet<int> lockedBoneIndices)
        {
            var existingBoneWeights = mesh.GetAllBoneWeights();
            var existingBpv = mesh.GetBonesPerVertex();

            var allWeights = new List<BoneWeight1>();
            var bonesPerVertex = new byte[vertexCount];

            int existingIdx = 0;
            int notFinite = 0;
            for (int v = 0; v < vertexCount; v++)
            {
                int existingCount = (v < existingBpv.Length) ? existingBpv[v] : 0;
                int existingStart = existingIdx;
                existingIdx += existingCount;

                int offset = v * boneCount;
                // A NaN or an infinity is never written (2.1.0, page 45: "w < MinBoneWeight" is false for NaN, so it went
                // through, and a vertex skinned with NaN flies off): the vertex keeps its own weights.
                bool finite = true;
                for (int b = 0; b < boneCount && finite; b++)
                    if (float.IsNaN(denseWeights[offset + b]) || float.IsInfinity(denseWeights[offset + b])) finite = false;
                if (!finite) notFinite++;
                var vertWeights = finite
                    ? SelectTopBones(denseWeights, offset, boneCount, lockedBoneIndices)
                    : new List<BoneWeight1> { new BoneWeight1 { boneIndex = 0, weight = 1f } };

                if (vertWeights.Count == 1 && vertWeights[0].boneIndex == 0
                    && existingCount > 0)
                {
                    bool allZero = true;
                    for (int b = 0; b < boneCount && finite; b++)
                    {
                        if (denseWeights[offset + b] >= MinBoneWeight)
                        {
                            allZero = false;
                            break;
                        }
                    }

                    if (allZero)
                    {
                        vertWeights.Clear();
                        int copyCount = Mathf.Min(existingCount, MaxBonesPerVertex);
                        for (int w = 0; w < copyCount; w++)
                        {
                            var bw = existingBoneWeights[existingStart + w];
                            if (bw.weight >= MinBoneWeight)
                                vertWeights.Add(bw);
                        }
                        if (vertWeights.Count == 0)
                            vertWeights.Add(new BoneWeight1 { boneIndex = 0, weight = 1f });
                        // The kept weights sum to 1 again (2.1.0, W-2 bug 5): a fifth bone or a weight under the minimum left out
                        // made the vertex sum below 1, which skinning draws pulled off its place.
                        NormalizeKept(vertWeights);
                    }
                }

                bonesPerVertex[v] = (byte)vertWeights.Count;
                allWeights.AddRange(vertWeights);
            }
            if (notFinite > 0)
                Debug.LogWarning($"[Weight Transfer] '{mesh.name}': {notFinite} vertices had a weight that is not a number; they keep their own weights.");

            using (var nativeWeights = new NativeArray<BoneWeight1>(allWeights.ToArray(), Allocator.Temp))
            using (var nativeBpv = new NativeArray<byte>(bonesPerVertex, Allocator.Temp))
            {
                mesh.SetBoneWeights(nativeBpv, nativeWeights);
            }
        }

        /// <summary>Scales a vertex's kept weights to a sum of 1 (nothing to do on a zero sum).</summary>
        internal static void NormalizeKept(List<BoneWeight1> weights)
        {
            float sum = 0f;
            for (int i = 0; i < weights.Count; i++) sum += weights[i].weight;
            if (sum <= 0f || Mathf.Abs(sum - 1f) <= 1e-6f) return;
            float inv = 1f / sum;
            for (int i = 0; i < weights.Count; i++)
                weights[i] = new BoneWeight1 { boneIndex = weights[i].boneIndex, weight = weights[i].weight * inv };
        }

        /// <summary>
        /// Select the top bones for a single vertex, respecting the 4-bone limit.
        /// Preserved bones always get priority slots regardless of weight magnitude.
        /// </summary>
        private static List<BoneWeight1> SelectTopBones(
            float[] denseWeights, int offset, int boneCount,
            HashSet<int> lockedBoneIndices)
        {
            var result = new List<BoneWeight1>(MaxBonesPerVertex);

            // Phase 1: Add preserved bones first (they get guaranteed slots)
            int lockedSlots = 0;
            foreach (int pb in lockedBoneIndices)
            {
                if (pb >= boneCount) continue;
                float w = denseWeights[offset + pb];
                if (w < MinBoneWeight) continue;
                if (lockedSlots >= MaxBonesPerVertex) break;

                result.Add(new BoneWeight1 { boneIndex = pb, weight = w });
                lockedSlots++;
            }

            // Phase 2: Fill remaining slots with top non-preserved bones by weight
            int remainingSlots = MaxBonesPerVertex - lockedSlots;
            if (remainingSlots > 0)
            {
                var candidates = new List<(int bone, float weight)>();
                for (int b = 0; b < boneCount; b++)
                {
                    if (lockedBoneIndices.Contains(b)) continue;
                    float w = denseWeights[offset + b];
                    if (w < MinBoneWeight) continue;
                    candidates.Add((b, w));
                }

                candidates.Sort((a, b) => b.weight.CompareTo(a.weight));

                for (int i = 0; i < Mathf.Min(remainingSlots, candidates.Count); i++)
                    result.Add(new BoneWeight1 { boneIndex = candidates[i].bone, weight = candidates[i].weight });
            }

            if (result.Count == 0)
                result.Add(new BoneWeight1 { boneIndex = 0, weight = 1f });

            // Preserved-aware renormalization
            float lockedSum = 0f;
            float nonLockedSum = 0f;
            for (int i = 0; i < result.Count; i++)
            {
                if (lockedBoneIndices.Contains(result[i].boneIndex))
                    lockedSum += result[i].weight;
                else
                    nonLockedSum += result[i].weight;
            }

            float nonLockedBudget = 1f - lockedSum;
            if (nonLockedSum > 0f && nonLockedBudget > 0f
                && Mathf.Abs(nonLockedSum - nonLockedBudget) > 1e-6f)
            {
                float scale = nonLockedBudget / nonLockedSum;
                for (int i = 0; i < result.Count; i++)
                {
                    if (!lockedBoneIndices.Contains(result[i].boneIndex))
                        result[i] = new BoneWeight1 { boneIndex = result[i].boneIndex, weight = result[i].weight * scale };
                }
            }
            else if (lockedSum > 0f && nonLockedSum <= 0f)
            {
                if (Mathf.Abs(lockedSum - 1f) > 1e-6f)
                {
                    float invSum = 1f / lockedSum;
                    for (int i = 0; i < result.Count; i++)
                        result[i] = new BoneWeight1 { boneIndex = result[i].boneIndex, weight = result[i].weight * invSum };
                }
            }
            else if (lockedSum <= 0f)
            {
                float total = lockedSum + nonLockedSum;
                if (total > 0f && Mathf.Abs(total - 1f) > 1e-6f)
                {
                    float invSum = 1f / total;
                    for (int i = 0; i < result.Count; i++)
                        result[i] = new BoneWeight1 { boneIndex = result[i].boneIndex, weight = result[i].weight * invSum };
                }
            }

            result.Sort((a, b) => b.weight.CompareTo(a.weight));

            return result;
        }

    }
}
