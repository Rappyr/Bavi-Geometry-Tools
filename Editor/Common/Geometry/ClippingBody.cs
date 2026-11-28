using System.Collections.Generic;
using BaviGeometry.ShapeTransfer;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE BODY A CLIPPING CHECK MEASURES AGAINST (2.0.107, Docs/38): its parts (<see cref="ClippingParts"/>, by bone) at
    /// positions now, with one search tree over every triangle; a search for a part filters the tree's triangles by the
    /// part. The same test runs in Advanced Shape Transfer's viewer and in the transfer's Correct penetration (page 38's
    /// V-6), so the two never disagree.
    ///
    /// | Rule | Why |
    /// |---|---|
    /// | A point is measured against its bone's part first (level 1), then level 2 when the closest point is on the part's edge, then the whole body | Breasts, the pelvis, trouser legs overlapping across X: the nearest surface is often another part, whose side would be taken |
    /// | Outside its own part: each other part (one per bone the body's vertices follow) whose box holds it is asked alone, within 5 cm; that part's edge does not count; the deepest answer wins | A trouser leg pushed into the other thigh is inside; a crease between two parts is not |
    /// | Inside nothing so far: the whole body's closest point, anywhere, is asked; inside it counts | A sleeve 6 cm inside a grown breast is past the 5 cm, and the whole body's answer of "inside" is right there (its wrong answers are "outside", from another part's side) |
    /// | The correction asks for a clearance (<c>near</c>): another part closer than it counts too, as the whole body's test did | A shirt a belly shape pushes to 1 mm off the chest keeps its 3 mm |
    /// | The sign from the normal of the face, edge or corner the closest point is on | Interpolated vertex normals point wrong at creases (under a breast, the crotch, an armpit) |
    /// | A closest point on the body's border (an edge with one face) is outside | There is no inside past an opening (the neck hole) |
    ///
    /// Queries only read: one body may be asked from several threads. A transfer running shapes in parallel gives each
    /// shape its own body over the shared parts.
    ///
    /// One tree, filtered by part, measured fastest on Milltina's body against the 17 meshes of her AgentKrash outfit:
    /// 330 ms a check, where a tree per part took 880 ms (more trees to walk, each refitted with the weight); 410 to 460 ms
    /// once the whole body answers for a vertex inside nothing (2.0.108).
    /// </summary>
    public sealed class ClippingBody
    {
        /// <summary>
        /// How deep into another part a vertex is looked for (metres): a mesh deeper than 5 cm inside another body part is
        /// not fitted to it at all, and the bound keeps the search short.
        /// </summary>
        public const float OtherPartReach = 0.05f;

        /// <summary>
        /// How far a vertex's own part is looked for (metres) before the whole body answers: clothing farther than 10 cm
        /// from its own part (a hair strand at the hips) is not fitted to it, and an unbounded search for a far part walked
        /// most of the tree (a measured 2.4 s re-check on 13 meshes).
        /// </summary>
        public const float OwnPartReach = 0.1f;

        public ClippingParts Parts { get; }
        readonly Vector3[] _rest;
        readonly Vector3[] _positions;
        readonly Vector3[] _faceNormals;
        readonly Vector3[] _vertexNormals;
        readonly BVHTree _tree;
        BlendShapeOffsets _shape;
        float _weight;
        // The other parts a vertex is asked of, with their boxes at the positions now (PrepareAllParts; SetWeight).
        (ClippingParts.Set Set, int Bone, Bounds Box)[] _others = System.Array.Empty<(ClippingParts.Set, int, Bounds)>();

        public int VertexCount => _rest.Length;
        public int TriangleCount => Parts.TriangleCount;
        public float Weight => _weight;
        public WeldMap Weld => Parts.Weld;
        /// <summary>The body's positions now (welded): the shape at the weight.</summary>
        public Vector3[] Positions => _positions;
        /// <summary>The body's rest positions (welded): no shape.</summary>
        public Vector3[] Rest => _rest;
        /// <summary>The shape on the body (null: none).</summary>
        public BlendShapeOffsets Shape => _shape;

        /// <summary>A body over <paramref name="parts"/> at <paramref name="restWelded"/>, with a shape (null: none) at weight 0.</summary>
        public ClippingBody(ClippingParts parts, Vector3[] restWelded, BlendShapeOffsets shape) : this(parts, restWelded, shape, quickBuild: false) { }

        /// <summary>
        /// As above; <paramref name="quickBuild"/> builds its tree by splitting at the middle instead of sorting (the picking
        /// tree's build): a third of the time on the owner's scene, the same marks there (2026-11-18, Weight Transfer's viewer,
        /// which builds a body for every moment it checks). Off for the transfer's correction, whose results stay as they were.
        /// </summary>
        public ClippingBody(ClippingParts parts, Vector3[] restWelded, BlendShapeOffsets shape, bool quickBuild)
        {
            Parts = parts;
            _rest = restWelded;
            _positions = (Vector3[])restWelded.Clone();
            _shape = shape;
            _faceNormals = new Vector3[parts.TriangleCount];
            _vertexNormals = new Vector3[restWelded.Length];
            _tree = quickBuild ? BVHTree.ForPicking(_positions, parts.Triangles) : new BVHTree(_positions, parts.Triangles);
            _makeBranches = s => _tree.NodesHolding(s.Contains);
            UpdateNormals();
        }

        readonly System.Func<ClippingParts.Set, bool[]> _makeBranches;   // made once: a lambda here would be made on every search

        // Each part's branches of the tree (which nodes hold a triangle of it), made on a part's first search: a search skips the rest.
        readonly System.Collections.Concurrent.ConcurrentDictionary<ClippingParts.Set, bool[]> _branches =
            new System.Collections.Concurrent.ConcurrentDictionary<ClippingParts.Set, bool[]>();

        /// <summary>A body from welded arrays (tests): rest positions, triangles, bones, their names and neighbours, a shape.</summary>
        public ClippingBody(Vector3[] restWelded, int[] trianglesWelded, int[] vertexBone, string[] boneNames,
            int[][] boneNeighbours, BlendShapeOffsets shape)
            : this(new ClippingParts(restWelded.Length, trianglesWelded, vertexBone, boneNames, boneNeighbours), restWelded, shape) { }

        /// <summary>
        /// The body from its renderer, in the space of <paramref name="mode"/> (the transfer's), welded at
        /// <paramref name="weldDistance"/>, with the shape <paramref name="shapeName"/> (none when it has no such shape).
        /// Null with <paramref name="problem"/> when the mesh cannot be read.
        /// </summary>
        public static ClippingBody From(SkinnedMeshRenderer renderer, VertexTransformMode mode, float weldDistance,
            string shapeName, out string problem, IReadOnlyList<BlendShapeActivation> held = null)
        {
            ClippingParts parts = ClippingParts.From(renderer, mode, weldDistance, out Vector3[] rest, out problem, held);
            if (parts == null) return null;
            Mesh mesh = renderer.sharedMesh;
            int shapeIndex = string.IsNullOrEmpty(shapeName) ? -1 : mesh.GetBlendShapeIndex(shapeName);
            BlendShapeOffsets shape = shapeIndex >= 0
                ? BlendShapeOffsets.Read(mesh, shapeIndex, MeshDataExtractor.MeshToWorld(renderer, mode), parts.Weld) : null;
            return new ClippingBody(parts, rest, shape);
        }

        /// <summary>
        /// The same body at other rest positions (2.1.0: an Active shapes weight changed): the parts (weld, triangles,
        /// bones) and the shape are kept, the tree is built again, the weight stays.
        /// </summary>
        public ClippingBody WithRest(Vector3[] restWelded)
        {
            var body = new ClippingBody(Parts, restWelded, _shape);
            body.SetWeight(_weight, force: true);
            return body;
        }

        /// <summary>The bone index of a bone name, or −1.</summary>
        public int BoneId(string name) => Parts.BoneId(name);

        /// <summary>Puts another shape on the body (null: none); the weight stays.</summary>
        public void SetShape(BlendShapeOffsets shape)
        {
            _shape = shape;
            SetWeight(_weight, force: true);
        }

        /// <summary>Moves the body to the shape at <paramref name="weight"/> (0 to 100) and refits its tree.</summary>
        public void SetWeight(float weight, bool force = false)
        {
            if (!force && weight == _weight) return;
            _weight = weight;
            if (_shape != null) _shape.Apply(_rest, weight, _positions);
            else System.Array.Copy(_rest, _positions, _rest.Length);
            UpdateNormals();
            _tree.Refit();
            for (int i = 0; i < _others.Length; i++) _others[i].Box = BoxOf(_others[i].Set);
        }

        /// <summary>
        /// The same body at other positions (welded, as many), its tree refitted instead of built again (2026-11-18, the GPU
        /// count's filters: a few thousand searches a moment, where building the tree was 17 ms of each). A refitted tree is
        /// slower to search (75% on a measure of every vertex), so a check of every vertex builds a new body instead.
        /// </summary>
        public void MoveTo(Vector3[] positionsWelded) => MoveTo(positionsWelded, true);

        /// <summary>
        /// As above; without <paramref name="normals"/> the normals stay as they were, for a body asked only for ray distances
        /// (<see cref="RayDistance"/>) until moved again with them (2026-11-19: the GPU count's back faces, 5 ms a moment).
        /// </summary>
        public void MoveTo(Vector3[] positionsWelded, bool normals)
        {
            System.Array.Copy(positionsWelded, _positions, _positions.Length);
            if (normals) UpdateNormals();
            _tree.Refit();
            for (int i = 0; i < _others.Length; i++) _others[i].Box = BoxOf(_others[i].Set);
        }

        Bounds BoxOf(ClippingParts.Set set)
        {
            int[] tris = Parts.Triangles;
            bool any = false;
            Vector3 min = Vector3.zero, max = Vector3.zero;
            foreach (int t in set.List)
            {
                for (int k = 0; k < 3; k++)
                {
                    Vector3 p = _positions[tris[t * 3 + k]];
                    if (!any) { min = max = p; any = true; continue; }
                    if (p.x < min.x) min.x = p.x; else if (p.x > max.x) max.x = p.x;
                    if (p.y < min.y) min.y = p.y; else if (p.y > max.y) max.y = p.y;
                    if (p.z < min.z) min.z = p.z; else if (p.z > max.z) max.z = p.z;
                }
            }
            var box = new Bounds();
            box.SetMinMax(min, max);
            return box;
        }

        void UpdateNormals()
        {
            int[] tris = Parts.Triangles;
            int triCount = tris.Length / 3;
            for (int t = 0; t < triCount; t++)
            {
                Vector3 a = _positions[tris[t * 3]], b = _positions[tris[t * 3 + 1]], c = _positions[tris[t * 3 + 2]];
                // Divided by its length: Unity's .normalized gives zero below 1e-5, a triangle of 5 mm² or less (fingers, toes),
                // whose points then read as on the surface and were never counted as clipping (2.1.0, page 45).
                _faceNormals[t] = Unit(Vector3.Cross(b - a, c - a));
            }
            // Angle-weighted vertex normals: the corner's angle in each face, so a long thin face does not dominate.
            System.Array.Clear(_vertexNormals, 0, _vertexNormals.Length);
            for (int t = 0; t < triCount; t++)
                for (int k = 0; k < 3; k++)
                {
                    int v = tris[t * 3 + k];
                    Vector3 p = _positions[v];
                    Vector3 e1 = _positions[tris[t * 3 + (k + 1) % 3]] - p, e2 = _positions[tris[t * 3 + (k + 2) % 3]] - p;
                    _vertexNormals[v] += _faceNormals[t] * (Vector3.Angle(e1, e2) * Mathf.Deg2Rad);
                }
            for (int v = 0; v < _vertexNormals.Length; v++) _vertexNormals[v] = Unit(_vertexNormals[v]);
        }

        /// <summary><paramref name="v"/> divided by its length, or zero when it has none (never Unity's .normalized: zero below 1e-5).</summary>
        static Vector3 Unit(Vector3 v)
        {
            float m = v.magnitude;
            return m > 1e-30f ? v / m : Vector3.zero;
        }

        /// <summary>Makes the parts of these bones (levels 1 and 2) before a check on several threads (they are made on use otherwise).</summary>
        public void Prepare(IEnumerable<int> bones)
        {
            foreach (int bone in bones)
                if (bone >= 0)
                {
                    Parts.Part(bone, 1);
                    Parts.Part(bone, 2);
                }
        }

        /// <summary>The closest point of <paramref name="set"/> within <paramref name="reach"/> (the whole body: anywhere).</summary>
        BVHHit FindIn(ClippingParts.Set set, Vector3 point, float reach) =>
            set.Contains == null ? _tree.FindClosest(point)
                : _tree.FindClosest(point, reach, set.Inside, _branches.GetOrAdd(set, _makeBranches));

        /// <summary>Makes the level-1 part of every bone some body vertex follows (the other parts a vertex is asked of).</summary>
        public void PrepareAllParts()
        {
            if (_others.Length > 0) return;
            var others = new List<(ClippingParts.Set, int, Bounds)>();
            foreach (int bone in Parts.BonesWithVertices())
            {
                ClippingParts.Set set = Parts.Part(bone, 1);
                if (set.Contains == null) continue;
                others.Add((set, bone, BoxOf(set)));
            }
            _others = others.ToArray();
        }

        /// <summary>
        /// The signed distance from <paramref name="point"/> to the body (below zero: inside), measured against the part of
        /// <paramref name="bone"/> first: level 1, level 2 when the closest point is on the part's edge, then the whole body.
        /// </summary>
        public float SignedDistance(Vector3 point, int bone) => SignedDistance(point, bone, out _);

        public float SignedDistance(Vector3 point, int bone, out Vector3 normal)
        {
            normal = Vector3.zero;
            for (int level = bone < 0 ? 3 : 1; level <= 3; level++)
            {
                ClippingParts.Set part = Parts.Part(bone, level);
                BVHHit hit = FindIn(part, point, OwnPartReach);
                if (!hit.Valid) continue;
                if (level < 3 && Parts.OnPartEdge(part, hit.TriangleIndex, hit.Barycentric)) continue;
                return Signed(point, hit, out normal);
            }
            return float.MaxValue;
        }

        /// <summary>
        /// Inside another part than <paramref name="ownBone"/>'s: each other part whose box holds the point is asked alone,
        /// within <see cref="OtherPartReach"/>; a closest point on that part's edge (a crease between two parts) or on the
        /// body's border does not count; the deepest answer wins. Needs <see cref="PrepareAllParts"/> first.
        /// </summary>
        public bool InsideOtherPart(Vector3 point, int ownBone, float below, out float signed) =>
            InsideOtherPart(point, ownBone, below, out signed, out _);

        public bool InsideOtherPart(Vector3 point, int ownBone, float below, out float signed, out Vector3 normal) =>
            NearOtherPart(point, ownBone, -below, out signed, out normal);

        /// <summary>
        /// Another part than <paramref name="ownBone"/>'s closer than <paramref name="within"/> (signed: below zero is
        /// inside), by the rules of <see cref="InsideOtherPart(Vector3, int, float, out float, out Vector3)"/>; the
        /// smallest answer wins.
        /// </summary>
        bool NearOtherPart(Vector3 point, int ownBone, float within, out float signed, out Vector3 normal)
        {
            signed = float.MaxValue;
            normal = Vector3.zero;
            if (ownBone < 0) return false;
            bool inside = false;
            foreach (var (set, bone, box) in _others)
            {
                if (bone == ownBone) continue;
                // The box grown by how far outside a part still counts.
                if (within > 0f)
                {
                    Bounds grown = box;
                    grown.Expand(within * 2f);
                    if (!grown.Contains(point)) continue;
                }
                else if (!box.Contains(point)) continue;
                BVHHit hit = FindIn(set, point, Mathf.Max(OtherPartReach, within));
                if (!hit.Valid || Parts.OnPartEdge(set, hit.TriangleIndex, hit.Barycentric)) continue;
                float s = Signed(point, hit, out Vector3 n);
                if (s < within && s < signed)
                {
                    signed = s;
                    normal = n;
                    inside = true;
                }
            }
            return inside;
        }

        /// <summary>
        /// The check for one point, as the viewer counts and the transfer corrects: against its own part; when not inside
        /// it, inside another part if it is (or closer to one than <paramref name="near"/>, the correction's clearance);
        /// when still inside nothing, inside the whole body if its closest point says so. <paramref name="normal"/> is the
        /// surface's normal there (the way out).
        /// </summary>
        public float Measure(Vector3 point, int bone, float below, out Vector3 normal, float near = 0f)
        {
            // 2026-11-18 (Weight Transfer's Check Clipping, a measure of every vertex at every moment): the whole body's closest
            // point first. It is the own part's closest point too when it lies in that part, within its reach and away from its
            // edge (the part's search could find nothing closer), so one search answers both, and the last step reuses it.
            // The same answers as searching the part first (but for two points exactly as close).
            BVHHit whole = _tree.FindClosest(point);
            float signed;
            ClippingParts.Set own = bone >= 0 ? Parts.Part(bone, 1) : null;
            if (whole.Valid && (bone < 0 || own.Contains == null))
                signed = Signed(point, whole, out normal);   // measured against the whole body
            else if (whole.Valid && whole.Distance <= OwnPartReach && own.Contains[whole.TriangleIndex] &&
                     !Parts.OnPartEdge(own, whole.TriangleIndex, whole.Barycentric))
                signed = Signed(point, whole, out normal);
            else
                signed = SignedDistance(point, bone, out normal);
            if (signed < -below || bone < 0) return signed;   // inside its own part, or measured against the whole body
            float within = near > 0f ? near : -below;
            if (NearOtherPart(point, bone, within, out float other, out Vector3 otherNormal) && other < signed)
            {
                normal = otherNormal;
                signed = other;
            }
            if (signed >= -below && whole.Valid)
            {
                // Deeper than the other parts are looked for, or outside every part's box: the whole body, anywhere.
                float wholeSigned = Signed(point, whole, out Vector3 wholeNormal);
                if (wholeSigned < -below)
                {
                    normal = wholeNormal;
                    signed = wholeSigned;
                }
            }
            return signed;
        }

        /// <summary>
        /// How far along <paramref name="direction"/> (unit length) from <paramref name="origin"/> the first body triangle is,
        /// or float.MaxValue when none is (2026-11-18: <see cref="ClippingFilters.BackFacesOnly"/>). Reads only.
        /// </summary>
        public float RayDistance(Vector3 origin, Vector3 direction)
        {
            BVHHit hit = _tree.Raycast(new Ray(origin, direction));
            if (hit.Valid) return hit.Distance;
            // The ray test is not watertight: a ray along an edge or through a corner can pass between the triangles there (a
            // mesh's ring of vertices in line with the ray, a test of 2026-11-18). Tilted half a degree two ways, it cannot.
            Vector3 side = Vector3.Cross(direction, Mathf.Abs(direction.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            Vector3 other = Vector3.Cross(direction, side);
            float best = float.MaxValue;
            for (int k = 0; k < 2; k++)
            {
                hit = _tree.Raycast(new Ray(origin, direction + (k == 0 ? side : other) * 0.01f));
                if (hit.Valid && hit.Distance < best) best = hit.Distance;
            }
            return best;
        }

        float Signed(Vector3 point, BVHHit hit, out Vector3 normal)
        {
            normal = FeatureNormal(hit.TriangleIndex, hit.Barycentric);
            float distance = Vector3.Distance(point, hit.ClosestPoint);
            if (Parts.OnBorder(hit.TriangleIndex, hit.Barycentric)) return distance;
            return Vector3.Dot(point - hit.ClosestPoint, normal);
        }

        /// <summary>The normal of the face, edge or corner the closest point lies on.</summary>
        Vector3 FeatureNormal(int tri, Vector3 bary)
        {
            int[] tris = Parts.Triangles;
            int a = tris[tri * 3], b = tris[tri * 3 + 1], c = tris[tri * 3 + 2];
            bool z0 = bary.x < ClippingParts.OnEdge, z1 = bary.y < ClippingParts.OnEdge, z2 = bary.z < ClippingParts.OnEdge;
            int zeros = (z0 ? 1 : 0) + (z1 ? 1 : 0) + (z2 ? 1 : 0);
            if (zeros == 0) return _faceNormals[tri];
            if (zeros == 1)
            {
                int u = z0 ? b : a, v = z0 ? c : z1 ? c : b;
                if (Parts.EdgeFaces.TryGetValue(ClippingParts.EdgeKey(u, v), out var faces) && faces.Item2 >= 0)
                    return Unit(_faceNormals[faces.Item1] + _faceNormals[faces.Item2]);
                return _faceNormals[tri];
            }
            return _vertexNormals[!z0 ? a : !z1 ? b : c];
        }
    }
}
