using BaviGeometry.Common;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    public class DenseWeightData
    {
        public float[] Weights;
        public int VertexCount;
        public int BoneCount;
        public string[] BoneNames;
        public Matrix4x4[] BindPoses;
        public Transform[] Bones;

        public float GetWeight(int vertex, int bone)
        {
            return Weights[vertex * BoneCount + bone];
        }

        public void SetWeight(int vertex, int bone, float value)
        {
            Weights[vertex * BoneCount + bone] = value;
        }
    }

    public static class BoneWeightExtractor
    {
        public static DenseWeightData Extract(SkinnedMeshRenderer renderer)
        {
            Mesh mesh = renderer.sharedMesh;
            if (mesh == null)
                throw new System.InvalidOperationException("Renderer has no mesh.");

            Transform[] bones = renderer.bones;
            int boneCount = bones.Length;
            int vertexCount = mesh.vertexCount;

            var data = new DenseWeightData
            {
                VertexCount = vertexCount,
                BoneCount = boneCount,
                Weights = new float[vertexCount * boneCount],
                BindPoses = mesh.bindposes,
                Bones = bones,
                BoneNames = new string[boneCount]
            };

            for (int b = 0; b < boneCount; b++)
                data.BoneNames[b] = bones[b] != null ? bones[b].name : "";

            var boneWeights = mesh.GetAllBoneWeights();
            var bonesPerVertex = mesh.GetBonesPerVertex();

            int weightIdx = 0;
            for (int v = 0; v < vertexCount; v++)
            {
                int numWeights = bonesPerVertex[v];
                for (int w = 0; w < numWeights; w++)
                {
                    var bw = boneWeights[weightIdx++];
                    if (bw.boneIndex >= 0 && bw.boneIndex < boneCount)
                        data.Weights[v * boneCount + bw.boneIndex] = bw.weight;
                }
            }

            return data;
        }

        public static Dictionary<string, int> BuildBoneNameLookup(Transform[] bones)
        {
            var lookup = new Dictionary<string, int>();
            for (int i = 0; i < bones.Length; i++)
            {
                if (bones[i] == null) continue;
                string name = bones[i].name;
                if (!lookup.ContainsKey(name))
                    lookup[name] = i;
            }
            return lookup;
        }
    }
}
