using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.SimpleTransfer.UI
{
    /// <summary>
    /// What the viewer needs from a mesh beyond the matcher's own data: every UV channel it holds,
    /// and which material part each triangle belongs to. Display only — the matcher keeps reading
    /// UV channel 0, so nothing here changes a match.
    /// </summary>
    internal sealed class MeshExtras
    {
        /// <summary>One UV channel of the mesh, as Unity numbers them (UV0 … UV7).</summary>
        internal sealed class Channel
        {
            public int Number;
            public int Width;              // 2, 3 or 4 values per vertex; only the first two are read
            public Vector2[] Uvs;
            public Vector2 Min, Max;
            public bool AllTheSame;

            public string Name => "UV" + Number;

            public string Describe()
            {
                if (AllTheSame) return $"{Name} · same value on every vertex";
                string range = $"U: {Min.x:0.##}–{Max.x:0.##}, V: {Min.y:0.##}–{Max.y:0.##}";
                return Width > 2 ? $"{Name} · {Width} values · {range} · only the first two are drawn" : $"{Name} · {range}";
            }
        }

        public readonly List<Channel> Channels = new List<Channel>();
        /// <summary>Per material part: the first triangle of it. One more entry than there are parts.</summary>
        public int[] PartFirstTriangle = { 0 };
        public string[] PartNames = new string[0];

        public int PartCount => PartNames.Length;
        public bool HasParts => PartCount > 1;

        public static MeshExtras From(Mesh mesh, Renderer renderer)
        {
            var extras = new MeshExtras();
            if (mesh == null) return extras;
            int n = mesh.vertexCount;
            var values = new List<Vector4>(n);
            for (int channel = 0; channel < 8; channel++)
            {
                mesh.GetUVs(channel, values);
                if (values.Count != n || n == 0) continue;
                var uvs = new Vector2[n];
                Vector2 min = new Vector2(float.MaxValue, float.MaxValue), max = new Vector2(float.MinValue, float.MinValue);
                for (int i = 0; i < n; i++)
                {
                    uvs[i] = new Vector2(values[i].x, values[i].y);
                    min = Vector2.Min(min, uvs[i]);
                    max = Vector2.Max(max, uvs[i]);
                }
                extras.Channels.Add(new Channel
                {
                    Number = channel,
                    Width = Mathf.Max(2, mesh.GetVertexAttributeDimension(UnityEngine.Rendering.VertexAttribute.TexCoord0 + channel)),
                    Uvs = uvs, Min = min, Max = max,
                    AllTheSame = (max - min).sqrMagnitude < 1e-16f
                });
            }

            int parts = Mathf.Max(1, mesh.subMeshCount);
            var first = new int[parts + 1];
            bool usable = true;
            int total = 0;
            for (int i = 0; i < parts && usable; i++)
            {
                var descriptor = mesh.GetSubMesh(i);
                if (descriptor.topology != MeshTopology.Triangles) { usable = false; break; }
                first[i] = total;
                total += descriptor.indexCount / 3;
            }
            first[parts] = total;
            if (!usable || total * 3 != mesh.triangles.Length)
            {
                // Lines or points in a submesh: treat the mesh as one part, as the matcher does.
                parts = 1;
                first = new[] { 0, mesh.triangles.Length / 3 };
            }
            extras.PartFirstTriangle = first;
            extras.PartNames = new string[parts];
            var materials = renderer != null ? renderer.sharedMaterials : null;
            for (int i = 0; i < parts; i++)
            {
                Material material = materials != null && i < materials.Length ? materials[i] : null;
                extras.PartNames[i] = material != null ? material.name : $"Part {i + 1}";
            }
            return extras;
        }

        public Channel Find(int number)
        {
            foreach (var channel in Channels) if (channel.Number == number) return channel;
            return null;
        }

        /// <summary>The material part a triangle belongs to, or 0 when the mesh is one part.</summary>
        public int PartOfTriangle(int triangle)
        {
            for (int i = 0; i < PartCount; i++)
                if (triangle >= PartFirstTriangle[i] && triangle < PartFirstTriangle[i + 1]) return i;
            return 0;
        }

        public string PartName(int part) => part >= 0 && part < PartNames.Length ? PartNames[part] : "";
    }
}
