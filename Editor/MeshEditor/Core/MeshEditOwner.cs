using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.Shapes;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// One renderer's data inside the aggregate session. This has no independent session,
    /// selection, tool dispatcher or history. Source payload and local identities remain intact.
    ///
    /// TWO ROLES OF A MESH (Docs/24, "Two roles of a mesh"). At first entry one asset plays both;
    /// after a topology operation they come apart, because the asset no longer has the session's
    /// vertices.
    ///
    /// | Role | Property | At first entry | After an operation |
    /// |---|---|---|---|
    /// | Payload: the skin a revert goes back to, the layout a weight undo rebuilds | <see cref="SourceMesh"/>, the topology base | The asset | An in-memory mesh: the origin's streams, skin and bind poses gathered into the new topology (no shape frames: the shapes are read lazily from the origin through the map) |
    /// | Identity: what a renderer gets back, what lineage a save joins | <see cref="OriginMesh"/> | The asset | The same asset |
    ///
    /// So a restore path that rebuilds the working mesh from <see cref="SourceMesh"/> can never bring
    /// a deleted face back, and nothing ever puts the in-memory base on a renderer (rule 12).
    /// </summary>
    public sealed class MeshEditOwner : IDisposable
    {
        public int Id { get; }
        public Renderer Renderer { get; }
        /// <summary>The topology base: the origin's data in the session's topology. The asset itself until a topology operation.</summary>
        public Mesh SourceMesh { get; }
        /// <summary>The asset this mesh was opened from. Identity only: what Detach, a scene save and a save's lineage use. Never in memory.</summary>
        public Mesh OriginMesh { get; }
        /// <summary>True when <see cref="SourceMesh"/> is an in-memory base this owner holds a share of (<see cref="SessionMeshes"/>).</summary>
        internal bool HoldsSourceMesh { get; }
        /// <summary>The topology operations on this mesh since it was last written, oldest first (Docs/24, rule 9).</summary>
        internal readonly List<TopologyOperationRecord> UnsavedOperations = new List<TopologyOperationRecord>();
        /// <summary>True when this mesh's triangles or vertices differ from what was last written: a change to save on its own.</summary>
        internal bool TopologyChanged => UnsavedOperations.Count > 0;
        public Mesh WorkingMesh { get; private set; }

        Mesh _savedMesh;
        /// <summary>The version this session last wrote for this mesh, or null. Identity, like <see cref="OriginMesh"/>: what the renderer gets at the exit and what the next save's lineage continues from.</summary>
        public Mesh SavedMesh
        {
            get => _savedMesh;
            internal set
            {
                // A new version has the session's topology, so a payload made for the old one goes.
                if (value != _savedMesh) DropSavedPayload();
                _savedMesh = value;
            }
        }

        /// <summary>
        /// The saved version's data in the session's topology, or null (Docs/24, review of 2026-10-10).
        /// Made by a topology operation on a mesh this session had already saved (a partial batch save,
        /// then a Delete): <see cref="SavedMesh"/> keeps the triangles it was written with, so the
        /// review's bone-weight revert reads this instead. In memory, held like the topology base
        /// (<see cref="SessionMeshes"/>); never on a renderer.
        /// </summary>
        internal Mesh SavedPayload { get; private set; }
        bool _holdsSavedPayload;

        void DropSavedPayload()
        {
            if (_holdsSavedPayload) SessionMeshes.Release(SavedPayload);
            _holdsSavedPayload = false;
            SavedPayload = null;
        }
        public EditableMeshData LocalData { get; }
        public ShapeDocument Shapes { get; }
        public ShapeSnapshot Baseline { get; internal set; }
        public VertexGroupCollection Groups { get; internal set; }
        /// <summary>What the entry found for this mesh's vertex groups: the file used, or why one was refused.</summary>
        internal VertexGroupLoad GroupsLoad { get; private set; }
        public Dictionary<ShapeId, ShapePreviewState> Preview { get; } = new Dictionary<ShapeId, ShapePreviewState>();
        public Transform[] Bones { get; }
        public Matrix4x4[] BindPoses { get; }
        public Material[] Materials { get; }
        public int[] TriangleMaterialSlots { get; }
        public int[][] WeldedMaterialSlots { get; }
        public Matrix4x4 LocalToEdit { get; internal set; }
        public Matrix4x4 EditToLocal { get; internal set; }
        /// <summary>
        /// Edits reach this mesh: the box in its section header. Off leaves the mesh alone —
        /// sculpt brushes, transforms, weight brushes, fills and the Weight Tools all skip it,
        /// and scene selection cannot pick its vertices. Its pending edits stay visible, stay
        /// listed in the exit review and are still saved.
        /// A view setting, not an edit: undo never touches it, and it is on at every entry.
        /// </summary>
        public bool Editable = true;
        /// <summary>
        /// Reserved: a mesh left out of the aggregate entirely, including the weight overlay.
        /// Stronger than <see cref="Editable"/>. Nothing sets it false today and no control
        /// exposes it.
        /// </summary>
        public bool Visible = true;
        // Empty means all slots. Boundary vertices remain welded; ExclusiveMaterialScope
        // excludes a vertex when any of its incident slots is outside the selection.
        public HashSet<int> MaterialScope { get; } = new HashSet<int>();
        public bool ExclusiveMaterialScope;
        public int ToolMaskIndex = -1;
        public bool ToolMaskInvert;
        public int WeightOperationMaskIndex = -1;
        public int MixerMaskIndex = -1;
        public bool MixerMaskInvert;
        public int PreviewMaskIndex = -1;
        /// <summary>
        /// The polygons this mesh was authored with (Docs/25), over its own triangles, or null
        /// when they are not known: then each triangle is a face. Resolved at entry and fixed for
        /// the session.
        /// </summary>
        internal PolygonData Polygons;
        /// <summary>Where <see cref="Polygons"/> came from, or why there are none, in plain words (the window and the run log).</summary>
        internal string PolygonSource;
        /// <summary>The provenance stored with the polygons when a version is saved, or null.</summary>
        internal PolygonSourceInfo PolygonSourceInfo;
        /// <summary>
        /// <see cref="Polygons"/> are guessed from the triangles (Docs/29, plan 1: no record, no FBX):
        /// kept for the session only and never saved.
        /// </summary>
        /// <summary>Some of this mesh's vertices or faces are hidden (Docs/30): its weight writes are guarded, its tool mask applies.</summary>
        internal bool HasHidden;
        internal bool PolygonsGuessed;
        /// <summary>Why the quads are guessed, in plain words (null: no polygon record and no FBX to match).</summary>
        internal string GuessReason;
        /// <summary>The user chose triangles over guessed quads for this mesh (the bottom-left tip's Use Triangles), for the session.</summary>
        internal bool UseTriangles;
        /// <summary>
        /// The author's polygons, set aside while the debug mode Guess Quads on Every Mesh shows a guess
        /// in their place (null otherwise). A save and a topology edit always take these.
        /// </summary>
        internal PolygonData AuthorPolygons;
        internal string AuthorPolygonSource;
        internal PolygonSourceInfo AuthorPolygonSourceInfo;
        /// <summary>The polygons a save or a topology edit takes: the author's when the debug guess hides them.</summary>
        internal PolygonData RealPolygons => AuthorPolygons ?? Polygons;
        /// <summary>Whether <see cref="RealPolygons"/> is a guess (no author's polygons behind it).</summary>
        internal bool RealPolygonsGuessed => AuthorPolygons == null && PolygonsGuessed;
        /// <summary>Reused composite buffer for <see cref="MeshEditSet.BuildDisplayPositions"/>.</summary>
        internal Vector3[] DisplayScratchSplit;
        /// <summary>The composite as last uploaded, so an unchanged preview is not uploaded and re-skinned again.</summary>
        internal Vector3[] DisplayPreviousSplit;
        /// <summary>
        /// The working mesh holds that composite right now. Every write of the plain positions
        /// (the scatter after an apply, an undo, dropping the preview) clears it, so an unchanged
        /// composite is uploaded again over them rather than skipped.
        /// </summary>
        internal bool CompositeOnMesh;
        /// <summary>
        /// Bone groups changed during a multi-mesh weight gesture and the working mesh's skin
        /// has not been rebuilt from them yet. Cleared by <see cref="MeshEditSet.FlushSkinSync"/>.
        /// </summary>
        internal bool SkinSyncPending;

        /// <summary>This renderer's bones and bind poses as the current display pass read them (S3, CachedRendererArrays); empty between passes.</summary>
        internal RendererReads Reads;

        // ── THE LAST UPLOAD (Docs/34, S3: SpeedPaths.UploadMovedMeshesOnly) ──
        //
        // What MeshEditSet.ScatterWorkingPositions last uploaded to WorkingMesh, so an apply that
        // leaves this mesh's positions exactly as they are does not upload them again. It is
        // trusted only while nothing else has written the mesh's vertices since:
        //
        // | Other writer of the working mesh's vertices | How it is caught |
        // |---|---|
        // | Any write through LocalData (a mesh view's apply, dropping a preview composite) | LocalData.MeshVersion moved past UploadedVersion |
        // | A preview composite uploaded (MeshEditSet.ApplyWorkingPositions) | CompositeOnMesh, and ForgetUpload there |
        // | Undo with weights, the review's skin revert (EditorUtility.CopySerialized onto it) | ForgetUpload at each call; and the mesh's dirty count moved |
        // | Unity's own undo putting meshes back on renderers (MeshEditorReloadGuard) | ForgetUpload |
        // | A topology operation, a re-entry | A new set: new owners, no record |
        // | Anything else that serializes a change into the mesh | EditorUtility.GetDirtyCount moved past UploadedDirtyCount |

        /// <summary>The positions last uploaded to <see cref="WorkingMesh"/> by the scatter (null: none recorded).</summary>
        internal Vector3[] UploadedPositions;
        /// <summary>The record describes what the mesh holds now (see the table above).</summary>
        internal bool UploadValid;
        /// <summary><c>LocalData.MeshVersion</c> right after that upload.</summary>
        internal int UploadedVersion;
        /// <summary><c>EditorUtility.GetDirtyCount(WorkingMesh)</c> right after that upload.</summary>
        internal int UploadedDirtyCount;
        /// <summary>The mesh it went to.</summary>
        internal Mesh UploadedTo;
        /// <summary>That upload did not recalculate the bounds (a partial apply's), and nothing has since.</summary>
        internal bool UploadedBoundsPending;

        /// <summary>Something other than the scatter wrote the working mesh: the next scatter uploads it.</summary>
        internal void ForgetUpload() => UploadValid = false;

        // ── THE LAST SCATTER (2.0.87: SpeedPaths.ApplyMarkedOnly) ──
        //
        // LocalData.Positions as the scatter last left them: every split vertex of this mesh turned
        // into its own space by ScatteredWith. A marked apply turns only the marked vertices again,
        // which leaves the same array the full turn would, while the matrix is the same and nothing
        // else has written LocalData since (its MeshVersion is still the one the scatter left).

        /// <summary>The matrix the last scatter turned this mesh's positions with.</summary>
        internal Matrix4x4 ScatteredWith;
        /// <summary><c>LocalData.MeshVersion</c> right after that scatter.</summary>
        internal int ScatteredLocalVersion;
        /// <summary>A scatter has run since this owner was made.</summary>
        internal bool ScatteredValid;

        /// <summary>
        /// The preview composite on the working mesh was built from this mesh's positions as they
        /// still are, and only a marked scatter has run since (2.0.87, Docs/35). During a drag of marked
        /// applies, such a mesh keeps its composite: the scatter does not overwrite it with the plain
        /// positions, and the display does not build it again (MeshEditSet.ApplyWorkingPositions).
        /// </summary>
        internal bool CompositeHeld;
        public bool GeometryDirty { get; internal set; }
        public bool SkinWeightsDirty { get; internal set; }
        internal readonly Dictionary<ShapeId, float> OriginalPreview = new Dictionary<ShapeId, float>();
        internal readonly Dictionary<string, float> OriginalShapeWeights = new Dictionary<string, float>(StringComparer.Ordinal);
        internal readonly Dictionary<VertexGroup, Guid> GroupIds = new Dictionary<VertexGroup, Guid>();

        // ── A mesh new to the project (Docs/24 phase 4) ──

        /// <summary>
        /// A mesh this session made (Separate, Copy Selection to New Mesh): it has no asset yet
        /// (<see cref="OriginMesh"/> is null), its renderer is a provisional object
        /// (<see cref="ProvisionalObjects"/>), and its first version starts a new lineage. Stays true
        /// after that version is written in this session; <see cref="SavedMesh"/> then holds it.
        /// </summary>
        internal bool IsNew { get; }
        /// <summary>The mesh asset a new mesh was made from: the parent link of its first version. Null for an existing mesh.</summary>
        internal Mesh NewFrom { get; }
        /// <summary>The existing mesh whose family a new mesh belongs to in the exit review; its own id for an existing mesh.</summary>
        internal int FamilyParentId { get; }
        /// <summary>For a new mesh: the operation that made it and its files' folder (Docs/36); null for an existing mesh.</summary>
        internal NewMeshOrigin MadeBy { get; }
        /// <summary>True while this owner holds a share of its provisional object.</summary>
        bool _holdsProvisional;
        /// <summary>A new mesh's first version is still to be written: the save forks a new lineage under the object's name.</summary>
        internal bool WritesNewLineage => IsNew && SavedMesh == null;
        /// <summary>
        /// The renderers whose meshes a Join put into this one (Docs/24, D10): hidden while a session
        /// that has this mesh runs, switched off when the exit review writes it, back on otherwise.
        /// Kept, never deleted, never deactivated. Empty for a mesh no Join made.
        /// </summary>
        internal Renderer[] JoinedFrom { get; } = Array.Empty<Renderer>();
        /// <summary>The saved meshes of <see cref="JoinedFrom"/> when the Join was made (<see cref="OwnerTopologyState.JoinedFromMeshes"/>).</summary>
        internal Mesh[] JoinedFromMeshes { get; } = Array.Empty<Mesh>();
        /// <summary>What the exit review says about the Join that made this mesh; empty otherwise.</summary>
        internal IReadOnlyList<string> JoinNotes { get; } = Array.Empty<string>();

        internal MeshEditOwner(int id, Renderer renderer, Mesh source, Matrix4x4 worldToEdit)
        {
            Id = id;
            Renderer = renderer;
            SourceMesh = source;
            OriginMesh = source;
            FamilyParentId = id;
            LocalData = EditableMeshData.FromMesh(source, renderer.transform);
            LocalData.UpdateTransform(MeshEditorSession.ComputeMeshToWorldMatrix(renderer, source));
            LocalToEdit = worldToEdit * LocalData.LocalToWorld;
            EditToLocal = LocalToEdit.inverse;
            Shapes = ShapeDocument.FromMesh(source, LocalData.Weld);
            Baseline = Shapes.TakeSnapshot();
            Groups = new VertexGroupCollection();
            // The group file the mesh's version record names (or its lineage's older shared file),
            // checked against this mesh and folded onto this session's weld. A file that does not
            // belong is refused and left as it is (Docs/24): never padded, never cut to fit.
            GroupsLoad = VertexGroupSidecar.Load(Groups, source, LocalData.Weld);
            var smr = renderer as SkinnedMeshRenderer;
            Bones = smr != null ? smr.bones : Array.Empty<Transform>();
            BindPoses = source.bindposes;
            Materials = renderer.sharedMaterials;
            if (smr != null)
            {
                Groups.PopulateBoneGroups(source, smr, LocalData.Weld);
                Groups.ApplyBonePairs(smr, BonePairs.Cached(smr));
            }
            // No group is painted until one is chosen (the owner, 2026-11-25): a mesh shows zero weights on entry
            // and nothing is edited, rather than whichever group happened to come first.
            for (int i = 0; i < Shapes.Channels.Count; i++)
            {
                ShapeId shape = Shapes.Channels[i].Id;
                float value = smr != null ? smr.GetBlendShapeWeight(i) : 0f;
                OriginalPreview[shape] = value;
                string shapeName = source.GetBlendShapeName(i);
                if (!OriginalShapeWeights.ContainsKey(shapeName)) OriginalShapeWeights[shapeName] = value;   // a name twice: the first, as everywhere (2.1.0)
                Preview[shape] = new ShapePreviewState { Included = value != 0f, Weight = value };
            }
            TriangleMaterialSlots = new int[LocalData.TriangleCount];
            var memberships = new HashSet<int>[LocalData.Weld.WeldedCount];
            for (int w = 0; w < memberships.Length; w++) memberships[w] = new HashSet<int>();
            int triangle = 0;
            for (int slot = 0; slot < source.subMeshCount; slot++)
            {
                int[] indices = source.GetTriangles(slot);
                for (int t = 0; t < indices.Length; t += 3)
                {
                    TriangleMaterialSlots[triangle++] = slot;
                    for (int c = 0; c < 3; c++) memberships[LocalData.Weld.OriginalToWelded[indices[t + c]]].Add(slot);
                }
            }
            WeldedMaterialSlots = new int[memberships.Length][];
            for (int w = 0; w < memberships.Length; w++)
            {
                var slots = new int[memberships[w].Count];
                memberships[w].CopyTo(slots);
                Array.Sort(slots);
                WeldedMaterialSlots[w] = slots;
            }
            // Allocate last: validation and metadata gathering cannot leave an orphan mesh.
            WorkingMesh = UnityEngine.Object.Instantiate(source);
            WorkingMesh.name = source.name + MeshNaming.EditingTag;
        }

        /// <summary>
        /// The owner of the session a topology operation starts (Docs/24, "What is carried"): the
        /// renderer, identity, settings and every per-mesh value are this owner's
        /// (<paramref name="previous"/>, which stays as it is with the suspended session); the
        /// geometry, the shape model, the groups, the slots and the polygons are
        /// <paramref name="state"/>'s, gathered through the operation's maps (or copied for a mesh
        /// the operation did not touch).
        /// </summary>
        internal MeshEditOwner(int id, MeshEditOwner previous, OwnerTopologyState state)
        {
            Id = id;
            Renderer = previous.Renderer;
            OriginMesh = previous.OriginMesh;
            SavedMesh = previous.SavedMesh;
            SourceMesh = state.Base;
            HoldsSourceMesh = state.Base != null && SessionMeshes.IsHeld(state.Base);
            if (HoldsSourceMesh) SessionMeshes.Retain(state.Base);
            SavedPayload = state.SavedPayload;
            _holdsSavedPayload = SavedPayload != null && SessionMeshes.IsHeld(SavedPayload);
            if (_holdsSavedPayload) SessionMeshes.Retain(SavedPayload);
            WorkingMesh = state.Working;
            LocalData = state.LocalData;
            Shapes = state.Shapes;
            Baseline = state.Baseline;
            Groups = state.Groups;
            GroupsLoad = previous.GroupsLoad;
            Bones = previous.Bones;
            BindPoses = previous.BindPoses;
            Materials = previous.Materials;
            TriangleMaterialSlots = state.TriangleMaterialSlots;
            WeldedMaterialSlots = state.WeldedMaterialSlots;
            LocalToEdit = previous.LocalToEdit;
            EditToLocal = previous.EditToLocal;
            Editable = previous.Editable;
            Visible = previous.Visible;
            foreach (int slot in previous.MaterialScope) MaterialScope.Add(slot);
            ExclusiveMaterialScope = previous.ExclusiveMaterialScope;
            ToolMaskIndex = previous.ToolMaskIndex;
            ToolMaskInvert = previous.ToolMaskInvert;
            WeightOperationMaskIndex = previous.WeightOperationMaskIndex;
            MixerMaskIndex = previous.MixerMaskIndex;
            MixerMaskInvert = previous.MixerMaskInvert;
            PreviewMaskIndex = previous.PreviewMaskIndex;
            Polygons = state.Polygons;
            PolygonSource = previous.PolygonSource;
            PolygonSourceInfo = previous.PolygonSourceInfo;
            PolygonsGuessed = state.PolygonsGuessed;
            UseTriangles = previous.UseTriangles;
            foreach (var item in previous.Preview)
                Preview[item.Key] = new ShapePreviewState { Included = item.Value.Included, Weight = item.Value.Weight };
            foreach (var item in previous.OriginalPreview) OriginalPreview[item.Key] = item.Value;
            foreach (var item in previous.OriginalShapeWeights) OriginalShapeWeights[item.Key] = item.Value;
            foreach (var item in previous.GroupIds)
                if (state.GroupOf != null && state.GroupOf.TryGetValue(item.Key, out VertexGroup gathered) && gathered != null)
                    GroupIds[gathered] = item.Value;
            GeometryDirty = previous.GeometryDirty;
            SkinWeightsDirty = previous.SkinWeightsDirty;
            UnsavedOperations.AddRange(previous.UnsavedOperations);
            if (state.Operation != null) UnsavedOperations.Add(state.Operation);
            IsNew = previous.IsNew;
            NewFrom = previous.NewFrom;
            MadeBy = previous.MadeBy;
            FamilyParentId = state.FamilyParentId >= 0 ? state.FamilyParentId : previous.FamilyParentId;
            JoinedFrom = previous.JoinedFrom;
            JoinedFromMeshes = previous.JoinedFromMeshes;
            JoinNotes = previous.JoinNotes;
            if (IsNew && Renderer != null)
            {
                ProvisionalObjects.Retain(Renderer.gameObject);
                _holdsProvisional = true;
            }
        }

        /// <summary>
        /// A mesh new to the project, made by a topology operation from <paramref name="parent"/>'s
        /// mesh (Separate, Copy Selection to New Mesh; Docs/24 phase 4). Its renderer is the
        /// provisional object made for it; everything else is the parent's, gathered through the
        /// operation's maps: the shapes with their ids, the groups, the polygons, the preview and the
        /// panel state. Bones and bind poses are the parent's, in the same order, so no bone index
        /// changes; the materials are the slots it uses. The edit space and the mesh's conversion into
        /// it are the parent's, so the piece does not move.
        /// </summary>
        internal MeshEditOwner(int id, OwnerTopologyState state, MeshEditOwner parent)
        {
            Id = id;
            Renderer = state.NewRenderer;
            IsNew = true;
            NewFrom = state.NewFrom;
            MadeBy = state.MadeBy;
            FamilyParentId = state.FamilyParentId;
            OriginMesh = null;
            SourceMesh = state.Base;
            HoldsSourceMesh = state.Base != null && SessionMeshes.IsHeld(state.Base);
            if (HoldsSourceMesh) SessionMeshes.Retain(state.Base);
            WorkingMesh = state.Working;
            LocalData = state.LocalData;
            Shapes = state.Shapes;
            Baseline = state.Baseline;
            Groups = state.Groups;
            GroupsLoad = parent.GroupsLoad;
            Bones = state.NewBones ?? parent.Bones;
            BindPoses = state.NewBindPoses ?? parent.BindPoses;
            Materials = state.NewMaterials;
            if (state.JoinedFrom != null) JoinedFrom = state.JoinedFrom;
            if (state.JoinedFromMeshes != null) JoinedFromMeshes = state.JoinedFromMeshes;
            if (state.JoinNotes != null) JoinNotes = state.JoinNotes.ToArray();
            // A Join result's groups are its own list: a mask index of the active mesh's means nothing there.
            bool joined = state.JoinedFrom != null;
            TriangleMaterialSlots = state.TriangleMaterialSlots;
            WeldedMaterialSlots = state.WeldedMaterialSlots;
            LocalToEdit = parent.LocalToEdit;
            EditToLocal = parent.EditToLocal;
            Editable = parent.Editable;
            Visible = parent.Visible;
            // The parent's scope in the piece's own slot numbers.
            if (state.NewSlotSource != null)
                for (int slot = 0; slot < state.NewSlotSource.Length; slot++)
                    if (parent.MaterialScope.Contains(state.NewSlotSource[slot])) MaterialScope.Add(slot);
            ExclusiveMaterialScope = parent.ExclusiveMaterialScope;
            ToolMaskIndex = joined ? -1 : parent.ToolMaskIndex;
            ToolMaskInvert = !joined && parent.ToolMaskInvert;
            WeightOperationMaskIndex = joined ? -1 : parent.WeightOperationMaskIndex;
            MixerMaskIndex = joined ? -1 : parent.MixerMaskIndex;
            MixerMaskInvert = !joined && parent.MixerMaskInvert;
            PreviewMaskIndex = joined ? -1 : parent.PreviewMaskIndex;
            Polygons = state.Polygons;
            PolygonSource = parent.PolygonSource;
            PolygonSourceInfo = parent.PolygonSourceInfo;
            PolygonsGuessed = state.PolygonsGuessed;
            UseTriangles = parent.UseTriangles;
            if (state.ShapeWeightsByName != null)
            {
                // A Join's document is new: its shapes take the weights their inputs' renderers showed, by name.
                foreach (ShapeChannel channel in Shapes.Channels)
                {
                    state.ShapeWeightsByName.TryGetValue(channel.Name, out float value);
                    OriginalPreview[channel.Id] = value;
                    OriginalShapeWeights[channel.Name] = value;
                    Preview[channel.Id] = new ShapePreviewState { Included = value != 0f, Weight = value };
                }
            }
            else
            {
                foreach (var item in parent.Preview)
                    Preview[item.Key] = new ShapePreviewState { Included = item.Value.Included, Weight = item.Value.Weight };
                foreach (var item in parent.OriginalPreview) OriginalPreview[item.Key] = item.Value;
                foreach (var item in parent.OriginalShapeWeights) OriginalShapeWeights[item.Key] = item.Value;
            }
            foreach (var item in parent.GroupIds)
                if (state.GroupOf != null && state.GroupOf.TryGetValue(item.Key, out VertexGroup gathered) && gathered != null)
                    GroupIds[gathered] = item.Value;
            GeometryDirty = parent.GeometryDirty;
            SkinWeightsDirty = parent.SkinWeightsDirty;
            if (state.Operation != null) UnsavedOperations.Add(state.Operation);
            if (Renderer != null)
            {
                ProvisionalObjects.Retain(Renderer.gameObject);
                _holdsProvisional = true;
            }
        }

        bool _disposed;

        public void Dispose()
        {
            if (WorkingMesh != null) UnityEngine.Object.DestroyImmediate(WorkingMesh);
            WorkingMesh = null;
            UploadedPositions = null;
            UploadedTo = null;
            UploadValid = false;
            Reads = null;
            if (_disposed) return;
            _disposed = true;
            if (HoldsSourceMesh) SessionMeshes.Release(SourceMesh);
            DropSavedPayload();
            if (_holdsProvisional)
            {
                _holdsProvisional = false;
                ProvisionalObjects.Release(Renderer != null ? Renderer.gameObject : null);
            }
        }
    }
}
