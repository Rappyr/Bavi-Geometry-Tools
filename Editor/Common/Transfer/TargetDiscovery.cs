using BaviGeometry.Common;
using BaviGeometry.ShapeTransfer;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// Information about a discovered target mesh.
    /// </summary>
    public class TargetInfo
    {
        public SkinnedMeshRenderer Renderer;
        public Mesh Mesh;
        public string Name;
        public int VertexCount;
        public int BlendShapeCount;
        public bool IsEnabled;
    }

    /// <summary>
    /// Discovers SkinnedMeshRenderers under a root GameObject.
    /// Filters for valid mesh targets and provides VRChat-aware categorization.
    /// </summary>
    public static class TargetDiscovery
    {
        /// <summary>
        /// Find all valid SkinnedMeshRenderers under a root GameObject.
        /// Excludes the source renderer and renderers without valid meshes.
        /// </summary>
        public static List<TargetInfo> DiscoverTargets(
            GameObject root,
            SkinnedMeshRenderer sourceRenderer = null,
            bool skipEditorOnly = false,
            string regexFilter = null)
        {
            var targets = new List<TargetInfo>();
            if (root == null) return targets;

            Regex compiledRegex = null;
            if (!string.IsNullOrEmpty(regexFilter))
            {
                try { compiledRegex = new Regex(regexFilter, RegexOptions.IgnoreCase); }
                catch (System.ArgumentException e)
                {
                    Debug.LogWarning($"[Bavi-Geometry] Invalid target regex '{regexFilter}': {e.Message}");
                }
            }

            var renderers = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);

            foreach (var renderer in renderers)
            {
                if (sourceRenderer != null && renderer == sourceRenderer)
                    continue;

                if (skipEditorOnly && renderer.gameObject.CompareTag("EditorOnly"))
                    continue;

                if (renderer.sharedMesh == null)
                    continue;

                if (renderer.sharedMesh.vertexCount == 0)
                    continue;

                if (compiledRegex != null && !compiledRegex.IsMatch(renderer.gameObject.name))
                    continue;

                targets.Add(new TargetInfo
                {
                    Renderer = renderer,
                    Mesh = renderer.sharedMesh,
                    Name = renderer.gameObject.name,
                    VertexCount = renderer.sharedMesh.vertexCount,
                    BlendShapeCount = renderer.sharedMesh.blendShapeCount,
                    IsEnabled = true
                });
            }

            return targets;
        }

        /// <summary>
        /// Check if a mesh name matches common VRChat body mesh naming.
        /// </summary>
        public static bool IsLikelyBodyMesh(string name)
        {
            string lower = name.ToLowerInvariant();
            return lower.Contains("body") || lower.Contains("face") ||
                   lower.Contains("head") || lower.Contains("skin");
        }

        /// <summary>
        /// Check if a mesh name matches common VRChat clothing/accessory naming.
        /// </summary>
        public static bool IsLikelyClothingMesh(string name)
        {
            string lower = name.ToLowerInvariant();
            return lower.Contains("cloth") || lower.Contains("outfit") ||
                   lower.Contains("shirt") || lower.Contains("pants") ||
                   lower.Contains("dress") || lower.Contains("jacket") ||
                   lower.Contains("shoe") || lower.Contains("glove") ||
                   lower.Contains("hat") || lower.Contains("accessory");
        }

        /// <summary>
        /// Check if a mesh name matches common VRChat hair naming.
        /// </summary>
        public static bool IsLikelyHairMesh(string name)
        {
            string lower = name.ToLowerInvariant();
            return lower.Contains("hair") || lower.Contains("bangs") ||
                   lower.Contains("ponytail") || lower.Contains("braid");
        }
    }
}
