using System;
using System.IO;

namespace BaviGeometry.Common
{
    /// <summary>
    /// FNV-1a, 64 bits: the hash stored in polygon records (Docs/25). Ours, fixed and five lines
    /// long, because its values live in users' files for years; Unity's <c>Hash128</c> is faster
    /// but its algorithm is Unity's to change.
    ///
    /// | Step | What |
    /// |---|---|
    /// | Start | <see cref="Offset"/> (0xcbf29ce484222325) |
    /// | Each byte | XOR the byte in, then multiply by <see cref="Prime"/> (0x100000001b3), wrapping at 64 bits |
    /// | An int | Its four bytes, little-endian (lowest first) |
    ///
    /// Each step is a bijection of the state, so one changed byte always changes the result.
    /// </summary>
    internal static class Fnv1a64
    {
        internal const ulong Offset = 0xcbf29ce484222325UL;
        internal const ulong Prime = 0x100000001b3UL;

        internal static ulong AddInt32(ulong hash, int value)
        {
            uint v = unchecked((uint)value);
            hash = (hash ^ (v & 0xFF)) * Prime;
            hash = (hash ^ ((v >> 8) & 0xFF)) * Prime;
            hash = (hash ^ ((v >> 16) & 0xFF)) * Prime;
            hash = (hash ^ (v >> 24)) * Prime;
            return hash;
        }

        internal static ulong AddBytes(ulong hash, byte[] bytes, int start, int count)
        {
            int end = start + count;
            for (int i = start; i < end; i++) hash = (hash ^ bytes[i]) * Prime;
            return hash;
        }

        internal static ulong OfBytes(byte[] bytes)
        {
            if (bytes == null) throw new ArgumentNullException(nameof(bytes));
            return AddBytes(Offset, bytes, 0, bytes.Length);
        }

        /// <summary>The hash of a file's bytes, read in blocks so a large FBX is never held whole.</summary>
        internal static ulong OfFile(string path)
        {
            ulong hash = Offset;
            var buffer = new byte[1 << 20];
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
            {
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0) hash = AddBytes(hash, buffer, 0, read);
            }
            return hash;
        }
    }
}
