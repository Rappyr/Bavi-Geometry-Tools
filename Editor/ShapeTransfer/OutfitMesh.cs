using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// OUTFIT AS ONE MESH (2.1.0, seventh round; the owner: "process a outfit as one mesh instead of it's individual meshes",
    /// as an optional switch). The known issue it answers: separate meshes (a top and a skirt) were processed one by one, so
    /// where two met a transfer could leave a gap or clipping at the seam. With <see cref="TransferRequest.OutfitAsOneMesh"/>
    /// on, the targets of one outfit are joined here into one mesh; the transfer matches, solves, smooths and corrects that
    /// mesh once, and each renderer gets its own part of the offsets back, in its own mesh space.
    ///
    /// | Piece | What it is | Why |
    /// |---|---|---|
    /// | One outfit | One heading of <see cref="MeshPickerGroup.Build"/>: a prefab's outermost root, a child of the avatar, or the avatar's own loose meshes (<see cref="Batches"/>) | The words the mesh picker already shows; meshes of different outfits stay apart |
    /// | The joined mesh | Every part's vertices where the transfer matches them, one after the other, and their triangles; its own mesh space is that space (identity matrices) | The parts' mesh spaces differ; the pipeline's offsets stay in the matching space until they are split back |
    /// | The index map | Each part's first vertex and count in the joined mesh (<see cref="Part"/>) | Splitting back is a slice, then the part's own world-to-mesh matrix |
    /// | Seams | Split vertices of two parts within <see cref="SeamDistance"/> of each other take the first one's offset (<see cref="SyncSeams"/>) | The weld joins them already when Weld split vertices is on; with it off they still move alike, so the seam stays closed |
    /// | Bones | The parts' bones joined by object, each part's weights put on them (<see cref="Weights"/>); each vertex's bone for Correct penetration from its own part (<see cref="BonesFor"/>) | Weight-aware matching and the part-aware clipping test read one bone list for the joined mesh |
    /// | What stays each mesh's own | The mask, the active shapes, Replace existing shapes, Skip empty shapes, Recalculate normals, the written mesh, the preview | Done after the split, as for a mesh on its own (<see cref="ShapesFor"/>) |
    /// </summary>
    internal sealed class OutfitMesh
    {
        /// <summary>
        /// Two split vertices of different meshes closer than this, in metres where the transfer matches them, are one point
        /// of a seam and get the same offset: the default weld distance.
        /// </summary>
        internal const float SeamDistance = 1e-5f;

        /// <summary>One renderer of the outfit: where its vertices sit in the joined mesh, and its own mesh.</summary>
        internal sealed class Part
        {
            public SkinnedMeshRenderer Renderer;
            /// <summary>Its first split vertex in the joined mesh.</summary>
            public int Offset;
            /// <summary>Its split vertex count.</summary>
            public int Count;
            /// <summary>From the space the transfer matches in to this renderer's mesh space.</summary>
            public Matrix4x4 WorldToLocal;
            /// <summary>Its mesh's own vertices and triangles (for Recalculate normals).</summary>
            public Vector3[] LocalVerts;
            public int[] LocalTris;
        }

        public readonly List<Part> Parts = new List<Part>();
        /// <summary>The outfit as one mesh, in the space the transfer matches in; its local space is that space.</summary>
        public TransferMeshData Data;
        /// <summary>Each joined split vertex's part.</summary>
        int[] _partOf;
        /// <summary>For each joined split vertex on a seam, the vertex whose offset it takes; null: no seam.</summary>
        int[] _seamFrom;

        /// <summary>The split vertices on a seam between two parts (each counted once).</summary>
        public int SeamVertices { get; private set; }

        /// <summary>Every part has bones (weight-aware matching needs them all).</summary>
        public bool AllPartsHaveBones
        {
            get
            {
                foreach (Part p in Parts)
                    if (p.Renderer == null || p.Renderer.bones == null || p.Renderer.bones.Length == 0) return false;
                return true;
            }
        }

        // ── Which targets run together ──

        /// <summary>
        /// The targets a run processes, in order: each enabled target with a renderer alone, or with
        /// <paramref name="asOneMesh"/> the enabled targets of one outfit together, at the place of the outfit's first one.
        /// A batch's targets are indices into <paramref name="targets"/>; its name is the target's, or the outfit's.
        /// A target outside any heading (no mesh, or not found under its avatar) runs alone.
        /// </summary>
        public static List<(string Name, List<int> Targets)> Batches(IList<TargetInfo> targets, bool asOneMesh)
        {
            var batches = new List<(string Name, List<int> Targets)>();
            if (targets == null) return batches;
            var byOutfit = new Dictionary<Transform, int>();
            var headings = new Dictionary<GameObject, Dictionary<SkinnedMeshRenderer, MeshPickerGroup>>();
            for (int i = 0; i < targets.Count; i++)
            {
                TargetInfo t = targets[i];
                if (t == null || !t.IsEnabled || t.Renderer == null) continue;
                MeshPickerGroup outfit = asOneMesh ? OutfitOf(t.Renderer, headings) : null;
                if (outfit == null || outfit.Top == null)
                {
                    batches.Add((t.Name, new List<int> { i }));
                    continue;
                }
                if (byOutfit.TryGetValue(outfit.Top, out int at)) batches[at].Targets.Add(i);
                else
                {
                    byOutfit[outfit.Top] = batches.Count;
                    batches.Add((outfit.Name, new List<int> { i }));
                }
            }
            // An outfit with one target is that target: its name, as a run without the switch names it.
            for (int b = 0; b < batches.Count; b++)
                if (batches[b].Targets.Count == 1) batches[b] = (targets[batches[b].Targets[0]].Name, batches[b].Targets);
            return batches;
        }

        /// <summary>The heading <paramref name="renderer"/> is listed under in its avatar's mesh picker, or null.</summary>
        static MeshPickerGroup OutfitOf(SkinnedMeshRenderer renderer,
            Dictionary<GameObject, Dictionary<SkinnedMeshRenderer, MeshPickerGroup>> cache)
        {
            GameObject avatar = AvatarRoots.Of(renderer.transform);
            if (avatar == null) return null;
            if (!cache.TryGetValue(avatar, out var byRenderer))
            {
                byRenderer = new Dictionary<SkinnedMeshRenderer, MeshPickerGroup>();
                var recorded = new HashSet<Transform>();
                foreach (ShapeTransferComponent comp in avatar.GetComponentsInChildren<ShapeTransferComponent>(true))
                    if (comp.outfitRoots != null)
                        foreach (Transform root in comp.outfitRoots)
                            if (root != null) recorded.Add(root);
                foreach (MeshPickerGroup group in MeshPickerGroup.Build(avatar.transform, null, recorded))
                    foreach (MeshPickerGroup.Entry entry in group.Meshes)
                        if (entry.Renderer != null) byRenderer[entry.Renderer] = group;
                cache[avatar] = byRenderer;
            }
            return byRenderer.TryGetValue(renderer, out MeshPickerGroup found) ? found : null;
        }

        /// <summary>
        /// Records on <paramref name="component"/> the prefab roots below its avatar (<see cref="ShapeTransferComponent.outfitRoots"/>),
        /// so the upload's copy, which is no prefab instance, joins the same outfits as the scene. Not recorded as an edit:
        /// it is what the scene shows, read again before each upload.
        /// </summary>
        internal static void RecordOutfitRoots(ShapeTransferComponent component)
        {
            GameObject avatar = component != null ? AvatarRoots.Of(component.transform) : null;
            if (avatar == null) return;
            var roots = new List<Transform>();
            foreach (Transform t in avatar.GetComponentsInChildren<Transform>(true))
                if (t != avatar.transform && PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject)) roots.Add(t);
            component.outfitRoots = roots.ToArray();
        }

        /// <summary>Records the outfits of every Advanced Shape Transfer component in the open scenes: just before an upload copies the avatar.</summary>
        internal static void RecordBeforeTheUploadsCopy()
        {
            foreach (ShapeTransferComponent component in Object.FindObjectsByType<ShapeTransferComponent>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (!EditorUtility.IsPersistent(component)) RecordOutfitRoots(component);
        }

        // ── The joined mesh ──

        /// <summary>
        /// The parts joined: <paramref name="data"/> is each renderer's mesh where the transfer matches it (as extracted for
        /// the run, its active shapes on), <paramref name="meshes"/> the mesh it starts from.
        /// </summary>
        public static OutfitMesh Merge(IList<SkinnedMeshRenderer> renderers, IList<Mesh> meshes, IList<TransferMeshData> data)
        {
            var outfit = new OutfitMesh();
            int vertexCount = 0, indexCount = 0;
            bool normals = true;
            for (int i = 0; i < data.Count; i++)
            {
                outfit.Parts.Add(new Part
                {
                    Renderer = renderers[i],
                    Offset = vertexCount,
                    Count = data[i].Vertices.Length,
                    WorldToLocal = data[i].WorldToLocal,
                    LocalVerts = meshes[i].vertices,
                    LocalTris = meshes[i].triangles,
                });
                vertexCount += data[i].Vertices.Length;
                indexCount += data[i].Triangles.Length;
                normals &= data[i].Normals != null && data[i].Normals.Length == data[i].Vertices.Length;
            }

            var vertices = new Vector3[vertexCount];
            var normalsJoined = normals ? new Vector3[vertexCount] : null;
            var triangles = new int[indexCount];
            outfit._partOf = new int[vertexCount];
            int at = 0;
            for (int i = 0; i < data.Count; i++)
            {
                Part p = outfit.Parts[i];
                System.Array.Copy(data[i].Vertices, 0, vertices, p.Offset, p.Count);
                if (normalsJoined != null) System.Array.Copy(data[i].Normals, 0, normalsJoined, p.Offset, p.Count);
                for (int v = 0; v < p.Count; v++) outfit._partOf[p.Offset + v] = i;
                foreach (int index in data[i].Triangles) triangles[at++] = index + p.Offset;
            }
            outfit.Data = new TransferMeshData
            {
                Vertices = vertices,
                Normals = normalsJoined,
                Triangles = triangles,
                VertexCount = vertexCount,
                TriangleCount = indexCount / 3,
                LocalToWorld = Matrix4x4.identity,
                WorldToLocal = Matrix4x4.identity,
            };
            outfit.FindSeams();
            return outfit;
        }

        /// <summary>The part of joined split vertex <paramref name="vertex"/>.</summary>
        public int PartOf(int vertex) => _partOf[vertex];

        void FindSeams()
        {
            _seamFrom = null;
            SeamVertices = 0;
            WeldMap near = MeshDataExtractor.ComputeWeldMap(Data.Vertices, SeamDistance);
            for (int w = 0; w < near.WeldedCount; w++)
            {
                int[] group = near.WeldedToOriginal[w];
                if (group.Length < 2) continue;
                int first = group[0];
                bool acrossParts = false;
                foreach (int v in group) if (_partOf[v] != _partOf[first]) { acrossParts = true; break; }
                if (!acrossParts) continue;
                if (_seamFrom == null)
                {
                    _seamFrom = new int[Data.Vertices.Length];
                    for (int i = 0; i < _seamFrom.Length; i++) _seamFrom[i] = i;
                }
                foreach (int v in group) _seamFrom[v] = first;
                SeamVertices += group.Length;
            }
        }

        /// <summary>Every seam vertex takes its seam's first vertex's offset (joined split vertices, in place).</summary>
        public void SyncSeams(Vector3[] joined)
        {
            if (_seamFrom == null || joined == null) return;
            for (int i = 0; i < joined.Length; i++)
                if (_seamFrom[i] != i) joined[i] = joined[_seamFrom[i]];
        }

        /// <summary>Part <paramref name="part"/>'s share of joined split offsets, in its own mesh space.</summary>
        public Vector3[] ToPart(Vector3[] joined, int part)
        {
            if (joined == null) return null;
            Part p = Parts[part];
            var local = new Vector3[p.Count];
            for (int i = 0; i < p.Count; i++) local[i] = p.WorldToLocal.MultiplyVector(joined[p.Offset + i]);
            return local;
        }

        /// <summary>
        /// The shapes part <paramref name="part"/> gets from the outfit's (joined offsets, seams synced): less the names it
        /// keeps (<paramref name="kept"/>: Replace existing shapes off, it has them), each in its mesh space; Skip empty
        /// shapes and Recalculate normals as a mesh on its own has them (its offsets measured in metres, its own normals).
        /// </summary>
        public List<(string, float, Vector3[], Vector3[], Vector3[])> ShapesFor(int part,
            List<(string name, float weight, Vector3[] disps, Vector3[] normals, Vector3[] tangents)> joined,
            ICollection<string> kept, TransferRequest request, out int requested)
        {
            Part p = Parts[part];
            requested = 0;
            var shapes = new List<(string, float, Vector3[], Vector3[], Vector3[])>();
            Vector3[] baseNormals = request.RecalculateNormals ? ShapeTransferService.ComputeVertexNormals(p.LocalVerts, p.LocalTris) : null;
            foreach (var (name, weight, disps, _, _) in joined)
            {
                if (kept != null && kept.Contains(name)) continue;
                requested++;
                Vector3[] local = ToPart(disps, part);
                if (request.StripEmptyShapes
                    && ShapeTransferService.LargestOffsetMetresSq(local, p.WorldToLocal) < request.EmptyThreshold * request.EmptyThreshold)
                    continue;
                var deltaNormals = new Vector3[p.Count];
                if (baseNormals != null)
                {
                    var displaced = new Vector3[p.Count];
                    for (int i = 0; i < p.Count; i++) displaced[i] = p.LocalVerts[i] + local[i];
                    Vector3[] dispNormals = ShapeTransferService.ComputeVertexNormals(displaced, p.LocalTris);
                    for (int i = 0; i < p.Count; i++) deltaNormals[i] = dispNormals[i] - baseNormals[i];
                }
                shapes.Add((name, weight, local, deltaNormals, new Vector3[p.Count]));
            }
            return shapes;
        }

        // ── Bones ──

        /// <summary>
        /// Each welded vertex of the joined mesh's bone in the source's parts (Correct penetration's part-aware test), from
        /// its first split copy's own part, as <see cref="ClippingMesh.BonesFor"/> gives it for a mesh on its own; null when no
        /// part has bones.
        /// </summary>
        public int[] BonesFor(WeldMap weld, ClippingParts parts)
        {
            if (weld == null || parts == null) return null;
            var perPart = new int[Parts.Count][];
            bool any = false;
            for (int i = 0; i < Parts.Count; i++)
            {
                perPart[i] = ClippingMesh.BonesFor(Parts[i].Renderer, Identity(Parts[i].Count), parts);
                any |= perPart[i] != null;
            }
            if (!any) return null;
            var bone = new int[weld.WeldedCount];
            for (int w = 0; w < bone.Length; w++)
            {
                int v = weld.WeldedToOriginal[w][0];
                int part = _partOf[v];
                int[] own = perPart[part];
                bone[w] = own != null ? own[v - Parts[part].Offset] : -1;
            }
            return bone;
        }

        static WeldMap Identity(int n)
        {
            var map = new WeldMap { OriginalToWelded = new int[n], WeldedToOriginal = new int[n][], WeldedCount = n };
            for (int i = 0; i < n; i++)
            {
                map.OriginalToWelded[i] = i;
                map.WeldedToOriginal[i] = new[] { i };
            }
            return map;
        }

        /// <summary>
        /// The joined mesh's bone weights: every part's bones joined by object (<see cref="DenseWeightData.Bones"/>), each
        /// part's weights on them, per joined split vertex.
        /// </summary>
        public DenseWeightData Weights()
        {
            var bones = new List<Transform>();
            var index = new Dictionary<Transform, int>();
            var maps = new int[Parts.Count][];
            var own = new DenseWeightData[Parts.Count];
            for (int i = 0; i < Parts.Count; i++)
            {
                own[i] = BoneWeightExtractor.Extract(Parts[i].Renderer);
                Transform[] partBones = own[i].Bones;
                maps[i] = new int[partBones.Length];
                for (int b = 0; b < partBones.Length; b++)
                {
                    Transform t = partBones[b];
                    if (t != null && index.TryGetValue(t, out int at)) { maps[i][b] = at; continue; }
                    maps[i][b] = bones.Count;
                    if (t != null) index[t] = bones.Count;
                    bones.Add(t);
                }
            }
            int count = bones.Count, vertexCount = Data.Vertices.Length;
            var data = new DenseWeightData
            {
                VertexCount = vertexCount,
                BoneCount = count,
                Weights = new float[vertexCount * count],
                Bones = bones.ToArray(),
                BoneNames = new string[count],
            };
            for (int b = 0; b < count; b++) data.BoneNames[b] = bones[b] != null ? bones[b].name : "";
            for (int i = 0; i < Parts.Count; i++)
            {
                Part p = Parts[i];
                DenseWeightData w = own[i];
                for (int v = 0; v < p.Count && v < w.VertexCount; v++)
                for (int b = 0; b < w.BoneCount; b++)
                {
                    float x = w.GetWeight(v, b);
                    if (x != 0f) data.Weights[(p.Offset + v) * count + maps[i][b]] += x;
                }
            }
            return data;
        }
    }
}
