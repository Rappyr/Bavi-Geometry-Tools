using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor;
// WeldMap exists in both BaviGeometry.Core and BaviGeometry.MeshEditor.Core;
// alias the editor-mesh one (OriginalToWelded / WeldedToOriginal / WeldedCount).


namespace BaviGeometry.Blender
{
    /// <summary>
    /// Serializes one or more skinned meshes under a root into a JSON manifest plus
    /// a sibling binary blob for the companion Blender addon.
    ///
    /// Data is written ready for Blender: positions/normals/deltas are converted from
    /// Unity (Y-up) to Blender (Z-up) via (x,y,z)→(x,-z,y) — a pure rotation, so the
    /// mesh is NOT mirrored — and triangle winding is reversed (Unity is clockwise-front,
    /// Blender counter-clockwise) so faces point outward. UVs/normals/colors are per-loop
    /// (face-corner), the layout that lets the optional weld merge vertices without
    /// disturbing seams or hard edges. UV0 plus any populated UV channels 1..7 (uv1..uv7)
    /// and per-vertex colors (colors, RGBA) are carried for faithful reconstruction in
    /// Blender. There is NO per-mesh world transform — placement and alignment are entirely
    /// the Blender addon's correction transform, so the preview and the transfer share one
    /// space. Schema 6: adds per-triangle material index + slot names (from submeshes) and
    /// mask/custom vertex groups (from the editor sidecar) over schema 5's uv1..uv7 + colors.
    /// All channels are additive and optional — schema 4/5/6 exports all load in the addon.
    /// </summary>
    public static class BlenderMeshExporter
    {
        public const int SchemaVersion = 6;

        public class ExportOptions
        {
            public bool IncludeNormals = true;
            public bool IncludeBlendShapes = true;
            public bool IncludeWeights = true;
            public bool IncludeExtraUVs = true;       // UV channels 1..7 (uv1..uv7) when present
            public bool IncludeColors = true;         // per-vertex colors → per-loop RGBA
            public bool IncludeMaterials = true;      // submesh → per-triangle material index + names
            public bool IncludeVertexGroups = true;   // mask/custom vertex groups from the sidecar
            public float WeightEpsilon = 1e-4f;
            public bool Weld = true;
            public float WeldEpsilon = 1e-6f;   // tight: merge only coincident split verts
        }

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static int Write(IList<SkinnedMeshRenderer> renderers, ExportOptions opt, string jsonPath, GameObject root)
        {
            if (renderers == null || renderers.Count == 0 || string.IsNullOrEmpty(jsonPath))
                return 0;
            opt = opt ?? new ExportOptions();

            string binPath = Path.ChangeExtension(jsonPath, ".bin");
            string binName = Path.GetFileName(binPath);
            string binTmp = binPath + ".tmp";
            string jsonTmp = jsonPath + ".tmp";

            // Build the meshes JSON fragment while streaming the bin to a temp file, so the
            // .bin byte size is known before meta is written, and so a failure mid-write never
            // leaves a mismatched .json/.bin pair (both are moved into place at the very end).
            var meshesSb = new StringBuilder(64 * 1024);
            int written = 0;
            long binBytes = 0;
            try
            {
                using (var fs = new FileStream(binTmp, FileMode.Create, FileAccess.Write))
                {
                    foreach (var smr in renderers)
                    {
                        if (smr == null || smr.sharedMesh == null) continue;
                        if (written > 0) meshesSb.Append(',');

                        // If a BMesh edit session is live on this renderer, its
                        // sharedMesh is the session's working mesh and the vertex
                        // buffer holds display state (active shape delta, mixer
                        // composite). Canonicalize around the read so the export
                        // carries the true basis, then restore the display state.
                        // While a Mesh Editor session is open on this renderer, its shared mesh is the
                        // working mesh (a display surface). Export the session's clean projection instead.
                        Mesh clean = null;
                        var session = MeshEditorSession.Instance;
                        var owner = session?.EditSet.FindOwner(smr);
                        // asSaved: a shape added this session and still empty is not on the mesh
                        // and would not be saved, so it is not exported either.
                        if (owner != null)
                            clean = session.EditSet.BuildPersistMesh(owner.Id, asSaved: true);
                        bool usedSession = clean != null;
                        try
                        {
                            AppendMesh(meshesSb, fs, smr, opt, clean);
                        }
                        finally
                        {
                            if (clean != null) UnityEngine.Object.DestroyImmediate(clean);
                        }
                        if (usedSession)
                            Debug.LogWarning($"[Blender] '{smr.name}' is open in the Mesh Editor: exported its committed basis and shapes; unsaved edits are not included.");

                        written++;
                    }
                    binBytes = fs.Length;
                }

                if (written == 0) { try { File.Delete(binTmp); } catch { } return 0; }

                var sb = new StringBuilder(meshesSb.Length + 1024);
                sb.Append('{');
                AppendMeta(sb, root, binName, opt.Weld, binBytes);
                sb.Append(",\"meshes\":[").Append(meshesSb).Append("]}");
                File.WriteAllText(jsonTmp, sb.ToString(), new UTF8Encoding(false));

                // Move data first, then the entry point — a reader never sees a fresh .json
                // pointing at a stale/absent .bin.
                ReplaceFile(binTmp, binPath);
                ReplaceFile(jsonTmp, jsonPath);
            }
            finally
            {
                if (File.Exists(binTmp)) { try { File.Delete(binTmp); } catch { } }
                if (File.Exists(jsonTmp)) { try { File.Delete(jsonTmp); } catch { } }
            }

            Debug.Log($"[Blender] Exported {written} mesh(es) → {jsonPath} (+ {binName}, {binBytes} bytes) | {BaviGeometryVersion.Describe()}");
            return written;
        }

        // Mono-safe atomic-ish replace (File.Move won't overwrite, so delete-then-move).
        static void ReplaceFile(string tmp, string dest)
        {
            if (File.Exists(dest)) File.Delete(dest);
            File.Move(tmp, dest);
        }

        static void AppendMeta(StringBuilder sb, GameObject root, string binName, bool welded, long binBytes)
        {
            sb.Append("\"meta\":{");
            sb.Append("\"sourceApp\":\"Unity\",\"up\":\"Z\",\"handedness\":\"right\",\"unit\":\"m\",");
            sb.Append("\"schema\":").Append(SchemaVersion).Append(',');
            sb.Append("\"welded\":").Append(welded ? "true" : "false").Append(',');
            sb.Append("\"binBytes\":").Append(binBytes.ToString(Inv)).Append(',');
            sb.Append("\"bin\":").Append(JsonString(binName)).Append(',');
            sb.Append("\"root\":").Append(JsonString(root != null ? root.name : ""));
            sb.Append('}');
        }

        static void AppendMesh(StringBuilder sb, FileStream fs, SkinnedMeshRenderer smr, ExportOptions opt, Mesh meshOverride = null)
        {
            Mesh mesh = meshOverride != null ? meshOverride : smr.sharedMesh;
            Vector3[] splitPos = mesh.vertices;
            int[] splitTris = mesh.triangles;
            int splitN = splitPos.Length;
            int triCount = splitTris.Length / 3;

            Vector3[] splitNrm = null;
            if (opt.IncludeNormals)
            {
                var n = mesh.normals;
                if (n != null && n.Length == splitN) splitNrm = n;
            }
            Vector2[] splitUv = null;
            {
                var u = mesh.uv;
                if (u != null && u.Length == splitN) splitUv = u;
            }
            Color[] splitCol = null;
            if (opt.IncludeColors)
            {
                var c = mesh.colors;
                if (c != null && c.Length == splitN) splitCol = c;
            }

            WeldMap weld = opt.Weld ? WeldMap.Build(splitPos, Mathf.Max(opt.WeldEpsilon, 1e-7f)) : null;
            int outN = (weld != null) ? weld.WeldedCount : splitN;

            string assetPath = AssetDatabase.GetAssetPath(mesh);
            BaviLog.Detail($"[Mesh Editor] Export '{smr.gameObject.name}': split={splitN} welded={outN} tris={triCount}, mesh='{mesh.name}', asset='{assetPath}'");

            sb.Append('{');
            sb.Append("\"name\":").Append(JsonString(smr.gameObject.name)).Append(',');
            sb.Append("\"path\":").Append(JsonString(HierarchyPath(smr.transform))).Append(',');
            sb.Append("\"vertexCount\":").Append(outN.ToString(Inv)).Append(',');
            sb.Append("\"triangleCount\":").Append(triCount.ToString(Inv));

            sb.Append(",\"positions\":");
            AppendRef(sb, WriteFloats(fs, BlenderVerts(splitPos, weld)), "f32");

            if (splitNrm != null)
            {
                sb.Append(",\"normals\":");                       // PER-LOOP, converted + rewound
                AppendRef(sb, WriteFloats(fs, LoopNrm(splitNrm, splitTris)), "f32");
            }

            if (splitUv != null)
            {
                sb.Append(",\"uv0\":");                            // PER-LOOP, rewound
                AppendRef(sb, WriteFloats(fs, LoopUV(splitUv, splitTris)), "f32");
            }

            if (opt.IncludeExtraUVs)                               // PER-LOOP, rewound (channels 1..7)
            {
                var uvList = new List<Vector2>();
                for (int ch = 1; ch <= 7; ch++)
                {
                    mesh.GetUVs(ch, uvList);
                    if (uvList.Count != splitN) continue;
                    sb.Append(",\"uv").Append(ch.ToString(Inv)).Append("\":");
                    AppendRef(sb, WriteFloats(fs, LoopUV(uvList.ToArray(), splitTris)), "f32");
                }
            }

            if (splitCol != null)
            {
                sb.Append(",\"colors\":");                         // PER-LOOP RGBA, rewound
                AppendRef(sb, WriteFloats(fs, LoopColor(splitCol, splitTris)), "f32");
            }

            sb.Append(",\"triangles\":");
            AppendRef(sb, WriteInts(fs, BlenderTris(splitTris, weld)), "i32");

            if (opt.IncludeMaterials && mesh.subMeshCount > 0)
                AppendMaterials(sb, fs, mesh, smr, triCount);

            if (opt.IncludeBlendShapes && mesh.blendShapeCount > 0)
                AppendBlendShapes(sb, fs, mesh, splitN, weld);

            if (opt.IncludeWeights)
                AppendWeights(sb, fs, smr, splitN, outN, weld, opt.WeightEpsilon);

            if (opt.IncludeVertexGroups)
                AppendVertexGroups(sb, fs, mesh, splitPos, splitTris, outN, weld);

            sb.Append('}');
        }

        // ── Blendshapes (position deltas, final frame) — per-vertex (welded), converted ──
        static void AppendBlendShapes(StringBuilder sb, FileStream fs, Mesh mesh, int splitN, WeldMap weld)
        {
            sb.Append(",\"blendShapes\":[");
            var dv = new Vector3[splitN];
            for (int i = 0; i < mesh.blendShapeCount; i++)
            {
                if (i > 0) sb.Append(',');
                int fc = mesh.GetBlendShapeFrameCount(i);
                mesh.GetBlendShapeFrameVertices(i, fc - 1, dv, null, null);
                sb.Append("{\"name\":").Append(JsonString(mesh.GetBlendShapeName(i)));
                sb.Append(",\"deltas\":");
                AppendRef(sb, WriteFloats(fs, BlenderVerts(dv, weld)), "f32");
                sb.Append('}');
            }
            sb.Append(']');
        }

        // ── Bone weights (sparse, by bone name) — per-vertex (welded); scalar, no conversion ──
        static void AppendWeights(StringBuilder sb, FileStream fs, SkinnedMeshRenderer smr, int splitN, int outN, WeldMap weld, float epsilon)
        {
            DenseWeightData w;
            try { w = BoneWeightExtractor.Extract(smr); }
            catch { return; }
            if (w == null || w.BoneCount == 0 || w.VertexCount != splitN) return;

            var counts = new int[outN];
            var boneIdx = new List<int>(outN * 4);
            var weight = new List<float>(outN * 4);
            for (int o = 0; o < outN; o++)
            {
                int src = (weld != null) ? weld.WeldedToOriginal[o][0] : o;
                int offset = src * w.BoneCount;
                int c = 0;
                for (int b = 0; b < w.BoneCount; b++)
                {
                    float val = w.Weights[offset + b];
                    if (val <= epsilon) continue;
                    boneIdx.Add(b);
                    weight.Add(val);
                    c++;
                }
                counts[o] = c;
            }

            sb.Append(",\"weights\":{\"boneNames\":[");
            for (int b = 0; b < w.BoneNames.Length; b++)
            {
                if (b > 0) sb.Append(',');
                sb.Append(JsonString(w.BoneNames[b] ?? ""));
            }
            sb.Append("],\"counts\":");
            AppendRef(sb, WriteInts(fs, counts), "i32");
            sb.Append(",\"boneIdx\":");
            AppendRef(sb, WriteInts(fs, boneIdx.ToArray()), "i32");
            sb.Append(",\"weight\":");
            AppendRef(sb, WriteFloats(fs, weight.ToArray()), "f32");
            sb.Append('}');
        }

        // ── Submesh → per-triangle material index + slot names (A1) ──
        static void AppendMaterials(StringBuilder sb, FileStream fs, Mesh mesh, SkinnedMeshRenderer smr, int triCount)
        {
            // mesh.triangles concatenates submeshes in order, so each triangle's material
            // is its submesh index. The intra-triangle winding reorder preserves triangle
            // order and welding never changes it, so this aligns with the exported list.
            var triMat = new int[triCount];
            int t = 0;
            for (int sm = 0; sm < mesh.subMeshCount; sm++)
            {
                int c = (int)(mesh.GetIndexCount(sm) / 3);
                for (int k = 0; k < c && t < triCount; k++) triMat[t++] = sm;
            }
            sb.Append(",\"materialIndex\":");
            AppendRef(sb, WriteInts(fs, triMat), "i32");

            var mats = smr.sharedMaterials;
            sb.Append(",\"materialNames\":[");
            for (int m = 0; m < mesh.subMeshCount; m++)
            {
                if (m > 0) sb.Append(',');
                string mn = (mats != null && m < mats.Length && mats[m] != null) ? mats[m].name : "";
                sb.Append(JsonString(mn));
            }
            sb.Append(']');
        }

        // ── Mask / custom vertex groups (A3) ──
        // Read through the one resolver (VertexGroupAsset.Read): the group file the mesh's version
        // record names, or the lineage's shared schema 1 file, checked against the mesh and given
        // one weight per split vertex. A file that does not fit is skipped with the reason.
        static void AppendVertexGroups(StringBuilder sb, FileStream fs, Mesh mesh, Vector3[] splitPos, int[] splitTris, int outN, WeldMap weld)
        {
            VertexGroupLoad load = VertexGroupAsset.Read(mesh);
            if (load.Refused)
            {
                Debug.LogWarning($"[Blender] The vertex groups of '{mesh.name}' were not exported: {load.Problem}.");
                return;
            }
            if (!load.Loaded || load.Groups.Count == 0) return;

            var usable = new List<VertexGroupAsset.SerializedGroup>();
            foreach (var sg in load.Groups)
            {
                if (sg == null || sg.Weights == null || string.IsNullOrEmpty(sg.Name)) continue;
                if (sg.Type != VertexGroupType.Custom && sg.Type != VertexGroupType.Mask) continue;
                if (sg.Weights.Length != splitPos.Length)
                {
                    Debug.LogWarning($"[Blender] Vertex group '{sg.Name}' has {sg.Weights.Length} weights for {splitPos.Length} vertices; skipped.");
                    continue;
                }
                usable.Add(sg);
            }
            if (usable.Count == 0) return;

            sb.Append(",\"vertexGroups\":[");
            bool first = true;
            foreach (var sg in usable)
            {
                // Sparse per-output-vertex weights: output → split → authoring-welded index.
                var idx = new List<int>();
                var wt = new List<float>();
                for (int o = 0; o < outN; o++)
                {
                    int src = (weld != null) ? weld.WeldedToOriginal[o][0] : o;
                    float v = sg.Weights[src];
                    if (v <= 0f) continue;
                    idx.Add(o);
                    wt.Add(v);
                }
                if (!first) sb.Append(',');
                first = false;
                sb.Append('{');
                sb.Append("\"name\":").Append(JsonString(sg.Name));
                sb.Append(",\"type\":").Append(JsonString(sg.Type.ToString()));
                sb.Append(",\"idx\":");
                AppendRef(sb, WriteInts(fs, idx.ToArray()), "i32");
                sb.Append(",\"weight\":");
                AppendRef(sb, WriteFloats(fs, wt.ToArray()), "f32");
                sb.Append('}');
            }
            sb.Append(']');
        }

        // ── Unity→Blender conversion (Y-up→Z-up rotation; not a mirror) ──
        static Vector3 ToBlender(Vector3 v) => new Vector3(v.x, -v.z, v.y);

        // Triangle winding is reversed (corner k=1 ↔ k=2) so faces point outward in
        // Blender's CCW-front convention. The same reorder is applied to per-loop arrays.
        static int SrcCorner(int loop)
        {
            int k = loop % 3;
            return loop - k + (k == 1 ? 2 : (k == 2 ? 1 : 0));
        }

        static float[] BlenderVerts(Vector3[] split, WeldMap weld)
        {
            int outN = (weld != null) ? weld.WeldedCount : split.Length;
            var f = new float[outN * 3];
            for (int o = 0; o < outN; o++)
            {
                int src = (weld != null) ? weld.WeldedToOriginal[o][0] : o;
                Vector3 v = ToBlender(split[src]);
                f[o * 3] = v.x; f[o * 3 + 1] = v.y; f[o * 3 + 2] = v.z;
            }
            return f;
        }

        static int[] BlenderTris(int[] tris, WeldMap weld)
        {
            var o = new int[tris.Length];
            for (int l = 0; l < tris.Length; l++)
            {
                int orig = tris[SrcCorner(l)];
                o[l] = (weld != null) ? weld.OriginalToWelded[orig] : orig;
            }
            return o;
        }

        static float[] LoopUV(Vector2[] uv, int[] tris)
        {
            var f = new float[tris.Length * 2];
            for (int l = 0; l < tris.Length; l++)
            {
                Vector2 v = uv[tris[SrcCorner(l)]];
                f[l * 2] = v.x; f[l * 2 + 1] = v.y;
            }
            return f;
        }

        static float[] LoopNrm(Vector3[] nrm, int[] tris)
        {
            var f = new float[tris.Length * 3];
            for (int l = 0; l < tris.Length; l++)
            {
                Vector3 v = ToBlender(nrm[tris[SrcCorner(l)]]);
                f[l * 3] = v.x; f[l * 3 + 1] = v.y; f[l * 3 + 2] = v.z;
            }
            return f;
        }

        // Vertex colors are scalar RGBA — no axis conversion, only the winding reorder.
        static float[] LoopColor(Color[] col, int[] tris)
        {
            var f = new float[tris.Length * 4];
            for (int l = 0; l < tris.Length; l++)
            {
                Color c = col[tris[SrcCorner(l)]];
                int o = l * 4;
                f[o] = c.r; f[o + 1] = c.g; f[o + 2] = c.b; f[o + 3] = c.a;
            }
            return f;
        }

        // ── Binary writers (little-endian via BlockCopy; offset in bytes, length in elements) ──
        static (long off, int len) WriteFloats(FileStream fs, float[] a)
        {
            long off = fs.Position;
            var bytes = new byte[a.Length * 4];
            Buffer.BlockCopy(a, 0, bytes, 0, bytes.Length);
            fs.Write(bytes, 0, bytes.Length);
            return (off, a.Length);
        }

        static (long off, int len) WriteInts(FileStream fs, int[] a)
        {
            long off = fs.Position;
            var bytes = new byte[a.Length * 4];
            Buffer.BlockCopy(a, 0, bytes, 0, bytes.Length);
            fs.Write(bytes, 0, bytes.Length);
            return (off, a.Length);
        }

        static void AppendRef(StringBuilder sb, (long off, int len) r, string dtype)
        {
            sb.Append("{\"offset\":").Append(r.off.ToString(Inv))
              .Append(",\"length\":").Append(r.len.ToString(Inv))
              .Append(",\"dtype\":\"").Append(dtype).Append("\"}");
        }

        static string JsonString(string s)
        {
            if (string.IsNullOrEmpty(s)) return "\"\"";
            var sb = new StringBuilder(s.Length + 2);
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", Inv));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }

        static string HierarchyPath(Transform t)
        {
            var stack = new List<string>();
            for (Transform cur = t; cur != null; cur = cur.parent)
                stack.Add(cur.name);
            stack.Reverse();
            return string.Join("/", stack);
        }
    }
}
