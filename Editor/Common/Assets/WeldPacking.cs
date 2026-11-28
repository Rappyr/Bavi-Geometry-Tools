using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;

namespace BaviGeometry.Common
{
    /// <summary>
    /// HOW A WELD RECORD HOLDS ITS DATA: the welded id of every split vertex (<see cref="MeshWeld"/>)
    /// as one Deflate-compressed stream of varints, the way <see cref="PolygonPacking"/> holds
    /// polygons. Raw <c>int[]</c> would cost 4 bytes a vertex, and Force Text writes it as hex (8).
    ///
    /// The stream, in order. Every number is an unsigned LEB128 varint (7 bits per byte, low bits
    /// first, the high bit set on every byte but the last; at most 5 bytes):
    ///
    /// | # | Values | Coded as | Why |
    /// |---|---|---|---|
    /// | 1 | The format, 1 | One byte | Refuse a stream this code cannot read |
    /// | 2 | Split vertex count V, welded vertex count W | Varints | Every length is known, and checked, before anything is allocated |
    /// | 3 | The welded id of each split vertex, V values | Zigzag of (next - id), where next is one more than the largest id so far (0 at the start) | A weld built by <see cref="WeldMap.Build"/> numbers welded vertices in order of first use, so a vertex that starts a new welded vertex codes as 0, and a later copy as a small number |
    ///
    /// Nothing may follow. Differences wrap at 32 bits, so any id round-trips exactly.
    ///
    /// Unpacking trusts nothing, and never throws:
    ///
    /// | Check | Why |
    /// |---|---|
    /// | The inflated stream is at most <see cref="PolygonPacking.MaxInflatedBytes"/> and at most 1032 times the packed size | Deflate cannot expand more than about 1032 to 1; a small hostile stream cannot make it inflate gigabytes |
    /// | With the record's vertex count V known, at most 11 + 5 V bytes (<see cref="LongestStream"/>) | No honest stream is longer; a hostile one is refused after a few kilobytes instead of 256 MiB (review of 2026-10-10) |
    /// | V equals the record's vertex count, read at the header | The id array is then no larger than the mesh |
    /// | W is at most V, and V fits in the bytes that remain (each id takes at least one) | Refused before any array is made |
    /// | Every id is below W, every id below W is used, nothing is left over | The ids are a weld (<see cref="WeldMap.TryCountWelded"/>): no welded vertex without a copy |
    ///
    /// The format is stored in users' files: never change format 1. A new layout is format 2,
    /// read beside it. Deflate and the size caps are <see cref="PolygonPacking"/>'s; the varint
    /// reader and the capped inflate are repeated here because there they are private to the
    /// polygon format.
    /// </summary>
    internal static class WeldPacking
    {
        internal const byte Format = 1;

        /// <summary>Deflate cannot expand more than about 1032 to 1; more means a damaged or hostile stream.</summary>
        const long MaxInflateRatio = 1032;

        /// <summary>
        /// <paramref name="splitToWelded"/> packed. The ids need not be a weld (the tests pack broken
        /// ones on purpose), but each must be 0 or more.
        /// </summary>
        internal static byte[] Pack(int[] splitToWelded)
        {
            byte[] raw = Encode(splitToWelded, out int length);
            return PolygonPacking.Deflate(raw, length);
        }

        /// <summary>The varint stream before Deflate (<paramref name="length"/> bytes of the returned buffer). W is one more than the largest id.</summary>
        internal static byte[] Encode(int[] splitToWelded, out int length)
        {
            if (splitToWelded == null) throw new ArgumentNullException(nameof(splitToWelded));
            int largest = -1;
            foreach (int id in splitToWelded)
            {
                if (id < 0) throw new ArgumentException($"Welded id {id}.", nameof(splitToWelded));
                if (id > largest) largest = id;
            }

            var w = new Writer(16 + 2L * splitToWelded.Length);
            w.Byte(Format);
            w.UInt((uint)splitToWelded.Length);
            w.UInt((uint)(largest + 1));
            int next = 0;
            foreach (int id in splitToWelded)
            {
                w.UInt(ZigZag(unchecked(next - id)));
                if (id >= next) next = id + 1;
            }
            length = w.Length;
            return w.Buffer;
        }

        /// <summary>The full form. <paramref name="expectedVertices"/> is -1 for any count; <paramref name="maxInflatedBytes"/> lets a test reach the cap cheaply.</summary>
        internal static bool TryUnpack(byte[] packed, int expectedVertices, long maxInflatedBytes, out int[] splitToWelded, out int weldedCount, out string problem)
        {
            splitToWelded = null;
            weldedCount = 0;
            if (packed == null || packed.Length == 0) { problem = "there is no packed data"; return false; }

            byte[] raw;
            int length;
            try
            {
                long cap = Math.Min(maxInflatedBytes, packed.Length * MaxInflateRatio + 64);
                if (expectedVertices >= 0) cap = Math.Min(cap, LongestStream(expectedVertices));
                raw = Inflate(packed, cap, out length);
            }
            catch (Exception e)
            {
                problem = "the packed data does not inflate (" + e.Message + ")";
                return false;
            }

            try
            {
                int[] ids = Decode(raw, length, expectedVertices, out int welded);
                if (!WeldMap.TryCountWelded(ids, out int counted, out problem)) return false;
                if (counted != welded)
                {
                    problem = $"the packed data says {N(welded)} welded vertices, its ids use {N(counted)}";
                    return false;
                }
                splitToWelded = ids;
                weldedCount = welded;
                return true;
            }
            catch (InvalidDataException e)
            {
                problem = e.Message;
                return false;
            }
            catch (Exception e)
            {
                // Not expected after the checks above; a refusal all the same, so the caller falls back.
                problem = $"the packed data could not be read ({e.GetType().Name}: {e.Message})";
                return false;
            }
        }

        /// <summary>
        /// The most bytes an honest stream for <paramref name="vertices"/> split vertices can hold:
        /// the format byte, two counts and one id per vertex, each varint 5 bytes at most.
        /// </summary>
        internal static long LongestStream(int vertices) => 11 + 5L * vertices;

        /// <summary>As the full form, with the default inflate cap.</summary>
        internal static bool TryUnpack(byte[] packed, int expectedVertices, out int[] splitToWelded, out int weldedCount, out string problem) =>
            TryUnpack(packed, expectedVertices, PolygonPacking.MaxInflatedBytes, out splitToWelded, out weldedCount, out problem);

        /// <summary>The varint stream read back, every length checked before its array is made. Throws <see cref="InvalidDataException"/>.</summary>
        internal static int[] Decode(byte[] raw, int length, int expectedVertices, out int weldedCount)
        {
            var r = new Reader(raw, length);
            int format = r.Byte();
            if (format != Format)
                throw new InvalidDataException($"packing format {format} is unknown (this version reads format {Format})");

            int vertices = r.Count("split vertex"), welded = r.Count("welded vertex");
            if (expectedVertices >= 0 && vertices != expectedVertices)
                throw new InvalidDataException($"the packed data covers {N(vertices)} split vertices, the record says {N(expectedVertices)}");
            if (welded > vertices)
                throw new InvalidDataException($"the packed data says {N(welded)} welded vertices for {N(vertices)} split vertices");
            if (vertices > r.Remaining)
                throw new InvalidDataException($"{N(vertices)} split vertices need at least {N(vertices)} bytes, the data holds {N(r.Remaining)}");

            var ids = new int[vertices];
            int next = 0;
            for (int i = 0; i < vertices; i++)
            {
                int id = unchecked(next - UnZigZag(r.UInt()));
                if (id < 0 || id >= welded)
                    throw new InvalidDataException($"split vertex {N(i)} names welded vertex {N(id)}, outside 0 to {N(welded - 1)}");
                ids[i] = id;
                if (id >= next) next = id + 1;
            }
            if (r.Remaining != 0) throw new InvalidDataException($"{N(r.Remaining)} bytes are left over after the data");
            weldedCount = welded;
            return ids;
        }

        static byte[] Inflate(byte[] packed, long cap, out int length)
        {
            using (var input = new MemoryStream(packed, false))
            using (var deflate = new DeflateStream(input, CompressionMode.Decompress))
            using (var output = new MemoryStream((int)Math.Min(cap, packed.Length * 4L + 64)))
            {
                var buffer = new byte[1 << 16];
                int read;
                while ((read = deflate.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (output.Length + read > cap)
                        throw new InvalidDataException($"it inflates past {N(cap)} bytes");
                    output.Write(buffer, 0, read);
                }
                length = (int)output.Length;
                return output.GetBuffer();
            }
        }

        static uint ZigZag(int value) => unchecked((uint)((value << 1) ^ (value >> 31)));
        static int UnZigZag(uint coded) => unchecked((int)(coded >> 1) ^ -(int)(coded & 1));

        static string N(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

        /// <summary>A growing byte buffer that writes varints.</summary>
        sealed class Writer
        {
            internal byte[] Buffer;
            internal int Length;

            internal Writer(long capacity) { Buffer = new byte[(int)Math.Min(Math.Max(capacity, 16), int.MaxValue / 2)]; }

            internal void Byte(byte value)
            {
                Reserve(1);
                Buffer[Length++] = value;
            }

            internal void UInt(uint value)
            {
                Reserve(5);
                while (value >= 0x80)
                {
                    Buffer[Length++] = (byte)(value | 0x80);
                    value >>= 7;
                }
                Buffer[Length++] = (byte)value;
            }

            void Reserve(int bytes)
            {
                if (Length + bytes <= Buffer.Length) return;
                Array.Resize(ref Buffer, Math.Max(Buffer.Length * 2, Length + bytes));
            }
        }

        /// <summary>Reads varints from the inflated stream; anything short or malformed throws <see cref="InvalidDataException"/>.</summary>
        sealed class Reader
        {
            readonly byte[] _bytes;
            readonly int _end;
            int _position;

            internal Reader(byte[] bytes, int length) { _bytes = bytes; _end = length; }

            internal int Remaining => _end - _position;

            internal int Byte()
            {
                if (_position >= _end) throw new InvalidDataException("the data ends early");
                return _bytes[_position++];
            }

            internal uint UInt()
            {
                if (_position >= _end) throw new InvalidDataException("the data ends early");
                uint b = _bytes[_position++];
                if (b < 0x80) return b;
                uint result = b & 0x7F;
                for (int shift = 7; ; shift += 7)
                {
                    if (_position >= _end) throw new InvalidDataException("the data ends early");
                    b = _bytes[_position++];
                    if (shift == 28)
                    {
                        if (b > 0x0F) throw new InvalidDataException("a number is longer than 32 bits");
                        return result | (b << 28);
                    }
                    result |= (b & 0x7F) << shift;
                    if (b < 0x80) return result;
                }
            }

            internal int Count(string what)
            {
                uint value = UInt();
                if (value > int.MaxValue) throw new InvalidDataException($"the {what} count {N(value)} is out of range");
                return (int)value;
            }
        }
    }
}
