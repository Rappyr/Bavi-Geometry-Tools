using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BaviGeometry.Common
{
    /// <summary>
    /// JOIN: SEVERAL MESHES INTO ONE (Docs/24, "Join" and "What every operation does to each kind of
    /// data", phase 5). Each input is first brought to the shape the others have (one bone list, one
    /// shape list, one vertex layout), then <see cref="TopologyRemap"/> gathers every vertex, triangle
    /// and frame byte for byte through one plan over all of them, as it does for Delete and Separate.
    ///
    /// | Data | Rule | Exact? |
    /// |---|---|---|
    /// | Vertices | Every vertex of every input, input by input, in order | Bytes copied where the inputs agree on an attribute's format |
    /// | A vertex attribute the inputs store in different formats | Widened to 32-bit floats, as many components as the widest has; formats never narrow | The values Unity reads from each format, written as floats |
    /// | An attribute an input lacks | Zero there (a colour: white) | — |
    /// | Bones | One entry per distinct (bone Transform, bind pose) pair, by exact equality, the first input's in its own order first. A bone two inputs bound differently gets two entries with the same Transform | Bind poses copied; skinning is the same as before |
    /// | Skin | Each vertex keeps its weights; its bone indices are renumbered into the merged list (in the vertex stream, so Unity does not renormalise) | Weights bit for bit |
    /// | Blend shapes | Merged by name, the first input's order first. Each shape gets the union of its inputs' frame weights; an input whose frames sit at other weights is evaluated at them by Unity's linear rule, so it looks the same at every weight; an input without the shape is zero there | Bit for bit where the frame weights agree (the usual case: one frame at 100) |
    /// | Material slots | The first input's slots in order; another input's slot shares a slot showing the same Material asset (Blender's habit), otherwise it is appended | — |
    /// | Triangles | Slot by slot; within a slot, input by input, each input's triangles in order with their corner order | Corner order kept |
    ///
    /// Refused here, with the reason: fewer than two inputs; skinned and static inputs together (a
    /// static input bound to a bone is not built yet); a skin with more than four influences on a
    /// vertex, or one kept outside the vertex stream. The session decides which meshes and checks
    /// that static inputs share one transform (Docs/24, D13 and D14 are later work).
    ///
    /// Beyond an input's last frame weight the evaluation extrapolates from its last two frames (one
    /// frame: scales it), which is what Unity does with blend shape weights above 100 as far as is
    /// known (**UNVERIFIED**, Docs/24); the result's notes say when it happened.
    /// </summary>
    public static class MeshJoin
    {
        /// <summary>One mesh to join.</summary>
        public sealed class Input
        {
            /// <summary>A readable mesh with its own blend shapes on it (in the session: a clean mesh built from the document).</summary>
            public Mesh Mesh;
            /// <summary>Its renderer's bones; empty for a static mesh.</summary>
            public Transform[] Bones = Array.Empty<Transform>();
            /// <summary>Its renderer's material slots.</summary>
            public Material[] Materials = Array.Empty<Material>();
            /// <summary>Its name, for notes and refusals.</summary>
            public string Name;
        }

        /// <summary>What a join made. The caller owns <see cref="Mesh"/>.</summary>
        public sealed class Result
        {
            public Mesh Mesh;
            /// <summary>Where each vertex, triangle and slot of <see cref="Mesh"/> came from, over the inputs in their order.</summary>
            public TopologyPlan Plan;
            public Transform[] Bones;
            public Material[] Materials;
            /// <summary>Bone entries added after the first input's.</summary>
            public int BoneEntriesAdded;
            /// <summary>Shapes whose frames were evaluated at other weights for an input.</summary>
            public List<string> ResampledShapes = new List<string>();
            /// <summary>What the exit review should say: bone entries added, shapes re-sampled, attributes widened, slots shared.</summary>
            public List<string> Notes = new List<string>();
        }

        /// <summary>Why <paramref name="inputs"/> cannot be joined, in plain words, or null.</summary>
        public static string Refusal(IReadOnlyList<Input> inputs)
        {
            if (inputs == null || inputs.Count < 2) return "Join needs two or more meshes";
            bool? skinned = null;
            foreach (Input input in inputs)
            {
                if (input?.Mesh == null) return "a mesh to join is missing";
                if (!input.Mesh.isReadable) return $"'{input.Name}' is not readable";
                bool has = input.Mesh.GetBonesPerVertex().Length > 0 && input.Bones != null && input.Bones.Length > 0;
                if (skinned.HasValue && skinned.Value != has)
                    return "skinned and static meshes cannot be joined yet (a static mesh bound to a bone comes later)";
                skinned = has;
                if (has)
                {
                    if (input.Mesh.skinWeightBufferLayout == SkinWeights.Unlimited || MostInfluences(input.Mesh) > 4)
                        return $"'{input.Name}' has vertices with more than four bone influences; joining such skins is not built yet";
                    if (Attribute(input.Mesh, VertexAttribute.BlendIndices) == null || Attribute(input.Mesh, VertexAttribute.BlendWeight) == null)
                        return $"'{input.Name}' keeps its skin outside the vertex stream; joining it is not built yet";
                }
                for (int s = 0; s < input.Mesh.subMeshCount; s++)
                    if (input.Mesh.GetTopology(s) != MeshTopology.Triangles) return $"'{input.Name}' has a submesh of {input.Mesh.GetTopology(s)}, not triangles";
            }
            return null;
        }

        /// <summary>Join <paramref name="inputs"/> (the class summary's rules). Throws with <see cref="Refusal"/>'s reason when they cannot be joined.</summary>
        public static Result Join(IReadOnlyList<Input> inputs, string name)
        {
            string refusal = Refusal(inputs);
            if (refusal != null) throw new NotSupportedException(refusal + ".");
            var result = new Result();
            int n = inputs.Count;

            // Bones: (Transform, bind pose) pairs, the first input's whole list first.
            var bones = new List<Transform>();
            var poses = new List<Matrix4x4>();
            var boneMap = new int[n][];
            for (int m = 0; m < n; m++)
            {
                Matrix4x4[] own = inputs[m].Mesh.bindposes;
                boneMap[m] = new int[own.Length];
                for (int b = 0; b < own.Length; b++)
                {
                    Transform bone = b < inputs[m].Bones.Length ? inputs[m].Bones[b] : null;
                    int found = -1;
                    if (m > 0)
                        for (int j = 0; j < bones.Count && found < 0; j++)
                            if (bones[j] == bone && poses[j].Equals(own[b])) found = j;
                    if (found < 0)
                    {
                        found = bones.Count;
                        bones.Add(bone);
                        poses.Add(own[b]);
                        if (m > 0) result.BoneEntriesAdded++;
                    }
                    boneMap[m][b] = found;
                }
            }
            result.Bones = bones.ToArray();
            Matrix4x4[] mergedPoses = poses.ToArray();
            if (result.BoneEntriesAdded > 0)
                result.Notes.Add($"{result.BoneEntriesAdded} bone {(result.BoneEntriesAdded == 1 ? "entry" : "entries")} added after {inputs[0].Name}'s");

            // Material slots: the first input's, then shared by asset or appended.
            var materials = new List<Material>(inputs[0].Materials);
            while (materials.Count < inputs[0].Mesh.subMeshCount) materials.Add(null);
            var slotMap = new int[n][];
            int shared = 0;
            for (int m = 0; m < n; m++)
            {
                slotMap[m] = new int[inputs[m].Mesh.subMeshCount];
                for (int s = 0; s < slotMap[m].Length; s++)
                {
                    if (m == 0) { slotMap[m][s] = s; continue; }
                    Material material = s < inputs[m].Materials.Length ? inputs[m].Materials[s] : null;
                    int found = material != null ? materials.IndexOf(material) : -1;
                    if (found >= 0) shared++;
                    else { found = materials.Count; materials.Add(material); }
                    slotMap[m][s] = found;
                }
            }
            result.Materials = materials.ToArray();
            if (shared > 0) result.Notes.Add($"{shared} material {(shared == 1 ? "slot shares" : "slots share")} a slot with the same material");

            // Shapes: names in order, the union of frame weights per name.
            var shapeNames = new List<string>();
            var shapeWeights = new Dictionary<string, List<float>>(StringComparer.Ordinal);
            foreach (Input input in inputs)
                for (int i = 0; i < input.Mesh.blendShapeCount; i++)
                {
                    string shape = input.Mesh.GetBlendShapeName(i);
                    if (!shapeWeights.TryGetValue(shape, out List<float> weights))
                    {
                        shapeWeights.Add(shape, weights = new List<float>());
                        shapeNames.Add(shape);
                    }
                    for (int f = 0; f < input.Mesh.GetBlendShapeFrameCount(i); f++)
                    {
                        float w = input.Mesh.GetBlendShapeFrameWeight(i, f);
                        bool seen = false;
                        foreach (float x in weights) if (x.Equals(w)) { seen = true; break; }
                        if (!seen) weights.Add(w);
                    }
                }
            foreach (List<float> weights in shapeWeights.Values) weights.Sort();

            // The vertex layout every input is brought to.
            VertexAttributeDescriptor[] layout = UnionLayout(inputs, bones.Count, result.Notes);

            var normalized = new Mesh[n];
            try
            {
                for (int m = 0; m < n; m++)
                    normalized[m] = Normalize(inputs[m], layout, boneMap[m], mergedPoses, shapeNames, shapeWeights, result);
                result.Plan = BuildPlan(inputs, slotMap, materials.Count);
                Mesh joined = TopologyRemap.Apply(normalized, new[] { result.Plan }, withBlendShapes: true)[0];
                joined.name = name;
                result.Mesh = joined;
            }
            finally
            {
                foreach (Mesh mesh in normalized) if (mesh != null) Object.DestroyImmediate(mesh);
            }
            if (result.ResampledShapes.Count > 0)
                result.Notes.Add($"{result.ResampledShapes.Count} {(result.ResampledShapes.Count == 1 ? "shape" : "shapes")} re-sampled at the union of their frame weights ({string.Join(", ", result.ResampledShapes)})");
            return result;
        }

        // ---------------------------------------------------------------- the plan

        static TopologyPlan BuildPlan(IReadOnlyList<Input> inputs, int[][] slotMap, int slots)
        {
            int n = inputs.Count;
            var vertexCounts = new int[n];
            var triangleCounts = new int[n];
            var submeshCounts = new int[n];
            var topology = new TopologyInput[n];
            int vertices = 0, triangles = 0;
            for (int m = 0; m < n; m++)
            {
                topology[m] = TopologyInput.FromMesh(inputs[m].Mesh);
                vertexCounts[m] = topology[m].VertexCount;
                triangleCounts[m] = topology[m].TriangleCount;
                submeshCounts[m] = topology[m].SubmeshCount;
                vertices += vertexCounts[m];
                triangles += triangleCounts[m];
            }
            var vertexSource = new int[vertices];
            var vertexSourceMesh = new int[vertices];
            var offset = new int[n];
            for (int m = 0, at = 0; m < n; m++)
            {
                offset[m] = at;
                for (int v = 0; v < vertexCounts[m]; v++, at++) { vertexSource[at] = v; vertexSourceMesh[at] = m; }
            }
            var corners = new int[3 * triangles];
            var triangleSource = new int[triangles];
            var triangleSourceMesh = new int[triangles];
            var triangleSubmesh = new int[triangles];
            var slotSource = new int[slots];
            var slotSourceMesh = new int[slots];
            var slotNamed = new bool[slots];
            int next = 0;
            for (int r = 0; r < slots; r++)
            {
                if (r < submeshCounts[0]) { slotSource[r] = r; slotSourceMesh[r] = 0; slotNamed[r] = true; }
                for (int m = 0; m < n; m++)
                    for (int s = 0; s < submeshCounts[m]; s++)
                    {
                        if (slotMap[m][s] != r) continue;
                        if (!slotNamed[r]) { slotSource[r] = s; slotSourceMesh[r] = m; slotNamed[r] = true; }
                        int[] own = topology[m].Triangles;
                        for (int t = topology[m].SubmeshTriangleStart[s]; t < topology[m].SubmeshTriangleStart[s + 1]; t++)
                        {
                            corners[3 * next] = offset[m] + own[3 * t];
                            corners[3 * next + 1] = offset[m] + own[3 * t + 1];
                            corners[3 * next + 2] = offset[m] + own[3 * t + 2];
                            triangleSource[next] = t;
                            triangleSourceMesh[next] = m;
                            triangleSubmesh[next] = r;
                            next++;
                        }
                    }
            }
            return new TopologyPlan(vertexCounts, triangleCounts, submeshCounts, vertexSource, vertexSourceMesh,
                corners, triangleSource, triangleSourceMesh, triangleSubmesh, slotSource, slotSourceMesh, null, keepsLooseElements: true);
        }

        // ---------------------------------------------------------------- the layout

        static VertexAttributeDescriptor? Attribute(Mesh mesh, VertexAttribute attribute)
        {
            foreach (VertexAttributeDescriptor a in mesh.GetVertexAttributes()) if (a.attribute == attribute) return a;
            return null;
        }

        static int MostInfluences(Mesh mesh)
        {
            int most = 0;
            foreach (byte count in mesh.GetBonesPerVertex()) if (count > most) most = count;
            return most;
        }

        /// <summary>
        /// One descriptor per attribute any input has, in Unity's attribute order. An attribute every
        /// input that has it stores alike keeps that format; otherwise 32-bit floats with the most
        /// components. Bone indices widen to 16 bits when the merged list passes 256 entries or an
        /// input already uses 16. Each attribute stays in the first input's stream for it, or in the
        /// stream its kind usually shares; stream numbers are then closed up, since Unity cannot reach
        /// a stream after an empty one.
        /// </summary>
        static VertexAttributeDescriptor[] UnionLayout(IReadOnlyList<Input> inputs, int boneCount, List<string> notes)
        {
            var result = new List<VertexAttributeDescriptor>();
            var widened = new List<string>();
            VertexAttributeDescriptor[] first = inputs[0].Mesh.GetVertexAttributes();
            int StreamOf(VertexAttribute attribute)
            {
                foreach (VertexAttributeDescriptor a in first) if (a.attribute == attribute) return a.stream;
                VertexAttribute kin = attribute <= VertexAttribute.Tangent ? VertexAttribute.Position
                    : attribute <= VertexAttribute.TexCoord7 ? VertexAttribute.TexCoord0 : VertexAttribute.BlendWeight;
                foreach (VertexAttributeDescriptor a in first) if (a.attribute == kin) return a.stream;
                int top = 0;
                foreach (VertexAttributeDescriptor a in first) top = Math.Max(top, a.stream);
                return attribute >= VertexAttribute.BlendWeight ? top + 1 : 0;
            }
            foreach (VertexAttribute attribute in (VertexAttribute[])Enum.GetValues(typeof(VertexAttribute)))
            {
                VertexAttributeDescriptor? agreed = null;
                bool any = false, same = true;
                int dimension = 0;
                foreach (Input input in inputs)
                {
                    VertexAttributeDescriptor? own = Attribute(input.Mesh, attribute);
                    if (own == null) continue;
                    dimension = Math.Max(dimension, own.Value.dimension);
                    if (!any) { agreed = own; any = true; }
                    else if (own.Value.format != agreed.Value.format || own.Value.dimension != agreed.Value.dimension) same = false;
                }
                if (!any) continue;
                VertexAttributeFormat format;
                if (attribute == VertexAttribute.BlendIndices)
                {
                    bool wide = boneCount > 256;
                    foreach (Input input in inputs)
                    {
                        VertexAttributeDescriptor? own = Attribute(input.Mesh, attribute);
                        if (own != null && own.Value.format != VertexAttributeFormat.UInt8) wide = true;
                    }
                    format = wide ? VertexAttributeFormat.UInt16 : VertexAttributeFormat.UInt8;
                    if (!same || format != agreed.Value.format) widened.Add("bone indices");
                }
                else if (same) { format = agreed.Value.format; dimension = agreed.Value.dimension; }
                else
                {
                    format = VertexAttributeFormat.Float32;
                    if (attribute == VertexAttribute.Color) dimension = 4;
                    widened.Add(attribute.ToString());
                }
                result.Add(new VertexAttributeDescriptor(attribute, format, dimension, StreamOf(attribute)));
            }
            // Close up the stream numbers.
            var used = new SortedSet<int>();
            foreach (VertexAttributeDescriptor a in result) used.Add(a.stream);
            var renumber = new Dictionary<int, int>();
            foreach (int s in used) renumber[s] = renumber.Count;
            for (int i = 0; i < result.Count; i++)
            {
                VertexAttributeDescriptor a = result[i];
                result[i] = new VertexAttributeDescriptor(a.attribute, a.format, a.dimension, renumber[a.stream]);
            }
            if (widened.Count > 0) notes.Add($"stored wider so every mesh fits: {string.Join(", ", widened)}");
            return result.ToArray();
        }

        static bool SameLayout(VertexAttributeDescriptor[] a, VertexAttributeDescriptor[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (!a[i].Equals(b[i])) return false;
            return true;
        }

        // ---------------------------------------------------------------- one input, brought to the common shape

        static Mesh Normalize(Input input, VertexAttributeDescriptor[] layout, int[] boneMap, Matrix4x4[] poses,
            List<string> shapeNames, Dictionary<string, List<float>> shapeWeights, Result result)
        {
            Mesh source = input.Mesh;
            bool identityBones = true;
            for (int b = 0; b < boneMap.Length; b++) identityBones &= boneMap[b] == b;
            bool rewrite = !SameLayout(source.GetVertexAttributes(), layout) || !identityBones;
            Mesh copy = rewrite ? Rewrite(source, layout, boneMap) : Object.Instantiate(source);
            try
            {
                copy.name = source.name;
                if (poses.Length > 0) copy.bindposes = poses;
                if (rewrite || !SameShapes(source, shapeNames, shapeWeights)) WriteShapes(source, copy, shapeNames, shapeWeights, input.Name, result);
                return copy;
            }
            catch
            {
                Object.DestroyImmediate(copy);
                throw;
            }
        }

        static bool SameShapes(Mesh mesh, List<string> names, Dictionary<string, List<float>> weights)
        {
            if (mesh.blendShapeCount != names.Count) return false;
            for (int i = 0; i < names.Count; i++)
            {
                if (mesh.GetBlendShapeName(i) != names[i]) return false;
                List<float> union = weights[names[i]];
                if (mesh.GetBlendShapeFrameCount(i) != union.Count) return false;
                for (int f = 0; f < union.Count; f++) if (!mesh.GetBlendShapeFrameWeight(i, f).Equals(union[f])) return false;
            }
            return true;
        }

        /// <summary>
        /// Every shape of the union on <paramref name="copy"/>, in order: the input's own frames where its
        /// weights are the union's, evaluated at the union's weights where they are not, zero where the
        /// input has no such shape.
        /// </summary>
        static void WriteShapes(Mesh source, Mesh copy, List<string> names, Dictionary<string, List<float>> weights, string inputName, Result result)
        {
            copy.ClearBlendShapes();
            int count = source.vertexCount;
            var zero = new Vector3[count];
            foreach (string shape in names)
            {
                List<float> union = weights[shape];
                int index = source.GetBlendShapeIndex(shape);
                if (index < 0)
                {
                    foreach (float w in union) copy.AddBlendShapeFrame(shape, w, zero, null, null);
                    continue;
                }
                int frames = source.GetBlendShapeFrameCount(index);
                var own = new float[frames];
                var dv = new Vector3[frames][];
                var dn = new Vector3[frames][];
                var dt = new Vector3[frames][];
                for (int f = 0; f < frames; f++)
                {
                    own[f] = source.GetBlendShapeFrameWeight(index, f);
                    dv[f] = new Vector3[count];
                    dn[f] = new Vector3[count];
                    dt[f] = new Vector3[count];
                    source.GetBlendShapeFrameVertices(index, f, dv[f], dn[f], dt[f]);
                }
                bool resampled = false;
                foreach (float w in union)
                {
                    int exact = Array.FindIndex(own, x => x.Equals(w));
                    if (exact >= 0)
                    {
                        copy.AddBlendShapeFrame(shape, w, dv[exact], dn[exact], dt[exact]);
                        continue;
                    }
                    resampled = true;
                    Evaluate(own, w, out int a, out int b, out float t);
                    copy.AddBlendShapeFrame(shape, w, Blend(dv, a, b, t), Blend(dn, a, b, t), Blend(dt, a, b, t));
                }
                if (resampled && !result.ResampledShapes.Contains(shape)) result.ResampledShapes.Add(shape);
            }
        }

        /// <summary>
        /// Unity's linear rule for a shape at weight <paramref name="w"/> with frames at <paramref name="weights"/>
        /// (ascending): below the first frame, from zero to it; between two frames, between them; beyond the
        /// last, on from the last two (one frame: scaled). The delta is frame a × (1 − t) + frame b × t, with
        /// a = −1 meaning zero.
        /// </summary>
        internal static void Evaluate(float[] weights, float w, out int a, out int b, out float t)
        {
            int n = weights.Length;
            if (n == 1 || w <= weights[0])
            {
                a = -1; b = 0;
                t = weights[0] != 0f ? w / weights[0] : 0f;
                return;
            }
            int k = 0;
            while (k < n - 2 && w > weights[k + 1]) k++;
            a = k; b = k + 1;
            t = (w - weights[a]) / (weights[b] - weights[a]);
        }

        static Vector3[] Blend(Vector3[][] frames, int a, int b, float t)
        {
            Vector3[] fb = frames[b];
            var result = new Vector3[fb.Length];
            if (a < 0) { for (int i = 0; i < result.Length; i++) result[i] = fb[i] * t; return result; }
            Vector3[] fa = frames[a];
            float s = 1f - t;
            for (int i = 0; i < result.Length; i++) result[i] = fa[i] * s + fb[i] * t;
            return result;
        }

        /// <summary>
        /// A copy of <paramref name="source"/> in <paramref name="layout"/>: each attribute's bytes copied
        /// where the format is the same, read as numbers and written as floats where it widens, a default
        /// where the source has none; bone indices renumbered by <paramref name="boneMap"/>. Triangles and
        /// slots as they are. No shapes and no bind poses: the caller sets them.
        /// </summary>
        static Mesh Rewrite(Mesh source, VertexAttributeDescriptor[] layout, int[] boneMap)
        {
            int count = source.vertexCount;
            VertexAttributeDescriptor[] own = source.GetVertexAttributes();
            using (Mesh.MeshDataArray read = Mesh.AcquireReadOnlyMeshData(source))
            {
                Mesh.MeshData input = read[0];
                Mesh.MeshDataArray writeArray = Mesh.AllocateWritableMeshData(1);
                Mesh.MeshData output = writeArray[0];
                var copy = new Mesh { name = source.name };
                bool applied = false;
                try
                {
                    output.SetVertexBufferParams(count, layout);
                    int streams = 0;
                    foreach (VertexAttributeDescriptor a in layout) streams = Math.Max(streams, a.stream + 1);
                    var outStreams = new NativeArray<byte>[streams];
                    var outStrides = new int[streams];
                    for (int s = 0; s < streams; s++) { outStreams[s] = output.GetVertexData<byte>(s); outStrides[s] = output.GetVertexBufferStride(s); }
                    foreach (VertexAttributeDescriptor target in layout)
                    {
                        int outOffset = output.GetVertexAttributeOffset(target.attribute);
                        NativeArray<byte> outBytes = outStreams[target.stream];
                        int outStride = outStrides[target.stream];
                        VertexAttributeDescriptor? from = null;
                        foreach (VertexAttributeDescriptor a in own) if (a.attribute == target.attribute) from = a;
                        int size = FormatSize(target.format) * target.dimension;
                        var values = new float[4];
                        if (from == null)
                        {
                            // The input lacks it: zero, a colour white, a first bone weight of one.
                            for (int c = 0; c < 4; c++)
                                values[c] = target.attribute == VertexAttribute.Color ? 1f : target.attribute == VertexAttribute.BlendWeight && c == 0 ? 1f : 0f;
                            for (int v = 0; v < count; v++) Encode(values, target, outBytes, v * outStride + outOffset);
                            continue;
                        }
                        VertexAttributeDescriptor f = from.Value;
                        NativeArray<byte> inBytes = input.GetVertexData<byte>(f.stream);
                        int inStride = input.GetVertexBufferStride(f.stream), inOffset = input.GetVertexAttributeOffset(f.attribute);
                        bool same = f.format == target.format && f.dimension == target.dimension;
                        for (int v = 0; v < count; v++)
                        {
                            int src = v * inStride + inOffset, dst = v * outStride + outOffset;
                            if (target.attribute == VertexAttribute.BlendIndices)
                            {
                                for (int c = 0; c < 4; c++) values[c] = 0f;
                                Decode(inBytes, src, f, values);
                                for (int c = 0; c < f.dimension; c++)
                                {
                                    int bone = (int)values[c];
                                    values[c] = bone < boneMap.Length ? boneMap[bone] : bone;
                                }
                                Encode(values, target, outBytes, dst);
                            }
                            else if (same)
                            {
                                for (int i = 0; i < size; i++) outBytes[dst + i] = inBytes[src + i];
                            }
                            else
                            {
                                for (int c = 0; c < 4; c++) values[c] = target.attribute == VertexAttribute.Color && c == 3 ? 1f : 0f;
                                Decode(inBytes, src, f, values);
                                Encode(values, target, outBytes, dst);
                            }
                        }
                    }

                    // Triangles and slots as they are: 32-bit, base vertex applied.
                    int submeshes = source.subMeshCount;
                    long total = 0;
                    for (int s = 0; s < submeshes; s++) total += source.GetIndexCount(s);
                    output.SetIndexBufferParams((int)total, IndexFormat.UInt32);
                    NativeArray<uint> indices = output.GetIndexData<uint>();
                    var descriptors = new SubMeshDescriptor[submeshes];
                    int at = 0;
                    for (int s = 0; s < submeshes; s++)
                    {
                        int[] run = source.GetIndices(s);
                        descriptors[s] = new SubMeshDescriptor(at, run.Length, MeshTopology.Triangles);
                        for (int i = 0; i < run.Length; i++) indices[at + i] = (uint)run[i];
                        at += run.Length;
                    }
                    output.subMeshCount = submeshes;
                    // An intermediate: Unity may derive its bounds; the joined mesh's come from TopologyRemap.
                    const MeshUpdateFlags quiet = MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontNotifyMeshUsers;
                    for (int s = 0; s < submeshes; s++) output.SetSubMesh(s, descriptors[s], quiet);
                    Mesh.ApplyAndDisposeWritableMeshData(writeArray, copy, quiet);
                    applied = true;
                    copy.bounds = source.bounds;
                    return copy;
                }
                catch
                {
                    if (!applied) writeArray.Dispose();
                    Object.DestroyImmediate(copy);
                    throw;
                }
            }
        }

        static int FormatSize(VertexAttributeFormat format)
        {
            switch (format)
            {
                case VertexAttributeFormat.Float32:
                case VertexAttributeFormat.UInt32:
                case VertexAttributeFormat.SInt32: return 4;
                case VertexAttributeFormat.Float16:
                case VertexAttributeFormat.UNorm16:
                case VertexAttributeFormat.SNorm16:
                case VertexAttributeFormat.UInt16:
                case VertexAttributeFormat.SInt16: return 2;
                default: return 1;
            }
        }

        /// <summary>The components of one attribute value as numbers, as Unity reads each format.</summary>
        static void Decode(NativeArray<byte> bytes, int at, VertexAttributeDescriptor d, float[] values)
        {
            int size = FormatSize(d.format);
            for (int c = 0; c < d.dimension && c < 4; c++)
            {
                int p = at + c * size;
                switch (d.format)
                {
                    case VertexAttributeFormat.Float32: values[c] = BitConverter.Int32BitsToSingle(bytes[p] | bytes[p + 1] << 8 | bytes[p + 2] << 16 | bytes[p + 3] << 24); break;
                    case VertexAttributeFormat.Float16: values[c] = Mathf.HalfToFloat((ushort)(bytes[p] | bytes[p + 1] << 8)); break;
                    case VertexAttributeFormat.UNorm8: values[c] = bytes[p] / 255f; break;
                    case VertexAttributeFormat.SNorm8: values[c] = Math.Max((sbyte)bytes[p] / 127f, -1f); break;
                    case VertexAttributeFormat.UNorm16: values[c] = (ushort)(bytes[p] | bytes[p + 1] << 8) / 65535f; break;
                    case VertexAttributeFormat.SNorm16: values[c] = Math.Max((short)(bytes[p] | bytes[p + 1] << 8) / 32767f, -1f); break;
                    case VertexAttributeFormat.UInt8: values[c] = bytes[p]; break;
                    case VertexAttributeFormat.SInt8: values[c] = (sbyte)bytes[p]; break;
                    case VertexAttributeFormat.UInt16: values[c] = (ushort)(bytes[p] | bytes[p + 1] << 8); break;
                    case VertexAttributeFormat.SInt16: values[c] = (short)(bytes[p] | bytes[p + 1] << 8); break;
                    case VertexAttributeFormat.UInt32: values[c] = (uint)(bytes[p] | bytes[p + 1] << 8 | bytes[p + 2] << 16 | bytes[p + 3] << 24); break;
                    case VertexAttributeFormat.SInt32: values[c] = bytes[p] | bytes[p + 1] << 8 | bytes[p + 2] << 16 | bytes[p + 3] << 24; break;
                }
            }
        }

        /// <summary>One attribute value written in the target's format: floats, or (bone indices) whole numbers.</summary>
        static void Encode(float[] values, VertexAttributeDescriptor d, NativeArray<byte> bytes, int at)
        {
            int size = FormatSize(d.format);
            for (int c = 0; c < d.dimension; c++)
            {
                float value = c < 4 ? values[c] : 0f;
                int p = at + c * size;
                switch (d.format)
                {
                    case VertexAttributeFormat.Float32:
                        int bits = BitConverter.SingleToInt32Bits(value);
                        bytes[p] = (byte)bits; bytes[p + 1] = (byte)(bits >> 8); bytes[p + 2] = (byte)(bits >> 16); bytes[p + 3] = (byte)(bits >> 24);
                        break;
                    case VertexAttributeFormat.Float16:
                        ushort half = Mathf.FloatToHalf(value);
                        bytes[p] = (byte)half; bytes[p + 1] = (byte)(half >> 8);
                        break;
                    case VertexAttributeFormat.UInt8: bytes[p] = (byte)value; break;
                    case VertexAttributeFormat.UInt16:
                        ushort whole = (ushort)value;
                        bytes[p] = (byte)whole; bytes[p + 1] = (byte)(whole >> 8);
                        break;
                    case VertexAttributeFormat.UNorm8: bytes[p] = (byte)Mathf.RoundToInt(Mathf.Clamp01(value) * 255f); break;
                    case VertexAttributeFormat.UNorm16:
                        ushort unorm = (ushort)Mathf.RoundToInt(Mathf.Clamp01(value) * 65535f);
                        bytes[p] = (byte)unorm; bytes[p + 1] = (byte)(unorm >> 8);
                        break;
                    case VertexAttributeFormat.SNorm8: bytes[p] = (byte)(sbyte)Mathf.RoundToInt(Mathf.Clamp(value, -1f, 1f) * 127f); break;
                    case VertexAttributeFormat.SNorm16:
                        short snorm = (short)Mathf.RoundToInt(Mathf.Clamp(value, -1f, 1f) * 32767f);
                        bytes[p] = (byte)snorm; bytes[p + 1] = (byte)(snorm >> 8);
                        break;
                    default:
                        throw new NotSupportedException($"Writing {d.attribute} as {d.format} is not built: a join widens to 32-bit floats.");
                }
            }
        }
    }
}
