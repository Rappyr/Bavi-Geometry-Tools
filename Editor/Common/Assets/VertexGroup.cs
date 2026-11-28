using BaviGeometry.Common;
using System;
using UnityEngine;

namespace BaviGeometry.Common
{
    public enum VertexGroupType
    {
        Custom,
        Bone,
        Mask
    }

    /// <summary>
    /// L/R side classification for bone groups. <c>Unknown</c> means detection
    /// found neither a humanoid match nor a name-pattern match — the row is
    /// flagged with a "(no L/R)" tag so the user can set a custom mapping.
    /// </summary>
    public enum BoneSide
    {
        Unknown,
        Center,
        Left,
        Right
    }

    /// <summary>
    /// A named group of per-vertex weights (welded indices).
    /// Custom groups store independent float [0,1] weights.
    /// Bone groups read/write Unity mesh bone weights for a specific bone.
    /// </summary>
    public class VertexGroup
    {
        public string Name;
        public VertexGroupType Type;
        public float[] Weights; // length = WeldMap.WeldedCount
        public int BoneIndex = -1; // only for Bone type
        public bool IsLocked;
        // Cached L/R side classification for bone groups; Unknown when neither
        // humanoid metadata nor any name-pattern rule matched at populate time.
        public BoneSide DetectedSide = BoneSide.Unknown;

        public VertexGroup(string name, VertexGroupType type, int weldedCount)
        {
            Name = name;
            Type = type;
            Weights = new float[weldedCount];
            IsLocked = false;
        }

        public float GetWeight(int weldedIndex)
        {
            if (weldedIndex < 0 || weldedIndex >= Weights.Length) return 0f;
            return Weights[weldedIndex];
        }

        public void SetWeight(int weldedIndex, float value)
        {
            if (weldedIndex < 0 || weldedIndex >= Weights.Length) return;
            Weights[weldedIndex] = Mathf.Clamp01(value);
        }
    }
}
