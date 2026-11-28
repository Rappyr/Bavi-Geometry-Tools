using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    public sealed partial class MeshEditSet
    {
        /// <summary>
        /// The set of the session a topology operation starts (Docs/24, step 7): one owner per owner
        /// of <paramref name="previous"/>, in the same order, each built from its
        /// <see cref="OwnerTopologyState"/>, then one owner per mesh the operation made (Separate,
        /// Copy Selection to New Mesh), appended, so every existing mesh keeps its id. The edit space
        /// and each mesh's own conversion into it are the previous set's (a new mesh takes its
        /// parent's), so the picture, the rings and the radii do not move. The aggregate keeps the
        /// untouched meshes' adjacency slices and the frozen average edge length
        /// (<see cref="AggregateReuse"/>). Nothing is attached: the session's Start does that.
        /// A failure disposes what was made (the owners' working meshes and their holds on the bases).
        /// </summary>
        internal static MeshEditSet FromTopology(MeshEditSet previous, IReadOnlyList<OwnerTopologyState> states)
        {
            if (previous == null) throw new ArgumentNullException(nameof(previous));
            if (states == null || states.Count == 0)
                throw new ArgumentException("A topology operation leaves the session at least one mesh.", nameof(states));
            // Each existing mesh at most once (a Join takes some out); a new mesh names the mesh it comes from.
            var kept = new HashSet<int>();
            for (int i = 0; i < states.Count; i++)
            {
                if (states[i] == null) throw new ArgumentException($"State {i} is missing.", nameof(states));
                int src = states[i].SourceOwner >= 0 ? states[i].SourceOwner : i;
                if ((uint)src >= (uint)previous._owners.Count)
                    throw new ArgumentException($"State {i} names mesh {src} of a session of {previous._owners.Count}.", nameof(states));
                if (!states[i].IsNew && !kept.Add(src))
                    throw new ArgumentException($"Mesh {src} of the session has two states.", nameof(states));
            }
            var set = new MeshEditSet { EditToWorld = previous.EditToWorld };
            try
            {
                var parts = new List<EditableMeshData>(states.Count);
                var matrices = new List<Matrix4x4>(states.Count);
                var previousOwnerOf = new int[states.Count];
                for (int i = 0; i < states.Count; i++)
                {
                    int src = states[i].SourceOwner >= 0 ? states[i].SourceOwner : i;
                    var owner = states[i].IsNew
                        ? new MeshEditOwner(i, states[i], previous._owners[src])
                        : new MeshEditOwner(i, previous._owners[src], states[i]);
                    // The state's working mesh now belongs to the owner, which destroys it.
                    states[i].Working = null;
                    set._owners.Add(owner);
                    parts.Add(owner.LocalData);
                    matrices.Add(owner.LocalToEdit);
                    previousOwnerOf[i] = states[i].Operation == null ? src : -1;
                }
                set.Data = EditableMeshData.CreateAggregate(parts, matrices, set.EditToWorld, new AggregateReuse
                {
                    Previous = previous.Data,
                    PreviousOwnerOf = previousOwnerOf,
                    FrozenAverageEdgeLength = previous.Data.AverageEdgeLength
                });
                set.Data.MeshOutput = set.ScatterWorkingPositions;
                set.Data.MeshOutputMarked = set.ScatterMarked;
                set.Data.VertexEligibility = w => set.CanSelectVertex(w);
                set.NewShapeExitWeight = previous.NewShapeExitWeight;
                return set;
            }
            catch
            {
                set.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Step aside for another session of the same chain (Docs/24, step 6): the scene-save guard is
        /// unhooked and the edit lock let go, but no renderer is touched, because the next session takes
        /// them over at once. What is cheap to rebuild is given back: the raycast trees and the skinned
        /// display providers. Everything else stays, so a resume is exact.
        /// </summary>
        internal void Suspend()
        {
            if (IsAttached)
            {
                RestoreAfterSceneSave(null);
                UnhookSceneSaveGuard();
                IsAttached = false;
                EditSessionLock.Release();
            }
            // A new mesh's provisional object is seen only while a session that has it runs: Ctrl+Z
            // across the Separate that made it hides it (the session being resumed has no such mesh).
            // The meshes a Join put into one of this set's meshes are seen again.
            foreach (var owner in _owners)
            {
                if (owner.IsNew && owner.Renderer != null) ProvisionalObjects.Show(owner.Renderer.gameObject, false);
                foreach (Renderer joined in owner.JoinedFrom) if (joined != null) joined.forceRenderingOff = false;
            }
            DropRebuildableCaches();
        }

        /// <summary>The raycast trees and the skinned display providers; the next display update rebuilds them.</summary>
        internal void DropRebuildableCaches()
        {
            DisposeDisplay();
            _displayAssembled = false;
            _assembledForSkinnedDisplay = null;
            _displayVersion = -1;
            _scatteredVersion = -1;
            Data?.DropRebuildableCaches();
            foreach (var owner in _owners)
            {
                owner.LocalData?.DropRebuildableCaches();
                owner.CompositeOnMesh = false;
            }
        }

        /// <summary>
        /// After <paramref name="next"/> took over: a renderer of this set that the next one does not
        /// edit, and that still shows this set's working mesh, gets what Detach would give it (rule 12:
        /// no in-memory mesh stays on a renderer). None for Delete or Split; Join (phase 5) leaves some.
        /// </summary>
        internal void ReleaseRenderersNotIn(MeshEditSet next)
        {
            foreach (var owner in _owners)
            {
                if (owner.Renderer == null || (next != null && next.FindOwner(owner.Renderer) != null)) continue;
                if (GetMesh(owner.Renderer) != owner.WorkingMesh) continue;
                // With the sliders leaving gives (2.1.0): a Join's input kept the zeros the session had set, and a saved Join
                // stored them on it.
                GiveBack(owner, owner.SavedMesh != null ? owner.SavedMesh : owner.OriginMesh);
            }
        }

        /// <summary>A mesh's slots per welded vertex, from its triangles' slots (entry and every rebuilt mesh).</summary>
        internal static int[][] WeldedMaterialSlotsOf(int[] triangleSlots, int[] triangles, WeldMap weld)
        {
            var memberships = new HashSet<int>[weld.WeldedCount];
            for (int w = 0; w < memberships.Length; w++) memberships[w] = new HashSet<int>();
            for (int t = 0; t < triangleSlots.Length; t++)
                for (int c = 0; c < 3; c++) memberships[weld.OriginalToWelded[triangles[3 * t + c]]].Add(triangleSlots[t]);
            var result = new int[memberships.Length][];
            for (int w = 0; w < memberships.Length; w++)
            {
                var slots = new int[memberships[w].Count];
                memberships[w].CopyTo(slots);
                Array.Sort(slots);
                result[w] = slots;
            }
            return result;
        }
    }
}
