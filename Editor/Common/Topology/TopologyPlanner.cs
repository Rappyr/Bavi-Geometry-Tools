using System;
using System.Collections.Generic;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE PLANS OF THE TOPOLOGY OPERATIONS over one source mesh (Docs/24, "The operations" and
    /// "What every operation does to each kind of data"). Pure: arrays in, <see cref="TopologyPlan"/>s
    /// out. Refusals with a message (a mesh left with no faces, no face selected) are the caller's:
    /// a plan here can be empty, and its counts say so.
    ///
    /// FACES. Each builder takes the triangles as faces, or, with a triangle-to-face map, groups of
    /// triangles as faces (<see cref="FacesFromPolygons"/> gives the session's: a known polygon is one
    /// face). A selected face takes all its triangles, so a quad is deleted, split or separated whole.
    ///
    /// | Builder | Outputs, in this order | Vertices | Slots |
    /// |---|---|---|---|
    /// | <see cref="DeleteFaces"/> | The mesh without the selected faces | Those a kept triangle uses, and those already loose in the source; only the vertices the removal left without a face go | Every slot entry, an emptied one too |
    /// | <see cref="SplitFaces"/> | The same mesh | Every source vertex in order, then a copy of each vertex a selected and an unselected triangle share, appended; the selected triangles take the copies | Every slot entry |
    /// | <see cref="Separate"/> | The rest (the parent), then the selected faces (the piece) | Each output: the vertices its triangles use; the rest also keeps the loose ones. Vertices on the cut are in both | Parent: every slot entry. Piece: only the slots it uses, in source order |
    /// | <see cref="CopyFaces"/> | The selected faces, as one new mesh; the source is not touched | Those the faces use | The slots it uses |
    /// | <see cref="ByMaterial"/> | The parent with the first slot that has faces, then one mesh per later slot that has faces | As Separate | Parent: every slot entry. Each piece: its one slot |
    /// | <see cref="ByLooseParts"/> | The parent with the largest island, then the other islands by their first triangle | As Separate | As Separate |
    ///
    /// Every output keeps its triangles in source order with their corner order, and its vertices
    /// in ascending source order (Split Faces' copies after them, also ascending), so a gather never
    /// reorders anything. Why "only the vertices the removal left without a face": a loose vertex
    /// still costs skinning and shape work every frame, but one the author left loose is theirs
    /// (decision S5).
    /// </summary>
    public static class TopologyPlanner
    {
        /// <summary>
        /// The session's face of every triangle (Core/SessionFaces, for one mesh): polygon p is face p;
        /// a triangle without a polygon is a face of its own, numbered from the polygon count up in
        /// triangle order. The face count is <c>PolygonCount + StandaloneTriangleCount</c>.
        /// </summary>
        public static int[] FacesFromPolygons(PolygonData polygons)
        {
            if (polygons == null) throw new ArgumentNullException(nameof(polygons));
            var faces = new int[polygons.TriangleCount];
            int next = polygons.PolygonCount;
            for (int t = 0; t < faces.Length; t++)
            {
                int p = polygons.TrianglePolygon[t];
                faces[t] = p >= 0 ? p : next++;
            }
            return faces;
        }

        /// <summary>
        /// The faces holding at least one of <paramref name="selectedTriangles"/>, so a selection that
        /// touches part of a polygon takes the whole polygon. Null <paramref name="triangleFace"/>: each
        /// triangle is a face.
        /// </summary>
        public static bool[] FacesOfTriangles(bool[] selectedTriangles, int[] triangleFace, int faceCount)
        {
            if (selectedTriangles == null) throw new ArgumentNullException(nameof(selectedTriangles));
            if (triangleFace == null) return (bool[])selectedTriangles.Clone();
            if (triangleFace.Length != selectedTriangles.Length) throw new ArgumentException($"{triangleFace.Length} face entries for {selectedTriangles.Length} triangles.", nameof(triangleFace));
            var faces = new bool[faceCount];
            for (int t = 0; t < selectedTriangles.Length; t++)
            {
                if (!selectedTriangles[t]) continue;
                int f = triangleFace[t];
                if ((uint)f >= (uint)faceCount) throw new ArgumentException($"Triangle {t} is in face {f} of {faceCount}.", nameof(triangleFace));
                faces[f] = true;
            }
            return faces;
        }

        /// <summary>Delete: the mesh without the selected faces, and without the vertices only they used. Loose vertices of the source stay.</summary>
        public static TopologyPlan DeleteFaces(TopologyInput mesh, bool[] selectedFaces, int[] triangleFace = null)
        {
            bool[] selected = SelectedTriangles(mesh, selectedFaces, triangleFace);
            return Subset(mesh, Not(selected), keepLooseVertices: true, keepEverySlot: true);
        }

        /// <summary>
        /// Split Faces (Y): every split vertex a selected and an unselected triangle share is copied,
        /// byte for byte, to the end of the mesh, and the selected triangles take the copies. Nothing
        /// else moves. The plan's <see cref="TopologyPlan.SplitPiece"/> holds the selected triangles.
        /// </summary>
        public static TopologyPlan SplitFaces(TopologyInput mesh, bool[] selectedFaces, int[] triangleFace = null)
        {
            bool[] selected = SelectedTriangles(mesh, selectedFaces, triangleFace);
            int vertices = mesh.VertexCount, triangles = mesh.TriangleCount;
            int[] corners = mesh.Triangles;

            // 1: an unselected triangle uses it; 2: a selected one does.
            var usedBy = new byte[vertices];
            for (int t = 0; t < triangles; t++)
            {
                byte side = selected[t] ? (byte)2 : (byte)1;
                usedBy[corners[3 * t]] |= side;
                usedBy[corners[3 * t + 1]] |= side;
                usedBy[corners[3 * t + 2]] |= side;
            }
            var copyOf = new int[vertices];
            int copies = 0;
            for (int v = 0; v < vertices; v++) copyOf[v] = usedBy[v] == 3 ? vertices + copies++ : -1;

            var vertexSource = new int[vertices + copies];
            for (int v = 0; v < vertices; v++)
            {
                vertexSource[v] = v;
                if (copyOf[v] >= 0) vertexSource[copyOf[v]] = v;
            }
            var outCorners = new int[corners.Length];
            for (int t = 0; t < triangles; t++)
                for (int k = 0; k < 3; k++)
                {
                    int v = corners[3 * t + k];
                    outCorners[3 * t + k] = selected[t] && copyOf[v] >= 0 ? copyOf[v] : v;
                }
            int[] triangleSubmesh = SubmeshOfTriangles(mesh);
            var slots = new int[mesh.SubmeshCount];
            for (int s = 0; s < slots.Length; s++) slots[s] = s;
            return new TopologyPlan(
                new[] { vertices }, new[] { triangles }, new[] { mesh.SubmeshCount },
                vertexSource, null, outCorners, Identity(triangles), null, triangleSubmesh, slots, null,
                selected, keepsLooseElements: true);
        }

        /// <summary>Separate (P > Selection): [0] the rest, which keeps every slot entry and the loose vertices; [1] the selected faces, with only the slots they use.</summary>
        public static TopologyPlan[] Separate(TopologyInput mesh, bool[] selectedFaces, int[] triangleFace = null)
        {
            bool[] selected = SelectedTriangles(mesh, selectedFaces, triangleFace);
            return new[]
            {
                Subset(mesh, Not(selected), keepLooseVertices: true, keepEverySlot: true),
                Subset(mesh, selected, keepLooseVertices: false, keepEverySlot: false),
            };
        }

        /// <summary>Copy Selection to New Mesh: the selected faces as one new mesh, with only the slots they use. The source needs no plan: it does not change.</summary>
        public static TopologyPlan CopyFaces(TopologyInput mesh, bool[] selectedFaces, int[] triangleFace = null)
        {
            bool[] selected = SelectedTriangles(mesh, selectedFaces, triangleFace);
            return Subset(mesh, selected, keepLooseVertices: false, keepEverySlot: false);
        }

        /// <summary>
        /// Duplicate By Material: one new mesh per slot in <paramref name="slots"/> that has faces, in
        /// slot order, each a copy of that slot's faces with that one slot. The source needs no plan: it
        /// does not change. Slots without faces, and slots not asked for, give nothing.
        /// </summary>
        public static TopologyPlan[] CopyByMaterial(TopologyInput mesh, IEnumerable<int> slots)
        {
            if (mesh == null) throw new ArgumentNullException(nameof(mesh));
            if (slots == null) throw new ArgumentNullException(nameof(slots));
            var asked = new SortedSet<int>(slots);
            var plans = new List<TopologyPlan>();
            foreach (int slot in asked)
            {
                if ((uint)slot >= (uint)mesh.SubmeshCount) throw new ArgumentException($"Slot {slot} of {mesh.SubmeshCount}.", nameof(slots));
                if (mesh.SubmeshTriangleStart[slot + 1] == mesh.SubmeshTriangleStart[slot]) continue;
                plans.Add(Subset(mesh, InSlot(mesh, slot), keepLooseVertices: false, keepEverySlot: false));
            }
            return plans.ToArray();
        }

        /// <summary>
        /// Separate By Material: [0] the parent, with the faces of the first slot that has any (slot 0
        /// on any ordinary mesh) and every slot entry, the emptied ones too, so material indices and
        /// material-swap animations keep working; then one mesh per later slot that has faces, in slot
        /// order, each with that one slot. A mesh with one used slot gives the parent alone.
        /// </summary>
        public static TopologyPlan[] ByMaterial(TopologyInput mesh)
        {
            if (mesh == null) throw new ArgumentNullException(nameof(mesh));
            var used = new List<int>();
            for (int s = 0; s < mesh.SubmeshCount; s++)
                if (mesh.SubmeshTriangleStart[s + 1] > mesh.SubmeshTriangleStart[s]) used.Add(s);
            int parentSlot = used.Count > 0 ? used[0] : 0;

            var plans = new List<TopologyPlan>();
            plans.Add(Subset(mesh, InSlot(mesh, parentSlot), keepLooseVertices: true, keepEverySlot: true));
            for (int i = 1; i < used.Count; i++)
                plans.Add(Subset(mesh, InSlot(mesh, used[i]), keepLooseVertices: false, keepEverySlot: false));
            return plans.ToArray();
        }

        /// <summary>
        /// Separate the materials in <paramref name="slots"/>: [0] the parent, with the faces of every
        /// other slot and every slot entry (the emptied ones too); then one mesh per slot asked for that
        /// has faces, in slot order, each with that one slot. The parent may come out with no faces when
        /// every used slot is asked for: the caller refuses that (Docs/24, S4).
        /// </summary>
        public static TopologyPlan[] SeparateMaterials(TopologyInput mesh, IEnumerable<int> slots)
        {
            if (mesh == null) throw new ArgumentNullException(nameof(mesh));
            if (slots == null) throw new ArgumentNullException(nameof(slots));
            var asked = new SortedSet<int>(slots);
            var stays = new bool[mesh.TriangleCount];
            for (int s = 0; s < mesh.SubmeshCount; s++)
            {
                if (asked.Contains(s)) continue;
                for (int t = mesh.SubmeshTriangleStart[s]; t < mesh.SubmeshTriangleStart[s + 1]; t++) stays[t] = true;
            }
            var plans = new List<TopologyPlan> { Subset(mesh, stays, keepLooseVertices: true, keepEverySlot: true) };
            foreach (int slot in asked)
            {
                if ((uint)slot >= (uint)mesh.SubmeshCount) throw new ArgumentException($"Slot {slot} of {mesh.SubmeshCount}.", nameof(slots));
                if (mesh.SubmeshTriangleStart[slot + 1] == mesh.SubmeshTriangleStart[slot]) continue;
                plans.Add(Subset(mesh, InSlot(mesh, slot), keepLooseVertices: false, keepEverySlot: false));
            }
            return plans.ToArray();
        }

        /// <summary>
        /// Separate By Loose Parts: islands of triangles joined through a shared welded vertex (the
        /// Select Linked islands), so a doubled shell, which welds into one set of vertices, stays one
        /// part. A face's triangles are always in one island. [0] the parent keeps the island with the
        /// most triangles (on a tie, the one that starts first), every slot entry and the loose
        /// vertices; then each other island in the order of its first triangle.
        /// </summary>
        public static TopologyPlan[] ByLooseParts(TopologyInput mesh, int[] splitToWelded, int[] triangleFace = null)
        {
            int[] islandOf = IslandsOf(mesh, splitToWelded, triangleFace, out List<int> sizes);
            int largest = 0;
            for (int i = 1; i < sizes.Count; i++)
                if (sizes[i] > sizes[largest]) largest = i;

            var plans = new List<TopologyPlan>();
            plans.Add(Subset(mesh, InIsland(islandOf, largest), keepLooseVertices: true, keepEverySlot: true));
            for (int i = 0; i < sizes.Count; i++)
                if (i != largest) plans.Add(Subset(mesh, InIsland(islandOf, i), keepLooseVertices: false, keepEverySlot: false));
            return plans.ToArray();
        }

        /// <summary>The island of every triangle, numbered by each island's first triangle, and each island's triangle count.</summary>
        static int[] IslandsOf(TopologyInput mesh, int[] splitToWelded, int[] triangleFace, out List<int> sizes)
        {
            if (mesh == null) throw new ArgumentNullException(nameof(mesh));
            if (splitToWelded == null) throw new ArgumentNullException(nameof(splitToWelded));
            if (splitToWelded.Length != mesh.VertexCount) throw new ArgumentException($"{splitToWelded.Length} welded entries for {mesh.VertexCount} vertices.", nameof(splitToWelded));
            int triangles = mesh.TriangleCount;
            if (triangleFace != null && triangleFace.Length != triangles) throw new ArgumentException($"{triangleFace.Length} face entries for {triangles} triangles.", nameof(triangleFace));
            int welded = 0;
            foreach (int w in splitToWelded)
            {
                if (w < 0) throw new ArgumentException("A split vertex without a welded vertex.", nameof(splitToWelded));
                if (w >= welded) welded = w + 1;
            }

            // Union-find over welded vertices; a triangle joins its three corners, a face its triangles.
            var parent = new int[welded];
            for (int w = 0; w < welded; w++) parent[w] = w;
            int[] corners = mesh.Triangles;
            Dictionary<int, int> faceAnchor = triangleFace != null ? new Dictionary<int, int>() : null;
            for (int t = 0; t < triangles; t++)
            {
                int a = splitToWelded[corners[3 * t]];
                Union(parent, a, splitToWelded[corners[3 * t + 1]]);
                Union(parent, a, splitToWelded[corners[3 * t + 2]]);
                if (faceAnchor != null)
                {
                    if (faceAnchor.TryGetValue(triangleFace[t], out int anchor)) Union(parent, a, anchor);
                    else faceAnchor.Add(triangleFace[t], a);
                }
            }

            // Islands numbered by their first triangle.
            var islandOfRoot = new Dictionary<int, int>();
            var islandOf = new int[triangles];
            sizes = new List<int>();
            for (int t = 0; t < triangles; t++)
            {
                int root = Find(parent, splitToWelded[corners[3 * t]]);
                if (!islandOfRoot.TryGetValue(root, out int island))
                {
                    island = sizes.Count;
                    islandOfRoot.Add(root, island);
                    sizes.Add(0);
                }
                islandOf[t] = island;
                sizes[island]++;
            }
            return islandOf;
        }

        /// <summary>
        /// One output made of the <paramref name="include"/>d triangles, in source order. Vertices: the
        /// ones they use, plus, with <paramref name="keepLooseVertices"/>, the ones no source triangle
        /// uses; ascending. Slots: every source slot, or only those with a triangle here.
        /// </summary>
        static TopologyPlan Subset(TopologyInput mesh, bool[] include, bool keepLooseVertices, bool keepEverySlot)
        {
            int vertices = mesh.VertexCount, triangles = mesh.TriangleCount, slots = mesh.SubmeshCount;
            int[] corners = mesh.Triangles;

            // 1: an included triangle uses it; 2: only excluded triangles use it; 0: loose in the source.
            var use = new byte[vertices];
            int included = 0;
            for (int t = 0; t < triangles; t++)
            {
                if (include[t]) included++;
                for (int k = 0; k < 3; k++)
                {
                    int v = corners[3 * t + k];
                    if (include[t]) use[v] = 1;
                    else if (use[v] == 0) use[v] = 2;
                }
            }
            var newOf = new int[vertices];
            int kept = 0;
            for (int v = 0; v < vertices; v++)
                newOf[v] = use[v] == 1 || (use[v] == 0 && keepLooseVertices) ? kept++ : -1;
            var vertexSource = new int[kept];
            for (int v = 0; v < vertices; v++)
                if (newOf[v] >= 0) vertexSource[newOf[v]] = v;

            // Slots: every one, or the used ones compacted in source order.
            var outSlotOf = new int[slots];
            var slotList = new List<int>(slots);
            for (int s = 0; s < slots; s++)
            {
                bool used = false;
                for (int t = mesh.SubmeshTriangleStart[s]; t < mesh.SubmeshTriangleStart[s + 1] && !used; t++) used = include[t];
                if (keepEverySlot || used) { outSlotOf[s] = slotList.Count; slotList.Add(s); }
                else outSlotOf[s] = -1;
            }

            var outCorners = new int[3 * included];
            var triangleSource = new int[included];
            var triangleSubmesh = new int[included];
            int next = 0;
            for (int s = 0; s < slots; s++)
                for (int t = mesh.SubmeshTriangleStart[s]; t < mesh.SubmeshTriangleStart[s + 1]; t++)
                {
                    if (!include[t]) continue;
                    outCorners[3 * next] = newOf[corners[3 * t]];
                    outCorners[3 * next + 1] = newOf[corners[3 * t + 1]];
                    outCorners[3 * next + 2] = newOf[corners[3 * t + 2]];
                    triangleSource[next] = t;
                    triangleSubmesh[next] = outSlotOf[s];
                    next++;
                }
            return new TopologyPlan(
                new[] { vertices }, new[] { triangles }, new[] { slots },
                vertexSource, null, outCorners, triangleSource, null, triangleSubmesh, slotList.ToArray(), null,
                null, keepLooseVertices);
        }

        static bool[] SelectedTriangles(TopologyInput mesh, bool[] selectedFaces, int[] triangleFace)
        {
            if (mesh == null) throw new ArgumentNullException(nameof(mesh));
            if (selectedFaces == null) throw new ArgumentNullException(nameof(selectedFaces));
            int triangles = mesh.TriangleCount;
            if (triangleFace == null)
            {
                if (selectedFaces.Length != triangles) throw new ArgumentException($"{selectedFaces.Length} face entries for {triangles} triangles (each triangle is a face).", nameof(selectedFaces));
                return (bool[])selectedFaces.Clone();
            }
            if (triangleFace.Length != triangles) throw new ArgumentException($"{triangleFace.Length} face entries for {triangles} triangles.", nameof(triangleFace));
            var selected = new bool[triangles];
            for (int t = 0; t < triangles; t++)
            {
                int f = triangleFace[t];
                if ((uint)f >= (uint)selectedFaces.Length) throw new ArgumentException($"Triangle {t} is in face {f}; the selection has {selectedFaces.Length} faces.", nameof(triangleFace));
                selected[t] = selectedFaces[f];
            }
            return selected;
        }

        static int[] SubmeshOfTriangles(TopologyInput mesh)
        {
            var submesh = new int[mesh.TriangleCount];
            for (int s = 0; s < mesh.SubmeshCount; s++)
                for (int t = mesh.SubmeshTriangleStart[s]; t < mesh.SubmeshTriangleStart[s + 1]; t++) submesh[t] = s;
            return submesh;
        }

        static bool[] InSlot(TopologyInput mesh, int slot)
        {
            var include = new bool[mesh.TriangleCount];
            for (int t = mesh.SubmeshTriangleStart[slot]; t < mesh.SubmeshTriangleStart[slot + 1]; t++) include[t] = true;
            return include;
        }

        static bool[] InIsland(int[] islandOf, int island)
        {
            var include = new bool[islandOf.Length];
            for (int t = 0; t < islandOf.Length; t++) include[t] = islandOf[t] == island;
            return include;
        }

        static bool[] Not(bool[] values)
        {
            var result = new bool[values.Length];
            for (int i = 0; i < values.Length; i++) result[i] = !values[i];
            return result;
        }

        static int[] Identity(int count)
        {
            var result = new int[count];
            for (int i = 0; i < count; i++) result[i] = i;
            return result;
        }

        static int Find(int[] parent, int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }

        static void Union(int[] parent, int a, int b)
        {
            a = Find(parent, a);
            b = Find(parent, b);
            if (a != b)
            {
                if (a < b) parent[b] = a;
                else parent[a] = b;
            }
        }
    }
}
