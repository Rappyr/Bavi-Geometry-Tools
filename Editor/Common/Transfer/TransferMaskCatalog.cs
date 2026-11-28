using BaviGeometry.Common;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// Read-only inventory of mask-type vertex groups across a list of target
    /// renderers. Lets the transfer UIs offer a "Transfer Mask" dropdown that
    /// lists every mask name found on at least one target's lineage sidecar
    /// along with how many targets advertise it. Pure metadata: no weight
    /// payload, no weld math — actual per-target resolution happens later in
    /// <see cref="TransferMaskResolver"/>.
    /// </summary>
    public static class TransferMaskCatalog
    {
        public class MaskEntry
        {
            public string Name;
            public int TargetCount;          // targets with this mask present
            public int TotalTargets;         // targets considered overall
            public List<SkinnedMeshRenderer> Present = new List<SkinnedMeshRenderer>();
        }

        /// <summary>
        /// Scan each renderer's mesh sidecar and collect mask names. Targets
        /// without a sidecar simply contribute nothing. Result is sorted by
        /// coverage (desc) then name (asc).
        /// </summary>
        public static List<MaskEntry> Gather(IList<SkinnedMeshRenderer> targets)
        {
            var result = new List<MaskEntry>();
            if (targets == null || targets.Count == 0) return result;

            var byName = new Dictionary<string, MaskEntry>();
            int total = 0;
            foreach (var r in targets)
            {
                if (r == null || r.sharedMesh == null) continue;
                total++;

                VertexGroupLoad load = VertexGroupAsset.Read(r.sharedMesh);
                if (!load.Loaded) continue;

                var seen = new HashSet<string>();
                foreach (var sg in load.Groups)
                {
                    if (sg == null) continue;
                    if (sg.Type != VertexGroupType.Mask) continue;
                    if (string.IsNullOrEmpty(sg.Name)) continue;
                    if (sg.Weights == null || sg.Weights.Length == 0) continue;
                    if (!seen.Add(sg.Name)) continue;

                    if (!byName.TryGetValue(sg.Name, out var entry))
                    {
                        entry = new MaskEntry { Name = sg.Name };
                        byName[sg.Name] = entry;
                    }
                    entry.TargetCount++;
                    entry.Present.Add(r);
                }
            }

            foreach (var entry in byName.Values)
            {
                entry.TotalTargets = total;
                result.Add(entry);
            }
            result.Sort((a, b) =>
            {
                int c = b.TargetCount.CompareTo(a.TargetCount);
                return c != 0 ? c : string.Compare(a.Name, b.Name, System.StringComparison.OrdinalIgnoreCase);
            });
            return result;
        }
    }
}
