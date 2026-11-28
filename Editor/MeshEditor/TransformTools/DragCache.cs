using BaviGeometry.Common;
using System.Collections.Generic;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;
using BaviGeometry.MeshEditor;

namespace BaviGeometry.MeshEditor.TransformTools
{
    /// <summary>
    /// Caches all per-drag data: affected vertices with start positions and weights
    /// (both original-side and per-axis mirror-side). Built once at drag start,
    /// reused every frame. This fixes Blender-style proportional editing where
    /// weights must remain stable throughout a drag.
    ///
    /// WHAT IS WRITTEN AND HOW STRONGLY comes from TransformReach (2.0.25): the proportional
    /// field measured where the mesh is drawn, its mirror carried, the receiving vertex's mask.
    /// This class only stores those parts with their start positions and frames, and applies a
    /// world drag to them.
    /// </summary>
    class DragCache
    {
        public List<CachedVertex> OriginalSide = new List<CachedVertex>();
        public List<CachedVertex> MirrorX = new List<CachedVertex>();
        public List<CachedVertex> MirrorY = new List<CachedVertex>();
        public List<CachedVertex> MirrorZ = new List<CachedVertex>();
        public List<CachedVertex> AveragedContributions = new List<CachedVertex>();
        public bool UseAveragedProportionalSymmetry;

        // Axis indices with an active symmetry plane. Used by the tearing-prevention
        // fade in ApplyCenterConstraints — no longer a hard center-lock since that
        // setting was removed (Spatial Weighted Average handles center cases natively).
        // The fade reads each vertex's drag-start position on the axis, which is what a
        // per-vertex Dictionary<int, float[]> used to copy out of it (47 MB a Begin on 5 x 80k).
        public int[] LockedAxes;

        // Bind-pose-local <-> world matrices used by Apply methods.
        // When Skinned Display is active and the rig is off its bind pose, these are the blended
        // bone matrix of the DRIVING vertex — the SOURCE FRAME, so gizmo deltas follow the posed
        // view. Otherwise they fall back to data.LocalToWorld / data.WorldToLocal, the edit frame,
        // which is both what the unposed overlay is drawn in and what the skin frame equals at
        // bind. See ResolveDrivingVertex and Core/SourceFrame.cs.
        public Matrix4x4 LocalToWorld;
        public Matrix4x4 WorldToLocal;
        Dictionary<int, Matrix4x4> _ownerToWorld = new Dictionary<int, Matrix4x4>();
        Dictionary<int, Matrix4x4> _worldToOwner = new Dictionary<int, Matrix4x4>();

        internal Matrix4x4 GetEditToWorld(int welded) => _ownerToWorld.TryGetValue(welded, out var matrix) ? matrix : LocalToWorld;
        internal Matrix4x4 GetWorldToEdit(int welded) => _worldToOwner.TryGetValue(welded, out var matrix) ? matrix : WorldToLocal;

        // ── The driver frames by index (SpeedPaths.IndexedDriverFrames; Docs/34, S3 fix 5) ──
        //
        // The old path looks each part's driver frame up in _worldToOwner on every frame, and a
        // move multiplies it by the drag once per part: 57k lookups and products a frame on 5x80k
        // with Symmetry X and 2,000 selected. The new path numbers the distinct driver frames at the
        // build (CachedVertex.Frame), keeps them in a flat array, and a move works out each
        // driver's W2E·drag once per frame; every part of that driver reads it. It is the same
        // matrix (the very value the dictionary holds), the same product on the same inputs, and the
        // parts are still added in the same order, so every position comes out the same to the bit.
        // Frame -1 is the dictionary's miss, WorldToLocal, read live as GetWorldToEdit reads it.
        bool _framesIndexed;                                     // this build numbered the frames
        int _frameCount;
        Matrix4x4[] _frames = System.Array.Empty<Matrix4x4>();   // world → edit of each distinct driver
        Matrix4x4[] _framesToWorld = System.Array.Empty<Matrix4x4>();   // its edit → world, for the build
        Vector3[] _frameMove = System.Array.Empty<Vector3>();    // this frame's W2E·drag, by frame
        Dictionary<int, int> _frameOfDriver = new Dictionary<int, int>();

        /// <summary>The driver frame a part reads: its own entry of the table, or WorldToLocal.</summary>
        ref Matrix4x4 FrameOf(in CachedVertex cv) => ref cv.Frame >= 0 ? ref _frames[cv.Frame] : ref WorldToLocal;

        /// <summary>A move's per-driver products, once a frame: <paramref name="ownMove"/> is WorldToLocal's.</summary>
        void ComputeFrameMoves(Vector3 worldDelta, out Vector3 ownMove)
        {
            ownMove = WorldToLocal.MultiplyVector(worldDelta);
            for (int k = 0; k < _frameCount; k++) _frameMove[k] = _frames[k].MultiplyVector(worldDelta);
            MeshEditorCounters.DriverFrameProducts += _frameCount + 1;
        }

        /// <summary>A part's W2E·drag this frame, from <see cref="ComputeFrameMoves"/>.</summary>
        Vector3 FrameMove(in CachedVertex cv, in Vector3 ownMove) => cv.Frame >= 0 ? _frameMove[cv.Frame] : ownMove;

        void AddFrame(int welded, in Matrix4x4 editToWorld, in Matrix4x4 worldToEdit)
        {
            if (_frameCount == _frames.Length)
            {
                int n = System.Math.Max(16, _frames.Length * 2);
                System.Array.Resize(ref _frames, n);
                System.Array.Resize(ref _framesToWorld, n);
                System.Array.Resize(ref _frameMove, n);
            }
            _frameOfDriver.Add(welded, _frameCount);
            _framesToWorld[_frameCount] = editToWorld;
            _frames[_frameCount++] = worldToEdit;
        }

        int FrameIndexOf(int driver) => _frameOfDriver.TryGetValue(driver, out int k) ? k : -1;

        /// <summary>Every part of this build, for the frame-product counter.</summary>
        int PartCount => OriginalSide.Count + MirrorX.Count + MirrorY.Count + MirrorZ.Count + AveragedContributions.Count;

        void ClearFrameTable()
        {
            _frameCount = 0;
            _frameOfDriver.Clear();
        }

        // Set once per drag when a skin frame turned out to be uninvertible, so the Console gets
        // one line for the drag rather than one per vertex. Finding 25, Docs/20.
        bool _frameFallbackReported;

        /// <summary>
        /// Several meshes: each written vertex's driver gets its own frame, the one that draws it.
        /// An unusable skin frame falls back to the frame of the vertex's own mesh, the brushes'
        /// rule (MeshEditorSession.UsableEditToWorldOfSplit). The session's edit frame is another
        /// mesh's, so falling back to it moved such a vertex through that mesh (finding 43).
        /// </summary>
        internal void CacheOwnerTransforms(MeshEditorSession session)
        {
            _ownerToWorld.Clear();
            _worldToOwner.Clear();
            ClearFrameTable();
            int[][] weldedToOriginal = session.EditData.Weld.WeldedToOriginal;
            void CaptureOne(int welded)
            {
                if (welded < 0 || _ownerToWorld.ContainsKey(welded)) return;
                Matrix4x4 matrix = session.UsableEditToWorldOfSplit(weldedToOriginal[welded][0], ref _frameFallbackReported, "Transform drag");
                _ownerToWorld.Add(welded, matrix);
                if (!_framesIndexed)
                {
                    _worldToOwner.Add(welded, matrix.inverse);
                    return;
                }
                // The new path: the same inverse, once, into the dictionary and the table.
                Matrix4x4 inverse = matrix.inverse;
                _worldToOwner.Add(welded, inverse);
                AddFrame(welded, matrix, inverse);
            }
            void Capture(List<CachedVertex> vertices)
            {
                // Every write reads its DRIVER's frame: a direct part drives itself, and the
                // mirror rule takes a mirrored part's delta from the vertex it mirrors (which a
                // mask can have kept out of the drag). A mirrored part's own frame is never
                // read, so it is not captured: with a mirror on, that halves this work.
                foreach (var cv in vertices) CaptureOne(cv.SourceWeldedIndex);
            }
            Capture(OriginalSide);
            Capture(MirrorX);
            Capture(MirrorY);
            Capture(MirrorZ);
            Capture(AveragedContributions);
        }

        /// <summary>Smoothstep: 0 at center plane, 1 at ±distance.</summary>
        public static float Smoothstep01(float axisPos, float distance)
        {
            if (distance <= 0f) return 1f;
            float t = Mathf.Clamp01(Mathf.Abs(axisPos) / distance);
            return t * t * (3f - 2f * t);
        }

        // Reusable scratch collections
        List<TransformReach.Part> _parts = new List<TransformReach.Part>();
        HashSet<int> _scratch = new HashSet<int>();

        // ── The averaged path's sums, one slot per written vertex (CachedVertex.Slot) ──
        // Each frame adds every part's weighted DELTA into its vertex's slot and divides by the
        // summed weight. Adding deltas, not positions, keeps a pair's two writes exact mirrors of
        // each other (Docs/21, stage 4); flat arrays replace a Dictionary refilled every frame.
        int _slotCount;
        int[] _slotWelded = System.Array.Empty<int>();
        Vector3[] _slotStart = System.Array.Empty<Vector3>();
        Vector3[] _slotDeltaSum = System.Array.Empty<Vector3>();
        float[] _slotWeightSum = System.Array.Empty<float>();
        int[] _slotParts = System.Array.Empty<int>();
        Vector3[] _slotSingle = System.Array.Empty<Vector3>();

        /// <summary>
        /// Build the cache for a transform starting now. <paramref name="pressPicture"/> is a
        /// modal transform's copy of the picture at its start, for a rebuild in the middle of
        /// it (Ctrl+Scroll changes the radius); null means the picture as it stands.
        /// </summary>
        public void BuildForTransform(MeshEditorSession session, PictureSnapshot pressPicture = null)
        {
            _frameFallbackReported = false;
            // Read once per build: a frame applies what its build prepared (fix 5's switch).
            _framesIndexed = SpeedPaths.IndexedDriverFrames;
            OriginalSide.Clear();
            MirrorX.Clear();
            MirrorY.Clear();
            MirrorZ.Clear();
            AveragedContributions.Clear();

            var data = session.EditData;
            ProportionalField field = session.ProportionalFieldAtPress(pressPicture);
            UseAveragedProportionalSymmetry = TransformReach.Collect(session, field, _parts, _scratch);

            // One slot per written vertex, in first-seen order.
            _slotCount = 0;
            _scratchSlots.Clear();
            for (int i = 0; i < _parts.Count; i++)
            {
                TransformReach.Part part = _parts[i];
                int r = part.Receiver, d = part.Driver;
                if (!_scratchSlots.TryGetValue(r, out int slot))
                {
                    slot = _slotCount++;
                    _scratchSlots.Add(r, slot);
                }
                var cv = new CachedVertex
                {
                    WeldedIndex = r,
                    Slot = slot,
                    Weight = part.Weight,
                    Vote = part.Weight,
                    StartLocalPos = data.WeldedPositions[r],
                    MirrorAxis = part.Axis < 0 ? (SymmetryAxis?)null : (SymmetryAxis)part.Axis,
                    // The mirror rule: a mirrored write is driven by the vertex whose delta it
                    // mirrors; a direct write drives itself. A mirror image (MirrorMatch.Spatial,
                    // Docs/34) is a virtual driver: it starts at the receiver's reflection and moves
                    // through its anchor's frame, so a Rotate or Scale swings it by its own lever arm.
                    SourceWeldedIndex = d,
                    SourceStartLocalPos = part.Image ? Reflect(data.WeldedPositions[r], part.Axis) : data.WeldedPositions[d],
                    Frame = -1,
                };
                if (UseAveragedProportionalSymmetry) AveragedContributions.Add(cv);
                else if (part.Axis < 0) OriginalSide.Add(cv);
                else if (part.Axis == 0) MirrorX.Add(cv);
                else if (part.Axis == 1) MirrorY.Add(cv);
                else MirrorZ.Add(cv);
            }
            EnsureSlotArrays(_slotCount);
            foreach (var kv in _scratchSlots)
            {
                _slotWelded[kv.Value] = kv.Key;
                _slotStart[kv.Value] = data.WeldedPositions[kv.Key];
            }

            _blendHolds = UseAveragedProportionalSymmetry ? ApplyCentreBlend(session, data) : null;

            // Active symmetry axes — drives the narrow tearing-prevention fade in
            // ApplyCenterConstraints (Centre Blend Soft; the other two hold through _blendHolds).
            int axes = 0;
            for (int axis = 0; axis < 3; axis++) if (session.IsMirrorAxisActive(axis)) axes++;
            LockedAxes = new int[axes];
            for (int axis = 0, k = 0; axis < 3; axis++) if (session.IsMirrorAxisActive(axis)) LockedAxes[k++] = axis;

            ResolveTransformMatrices(session);
            if (UseAveragedProportionalSymmetry)
                FillWorld(AveragedContributions, data);
            else
                CacheStartWorldPositions(data);
        }

        /// <summary>
        /// The session's end: give back every list, array and dictionary, each sized by the last
        /// drag (page 22, "Lifecycle"). The next build allocates them again. A cache keeps no
        /// reference to a session; this is only the memory. The Scene view's modal transform and
        /// its three gizmo tools each keep one in a static (MeshEditorSceneViewHandler.DropToolsAfterSession).
        /// </summary>
        internal void Drop()
        {
            OriginalSide = new List<CachedVertex>();
            MirrorX = new List<CachedVertex>();
            MirrorY = new List<CachedVertex>();
            MirrorZ = new List<CachedVertex>();
            AveragedContributions = new List<CachedVertex>();
            UseAveragedProportionalSymmetry = false;
            LockedAxes = null;
            _blendHolds = null;
            _ownerToWorld = new Dictionary<int, Matrix4x4>();
            _worldToOwner = new Dictionary<int, Matrix4x4>();
            _parts = new List<TransformReach.Part>();
            _scratch = new HashSet<int>();
            _scratchSlots = new Dictionary<int, int>();
            _slotCount = 0;
            _slotWelded = System.Array.Empty<int>();
            _slotStart = System.Array.Empty<Vector3>();
            _slotDeltaSum = System.Array.Empty<Vector3>();
            _slotWeightSum = System.Array.Empty<float>();
            _slotParts = System.Array.Empty<int>();
            _slotSingle = System.Array.Empty<Vector3>();
            _slideSources = new Dictionary<int, SlideSource>();
            _framesIndexed = false;
            _frameCount = 0;
            _frames = System.Array.Empty<Matrix4x4>();
            _framesToWorld = System.Array.Empty<Matrix4x4>();
            _frameMove = System.Array.Empty<Vector3>();
            _frameOfDriver = new Dictionary<int, int>();
        }

        /// <summary>Fill CachedVertex.StartWorldPos after transform matrices are resolved.</summary>
        void CacheStartWorldPositions(EditableMeshData data)
        {
            FillWorld(OriginalSide, data);
            FillWorld(MirrorX, data);
            FillWorld(MirrorY, data);
            FillWorld(MirrorZ, data);
        }

        void FillWorld(List<CachedVertex> list, EditableMeshData data)
        {
            for (int i = 0; i < list.Count; i++)
            {
                var cv = list[i];
                // The driven vertex goes through its OWN frame, which is the whole point of the
                // mirror rule. For a direct write the two are the same vertex and the same number;
                // a mirrored write's own world start is never read, so it is left unset.
                if (_framesIndexed)
                {
                    // Fix 5: the driver's frame by index, -1 where the dictionaries miss (then
                    // LocalToWorld and WorldToLocal), and its edit-to-world from the table: the very
                    // matrix GetEditToWorld returns, for one lookup instead of two.
                    int k = _frameCount > 0 ? FrameIndexOf(cv.SourceWeldedIndex) : -1;
                    cv.Frame = k;
                    cv.SourceStartWorldPos = (k >= 0 ? _framesToWorld[k] : LocalToWorld).MultiplyPoint3x4(cv.SourceStartLocalPos);
                }
                else
                    cv.SourceStartWorldPos = GetEditToWorld(cv.SourceWeldedIndex).MultiplyPoint3x4(cv.SourceStartLocalPos);
                cv.StartWorldPos = cv.SourceWeldedIndex == cv.WeldedIndex ? cv.SourceStartWorldPos : default;
                list[i] = cv;
            }
        }

        /// <summary>
        /// Pick the world<->local matrix pair used by transform tools.
        /// When Skinned Display is active we use the blended bone matrix for a
        /// representative selected vertex so the gizmo drag direction matches
        /// the posed mesh the user sees. Otherwise fall back to the renderer's
        /// bind-pose transform.
        /// </summary>
        void ResolveTransformMatrices(MeshEditorSession session)
        {
            var data = session.EditData;
            _ownerToWorld.Clear();
            _worldToOwner.Clear();
            ClearFrameTable();
            // The edit frame first, so it is available as the fallback for every guard below.
            LocalToWorld = data.LocalToWorld;
            WorldToLocal = data.WorldToLocal;

            if (session.EditSet.Owners.Count > 1)
            {
                CacheOwnerTransforms(session);
                return;
            }

            // Any part counts: with the selection masked out, a selected vertex still drives
            // its partner, so a drag can be mirrored parts only.
            if (session.SkinnedDisplayActive && session.SkinnedDisplay != null
                && OriginalSide.Count + MirrorX.Count + MirrorY.Count + MirrorZ.Count + AveragedContributions.Count > 0)
            {
                // THE BIND-POSE FAST PATH. Docs/20, Option B step 2. At bind every bone's skin
                // frame IS the edit frame, so the blended frame below only reproduces it — to
                // within the float error of summing four weighted matrices and inverting the
                // result. Returning here instead keeps a bind-pose drag bit-for-bit what it was,
                // which is the whole guarantee this change is allowed to make. O(bones), once per
                // drag, next to a build that is already O(vertices).
                if (SourceFrame.SessionIsAtBindPose(session)) return;

                int repWelded = ResolveDrivingVertex(session);
                int[] copies = repWelded >= 0 ? data.Weld.WeldedToOriginal[repWelded] : null;
                if (copies != null && copies.Length > 0)
                {
                    // Finding 25: a bone scaled to zero, or a vertex with no weight, blends to a
                    // matrix with no 3x3 part. Inverting it gives the zero matrix, and since this
                    // one matrix serves the whole drag, every healthy vertex would freeze with it.
                    // The same rule as each vertex's frame with several meshes; with one mesh the
                    // fallback, the vertex's own mesh's frame, is the edit frame.
                    Matrix4x4 boneMatrix = session.UsableEditToWorldOfSplit(copies[0], ref _frameFallbackReported, "Transform drag");
                    LocalToWorld = boneMatrix;
                    WorldToLocal = boneMatrix.inverse;
                }
            }
        }

        // ONCE PER SELECTION, not once per drag. The swap below is decided by a STATIC condition
        // — this selection, this mask — so a per-drag flag said the same sentence again on every
        // gizmo drag until the user changed the selection, which is noise rather than news.
        // The selection is also the only state that can change the answer, and its ChangeCounter
        // moves whenever it does, so it is the right thing to key on.
        //
        // Static because a session holds one DragCache per transform tool plus ModalTransform's
        // own, and the line is about the session's state, not about which tool asked. The session
        // is held weakly and only ever compared, so remembering it cannot keep an exited session
        // alive, and entering a new one says the line again.
        static readonly System.WeakReference _reportedSession = new System.WeakReference(null);
        static uint _reportedSelectionVersion;
        static int _reportedActiveVertex;

        Dictionary<int, int> _scratchSlots = new Dictionary<int, int>();

        void EnsureSlotArrays(int count)
        {
            if (_slotWelded.Length >= count) return;
            int n = System.Math.Max(count, 16);
            _slotWelded = new int[n];
            _slotStart = new Vector3[n];
            _slotDeltaSum = new Vector3[n];
            _slotWeightSum = new float[n];
            _slotParts = new int[n];
            _slotSingle = new Vector3[n];
        }

        static bool AlreadyReportedDrivingSwap(MeshEditorSession session, int active)
            => ReferenceEquals(_reportedSession.Target, session)
               && _reportedSelectionVersion == session.Selection.ChangeCounter
               && _reportedActiveVertex == active;

        static void RememberDrivingSwap(MeshEditorSession session, int active)
        {
            _reportedSession.Target = session;
            _reportedSelectionVersion = session.Selection.ChangeCounter;
            _reportedActiveVertex = active;
        }

        /// <summary>
        /// Which vertex's skin frame stands for the whole drag: the DRIVING vertex. One frame for
        /// the whole drag on purpose: per-vertex frames are Option C on Docs/20, and the owner has
        /// not authorised them.
        ///
        /// The gizmo is aimed by the same vertex, through the same rule
        /// (TransformTools/DrivingVertex.cs): a selected vertex, the active one first, never a
        /// vertex the proportional field only reached. Finding 26 still holds: the active vertex
        /// outlives selection changes and survives masking, and then another selected vertex
        /// is the better answer, which the Console says once per selection.
        ///
        /// With nothing selected (a command or a test that builds a cache without a selection)
        /// the first part chooses: the first direct write, else the first mirrored write's driver.
        /// </summary>
        int ResolveDrivingVertex(MeshEditorSession session)
        {
            int active = session.Selection.ActiveVertex;
            int driving = DrivingVertex.Resolve(session);
            if (driving < 0)
            {
                driving = OriginalSide.Count > 0 ? OriginalSide[0].WeldedIndex : FirstDirect(AveragedContributions);
                if (driving < 0) driving = FirstDriver(MirrorX);
                if (driving < 0) driving = FirstDriver(MirrorY);
                if (driving < 0) driving = FirstDriver(MirrorZ);
                if (driving < 0) driving = FirstDriver(AveragedContributions);
            }

            if (active >= 0 && driving >= 0 && driving != active && !AlreadyReportedDrivingSwap(session, active))
            {
                RememberDrivingSwap(session, active);
                Debug.Log($"[Mesh Editor] The active vertex ({active}) is not part of this drag, so "
                    + $"its bone frame would not be the one being moved. Using vertex {driving} instead.");
            }
            return driving;
        }

        static int FirstDirect(List<CachedVertex> vertices)
        {
            for (int i = 0; i < vertices.Count; i++)
                if (vertices[i].MirrorAxis == null) return vertices[i].WeldedIndex;
            return -1;
        }

        static int FirstDriver(List<CachedVertex> vertices)
        {
            for (int i = 0; i < vertices.Count; i++)
                if (vertices[i].MirrorAxis != null) return vertices[i].SourceWeldedIndex;
            return -1;
        }

        /// <summary>
        /// Apply a narrow position-based fade near the symmetry plane to prevent
        /// opposite-direction displacement from tearing the mesh at the center.
        /// Uses the base-shape position (from drag start) so classification doesn't
        /// shift as vertices deform.
        /// </summary>
        public Vector3 ApplyCenterConstraints(int weldedIndex, Vector3 newLocalPos, Vector3 startLocalPos)
        {
            if (LockedAxes == null || LockedAxes.Length == 0)
                return newLocalPos;

            // The vertex's drag-start position on the axis classifies it, so the classification
            // does not shift as the drag deforms it.
            const float fadeW = 0.005f;
            for (int i = 0; i < LockedAxes.Length; i++)
            {
                int ax = LockedAxes[i];
                float fade = Smoothstep01(Mathf.Abs(startLocalPos[ax]), fadeW);
                newLocalPos[ax] = startLocalPos[ax]
                    + (newLocalPos[ax] - startLocalPos[ax]) * fade;
            }
            return newLocalPos;
        }

        /// <summary>The bind-space reflection of <paramref name="p"/> across the plane of <paramref name="axis"/>.</summary>
        static Vector3 Reflect(Vector3 p, int axis)
        {
            p[axis] = -p[axis];
            return p;
        }

        // ============================================================
        // Shared static appliers — used by both gizmo tools and modal
        // transform. Each takes a pre-built cache and writes results
        // into session.EditData.WeldedPositions (+ marks dirty + partial mesh apply).
        // ============================================================

        /// <summary>
        /// Fix 5's path for this frame: the build numbered the frames and the switch is still on.
        /// Off at the build, a drag keeps the old path to its end; the dictionaries the old path
        /// reads are filled either way.
        /// </summary>
        bool IndexedThisFrame => _framesIndexed && SpeedPaths.IndexedDriverFrames;

        public static void ApplyMove(MeshEditorSession session, DragCache cache, Vector3 worldDelta)
        {
            var data = session.EditData;
            bool indexed = cache.IndexedThisFrame;

            if (cache.UseAveragedProportionalSymmetry)
            {
                cache.BeginAveragedFrame();
                if (indexed)
                {
                    // Fix 5: each driver's W2E·drag once; its parts read it. The same product of the
                    // same matrix and drag, added in the same order as the old loop below.
                    cache.ComputeFrameMoves(worldDelta, out Vector3 ownMove);
                    for (int i = 0; i < cache.AveragedContributions.Count; i++)
                    {
                        var cv = cache.AveragedContributions[i];
                        Vector3 localDelta = cache.FrameMove(cv, ownMove);
                        Vector3 contributionDelta = cv.MirrorAxis.HasValue
                            ? MirrorDelta(localDelta, cv.MirrorAxis.Value)
                            : localDelta;
                        cache.AccumulateAveraged(cv, contributionDelta * cv.Weight);
                    }
                }
                else
                {
                    MeshEditorCounters.DriverFrameProducts += cache.AveragedContributions.Count;
                    for (int i = 0; i < cache.AveragedContributions.Count; i++)
                    {
                        var cv = cache.AveragedContributions[i];
                        // The mirror rule: convert the drag through the DRIVEN vertex's frame, then
                        // mirror in bind space. Converting through this vertex's own frame and then
                        // flipping an axis is finding 24 and satisfies neither mirror.
                        Vector3 localDelta = cache.GetWorldToEdit(cv.SourceWeldedIndex).MultiplyVector(worldDelta);
                        Vector3 contributionDelta = cv.MirrorAxis.HasValue
                            ? MirrorDelta(localDelta, cv.MirrorAxis.Value)
                            : localDelta;
                        cache.AccumulateAveraged(cv, contributionDelta * cv.Weight);
                    }
                }

                cache.ApplyAveragedPositions(data);
                data.MarkBVHDirty();
                data.ApplyToMeshPartial(session.ActiveMesh);
                return;
            }

            Vector3 own = default;
            if (indexed) cache.ComputeFrameMoves(worldDelta, out own);
            else MeshEditorCounters.DriverFrameProducts += cache.OriginalSide.Count + cache.MirrorX.Count + cache.MirrorY.Count + cache.MirrorZ.Count;
            for (int i = 0; i < cache.OriginalSide.Count; i++)
            {
                var cv = cache.OriginalSide[i];
                // A direct part drives itself, so its frame is its own vertex's either way; the
                // guard keeps the old lookup should a part ever say otherwise.
                Vector3 localDelta = indexed && cv.SourceWeldedIndex == cv.WeldedIndex
                    ? cache.FrameMove(cv, own)
                    : cache.GetWorldToEdit(cv.WeldedIndex).MultiplyVector(worldDelta);
                Vector3 pos = cv.StartLocalPos + localDelta * cv.Weight;
                data.WeldedPositions[cv.WeldedIndex] = cache.ApplyCenterConstraints(cv.WeldedIndex, pos, cv.StartLocalPos);
                data.MarkMeshVertexDirty(cv.WeldedIndex);
            }

            // FINDING 2, and this is the hot one: these three lines run on every mouse-move of a
            // move drag. `cache.MirrorX` is empty unless symmetry X put something in it at
            // mouse-down, so the count is the cheapest possible test of "does this axis have any
            // mirrored write to make" — and it has to be made HERE, because evaluating
            // `session.SymmetryX` as an argument runs the ensure-path whether the callee uses the
            // result or not. Passing all three pulled Y and Z through a rebuild in a session that
            // only ever had X on.
            if (indexed)
            {
                if (cache.MirrorX.Count > 0)
                    ApplyMirrorMoveIndexed(data, cache, cache.MirrorX, session.SymmetryX, own);
                if (cache.MirrorY.Count > 0)
                    ApplyMirrorMoveIndexed(data, cache, cache.MirrorY, session.SymmetryY, own);
                if (cache.MirrorZ.Count > 0)
                    ApplyMirrorMoveIndexed(data, cache, cache.MirrorZ, session.SymmetryZ, own);
            }
            else
            {
                if (cache.MirrorX.Count > 0)
                    ApplyMirrorMoveStatic(data, cache, cache.MirrorX, session.SymmetryX, worldDelta);
                if (cache.MirrorY.Count > 0)
                    ApplyMirrorMoveStatic(data, cache, cache.MirrorY, session.SymmetryY, worldDelta);
                if (cache.MirrorZ.Count > 0)
                    ApplyMirrorMoveStatic(data, cache, cache.MirrorZ, session.SymmetryZ, worldDelta);
            }

            data.MarkBVHDirty();
            data.ApplyToMeshPartial(session.ActiveMesh);
        }

        static void ApplyMirrorMoveStatic(EditableMeshData data, DragCache cache, List<CachedVertex> cached,
            SymmetryMap map, Vector3 worldDelta)
        {
            if (cached.Count == 0 || map == null) return;
            for (int i = 0; i < cached.Count; i++)
            {
                var cv = cached[i];
                // THE MIRROR RULE, enforced: d_v = A^-1 D taken from the DRIVEN vertex, then
                // d_v' = R d_v in bind space. The partner's own frame never enters. Where every
                // frame is the same matrix — single mesh, or any session at the bind pose — this
                // is the same arithmetic as before, and it is one lookup cheaper.
                Vector3 mirrorLocalDelta = cache.GetWorldToEdit(cv.SourceWeldedIndex).MultiplyVector(worldDelta);
                mirrorLocalDelta[(int)map.Axis] = -mirrorLocalDelta[(int)map.Axis];
                Vector3 pos = cv.StartLocalPos + mirrorLocalDelta * cv.Weight;
                data.WeldedPositions[cv.WeldedIndex] = cache.ApplyCenterConstraints(cv.WeldedIndex, pos, cv.StartLocalPos);
                data.MarkMeshVertexDirty(cv.WeldedIndex);
            }
        }

        /// <summary>Fix 5's form of <see cref="ApplyMirrorMoveStatic"/>: the driver's product of this frame, by index.</summary>
        static void ApplyMirrorMoveIndexed(EditableMeshData data, DragCache cache, List<CachedVertex> cached,
            SymmetryMap map, in Vector3 ownMove)
        {
            if (cached.Count == 0 || map == null) return;
            for (int i = 0; i < cached.Count; i++)
            {
                var cv = cached[i];
                Vector3 mirrorLocalDelta = cache.FrameMove(cv, ownMove);
                mirrorLocalDelta[(int)map.Axis] = -mirrorLocalDelta[(int)map.Axis];
                Vector3 pos = cv.StartLocalPos + mirrorLocalDelta * cv.Weight;
                data.WeldedPositions[cv.WeldedIndex] = cache.ApplyCenterConstraints(cv.WeldedIndex, pos, cv.StartLocalPos);
                data.MarkMeshVertexDirty(cv.WeldedIndex);
            }
        }

        public static void ApplyRotation(MeshEditorSession session, DragCache cache, Quaternion totalDelta, Vector3 startPivot)
        {
            var data = session.EditData;
            bool indexed = cache.IndexedThisFrame;
            MeshEditorCounters.DriverFrameProducts += cache.PartCount;

            if (cache.UseAveragedProportionalSymmetry)
            {
                cache.BeginAveragedFrame();
                if (indexed)
                {
                    // Fix 5: a rotation's product depends on each part's weight and start, so it
                    // stays one per part; only the frame comes by index instead of a lookup.
                    for (int i = 0; i < cache.AveragedContributions.Count; i++)
                    {
                        var cv = cache.AveragedContributions[i];
                        Quaternion wd = Quaternion.Slerp(Quaternion.identity, totalDelta, cv.Weight);
                        Vector3 rotated = startPivot + wd * (cv.SourceStartWorldPos - startPivot);
                        Vector3 drivenLocal = cache.FrameOf(cv).MultiplyPoint3x4(rotated);
                        Vector3 drivenDelta = drivenLocal - cv.SourceStartLocalPos;
                        cache.AccumulateAveraged(cv, cv.MirrorAxis.HasValue ? MirrorDelta(drivenDelta, cv.MirrorAxis.Value) : drivenDelta);
                    }
                }
                else for (int i = 0; i < cache.AveragedContributions.Count; i++)
                {
                    var cv = cache.AveragedContributions[i];
                    // The mirror rule for a rotation: rotate the DRIVEN vertex, measure what that
                    // did to it in bind space, and write the bind-space mirror of that. The old
                    // route — mirror the pivot, mirror the world quaternion, apply to the partner
                    // — needed the world quaternion mirrored by a mesh axis, which is only the
                    // same thing when the edit frame is axis-aligned (finding 31).
                    Quaternion wd = Quaternion.Slerp(Quaternion.identity, totalDelta, cv.Weight);
                    Vector3 rotated = startPivot + wd * (cv.SourceStartWorldPos - startPivot);
                    Vector3 drivenLocal = cache.GetWorldToEdit(cv.SourceWeldedIndex).MultiplyPoint3x4(rotated);
                    Vector3 drivenDelta = drivenLocal - cv.SourceStartLocalPos;
                    cache.AccumulateAveraged(cv, cv.MirrorAxis.HasValue ? MirrorDelta(drivenDelta, cv.MirrorAxis.Value) : drivenDelta);
                }

                cache.ApplyAveragedPositions(data);
                data.MarkBVHDirty();
                data.ApplyToMeshPartial(session.ActiveMesh);
                return;
            }

            for (int i = 0; i < cache.OriginalSide.Count; i++)
            {
                var cv = cache.OriginalSide[i];
                Quaternion wd = Quaternion.Slerp(Quaternion.identity, totalDelta, cv.Weight);
                Vector3 rotated = startPivot + wd * (cv.StartWorldPos - startPivot);
                Vector3 localPos = indexed && cv.SourceWeldedIndex == cv.WeldedIndex
                    ? cache.FrameOf(cv).MultiplyPoint3x4(rotated)
                    : cache.GetWorldToEdit(cv.WeldedIndex).MultiplyPoint3x4(rotated);
                data.WeldedPositions[cv.WeldedIndex] = cache.ApplyCenterConstraints(cv.WeldedIndex, localPos, cv.StartLocalPos);
                data.MarkMeshVertexDirty(cv.WeldedIndex);
            }

            // Finding 2, per axis: see the note in ApplyMove.
            if (cache.MirrorX.Count > 0)
                ApplyMirrorRotationStatic(data, cache, cache.MirrorX, session.SymmetryX, totalDelta, startPivot, indexed);
            if (cache.MirrorY.Count > 0)
                ApplyMirrorRotationStatic(data, cache, cache.MirrorY, session.SymmetryY, totalDelta, startPivot, indexed);
            if (cache.MirrorZ.Count > 0)
                ApplyMirrorRotationStatic(data, cache, cache.MirrorZ, session.SymmetryZ, totalDelta, startPivot, indexed);

            data.MarkBVHDirty();
            data.ApplyToMeshPartial(session.ActiveMesh);
        }

        static void ApplyMirrorRotationStatic(EditableMeshData data, DragCache cache, List<CachedVertex> cached,
            SymmetryMap map, Quaternion totalDelta, Vector3 startPivot, bool indexed)
        {
            if (cached.Count == 0 || map == null) return;

            for (int i = 0; i < cached.Count; i++)
            {
                var cv = cached[i];
                // THE MIRROR RULE: rotate the DRIVEN vertex about the real pivot, take the delta
                // that produced in bind space, and mirror that. Nothing about the partner's own
                // frame, its own pivot or a mirrored world quaternion takes part.
                Quaternion wd = Quaternion.Slerp(Quaternion.identity, totalDelta, cv.Weight);
                Vector3 rotated = startPivot + wd * (cv.SourceStartWorldPos - startPivot);
                Vector3 drivenLocal = indexed
                    ? cache.FrameOf(cv).MultiplyPoint3x4(rotated)                              // fix 5
                    : cache.GetWorldToEdit(cv.SourceWeldedIndex).MultiplyPoint3x4(rotated);
                Vector3 localPos = cv.StartLocalPos + MirrorDelta(drivenLocal - cv.SourceStartLocalPos, map.Axis);
                data.WeldedPositions[cv.WeldedIndex] = cache.ApplyCenterConstraints(cv.WeldedIndex, localPos, cv.StartLocalPos);
                data.MarkMeshVertexDirty(cv.WeldedIndex);
            }
        }

        public static void ApplyScale(MeshEditorSession session, DragCache cache, Vector3 totalScale, Vector3 startPivot, Quaternion startRotation)
        {
            var data = session.EditData;
            Quaternion invRot = Quaternion.Inverse(startRotation);
            bool indexed = cache.IndexedThisFrame;
            MeshEditorCounters.DriverFrameProducts += cache.PartCount;

            if (cache.UseAveragedProportionalSymmetry)
            {
                cache.BeginAveragedFrame();

                if (indexed)
                {
                    // Fix 5, as for a rotation: the frame by index, one product per part.
                    for (int i = 0; i < cache.AveragedContributions.Count; i++)
                    {
                        var cv = cache.AveragedContributions[i];
                        Vector3 ws = Vector3.Lerp(Vector3.one, totalScale, cv.Weight);
                        Vector3 localOffset = invRot * (cv.SourceStartWorldPos - startPivot);
                        Vector3 scaled = new Vector3(localOffset.x * ws.x, localOffset.y * ws.y, localOffset.z * ws.z);
                        Vector3 newWorldPos = startPivot + startRotation * scaled;
                        Vector3 drivenLocal = cache.FrameOf(cv).MultiplyPoint3x4(newWorldPos);
                        Vector3 drivenDelta = drivenLocal - cv.SourceStartLocalPos;
                        cache.AccumulateAveraged(cv, cv.MirrorAxis.HasValue ? MirrorDelta(drivenDelta, cv.MirrorAxis.Value) : drivenDelta);
                    }
                }
                else for (int i = 0; i < cache.AveragedContributions.Count; i++)
                {
                    var cv = cache.AveragedContributions[i];
                    // The mirror rule, as for rotation: scale the DRIVEN vertex about the real
                    // pivot and mirror the bind-space delta that came out.
                    Vector3 ws = Vector3.Lerp(Vector3.one, totalScale, cv.Weight);
                    Vector3 localOffset = invRot * (cv.SourceStartWorldPos - startPivot);
                    Vector3 scaled = new Vector3(localOffset.x * ws.x, localOffset.y * ws.y, localOffset.z * ws.z);
                    Vector3 newWorldPos = startPivot + startRotation * scaled;
                    Vector3 drivenLocal = cache.GetWorldToEdit(cv.SourceWeldedIndex).MultiplyPoint3x4(newWorldPos);
                    Vector3 drivenDelta = drivenLocal - cv.SourceStartLocalPos;
                    cache.AccumulateAveraged(cv, cv.MirrorAxis.HasValue ? MirrorDelta(drivenDelta, cv.MirrorAxis.Value) : drivenDelta);
                }

                cache.ApplyAveragedPositions(data);
                data.MarkBVHDirty();
                data.ApplyToMeshPartial(session.ActiveMesh);
                return;
            }

            for (int i = 0; i < cache.OriginalSide.Count; i++)
            {
                var cv = cache.OriginalSide[i];
                Vector3 ws = Vector3.Lerp(Vector3.one, totalScale, cv.Weight);
                Vector3 localOffset = invRot * (cv.StartWorldPos - startPivot);
                Vector3 scaled = new Vector3(localOffset.x * ws.x, localOffset.y * ws.y, localOffset.z * ws.z);
                Vector3 newWorldPos = startPivot + startRotation * scaled;
                Vector3 localPos = indexed && cv.SourceWeldedIndex == cv.WeldedIndex
                    ? cache.FrameOf(cv).MultiplyPoint3x4(newWorldPos)
                    : cache.GetWorldToEdit(cv.WeldedIndex).MultiplyPoint3x4(newWorldPos);
                data.WeldedPositions[cv.WeldedIndex] = cache.ApplyCenterConstraints(cv.WeldedIndex, localPos, cv.StartLocalPos);
                data.MarkMeshVertexDirty(cv.WeldedIndex);
            }

            // Finding 2, per axis: see the note in ApplyMove.
            if (cache.MirrorX.Count > 0)
                ApplyMirrorScaleStatic(data, cache, cache.MirrorX, session.SymmetryX, totalScale, invRot, startPivot, startRotation, indexed);
            if (cache.MirrorY.Count > 0)
                ApplyMirrorScaleStatic(data, cache, cache.MirrorY, session.SymmetryY, totalScale, invRot, startPivot, startRotation, indexed);
            if (cache.MirrorZ.Count > 0)
                ApplyMirrorScaleStatic(data, cache, cache.MirrorZ, session.SymmetryZ, totalScale, invRot, startPivot, startRotation, indexed);

            data.MarkBVHDirty();
            data.ApplyToMeshPartial(session.ActiveMesh);
        }

        static void ApplyMirrorScaleStatic(EditableMeshData data, DragCache cache, List<CachedVertex> cached,
            SymmetryMap map, Vector3 totalScale, Quaternion invRot, Vector3 startPivot, Quaternion startRotation, bool indexed)
        {
            if (cached.Count == 0 || map == null) return;

            for (int i = 0; i < cached.Count; i++)
            {
                var cv = cached[i];
                // THE MIRROR RULE: scale the DRIVEN vertex about the real pivot and write the
                // bind-space mirror of its delta.
                Vector3 ws = Vector3.Lerp(Vector3.one, totalScale, cv.Weight);
                Vector3 localOffset = invRot * (cv.SourceStartWorldPos - startPivot);
                Vector3 scaled = new Vector3(localOffset.x * ws.x, localOffset.y * ws.y, localOffset.z * ws.z);
                Vector3 newWorldPos = startPivot + startRotation * scaled;
                Vector3 drivenLocal = indexed
                    ? cache.FrameOf(cv).MultiplyPoint3x4(newWorldPos)                          // fix 5
                    : cache.GetWorldToEdit(cv.SourceWeldedIndex).MultiplyPoint3x4(newWorldPos);
                Vector3 localPos = cv.StartLocalPos + MirrorDelta(drivenLocal - cv.SourceStartLocalPos, map.Axis);
                data.WeldedPositions[cv.WeldedIndex] = cache.ApplyCenterConstraints(cv.WeldedIndex, localPos, cv.StartLocalPos);
                data.MarkMeshVertexDirty(cv.WeldedIndex);
            }
        }

        /// <summary>
        /// Restore every cached vertex to its drag-start position. Used by modal
        /// transform Cancel to revert without an undo pop.
        /// </summary>
        public static void RestoreStartPositions(MeshEditorSession session, DragCache cache)
        {
            var data = session.EditData;

            if (cache.UseAveragedProportionalSymmetry)
            {
                for (int slot = 0; slot < cache._slotCount; slot++)
                {
                    int w = cache._slotWelded[slot];
                    data.WeldedPositions[w] = cache._slotStart[slot];
                    data.MarkMeshVertexDirty(w);
                }

                data.MarkBVHDirty();
                data.ApplyToMeshPartial(session.ActiveMesh);
                return;
            }

            void Restore(List<CachedVertex> list)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var cv = list[i];
                    data.WeldedPositions[cv.WeldedIndex] = cv.StartLocalPos;
                    data.MarkMeshVertexDirty(cv.WeldedIndex);
                }
            }
            Restore(cache.OriginalSide);
            Restore(cache.MirrorX);
            Restore(cache.MirrorY);
            Restore(cache.MirrorZ);
            data.MarkBVHDirty();
            data.ApplyToMeshPartial(session.ActiveMesh);
        }

        /// <summary>Zero every slot's sums before a frame's parts are added.</summary>
        void BeginAveragedFrame()
        {
            System.Array.Clear(_slotDeltaSum, 0, _slotCount);
            System.Array.Clear(_slotWeightSum, 0, _slotCount);
            System.Array.Clear(_slotParts, 0, _slotCount);
        }

        /// <summary>
        /// One part of a vertex this frame: <paramref name="offset"/> is where the part alone
        /// would move it from its start. The parts are averaged by weight. Offsets, not
        /// positions, are summed, so a mirror pair's two writes are exact mirrors of each other:
        /// the same terms in the other order, which float addition does not mind.
        /// </summary>
        void AccumulateAveraged(in CachedVertex cv, Vector3 offset)
        {
            int slot = cv.Slot;
            _slotSingle[slot] = offset;
            _slotDeltaSum[slot] += offset * cv.Vote;
            _slotWeightSum[slot] += cv.Vote;
            _slotParts[slot]++;
        }

        // Centre Blend's hold flags per slot (CentreBlendRule.Hold), or null under Soft.
        int[] _blendHolds;

        /// <summary>
        /// Centre Blend Narrow Band or Clip at Plane (Core/CentreBlend.cs, 2.0.78) on the averaged
        /// parts: each part's vote (CentreBlendRule.VoteOf: the strongest part of its vertex 1, a clearly
        /// weaker one fading to 0 beyond the band), and each slot's hold flags. Returns null, and leaves every vote its weight, under Soft.
        /// </summary>
        int[] ApplyCentreBlend(MeshEditorSession session, EditableMeshData data)
        {
            CentreBlend blend = MeshEditorSession.CentreBlend;
            if (blend == CentreBlend.Soft) return null;
            SymmetryMap[] maps = session.LiveMirrorMaps();
            float band = CentreBlendRule.BandOf(blend, session.EditFrameScale());
            var outside = new Vector3[_slotCount];
            var holds = new int[_slotCount];
            var best = new float[_slotCount];
            var strongest = new int[_slotCount];
            for (int slot = 0; slot < _slotCount; slot++)
            {
                CentreBlendRule.Of(_slotWelded[slot], _slotStart[slot], band, maps, out outside[slot], out int onPlanes, out int livePlanes);
                holds[slot] = CentreBlendRule.HoldFlags(livePlanes, onPlanes);
                best[slot] = -1f;
            }
            for (int i = 0; i < AveragedContributions.Count; i++)
            {
                CachedVertex cv = AveragedContributions[i];
                if (cv.Weight > best[cv.Slot]) { best[cv.Slot] = cv.Weight; strongest[cv.Slot] = PartOf(cv); }
            }
            for (int i = 0; i < AveragedContributions.Count; i++)
            {
                CachedVertex cv = AveragedContributions[i];
                cv.Vote = CentreBlendRule.VoteOf(PartOf(cv), strongest[cv.Slot], cv.Weight, best[cv.Slot], outside[cv.Slot]);
                AveragedContributions[i] = cv;
            }
            return holds;

            static int PartOf(in CachedVertex cv) => cv.MirrorAxis.HasValue ? (int)cv.MirrorAxis.Value + 1 : 0;
        }

        void ApplyAveragedPositions(EditableMeshData data)
        {
            for (int slot = 0; slot < _slotCount; slot++)
            {
                int parts = _slotParts[slot];
                if (parts == 0) continue;
                float weightSum = _slotWeightSum[slot];
                if (weightSum <= 1e-6f) continue;
                Vector3 start = _slotStart[slot];
                // One part: its offset, exactly. Several: their weighted average.
                Vector3 offset = parts == 1 ? _slotSingle[slot] : _slotDeltaSum[slot] / weightSum;
                int w = _slotWelded[slot];
                data.WeldedPositions[w] = _blendHolds != null
                    ? start + CentreBlendRule.Hold(start, offset, _blendHolds[slot])
                    : ApplyCenterConstraints(w, start + offset, start);
                data.MarkMeshVertexDirty(w);
            }
        }

        // ============================================================
        // Slide (Docs/32): each written vertex follows the slide of a
        // selected vertex, its own or, with proportional editing, the
        // nearest one's (the field's source), at its weight.
        // ============================================================

        struct SlideSource
        {
            public int Slide;    // the slide vertex whose offset is followed, or -1
            public int Welded;   // its welded vertex
        }

        Dictionary<int, SlideSource> _slideSources = new Dictionary<int, SlideSource>();

        /// <summary>
        /// After <see cref="BuildForTransform"/>, for a slide: which selected vertex each driver
        /// follows. <paramref name="field"/> is the proportional field the cache was built from (null
        /// with proportional editing off: every driver is then selected and follows itself).
        /// </summary>
        internal void PrepareSlide(SlideSetup setup, ProportionalField field)
        {
            _slideSources.Clear();
            Dictionary<int, int> nearest = null;
            if (field != null)
            {
                Footprint direct = field.Direct;
                nearest = new Dictionary<int, int>(direct.Count);
                for (int i = 0; i < direct.Count; i++) nearest[direct.Welded[i]] = direct.Source[i];
            }
            void Note(List<CachedVertex> list)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    int driver = list[i].SourceWeldedIndex;
                    if (_slideSources.ContainsKey(driver)) continue;
                    int source = setup.SlideOf(driver) >= 0 ? driver
                        : nearest != null && nearest.TryGetValue(driver, out int n) ? n : driver;
                    _slideSources.Add(driver, new SlideSource { Slide = setup.SlideOf(source), Welded = source });
                }
            }
            Note(OriginalSide);
            Note(MirrorX);
            Note(MirrorY);
            Note(MirrorZ);
            Note(AveragedContributions);
        }

        /// <summary>The slide offset <paramref name="driver"/> follows, in its own edit frame.</summary>
        Vector3 SlideOffsetOf(int driver, Vector3[] offsets)
        {
            if (!_slideSources.TryGetValue(driver, out SlideSource s) || s.Slide < 0) return Vector3.zero;
            Vector3 d = offsets[s.Slide];
            // One frame for every vertex (one mesh): the offset is the driver's as it is. Several
            // meshes: through the world, from the source's mesh to the driver's.
            if (s.Welded == driver || _ownerToWorld.Count == 0) return d;
            return GetWorldToEdit(driver).MultiplyVector(GetEditToWorld(s.Welded).MultiplyVector(d));
        }

        /// <summary>
        /// Write a slide: <paramref name="offsets"/> holds each slide vertex's offset from its start
        /// (edit space, <see cref="SlideSetup.Offsets"/>). A mirrored part takes the mirror of its
        /// driver's, as a move does.
        /// </summary>
        public static void ApplySlide(MeshEditorSession session, DragCache cache, Vector3[] offsets)
        {
            var data = session.EditData;
            if (cache.UseAveragedProportionalSymmetry)
            {
                cache.BeginAveragedFrame();
                for (int i = 0; i < cache.AveragedContributions.Count; i++)
                {
                    var cv = cache.AveragedContributions[i];
                    Vector3 d = cache.SlideOffsetOf(cv.SourceWeldedIndex, offsets);
                    if (cv.MirrorAxis.HasValue) d = MirrorDelta(d, cv.MirrorAxis.Value);
                    cache.AccumulateAveraged(cv, d * cv.Weight);
                }
                cache.ApplyAveragedPositions(data);
                data.MarkBVHDirty();
                data.ApplyToMeshPartial(session.ActiveMesh);
                return;
            }

            void Write(List<CachedVertex> list)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var cv = list[i];
                    Vector3 d = cache.SlideOffsetOf(cv.SourceWeldedIndex, offsets);
                    if (cv.MirrorAxis.HasValue) d = MirrorDelta(d, cv.MirrorAxis.Value);
                    Vector3 pos = cv.StartLocalPos + d * cv.Weight;
                    data.WeldedPositions[cv.WeldedIndex] = cache.ApplyCenterConstraints(cv.WeldedIndex, pos, cv.StartLocalPos);
                    data.MarkMeshVertexDirty(cv.WeldedIndex);
                }
            }
            Write(cache.OriginalSide);
            Write(cache.MirrorX);
            Write(cache.MirrorY);
            Write(cache.MirrorZ);
            data.MarkBVHDirty();
            data.ApplyToMeshPartial(session.ActiveMesh);
        }

        /// <summary>
        /// A move by an offset in the edit space, written as it is through no frame (the Position
        /// panel's Local values, Docs/31 T4): each part moves by it at its weight, a mirrored part
        /// by its mirror, as a world move's parts do once converted.
        /// </summary>
        public static void ApplyEditMove(MeshEditorSession session, DragCache cache, Vector3 editDelta)
        {
            var data = session.EditData;
            if (cache.UseAveragedProportionalSymmetry)
            {
                cache.BeginAveragedFrame();
                for (int i = 0; i < cache.AveragedContributions.Count; i++)
                {
                    var cv = cache.AveragedContributions[i];
                    Vector3 d = cv.MirrorAxis.HasValue ? MirrorDelta(editDelta, cv.MirrorAxis.Value) : editDelta;
                    cache.AccumulateAveraged(cv, d * cv.Weight);
                }
                cache.ApplyAveragedPositions(data);
                data.MarkBVHDirty();
                data.ApplyToMeshPartial(session.ActiveMesh);
                return;
            }
            void Write(List<CachedVertex> list)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var cv = list[i];
                    Vector3 d = cv.MirrorAxis.HasValue ? MirrorDelta(editDelta, cv.MirrorAxis.Value) : editDelta;
                    Vector3 pos = cv.StartLocalPos + d * cv.Weight;
                    data.WeldedPositions[cv.WeldedIndex] = cache.ApplyCenterConstraints(cv.WeldedIndex, pos, cv.StartLocalPos);
                    data.MarkMeshVertexDirty(cv.WeldedIndex);
                }
            }
            Write(cache.OriginalSide);
            Write(cache.MirrorX);
            Write(cache.MirrorY);
            Write(cache.MirrorZ);
            data.MarkBVHDirty();
            data.ApplyToMeshPartial(session.ActiveMesh);
        }

        static Vector3 MirrorDelta(Vector3 delta, SymmetryAxis axis)
        {
            delta[(int)axis] = -delta[(int)axis];
            return delta;
        }

        // Gone with the mirror rule: MirrorWorldPivot and a local MirrorRotation. Both existed to
        // rebuild the drag on the partner's side — a mirrored pivot and a mirrored world rotation
        // — which the rule replaces with one bind-space mirror of the driven vertex's delta.
        // SymmetryMap.MirrorRotation is no longer called from here at all, so finding 31 (a world
        // quaternion mirrored by a mesh axis index) cannot reach a mirrored write through
        // DragCache any more.
    }
}
