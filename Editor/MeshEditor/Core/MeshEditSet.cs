using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.Shapes;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// Aggregate owner/data layer for one editor session. Gathering does not assign renderer
    /// meshes or change their weights. Session lifecycle decides when projections become visible.
    /// </summary>
    public sealed partial class MeshEditSet : IDisposable
    {
        readonly List<MeshEditOwner> _owners = new List<MeshEditOwner>();
        public IReadOnlyList<MeshEditOwner> Owners => _owners;
        public EditableMeshData Data { get; private set; }
        public Matrix4x4 EditToWorld { get; private set; }
        public Matrix4x4 WorldToEdit => EditToWorld.inverse;

        public static MeshEditSet Gather(IReadOnlyList<Renderer> renderers, Matrix4x4 editToWorld)
        {
            if (renderers == null || renderers.Count == 0) throw new ArgumentException("Select at least one mesh.", nameof(renderers));
            var seen = new HashSet<int>();
            var sources = new List<(Renderer renderer, Mesh mesh)>();
            foreach (Renderer renderer in renderers)
            {
                if (renderer == null) throw new ArgumentException("An editing renderer is missing.", nameof(renderers));
                if (!seen.Add(renderer.GetInstanceID())) continue;
                Mesh mesh = GetMesh(renderer);
                if (mesh == null || !mesh.isReadable) throw new ArgumentException($"Mesh '{renderer.name}' is missing or not readable.", nameof(renderers));
                for (int slot = 0; slot < mesh.subMeshCount; slot++)
                    if (mesh.GetTopology(slot) != MeshTopology.Triangles)
                        throw new ArgumentException($"Mesh '{renderer.name}' contains non-triangle geometry.", nameof(renderers));
                sources.Add((renderer, mesh));
            }
            var set = new MeshEditSet { EditToWorld = editToWorld };
            try
            {
                var parts = new List<EditableMeshData>();
                var matrices = new List<Matrix4x4>();
                foreach (var source in sources)
                {
                    var owner = new MeshEditOwner(set._owners.Count, source.renderer, source.mesh, set.WorldToEdit);
                    // Preserve exact source coordinates when this owner defines the edit space.
                    if (owner.LocalData.LocalToWorld.Equals(editToWorld))
                    {
                        owner.LocalToEdit = Matrix4x4.identity;
                        owner.EditToLocal = Matrix4x4.identity;
                    }
                    set._owners.Add(owner);
                    parts.Add(owner.LocalData);
                    matrices.Add(owner.LocalToEdit);
                }
                set.Data = EditableMeshData.CreateAggregate(parts, matrices, editToWorld);
                set.Data.MeshOutput = set.ScatterWorkingPositions;
                set.Data.MeshOutputMarked = set.ScatterMarked;
                set.Data.VertexEligibility = w => set.CanSelectVertex(w);
                return set;
            }
            catch
            {
                set.Dispose();
                throw;
            }
        }

        SurfaceTopology _topology;

        /// <summary>
        /// The session's surface as edges and faces (Docs/23, rule 2): the one owner of edge ids.
        /// Built from the triangles at entry (the session builds it there and logs the cost) and
        /// never rebuilt during the session, so an edge id means one edge for the whole session.
        /// </summary>
        internal SurfaceTopology Topology => _topology ??= SurfaceTopology.Build(Data.Triangles, Data.Weld.OriginalToWelded,
            Data.Weld.WeldedCount, Data.WeldedPositions, Data.OwnerTriangleOffsets, Data.OwnerWeldedOffsets);

        /// <summary>
        /// The session's faces over <see cref="Topology"/> (Docs/25): each mesh's polygons where they
        /// are known, triangles elsewhere. Null until <see cref="BuildFaces"/> runs.
        /// </summary>
        internal SessionFaces Faces { get; private set; }

        /// <summary>
        /// The session's hidden elements (Blender's Hide, Docs/30), or null before the session made
        /// them. A hidden vertex fails <see cref="CanEditVertex"/>, so nothing selects or moves it.
        /// </summary>
        internal HiddenElements Hidden { get; set; }

        /// <summary>Build <see cref="Faces"/> from the owners' <see cref="MeshEditOwner.Polygons"/>; marks the diagonals in the topology.</summary>
        internal SessionFaces BuildFaces()
        {
            var polygons = new PolygonData[_owners.Count];
            for (int o = 0; o < _owners.Count; o++) polygons[o] = _owners[o].Polygons;
            Faces = SessionFaces.Build(Topology, polygons, Data.OwnerTriangleOffsets);
            return Faces;
        }

        public static Mesh GetMesh(Renderer renderer)
        {
            if (renderer is SkinnedMeshRenderer smr) return smr.sharedMesh;
            if (!(renderer is MeshRenderer)) return null;
            var filter = renderer.GetComponent<MeshFilter>();
            return filter != null ? filter.sharedMesh : null;
        }

        /// <summary>
        /// The family whose switch decides what can be selected. The session points this at the
        /// active tool's family, so the switch the window shows explains what a mesh accepts.
        /// </summary>


        public bool CanSelectVertex(int weldedIndex) => CanEditVertex(weldedIndex);

        public MeshEditOwner FindOwner(Renderer renderer)
        {
            foreach (var owner in _owners) if (owner.Renderer == renderer) return owner;
            return null;
        }

        public void CaptureCursor(int ownerId)
        {
            var owner = _owners[ownerId];
            // A mesh edits do not reach keeps its pending edits here, saveable.
            var document = owner.Shapes;
            Vector3[] positions = Data.ExtractOwnerWelded(ownerId, owner.EditToLocal);
            Vector3[] basis = document.Cursor.IsBasis ? document.BasisWelded : document.GetEffectiveBasisWelded();
            var delta = new Vector3[positions.Length];
            bool any = false;
            for (int w = 0; w < positions.Length; w++)
            {
                delta[w] = positions[w] - basis[w];
                any |= delta[w].sqrMagnitude > 1e-10f;
            }
            if (document.Cursor.IsBasis)
            {
                if (any) ShapeCommands.SetBasisWorkingDelta(document, delta);
                else ShapeCommands.ClearBasisWorkingDelta(document);
            }
            else
            {
                var channel = document.FindById(document.Cursor.Id);
                if (channel == null) throw new InvalidOperationException("The edit destination no longer exists.");
                // An empty shape with nothing sculpted into it stays empty, so "added this
                // session and still empty" keeps meaning what it says.
                if (!any && channel.IsEmpty) ShapeCommands.ClearWorkingDelta(document, channel.Id);
                else ShapeCommands.SetWorkingDelta(document, channel.Id, delta);
            }
        }

        public void CaptureAllCursors()
        {
            for (int owner = 0; owner < _owners.Count; owner++) CaptureCursor(owner);
        }

        public void LoadCursor(int ownerId)
        {
            var owner = _owners[ownerId];
            Vector3[] positions = owner.Shapes.GetEffectiveBasisWelded();
            if (owner.Shapes.Cursor.IsChannel)
            {
                Vector3[] delta = owner.Shapes.GetEffectiveWeldedDelta(owner.Shapes.Cursor.Id);
                for (int w = 0; w < positions.Length; w++) positions[w] += delta[w];
            }
            Data.LoadOwnerWelded(ownerId, positions, owner.LocalToEdit);
        }

        public void SwitchCursor(int ownerId, ShapeCursor cursor)
        {
            var owner = _owners[ownerId];
            if (cursor.IsChannel && owner.Shapes.FindById(cursor.Id) == null)
                throw new ArgumentException("The shape is not part of this mesh.", nameof(cursor));
            CaptureCursor(ownerId);
            owner.Shapes.Cursor = cursor;
            LoadCursor(ownerId);
        }

        /// <summary>Clean committed output. Preview sliders and aggregate display buffers are never read.</summary>
        /// <param name="asSaved">
        /// True to leave out what a save would leave out: the shapes added this session that are
        /// still empty. Readers outside the save flow (the Blender export) want that; the save
        /// flow itself has already decided which ones to keep.
        /// </param>
        public Mesh BuildPersistMesh(int ownerId, bool asSaved = false)
        {
            FlushSkinSync();
            var owner = _owners[ownerId];
            ICollection<ShapeId> skip = null;
            if (asSaved && owner.Baseline != null)
            {
                var empties = new HashSet<ShapeId>();
                foreach (ShapeChannel c in owner.Shapes.Channels)
                    if (!owner.Baseline.Contains(c.Id) && !c.Dirty && c.IsEmpty) empties.Add(c.Id);
                if (empties.Count > 0) skip = empties;
            }
            return ShapeMeshProjection.BuildPersistMesh(owner.Shapes, owner.WorkingMesh, skip);
        }

        public void Dispose()
        {
            Detach();
            // A suspended set that still shows its working meshes (a switch that failed both ways)
            // gives each renderer what Detach would, before those meshes are destroyed: a renderer
            // must never keep a destroyed or in-memory mesh (Docs/24, rule 12). A set on the topology
            // stack shows nothing, so this does nothing for it.
            ReleaseRenderersNotIn(null);
            DisposeDisplay();
            if (Data != null)
            {
                Data.MeshOutput = null;
                Data.MeshOutputMarked = null;
                Data.VertexEligibility = null;
            }
            foreach (var owner in _owners) owner.Dispose();
            _owners.Clear();
            _topology = null;
            Faces = null;
            Data = null;
        }
    }
}
