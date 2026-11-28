using BaviGeometry.Common;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    public class WeightCorrespondenceResult
    {
        public float[] MatchedWeights;
        public int[] MatchedTargetIndices;
        public bool[] IsMatched;
        public float[] MatchedDistances;
        public int MatchedCount;
        public int UnmatchedCount;
        public int TargetBoneCount;
    }

    public static class WeightCorrespondence
    {
        public static WeightCorrespondenceResult Interpolate(
            SpatialMapping mapping,
            DenseWeightData sourceWeights,
            int[] sourceTriangles,
            BoneMappingResult boneMapping,
            int targetBoneCount)
        {
            int matchedCount = mapping.MatchedCount;
            int srcBoneCount = sourceWeights.BoneCount;
            var matchedWeights = new float[matchedCount * targetBoneCount];

            for (int i = 0; i < matchedCount; i++)
            {
                int triIdx = mapping.SourceTriangleIndices[i];
                Vector3 bary = mapping.BarycentricCoords[i];

                int i0 = sourceTriangles[triIdx * 3];
                int i1 = sourceTriangles[triIdx * 3 + 1];
                int i2 = sourceTriangles[triIdx * 3 + 2];

                for (int srcBone = 0; srcBone < srcBoneCount; srcBone++)
                {
                    float w0 = sourceWeights.GetWeight(i0, srcBone);
                    float w1 = sourceWeights.GetWeight(i1, srcBone);
                    float w2 = sourceWeights.GetWeight(i2, srcBone);

                    float interpolated = w0 * bary.x + w1 * bary.y + w2 * bary.z;
                    if (interpolated <= 0f) continue;

                    int tgtBone = boneMapping.SourceToTarget[srcBone];
                    if (tgtBone < 0)
                    {
                        tgtBone = FindMappedAncestorBone(
                            srcBone, sourceWeights.Bones, boneMapping);
                        if (tgtBone < 0) continue;
                    }

                    matchedWeights[i * targetBoneCount + tgtBone] += interpolated;
                }

                NormalizeRow(matchedWeights, i, targetBoneCount);
            }

            return new WeightCorrespondenceResult
            {
                MatchedWeights = matchedWeights,
                MatchedTargetIndices = mapping.MatchedTargetIndices,
                IsMatched = mapping.IsMatched,
                MatchedDistances = mapping.Distances,
                MatchedCount = matchedCount,
                UnmatchedCount = mapping.UnmatchedCount,
                TargetBoneCount = targetBoneCount
            };
        }

        private static void NormalizeRow(float[] weights, int row, int boneCount)
        {
            float sum = 0f;
            int offset = row * boneCount;
            for (int b = 0; b < boneCount; b++)
                sum += weights[offset + b];

            if (sum > 0f && Mathf.Abs(sum - 1f) > 1e-6f)
            {
                float invSum = 1f / sum;
                for (int b = 0; b < boneCount; b++)
                    weights[offset + b] *= invSum;
            }
        }

        private static int FindMappedAncestorBone(
            int sourceBoneIndex, Transform[] sourceBones, BoneMappingResult mapping)
        {
            if (sourceBones[sourceBoneIndex] == null) return -1;

            Transform current = sourceBones[sourceBoneIndex].parent;
            int maxDepth = 20;

            while (current != null && maxDepth-- > 0)
            {
                for (int s = 0; s < sourceBones.Length; s++)
                {
                    if (sourceBones[s] == current && mapping.SourceToTarget[s] >= 0)
                        return mapping.SourceToTarget[s];
                }
                current = current.parent;
            }

            return -1;
        }
    }
}
