using BaviGeometry.Common;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace BaviGeometry.WeightTransfer
{
    /// <summary>
    /// Controls how unmatched (unmapped + physics) bones are handled during weight transfer.
    /// </summary>
    public enum PreservedBoneMode
    {
        /// <summary>Only unmatched bone channels keep original values. All vertices are solved for matched bones.</summary>
        PreserveUnmatched,
        /// <summary>Entire vertices where unmatched bones dominate (&gt;99%) keep ALL original weights unchanged.</summary>
        PreserveAllWeights,
        /// <summary>Ignore unmatched bones entirely — solve all bones as if nothing is preserved.</summary>
        Disabled
    }

    public class PreservedBoneInfo
    {
        public HashSet<int> LockedBoneIndices = new HashSet<int>();
        public List<string> LockedBoneNames = new List<string>();
        public bool HasLockedBones => LockedBoneIndices.Count > 0;
        /// <summary>
        /// The bones Matching ▸ Lock locks (<see cref="BoneLock"/>; 2.1.0), a part of <see cref="LockedBoneIndices"/>; empty
        /// without a Lock. Put back again after Smooth unmatched bones.
        /// </summary>
        public HashSet<int> UserLocked = new HashSet<int>();
        /// <summary>For each bone of <see cref="UserLocked"/>, the solved bone the body's weight on it goes to (<see cref="BoneLock.Redirects"/>).</summary>
        public Dictionary<int, int> Redirect = new Dictionary<int, int>();
    }

    public static class PhysBoneDetector
    {
        private static Type _physBoneBaseType;
        private static MethodInfo _getRootTransformMethod;
        private static bool _typesResolved;

        private static void ResolveTypes()
        {
            if (_typesResolved) return;
            _typesResolved = true;

            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    _physBoneBaseType = asm.GetType("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBoneBase");
                    if (_physBoneBaseType != null)
                    {
                        _getRootTransformMethod = _physBoneBaseType.GetMethod(
                            "GetRootTransform", BindingFlags.Public | BindingFlags.Instance);
                        break;
                    }
                }
                catch { /* assembly not relevant */ }
            }
        }

        public static bool IsVRCPhysBoneAvailable
        {
            get { ResolveTypes(); return _physBoneBaseType != null; }
        }

        public static PreservedBoneInfo Detect(GameObject avatarRoot, SkinnedMeshRenderer renderer)
        {
            var info = new PreservedBoneInfo();
            if (avatarRoot == null || renderer == null) return info;

            Transform[] bones = renderer.bones;
            if (bones == null || bones.Length == 0) return info;

            ResolveTypes();
            if (_physBoneBaseType == null) return info;

            var boneIndexLookup = new Dictionary<Transform, int>();
            for (int i = 0; i < bones.Length; i++)
            {
                if (bones[i] != null && !boneIndexLookup.ContainsKey(bones[i]))
                    boneIndexLookup[bones[i]] = i;
            }

            var physBones = avatarRoot.GetComponentsInChildren(_physBoneBaseType, true);
            foreach (var pb in physBones)
            {
                Transform root = null;
                if (_getRootTransformMethod != null)
                    root = _getRootTransformMethod.Invoke(pb, null) as Transform;
                if (root == null)
                    root = ((Component)pb).transform;

                info.LockedBoneNames.Add(root.name);
                CollectChainBoneIndices(root, boneIndexLookup, info.LockedBoneIndices);
            }

            return info;
        }

        public static PreservedBoneInfo FromManualIndices(HashSet<int> indices)
        {
            return new PreservedBoneInfo { LockedBoneIndices = indices ?? new HashSet<int>() };
        }

        public static PreservedBoneInfo FromBoneNames(
            IEnumerable<string> boneNames, SkinnedMeshRenderer renderer)
        {
            var info = new PreservedBoneInfo();
            Transform[] bones = renderer.bones;

            var nameLookup = new Dictionary<string, int>();
            for (int i = 0; i < bones.Length; i++)
                if (bones[i] != null) nameLookup[bones[i].name] = i;

            foreach (string name in boneNames)
            {
                if (nameLookup.TryGetValue(name, out int idx))
                {
                    info.LockedBoneIndices.Add(idx);
                    info.LockedBoneNames.Add(name);
                    CollectChainBoneIndices(bones[idx], BuildBoneIndexLookup(bones), info.LockedBoneIndices);
                }
            }

            return info;
        }

        private static void CollectChainBoneIndices(
            Transform root, Dictionary<Transform, int> lookup, HashSet<int> indices)
        {
            if (root == null) return;
            if (lookup.TryGetValue(root, out int idx)) indices.Add(idx);
            for (int i = 0; i < root.childCount; i++)
                CollectChainBoneIndices(root.GetChild(i), lookup, indices);
        }

        private static Dictionary<Transform, int> BuildBoneIndexLookup(Transform[] bones)
        {
            var lookup = new Dictionary<Transform, int>();
            for (int i = 0; i < bones.Length; i++)
                if (bones[i] != null && !lookup.ContainsKey(bones[i]))
                    lookup[bones[i]] = i;
            return lookup;
        }
    }
}
