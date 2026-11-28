using System;
using System.Collections.Generic;
using System.Diagnostics;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BaviGeometry.Common
{
    /// <summary>
    /// BUILDS THE MESHES A TOPOLOGY PLAN DESCRIBES, BYTE-EXACT (Docs/24, rules 1 and 4). Every value an
    /// output vertex has is its source vertex's, copied as raw bytes or as the floats Unity hands
    /// out: nothing is decoded, converted or computed again.
    ///
    /// | Data | How it is copied | Exact? |
    /// |---|---|---|
    /// | Vertex streams (positions, normals, tangents, colours, every UV set, any format) | The source layout (<c>GetVertexAttributes</c>) is the output's; each stream's bytes are gathered vertex by vertex, in runs, through <c>AcquireReadOnlyMeshData</c> and <c>AllocateWritableMeshData</c> | Bit for bit, formats kept |
    /// | Skin | <c>GetBonesPerVertex</c> and <c>GetAllBoneWeights</c>: each output vertex gets its source vertex's whole <see cref="BoneWeight1"/> block, every influence. Written so Unity does not renormalise it (<c>SkinWrite</c> below): the source's skin stream as bytes when that stream holds the whole skin (Unity's one-, two- or four-bone store, in any weight format), otherwise <c>SetBoneWeights</c> | Read back after every Apply and compared as bits; a difference stops it. Bit for bit, also after ten operations in a row (tested), with one exception Unity imposes: a piece of a mesh with five or more influences whose own vertices all have four or fewer is renormalised by Unity (at most 4 ulps, bones unchanged, logged) |
    /// | Bind poses | The array as it is: a bone is never pruned, so no bone index changes | Bit for bit |
    /// | Blend shapes | Every frame of every shape, in order: names, weights, delta vertices, normals and tangents, gathered. One read of a source frame feeds every output (Separate) | Bit for bit. A frame whose delta normals (or tangents) are all +0 gets none, as Unity reads either back as zeros. Unity drops a vertex whose three deltas are all 1e-5 or shorter, but its FBX importer drops the same ones, so a source frame never holds one (tested) |
    /// | Submeshes | In the plan's order, all triangles (<see cref="MeshTopology.Triangles"/>), base vertex 0 | Corner order kept |
    /// | Index format | 32-bit when the output passes 65,535 vertices or a source already has 32-bit; never narrowed | — |
    /// | Bounds | Mesh bounds from the source positions of the output's vertices, by Unity's own formula (centre (max + min) / 2, extents (max - min) / 2); submesh bounds as <c>SetSubMesh</c> computes them | Derived data, from positions only; bit for bit the bounds Unity derives from positions (tested) |
    /// | UV distribution metrics | Unity's own rebuild of the UV0 and UV1 metrics on the output (<c>RebuildUvMetrics</c>): they have no setter, so they cannot be copied, and a new mesh has 1 | Derived data, from positions and UVs; what Unity's importer stores (tested) |
    ///
    /// Normals and tangents are never computed here, and nothing on this path calls Unity's
    /// normal, tangent or bounds rebuilding (a source scan pins it; the UV metrics above are the
    /// one rebuild it allows, by name). At a new rim the normals keep the contribution of the faces
    /// that went: that is what "preserved" means.
    ///
    /// Several sources (Join) must share one vertex layout, one bind-pose array and one list of
    /// shapes with the same frame weights; anything else is refused here until Join's own merge is
    /// built (Docs/24, phase 5). Each source must be readable and have the counts its plan names.
    ///
    /// One layout is refused: an empty vertex stream below a used one (streams 0 and 2, say). Unity
    /// 2022.3's <c>MeshData.GetVertexData</c> then counts only the used streams and will not hand out
    /// the last one, so its bytes cannot be read or written (measured). Unity's own writers never
    /// leave such a gap; a tool that removes every attribute of a middle stream can.
    ///
    /// The outputs are new, readable, in-memory meshes named after the first source. A failure
    /// destroys whatever was made and leaves the sources as they were.
    ///
    /// WHAT THE SHAPES COST. Unity's <c>AddBlendShapeFrame</c> slows down with every frame already on
    /// the mesh. Measured at 80,456 vertices, 103 frames (TopologyRemapBenchmarks, release code):
    /// frames that move 20% of the vertices took 0.68 s to add, the first ten 1.7 ms each and the
    /// last ten 11 ms each; frames that move 3% took 0.16 s. Reading a frame takes under 0.1 ms, and
    /// everything else here about 27 ms, half of it Unity's UV metric rebuild (14 ms a mesh). So
    /// <see cref="Apply(IReadOnlyList{Mesh}, IReadOnlyList{TopologyPlan}, bool)"/> can leave the shapes
    /// out, for a caller that keeps them lazy: a frame of the output is then the source's frame,
    /// read and gathered through the plan (<see cref="TopologyGather.Vertices{T}(T[], TopologyPlan)"/>).
    /// </summary>
    public static class TopologyRemap
    {
        /// <summary>The mesh <paramref name="plan"/> describes over one source.</summary>
        public static Mesh Apply(Mesh source, TopologyPlan plan) => Apply(new[] { source }, new[] { plan })[0];

        /// <summary>The mesh <paramref name="plan"/> describes over <paramref name="sources"/>.</summary>
        public static Mesh Apply(IReadOnlyList<Mesh> sources, TopologyPlan plan) => Apply(sources, new[] { plan })[0];

        /// <summary>One mesh per plan, every plan over the same <paramref name="sources"/>; each source frame is read once for all of them.</summary>
        public static Mesh[] Apply(IReadOnlyList<Mesh> sources, IReadOnlyList<TopologyPlan> plans) => ApplyTimed(sources, plans, true, out _);

        /// <summary>
        /// As <see cref="Apply(IReadOnlyList{Mesh}, IReadOnlyList{TopologyPlan})"/>; with
        /// <paramref name="withBlendShapes"/> false the outputs get no shapes, and everything else
        /// exactly as always (the class summary says why a caller would want that).
        /// </summary>
        public static Mesh[] Apply(IReadOnlyList<Mesh> sources, IReadOnlyList<TopologyPlan> plans, bool withBlendShapes) =>
            ApplyTimed(sources, plans, withBlendShapes, out _);

        /// <summary>
        /// <see cref="Apply(IReadOnlyList{Mesh}, IReadOnlyList{TopologyPlan}, bool)"/> with the time of each part in
        /// <paramref name="milliseconds"/>: [0] vertex streams, indices and submeshes, [1] the input
        /// checks and the skin (gathered, written, read back), [2] blend shapes, [3] bounds, UV
        /// metrics and the format check. For the benchmarks.
        /// </summary>
        internal static Mesh[] ApplyTimed(IReadOnlyList<Mesh> sources, IReadOnlyList<TopologyPlan> plans, bool withBlendShapes, out double[] milliseconds)
        {
            milliseconds = new double[4];
            var watch = Stopwatch.StartNew();
            CheckInputs(sources, plans);
            Mesh first = sources[0];
            VertexAttributeDescriptor[] layout = first.GetVertexAttributes();
            var meshList = new List<Mesh>(sources);

            var outputs = new Mesh[plans.Count];
            var skins = new OutputSkin[plans.Count];
            bool done = false;
            try
            {
                using (Mesh.MeshDataArray read = Mesh.AcquireReadOnlyMeshData(meshList))
                {
                    SourceSkin skin = SourceSkin.Read(sources, layout);
                    for (int p = 0; p < plans.Count; p++) skins[p] = skin.Gather(plans[p]);
                    milliseconds[1] = Lap(watch);

                    WriteStreamsAndIndices(sources, plans, layout, read, outputs);
                    milliseconds[0] = Lap(watch);

                    for (int p = 0; p < plans.Count; p++) outputs[p].bindposes = first.bindposes;
                    WriteSkin(outputs, skins);
                    milliseconds[1] += Lap(watch);

                    if (withBlendShapes) CopyBlendShapes(sources, plans, outputs);
                    milliseconds[2] = Lap(watch);

                    SetBounds(sources, plans, read, outputs);
                }
                for (int p = 0; p < plans.Count; p++)
                {
                    outputs[p].vertexBufferTarget = first.vertexBufferTarget;
                    outputs[p].indexBufferTarget = first.indexBufferTarget;
                    RebuildUvMetrics(outputs[p]);
                    CheckOutput(first, layout, plans[p], outputs[p], withBlendShapes ? first.blendShapeCount : 0, skins[p].Write == SkinWrite.SourceChannels);
                }
                milliseconds[3] = Lap(watch);
                done = true;
                return outputs;
            }
            finally
            {
                if (!done)
                    foreach (Mesh mesh in outputs)
                        if (mesh != null) Object.DestroyImmediate(mesh);
            }
        }

        static bool IsSkinAttribute(VertexAttribute attribute) =>
            attribute == VertexAttribute.BlendWeight || attribute == VertexAttribute.BlendIndices;

        static double Lap(Stopwatch watch)
        {
            double ms = watch.Elapsed.TotalMilliseconds;
            watch.Restart();
            return ms;
        }

        static void CheckInputs(IReadOnlyList<Mesh> sources, IReadOnlyList<TopologyPlan> plans)
        {
            if (sources == null) throw new ArgumentNullException(nameof(sources));
            if (plans == null) throw new ArgumentNullException(nameof(plans));
            if (sources.Count < 1) throw new ArgumentException("No source mesh.", nameof(sources));
            if (plans.Count < 1) throw new ArgumentException("No plan.", nameof(plans));
            for (int m = 0; m < sources.Count; m++)
            {
                Mesh mesh = sources[m];
                if (mesh == null) throw new ArgumentNullException(nameof(sources), $"Source mesh {m} is missing.");
                if (!mesh.isReadable) throw new ArgumentException($"\"{mesh.name}\" is not readable (Read/Write is off).", nameof(sources));
                for (int s = 0; s < mesh.subMeshCount; s++)
                    if (mesh.GetTopology(s) != MeshTopology.Triangles)
                        throw new ArgumentException($"\"{mesh.name}\" submesh {s} is {mesh.GetTopology(s)}, not triangles.", nameof(sources));
                int streams = 0;
                foreach (VertexAttributeDescriptor a in mesh.GetVertexAttributes()) streams = Math.Max(streams, a.stream + 1);
                for (int s = 0; s < streams; s++)
                    if (mesh.GetVertexBufferStride(s) == 0)
                        throw new NotSupportedException(
                            $"\"{mesh.name}\" leaves vertex stream {s} empty below stream {streams - 1}. Unity's MeshData cannot reach a stream after such a gap, " +
                            "so this mesh cannot be copied byte for byte; nothing was changed.");
            }
            foreach (TopologyPlan plan in plans)
            {
                if (plan == null) throw new ArgumentNullException(nameof(plans), "A plan is missing.");
                if (plan.SourceCount != sources.Count) throw new ArgumentException($"A plan over {plan.SourceCount} meshes was given {sources.Count}.", nameof(plans));
                for (int m = 0; m < sources.Count; m++)
                {
                    Mesh mesh = sources[m];
                    long indices = 0;
                    for (int s = 0; s < mesh.subMeshCount; s++) indices += mesh.GetIndexCount(s);
                    if (mesh.vertexCount != plan.SourceVertexCounts[m] || indices != 3L * plan.SourceTriangleCounts[m] || mesh.subMeshCount != plan.SourceSubmeshCounts[m])
                        throw new ArgumentException(
                            $"\"{mesh.name}\" has {mesh.vertexCount} vertices, {indices / 3} triangles and {mesh.subMeshCount} submeshes; the plan was made for " +
                            $"{plan.SourceVertexCounts[m]}, {plan.SourceTriangleCounts[m]} and {plan.SourceSubmeshCounts[m]}.", nameof(plans));
                }
            }

            // Several sources: one layout, one bind-pose array, one shape list. Join's merge is not built yet.
            Mesh first = sources[0];
            VertexAttributeDescriptor[] layout = first.GetVertexAttributes();
            Matrix4x4[] bindposes = first.bindposes;
            bool skinned = first.GetBonesPerVertex().Length > 0;
            for (int m = 1; m < sources.Count; m++)
            {
                Mesh mesh = sources[m];
                VertexAttributeDescriptor[] other = mesh.GetVertexAttributes();
                bool same = other.Length == layout.Length;
                for (int a = 0; same && a < layout.Length; a++) same = other[a].Equals(layout[a]);
                if (!same) throw new NotSupportedException($"\"{mesh.name}\" has another vertex layout than \"{first.name}\", so the two cannot be combined here.");
                Matrix4x4[] poses = mesh.bindposes;
                same = poses.Length == bindposes.Length;
                for (int b = 0; same && b < poses.Length; b++) same = poses[b] == bindposes[b] && poses[b].Equals(bindposes[b]);
                if (!same) throw new NotSupportedException($"\"{mesh.name}\" has other bind poses than \"{first.name}\", so the two cannot be combined here.");
                if ((mesh.GetBonesPerVertex().Length > 0) != skinned) throw new NotSupportedException($"\"{mesh.name}\" and \"{first.name}\" are not both skinned.");
                same = mesh.blendShapeCount == first.blendShapeCount;
                for (int i = 0; same && i < first.blendShapeCount; i++)
                {
                    same = mesh.GetBlendShapeName(i) == first.GetBlendShapeName(i) && mesh.GetBlendShapeFrameCount(i) == first.GetBlendShapeFrameCount(i);
                    for (int f = 0; same && f < first.GetBlendShapeFrameCount(i); f++)
                        same = mesh.GetBlendShapeFrameWeight(i, f).Equals(first.GetBlendShapeFrameWeight(i, f));
                }
                if (!same) throw new NotSupportedException($"\"{mesh.name}\" has other shapes than \"{first.name}\", so the two cannot be combined here.");
            }
        }

        static void WriteStreamsAndIndices(IReadOnlyList<Mesh> sources, IReadOnlyList<TopologyPlan> plans,
            VertexAttributeDescriptor[] layout, Mesh.MeshDataArray read, Mesh[] outputs)
        {
            Mesh first = sources[0];
            int streams = 0;
            foreach (VertexAttributeDescriptor a in layout) streams = Math.Max(streams, a.stream + 1);
            bool sourceWide = false;
            foreach (Mesh mesh in sources) sourceWide |= mesh.indexFormat == IndexFormat.UInt32;

            Mesh.MeshDataArray write = Mesh.AllocateWritableMeshData(plans.Count);
            bool applied = false;
            try
            {
                for (int p = 0; p < plans.Count; p++)
                {
                    TopologyPlan plan = plans[p];
                    Mesh.MeshData data = write[p];
                    data.SetVertexBufferParams(plan.VertexCount, layout);
                    for (int s = 0; s < streams; s++)
                    {
                        int stride = first.GetVertexBufferStride(s);
                        if (stride == 0) continue;
                        int outStride = data.GetVertexBufferStride(s);
                        if (outStride != stride)
                            throw new InvalidOperationException($"Stream {s} of the output is {outStride} bytes a vertex; the source's is {stride}. The layout was not kept.");
                        NativeArray<byte> target = data.GetVertexData<byte>(s);
                        var from = new NativeArray<byte>[sources.Count];
                        for (int m = 0; m < sources.Count; m++) from[m] = read[m].GetVertexData<byte>(s);
                        GatherRecords(plan, from, target, stride);
                    }

                    IndexFormat format = plan.NeedsUInt32Indices || sourceWide ? IndexFormat.UInt32 : IndexFormat.UInt16;
                    data.SetIndexBufferParams(plan.Triangles.Length, format);
                    if (format == IndexFormat.UInt32) data.GetIndexData<int>().CopyFrom(plan.Triangles);
                    else
                    {
                        var narrow = new ushort[plan.Triangles.Length];
                        for (int i = 0; i < narrow.Length; i++) narrow[i] = (ushort)plan.Triangles[i];
                        data.GetIndexData<ushort>().CopyFrom(narrow);
                    }
                    data.subMeshCount = plan.SubmeshCount;
                    for (int s = 0; s < plan.SubmeshCount; s++)
                        data.SetSubMesh(s, new SubMeshDescriptor(3 * plan.SubmeshTriangleStart(s), 3 * plan.SubmeshTriangleCount(s), MeshTopology.Triangles));
                }
                for (int p = 0; p < plans.Count; p++) outputs[p] = new Mesh { name = first.name };
                Mesh.ApplyAndDisposeWritableMeshData(write, outputs);
                applied = true;
            }
            finally
            {
                if (!applied) write.Dispose();
            }
        }

        /// <summary>Copy each output vertex's record of <paramref name="stride"/> bytes from its source vertex, a run of consecutive source vertices at a time.</summary>
        static void GatherRecords(TopologyPlan plan, NativeArray<byte>[] from, NativeArray<byte> target, int stride)
        {
            int[] source = plan.VertexSource;
            int count = source.Length;
            int i = 0;
            while (i < count)
            {
                int m = plan.SourceMeshOfVertex(i), start = source[i], run = 1;
                while (i + run < count && source[i + run] == start + run && plan.SourceMeshOfVertex(i + run) == m) run++;
                NativeArray<byte>.Copy(from[m], start * stride, target, i * stride, run * stride);
                i += run;
            }
        }

        // ---------------------------------------------------------------- skin

        /// <summary>
        /// HOW AN OUTPUT'S SKIN IS WRITTEN. Unity keeps a skin in one of two stores (measured, Unity
        /// 2022.3.22; <c>Mesh.skinWeightBufferLayout</c> says which): with at most four influences on
        /// every vertex, the skin's own vertex stream alone (OneBone, TwoBones, FourBones), which
        /// <c>SetBoneWeights</c> fills with Float32 weights and renormalises, so each set moves some
        /// weights by an ulp and the drift grows with every operation; with five or more (Unlimited),
        /// 16-bit blocks beside a four-influence view in the stream, which re-read exactly once they
        /// have been stored.
        ///
        /// | Mode | When | How | Exact? |
        /// |---|---|---|---|
        /// | <c>None</c> | A static source | Nothing | — |
        /// | <c>SourceChannels</c> | The source's skin stream holds its whole skin: no source is in the Unlimited store. Any weight format (Float32 from <c>SetBoneWeights</c>, UNorm16 or UNorm8 from a tool that wrote the stream itself), or none (one bone); a vertex whose weights are all zero too, which <c>SetBoneWeights</c> would refuse | Its bytes are gathered with the other streams; <c>SetBoneWeights</c> is not called | Bit for bit: the same bytes, read the same way |
        /// | <c>Blocks</c> | A source in the Unlimited store | <c>SetBoneWeights</c> with the gathered blocks | Bit for bit while the output keeps a vertex with five or more. An output whose vertices all have four or fewer (a piece without the dense vertices) lands in the four-influence store, and Unity renormalises its weights there: the check below allows that alone, by at most 4 ulps, and logs how many moved. Copying the stream's view instead was measured too: it differs from the blocks as well |
        ///
        /// After writing, every output's blocks are read back and compared with the gathered ones; any
        /// other difference stops the operation (Docs/24, "a remap mistake must stop").
        /// </summary>
        enum SkinWrite : byte { None, SourceChannels, Blocks }

        /// <summary>The sources' skin blocks, read once.</summary>
        sealed class SourceSkin
        {
            NativeArray<byte>[] _perVertex;
            NativeArray<BoneWeight1>[] _weights;
            int[][] _start;
            bool _skinned, _channelsHoldIt;

            public static SourceSkin Read(IReadOnlyList<Mesh> sources, VertexAttributeDescriptor[] layout)
            {
                var skin = new SourceSkin
                {
                    _perVertex = new NativeArray<byte>[sources.Count],
                    _weights = new NativeArray<BoneWeight1>[sources.Count],
                    _start = new int[sources.Count][],
                };
                int most = 0;
                bool unlimited = false;
                for (int m = 0; m < sources.Count; m++)
                {
                    unlimited |= sources[m].skinWeightBufferLayout == SkinWeights.Unlimited;
                    NativeArray<byte> perVertex = sources[m].GetBonesPerVertex();
                    NativeArray<BoneWeight1> weights = sources[m].GetAllBoneWeights();
                    if (perVertex.Length == 0) return skin;
                    var offsets = new int[perVertex.Length + 1];
                    for (int v = 0; v < perVertex.Length; v++)
                    {
                        offsets[v + 1] = offsets[v] + perVertex[v];
                        most = Math.Max(most, perVertex[v]);
                    }
                    if (offsets[perVertex.Length] != weights.Length)
                        throw new InvalidOperationException($"\"{sources[m].name}\" has {weights.Length} bone weights for {offsets[perVertex.Length]} influences.");
                    skin._perVertex[m] = perVertex;
                    skin._weights[m] = weights;
                    skin._start[m] = offsets;
                }
                skin._skinned = true;
                bool indices = false;
                foreach (VertexAttributeDescriptor a in layout)
                    if (a.attribute == VertexAttribute.BlendIndices) indices = true;
                // Not the weight format: a four-influence stream in UNorm16 or UNorm8 holds the whole
                // skin as well, and SetBoneWeights would turn it into renormalised Float32.
                skin._channelsHoldIt = !unlimited && most <= 4 && indices;
                return skin;
            }

            /// <summary>The blocks of <paramref name="plan"/>'s vertices, and how they are written.</summary>
            public OutputSkin Gather(TopologyPlan plan)
            {
                if (!_skinned) return new OutputSkin { Write = SkinWrite.None };
                int[] source = plan.VertexSource;
                int count = source.Length, most = 0;
                long total = 0;
                for (int i = 0; i < count; i++)
                {
                    int n = _perVertex[plan.SourceMeshOfVertex(i)][source[i]];
                    total += n;
                    most = Math.Max(most, n);
                }
                var perVertex = new byte[count];
                var weights = new BoneWeight1[total];
                int at = 0, j = 0;
                while (j < count)
                {
                    int m = plan.SourceMeshOfVertex(j), first = source[j], run = 1;
                    while (j + run < count && source[j + run] == first + run && plan.SourceMeshOfVertex(j + run) == m) run++;
                    NativeArray<byte>.Copy(_perVertex[m], first, perVertex, j, run);
                    int length = _start[m][first + run] - _start[m][first];
                    NativeArray<BoneWeight1>.Copy(_weights[m], _start[m][first], weights, at, length);
                    at += length;
                    j += run;
                }
                SkinWrite write = _channelsHoldIt ? SkinWrite.SourceChannels : SkinWrite.Blocks;
                return new OutputSkin { Write = write, PerVertex = perVertex, Weights = weights, MostInfluences = most };
            }
        }

        /// <summary>One output's gathered blocks and how they are written.</summary>
        sealed class OutputSkin
        {
            public SkinWrite Write;
            public byte[] PerVertex;
            public BoneWeight1[] Weights;
            public int MostInfluences;
        }

        /// <summary><c>SetBoneWeights</c> where the blocks need it; then every output's blocks are read back and compared with the gathered ones.</summary>
        static void WriteSkin(Mesh[] outputs, OutputSkin[] skins)
        {
            for (int p = 0; p < outputs.Length; p++)
            {
                OutputSkin skin = skins[p];
                if (skin.Write == SkinWrite.Blocks)
                {
                    var perVertex = new NativeArray<byte>(skin.PerVertex, Allocator.Temp);
                    var weights = new NativeArray<BoneWeight1>(skin.Weights, Allocator.Temp);
                    try { outputs[p].SetBoneWeights(perVertex, weights); }
                    finally
                    {
                        perVertex.Dispose();
                        weights.Dispose();
                    }
                }
                CheckSkin(outputs[p], skin);
            }
        }

        /// <summary>
        /// The output's blocks against the gathered ones: counts, bone indices and weights as bits.
        /// The one allowed difference: <c>Blocks</c> into the four-influence store, where Unity
        /// renormalises; there a weight may move by at most 4 ulps, and the number moved is logged.
        /// </summary>
        static void CheckSkin(Mesh output, OutputSkin skin)
        {
            NativeArray<byte> perVertex = output.GetBonesPerVertex();
            if (skin.Write == SkinWrite.None)
            {
                if (perVertex.Length != 0) throw new InvalidOperationException("The output of a static source came out skinned.");
                return;
            }
            NativeArray<BoneWeight1> weights = output.GetAllBoneWeights();
            if (perVertex.Length != skin.PerVertex.Length || weights.Length != skin.Weights.Length)
                throw new InvalidOperationException($"The output's skin has {weights.Length} influences over {perVertex.Length} vertices; {skin.Weights.Length} over {skin.PerVertex.Length} were written ({skin.Write}).");
            for (int v = 0; v < perVertex.Length; v++)
                if (perVertex[v] != skin.PerVertex[v])
                    throw new InvalidOperationException($"Vertex {v} came out with {perVertex[v]} influences; it has {skin.PerVertex[v]} ({skin.Write}).");
            bool renormalised = skin.Write == SkinWrite.Blocks && skin.MostInfluences <= 4;
            int moved = 0;
            long most = 0;
            for (int i = 0; i < weights.Length; i++)
            {
                BoneWeight1 a = weights[i], b = skin.Weights[i];
                // In long: two ints of opposite sign can differ by more than an int holds.
                long ulps = Math.Abs((long)BitConverter.SingleToInt32Bits(a.weight) - BitConverter.SingleToInt32Bits(b.weight));
                if (a.boneIndex == b.boneIndex && ulps == 0) continue;
                if (a.boneIndex != b.boneIndex || !renormalised || ulps > 4 || (a.weight < 0f) != (b.weight < 0f))
                    throw new InvalidOperationException($"Influence {i} came out as bone {a.boneIndex} at {a.weight:R}; it is bone {b.boneIndex} at {b.weight:R} ({skin.Write}). Unity did not keep the skin.");
                moved++;
                most = Math.Max(most, ulps);
            }
            if (moved > 0)
                UnityEngine.Debug.Log($"[Bavi-Geometry] Topology: every vertex of \"{output.name}\" has four influences or fewer, so Unity keeps its skin in its four-influence store and renormalized " +
                                      $"{moved:N0} of {weights.Length:N0} weights there (by at most {most} ulp). The bone of every influence is unchanged.");
        }

        static void CopyBlendShapes(IReadOnlyList<Mesh> sources, IReadOnlyList<TopologyPlan> plans, Mesh[] outputs)
        {
            Mesh first = sources[0];
            int shapes = first.blendShapeCount;
            if (shapes == 0) return;
            int sourceCount = sources.Count;
            var dv = new Vector3[sourceCount][];
            var dn = new Vector3[sourceCount][];
            var dt = new Vector3[sourceCount][];
            for (int m = 0; m < sourceCount; m++)
            {
                int vertices = sources[m].vertexCount;
                dv[m] = new Vector3[vertices];
                dn[m] = new Vector3[vertices];
                dt[m] = new Vector3[vertices];
            }
            var outDv = new Vector3[plans.Count][];
            var outDn = new Vector3[plans.Count][];
            var outDt = new Vector3[plans.Count][];
            for (int p = 0; p < plans.Count; p++)
            {
                outDv[p] = new Vector3[plans[p].VertexCount];
                outDn[p] = new Vector3[plans[p].VertexCount];
                outDt[p] = new Vector3[plans[p].VertexCount];
            }

            for (int shape = 0; shape < shapes; shape++)
            {
                string name = first.GetBlendShapeName(shape);
                int frames = first.GetBlendShapeFrameCount(shape);
                for (int frame = 0; frame < frames; frame++)
                {
                    float weight = first.GetBlendShapeFrameWeight(shape, frame);
                    bool normals = false, tangents = false;
                    for (int m = 0; m < sourceCount; m++)
                    {
                        sources[m].GetBlendShapeFrameVertices(shape, frame, dv[m], dn[m], dt[m]);
                        normals |= AnyBitSet(dn[m]);
                        tangents |= AnyBitSet(dt[m]);
                    }
                    for (int p = 0; p < plans.Count; p++)
                    {
                        TopologyPlan plan = plans[p];
                        int[] source = plan.VertexSource;
                        Vector3[] v = outDv[p], n = outDn[p], t = outDt[p];
                        if (plan.VertexSourceMesh == null)
                        {
                            Vector3[] sv = dv[0], sn = dn[0], st = dt[0];
                            for (int i = 0; i < source.Length; i++)
                            {
                                int from = source[i];
                                v[i] = sv[from];
                                n[i] = sn[from];
                                t[i] = st[from];
                            }
                        }
                        else
                        {
                            for (int i = 0; i < source.Length; i++)
                            {
                                int m = plan.VertexSourceMesh[i], from = source[i];
                                v[i] = dv[m][from];
                                n[i] = dn[m][from];
                                t[i] = dt[m][from];
                            }
                        }
                        outputs[p].AddBlendShapeFrame(name, weight, v, normals ? n : null, tangents ? t : null);
                    }
                }
            }
        }

        /// <summary>Is any component of any delta other than +0? A -0 counts, so its sign survives the copy.</summary>
        static bool AnyBitSet(Vector3[] deltas)
        {
            for (int i = 0; i < deltas.Length; i++)
            {
                Vector3 d = deltas[i];
                if (d.x != 0f || d.y != 0f || d.z != 0f) return true;
                if (float.IsNegativeInfinity(1f / d.x) || float.IsNegativeInfinity(1f / d.y) || float.IsNegativeInfinity(1f / d.z)) return true;
            }
            return false;
        }

        /// <summary>
        /// Each output's bounds: the box round its vertices' source positions, by Unity's formula, so
        /// the bits are what Unity's own bounds rebuild would give. Not <c>Bounds.SetMinMax</c>: it takes
        /// the centre as min + extents, which differs from (max + min) / 2 by an ulp for most boxes
        /// (208 of 300 random ones, measured), so an identity plan would not give back the source's bounds.
        /// </summary>
        static void SetBounds(IReadOnlyList<Mesh> sources, IReadOnlyList<TopologyPlan> plans, Mesh.MeshDataArray read, Mesh[] outputs)
        {
            var positions = new NativeArray<Vector3>[sources.Count];
            try
            {
                for (int m = 0; m < sources.Count; m++)
                {
                    positions[m] = new NativeArray<Vector3>(sources[m].vertexCount, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
                    read[m].GetVertices(positions[m]);
                }
                for (int p = 0; p < plans.Count; p++)
                {
                    TopologyPlan plan = plans[p];
                    if (plan.VertexCount == 0) { outputs[p].bounds = new Bounds(); continue; }
                    Vector3 min = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
                    Vector3 max = -min;
                    for (int i = 0; i < plan.VertexCount; i++)
                    {
                        Vector3 v = positions[plan.SourceMeshOfVertex(i)][plan.VertexSource[i]];
                        min = Vector3.Min(min, v);
                        max = Vector3.Max(max, v);
                    }
                    outputs[p].bounds = new Bounds { center = (max + min) * 0.5f, extents = (max - min) * 0.5f };
                }
            }
            finally
            {
                foreach (NativeArray<Vector3> array in positions)
                    if (array.IsCreated) array.Dispose();
            }
        }

        /// <summary>
        /// THE UV DISTRIBUTION METRICS (texel density per UV set, which texture mip streaming reads)
        /// cannot be copied: Unity has no setter, and a new mesh starts at 1, as if its UVs were huge.
        /// They are derived like the bounds, by Unity's own rebuild over the output's positions and
        /// UVs, which is what its importer stores (an identity plan on an imported mesh gives back its
        /// value bit for bit, tested). No vertex value is touched.
        ///
        /// | UV set | Rebuilt? |
        /// |---|---|
        /// | UV0 and UV1 | The only two Unity keeps a metric for |
        /// | In Float32, Float16, UNorm8, SNorm8, UNorm16 or SNorm16 | Yes |
        /// | In an integer format (UInt or SInt) | No: Unity cannot read it as numbers and logs an error ("Unsupported conversion of vertex data", measured); the metric stays 1 |
        /// </summary>
        static void RebuildUvMetrics(Mesh output)
        {
            for (int set = 0; set < 2; set++)
            {
                var uv = (VertexAttribute)((int)VertexAttribute.TexCoord0 + set);
                if (!output.HasVertexAttribute(uv)) continue;
                switch (output.GetVertexAttributeFormat(uv))
                {
                    case VertexAttributeFormat.Float32:
                    case VertexAttributeFormat.Float16:
                    case VertexAttributeFormat.UNorm8:
                    case VertexAttributeFormat.SNorm8:
                    case VertexAttributeFormat.UNorm16:
                    case VertexAttributeFormat.SNorm16:
                        output.RecalculateUVDistributionMetric(set);
                        break;
                }
            }
        }

        /// <summary>
        /// A guard: the output has the plan's counts and every attribute in its source format. The
        /// skin's two attributes are left out when <c>SetBoneWeights</c> wrote them: they are then
        /// Unity's four-influence view of the <see cref="BoneWeight1"/> blocks, and Unity picks
        /// their format from the data (a piece whose vertices have at most four influences gets
        /// another one); the blocks themselves are what is copied exactly. When the skin stream was
        /// copied as bytes (<paramref name="skinCopied"/>), its two attributes are checked as well.
        /// </summary>
        static void CheckOutput(Mesh first, VertexAttributeDescriptor[] layout, TopologyPlan plan, Mesh output, int shapes, bool skinCopied)
        {
            if (output.vertexCount != plan.VertexCount || output.subMeshCount != plan.SubmeshCount)
                throw new InvalidOperationException($"The output has {output.vertexCount} vertices and {output.subMeshCount} submeshes; the plan says {plan.VertexCount} and {plan.SubmeshCount}.");
            foreach (VertexAttributeDescriptor a in layout)
            {
                if (IsSkinAttribute(a.attribute) && !skinCopied) continue;
                if (!output.HasVertexAttribute(a.attribute))
                    throw new InvalidOperationException($"{a.attribute} of \"{first.name}\" is missing from the output.");
                VertexAttributeFormat format = output.GetVertexAttributeFormat(a.attribute);
                int dimension = output.GetVertexAttributeDimension(a.attribute);
                if (format != a.format || dimension != a.dimension)
                    throw new InvalidOperationException($"{a.attribute} of \"{first.name}\" is {a.format} x{a.dimension}; the output's is {format} x{dimension}. A format was changed.");
            }
            if (output.blendShapeCount != shapes)
                throw new InvalidOperationException($"The output has {output.blendShapeCount} shapes; it should have {shapes}.");
        }
    }
}
