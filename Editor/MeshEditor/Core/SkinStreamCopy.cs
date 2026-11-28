using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// A WORKING MESH'S SKIN AS ITS RAW BYTES, for a weight undo that puts it back bit for bit
    /// (Docs/24's spike, finding 7). Unity's <c>SetBoneWeights</c> renormalises a four-influence
    /// Float32 skin in float on every call and flips the last bit of 2% to 21% of the weights, so an
    /// undo through it does not give back what was there. When the skin streams hold the whole skin
    /// (no Unlimited store, at most four influences: Unity's one-, two- and four-bone stores, the case
    /// <c>TopologyRemap</c> copies as bytes too) their bytes are kept here and written back as they are.
    /// Otherwise (five or more influences) <see cref="Capture"/> gives null and the undo keeps today's
    /// <c>SetBoneWeights</c>, which is exact on values it stored itself.
    /// </summary>
    internal sealed class SkinStreamCopy
    {
        VertexAttributeDescriptor[] _layout;
        int[] _streams;
        byte[][] _bytes;

        /// <summary>Bytes held, for the undo budget.</summary>
        public long Bytes
        {
            get
            {
                long total = 0;
                foreach (byte[] b in _bytes) total += b.Length;
                return total;
            }
        }

        /// <summary>The skin streams' bytes, or null when they do not hold the whole skin or share a stream with other attributes.</summary>
        public static SkinStreamCopy Capture(Mesh mesh)
        {
            if (mesh == null || mesh.skinWeightBufferLayout == SkinWeights.Unlimited || !mesh.HasVertexAttribute(VertexAttribute.BlendIndices))
                return null;
            VertexAttributeDescriptor[] layout = mesh.GetVertexAttributes();
            var streams = new List<int>();
            foreach (VertexAttributeDescriptor a in layout)
                if (IsSkin(a.attribute) && !streams.Contains(a.stream)) streams.Add(a.stream);
            foreach (VertexAttributeDescriptor a in layout)
                if (!IsSkin(a.attribute) && streams.Contains(a.stream)) return null;   // a stream shared with other data
            var copy = new SkinStreamCopy { _layout = layout, _streams = streams.ToArray(), _bytes = new byte[streams.Count][] };
            using (Mesh.MeshDataArray read = Mesh.AcquireReadOnlyMeshData(mesh))
                for (int i = 0; i < streams.Count; i++) copy._bytes[i] = read[0].GetVertexData<byte>(streams[i]).ToArray();
            return copy;
        }

        /// <summary>
        /// Whether <paramref name="other"/> holds the same layout and bytes, so a history entry can keep it
        /// instead of this copy (MeshEditSnapshot's worker, 2.0.76). Reads managed arrays only: safe on a
        /// worker thread.
        /// </summary>
        internal bool SameAs(SkinStreamCopy other)
        {
            if (other == null || other._layout.Length != _layout.Length || other._streams.Length != _streams.Length) return false;
            for (int i = 0; i < _layout.Length; i++) if (!_layout[i].Equals(other._layout[i])) return false;
            for (int s = 0; s < _streams.Length; s++)
            {
                if (_streams[s] != other._streams[s]) return false;
                byte[] a = _bytes[s], b = other._bytes[s];
                if (a.Length != b.Length) return false;
                for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            }
            return true;
        }

        /// <summary>Write the bytes back when <paramref name="mesh"/> has the layout they were taken from. False when it does not (nothing written).</summary>
        public bool TryRestore(Mesh mesh)
        {
            if (mesh == null) return false;
            VertexAttributeDescriptor[] now = mesh.GetVertexAttributes();
            if (now.Length != _layout.Length) return false;
            for (int i = 0; i < now.Length; i++)
                if (!now[i].Equals(_layout[i])) return false;
            for (int i = 0; i < _streams.Length; i++)
                if (_bytes[i].Length != mesh.vertexCount * mesh.GetVertexBufferStride(_streams[i])) return false;
            for (int i = 0; i < _streams.Length; i++)
                mesh.SetVertexBufferData(_bytes[i], 0, 0, _bytes[i].Length, _streams[i],
                    MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
            return true;
        }

        static bool IsSkin(VertexAttribute attribute) =>
            attribute == VertexAttribute.BlendWeight || attribute == VertexAttribute.BlendIndices;
    }
}
