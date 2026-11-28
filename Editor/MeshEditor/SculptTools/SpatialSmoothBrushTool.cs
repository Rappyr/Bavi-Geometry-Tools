using BaviGeometry.Common;
using System.Collections.Generic;
using System.Diagnostics;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.SculptTools
{
    /// <summary>
    /// Smooth brush that smooths blendshape deltas in 3D space by a Gaussian-weighted average of
    /// nearby vertices' deltas. Topology-independent: works across disconnected geometry, UV
    /// seams and irregular triangle density.
    ///
    /// Deltas are measured from the base mesh (before any blendshape), so the smooth acts on the
    /// whole blendshape deformation — cleaning up spikes and stray vertices in the shape itself.
    ///
    /// TWO DISTANCES, TWO SPACES (Docs/21-two-spaces.md).
    ///
    /// | Question | Space | Why |
    /// |---|---|---|
    /// | Which vertices does the brush reach, how strongly | The picture at the press (<see cref="TickReach"/>), world units | It is what the ring covers |
    /// | Which neighbours a vertex is averaged with (the kernel) | Bind space, the mesh's own | Which vertices are neighbours is a property of the shape, whatever the pose |
    ///
    /// THE KERNEL'S SIZE is half the brush radius, turned into bind units once per stroke by the
    /// scale of the frame that draws the pressed vertex (<see cref="MeshEditorSession.WorldUnitsPerBindUnit"/>).
    /// It used to divide by the edit frame's scale, which is another mesh's in a merged mesh
    /// whose parts are stored at different scales. One scale serves the whole stroke: a stroke
    /// pressed on a part stored at 0.733 and dragged onto one stored at 1 averages over a kernel
    /// 1.36 times wider there than half the ring. That is a smoothing width, not a reach.
    ///
    /// EACH TICK READS, THEN WRITES. Every reached vertex's new position is worked out from the
    /// positions as the tick found them, and only then written, so the result does not depend on
    /// the order the reach lists the vertices in. (Before 2.0.25 each vertex read neighbours the
    /// same tick had already moved, in the order of its own grid.)
    /// </summary>
    public class SpatialSmoothBrushTool
    {
        bool _isDragging;
        readonly TickReach _reach = new TickReach();

        // Stroke-lifetime data (built on mouse-down, reused across drags and strokes)
        Vector3[] _bindWelded;                      // bind positions at the press (TickReach's copy): the kernel's space
        Vector3[] _baseWelded = System.Array.Empty<Vector3>();   // base mesh positions (no blendshape), for the deltas
        readonly PointGrid _kernelGrid = new PointGrid();
        readonly List<int> _neighbours = new List<int>();
        float _kernelRadius;                        // bind units
        float _kernelRadiusSq;
        float _invTwoSigmaSq;                       // 1/(2σ²) for the Gaussian
        bool _frameReported;

        // Per-tick gather: each reached vertex once, with the largest weight any part gave it,
        // and its new position until the tick writes them all.
        readonly List<int> _affectedWelded = new List<int>();
        readonly List<float> _weights = new List<float>();
        readonly List<Vector3> _smoothed = new List<Vector3>();
        readonly List<int> _smoothedWelded = new List<int>();
        int[] _gatherStamp = System.Array.Empty<int>();
        int[] _gatherSlot = System.Array.Empty<int>();
        int _gatherGeneration;

        /// <summary>A cancel (focus lost, a key, the session's end): the stroke and its buffers go.</summary>
        public void CancelDrag()
        {
            _isDragging = false;
            _bindWelded = null;
            _baseWelded = System.Array.Empty<Vector3>();
            _gatherStamp = System.Array.Empty<int>();
            _gatherSlot = System.Array.Empty<int>();
            _baseStamp = System.Array.Empty<int>();
            _baseOwners = null;
            _splitOffsets = null;
            _weldedToSplit = null;
            // The lists' arrays go too: Clear keeps their size, as long as the largest reach or
            // kernel so far (found when SessionEndReleaseTests began stroking this brush, S3).
            DropList(_affectedWelded);
            DropList(_weights);
            DropList(_smoothed);
            DropList(_smoothedWelded);
            DropList(_neighbours);
            _kernelGrid.Drop();
            foreach (PointGrid grid in _meshGrids) grid.Drop();
            _meshGrids = System.Array.Empty<PointGrid>();
            _meshGridStamp = System.Array.Empty<int>();
            _weldedOffsets = null;
            foreach (ClusterGrid grid in _groupGrids) grid.Drop();
            _groupGrids = System.Array.Empty<ClusterGrid>();
            _groupGridStamp = _groupBase = _groupDeltaStamp = _groupWrittenStamp = System.Array.Empty<int>();
            _groupDelta = System.Array.Empty<Vector3>();
            _groupTotal = 0;
            DropList(_nearGroups);
            _groupsToRefresh.Clear();
            _groupsToRefresh.Capacity = 0;
            _reach.Drop();
            DropKeptKernels();
        }

        static void DropList<T>(List<T> list)
        {
            list.Clear();
            list.Capacity = 0;
        }

        public void OnSceneGUI(MeshEditorSession session, SceneView sceneView, Event evt)
        {
            var brush = session.SculptBrush;

            if (brush.IsAdjusting)
            {
                HandleAdjustMode(session, sceneView, evt, brush);
                return;
            }

            // MOUSEDOWN: the picture and the kernel grid, then the first smooth pass
            if (evt.type == EventType.MouseDown && evt.button == 0 && !evt.alt)
            {
                BVHHit hit = session.RaycastPicture(evt.mousePosition);
                if (hit.Valid)
                {
                    BeginStroke(session, hit);
                    evt.Use();
                    sceneView.Repaint();
                }
                return;
            }

            // MOUSEDRAG: gather where the cursor is in the press's picture, then smooth
            if (evt.type == EventType.MouseDrag && _isDragging)
            {
                DragStroke(session, HandleUtility.GUIPointToWorldRay(evt.mousePosition));
                evt.Use();
                sceneView.Repaint();
                return;
            }

            // MOUSEUP: finalize mesh
            if (evt.type == EventType.MouseUp && evt.button == 0 && _isDragging)
            {
                EndStroke(session);
                sceneView.Repaint();
                evt.Use();
            }
        }

        // ── The stroke, after the raycast ──
        // The mouse handler above is the only caller in the editor. Tests and benchmarks call the
        // same methods: the press with a hit from the press's raycast (RaycastPicture), the drag
        // with the ray, which DragStroke raycasts in the press's picture as the handler does.

        /// <summary>The press: undo, the picture, the kernel grid, the first gather and smooth.</summary>
        internal void BeginStroke(MeshEditorSession session, BVHHit hit)
        {
            // Nothing of a last stroke survives a press, even one that throws below.
            _isDragging = false;
            _reach.End();
            long t0 = Stopwatch.GetTimestamp();
            session.RecordUndo("Smooth Blendshape", includeWeights: false);   // a shape stroke (2.0.76)
            long t1 = Stopwatch.GetTimestamp();
            _reach.Begin(session);
            long t2 = Stopwatch.GetTimestamp();
            PrepareKernel(session, hit);
            long t3 = Stopwatch.GetTimestamp();
            MeshEditorCounters.SmoothPressUndoTicks += t1 - t0;
            MeshEditorCounters.SmoothPressReachTicks += t2 - t1;
            MeshEditorCounters.SmoothPressKernelTicks += t3 - t2;
            _strokeApplied = false;
            BeginKeptKernels(session.EditData.Weld.WeldedCount);
            Gather(session, hit);
            ApplySmooth(session);
            _isDragging = true;
        }

        /// <summary>One mouse-move: the ray raycast in the press's picture, then the gather and smooth there.</summary>
        /// <returns>False when the ray missed the picture: nothing changed.</returns>
        internal bool DragStroke(MeshEditorSession session, Ray worldRay)
        {
            BVHHit hit = _reach.Raycast(session, worldRay);
            if (hit.Valid) DragStroke(session, hit);
            return hit.Valid;
        }

        /// <summary>One mouse-move with its hit already found in the press's picture.</summary>
        internal void DragStroke(MeshEditorSession session, BVHHit hit)
        {
            Gather(session, hit);
            ApplySmooth(session);
        }

        /// <summary>The release.</summary>
        internal void EndStroke(MeshEditorSession session)
        {
            _isDragging = false;
            _bindWelded = null;
            _affectedWelded.Clear();
            _weights.Clear();
            _reach.End();
            // The release writes nothing the last tick did not mark (Core/MovedVertexLog.cs, S3).
            session.EditData.MovedVertices?.NextCommitAddsNoWrites();
            session.EditData.ApplyToMesh(session.ActiveMesh);
            session.EditData.MarkBVHDirty();
        }

        internal bool IsStroking => _isDragging;

        bool _strokeApplied;   // this stroke has applied once, in full

        /// <summary>
        /// A tick's apply: the stroke's first in full, every later one only what the tick marked
        /// (EditableMeshData.ApplyMarkedToMesh, Docs/35 A). Every write here is marked.
        /// </summary>
        void ApplyTick(MeshEditorSession session, EditableMeshData data)
        {
            if (_strokeApplied) data.ApplyMarkedToMesh(session.ActiveMesh);
            else
            {
                data.ApplyToMesh(session.ActiveMesh);
                _strokeApplied = true;
            }
        }

        /// <summary>The vertices the last gather reached, in the order the smooth visits them.</summary>
        internal void CopyGathered(List<int> welded)
        {
            welded.Clear();
            welded.AddRange(_affectedWelded);
        }

        // ── The kernel, in bind space (once per stroke) ──

        void PrepareKernel(MeshEditorSession session, BVHHit hit)
        {
            var data = session.EditData;
            int weldedCount = data.Weld.WeldedCount;
            int pressed = data.Weld.OriginalToWelded[hit.NearestVertexOriginal];
            _frameReported = false;
            float worldPerBind = session.WorldUnitsPerBindUnit(pressed, ref _frameReported, "Smooth Blendshape");
            _kernelRadius = session.SculptBrush.Radius * 0.5f / worldPerBind;
            _kernelRadiusSq = _kernelRadius * _kernelRadius;
            float sigma = _kernelRadius * 0.33f;
            _invTwoSigmaSq = 1f / (2f * sigma * sigma);

            // The bind positions at the press: the kernel's neighbourhoods stay put while the
            // stroke moves the vertices. TickReach took the copy; this only reads it.
            _bindWelded = _reach.BindAtPress;

            // Base mesh positions (without blendshape) for the deltas:
            // delta = current - base = the whole blendshape plus the sculpt.
            if (_baseWelded.Length < weldedCount) _baseWelded = new Vector3[weldedCount];
            // Several meshes: each mesh's, the first time the stroke reaches it (EnsureBaseOf).
            if (!PrepareLazyBase(session, data))
            {
                Vector3[] origPositions = session.GetBasisPositionsSplit();
                if (origPositions != null)
                {
                    for (int w = 0; w < weldedCount; w++)
                        _baseWelded[w] = origPositions[data.Weld.WeldedToOriginal[w][0]];
                }
                else
                {
                    // Base mesh mode: the deltas are the user's sculpt edits.
                    System.Array.Copy(_bindWelded, _baseWelded, weldedCount);
                }
            }

            // Cell = kernel radius: a kernel query reads the 27 cells around a vertex.
            _gridPerMesh = SpeedPaths.KernelGridPerMesh && data.WeldedOwners != null && data.OwnerWeldedOffsets != null;
            if (_gridPerMesh)
            {
                // B (2.0.87, Docs/35): a grid per mesh, built when the stroke first needs it.
                int meshes = data.OwnerWeldedOffsets.Length - 1;
                if (_meshGrids.Length < meshes)
                {
                    int had = _meshGrids.Length;
                    System.Array.Resize(ref _meshGrids, meshes);
                    System.Array.Resize(ref _meshGridStamp, meshes);
                    for (int o = had; o < meshes; o++) _meshGrids[o] = new PointGrid();
                }
                if (++_meshGridGeneration == int.MaxValue) { System.Array.Clear(_meshGridStamp, 0, _meshGridStamp.Length); _meshGridGeneration = 1; }
                _weldedOffsets = data.OwnerWeldedOffsets;
            }
            else
                _kernelGrid.Build(_bindWelded, weldedCount, Mathf.Max(_kernelRadius, 1e-6f));
            PrepareGroups(data);
        }

        // ── The base positions, a mesh at a time (2.0.87, Docs/35 D) ──
        //
        // Every base position a stroke reads belongs to the mesh of the vertex being smoothed (the
        // vertex, its neighbours, its groups' members), so each mesh's base positions are made
        // the first time the stroke reaches it, by the arithmetic of the whole copy
        // (MeshEditSet.GetBasisPositionsSplit: the mesh's basis, turned into edit space), instead
        // of every mesh's at the press: 7 ms of the owner's avatar's press.

        bool _baseLazy;
        IReadOnlyList<MeshEditOwner> _baseOwners;
        int[] _splitOffsets;
        int[][] _weldedToSplit;
        int[] _baseStamp = System.Array.Empty<int>();
        int _baseGeneration;

        /// <summary>True when the base positions are made a mesh at a time this stroke (several meshes, outside a mesh view).</summary>
        bool PrepareLazyBase(MeshEditorSession session, EditableMeshData data)
        {
            _baseLazy = !session.InOwnerContext && session.EditSet != null && data.WeldedOwners != null
                && data.OwnerWeldedOffsets != null && data.OwnerSplitOffsets != null;
            if (!_baseLazy) return false;
            _baseOwners = session.EditSet.Owners;
            _splitOffsets = data.OwnerSplitOffsets;
            _weldedToSplit = data.Weld.WeldedToOriginal;
            _weldedOffsets = data.OwnerWeldedOffsets;
            int meshes = data.OwnerWeldedOffsets.Length - 1;
            if (_baseStamp.Length < meshes) System.Array.Resize(ref _baseStamp, meshes);
            if (++_baseGeneration == int.MaxValue) { System.Array.Clear(_baseStamp, 0, _baseStamp.Length); _baseGeneration = 1; }
            return true;
        }

        /// <summary>Mesh <paramref name="o"/>'s base positions, made the first time this stroke asks.</summary>
        void EnsureBaseOf(int o)
        {
            if (!_baseLazy || _baseStamp[o] == _baseGeneration) return;
            MeshEditOwner owner = _baseOwners[o];
            Vector3[] local = owner.Shapes.Basis.PositionsSplit;
            Matrix4x4 localToEdit = owner.LocalToEdit;
            int splitStart = _splitOffsets[o];
            for (int w = _weldedOffsets[o]; w < _weldedOffsets[o + 1]; w++)
                _baseWelded[w] = localToEdit.MultiplyPoint3x4(local[_weldedToSplit[w][0] - splitStart]);
            _baseStamp[o] = _baseGeneration;
        }

        // ── B: a kernel grid per mesh (2.0.87, Docs/35; SpeedPaths.KernelGridPerMesh) ──
        //
        // A kernel averages its own mesh's vertices only, so a grid of every mesh's vertices made
        // each query scan the other layers in the same cells and throw them away: at the bind pose
        // a body, its underwear and the trousers lie in the same cells. Each mesh's grid holds its
        // own welded range, in the same absolute cells, so a query gives that mesh's candidates in
        // the order the shared grid gave them, and every sum comes out the same to the bit.

        bool _gridPerMesh;
        PointGrid[] _meshGrids = System.Array.Empty<PointGrid>();
        int[] _meshGridStamp = System.Array.Empty<int>();
        int _meshGridGeneration;
        int[] _weldedOffsets;

        /// <summary>The grid a kernel around <paramref name="w"/> looks in: its mesh's, or the shared one.</summary>
        PointGrid KernelGridOf(int w, int[] owners)
        {
            if (!_gridPerMesh) return _kernelGrid;
            int o = owners[w];
            if (_meshGridStamp[o] != _meshGridGeneration)
            {
                int start = _weldedOffsets[o];
                _meshGrids[o].Build(_bindWelded, start, _weldedOffsets[o + 1] - start, Mathf.Max(_kernelRadius, 1e-6f));
                _meshGridStamp[o] = _meshGridGeneration;
            }
            return _meshGrids[o];
        }

        // ── C: a kernel whose cost does not grow with density (2.0.87, Docs/35) ──
        //
        // A kernel averages every vertex of its mesh within half the brush radius. The vertices a
        // stroke reaches grow with the radius squared, and so do each one's neighbours: on the
        // owner's avatar a 10 cm stroke needed 6,800 vertices × 800 neighbours, past the kept pool,
        // and every tick then worked out every kernel again (885 ms a tick). Where a vertex's
        // neighbourhood holds more than ExactKernelCandidates vertices, its kernel weighs small
        // groups instead (Core/ClusterGrid.cs): each fine cell of a sixth of the kernel radius, at
        // its centre, by its vertex count, with the sum of its vertices' changes. That is the same
        // Gaussian average with every vertex of a group moved to the group's centre: a group of one
        // vertex is that vertex, and a larger group differs only by how far its vertices lie from
        // its centre (a cell is half the Gaussian's width). Measured on a dense mesh under a 12 cm
        // brush (ShapeSmoothGroupKernelTests): no vertex lands farther from the exact result than
        // 0.9 % of the largest smoothing step, 1 % root mean square. A slope term from each group's
        // first moment was tried and changed that by under a hundredth of itself, so it is not kept.
        // A neighbourhood at or under the limit takes the exact kernel, unchanged to the bit.
        //
        // EVERY PATH THE SAME. The old loop, the kept kernels and a kernel the pool cannot keep all
        // work a vertex out by the same arithmetic in the same order, and the groups' sums of
        // changes are made from the positions at the start of the tick and refreshed after its
        // writes, so the speed paths still give the same result to the bit.

        /// <summary>
        /// A neighbourhood (the 27 coarse cells around a vertex, each a kernel radius wide) of more
        /// vertices than this takes the group kernel. A field so a test can force the groups.
        /// </summary>
        internal static int ExactKernelCandidates = 768;

        bool _groupsAvailable;
        ClusterGrid[] _groupGrids = System.Array.Empty<ClusterGrid>();
        int[] _groupGridStamp = System.Array.Empty<int>();
        int[] _groupBase = System.Array.Empty<int>();
        int _groupTotal, _groupGeneration;
        Vector3[] _groupDelta = System.Array.Empty<Vector3>();     // per group of this stroke: the sum of its vertices' changes
        int[] _groupDeltaStamp = System.Array.Empty<int>();        // == _groupGeneration once worked out this stroke
        int[] _groupWrittenStamp = System.Array.Empty<int>();
        int _groupWrittenTick;
        readonly List<int> _nearGroups = new List<int>();
        readonly List<long> _groupsToRefresh = new List<long>();  // mesh << 32 | group, to work out again after a write

        void PrepareGroups(EditableMeshData data)
        {
            _groupsAvailable = data.WeldedOwners != null && data.OwnerWeldedOffsets != null;
            if (!_groupsAvailable) return;
            _weldedOffsets = data.OwnerWeldedOffsets;
            int meshes = data.OwnerWeldedOffsets.Length - 1;
            if (_groupGrids.Length < meshes)
            {
                int had = _groupGrids.Length;
                System.Array.Resize(ref _groupGrids, meshes);
                System.Array.Resize(ref _groupGridStamp, meshes);
                System.Array.Resize(ref _groupBase, meshes);
                for (int o = had; o < meshes; o++) _groupGrids[o] = new ClusterGrid();
            }
            if (++_groupGeneration == int.MaxValue)
            {
                System.Array.Clear(_groupGridStamp, 0, _groupGridStamp.Length);
                System.Array.Clear(_groupDeltaStamp, 0, _groupDeltaStamp.Length);
                _groupGeneration = 1;
            }
            _groupTotal = 0;
        }

        /// <summary>Mesh <paramref name="o"/>'s groups for this stroke, made the first time the stroke needs them.</summary>
        ClusterGrid GroupGridOf(int o)
        {
            ClusterGrid grid = _groupGrids[o];
            if (_groupGridStamp[o] == _groupGeneration) return grid;
            int start = _weldedOffsets[o];
            // A hair under a sixth, so a coarse cell (six fine cells) is never narrower than the kernel radius.
            grid.Build(_bindWelded, start, _weldedOffsets[o + 1] - start, _kernelRadius / (ClusterGrid.CoarseFactor + 0.001f));
            _groupGridStamp[o] = _groupGeneration;
            _groupBase[o] = _groupTotal;
            _groupTotal += grid.Count;
            if (_groupDelta.Length < _groupTotal)
            {
                int n = System.Math.Max(_groupTotal, System.Math.Max(1024, _groupDelta.Length * 2));
                System.Array.Resize(ref _groupDelta, n);
                System.Array.Resize(ref _groupDeltaStamp, n);
                System.Array.Resize(ref _groupWrittenStamp, n);
            }
            return grid;
        }

        /// <summary>
        /// True when <paramref name="w"/>'s kernel weighs groups: its mesh's groups near it are left
        /// in _nearGroups, with the grid and the first group number of that mesh.
        /// </summary>
        bool GroupsAround(int w, int[] owners, Vector3 bindPos, out ClusterGrid grid, out int groupBase)
        {
            grid = null;
            groupBase = 0;
            if (!_groupsAvailable) return false;
            int o = owners[w];
            grid = GroupGridOf(o);
            if (grid.VerticesNear(bindPos) <= ExactKernelCandidates) return false;
            grid.Near(bindPos, _nearGroups);
            groupBase = _groupBase[o];
            return true;
        }

        /// <summary>Group <paramref name="local"/>'s sum of changes, worked out from the current positions the first time this stroke asks.</summary>
        void EnsureGroupDelta(ClusterGrid grid, int local, int id, Vector3[] positions)
        {
            if (_groupDeltaStamp[id] == _groupGeneration) return;
            _groupDelta[id] = GroupDeltaNow(grid, local, positions);
            _groupDeltaStamp[id] = _groupGeneration;
        }

        /// <summary>Group <paramref name="local"/>'s sum of changes from the current positions, in ascending vertex order.</summary>
        Vector3 GroupDeltaNow(ClusterGrid grid, int local, Vector3[] positions)
        {
            Vector3 sum = Vector3.zero;
            int first = grid.MemberStart[local], end = first + grid.Size[local];
            for (int k = first; k < end; k++)
            {
                int m = grid.Members[k];
                sum += positions[m] - _baseWelded[m];
            }
            return sum;
        }

        /// <summary>After a tick's writes: every group this stroke has worked out that holds a written vertex, worked out again.</summary>
        void RefreshWrittenGroups(List<int> written, int[] owners, Vector3[] positions)
        {
            if (!_groupsAvailable || _groupTotal == 0) return;
            if (++_groupWrittenTick == int.MaxValue) { System.Array.Clear(_groupWrittenStamp, 0, _groupWrittenStamp.Length); _groupWrittenTick = 1; }
            _groupsToRefresh.Clear();
            for (int i = 0; i < written.Count; i++)
            {
                int w = written[i];
                int o = owners[w];
                if (_groupGridStamp[o] != _groupGeneration) continue;
                int local = _groupGrids[o].GroupOf[w - _weldedOffsets[o]];
                int id = _groupBase[o] + local;
                if (_groupDeltaStamp[id] != _groupGeneration || _groupWrittenStamp[id] == _groupWrittenTick) continue;
                _groupWrittenStamp[id] = _groupWrittenTick;
                _groupsToRefresh.Add(((long)o << 32) | (uint)local);
            }
            for (int i = 0; i < _groupsToRefresh.Count; i++)
            {
                int o = (int)(_groupsToRefresh[i] >> 32), local = (int)(_groupsToRefresh[i] & 0xFFFFFFFF);
                _groupDelta[_groupBase[o] + local] = GroupDeltaNow(_groupGrids[o], local, positions);
            }
        }

        /// <summary>
        /// <paramref name="w"/>'s smoothing target worked out in full: the exact kernel over its
        /// neighbours, or the group kernel. False when the kernel weighs nothing.
        /// </summary>
        bool SmoothTarget(int w, int[] owners, Vector3[] positions, out Vector3 target)
        {
            Vector3 bindPos = _bindWelded[w];
            Vector3 weightedDeltaSum = Vector3.zero;
            float totalGaussianWeight = 0f;
            MeshEditorCounters.SmoothKernels++;
            if (GroupsAround(w, owners, bindPos, out ClusterGrid grid, out int groupBase))
            {
                for (int k = 0; k < _nearGroups.Count; k++)
                {
                    int c = _nearGroups[k];
                    float distSq = (grid.Centre[c] - bindPos).sqrMagnitude;
                    if (distSq > _kernelRadiusSq) continue;
                    float gw = Mathf.Exp(-distSq * _invTwoSigmaSq);
                    EnsureGroupDelta(grid, c, groupBase + c, positions);
                    weightedDeltaSum += _groupDelta[groupBase + c] * gw;
                    totalGaussianWeight += gw * grid.Size[c];
                }
            }
            else
            {
                KernelGridOf(w, owners).Candidates(bindPos, _kernelRadius, _neighbours);
                for (int k = 0; k < _neighbours.Count; k++)
                {
                    int nb = _neighbours[k];
                    if (owners != null && owners[nb] != owners[w]) continue;
                    float distSq = (_bindWelded[nb] - bindPos).sqrMagnitude;
                    if (distSq > _kernelRadiusSq) continue;
                    float gw = Mathf.Exp(-distSq * _invTwoSigmaSq);
                    weightedDeltaSum += (positions[nb] - _baseWelded[nb]) * gw;
                    totalGaussianWeight += gw;
                }
            }
            if (totalGaussianWeight < 1e-6f) { target = default; return false; }
            target = _baseWelded[w] + weightedDeltaSum / totalGaussianWeight;
            return true;
        }

        // ── The gather, in the picture (every tick) ──

        void Gather(MeshEditorSession session, BVHHit hit)
        {
            long start = Stopwatch.GetTimestamp();
            GatherParts(session, hit);
            MeshEditorCounters.SmoothGatherTicks += Stopwatch.GetTimestamp() - start;
        }

        void GatherParts(MeshEditorSession session, BVHHit hit)
        {
            var data = session.EditData;
            var brush = session.SculptBrush;
            _reach.Measure(session, hit, brush.Radius, brush.Falloff, brush.SoftEnds);

            int n = data.Weld.WeldedCount;
            if (_gatherStamp.Length < n) { _gatherStamp = new int[n]; _gatherSlot = new int[n]; _gatherGeneration = 0; }
            if (++_gatherGeneration == int.MaxValue) { System.Array.Clear(_gatherStamp, 0, _gatherStamp.Length); _gatherGeneration = 1; }
            _affectedWelded.Clear();
            _weights.Clear();

            // Each vertex once, keeping the largest weight: the direct part, then each carried one.
            AddPart(_reach.Direct);
            for (int axis = 0; axis < 3; axis++)
            {
                Footprint carried = _reach.Carried(axis);
                if (carried != null) AddPart(carried);
            }

            // Side Lock X: only the side under the cursor is smoothed, tick by tick, as it always
            // was. Which side is a mesh question: the point's bind position at the press.
            if (session.SideLockX)
            {
                float sideSign = _reach.BindPointOf(hit, data).x < 0f ? -1f : 1f;
                SymmetryMap map = session.SymmetryX;
                int kept = 0;
                for (int i = 0; i < _affectedWelded.Count; i++)
                {
                    if (!SculptAxisLock.IsOnBrushSide(_affectedWelded[i], sideSign, 0, data, map)) continue;
                    _affectedWelded[kept] = _affectedWelded[i];
                    _weights[kept] = _weights[i];
                    kept++;
                }
                _affectedWelded.RemoveRange(kept, _affectedWelded.Count - kept);
                _weights.RemoveRange(kept, _weights.Count - kept);
            }
        }

        void AddPart(Footprint part)
        {
            for (int i = 0; i < part.Count; i++)
            {
                int w = part.Welded[i];
                float wt = part.Weight[i];
                if (_gatherStamp[w] == _gatherGeneration)
                {
                    int slot = _gatherSlot[w];
                    if (wt > _weights[slot]) _weights[slot] = wt;
                    continue;
                }
                _gatherStamp[w] = _gatherGeneration;
                _gatherSlot[w] = _affectedWelded.Count;
                _affectedWelded.Add(w);
                _weights.Add(wt);
            }
        }

        // ── Gaussian spatial smooth kernel ──

        void ApplySmooth(MeshEditorSession session)
        {
            if (_affectedWelded.Count == 0) return;
            if (_kernelsKept && SpeedPaths.SmoothKernelPerStroke)
            {
                ApplySmoothWithKeptKernels(session);
                return;
            }

            var data = session.EditData;
            float[] maskWeights = session.GetToolMaskWeights();
            float strength = session.SculptBrush.Strength;
            int[] owners = data.WeldedOwners;
            Vector3[] positions = data.WeldedPositions;

            // Read: for each reached vertex, the Gaussian-weighted average of its bind-space
            // neighbours' deltas (from the base mesh), blended in by its weight.
            _smoothed.Clear();
            _smoothedWelded.Clear();
            for (int i = 0; i < _affectedWelded.Count; i++)
            {
                int w = _affectedWelded[i];
                float mask = maskWeights != null && (uint)w < (uint)maskWeights.Length ? maskWeights[w] : 1f;
                if (mask <= 0f) continue;
                if (owners != null) EnsureBaseOf(owners[w]);
                if (!SmoothTarget(w, owners, positions, out Vector3 target)) continue;
                float blend = _weights[i] * strength * mask;
                _smoothed.Add(Vector3.Lerp(positions[w], target, blend));
                _smoothedWelded.Add(w);
            }

            // Write.
            for (int i = 0; i < _smoothedWelded.Count; i++)
            {
                int w = _smoothedWelded[i];
                positions[w] = _smoothed[i];
                data.MarkDisplayVertexDirty(w);
            }
            RefreshWrittenGroups(_smoothedWelded, owners, positions);

            ApplyTick(session, data);
        }

        // ── Each vertex's kernel kept for the stroke (SpeedPaths.SmoothKernelPerStroke; Docs/34, S3 fix 6) ──
        //
        // Everything a kernel reads is fixed from the press to the release: the bind positions at
        // the press (_bindWelded), each vertex's mesh, the kernel radius and sigma, the grid. So a
        // vertex's neighbours in the grid's order, their Gaussian weights and the sum of those are
        // the same on every tick, and the old path above worked them out again on every one (a
        // 27-cell query and an Exp per neighbour, about 100 neighbours a vertex). This path keeps
        // them from the vertex's first visit in the stroke. Then each reached vertex is read on
        // several threads, each into its own slot, by the old loop's arithmetic over the same
        // neighbours in the same order, and the writes follow in the old order. Every position
        // comes out the same to the bit; only the kernel work is not repeated.
        //
        // MEMORY. At most KeptEntriesCap neighbour entries (8 bytes each, 64 MB) are kept. A kernel
        // that does not fit is read this tick from the buffer it was worked out in (below), and the
        // next tick keeps only the kernels still under the brush (CompactPool; 2.0.87; before, a
        // kernel that did not fit was worked out on the main thread on every tick to the release).
        // Kept from stroke to stroke, given back by CancelDrag (the session's end).

        /// <summary>
        /// Kept neighbour entries at most: 8M, 64 MB (2.0.87; 4M before): about 50,000 vertices at the
        /// group kernel's 150 entries, a 20 cm brush with symmetry X over an outfit at the bind pose.
        /// A field, not a constant, so a test can make the pool fill early.
        /// </summary>
        internal static int KeptEntriesCap = 1 << 23;

        /// <summary>
        /// Neighbour reads a tick needs before it reads on several threads; fewer run on the main
        /// thread, where a thread pool's start would cost more than it saves. A field so a test can
        /// send even a small stroke through the threads.
        /// </summary>
        internal static long ParallelReadWork = 32768;

        bool _kernelsKept;                                       // this stroke keeps kernels (the switch at its press)
        int _kernelGeneration;
        int[] _kernelStamp = System.Array.Empty<int>();          // per welded vertex: == _kernelGeneration when kept
        int[] _kernelSlot = System.Array.Empty<int>();           // per welded vertex: its kept kernel
        int _kernelCount;
        int[] _kernelFirst = System.Array.Empty<int>();          // per kept kernel: its first entry
        int[] _kernelLength = System.Array.Empty<int>();         // its entries
        float[] _kernelSum = System.Array.Empty<float>();        // its summed Gaussian weight, in the old order
        bool[] _kernelOfGroups = System.Array.Empty<bool>();     // its entries are groups (C), not vertices
        bool _poolFilled;                                        // a kernel did not fit on the last tick
        readonly List<int> _written = new List<int>();
        int _entryCount;
        int[] _entryNeighbour = System.Array.Empty<int>();       // per entry: the neighbour
        float[] _entryWeight = System.Array.Empty<float>();      // its Gaussian weight

        // One tick's read, a slot per reached vertex (its index in _affectedWelded).
        float[] _readMask = System.Array.Empty<float>();
        Vector3[] _readValue = System.Array.Empty<Vector3>();
        byte[] _readState = System.Array.Empty<byte>();          // 0 not written, 1 written, 2 to read from the pool, 4 from this tick's build buffer
        Vector3[] _readPositions;
        float _readStrength;
        int _readChunkSize;
        System.Action<int> _readChunk;

        void BeginKeptKernels(int weldedCount)
        {
            _kernelsKept = SpeedPaths.SmoothKernelPerStroke;
            if (!_kernelsKept) return;
            if (_kernelStamp.Length < weldedCount)
            {
                _kernelStamp = new int[weldedCount];
                _kernelSlot = new int[weldedCount];
                _kernelGeneration = 0;
            }
            if (++_kernelGeneration == int.MaxValue) { System.Array.Clear(_kernelStamp, 0, _kernelStamp.Length); _kernelGeneration = 1; }
            _kernelCount = 0;
            _entryCount = 0;
            _poolFilled = false;
        }

        void DropKeptKernels()
        {
            _kernelsKept = false;
            _kernelStamp = System.Array.Empty<int>();
            _kernelSlot = System.Array.Empty<int>();
            _kernelGeneration = 0;
            _kernelCount = 0;
            _kernelFirst = System.Array.Empty<int>();
            _kernelLength = System.Array.Empty<int>();
            _kernelSum = System.Array.Empty<float>();
            _kernelOfGroups = System.Array.Empty<bool>();
            _poolFilled = false;
            _written.Clear();
            _written.Capacity = 0;
            _entryCount = 0;
            _entryNeighbour = System.Array.Empty<int>();
            _entryWeight = System.Array.Empty<float>();
            _readMask = System.Array.Empty<float>();
            _readValue = System.Array.Empty<Vector3>();
            _readState = System.Array.Empty<byte>();
            _readPositions = null;
            _readBuilt = System.Array.Empty<int>();
            _buildBuffers = System.Array.Empty<KernelBuffer>();
            _builtFirst = _builtLength = _builtOwner = System.Array.Empty<int>();
            _builtSum = System.Array.Empty<float>();
            _builtGroups = System.Array.Empty<bool>();
            _toBuild.Clear();
            _toBuild.Capacity = 0;
            _compactOrder.Clear();
            _compactOrder.Capacity = 0;
        }

        void ApplySmoothWithKeptKernels(MeshEditorSession session)
        {
            var data = session.EditData;
            float[] maskWeights = session.GetToolMaskWeights();
            float strength = session.SculptBrush.Strength;
            int[] owners = data.WeldedOwners;
            Vector3[] positions = data.WeldedPositions;
            int count = _affectedWelded.Count;
            if (_readState.Length < count)
            {
                int n = System.Math.Max(count, 256);
                _readMask = new float[n];
                _readValue = new Vector3[n];
                _readState = new byte[n];
                _readBuilt = new int[n];
            }

            // 1. The main thread: each reached vertex's mask, and the ones whose kernel is not kept
            // (first reached this stroke, or left out of a full pool), with their meshes' grids
            // made so the work below only reads them. Then their kernels (BuildNewKernels).
            long t0 = Stopwatch.GetTimestamp();
            if (_poolFilled) CompactPool();
            int entriesBefore = _entryCount;
            long work = 0;
            _toBuild.Clear();
            for (int i = 0; i < count; i++)
            {
                int w = _affectedWelded[i];
                float mask = maskWeights != null && (uint)w < (uint)maskWeights.Length ? maskWeights[w] : 1f;
                _readMask[i] = mask;
                _readState[i] = 0;
                if (mask <= 0f) continue;
                if (owners != null) EnsureBaseOf(owners[w]);
                if (_kernelStamp[w] == _kernelGeneration)
                {
                    _readState[i] = 2;
                    work += _kernelLength[_kernelSlot[w]];
                    continue;
                }
                KernelGridOf(w, owners);
                if (_groupsAvailable) GroupGridOf(owners[w]);
                _toBuild.Add(i);
            }
            work += BuildNewKernels(owners, positions);
            long t1 = Stopwatch.GetTimestamp();
            MeshEditorCounters.SmoothNewKernelTicks += t1 - t0;
            MeshEditorCounters.SmoothKernelEntries += _entryCount - entriesBefore;

            // 2. The reads: positions are not written until every one is done, and each writes only
            // its own slot, so how the work is split cannot change a bit.
            _readPositions = positions;
            _readStrength = strength;
            if (work >= ParallelReadWork)
            {
                int chunks = System.Math.Min(count, System.Environment.ProcessorCount * 4);
                _readChunkSize = (count + chunks - 1) / chunks;
                _readChunk ??= ReadChunk;
                System.Threading.Tasks.Parallel.For(0, (count + _readChunkSize - 1) / _readChunkSize, _readChunk);
            }
            else
            {
                for (int i = 0; i < count; i++) ReadKept(i);
            }
            _readPositions = null;
            long t2 = Stopwatch.GetTimestamp();
            MeshEditorCounters.SmoothReadTicks += t2 - t1;

            // 3. The writes, in the old order (the dirty sets' order follows it).
            _written.Clear();
            for (int i = 0; i < count; i++)
            {
                if (_readState[i] != 1) continue;
                int w = _affectedWelded[i];
                positions[w] = _readValue[i];
                data.MarkDisplayVertexDirty(w);
                _written.Add(w);
            }
            RefreshWrittenGroups(_written, owners, positions);

            ApplyTick(session, data);
            MeshEditorCounters.SmoothApplyTicks += Stopwatch.GetTimestamp() - t2;
        }

        void ReadChunk(int chunk)
        {
            int end = System.Math.Min(_affectedWelded.Count, (chunk + 1) * _readChunkSize);
            for (int i = chunk * _readChunkSize; i < end; i++) ReadKept(i);
        }

        /// <summary>
        /// One reached vertex from its kernel: the pool's (state 2) or, for one the pool could not
        /// hold, this tick's build buffer (state 4). The old loop's sums, target and blend, into
        /// slot <paramref name="i"/>.
        /// </summary>
        void ReadKept(int i)
        {
            byte state = _readState[i];
            if (state != 2 && state != 4) return;
            int w = _affectedWelded[i];
            int[] neighbour;
            float[] weight;
            int first, end;
            float totalGaussianWeight;
            bool groups;
            if (state == 2)
            {
                int slot = _kernelSlot[w];
                neighbour = _entryNeighbour;
                weight = _entryWeight;
                first = _kernelFirst[slot];
                end = first + _kernelLength[slot];
                totalGaussianWeight = _kernelSum[slot];
                groups = _kernelOfGroups[slot];
            }
            else
            {
                int k = _readBuilt[i];
                KernelBuffer buffer = _buildBuffers[k / _buildChunkSize];
                neighbour = buffer.Neighbour;
                weight = buffer.Weight;
                first = _builtFirst[k];
                end = first + _builtLength[k];
                totalGaussianWeight = _builtSum[k];
                groups = _builtGroups[k];
            }
            if (totalGaussianWeight < 1e-6f) { _readState[i] = 0; return; }
            Vector3[] positions = _readPositions;
            Vector3 weightedDeltaSum = Vector3.zero;
            if (groups)
            {
                for (int e = first; e < end; e++)
                    weightedDeltaSum += _groupDelta[neighbour[e]] * weight[e];
            }
            else
            {
                for (int e = first; e < end; e++)
                {
                    int nb = neighbour[e];
                    float gw = weight[e];
                    weightedDeltaSum += (positions[nb] - _baseWelded[nb]) * gw;
                }
            }
            Vector3 target = _baseWelded[w] + weightedDeltaSum / totalGaussianWeight;
            float blend = _weights[i] * _readStrength * _readMask[i];
            _readValue[i] = Vector3.Lerp(positions[w], target, blend);
            _readState[i] = 1;
        }

        // ── New kernels on several threads (2.0.87, Docs/35) ──
        //
        // A large brush reaches thousands of vertices it has not reached before on every tick, and
        // working their kernels out one after another held the main thread (a 20 cm press on the
        // owner's avatar: 250 ms). Each kernel's entries depend only on the bind positions and the
        // grids, which nothing writes during the stroke, so they are worked out on several threads,
        // each chunk into its own buffer, by the same arithmetic in the same order as SmoothTarget.
        // Then, on the main thread and in order, the groups' sums of changes they name are worked
        // out (from the positions as the tick found them) and the kernels are copied into the pool
        // while it has room. A kernel the pool cannot hold is read from its buffer this tick, on the
        // threads with the rest; the next tick starts the pool again. Every number is the one the
        // old loop makes.

        /// <summary>
        /// New kernels a tick needs before it works them out on several threads; fewer run on the
        /// main thread. A field so a test can send even a few through the threads.
        /// </summary>
        internal static int ParallelBuildKernels = 64;

        sealed class KernelBuffer
        {
            internal int[] Neighbour = new int[4096];
            internal float[] Weight = new float[4096];
            internal int Count;
            internal readonly List<int> Scratch = new List<int>();

            internal void Add(int neighbour, float weight)
            {
                if (Count == Neighbour.Length)
                {
                    System.Array.Resize(ref Neighbour, Count * 2);
                    System.Array.Resize(ref Weight, Count * 2);
                }
                Neighbour[Count] = neighbour;
                Weight[Count] = weight;
                Count++;
            }
        }

        readonly List<int> _toBuild = new List<int>();               // reached slots whose kernel this tick works out
        KernelBuffer[] _buildBuffers = System.Array.Empty<KernelBuffer>();
        int _buildChunkSize;
        int[] _builtFirst = System.Array.Empty<int>(), _builtLength = System.Array.Empty<int>(), _builtOwner = System.Array.Empty<int>();
        float[] _builtSum = System.Array.Empty<float>();
        bool[] _builtGroups = System.Array.Empty<bool>();
        int[] _readBuilt = System.Array.Empty<int>();                // per reached slot in state 4: its index in _toBuild
        int[] _buildOwners;
        System.Action<int> _buildChunk;

        /// <summary>The kernels of _toBuild worked out, kept where the pool has room. Returns the entries they hold, for the read's split.</summary>
        long BuildNewKernels(int[] owners, Vector3[] positions)
        {
            int n = _toBuild.Count;
            if (n == 0) return 0;
            if (_builtFirst.Length < n)
            {
                int size = System.Math.Max(n, 256);
                _builtFirst = new int[size];
                _builtLength = new int[size];
                _builtOwner = new int[size];
                _builtSum = new float[size];
                _builtGroups = new bool[size];
            }
            int chunks = n >= ParallelBuildKernels ? System.Math.Min(n, System.Environment.ProcessorCount * 4) : 1;
            _buildChunkSize = (n + chunks - 1) / chunks;
            chunks = (n + _buildChunkSize - 1) / _buildChunkSize;
            if (_buildBuffers.Length < chunks)
            {
                int had = _buildBuffers.Length;
                System.Array.Resize(ref _buildBuffers, chunks);
                for (int c = had; c < chunks; c++) _buildBuffers[c] = new KernelBuffer();
            }
            _buildOwners = owners;
            if (chunks > 1)
            {
                _buildChunk ??= BuildChunk;
                System.Threading.Tasks.Parallel.For(0, chunks, _buildChunk);
            }
            else BuildChunk(0);
            _buildOwners = null;
            MeshEditorCounters.SmoothKernels += n;

            long work = 0;
            for (int k = 0; k < n; k++)
            {
                int i = _toBuild[k];
                int w = _affectedWelded[i];
                KernelBuffer buffer = _buildBuffers[k / _buildChunkSize];
                int first = _builtFirst[k], length = _builtLength[k];
                if (_builtGroups[k])
                {
                    int o = _builtOwner[k];
                    ClusterGrid grid = _groupGrids[o];
                    for (int e = first; e < first + length; e++)
                    {
                        int id = buffer.Neighbour[e];
                        EnsureGroupDelta(grid, id - _groupBase[o], id, positions);
                    }
                }
                work += length;
                if (_entryCount + length > KeptEntriesCap)
                {
                    _poolFilled = true;
                    MeshEditorCounters.SmoothUnkeptKernels++;
                    _readBuilt[i] = k;
                    _readState[i] = 4;
                    continue;
                }
                KeepBuilt(w, buffer, first, length, _builtSum[k], _builtGroups[k]);
                _readState[i] = 2;
            }
            return work;
        }

        void BuildChunk(int chunk)
        {
            KernelBuffer buffer = _buildBuffers[chunk];
            buffer.Count = 0;
            int end = System.Math.Min(_toBuild.Count, (chunk + 1) * _buildChunkSize);
            for (int k = chunk * _buildChunkSize; k < end; k++)
            {
                int w = _affectedWelded[_toBuild[k]];
                _builtFirst[k] = buffer.Count;
                _builtGroups[k] = KernelGeometry(w, _buildOwners, buffer, out float sum);
                _builtLength[k] = buffer.Count - _builtFirst[k];
                _builtSum[k] = sum;
                _builtOwner[k] = _buildOwners != null ? _buildOwners[w] : 0;
            }
        }

        /// <summary>
        /// <paramref name="w"/>'s kernel entries appended to <paramref name="buffer"/>, by SmoothTarget's
        /// arithmetic in its order; the grids must already be made. True when they are groups. Safe on
        /// several threads: it reads the grids and the bind positions, and writes only the buffer.
        /// </summary>
        bool KernelGeometry(int w, int[] owners, KernelBuffer buffer, out float totalGaussianWeight)
        {
            Vector3 bindPos = _bindWelded[w];
            totalGaussianWeight = 0f;
            if (_groupsAvailable)
            {
                int o = owners[w];
                ClusterGrid grid = _groupGrids[o];
                if (grid.VerticesNear(bindPos) > ExactKernelCandidates)
                {
                    int groupBase = _groupBase[o];
                    grid.Near(bindPos, buffer.Scratch);
                    for (int k = 0; k < buffer.Scratch.Count; k++)
                    {
                        int c = buffer.Scratch[k];
                        float distSq = (grid.Centre[c] - bindPos).sqrMagnitude;
                        if (distSq > _kernelRadiusSq) continue;
                        float gw = Mathf.Exp(-distSq * _invTwoSigmaSq);
                        buffer.Add(groupBase + c, gw);
                        totalGaussianWeight += gw * grid.Size[c];
                    }
                    return true;
                }
            }
            KernelGridOf(w, owners).Candidates(bindPos, _kernelRadius, buffer.Scratch);
            for (int k = 0; k < buffer.Scratch.Count; k++)
            {
                int nb = buffer.Scratch[k];
                if (owners != null && owners[nb] != owners[w]) continue;
                float distSq = (_bindWelded[nb] - bindPos).sqrMagnitude;
                if (distSq > _kernelRadiusSq) continue;
                float gw = Mathf.Exp(-distSq * _invTwoSigmaSq);
                buffer.Add(nb, gw);
                totalGaussianWeight += gw;
            }
            return false;
        }

        readonly List<long> _compactOrder = new List<long>();   // old first entry << 32 | reached slot

        /// <summary>
        /// The pool filled on the last tick (2.0.87): keep only the kernels of the vertices this tick
        /// reaches, packed to the front in their old order, and drop the rest, so the room goes to
        /// the vertices under the brush now. Moving a kernel changes none of its numbers. Each kept
        /// kernel moves to an offset no later than its old one, in the order they were kept, so the
        /// moves can run in place.
        /// </summary>
        void CompactPool()
        {
            int previous = _kernelGeneration;
            _compactOrder.Clear();
            for (int i = 0; i < _affectedWelded.Count; i++)
            {
                int w = _affectedWelded[i];
                if (_kernelStamp[w] != previous) continue;
                _compactOrder.Add(((long)_kernelFirst[_kernelSlot[w]] << 32) | (uint)i);
            }
            _compactOrder.Sort();
            if (++_kernelGeneration == int.MaxValue) { System.Array.Clear(_kernelStamp, 0, _kernelStamp.Length); _kernelGeneration = 1; }
            int entries = 0, slots = 0;
            for (int k = 0; k < _compactOrder.Count; k++)
            {
                int w = _affectedWelded[(int)(_compactOrder[k] & 0xFFFFFFFF)];
                int old = _kernelSlot[w];
                int first = _kernelFirst[old], length = _kernelLength[old];
                if (first != entries)
                {
                    System.Array.Copy(_entryNeighbour, first, _entryNeighbour, entries, length);
                    System.Array.Copy(_entryWeight, first, _entryWeight, entries, length);
                }
                _kernelFirst[slots] = entries;
                _kernelLength[slots] = length;
                _kernelSum[slots] = _kernelSum[old];
                _kernelOfGroups[slots] = _kernelOfGroups[old];
                _kernelSlot[w] = slots;
                _kernelStamp[w] = _kernelGeneration;
                entries += length;
                slots++;
            }
            _entryCount = entries;
            _kernelCount = slots;
            _poolFilled = false;
        }

        /// <summary>A built kernel copied into the pool, which has room for it.</summary>
        void KeepBuilt(int w, KernelBuffer buffer, int first, int length, float sum, bool groups)
        {
            if (_kernelCount == _kernelFirst.Length)
            {
                int n = System.Math.Max(256, _kernelFirst.Length * 2);
                System.Array.Resize(ref _kernelFirst, n);
                System.Array.Resize(ref _kernelLength, n);
                System.Array.Resize(ref _kernelSum, n);
                System.Array.Resize(ref _kernelOfGroups, n);
            }
            if (_entryCount + length > _entryNeighbour.Length)
            {
                int n = System.Math.Min(KeptEntriesCap, System.Math.Max(System.Math.Max(4096, _entryNeighbour.Length * 2), _entryCount + length));
                System.Array.Resize(ref _entryNeighbour, n);
                System.Array.Resize(ref _entryWeight, n);
            }
            System.Array.Copy(buffer.Neighbour, first, _entryNeighbour, _entryCount, length);
            System.Array.Copy(buffer.Weight, first, _entryWeight, _entryCount, length);
            int slot = _kernelCount++;
            _kernelFirst[slot] = _entryCount;
            _kernelLength[slot] = length;
            _kernelSum[slot] = sum;
            _kernelOfGroups[slot] = groups;
            _kernelSlot[w] = slot;
            _kernelStamp[w] = _kernelGeneration;
            _entryCount += length;
        }


        void HandleAdjustMode(MeshEditorSession session, SceneView sceneView, Event evt,
            SculptBrushSettings brush)
        {
            if (evt.type == EventType.MouseMove || evt.type == EventType.MouseDrag)
            {
                brush.UpdateAdjust(evt.mousePosition);
                evt.Use();
                sceneView.Repaint();
            }
            else if (evt.type == EventType.MouseDown && evt.button == 0)
            {
                brush.EndAdjust();
                evt.Use();
            }
            else if (evt.type == EventType.KeyDown)
            {
                if (evt.keyCode == KeyCode.Escape)
                    brush.CancelAdjust();
                else if (evt.keyCode == KeyCode.F || evt.keyCode == KeyCode.Return)
                    brush.EndAdjust();
                evt.Use();
            }
        }
    }
}
