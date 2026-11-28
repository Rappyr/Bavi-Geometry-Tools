using BaviGeometry.Common;
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;

namespace BaviGeometry.Common
{
    public class BoneMappingResult
    {
        public int[] SourceToTarget;
        public int[] TargetToSource;
        public List<string> MappedNames = new List<string>();
        public List<string> UnmappedSourceNames = new List<string>();
        public int MappedCount;
    }

    public static class BoneMapper
    {
        public static BoneMappingResult BuildMapping(
            Transform[] sourceBones, Transform[] targetBones)
        {
            int srcCount = sourceBones.Length;
            int tgtCount = targetBones.Length;

            var result = new BoneMappingResult
            {
                SourceToTarget = new int[srcCount],
                TargetToSource = new int[tgtCount]
            };

            for (int i = 0; i < srcCount; i++) result.SourceToTarget[i] = -1;
            for (int i = 0; i < tgtCount; i++) result.TargetToSource[i] = -1;

            var targetByFullName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var targetByLeafName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            for (int t = 0; t < tgtCount; t++)
            {
                if (targetBones[t] == null) continue;
                string fullName = targetBones[t].name;
                string leafName = GetLeafName(fullName);

                if (!targetByFullName.ContainsKey(fullName))
                    targetByFullName[fullName] = t;
                if (!targetByLeafName.ContainsKey(leafName))
                    targetByLeafName[leafName] = t;
            }

            for (int s = 0; s < srcCount; s++)
            {
                if (sourceBones[s] == null) continue;
                string srcName = sourceBones[s].name;

                if (targetByFullName.TryGetValue(srcName, out int tIdx) && result.TargetToSource[tIdx] == -1)
                {
                    result.SourceToTarget[s] = tIdx;
                    result.TargetToSource[tIdx] = s;
                    result.MappedNames.Add(srcName);
                }
            }

            for (int s = 0; s < srcCount; s++)
            {
                if (result.SourceToTarget[s] != -1) continue;
                if (sourceBones[s] == null) continue;

                string srcLeaf = GetLeafName(sourceBones[s].name);
                if (targetByLeafName.TryGetValue(srcLeaf, out int tIdx) && result.TargetToSource[tIdx] == -1)
                {
                    result.SourceToTarget[s] = tIdx;
                    result.TargetToSource[tIdx] = s;
                    result.MappedNames.Add(sourceBones[s].name + " -> " + targetBones[tIdx].name);
                }
            }

            // ─── PASS 3: Suffix-stripped match (Modular Avatar / VRCFury playmode renames) ───
            // Tools like Modular Avatar append suffixes such as " (1)", "$some_guid", "_0a1b2c3d"
            // to duplicate bones at runtime. Strip these before comparing.
            var targetByStripped = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int t = 0; t < tgtCount; t++)
            {
                if (result.TargetToSource[t] != -1) continue; // already mapped
                if (targetBones[t] == null) continue;
                string stripped = StripBoneSuffix(targetBones[t].name);
                if (!targetByStripped.ContainsKey(stripped))
                    targetByStripped[stripped] = t;
            }

            for (int s = 0; s < srcCount; s++)
            {
                if (result.SourceToTarget[s] != -1) continue;
                if (sourceBones[s] == null) continue;

                string srcStripped = StripBoneSuffix(sourceBones[s].name);
                if (targetByStripped.TryGetValue(srcStripped, out int tIdx2) && result.TargetToSource[tIdx2] == -1)
                {
                    result.SourceToTarget[s] = tIdx2;
                    result.TargetToSource[tIdx2] = s;
                    result.MappedNames.Add(sourceBones[s].name + " ~> " + targetBones[tIdx2].name + " (suffix-stripped)");
                }
            }

            result.MappedCount = 0;
            for (int s = 0; s < srcCount; s++)
            {
                if (result.SourceToTarget[s] != -1)
                    result.MappedCount++;
                else if (sourceBones[s] != null)
                    result.UnmappedSourceNames.Add(sourceBones[s].name);
            }

            return result;
        }

        public static float[] RemapWeightsForVertex(
            float[] sourceWeightRow, int sourceBoneCount,
            BoneMappingResult mapping, int targetBoneCount,
            Transform[] sourceBones)
        {
            var targetRow = new float[targetBoneCount];
            float unmappedWeight = 0f;

            for (int s = 0; s < sourceBoneCount; s++)
            {
                float w = sourceWeightRow[s];
                if (w <= 0f) continue;

                int t = mapping.SourceToTarget[s];
                if (t >= 0)
                {
                    targetRow[t] += w;
                }
                else
                {
                    int mappedAncestor = FindMappedAncestor(s, sourceBones, mapping);
                    if (mappedAncestor >= 0)
                        targetRow[mappedAncestor] += w;
                    else
                        unmappedWeight += w;
                }
            }

            if (unmappedWeight > 0f)
            {
                float existingSum = 0f;
                for (int t = 0; t < targetBoneCount; t++)
                    existingSum += targetRow[t];

                if (existingSum > 0f)
                {
                    float scale = (existingSum + unmappedWeight) / existingSum;
                    for (int t = 0; t < targetBoneCount; t++)
                        targetRow[t] *= scale;
                }
            }

            return targetRow;
        }

        private static int FindMappedAncestor(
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

        private static string GetLeafName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            int lastSlash = name.LastIndexOf('/');
            return lastSlash >= 0 ? name.Substring(lastSlash + 1) : name;
        }

        // Regex for common playmode bone rename patterns:
        //   " (1)", " (2)" etc        — Unity duplicate suffix
        //   "$guid_or_hex"             — Modular Avatar merge suffix
        //   "_[0-9a-f]{6,}"           — hex hash suffix (6+ hex chars after underscore)
        //   " [0-9a-f]{6,}"           — hex hash suffix (space-separated)
        private static readonly Regex _suffixPattern = new Regex(
            @"(\s*\(\d+\)|\$[A-Za-z0-9_-]+|[\s_][0-9a-fA-F]{6,})$",
            RegexOptions.Compiled);

        /// <summary>
        /// Strip common playmode bone name suffixes appended by Modular Avatar, VRCFury,
        /// or Unity's hierarchy duplication. Returns the base bone name for fuzzy matching.
        /// </summary>
        internal static string StripBoneSuffix(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            string leaf = GetLeafName(name);
            // Repeatedly strip — some tools stack multiple suffixes
            string prev;
            do
            {
                prev = leaf;
                leaf = _suffixPattern.Replace(leaf, "");
            } while (leaf != prev && leaf.Length > 0);
            return leaf.Length > 0 ? leaf : GetLeafName(name); // fallback to original if fully stripped
        }
    }
}
