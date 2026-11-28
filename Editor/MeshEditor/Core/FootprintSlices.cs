using System;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// ONE FOOTPRINT, CUT PER MESH (Docs/21-two-spaces.md). In a multi-mesh session a reach is
    /// measured once, over the whole aggregate: one query per tick, not one per mesh. A tool that
    /// writes each mesh inside that mesh's own view (the weight brushes) needs each mesh's part in
    /// that mesh's own welded indices. That part is a SLICE, and this cuts them.
    ///
    /// | Rule | Why |
    /// |---|---|
    /// | Local index = aggregate index minus the mesh's welded offset | The aggregate lists the meshes one after another, in owner order (EditableMeshData.CreateAggregate) |
    /// | Entries keep their order within each mesh | A tool that sums in entry order (weight Average) must sum in the order it would from the whole footprint |
    /// | Distance and weight are copied as they are | A slice is the same reach, renumbered |
    /// | A source in the entry's own mesh is renumbered the same way; -1 (a brush centre) stays -1 | A carried entry still names the vertex that drives it, in the view that writes it |
    /// | A source in another mesh becomes -1 and is counted | A carry never crosses meshes (SymmetryMap keeps every link in one mesh), so this means something upstream is wrong. A slice cannot name another mesh's vertex, and the caller reports the count |
    /// | An entry whose vertex is outside the owner tables is dropped and counted | The same: it cannot be written anywhere |
    ///
    /// Arrays in, footprints out. Nothing here reads the session (Docs/02-architecture.md, rule 4),
    /// so FootprintSlicesTests checks it on plain arrays.
    /// </summary>
    internal static class FootprintSlices
    {
        /// <summary>
        /// Cut <paramref name="whole"/> into one footprint per mesh. Every footprint in
        /// <paramref name="into"/> is cleared first, so nothing of a last tick stays in a mesh the
        /// reach left. The footprints are reused tick after tick, as every footprint is.
        /// </summary>
        /// <param name="whole">An aggregate footprint: welded indices and sources in the session's index space. Left as it is.</param>
        /// <param name="weldedOwners">The mesh of each aggregate welded vertex (EditableMeshData.WeldedOwners).</param>
        /// <param name="ownerWeldedOffsets">Each mesh's first aggregate welded index, then the total (EditableMeshData.OwnerWeldedOffsets).</param>
        /// <param name="into">At least one footprint per mesh, indexed by owner.</param>
        /// <returns>
        /// How many entries broke a rule the measure keeps: a source in another mesh (the entry is
        /// kept with source -1) or a vertex outside the owner tables (the entry is dropped). Zero
        /// unless something upstream is wrong.
        /// </returns>
        internal static int Split(Footprint whole, int[] weldedOwners, int[] ownerWeldedOffsets, Footprint[] into)
        {
            if (whole == null) throw new ArgumentNullException(nameof(whole));
            if (weldedOwners == null) throw new ArgumentNullException(nameof(weldedOwners));
            if (ownerWeldedOffsets == null || ownerWeldedOffsets.Length < 2)
                throw new ArgumentException("The offsets list at least one mesh: its start and the total.", nameof(ownerWeldedOffsets));
            int meshes = ownerWeldedOffsets.Length - 1;
            if (into == null || into.Length < meshes)
                throw new ArgumentException($"One footprint per mesh is needed ({meshes}).", nameof(into));
            for (int m = 0; m < into.Length; m++)
            {
                // Clearing a slice that is the whole footprint would empty what is being cut.
                if (ReferenceEquals(into[m], whole)) throw new ArgumentException("A slice cannot be the footprint it is cut from.", nameof(into));
            }
            for (int m = 0; m < into.Length; m++)
            {
                if (into[m] != null) into[m].Clear();
                else if (m < meshes) throw new ArgumentException($"The footprint for mesh {m} is null.", nameof(into));
            }

            int broken = 0;
            int[] welded = whole.Welded, sources = whole.Source;
            float[] distances = whole.DistanceWorld, weights = whole.Weight;
            for (int i = 0; i < whole.Count; i++)
            {
                int w = welded[i];
                if ((uint)w >= (uint)weldedOwners.Length) { broken++; continue; }
                int mesh = weldedOwners[w];
                if ((uint)mesh >= (uint)meshes) { broken++; continue; }
                int offset = ownerWeldedOffsets[mesh];
                int local = w - offset;
                // The two tables disagree only if they come from different aggregates.
                if ((uint)local >= (uint)(ownerWeldedOffsets[mesh + 1] - offset)) { broken++; continue; }

                int source = sources[i];
                if (source != -1)
                {
                    if ((uint)source < (uint)weldedOwners.Length && weldedOwners[source] == mesh) source -= offset;
                    else { source = -1; broken++; }
                }
                into[mesh].Add(local, distances[i], weights[i], source);
            }
            return broken;
        }
    }
}
