using System;
using System.Collections.Generic;
using BaviGeometry.MeshEditor.Rendering;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    public sealed partial class MeshEditSet
    {
        readonly Dictionary<int, SkinnedDisplayProvider> _displayProviders = new Dictionary<int, SkinnedDisplayProvider>();

        // What the assembled world-space display was last built from. A sculpt drag produces
        // an apply and a repaint per frame, and without these the second one repeats every
        // transform, upload and gather the first already did.
        internal int _scatteredVersion = -1;
        int _displayVersion = -1;
        int _displayTransformHash;
        bool[] _posedScratch;
        bool[] _providerRefreshed;
        bool _displayAssembled;
        // The Skinned Display state the assembled buffer was last built for. Finding 35: a P
        // press changes nothing else this method looks at — no transform, no mesh version, no
        // provider refresh — so without this the overlay kept drawing the old picture, in
        // either direction, until the next edit.
        bool? _assembledForSkinnedDisplay;

        /// <summary>How many times the assembled display was rewritten. The session's picture version reads it.</summary>
        internal int DisplayGeneration { get; private set; }

        /// <summary>A posed mesh's provider held a change back on the last UpdateDisplay (SkinnedDisplayProvider.RefreshDeferred).</summary>
        internal bool DisplayDeferred { get; private set; }

        /// <summary>
        /// Assemble the existing local/posed display projections into one world-space surface
        /// for picking and overlays. The aggregate edit positions remain unposed and uncomposited.
        /// </summary>
        /// <param name="force">
        /// Refresh posed meshes now, past their providers' drag throttle and click cooldown — what
        /// a press needs. It never invents a change. Callers: MeshEditorSession.RefreshPicture.
        /// </param>
        /// <returns>True when the assembled display was rewritten.</returns>
        public bool UpdateDisplay(bool useSkinnedDisplay, bool deferMeshUpdates = false, bool scatterFirst = true, bool force = false)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            bool changed = ApplyWorkingPositions(true, scatterFirst, holdQuietComposites: deferMeshUpdates && _marking);
            long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
            MeshEditorCounters.DisplayCompositeTicks += t1 - t0;
            if (_assembledForSkinnedDisplay != useSkinnedDisplay)
            {
                // Every mesh is drawn differently now, posed meshes included, so every one of
                // them is rewritten — not only the ones whose provider happens to refresh.
                changed = true;
                _displayAssembled = false;
                if (!useSkinnedDisplay)
                {
                    // A provider keeps its posed arrays on the mesh's own buffer, where the mesh
                    // views (fills, mesh-local raycasts) read them. With P off they would read a
                    // posed picture the overlay no longer draws.
                    foreach (var owner in _owners)
                        if (_displayProviders.TryGetValue(owner.Id, out var stale) && stale.HasData)
                            stale.Clear(owner.LocalData);
                }
                _assembledForSkinnedDisplay = useSkinnedDisplay;
            }
            // A fresh buffer holds nothing, so every mesh has to be written even if its own
            // provider reports no change.
            if (Data.DisplayPositions == null || Data.DisplayPositions.Length != Data.VertexCount)
            {
                Data.DisplayPositions = new Vector3[Data.VertexCount];
                changed = true;
                _displayAssembled = false;
            }
            if (Data.DisplayWeldedPositions == null || Data.DisplayWeldedPositions.Length != Data.Weld.WeldedCount)
            {
                Data.DisplayWeldedPositions = new Vector3[Data.Weld.WeldedCount];
                changed = true;
                _displayAssembled = false;
            }
            if (_posedScratch == null || _posedScratch.Length != _owners.Count)
            {
                _posedScratch = new bool[_owners.Count];
                _providerRefreshed = new bool[_owners.Count];
                changed = true;
                _displayAssembled = false;
            }

            // Cheap pass first: renderer transforms and the skinned providers, both O(owners)
            // plus each provider's own change detection. Only then decide whether the
            // per-vertex assembly below has anything new to say.
            int transformHash = 17;
            bool deferred = false;
            foreach (var owner in _owners)
            {
                // S3 (CachedRendererArrays): the renderer's bones and its mesh's bind poses read
                // once for this pass, shared by the frame, the hash and the bone matrices.
                RendererReads reads = null;
                if (SpeedPaths.CachedRendererArrays && owner.Renderer is SkinnedMeshRenderer reading)
                {
                    reads = owner.Reads ??= new RendererReads();
                    reads.Read(reading, owner.WorkingMesh);
                }
                owner.LocalData.UpdateTransform(MeshEditorSession.ComputeMeshToWorldMatrix(owner.Renderer, owner.WorkingMesh, reads));
                unchecked { transformHash = transformHash * 31 + owner.LocalData.LocalToWorld.GetHashCode(); }
                bool posed = false;
                if (useSkinnedDisplay && owner.Renderer is SkinnedMeshRenderer smr)
                {
                    if (!_displayProviders.TryGetValue(owner.Id, out var provider))
                        _displayProviders.Add(owner.Id, provider = new SkinnedDisplayProvider());
                    // S3 (UploadMovedMeshesOnly): a mesh the drag did not move compares and skins
                    // nothing; one it moved skins only its moved vertices. The same arrays as a
                    // full skin, bit for bit (SkinnedDisplayProvider, SKIN ONLY WHAT MOVED).
                    bool refreshed = provider.Update(smr, owner.LocalData, deferMeshUpdates, force,
                        skinChangedOnly: SpeedPaths.UploadMovedMeshesOnly, reads: reads);
                    deferred |= provider.RefreshDeferred;
                    _providerRefreshed[owner.Id] = refreshed;
                    changed |= refreshed;
                    posed = provider.HasData;
                }
                else _providerRefreshed[owner.Id] = false;
                _posedScratch[owner.Id] = posed;
                reads?.Release();
            }
            DisplayDeferred = deferred;
            long t2 = System.Diagnostics.Stopwatch.GetTimestamp();
            MeshEditorCounters.DisplayProviderTicks += t2 - t1;
            if (transformHash != _displayTransformHash) { _displayTransformHash = transformHash; changed = true; }
            if (Data.MeshVersion != _displayVersion) changed = true;
            if (!changed) return false;

            int[] firstSplit = Data.WeldedFirstSplit;
            foreach (var owner in _owners)
            {
                bool posed = _posedScratch[owner.Id];
                // A posed mesh's world positions come from its provider. When the provider
                // throttled itself during a drag there is nothing new to copy, so re-running
                // this mesh's pass would rewrite the same values.
                if (_displayAssembled && posed && !_providerRefreshed[owner.Id]) continue;

                int offset = Data.OwnerSplitOffsets[owner.Id];
                Vector3[] local = owner.LocalData.PositionsOverride ?? owner.LocalData.Positions;
                if (posed)
                {
                    Vector3[] display = owner.LocalData.DisplayPositions;
                    Array.Copy(display, 0, Data.DisplayPositions, offset, local.Length);
                }
                else
                {
                    Matrix4x4 toWorld = owner.LocalData.LocalToWorld;
                    for (int s = 0; s < local.Length; s++)
                        Data.DisplayPositions[offset + s] = toWorld.MultiplyPoint3x4(local[s]);
                }

                int weldedStart = Data.OwnerWeldedOffsets[owner.Id];
                int weldedEnd = Data.OwnerWeldedOffsets[owner.Id + 1];
                for (int w = weldedStart; w < weldedEnd; w++)
                    Data.DisplayWeldedPositions[w] = Data.DisplayPositions[firstSplit[w]];
            }
            _displayAssembled = true;
            MeshEditorCounters.DisplayAssemblyTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t2;
            Data.DisplayLocalToWorld = Matrix4x4.identity;
            Data.DisplayWorldToLocal = Matrix4x4.identity;
            _displayVersion = Data.MeshVersion;
            DisplayGeneration++;
            // Match the provider's own rule: hover may test a slightly stale tree during a
            // drag, but refitting it on every mouse-move is what the deferral exists to avoid.
            if (!deferMeshUpdates) Data.MarkDisplayBVHDirty();
            return true;
        }

        /// <summary>
        /// A signature of the rig as the posed meshes see it: every provider's last bone hash.
        /// It changes when any bone moves, and not when vertices are edited.
        /// </summary>
        internal int PoseSignature
        {
            get
            {
                int h = 17;
                foreach (var pair in _displayProviders)
                    unchecked { h = h * 31 + pair.Key * 7 + pair.Value.LastBoneHash; }
                return h;
            }
        }

        /// <summary>The meshes' live frames, as the last assembly read them.</summary>
        internal int FrameSignature => _displayTransformHash;

        /// <summary>Mesh <paramref name="ownerId"/>'s posed display, or null when it draws none (not skinned, or P off).</summary>
        internal SkinnedDisplayProvider DisplayProviderOf(int ownerId)
            => _displayProviders.TryGetValue(ownerId, out var provider) && provider.HasData ? provider : null;

        /// <summary>Resolve a picked aggregate split vertex through its own transform/bone table.</summary>
        public Matrix4x4 ComputeVertexEditToWorld(int splitIndex, bool useSkinnedDisplay)
        {
            var owner = _owners[Data.SplitOwners[splitIndex]];
            if (useSkinnedDisplay && _displayProviders.TryGetValue(owner.Id, out var provider) && provider.HasData)
                return provider.ComputeVertexBoneMatrix(splitIndex - Data.OwnerSplitOffsets[owner.Id]) * owner.EditToLocal;
            return owner.LocalData.LocalToWorld * owner.EditToLocal;
        }

        void DisposeDisplay()
        {
            foreach (var provider in _displayProviders.Values) provider.Dispose();
            _displayProviders.Clear();
        }
    }
}
