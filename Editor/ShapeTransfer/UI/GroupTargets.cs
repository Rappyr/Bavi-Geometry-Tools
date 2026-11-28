using System.Collections.Generic;
using System.Text.RegularExpressions;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>One row of a group's target list in the component inspector.</summary>
    internal sealed class GroupTargetRow
    {
        public SkinnedMeshRenderer Renderer;
        public string Name;
        /// <summary>"pattern", "added", or both: how the mesh came into the list; "excluded" for a mesh left out of All.</summary>
        public string Badge;
        /// <summary>2.0.112: a mesh the group leaves out of All. Listed, dimmed, so it can be brought back; never written.</summary>
        public bool Excluded;
        /// <summary>The index in <c>excludedTargets</c> when <see cref="Excluded"/>, else -1.</summary>
        public int ExcludedIndex = -1;
        /// <summary>Why the build leaves this mesh out, or null.</summary>
        public string Problem;
        /// <summary>The index in <c>manualTargets</c> when the mesh was added by hand, else -1.</summary>
        public int ManualIndex = -1;
        public int VertexCount;
    }

    /// <summary>
    /// The meshes a group writes, worked out as ShapeTransferService.BuildRequestFromGroup does, so the
    /// inspector lists what the build will take:
    ///
    /// | Target mode | Meshes |
    /// |---|---|
    /// | All | Every skinned mesh under the avatar except the source and EditorOnly ones; the excluded ones listed, marked (2.0.112) |
    /// | Chosen | The name pattern's matches (none when it is empty), then each mesh added by hand that the build accepts |
    ///
    /// A pattern that is not a valid regular expression filters nothing in TargetDiscovery, so every
    /// mesh matches; the list says so instead of hiding it.
    /// </summary>
    internal static class GroupTargets
    {
        /// <summary>The avatar the component belongs to: the one the upload hands the transfer (<see cref="AvatarRoots"/>).</summary>
        public static GameObject AvatarRoot(Component component) => AvatarRoots.Of(component);

        public static bool IsValidPattern(string pattern)
        {
            if (string.IsNullOrEmpty(pattern)) return true;
            try { _ = new Regex(pattern, RegexOptions.IgnoreCase); return true; }
            catch (System.ArgumentException) { return false; }
        }

        public static List<GroupTargetRow> Resolve(GameObject avatarRoot, SkinnedMeshRenderer source, bool all, string pattern,
            IList<SkinnedMeshRenderer> manual, IList<SkinnedMeshRenderer> excluded = null)
        {
            var rows = new List<GroupTargetRow>();
            if (avatarRoot == null) return rows;
            if (all) return ResolveAll(avatarRoot, source, excluded);

            var listed = new Dictionary<SkinnedMeshRenderer, GroupTargetRow>();
            if (!string.IsNullOrEmpty(pattern))
            {
                // An invalid pattern would log a warning on every draw; TargetDiscovery treats it as no filter.
                string filter = IsValidPattern(pattern) ? pattern : null;
                foreach (TargetInfo t in TargetDiscovery.DiscoverTargets(avatarRoot, source, skipEditorOnly: true, regexFilter: filter))
                {
                    var row = new GroupTargetRow { Renderer = t.Renderer, Name = t.Name, Badge = "pattern", VertexCount = t.VertexCount };
                    rows.Add(row);
                    listed[t.Renderer] = row;
                }
            }

            if (manual == null) return rows;
            for (int i = 0; i < manual.Count; i++)
            {
                SkinnedMeshRenderer r = manual[i];
                if (r != null && listed.TryGetValue(r, out GroupTargetRow existing))
                {
                    existing.Badge = "pattern + added";
                    existing.ManualIndex = i;
                    continue;
                }
                var row = new GroupTargetRow { Renderer = r, Name = r != null ? r.gameObject.name : "(empty slot)", Badge = "added", ManualIndex = i };
                if (r == null) row.Problem = "empty";
                else if (r == source) row.Problem = "the source itself";
                else if (r.sharedMesh == null) row.Problem = "no mesh";
                else if (r.sharedMesh.vertexCount == 0) row.Problem = "no vertices";
                else if (r.gameObject.CompareTag("EditorOnly")) row.Problem = "EditorOnly: skipped";
                // 2.0.100: an asset's renderer or another avatar's, added before the drop box refused them.
                else if (EditorUtility.IsPersistent(r) || !r.transform.IsChildOf(avatarRoot.transform)) row.Problem = "not under this avatar";
                if (r != null && r.sharedMesh != null) row.VertexCount = r.sharedMesh.vertexCount;
                rows.Add(row);
                if (r != null) listed[r] = row;
            }
            return rows;
        }

        /// <summary>
        /// All: every mesh the build would take, in the Hierarchy's order, those in <paramref name="excluded"/> marked
        /// in place (the owner's pick of the two layouts, 2.0.112: one list, a mesh never moves). An excluded entry the
        /// build would not take anyway (gone, the source, another avatar's) is listed after them, so it can be taken off.
        /// </summary>
        static List<GroupTargetRow> ResolveAll(GameObject avatarRoot, SkinnedMeshRenderer source, IList<SkinnedMeshRenderer> excluded)
        {
            var rows = new List<GroupTargetRow>();
            var excludedAt = new Dictionary<SkinnedMeshRenderer, int>();
            var stale = new List<int>();
            for (int i = 0; excluded != null && i < excluded.Count; i++)
            {
                if (excluded[i] == null) stale.Add(i);
                else if (!excludedAt.ContainsKey(excluded[i])) excludedAt[excluded[i]] = i;   // a repeat changes nothing
            }
            var listed = new HashSet<SkinnedMeshRenderer>();
            foreach (TargetInfo t in TargetDiscovery.DiscoverTargets(avatarRoot, source, skipEditorOnly: true))
            {
                var row = new GroupTargetRow { Renderer = t.Renderer, Name = t.Name, VertexCount = t.VertexCount };
                if (excludedAt.TryGetValue(t.Renderer, out int at))
                {
                    row.Excluded = true;
                    row.ExcludedIndex = at;
                    row.Badge = "excluded";
                }
                rows.Add(row);
                listed.Add(t.Renderer);
            }
            foreach (var pair in excludedAt)
                if (!listed.Contains(pair.Key)) stale.Add(pair.Value);
            stale.Sort();
            foreach (int i in stale)
            {
                SkinnedMeshRenderer r = excluded[i];
                var row = new GroupTargetRow { Renderer = r, Name = r != null ? r.gameObject.name : "(missing mesh)", Badge = "excluded", Excluded = true, ExcludedIndex = i };
                row.Problem = r == null ? "missing" : r == source ? "the source itself" : r.gameObject.CompareTag("EditorOnly") ? "EditorOnly"
                    : r.sharedMesh == null || r.sharedMesh.vertexCount == 0 ? "no mesh" : "not under this avatar";
                if (r != null && r.sharedMesh != null) row.VertexCount = r.sharedMesh.vertexCount;
                rows.Add(row);
            }
            return rows;
        }

        /// <summary>The rows the build writes: neither a problem nor excluded.</summary>
        public static bool Writes(GroupTargetRow row) => row.Problem == null && !row.Excluded;
    }
}
