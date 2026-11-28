using System;
using BaviGeometry.Common;
using System.Collections.Generic;
using BaviGeometry.MeshEditor;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// Tracks selected vertices using welded indices. Selecting any split copy
    /// of a vertex selects all copies via the WeldMap.
    /// </summary>
    public class VertexSelection
    {
        readonly EditableMeshData _data;

        /// <summary>Selected welded vertex indices.</summary>
        public HashSet<int> Selected { get; } = new HashSet<int>();

        /// <summary>Last selected welded vertex index (-1 if none).</summary>
        public int ActiveVertex { get; set; } = -1;

        public int Count => Selected.Count;
        public bool HasSelection => Selected.Count > 0;

        /// <summary>
        /// Monotonically increasing counter bumped on every selection mutation
        /// (Select/Deselect/Clear/Invert/Grow/Shrink/SelectLinked/undo-restore).
        /// Consumers (ProportionalEdit, VertexGPURenderer) compare this against
        /// a cached value to detect "selection changed" in O(1) without iterating
        /// the Selected HashSet.
        /// </summary>
        public uint ChangeCounter { get; private set; }

        void BumpChangeCounter() { unchecked { ChangeCounter++; } }

        // ── Selection history ──
        const int MaxHistory = 32;
        readonly List<SelectionSnapshot> _undoStack = new List<SelectionSnapshot>();
        readonly List<SelectionSnapshot> _redoStack = new List<SelectionSnapshot>();

        internal struct SelectionSnapshot
        {
            public int[] Indices;
            public int ActiveVertex;
            public long Serial;
            public int Generation;
            /// <summary>The edge and face sets beside the vertices (ElementSelection), or null. Never changed once taken.</summary>
            public object Elements;
        }

        /// <summary>
        /// The edge and face selection beside this vertex set (ElementSelection) records its exact
        /// state with every undo step and takes it back on undo and redo. Rebuilding edges from the
        /// vertices alone turns a ring into a ladder: a ring's ends make every rail between them
        /// look selected too (Docs/25, critique F2).
        /// </summary>
        internal Func<object> CaptureElements;
        internal Action<object> RestoreElements;
        /// <summary>Runs before a step's vertices are restored (and filtered): the hidden elements come back first (Docs/30).</summary>
        internal Action<object> PrepareRestore;

        /// <summary>
        /// Push the current selection state onto the undo stack.
        /// Call this BEFORE making a selection change.
        /// </summary>
        public void PushUndo()
        {
            var snap = new SelectionSnapshot();
            snap.Indices = new int[Selected.Count];
            Selected.CopyTo(snap.Indices);
            snap.ActiveVertex = ActiveVertex;
            snap.Serial = MeshEditorHistoryCoordinator.RecordNewAction();
            snap.Generation = MeshEditorHistoryCoordinator.CurrentGeneration;
            snap.Elements = CaptureElements?.Invoke();
            _undoStack.Add(snap);
            if (_undoStack.Count > MaxHistory)
                _undoStack.RemoveAt(0);
            _redoStack.Clear();
        }

        /// <summary>Undo the last selection change. Returns true if an undo was performed.</summary>
        public bool UndoSelection()
        {
            if (_undoStack.Count == 0) return false;
            // Save current state for redo
            var current = new SelectionSnapshot();
            current.Indices = new int[Selected.Count];
            Selected.CopyTo(current.Indices);
            current.ActiveVertex = ActiveVertex;
            current.Serial = MeshEditorHistoryCoordinator.RecordHistoryTraversal();
            current.Generation = MeshEditorHistoryCoordinator.CurrentGeneration;
            current.Elements = CaptureElements?.Invoke();
            _redoStack.Add(current);

            var snap = _undoStack[_undoStack.Count - 1];
            _undoStack.RemoveAt(_undoStack.Count - 1);
            RestoreSnapshot(snap);
            return true;
        }

        /// <summary>Redo the last undone selection change. Returns true if a redo was performed.</summary>
        public bool RedoSelection()
        {
            PruneStaleRedoEntries();
            if (_redoStack.Count == 0) return false;
            var current = new SelectionSnapshot();
            current.Indices = new int[Selected.Count];
            Selected.CopyTo(current.Indices);
            current.ActiveVertex = ActiveVertex;
            current.Serial = MeshEditorHistoryCoordinator.RecordHistoryTraversal();
            current.Generation = MeshEditorHistoryCoordinator.CurrentGeneration;
            current.Elements = CaptureElements?.Invoke();
            _undoStack.Add(current);

            var snap = _redoStack[_redoStack.Count - 1];
            _redoStack.RemoveAt(_redoStack.Count - 1);
            RestoreSnapshot(snap);
            return true;
        }

        void PruneStaleRedoEntries()
        {
            int currentGeneration = MeshEditorHistoryCoordinator.CurrentGeneration;
            for (int i = _redoStack.Count - 1; i >= 0; i--)
            {
                if (_redoStack[i].Generation != currentGeneration)
                    _redoStack.RemoveAt(i);
            }
        }

        void RestoreSnapshot(SelectionSnapshot snap)
        {
            PrepareRestore?.Invoke(snap.Elements);
            Selected.Clear();
            for (int i = 0; i < snap.Indices.Length; i++)
                if (_data.CanSelectVertex(snap.Indices[i])) Selected.Add(snap.Indices[i]);
            ActiveVertex = Selected.Contains(snap.ActiveVertex) ? snap.ActiveVertex : GetAnySelected();
            BumpChangeCounter();
            RestoreElements?.Invoke(snap.Elements);
        }

        /// <summary>
        /// Take back the latest undo step without recording a redo, when it is the one with
        /// <paramref name="serial"/>. A double-click's second press uses it: the first press already
        /// selected one element and pushed a step, and the loop must start from the selection before
        /// it and leave one step behind, not two (Docs/25, the click).
        /// </summary>
        internal bool RevertLatestPush(long serial)
        {
            if (_undoStack.Count == 0 || _undoStack[_undoStack.Count - 1].Serial != serial) return false;
            var snap = _undoStack[_undoStack.Count - 1];
            _undoStack.RemoveAt(_undoStack.Count - 1);
            RestoreSnapshot(snap);
            return true;
        }

        public bool HasSelectionUndo => _undoStack.Count > 0;
        public bool HasSelectionRedo
        {
            get
            {
                PruneStaleRedoEntries();
                return _redoStack.Count > 0;
            }
        }

        public long LatestUndoSerial => _undoStack.Count > 0 ? _undoStack[_undoStack.Count - 1].Serial : long.MinValue;

        public long LatestRedoSerial
        {
            get
            {
                PruneStaleRedoEntries();
                return _redoStack.Count > 0 ? _redoStack[_redoStack.Count - 1].Serial : long.MinValue;
            }
        }

        public void ClearUndoHistory()
        {
            _undoStack.Clear();
            _redoStack.Clear();
        }

        internal void ResetForContextSwitch()
        {
            Selected.Clear();
            ActiveVertex = -1;
            _undoStack.Clear();
            _redoStack.Clear();
            BumpChangeCounter();
        }

        /// <summary>
        /// Snapshot the full selection state (selected set, active vertex, undo/redo history)
        /// for per-shape caching. Does not modify current state.
        /// </summary>
        internal SelectionState SnapshotState()
        {
            var state = new SelectionState();
            state.SelectedIndices = new int[Selected.Count];
            Selected.CopyTo(state.SelectedIndices);
            state.ActiveVertex = ActiveVertex;

            state.UndoStack = new List<SelectionSnapshot>(_undoStack.Count);
            foreach (var s in _undoStack)
                state.UndoStack.Add(new SelectionSnapshot
                {
                    Indices = (int[])s.Indices.Clone(),
                    ActiveVertex = s.ActiveVertex,
                    Serial = s.Serial,
                    Generation = s.Generation,
                    Elements = s.Elements
                });

            state.RedoStack = new List<SelectionSnapshot>(_redoStack.Count);
            foreach (var s in _redoStack)
                state.RedoStack.Add(new SelectionSnapshot
                {
                    Indices = (int[])s.Indices.Clone(),
                    ActiveVertex = s.ActiveVertex,
                    Serial = s.Serial,
                    Generation = s.Generation,
                    Elements = s.Elements
                });

            return state;
        }

        /// <summary>
        /// Restore a previously snapshotted selection state.
        /// </summary>
        internal void RestoreState(SelectionState state)
        {
            Selected.Clear();
            if (state.SelectedIndices != null)
                for (int i = 0; i < state.SelectedIndices.Length; i++)
                    if (_data.CanSelectVertex(state.SelectedIndices[i])) Selected.Add(state.SelectedIndices[i]);
            ActiveVertex = Selected.Contains(state.ActiveVertex) ? state.ActiveVertex : GetAnySelected();

            _undoStack.Clear();
            if (state.UndoStack != null)
                _undoStack.AddRange(state.UndoStack);

            _redoStack.Clear();
            if (state.RedoStack != null)
                _redoStack.AddRange(state.RedoStack);
            BumpChangeCounter();
        }

        internal struct SelectionState
        {
            public int[] SelectedIndices;
            public int ActiveVertex;
            public List<SelectionSnapshot> UndoStack;
            public List<SelectionSnapshot> RedoStack;
        }

        public VertexSelection(EditableMeshData data)
        {
            _data = data;
        }

        /// <summary>Select a welded vertex index.</summary>
        public void Select(int weldedIndex)
        {
            if (!_data.CanSelectVertex(weldedIndex)) return;
            Selected.Add(weldedIndex);
            ActiveVertex = weldedIndex;
            BumpChangeCounter();
        }

        /// <summary>Select by original (split) vertex index — auto-resolves to welded.</summary>
        public void SelectOriginal(int originalIndex)
        {
            if (originalIndex < 0 || originalIndex >= _data.VertexCount) return;
            Select(_data.Weld.OriginalToWelded[originalIndex]);
        }

        /// <summary>Deselect a welded vertex index.</summary>
        public void Deselect(int weldedIndex)
        {
            Selected.Remove(weldedIndex);
            if (ActiveVertex == weldedIndex)
                ActiveVertex = Selected.Count > 0 ? GetAnySelected() : -1;
            BumpChangeCounter();
        }

        /// <summary>Deselect by original vertex index.</summary>
        public void DeselectOriginal(int originalIndex)
        {
            if (originalIndex < 0 || originalIndex >= _data.VertexCount) return;
            Deselect(_data.Weld.OriginalToWelded[originalIndex]);
        }

        /// <summary>Toggle selection of a welded vertex.</summary>
        public void Toggle(int weldedIndex)
        {
            if (Selected.Contains(weldedIndex))
                Deselect(weldedIndex);
            else
                Select(weldedIndex);
        }

        public void ToggleOriginal(int originalIndex)
        {
            if (originalIndex < 0 || originalIndex >= _data.VertexCount) return;
            Toggle(_data.Weld.OriginalToWelded[originalIndex]);
        }

        public bool IsSelected(int weldedIndex) => Selected.Contains(weldedIndex);

        public bool IsOriginalSelected(int originalIndex)
        {
            if (originalIndex < 0 || originalIndex >= _data.VertexCount) return false;
            return Selected.Contains(_data.Weld.OriginalToWelded[originalIndex]);
        }

        public void SelectAll()
        {
            PushUndo();
            Selected.RemoveWhere(w => !_data.CanSelectVertex(w));
            for (int i = 0; i < _data.Weld.WeldedCount; i++)
                if (_data.CanSelectVertex(i)) Selected.Add(i);
            if (!Selected.Contains(ActiveVertex)) ActiveVertex = GetAnySelected();
            BumpChangeCounter();
        }

        public void ClearSelection()
        {
            PushUndo();
            Selected.Clear();
            ActiveVertex = -1;
            BumpChangeCounter();
        }

        /// <summary>Internal clear without pushing undo (used when caller already pushed).</summary>
        void ClearSelectionInternal()
        {
            Selected.Clear();
            ActiveVertex = -1;
            BumpChangeCounter();
        }

        /// <summary>
        /// Make the selection exactly <paramref name="welded"/> (the selectable ones), in one change.
        /// The edge and face selection flushes down through here (ElementSelection); the caller
        /// has recorded the undo step.
        /// </summary>
        internal void ReplaceAll(IEnumerable<int> welded, int active)
        {
            Selected.Clear();
            foreach (int w in welded)
                if (_data.CanSelectVertex(w)) Selected.Add(w);
            ActiveVertex = active >= 0 && Selected.Contains(active) ? active : GetAnySelected();
            BumpChangeCounter();
        }

        /// <summary>Invert without recording an undo step (the caller recorded it).</summary>
        internal void InvertSelectionNoUndo()
        {
            var newSelection = new HashSet<int>();
            for (int i = 0; i < _data.Weld.WeldedCount; i++)
                if (_data.CanSelectVertex(i) && !Selected.Contains(i)) newSelection.Add(i);
            Selected.Clear();
            foreach (int i in newSelection) Selected.Add(i);
            if (!Selected.Contains(ActiveVertex)) ActiveVertex = Selected.Count > 0 ? GetAnySelected() : -1;
            BumpChangeCounter();
        }

        public void InvertSelection()
        {
            PushUndo();
            var newSelection = new HashSet<int>();
            for (int i = 0; i < _data.Weld.WeldedCount; i++)
            {
                if (_data.CanSelectVertex(i) && !Selected.Contains(i))
                    newSelection.Add(i);
            }
            Selected.Clear();
            foreach (int i in newSelection)
                Selected.Add(i);

            if (!Selected.Contains(ActiveVertex))
                ActiveVertex = Selected.Count > 0 ? GetAnySelected() : -1;
            BumpChangeCounter();
        }

        /// <summary>
        /// Select all welded vertices whose screen-space projection falls within the given rect.
        /// When xRay is false, vertices occluded by mesh geometry are skipped.
        /// </summary>
        public void SelectInScreenRect(Rect guiRect, Camera cam, SelectionMode mode, bool xRay = true, bool useDisplay = false)
        {
            PushUndo();
            if (mode == SelectionMode.Replace) ClearSelectionInternal();

            bool useDisp = useDisplay && _data.HasDisplayPositions;

            for (int w = 0; w < _data.Weld.WeldedCount; w++)
            {
                Vector3 worldPos = useDisp ? _data.GetDisplayWorldPosition(w) : _data.GetWorldPosition(w);
                Vector3 screenPos = cam.WorldToScreenPoint(worldPos);
                if (screenPos.z <= 0) continue; // behind camera

                // Project to GUI space to match Event.mousePosition coordinates
                Vector2 guiPos = HandleUtility.WorldToGUIPoint(worldPos);

                if (guiRect.Contains(guiPos))
                {
                    if (!xRay && (useDisp ? IsOccludedDisplay(worldPos, cam) : IsOccluded(worldPos, cam)))
                        continue;

                    if (mode == SelectionMode.Subtract)
                        Deselect(w);
                    else
                        Select(w);
                }
            }
        }

        /// <summary>
        /// Select all welded vertices whose screen-space projection falls within a circle.
        /// When xRay is false, vertices occluded by mesh geometry are skipped.
        /// </summary>
        public void SelectInScreenCircle(Vector2 guiCenter, float radius, Camera cam, SelectionMode mode, bool xRay = true, bool useDisplay = false)
        {
            float radiusSq = radius * radius;

            bool useDisp = useDisplay && _data.HasDisplayPositions;

            for (int w = 0; w < _data.Weld.WeldedCount; w++)
            {
                Vector3 worldPos = useDisp ? _data.GetDisplayWorldPosition(w) : _data.GetWorldPosition(w);
                Vector3 screenPos = cam.WorldToScreenPoint(worldPos);
                if (screenPos.z <= 0) continue;

                // Project to GUI space to match Event.mousePosition coordinates
                Vector2 guiPos = HandleUtility.WorldToGUIPoint(worldPos);

                if ((guiPos - guiCenter).sqrMagnitude <= radiusSq)
                {
                    if (!xRay && (useDisp ? IsOccludedDisplay(worldPos, cam) : IsOccluded(worldPos, cam)))
                        continue;

                    if (mode == SelectionMode.Subtract)
                        Deselect(w);
                    else
                        Select(w);
                }
            }
        }

        /// <summary>
        /// Check if a vertex at worldPos is occluded by mesh geometry from the camera's perspective.
        /// Casts a ray from camera through the vertex and checks if the BVH hit is closer.
        /// </summary>
        bool IsOccluded(Vector3 worldPos, Camera cam)
        {
            Vector3 camPos = cam.transform.position;
            Vector3 toVertex = worldPos - camPos;
            float vertexDist = toVertex.magnitude;
            if (vertexDist < 1e-5f) return false;

            Ray worldRay = new Ray(camPos, toVertex / vertexDist);
            Ray localRay = new Ray(
                _data.WorldToLocal.MultiplyPoint3x4(worldRay.origin),
                _data.WorldToLocal.MultiplyVector(worldRay.direction).normalized
            );

            var hit = _data.GetBVH().Raycast(localRay);
            if (!hit.Valid) return false;

            // The BVH hit distance is in local space — compare in world space
            Vector3 hitWorld = _data.LocalToWorld.MultiplyPoint3x4(hit.ClosestPoint);
            float hitDist = Vector3.Distance(camPos, hitWorld);

            // If BVH hit is significantly closer than the vertex, the vertex is occluded
            // Use a tolerance to avoid self-occlusion from the vertex's own triangles
            return hitDist < vertexDist - OcclusionTolerance.At(vertexDist);
        }

        /// <summary>
        /// Check occlusion against the display (skinned) BVH. Display positions are in world space.
        /// </summary>
        bool IsOccludedDisplay(Vector3 worldPos, Camera cam)
        {
            Vector3 camPos = cam.transform.position;
            Vector3 toVertex = worldPos - camPos;
            float vertexDist = toVertex.magnitude;
            if (vertexDist < 1e-5f) return false;

            // Display BVH is in world space (identity transform)
            Ray worldRay = new Ray(camPos, toVertex / vertexDist);
            var hit = _data.GetDisplayBVH().Raycast(worldRay);
            if (!hit.Valid) return false;

            float hitDist = Vector3.Distance(camPos, hit.ClosestPoint);
            return hitDist < vertexDist - OcclusionTolerance.At(vertexDist);
        }

        int GetAnySelected()
        {
            foreach (int i in Selected) return i;
            return -1;
        }

        /// <summary>
        /// Grow selection outward by one ring of adjacent vertices.
        /// Uses WeldedAdjacency for topology-aware expansion.
        /// </summary>
        public void GrowSelection()
        {
            if (Selected.Count == 0) return;
            PushUndo();

            // Collect neighbors of current selection
            var toAdd = new List<int>();
            foreach (int w in Selected)
            {
                var neighbors = _data.WeldedAdjacency[w];
                for (int i = 0; i < neighbors.Count; i++)
                {
                    if (_data.CanSelectVertex(neighbors[i]) && !Selected.Contains(neighbors[i]))
                        toAdd.Add(neighbors[i]);
                }
            }

            for (int i = 0; i < toAdd.Count; i++)
                Selected.Add(toAdd[i]);
            BumpChangeCounter();
        }

        /// <summary>
        /// Shrink selection inward by one ring — deselects any vertex
        /// that has at least one unselected neighbor.
        /// </summary>
        public void ShrinkSelection()
        {
            if (Selected.Count == 0) return;
            PushUndo();

            var toRemove = new List<int>();
            foreach (int w in Selected)
            {
                var neighbors = _data.WeldedAdjacency[w];
                for (int i = 0; i < neighbors.Count; i++)
                {
                    if (!Selected.Contains(neighbors[i]))
                    {
                        toRemove.Add(w);
                        break;
                    }
                }
            }

            for (int i = 0; i < toRemove.Count; i++)
                Selected.Remove(toRemove[i]);

            if (ActiveVertex >= 0 && !Selected.Contains(ActiveVertex))
                ActiveVertex = Selected.Count > 0 ? GetAnySelected() : -1;
            BumpChangeCounter();
        }

        /// <summary>
        /// Select all vertices connected to the given welded vertex via BFS
        /// on the adjacency graph (flood-fill / island select).
        /// </summary>
        public void SelectLinked(int weldedIndex)
        {
            if (!_data.CanSelectVertex(weldedIndex)) return;
            PushUndo();

            var queue = new Queue<int>();
            queue.Enqueue(weldedIndex);
            Selected.Add(weldedIndex);

            while (queue.Count > 0)
            {
                int current = queue.Dequeue();
                var neighbors = _data.WeldedAdjacency[current];
                for (int i = 0; i < neighbors.Count; i++)
                {
                    int n = neighbors[i];
                    if (_data.CanSelectVertex(n) && Selected.Add(n))
                        queue.Enqueue(n);
                }
            }

            ActiveVertex = weldedIndex;
            BumpChangeCounter();
        }
    }

    public enum SelectionMode
    {
        Replace,
        Add,
        Subtract
    }
}
