using BaviGeometry.Common;
using System;
using System.Collections.Generic;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Rendering
{
    /// <summary>
    /// Provides posed vertex positions from a SkinnedMeshRenderer using CPU skinning.
    /// Used for optional "skinned display" mode where wireframe/vertices are shown at
    /// their actual posed positions rather than bind-pose.
    ///
    /// Key design rules:
    /// - Display positions are READ-ONLY display data, never written back.
    /// - All editing stays in bind-pose space (WeldedPositions) unchanged.
    /// - Per-bone matrices are recomputed only when a bone's WORLD matrix changes — which
    ///   includes the avatar being moved or turned in the Hierarchy, and not only posed
    ///   (finding 34; see <see cref="ComputeBoneHash"/>).
    /// - When only vertex positions change (sculpting), the cached bone matrices are
    ///   reapplied directly — no BakeMesh call, no GPU sync.
    /// </summary>
    public class SkinnedDisplayProvider : IDisposable
    {
        int _lastBoneHash;
        int _lastMeshVersion;
        int _boneWeightsVersion;
        int _lastBoneWeightsVersion = -1;
        double _lastRefreshTime;

        // Throttle intervals (seconds)
        const double DragThrottleSec = 0.1;   // during a drag, at most this long between refreshes (~10 a second)

        // THE DRAG THROTTLE FOLLOWS THE COST (ROADMAP O6, 2.0.60). A drag's refresh re-skins only
        // the vertices that moved, which for a loop or a small brush costs a few microseconds,
        // yet the flat 0.1 s held the wire 100 ms behind the renderer (Unity skins the mesh on
        // the GPU every frame). Now the wait is the last drag refresh's own cost times this
        // factor, capped at DragThrottleSec: a cheap refresh runs every frame, an expensive one
        // (a large region on several big meshes) still at most a share of the time. The cost is
        // the last refresh's, whatever started it.
        const double CostToInterval = 4.0;
        double _lastDragCost = DragThrottleSec / CostToInterval;

        /// <summary>
        /// What a refresh of the picture cost the last drag frame that made one, all of it: every
        /// mesh's skinning and the overlay's upload (the Scene view handler measures it). The
        /// skinning alone is the smaller share on a large session (6 ms against well under 1 ms on
        /// 198k vertices), so the throttle reads the larger of the two.
        /// </summary>
        internal static double ObservedDragRefreshCost;

        /// <summary>The cost-based drag throttle (on); off, the flat 0.1 s of before, for comparison (benchmarks).</summary>
        internal static bool AdaptiveDragThrottle = true;
        const double CooldownSec = 0.05;      // between mouse-up refreshes (spam-click guard)

        // CPU skinning caches
        Matrix4x4[] _boneMatrices;  // per-bone: bone.localToWorldMatrix * bindpose
        BoneWeight[] _boneWeights;  // per-vertex bone weights (cached once)
        SkinnedMeshRenderer _lastRenderer;

        // Finding 28, Docs/20-editing-a-posed-mesh.md. A prefab that lost bones, or a mesh with
        // more bindposes than the renderer has bones, indexes _boneMatrices past its end — an
        // IndexOutOfRangeException inside the per-vertex display loop, which takes the whole
        // Scene view down rather than the one mesh. The skinning loops run once per vertex per
        // frame and the 2.0.9 work exists to keep them cheap, so this is NOT a bound check per
        // vertex: _boneMatrices is simply built long enough that no index in it can be out of
        // range, and the extra entries hold the neutral frame. One O(V) pass when the weights
        // change pays for a branch-free hot loop.
        int _boneIndexCeiling;      // one past the largest bone index any weight refers to
        Matrix4x4 _neutralFrame = Matrix4x4.identity;

        /// <summary>True when valid display data is available.</summary>
        public bool HasData { get; private set; }

        public void InvalidateBoneWeights()
        {
            _boneWeightsVersion++;
            if (_lastRenderer != null)
                RefreshBoneWeights(_lastRenderer, _lastRenderer.sharedMesh != null ? _lastRenderer.sharedMesh.vertexCount : 0);
        }

        /// <summary>
        /// Update the display positions from the SkinnedMeshRenderer using CPU skinning.
        /// Throttles updates during active sculpt drag (deferMeshUpdates=true):
        ///   - Mesh-only changes are allowed at most once per DragThrottleSec.
        ///   - Only dirty vertices are re-skinned (incremental path).
        ///   - BVH rebuild is skipped; hover uses a slightly stale BVH.
        /// On mouse-up (deferMeshUpdates=false): full skinning + BVH rebuild.
        /// Bone changes always trigger an immediate full update.
        /// </summary>
        /// <param name="force">
        /// Skip the two time-based throttles below — the drag throttle and the click cooldown —
        /// and refresh now if anything changed. It never invents a change: with nothing changed it
        /// returns false as usual. A press uses it (MeshEditorSession.EnsurePictureCurrent), because
        /// a stroke must not start from a picture the throttle left one edit behind.
        /// </param>
        /// <returns>True if positions were refreshed.</returns>
        public bool Update(SkinnedMeshRenderer smr, EditableMeshData data, bool deferMeshUpdates = false, bool force = false)
            => Update(smr, data, deferMeshUpdates, force, skinChangedOnly: false, reads: null);

        /// <summary>
        /// <see cref="Update(SkinnedMeshRenderer, EditableMeshData, bool, bool)"/> with the speed
        /// pass's two inputs (Docs/34, S3).
        /// </summary>
        /// <param name="skinChangedOnly">
        /// SpeedPaths.KeepPosedDisplay with one mesh, SpeedPaths.UploadMovedMeshesOnly with
        /// several: where this used to skin every vertex, skin only the vertices whose bind
        /// position changed since the last skin, when that gives the same arrays bit for bit (see
        /// "SKIN ONLY WHAT MOVED" below). False: the old full pass.
        /// </param>
        /// <param name="reads">
        /// SpeedPaths.CachedRendererArrays: the renderer's bones and its mesh's bind poses as this
        /// display pass read them; null to read them here, as before.
        /// </param>
        internal bool Update(SkinnedMeshRenderer smr, EditableMeshData data, bool deferMeshUpdates, bool force,
            bool skinChangedOnly, RendererReads reads)
        {
            RefreshDeferred = false;
            if (smr == null || data == null) return false;

            _lastRenderer = smr;

            int boneHash = reads != null ? ComputeBoneHash(smr, reads.Bones) : ComputeBoneHash(smr);
            int meshVersion = data.MeshVersion;
            bool boneChanged = boneHash != _lastBoneHash;
            bool meshChanged = meshVersion != _lastMeshVersion || _positionsInvalidated;
            bool boneWeightsChanged = _boneWeightsVersion != _lastBoneWeightsVersion;

            if (!boneChanged && !meshChanged && !boneWeightsChanged && HasData)
                return false; // nothing changed

            double now = EditorClock.Now();
            double elapsed = now - _lastRefreshTime;
            bool meshOnly = meshChanged && !boneChanged && !boneWeightsChanged && HasData;

            // Throttle mesh-only updates during a drag: by the last drag refresh's cost (above).
            double dragInterval = AdaptiveDragThrottle
                ? System.Math.Min(DragThrottleSec, System.Math.Max(_lastDragCost, ObservedDragRefreshCost) * CostToInterval)
                : DragThrottleSec;
            if (meshOnly && deferMeshUpdates && !force && elapsed < dragInterval)
            {
                RefreshDeferred = true;
                return false;
            }

            // Spam-click guard: brief cooldown between non-drag mesh-only refreshes
            if (meshOnly && !deferMeshUpdates && !force && elapsed < CooldownSec)
            {
                // Schedule a repaint so the update fires on the next editor tick
                EditorApplication.delayCall += () => SceneView.RepaintAll();
                RefreshDeferred = true;
                return false;
            }

            if (boneWeightsChanged || _boneWeights == null)
            {
                if (!RefreshBoneWeights(smr, data.VertexCount))
                {
                    HasData = false;
                    return false;
                }
            }

            // Recompute per-bone matrices when bones change. New weights can raise the ceiling
            // the matrix table has to cover, so they rebuild it too.
            if (boneChanged || boneWeightsChanged || _boneMatrices == null)
                ComputeBoneMatrices(smr, reads);

            // Allocate or reuse display arrays
            if (data.DisplayPositions == null || data.DisplayPositions.Length != data.VertexCount)
            {
                // S3: the arrays a Clear(keepArrays: true) took off the mesh come back, holding the
                // last skin; anything else starts from new arrays, as before.
                if (_keptPositions != null && _keptPositions.Length == data.VertexCount
                    && _keptWelded != null && _keptWelded.Length == data.Weld.WeldedCount)
                {
                    data.DisplayPositions = _keptPositions;
                    data.DisplayWeldedPositions = _keptWelded;
                }
                else
                {
                    data.DisplayPositions = new Vector3[data.VertexCount];
                    data.DisplayWeldedPositions = new Vector3[data.Weld.WeldedCount];
                }
            }
            DropKeptArrays();

            // Choose skinning strategy: incremental for dirty vertices during drag,
            // full for bone changes or mouse-up
            // An invalidated buffer moved every vertex without marking any of them dirty, so only
            // a full pass can be trusted.
            bool incremental = deferMeshUpdates && data.HasDirtyDisplayVertices && !boneChanged && !boneWeightsChanged
                && !_positionsInvalidated;
            // Real time, not EditorClock: a test's clock stands still within a frame. Both paths
            // count: a several-mesh drag re-skins each mesh whole (its buffer is refilled, so no
            // vertex is marked dirty), a single mesh only what moved.
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            if (incremental)
            {
                ApplyIncrementalSkinning(data, data.DirtyDisplayWelded);
                MeshEditorCounters.IncrementalSkins++;
                int[] firstSplitIncremental = data.WeldedFirstSplit;
                foreach (int w in data.DirtyDisplayWelded)
                    data.DisplayWeldedPositions[w] = data.DisplayPositions[firstSplitIncremental[w]];
                // Only the marked vertices were skinned: the copy no longer says what every
                // vertex was skinned from, so the next skin is a full one.
                _skinnedFromValid = false;
            }
            else if (skinChangedOnly && CanSkinChangedOnly(data))
            {
                int skinned = ApplyChangedSkinning(data);
                MeshEditorCounters.ChangedSkins++;
                MeshEditorCounters.ChangedSkinVertices += skinned;
            }
            else
            {
                ApplySkinning(data);
                MeshEditorCounters.FullSkins++;
                int[] firstSplit = data.WeldedFirstSplit;
                for (int w = 0; w < firstSplit.Length; w++)
                    data.DisplayWeldedPositions[w] = data.DisplayPositions[firstSplit[w]];
                RememberFullSkin(data, skinChangedOnly);
            }
            _skinnedInto = data.DisplayPositions;
            _skinnedWeldedInto = data.DisplayWeldedPositions;

            // Every refresh's cost, not only a drag's: the press that starts a drag refreshes in full
            // first, and its cost is a fair bound on the drag's own, so the first frames of the drag
            // are not held to the old 0.1 s.
            _lastDragCost = (System.Diagnostics.Stopwatch.GetTimestamp() - started) / (double)System.Diagnostics.Stopwatch.Frequency;

            // Display positions are already in world space
            data.DisplayLocalToWorld = Matrix4x4.identity;
            data.DisplayWorldToLocal = Matrix4x4.identity;

            // During drag, skip BVH rebuild (hover uses stale BVH — imperceptible).
            // On full refresh (mouse-up / bone change), rebuild BVH.
            if (!deferMeshUpdates || boneChanged || boneWeightsChanged)
                data.MarkDisplayBVHDirty();

            _lastBoneHash = boneHash;
            _lastMeshVersion = meshVersion;
            _lastBoneWeightsVersion = _boneWeightsVersion;
            _lastRefreshTime = now;
            _positionsInvalidated = false;
            HasData = true;
            RefreshCount++;
            data.ClearDisplayDirtySet();
            return true;
        }

        // Set when the positions this provider skins changed without the mesh version moving.
        bool _positionsInvalidated;

        // ── SKIN ONLY WHAT MOVED (Docs/34, stage S3) ──
        //
        // A full skin computes, for every split vertex v,
        //     display[v] = Skin(_boneMatrices, _boneWeights[v], source[v])
        // with source = PositionsOverride ?? Positions, then DisplayWelded[w] = display[firstSplit[w]].
        // The function is the same expression in ApplySkinning and ApplyChangedSkinning, so the same
        // inputs give the same bits. After a full skin with skinChangedOnly the provider keeps a
        // copy of every source[v] it skinned (_skinnedFrom). A later "full" skin may then recompute
        // only the vertices whose source differs from the copy, because for every other vertex all
        // three inputs are those of the value already in the array:
        //
        // | Input | Why it is unchanged |
        // |---|---|
        // | source[v] | Equal to the copy, bit for bit (VectorBits) |
        // | the bone matrices | ComputeBoneMatrices compares the new table with the old, bit for bit; any difference sets _matricesChanged and the next skin is full |
        // | the weights | The array they were skinned with is still the one in use (RefreshBoneWeights always takes a fresh one) |
        // | the arrays | The same two arrays the last skin wrote (_skinnedInto), which nothing else writes |
        //
        // The incremental (dirty-set) skin above skins only the marked vertices, so it drops the
        // copy and the next skin is full again.
        Vector3[] _skinnedFrom;
        bool _skinnedFromValid;
        BoneWeight[] _skinnedWeights;
        EditableMeshData _skinnedData;   // the mesh data the copy belongs to (its weld maps the welded update)
        bool _matricesChanged = true;
        Vector3[] _skinnedInto, _skinnedWeldedInto;

        // The display arrays a Clear(keepArrays: true) took off the mesh data: the last skin, kept
        // for the next Update instead of new zeroed arrays. Between the two the data has no
        // display arrays, exactly as after any Clear.
        Vector3[] _keptPositions, _keptWelded;

        void DropKeptArrays()
        {
            _keptPositions = null;
            _keptWelded = null;
        }

        bool CanSkinChangedOnly(EditableMeshData data)
        {
            Vector3[] source = data.PositionsOverride ?? data.Positions;
            return _skinnedFromValid && !_matricesChanged
                && ReferenceEquals(_skinnedData, data)
                && ReferenceEquals(_skinnedWeights, _boneWeights)
                && ReferenceEquals(data.DisplayPositions, _skinnedInto)
                && ReferenceEquals(data.DisplayWeldedPositions, _skinnedWeldedInto)
                && _skinnedFrom != null && source != null
                && _skinnedFrom.Length == source.Length && data.DisplayPositions.Length == source.Length;
        }

        /// <summary>After a full skin: keep what it was skinned from, when the caller skins changed vertices only.</summary>
        void RememberFullSkin(EditableMeshData data, bool keep)
        {
            if (!keep) { _skinnedFromValid = false; return; }
            Vector3[] source = data.PositionsOverride ?? data.Positions;
            if (_skinnedFrom == null || _skinnedFrom.Length != source.Length) _skinnedFrom = new Vector3[source.Length];
            Array.Copy(source, _skinnedFrom, source.Length);
            _skinnedFromValid = true;
            _skinnedWeights = _boneWeights;
            _skinnedData = data;
            _matricesChanged = false;
        }

        /// <summary>
        /// The full skin's result by recomputing only the vertices whose source moved since the
        /// last skin (the table above). Returns how many it recomputed.
        /// </summary>
        int ApplyChangedSkinning(EditableMeshData data)
        {
            var positions = data.PositionsOverride ?? data.Positions;
            var display = data.DisplayPositions;
            var displayWelded = data.DisplayWeldedPositions;
            var from = _skinnedFrom;
            var weights = _boneWeights;
            var matrices = _boneMatrices;
            int[] originalToWelded = data.Weld.OriginalToWelded;
            int[] firstSplit = data.WeldedFirstSplit;
            int skinned = 0;

            for (int v = 0; v < positions.Length; v++)
            {
                Vector3 pos = positions[v];
                if (!VectorBits.Differ(pos, from[v])) continue;
                from[v] = pos;
                var w = weights[v];

                // ApplySkinning's expression, unchanged.
                Vector3 result = matrices[w.boneIndex0].MultiplyPoint3x4(pos) * w.weight0;
                if (w.weight1 > 0f) result += matrices[w.boneIndex1].MultiplyPoint3x4(pos) * w.weight1;
                if (w.weight2 > 0f) result += matrices[w.boneIndex2].MultiplyPoint3x4(pos) * w.weight2;
                if (w.weight3 > 0f) result += matrices[w.boneIndex3].MultiplyPoint3x4(pos) * w.weight3;

                display[v] = result;
                int welded = originalToWelded[v];
                if (firstSplit[welded] == v) displayWelded[welded] = result;
                skinned++;
            }
            return skinned;
        }

        /// <summary>
        /// The positions this provider skins changed without the mesh's version moving — a
        /// multi-mesh preview override set, changed or dropped (MeshEditSet.ApplyWorkingPositions).
        /// The next <see cref="Update"/> re-skins every vertex into the arrays it already has.
        /// Unlike <see cref="Clear"/>, the display keeps its data in the meantime.
        /// </summary>
        public void InvalidatePositions() => _positionsInvalidated = true;

        /// <summary>How many times this provider has written its arrays. The picture's version reads it.</summary>
        public int RefreshCount { get; private set; }

        /// <summary>The bone hash of the last refresh: changes when any bone of the rig moved.</summary>
        public int LastBoneHash => _lastBoneHash;

        bool RefreshBoneWeights(SkinnedMeshRenderer smr, int expectedVertexCount)
        {
            var mesh = smr != null ? smr.sharedMesh : null;
            var weights = mesh != null ? mesh.boneWeights : null;
            if (weights == null || weights.Length != expectedVertexCount)
            {
                _boneWeights = null;
                _boneIndexCeiling = 0;
                return false;
            }

            _boneWeights = weights;

            // One pass to learn how long the bone-matrix table has to be. Every index is taken,
            // not only the ones with a weight, because ApplySkinning reads boneIndex0
            // unconditionally and a zeroed influence still carries an index.
            // A negative index cannot be covered by a longer table, so those are pulled to 0 in
            // this cached copy. mesh.boneWeights hands back a fresh array, so nothing else sees it.
            int ceiling = 0;
            for (int v = 0; v < weights.Length; v++)
            {
                var w = weights[v];
                bool fixedUp = false;
                if (w.boneIndex0 < 0) { w.boneIndex0 = 0; fixedUp = true; }
                if (w.boneIndex1 < 0) { w.boneIndex1 = 0; fixedUp = true; }
                if (w.boneIndex2 < 0) { w.boneIndex2 = 0; fixedUp = true; }
                if (w.boneIndex3 < 0) { w.boneIndex3 = 0; fixedUp = true; }
                if (fixedUp) weights[v] = w;
                if (w.boneIndex0 >= ceiling) ceiling = w.boneIndex0 + 1;
                if (w.boneIndex1 >= ceiling) ceiling = w.boneIndex1 + 1;
                if (w.boneIndex2 >= ceiling) ceiling = w.boneIndex2 + 1;
                if (w.boneIndex3 >= ceiling) ceiling = w.boneIndex3 + 1;
            }
            _boneIndexCeiling = ceiling;
            return true;
        }

        /// <summary>
        /// Compute per-bone final matrices: bone.localToWorldMatrix * bindpose.
        /// These map from bind-pose local space directly to world space.
        /// </summary>
        /// <remarks>
        /// Finding 28. Three things are settled here, once, so that the per-vertex loops below
        /// stay exactly as fast as the 2.0.9 work left them:
        ///  - a bone with no bindpose (or a bindpose with no bone) is paired with nothing, so the
        ///    loop that pairs them stops at the shorter of the two instead of indexing past it;
        ///  - the table is built long enough to cover every bone index the weights refer to, so
        ///    no skinning loop can index out of range and none of them needs a bound check;
        ///  - the neutral for a bone that is missing is the mesh's own EDIT FRAME, not the
        ///    identity. Identity is neutral only for an avatar standing at the world origin at
        ///    unit scale; anywhere else it drags exactly those vertices toward the origin.
        ///
        /// Finding 12 then settled WHERE that edit frame is read from. <c>smr.bones</c> and
        /// <c>mesh.bindposes</c> each hand back a FRESH array on every read, and this method runs
        /// on every frame a bone is moving. Asking
        /// <see cref="MeshEditorSession.ComputeMeshToWorldMatrix"/> for the neutral frame read both
        /// of them a second time, which doubled the managed allocation of the whole refresh for a
        /// matrix the two arrays already in hand can give. The healthy case — a root bone that is
        /// in the renderer's own bone list — is exactly
        /// <c>bones[root].localToWorldMatrix * bindposes[root]</c>, so it is taken here. The
        /// unhealthy cases still go through that one function, because it owns the policy and says
        /// so in the Console once per renderer, and none of them runs per frame on a real avatar.
        /// </remarks>
        void ComputeBoneMatrices(SkinnedMeshRenderer smr, RendererReads reads = null)
        {
            var bones = reads != null ? reads.Bones : smr.bones;
            var mesh = smr.sharedMesh;
            // S3 (CachedRendererArrays): the pass's read when it is this mesh's bind poses.
            List<Matrix4x4> read = reads?.BindposesFor(mesh);
            var bindposes = read == null && mesh != null ? mesh.bindposes : null;
            int bindposeCount = read != null ? read.Count : bindposes != null ? bindposes.Length : 0;

            int boneCount = bones != null ? bones.Length : 0;
            int paired = Mathf.Min(boneCount, bindposeCount);

            int rootIndex = -1;
            Transform rootBone = smr.rootBone;
            if (rootBone != null)
                for (int i = 0; i < paired; i++)
                    if (bones[i] == rootBone) { rootIndex = i; break; }
            _neutralFrame = rootIndex >= 0
                ? bones[rootIndex].localToWorldMatrix * (read != null ? read[rootIndex] : bindposes[rootIndex])
                : MeshEditorSession.ComputeMeshToWorldMatrix(smr, mesh, reads);

            int length = Mathf.Max(boneCount, _boneIndexCeiling);
            if (length == 0) length = 1;

            if (_boneMatrices == null || _boneMatrices.Length != length)
            {
                _boneMatrices = new Matrix4x4[length];
                _matricesChanged = true;
            }

            // S3: whether the table changed, bit for bit, decides whether the next skin may
            // recompute only the vertices that moved (SKIN ONLY WHAT MOVED).
            bool changed = false;
            for (int i = 0; i < paired; i++)
            {
                Matrix4x4 m = bones[i] != null
                    ? bones[i].localToWorldMatrix * (read != null ? read[i] : bindposes[i])
                    : _neutralFrame;
                changed = changed || VectorBits.Differ(m, _boneMatrices[i]);
                _boneMatrices[i] = m;
            }
            for (int i = paired; i < length; i++)
            {
                changed = changed || VectorBits.Differ(_neutralFrame, _boneMatrices[i]);
                _boneMatrices[i] = _neutralFrame;
            }
            if (changed) _matricesChanged = true;
        }

        /// <summary>
        /// Re-skin only the split-vertex copies of the given dirty welded indices.
        /// Much cheaper than full skinning when only a small brush region changed.
        /// </summary>
        void ApplyIncrementalSkinning(EditableMeshData data, HashSet<int> dirtyWelded)
        {
            // Use composite override when set (Phase G), so wireframe/raycast reflect
            // the visible surface (active shape + included mixer shapes · mask).
            var positions = data.PositionsOverride ?? data.Positions;
            var display = data.DisplayPositions;
            var weights = _boneWeights;
            var matrices = _boneMatrices;
            var weld = data.Weld;

            foreach (int w in dirtyWelded)
            {
                int[] copies = weld.WeldedToOriginal[w];
                for (int c = 0; c < copies.Length; c++)
                {
                    int v = copies[c];
                    var bw = weights[v];
                    Vector3 pos = positions[v];

                    Vector3 result = matrices[bw.boneIndex0].MultiplyPoint3x4(pos) * bw.weight0;
                    if (bw.weight1 > 0f) result += matrices[bw.boneIndex1].MultiplyPoint3x4(pos) * bw.weight1;
                    if (bw.weight2 > 0f) result += matrices[bw.boneIndex2].MultiplyPoint3x4(pos) * bw.weight2;
                    if (bw.weight3 > 0f) result += matrices[bw.boneIndex3].MultiplyPoint3x4(pos) * bw.weight3;

                    display[v] = result;
                }
            }
        }

        /// <summary>
        /// Apply cached bone matrices to current vertex positions via linear blend skinning.
        /// Each vertex's world position = sum of (weight * boneMatrix * localPosition) across 4 bones.
        /// </summary>
        void ApplySkinning(EditableMeshData data)
        {
            // Use composite override when set (Phase G), so wireframe/raycast reflect
            // the visible surface (active shape + included mixer shapes · mask).
            var positions = data.PositionsOverride ?? data.Positions;
            var display = data.DisplayPositions;
            var weights = _boneWeights;
            var matrices = _boneMatrices;

            for (int v = 0; v < positions.Length; v++)
            {
                var w = weights[v];
                Vector3 pos = positions[v];

                // Weighted sum of bone-transformed positions
                Vector3 result = matrices[w.boneIndex0].MultiplyPoint3x4(pos) * w.weight0;
                if (w.weight1 > 0f) result += matrices[w.boneIndex1].MultiplyPoint3x4(pos) * w.weight1;
                if (w.weight2 > 0f) result += matrices[w.boneIndex2].MultiplyPoint3x4(pos) * w.weight2;
                if (w.weight3 > 0f) result += matrices[w.boneIndex3].MultiplyPoint3x4(pos) * w.weight3;

                display[v] = result;
            }
        }

        /// <summary>
        /// The last Update held a change back (the drag throttle or the click cooldown): the
        /// positions are behind the mesh. The picture does not settle on them (Core/Picture.cs),
        /// so nothing keyed on a settled picture is measured in a display that is about to move.
        /// </summary>
        public bool RefreshDeferred { get; private set; }

        /// <summary>
        /// Clear display data and remove display positions from EditableMeshData.
        /// </summary>
        public void Clear(EditableMeshData data) => Clear(data, keepArrays: false);

        /// <summary>
        /// <see cref="Clear(EditableMeshData)"/>, and with <paramref name="keepArrays"/> (S3,
        /// SpeedPaths.KeepPosedDisplay) the display arrays this provider last skinned are kept
        /// aside instead of dropped. The mesh data has no display arrays afterwards either way, so
        /// everything between this and the next <see cref="Update"/> sees exactly what a Clear
        /// leaves (no posed display, the hover on the edit buffer). The next Update puts the kept
        /// arrays back and, its inputs compared bit for bit, skins only the vertices that moved,
        /// where a Clear made it skin every vertex into new arrays: the same values (SKIN ONLY
        /// WHAT MOVED), 9.4 ms and 1.9 MB less on an 80k mesh.
        /// </summary>
        public void Clear(EditableMeshData data, bool keepArrays)
        {
            if (!keepArrays) DropKeptArrays();
            else if (data != null && data.DisplayPositions != null)
            {
                // Kept only when they are this provider's own, as its last skin left them; a
                // display a preview put there (the composite in world space) is not.
                if (HasData && ReferenceEquals(data.DisplayPositions, _skinnedInto)
                    && ReferenceEquals(data.DisplayWeldedPositions, _skinnedWeldedInto))
                {
                    _keptPositions = data.DisplayPositions;
                    _keptWelded = data.DisplayWeldedPositions;
                }
                else DropKeptArrays();
            }
            // keepArrays with no arrays on the data: a second Clear before the next Update; what
            // the first kept is still the last skin.
            RefreshDeferred = false;
            HasData = false;
            _lastBoneHash = 0;
            _lastMeshVersion = 0;
            _lastBoneWeightsVersion = _boneWeightsVersion;
            if (data != null)
            {
                data.DisplayPositions = null;
                data.DisplayWeldedPositions = null;
            }
        }

        /// <summary>
        /// Compute the blended bone-to-world matrix for a given original vertex index.
        /// Returns the weighted sum of (bone.localToWorldMatrix * bindpose[i]) across
        /// the vertex's 4 bone influences. This maps bind-pose local → current world.
        /// </summary>
        /// <remarks>
        /// Findings 29 and 7. <see cref="ApplySkinning"/> is deliberately left unnormalised — it
        /// has to keep matching what the GPU does with the same weights — and this method is
        /// deliberately corrected, because its callers INVERT it. What follows is which correction,
        /// because 2.0.22 made the wrong one and every test still passed.
        ///
        /// Skinning is <c>x_v = SUM_i w_i (B_i p_v) = A p_v + t</c>, with <c>A = SUM_i w_i A_i</c>
        /// and <c>t = SUM_i w_i t_i</c>. Blending the matrices COLUMN BY COLUMN carries the
        /// homogeneous 1 of each translation column along with it, so with <c>s = SUM w</c> the raw
        /// blend is <c>[[A, t], [0 0 0, s]]</c>. The affine map it is meant to be is
        /// <c>[[A, t], [0 0 0, 1]]</c>. The defect is therefore ONE ENTRY — the bottom-right — and
        /// its only victim is <see cref="Matrix4x4.inverse"/>, which reads the full 4x4 and so maps
        /// a POINT to <c>A^-1 x - A^-1 t / s</c> instead of <c>A^-1 x - A^-1 t</c>. Rotate, scale
        /// and the mirrored pivot all put a point through that inverse; Move, which only ever used
        /// MultiplyVector, was immune.
        ///
        /// So the HOMOGENEOUS ROW is what gets corrected, and nothing else. Dividing all four
        /// columns by <c>s</c> instead — which is what 2.0.22 shipped — produces
        /// <c>[[A/s, t/s], [0 0 0, 1]]</c>: also affine, also invertible, and a point still
        /// round-trips through it exactly, which is why it passed. But it scales the 3x3 part, so
        /// MultiplyVector stops returning <c>A d</c> and MultiplyPoint3x4 stops landing where
        /// ApplySkinning put the vertex. That breaks the rule the whole source-frame change rests
        /// on — THE DRAG FRAME MUST BE THE FRAME THE USER IS LOOKING AT — because the picture is
        /// drawn by ApplySkinning. Invisible wherever the weights sum to 1, which is why it took a
        /// test with a vertex where they do not:
        /// <c>SkinFrameGuardTests.TheSkinFrameIsTheSameAffineMapApplySkinningUses</c>.
        ///
        /// A vertex whose weights sum to zero gives a matrix with no 3x3 part, which is what
        /// <see cref="Core.SkinFrameGuard"/> exists to catch at the call sites; it reads the three
        /// linear columns, so the corrected row does not hide it.
        /// </remarks>
        public Matrix4x4 ComputeVertexBoneMatrix(int originalVertexIndex)
        {
            if (_boneWeightsVersion != _lastBoneWeightsVersion && _lastRenderer != null)
                RefreshBoneWeights(_lastRenderer, _lastRenderer.sharedMesh != null ? _lastRenderer.sharedMesh.vertexCount : 0);

            if (_boneWeights == null || _boneMatrices == null ||
                (uint)originalVertexIndex >= (uint)_boneWeights.Length ||
                _boneMatrices.Length < _boneIndexCeiling)
                return _neutralFrame;

            var bw = _boneWeights[originalVertexIndex];
            var m = _boneMatrices;

            // Weighted sum of 4x4 matrices (column by column), exactly the A and t ApplySkinning
            // sums a point with.
            Matrix4x4 result = default;
            for (int col = 0; col < 4; col++)
            {
                Vector4 c = m[bw.boneIndex0].GetColumn(col) * bw.weight0;
                if (bw.weight1 > 0f) c += m[bw.boneIndex1].GetColumn(col) * bw.weight1;
                if (bw.weight2 > 0f) c += m[bw.boneIndex2].GetColumn(col) * bw.weight2;
                if (bw.weight3 > 0f) c += m[bw.boneIndex3].GetColumn(col) * bw.weight3;
                result.SetColumn(col, c);
            }
            // The homogeneous row, and only the homogeneous row: this is the whole correction.
            result.SetRow(3, new Vector4(0f, 0f, 0f, 1f));
            return result;
        }

        /// <summary>
        /// The skin the picture is drawn with, for a reader that needs each bone's share of a vertex
        /// (SculptTools/TwinLimit.cs mirrors each share across the plane of the centre bone it hangs
        /// from): per split vertex its four bone weights, and per bone index its frame,
        /// <c>bone.localToWorldMatrix * bindpose</c> (the neutral frame past the bones). These are the
        /// provider's own arrays, so the same numbers <see cref="ComputeVertexBoneMatrix"/> blends: read
        /// them, never write them. False where that method would answer the neutral frame.
        /// </summary>
        internal bool TryReadSkin(out BoneWeight[] weights, out Matrix4x4[] boneFrames)
        {
            if (_boneWeightsVersion != _lastBoneWeightsVersion && _lastRenderer != null)
                RefreshBoneWeights(_lastRenderer, _lastRenderer.sharedMesh != null ? _lastRenderer.sharedMesh.vertexCount : 0);
            weights = _boneWeights;
            boneFrames = _boneMatrices;
            return HasData && weights != null && boneFrames != null && boneFrames.Length >= _boneIndexCeiling;
        }

        public void Dispose()
        {
            _boneMatrices = null;
            _boneWeights = null;
            _skinnedFrom = null;
            _skinnedFromValid = false;
            _skinnedWeights = null;
            _skinnedData = null;
            _matricesChanged = true;
            _skinnedInto = null;
            _skinnedWeldedInto = null;
            DropKeptArrays();
            _boneIndexCeiling = 0;
            _neutralFrame = Matrix4x4.identity;
            _lastRenderer = null;
            _lastRefreshTime = 0;
            HasData = false;
        }

        /// <summary>
        /// A hash of the bone frames this provider caches, so that <see cref="ComputeBoneMatrices"/>
        /// runs again exactly when it would produce something different.
        /// </summary>
        /// <remarks>
        /// FINDING 34, Docs/20-editing-a-posed-mesh.md. This hashed each bone's LOCAL position,
        /// rotation and scale. Moving or rotating the avatar's root in the Hierarchy changes no
        /// bone's local values and every bone's WORLD matrix, so the hash did not move, the refresh
        /// was skipped, and the provider went on serving <c>_boneMatrices</c> from where the avatar
        /// used to be. Survivable while that cache only drew the overlay; since 2.0.22 the
        /// single-mesh sculpt drag pulls the world drag back through those matrices (the SOURCE
        /// FRAME), so a stale cache decides where a vertex lands. Measured on the fixture in
        /// <c>SkinFrameGuardTests</c>: a 0.1 m drag arrived 0.0476 m away — full length, turned by
        /// the avatar's own rotation.
        ///
        /// WHAT IS HASHED, AND WHY IT IS THIS. The quantity the cache is built from is
        /// <c>bones[i].localToWorldMatrix</c>, so that is what is hashed: the hash is then correct
        /// by construction, and no way of moving a bone — posing it, moving an ancestor, moving the
        /// avatar, a parent swap, an animation — can change the matrices without changing it.
        /// Hashing one place the avatar could be moved from, such as the root bone, would close
        /// this report and leave the next one open.
        ///
        /// AND WHAT IT COSTS, because this runs on every frame a bone is moving. Per bone it is now
        /// ONE property read returning the matrix instead of THREE returning position, rotation and
        /// scale, against twelve float mixes instead of ten — the bottom row of a Transform's
        /// matrix is (0,0,0,1) always, so hashing it would mix four constants per bone. Measured on
        /// a 200-bone skeleton, 2000 calls, with one bone moving so the world matrices really are
        /// recomputed rather than served from Unity's cache: <b>0.018 ms per call before, 0.034 ms
        /// after</b>. So it is not free, but +0.016 ms guards a refresh that costs 0.59 ms for one
        /// 80k mesh and 11.39 ms for five (the 2.0.9 figures), and it buys a cache that cannot be
        /// wrong. Nothing is allocated that was not allocated before: <c>smr.bones</c> hands back a
        /// fresh array on every read and is the one allocation here, exactly as it was.
        /// </remarks>
        static int ComputeBoneHash(SkinnedMeshRenderer smr) => ComputeBoneHash(smr, smr.bones);

        /// <summary>The same hash over bones a display pass already read (S3, <see cref="RendererReads"/>).</summary>
        static int ComputeBoneHash(SkinnedMeshRenderer smr, Transform[] bones)
        {
            if (bones == null || bones.Length == 0) return 0;

            unchecked
            {
                // The length is mixed in, and a null bone mixes a sentinel rather than being
                // skipped, so that losing or gaining a bone changes the hash even when every
                // surviving bone stands exactly where it stood.
                int hash = 17 * 31 + bones.Length;
                int usable = 0;
                for (int i = 0; i < bones.Length; i++)
                {
                    if (bones[i] == null) { hash = hash * 31 + NullBoneSentinel; continue; }
                    usable++;
                    Matrix4x4 m = bones[i].localToWorldMatrix;
                    hash = hash * 31 + BitConverter.SingleToInt32Bits(m.m00);
                    hash = hash * 31 + BitConverter.SingleToInt32Bits(m.m01);
                    hash = hash * 31 + BitConverter.SingleToInt32Bits(m.m02);
                    hash = hash * 31 + BitConverter.SingleToInt32Bits(m.m03);
                    hash = hash * 31 + BitConverter.SingleToInt32Bits(m.m10);
                    hash = hash * 31 + BitConverter.SingleToInt32Bits(m.m11);
                    hash = hash * 31 + BitConverter.SingleToInt32Bits(m.m12);
                    hash = hash * 31 + BitConverter.SingleToInt32Bits(m.m13);
                    hash = hash * 31 + BitConverter.SingleToInt32Bits(m.m20);
                    hash = hash * 31 + BitConverter.SingleToInt32Bits(m.m21);
                    hash = hash * 31 + BitConverter.SingleToInt32Bits(m.m22);
                    hash = hash * 31 + BitConverter.SingleToInt32Bits(m.m23);
                }

                // Every entry of the table is then covered: a paired bone by its own matrix, and a
                // missing one by the neutral frame, which is built from a bone whenever there is
                // one. With no usable bone at all the neutral falls through to the renderer's own
                // transform (MeshEditorSession.ComputeMeshToWorldMatrix), so that is hashed here —
                // one extra read, in the one case where no bone was read at all.
                if (usable == 0)
                {
                    Matrix4x4 m = smr.transform.localToWorldMatrix;
                    for (int row = 0; row < 3; row++)
                        for (int col = 0; col < 4; col++)
                            hash = hash * 31 + BitConverter.SingleToInt32Bits(m[row, col]);
                }
                return hash;
            }
        }

        /// <summary>Mixed in for a bone the renderer has lost, so its absence is part of the hash.</summary>
        const int NullBoneSentinel = unchecked((int)0x9E3779B9);
    }
}
