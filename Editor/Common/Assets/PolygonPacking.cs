using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;

namespace BaviGeometry.Common
{
    /// <summary>
    /// HOW A POLYGON RECORD HOLDS ITS DATA: <see cref="PolygonData"/> as one Deflate-compressed
    /// stream of varints (Docs/25). Raw <c>int[]</c> arrays would grow a Trousers <c>.mesh</c> by
    /// 45% (Force Text writes them as hex); this stream is a few percent.
    ///
    /// The stream, in order. Every number is an unsigned LEB128 varint (7 bits per byte, low
    /// bits first, the high bit set on every byte but the last; at most 5 bytes):
    ///
    /// | # | Values | Coded as | Why |
    /// |---|---|---|---|
    /// | 1 | The format, 1 | One byte | Refuse a stream this code cannot read |
    /// | 2 | Triangle count T, polygon count P, corner count C | Varints | Every length is known, and checked, before anything is allocated |
    /// | 3 | <see cref="PolygonData.TrianglePolygon"/>, T values | Zigzag of the difference from the previous value (the first from 0) | Neighbouring triangles share or follow a polygon: small numbers |
    /// | 4 | <see cref="PolygonData.CornerSlot"/>, 3T values | slot + 1 (0 for -1) | Slots are small; a varint, not a byte, because a polygon can have more than 256 corners |
    /// | 5 | Polygon sizes, P values | Varints | Smaller than start offsets; the starts are their running sum |
    /// | 6 | <see cref="PolygonData.PolygonPoints"/>, C values | Zigzag of the difference from the previous value (the first from 0) | A polygon's corners are near each other in the file's point order |
    /// | 7 | <see cref="PolygonData.PointCount"/> | Varint | |
    ///
    /// Nothing may follow. Differences wrap at 32 bits, so any int round-trips exactly.
    ///
    /// Unpacking trusts nothing, and never throws:
    ///
    /// | Check | Why |
    /// |---|---|
    /// | The inflated stream is at most 256 MiB and at most 1032 times the packed size | Deflate cannot expand more than about 1032 to 1. The Trousers' stream is about 1 MB, so 256 MiB leaves room for meshes far beyond an avatar while a small hostile stream cannot make it inflate gigabytes |
    /// | T equals the record's triangle count, read at the header | The triangle arrays are then no larger than the mesh's own |
    /// | Every count fits in the bytes that remain (each value takes at least one) before its array is made | A stream that claims 100,000,000 polygons is refused with no allocation; the arrays never outgrow the stream |
    /// | The sizes add up to C, nothing is left over, and the result passes <see cref="PolygonData.Validate"/> | |
    ///
    /// The format is stored in users' files: never change format 1. A new layout is format 2,
    /// read beside it.
    /// </summary>
    internal static class PolygonPacking
    {
        internal const byte Format = 1;

        /// <summary>The largest stream unpacking will inflate, whatever the packed size (class summary).</summary>
        internal const long MaxInflatedBytes = 1L << 28;

        /// <summary>Deflate cannot expand more than about 1032 to 1; more means a damaged or hostile stream.</summary>
        const long MaxInflateRatio = 1032;

        /// <summary>
        /// <paramref name="data"/> packed. It need not pass <see cref="PolygonData.Validate"/> (the
        /// tests pack broken data on purpose), but it must be expressible: offsets that start at 0,
        /// never decrease and end at the corner count, slots of -1 or more, and a point count of 0
        /// or more.
        /// </summary>
        internal static byte[] Pack(PolygonData data)
        {
            byte[] raw = Encode(data, out int length);
            return Deflate(raw, length);
        }

        /// <summary>The varint stream before Deflate (<paramref name="length"/> bytes of the returned buffer).</summary>
        internal static byte[] Encode(PolygonData data, out int length)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            int triangles = data.TriangleCount, polygons = data.PolygonCount, corners = data.PolygonPoints.Length;
            if (data.CornerSlot.Length != 3L * triangles)
                throw new ArgumentException($"{data.CornerSlot.Length} corner slots for {triangles} triangles.", nameof(data));
            if (data.PolygonStart[0] != 0 || data.PolygonStart[polygons] != corners)
                throw new ArgumentException("The polygon offsets do not run from 0 to the corner count.", nameof(data));
            if (data.PointCount < 0)
                throw new ArgumentException($"Point count {data.PointCount}.", nameof(data));

            var w = new Writer(64 + 2L * triangles + 3L * triangles + polygons + 2L * corners);
            w.Byte(Format);
            w.UInt((uint)triangles);
            w.UInt((uint)polygons);
            w.UInt((uint)corners);

            int previous = 0;
            foreach (int polygon in data.TrianglePolygon)
            {
                w.UInt(ZigZag(unchecked(polygon - previous)));
                previous = polygon;
            }
            foreach (int slot in data.CornerSlot)
            {
                if (slot < -1) throw new ArgumentException($"Corner slot {slot}.", nameof(data));
                w.UInt(unchecked((uint)slot + 1u));
            }
            for (int p = 0; p < polygons; p++)
            {
                int size = data.PolygonStart[p + 1] - data.PolygonStart[p];
                if (size < 0) throw new ArgumentException($"Polygon {p} has {size} corners.", nameof(data));
                w.UInt((uint)size);
            }
            previous = 0;
            foreach (int point in data.PolygonPoints)
            {
                w.UInt(ZigZag(unchecked(point - previous)));
                previous = point;
            }
            w.UInt((uint)data.PointCount);

            length = w.Length;
            return w.Buffer;
        }

        /// <summary>
        /// The data in <paramref name="packed"/>, checked as the class summary says. False, with
        /// the reason in plain words in <paramref name="problem"/>, for anything damaged or
        /// inconsistent; it never throws.
        /// </summary>
        internal static bool TryUnpack(byte[] packed, out PolygonData data, out string problem) =>
            TryUnpack(packed, -1, MaxInflatedBytes, out data, out problem);

        /// <summary>As <see cref="TryUnpack(byte[], out PolygonData, out string)"/>, for a stream that must hold <paramref name="expectedTriangles"/> triangles.</summary>
        internal static bool TryUnpack(byte[] packed, int expectedTriangles, out PolygonData data, out string problem) =>
            TryUnpack(packed, expectedTriangles, MaxInflatedBytes, out data, out problem);

        /// <summary>
        /// The full form. <paramref name="expectedTriangles"/> is -1 for any count.
        /// <paramref name="maxInflatedBytes"/> exists so a test can reach the cap without inflating 256 MiB.
        /// </summary>
        internal static bool TryUnpack(byte[] packed, int expectedTriangles, long maxInflatedBytes, out PolygonData data, out string problem)
        {
            data = null;
            if (packed == null || packed.Length == 0) { problem = "there is no packed data"; return false; }

            byte[] raw;
            int length;
            try
            {
                raw = Inflate(packed, Math.Min(maxInflatedBytes, packed.Length * MaxInflateRatio + 64), out length);
            }
            catch (Exception e)
            {
                problem = "the packed data does not inflate (" + e.Message + ")";
                return false;
            }

            try
            {
                PolygonData unpacked = Decode(raw, length, expectedTriangles);
                if (!unpacked.Validate(out problem)) return false;
                data = unpacked;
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

        /// <summary>The varint stream read back, every length checked before its array is made. Throws <see cref="InvalidDataException"/>.</summary>
        internal static PolygonData Decode(byte[] raw, int length, int expectedTriangles = -1)
        {
            var r = new Reader(raw, length);
            int format = r.Byte();
            if (format != Format)
                throw new InvalidDataException($"packing format {format} is unknown (this version reads format {Format})");

            int triangles = r.Count("triangle"), polygons = r.Count("polygon"), corners = r.Count("corner");
            if (expectedTriangles >= 0 && triangles != expectedTriangles)
                throw new InvalidDataException($"the packed data covers {N(triangles)} triangles, the record says {N(expectedTriangles)}");
            long least = 4L * triangles + polygons + corners + 1;
            if (least > r.Remaining)
                throw new InvalidDataException(
                    $"the counts ({N(triangles)} triangles, {N(polygons)} polygons, {N(corners)} corners) need at least {N(least)} bytes, the data holds {N(r.Remaining)}");

            var trianglePolygon = new int[triangles];
            int previous = 0;
            for (int t = 0; t < triangles; t++)
            {
                previous = unchecked(previous + UnZigZag(r.UInt()));
                trianglePolygon[t] = previous;
            }

            var cornerSlot = new int[3 * triangles];
            for (int i = 0; i < cornerSlot.Length; i++)
            {
                uint coded = r.UInt();
                if (coded > 0x80000000u) throw new InvalidDataException($"corner slot {N(coded - 1)} of triangle {N(i / 3)} is out of range");
                cornerSlot[i] = unchecked((int)(coded - 1u));
            }

            var polygonStart = new int[polygons + 1];
            long sum = 0;
            for (int p = 0; p < polygons; p++)
            {
                sum += r.UInt();
                if (sum > corners) throw new InvalidDataException($"the polygon sizes add up to more than the {N(corners)} corners");
                polygonStart[p + 1] = (int)sum;
            }
            if (sum != corners) throw new InvalidDataException($"the polygon sizes add up to {N(sum)}, not to the {N(corners)} corners");

            var polygonPoints = new int[corners];
            previous = 0;
            for (int i = 0; i < corners; i++)
            {
                previous = unchecked(previous + UnZigZag(r.UInt()));
                polygonPoints[i] = previous;
            }

            int pointCount = r.Count("point");
            if (r.Remaining != 0) throw new InvalidDataException($"{N(r.Remaining)} bytes are left over after the data");
            return new PolygonData(pointCount, trianglePolygon, cornerSlot, polygonStart, polygonPoints);
        }

        internal static byte[] Deflate(byte[] raw, int length)
        {
            using (var output = new MemoryStream(length / 3 + 64))
            {
                using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, true))
                    deflate.Write(raw, 0, length);
                return output.ToArray();
            }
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
