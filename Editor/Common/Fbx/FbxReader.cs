using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace BaviGeometry.Common
{
    /// <summary>
    /// READS AN FBX FILE INTO ITS NODE TREE (Docs/25, step L1), with no FBX SDK. The polygons a
    /// mesh was authored with are in that tree; <see cref="FbxDocument"/> finds them.
    ///
    /// | File | Read |
    /// |---|---|
    /// | Binary FBX 7.1 to 7.7 (header <c>Kaydara FBX Binary</c>, version 7100 to 7700) | Yes: 32-bit records up to 7.4, 64-bit from 7.5; raw and zlib arrays (Blender mixes both in one file) |
    /// | ASCII FBX 7.x (first line <c>; FBX 7.4.0 project file</c>) | Yes |
    /// | FBX 6.x and older, binary or ASCII | Refused: another layout (ASCII 6.x arrays have no <c>*N</c>), and Unity imports no mesh from ASCII 6.x |
    /// | Anything else | Refused |
    ///
    /// BINARY RECORDS. A record is EndOffset, NumProperties, PropertyListLen (uint32 each up to
    /// 7.4, uint64 from 7.5), a one-byte name length, the name, the properties, then its child
    /// records up to EndOffset. Children are walked by EndOffset, not by the null record that
    /// closes a child list: Blender's writer also puts a null record after a node with neither
    /// properties nor children, and other writers leave it out, so both are accepted. The
    /// top-level list must end with its null record (a file cut between two top-level nodes is
    /// refused, not read short); the footer after it is ignored. ASCII files have no end marker,
    /// so an ASCII file cut between two top-level nodes reads as the shorter file.
    ///
    /// ZLIB ARRAYS. Unity's .NET has no ZLibStream, so the 2-byte zlib header is checked and
    /// skipped and the rest goes through <see cref="DeflateStream"/>; the decoded size must be
    /// exactly the array's length times its element size, and the Adler-32 checksum must agree
    /// (the FBX SDK checks it too, so Unity would refuse such a file). A zlib array is DECODED
    /// ON FIRST USE (<see cref="FbxNode"/>): decoding is about 85% of a full read, and the
    /// polygons need only a few arrays of each mesh geometry, not the normals, tangents, weights
    /// or blendshape deltas. Its length, header and size limit are checked when the file is
    /// read; its decoded size and checksum when it is used, so a damaged array that nothing
    /// reads is never reported.
    ///
    /// A DAMAGED FILE GIVES AN EXCEPTION, never a hang or a huge allocation. Every length is
    /// checked against the bytes that are really there before anything is allocated; a zlib
    /// array may not claim more than 1032 decoded bytes per stored byte (zlib's own limit);
    /// nesting deeper than <see cref="MaxDepth"/> is refused (real files nest about 6 deep), so a
    /// crafted file cannot overflow the stack. Every refusal is a <see cref="FbxFormatException"/>
    /// with a plain message; a file that cannot be opened gives the usual <see cref="IOException"/>.
    ///
    /// Little-endian machines only (every machine the Unity editor runs on).
    /// </summary>
    public static class FbxReader
    {
        /// <summary>The deepest nesting accepted. Real files nest about 6 deep.</summary>
        public const int MaxDepth = 64;

        static readonly byte[] BinaryMagic = Encoding.ASCII.GetBytes("Kaydara FBX Binary  \0");
        const int BinaryHeaderLength = 27;

        /// <summary>Reads the file at <paramref name="path"/>.</summary>
        public static FbxDocument Read(string path)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            return Read(File.ReadAllBytes(path));
        }

        /// <summary>Reads an FBX file held in memory.</summary>
        public static FbxDocument Read(byte[] bytes)
        {
            if (bytes == null) throw new ArgumentNullException(nameof(bytes));
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("The FBX reader needs a little-endian machine.");
            if (StartsWith(bytes, BinaryMagic))
                return new BinaryParser(bytes).Parse();
            if (StartsWith(bytes, Encoding.ASCII.GetBytes("Kaydara FBX Binary")))
                throw new FbxFormatException("This is not a binary FBX file: its header is damaged.");
            return AsciiParser.Parse(bytes);
        }

        static bool StartsWith(byte[] bytes, byte[] prefix)
        {
            if (bytes.Length < prefix.Length) return false;
            for (int i = 0; i < prefix.Length; i++)
                if (bytes[i] != prefix[i]) return false;
            return true;
        }

        internal static string VersionText(int version) => $"{version / 1000}.{version % 1000 / 100}";

        internal static FbxFormatException UnsupportedVersion(long version, string form)
        {
            // A number no FBX writer uses (a damaged header) is named as it is, not as "FBX -214748.-3".
            if (version < 1000 || version > 99999)
                return new FbxFormatException($"The {form} FBX file's header gives version {version}, which no FBX file has; the file is damaged.");
            string text = VersionText((int)version);
            if (version < 7000)
                return new FbxFormatException($"This is an FBX {text} file ({form}). Only FBX 7.x is read; re-export it as FBX 7.4 or newer (Blender's exporter writes 7.4).");
            return new FbxFormatException($"This is an FBX {text} file ({form}). Only FBX 7.x is read; this version is newer than the reader knows.");
        }

        // ------------------------------------------------------------------ binary

        sealed class BinaryParser
        {
            readonly byte[] _d;
            readonly int _version;
            readonly bool _wide;
            readonly int _nullLength;
            int _pos;

            public BinaryParser(byte[] data)
            {
                _d = data;
                if (data.Length < BinaryHeaderLength) throw new FbxFormatException("The binary FBX file is cut short inside its header.");
                uint version = ReadU32At(23);
                if (version < 7000 || version >= 8000) throw UnsupportedVersion(version, "binary");
                _version = (int)version;
                _wide = _version >= 7500;
                _nullLength = _wide ? 25 : 13;
                _pos = BinaryHeaderLength;
            }

            public FbxDocument Parse()
            {
                // The top-level list must end with its null record: every writer puts it there, and
                // without it a file cut exactly between two nodes would read as a shorter file.
                var top = new List<FbxNode>();
                while (true)
                {
                    if (_d.Length - _pos < _nullLength) throw Cut("before the end of the top-level node list");
                    if (ReadOffsetAt(_pos) == 0)
                    {
                        RequireNullRecord(_pos, _d.Length);
                        _pos += _nullLength;
                        break;   // the footer follows; it holds nothing the reader needs
                    }
                    top.Add(ReadNode(_d.Length, 0));
                }
                return new FbxDocument(_version, true, top);
            }

            FbxNode ReadNode(long limit, int depth)
            {
                int start = _pos;
                if (depth >= MaxDepth) throw new FbxFormatException($"The FBX file nests deeper than {MaxDepth} levels at byte {start}; it is damaged.");
                int headerLength = _wide ? 25 : 13;
                if (limit - _pos < headerLength) throw Cut($"in a node header at byte {start}");
                ulong end, count, listLength;
                if (_wide)
                {
                    end = ReadU64At(_pos); count = ReadU64At(_pos + 8); listLength = ReadU64At(_pos + 16);
                    _pos += 24;
                }
                else
                {
                    end = ReadU32At(_pos); count = ReadU32At(_pos + 4); listLength = ReadU32At(_pos + 8);
                    _pos += 12;
                }
                int nameLength = _d[_pos++];
                if (limit - _pos < nameLength) throw Cut($"in a node name at byte {start}");
                string name = Encoding.UTF8.GetString(_d, _pos, nameLength);
                _pos += nameLength;

                // A node with neither properties nor children, written without a closing record,
                // ends right after its name, so end == _pos is allowed.
                if (end < (ulong)_pos)
                    throw new FbxFormatException($"Node '{name}' at byte {start} says it ends at byte {end}, inside its own header. The file is damaged.");
                if (end > (ulong)limit)
                    throw new FbxFormatException($"Node '{name}' at byte {start} says it ends at byte {end}, outside the {(depth == 0 ? "file" : "node around it")} (which ends at byte {limit}). The file is damaged or cut short.");
                if (listLength > end - (ulong)_pos)
                    throw new FbxFormatException($"Node '{name}' at byte {start} says its properties take {listLength} bytes, more than the node holds.");
                // Every property takes at least 2 bytes (a type code and one byte of data), so a
                // count larger than half the list cannot be true; refusing it bounds the allocation.
                if (count > listLength / 2)
                    throw new FbxFormatException($"Node '{name}' at byte {start} says it has {count} properties in {listLength} bytes.");

                int listEnd = _pos + (int)listLength;
                var properties = count == 0 ? null : new object[count];
                for (int i = 0; i < (int)count; i++)
                    properties[i] = ReadProperty(listEnd, name);
                if (_pos != listEnd)
                    throw new FbxFormatException($"Node '{name}' at byte {start}: its properties end at byte {_pos}, not at byte {listEnd} as its header says.");

                List<FbxNode> children = null;
                int nodeEnd = (int)end;
                while (_pos < nodeEnd)
                {
                    if (nodeEnd - _pos >= _nullLength && ReadOffsetAt(_pos) == 0)
                    {
                        RequireNullRecord(_pos, nodeEnd);
                        _pos += _nullLength;
                        continue;
                    }
                    (children ?? (children = new List<FbxNode>())).Add(ReadNode(nodeEnd, depth + 1));
                }
                return new FbxNode(name, properties, children);
            }

            object ReadProperty(int limit, string node)
            {
                if (_pos >= limit) throw Cut($"in the properties of '{node}'");
                int at = _pos;
                char type = (char)_d[_pos++];
                switch (type)
                {
                    case 'Y': Need(2, limit, node); { short v = (short)(_d[_pos] | _d[_pos + 1] << 8); _pos += 2; return v; }
                    case 'C': Need(1, limit, node); return _d[_pos++] != 0;
                    case 'I': Need(4, limit, node); { int v = (int)ReadU32At(_pos); _pos += 4; return v; }
                    case 'F': Need(4, limit, node); { float v = BitConverter.ToSingle(_d, _pos); _pos += 4; return v; }
                    case 'D': Need(8, limit, node); { double v = BitConverter.ToDouble(_d, _pos); _pos += 8; return v; }
                    case 'L': Need(8, limit, node); { long v = (long)ReadU64At(_pos); _pos += 8; return v; }
                    case 'S':
                    case 'R':
                    {
                        Need(4, limit, node);
                        uint length = ReadU32At(_pos);
                        _pos += 4;
                        if (length > (uint)(limit - _pos)) throw new FbxFormatException($"A {(type == 'S' ? "string" : "raw")} property of '{node}' at byte {at} says it has {length} bytes, more than the node holds.");
                        int n = (int)length;
                        object v;
                        if (type == 'S') v = Encoding.UTF8.GetString(_d, _pos, n);
                        else { var raw = new byte[n]; Buffer.BlockCopy(_d, _pos, raw, 0, n); v = raw; }
                        _pos += n;
                        return v;
                    }
                    case 'd': return ReadArray(type, 8, limit, node, at);
                    case 'f': return ReadArray(type, 4, limit, node, at);
                    case 'l': return ReadArray(type, 8, limit, node, at);
                    case 'i': return ReadArray(type, 4, limit, node, at);
                    case 'b': return ReadArray(type, 1, limit, node, at);
                    default:
                        throw new FbxFormatException($"Unknown property type 0x{(int)type:X2} in '{node}' at byte {at}; the file is damaged.");
                }
            }

            object ReadArray(char type, int elementSize, int limit, string node, int at)
            {
                Need(12, limit, node);
                uint length = ReadU32At(_pos), encoding = ReadU32At(_pos + 4), stored = ReadU32At(_pos + 8);
                _pos += 12;
                if (stored > (uint)(limit - _pos))
                    throw new FbxFormatException($"An array in '{node}' at byte {at} says it takes {stored} bytes, more than the node holds.");
                long decoded = (long)length * elementSize;
                if (decoded > int.MaxValue - 64)
                    throw new FbxFormatException($"An array in '{node}' at byte {at} says it has {length} values, too many to read.");
                int dataStart = _pos;
                _pos += (int)stored;

                if (encoding == 0)
                {
                    if (stored != (ulong)decoded)
                        throw new FbxFormatException($"An array in '{node}' at byte {at} has {length} values of {elementSize} bytes but stores {stored} bytes.");
                    return ToTypedArray(type, _d, dataStart, (int)length);
                }
                if (encoding == 1)
                {
                    // zlib cannot compress better than about 1032 to 1; a larger claim is a damaged
                    // length, and refusing it here keeps a bad length from allocating gigabytes.
                    if (decoded > (long)stored * 1032 + 64)
                        throw new FbxFormatException($"A compressed array in '{node}' at byte {at} says it has {length} values in only {stored} bytes.");
                    CheckZlibHeader(_d, dataStart, (int)stored, node, at);
                    return new FbxDeferredArray(_d, dataStart, (int)stored, type, (int)length, node, at);
                }
                throw new FbxFormatException($"An array in '{node}' at byte {at} uses encoding {encoding}; only 0 (raw) and 1 (zlib) exist.");
            }

            void RequireNullRecord(int at, long limit)
            {
                if (limit - at < _nullLength) throw Cut($"in a closing record at byte {at}");
                for (int i = 0; i < _nullLength; i++)
                    if (_d[at + i] != 0)
                        throw new FbxFormatException($"A record at byte {at} says it ends at byte 0 but is not an empty closing record; the file is damaged.");
            }

            void Need(int bytes, int limit, string node)
            {
                if (limit - _pos < bytes) throw Cut($"in the properties of '{node}' at byte {_pos}");
            }

            FbxFormatException Cut(string where) =>
                new FbxFormatException($"The binary FBX {VersionText(_version)} file is cut short or damaged {where} ({_d.Length} bytes in all).");

            ulong ReadOffsetAt(int at) => _wide ? ReadU64At(at) : ReadU32At(at);

            uint ReadU32At(int at) => (uint)(_d[at] | _d[at + 1] << 8 | _d[at + 2] << 16 | _d[at + 3] << 24);

            ulong ReadU64At(int at) => ReadU32At(at) | (ulong)ReadU32At(at + 4) << 32;
        }

        // ------------------------------------------------------------------ arrays

        static int ElementSize(char type) => type == 'd' || type == 'l' ? 8 : type == 'b' ? 1 : 4;

        /// <summary>The typed array of <paramref name="length"/> values stored little-endian at <paramref name="offset"/>.</summary>
        static object ToTypedArray(char type, byte[] source, int offset, int length)
        {
            int size = length * ElementSize(type);
            switch (type)
            {
                case 'd': { var a = new double[length]; Buffer.BlockCopy(source, offset, a, 0, size); return a; }
                case 'f': { var a = new float[length]; Buffer.BlockCopy(source, offset, a, 0, size); return a; }
                case 'l': { var a = new long[length]; Buffer.BlockCopy(source, offset, a, 0, size); return a; }
                case 'i': { var a = new int[length]; Buffer.BlockCopy(source, offset, a, 0, size); return a; }
                default:
                {
                    var a = new bool[length];
                    for (int i = 0; i < length; i++) a[i] = source[offset + i] != 0;
                    return a;
                }
            }
        }

        static void CheckZlibHeader(byte[] file, int start, int stored, string node, int at)
        {
            if (stored < 6)
                throw new FbxFormatException($"A compressed array in '{node}' at byte {at} is too short to be zlib data.");
            int cmf = file[start], flg = file[start + 1];
            if ((cmf & 0x0F) != 8 || (cmf >> 4) > 7 || ((cmf << 8) | flg) % 31 != 0 || (flg & 0x20) != 0)
                throw new FbxFormatException($"A compressed array in '{node}' at byte {at} does not start with a zlib header.");
        }

        [ThreadStatic] static byte[] t_scratch;
        const int ScratchKeptBytes = 1 << 20;

        /// <summary>
        /// Decodes a zlib array (<see cref="FbxDeferredArray"/>): exactly <paramref name="length"/>
        /// values, no more and no fewer, with the right Adler-32 checksum. Safe on any thread.
        /// </summary>
        internal static object DecodeZlibArray(byte[] file, int start, int stored, char type, int length, string node, int at)
        {
            CheckZlibHeader(file, start, stored, node, at);
            int size = length * ElementSize(type);
            byte[] scratch = t_scratch ?? (t_scratch = new byte[0]);
            int got = 0;
            try
            {
                using (var input = new MemoryStream(file, start + 2, stored - 2, false))
                using (var inflate = new DeflateStream(input, CompressionMode.Decompress))
                {
                    while (got < size)
                    {
                        // Grow the buffer only as decoded bytes arrive, so a length that lies
                        // costs no more memory than the data really holds.
                        if (scratch.Length == got)
                        {
                            long grown = Math.Min(size, Math.Max(65536L, 2L * scratch.Length));
                            Array.Resize(ref scratch, (int)grown);
                            // Keep a small buffer for the next array; let a large one go, so the
                            // editor's main thread does not hold the largest array ever decoded.
                            t_scratch = scratch.Length <= ScratchKeptBytes ? scratch : null;
                        }
                        int n = inflate.Read(scratch, got, Math.Min(size, scratch.Length) - got);
                        if (n <= 0) break;
                        got += n;
                    }
                    if (got == size && inflate.Read(new byte[1], 0, 1) > 0)
                        throw new FbxFormatException($"A compressed array in '{node}' at byte {at} holds more data than its length says.");
                }
            }
            catch (FbxFormatException) { throw; }
            catch (Exception e) when (!(e is OutOfMemoryException || e is StackOverflowException || e is System.Threading.ThreadAbortException))
            {
                throw new FbxFormatException($"A compressed array in '{node}' at byte {at} is damaged: {e.Message}", e);
            }
            if (got != size)
                throw new FbxFormatException($"A compressed array in '{node}' at byte {at} decodes to {got} bytes; its length says {size}.");
            uint expected = (uint)(file[start + stored - 4] << 24 | file[start + stored - 3] << 16 | file[start + stored - 2] << 8 | file[start + stored - 1]);
            if (Adler32(scratch, size) != expected)
                throw new FbxFormatException($"A compressed array in '{node}' at byte {at} fails its checksum; the file is damaged.");
            return ToTypedArray(type, scratch, 0, length);
        }

        static uint Adler32(byte[] data, int count)
        {
            uint a = 1, b = 0;
            int i = 0;
            while (i < count)
            {
                int end = Math.Min(count, i + 5552);   // the longest run before the sums can overflow
                for (; i < end; i++) { a += data[i]; b += a; }
                a %= 65521;
                b %= 65521;
            }
            return b << 16 | a;
        }

        // ------------------------------------------------------------------ ASCII

        /// <summary>
        /// ASCII FBX 7.x. The grammar, as the FBX SDK and Blender write it:
        ///
        /// | Element | Form |
        /// |---|---|
        /// | Comment | <c>;</c> to the end of the line; the first line names the version: <c>; FBX 7.4.0 project file</c> |
        /// | Node | <c>Name:</c>, then comma-separated values, then an optional <c>{ ... }</c> holding child nodes |
        /// | Value | a string in double quotes (<c>&amp;quot;</c> is a quote inside it), a number (<c>-0.5</c>, <c>1e-05</c>), or a bare word (<c>Y</c>, <c>T</c>) |
        /// | Array | <c>Name: *N {</c> then one child <c>a:</c> holding N comma-separated numbers, which may wrap lines |
        /// | Infinity and NaN | as the C runtime that wrote the file prints them: <c>1.#INF</c>, <c>-1.#IND</c>, <c>1.#QNAN</c> (older Windows runtimes), or <c>inf</c>, <c>-inf</c>, <c>nan</c>, <c>-nan(ind)</c> (newer ones and other systems) |
        ///
        /// Newlines are blanks except that they end a comment. A comment also ends at a lone CR,
        /// so a file with old Mac line endings does not read as one long comment (an empty file).
        /// The version comes from the first comment, or else from <c>FBXHeaderExtension/FBXVersion</c>.
        /// </summary>
        sealed class AsciiParser
        {
            enum Tok { End, Key, Str, Num, Count, Bare, Open, Close, Comma }

            readonly string _s;
            int _pos;
            Tok _tok;
            int _tokStart, _tokEnd;     // the token's text, without the colon of a key or the quotes of a string

            AsciiParser(string text) { _s = text; }

            public static FbxDocument Parse(byte[] bytes)
            {
                int skip = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
                for (int i = skip; i < Math.Min(bytes.Length, 4096); i++)
                    if (bytes[i] == 0) throw NotFbx();
                string text = new UTF8Encoding(false, false).GetString(bytes, skip, bytes.Length - skip);

                int headerVersion = HeaderVersion(text);
                if (headerVersion > 0 && (headerVersion < 7000 || headerVersion >= 8000))
                    throw UnsupportedVersion(headerVersion, "ASCII");

                var parser = new AsciiParser(text);
                List<FbxNode> top;
                try
                {
                    parser.Next();
                    top = parser.NodeList(false, 0);
                }
                catch (FbxFormatException e) when (headerVersion == 0)
                {
                    throw new FbxFormatException("This is not an FBX file: it is neither binary FBX nor ASCII FBX 7.x.", e);
                }

                int version = headerVersion;
                if (version == 0)
                {
                    var header = Find(top, "FBXHeaderExtension")?.Child("FBXVersion");
                    if (header == null || header.Properties.Count == 0 || !(header.Properties[0] is int v))
                        throw NotFbx();
                    version = v;
                    if (version < 7000 || version >= 8000) throw UnsupportedVersion(version, "ASCII");
                }
                return new FbxDocument(version, false, top);
            }

            static FbxFormatException NotFbx() =>
                new FbxFormatException("This is not an FBX file: it is neither binary FBX nor ASCII FBX 7.x.");

            static FbxNode Find(List<FbxNode> nodes, string name)
            {
                foreach (var n in nodes) if (n.Name == name) return n;
                return null;
            }

            /// <summary>The version in a first line "; FBX 7.4.0 project file", as 7400; 0 when there is no such line.</summary>
            static int HeaderVersion(string text)
            {
                int i = 0;
                while (i < text.Length && (text[i] == ' ' || text[i] == '\t' || text[i] == '\r' || text[i] == '\n')) i++;
                const string prefix = "; FBX ";
                if (string.CompareOrdinal(text, i, prefix, 0, prefix.Length) != 0) return 0;
                i += prefix.Length;
                int major = Digits(text, ref i);
                if (major < 0 || i >= text.Length || text[i] != '.') return 0;
                i++;
                int minor = Digits(text, ref i);
                if (minor < 0) return 0;
                if (major > 99 || minor > 9) return 0;
                return major * 1000 + minor * 100;
            }

            static int Digits(string s, ref int i)
            {
                int start = i, v = 0;
                while (i < s.Length && s[i] >= '0' && s[i] <= '9' && i - start < 6) v = v * 10 + (s[i++] - '0');
                return i == start ? -1 : v;
            }

            // -------------------------------------------------------------- tokens

            static bool IsNameStart(char c) => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_';
            static bool IsNameChar(char c) => IsNameStart(c) || (c >= '0' && c <= '9');
            static bool IsKeyChar(char c) => IsNameChar(c) || c == '|' || c == '-';

            void Next()
            {
                string s = _s;
                int n = s.Length;
                while (_pos < n)
                {
                    char c = s[_pos];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n') { _pos++; continue; }
                    if (c == ';') { while (_pos < n && s[_pos] != '\n' && s[_pos] != '\r') _pos++; continue; }
                    break;
                }
                if (_pos >= n) { _tok = Tok.End; _tokStart = _tokEnd = n; return; }

                char ch = s[_pos];
                int start = _pos;
                switch (ch)
                {
                    case '{': _tok = Tok.Open; _tokStart = start; _tokEnd = ++_pos; return;
                    case '}': _tok = Tok.Close; _tokStart = start; _tokEnd = ++_pos; return;
                    case ',': _tok = Tok.Comma; _tokStart = start; _tokEnd = ++_pos; return;
                    case '"':
                    {
                        int close = s.IndexOf('"', start + 1);
                        if (close < 0) throw Error(start, "a string has no closing quote");
                        _tok = Tok.Str; _tokStart = start + 1; _tokEnd = close; _pos = close + 1;
                        return;
                    }
                    case '*':
                    {
                        _pos++;
                        while (_pos < n && s[_pos] >= '0' && s[_pos] <= '9') _pos++;
                        if (_pos == start + 1) throw Error(start, "'*' is not followed by an array length");
                        _tok = Tok.Count; _tokStart = start + 1; _tokEnd = _pos;
                        return;
                    }
                }
                if (IsNameStart(ch))
                {
                    int i = start + 1;
                    while (i < n && IsKeyChar(s[i])) i++;
                    if (i < n && s[i] == ':') { _tok = Tok.Key; _tokStart = start; _tokEnd = i; _pos = i + 1; return; }
                    int special = SpecialNumberLength(s, start);
                    if (special > 0) { _tok = Tok.Num; _tokStart = start; _tokEnd = _pos = start + special; return; }
                    i = start + 1;
                    while (i < n && IsNameChar(s[i])) i++;
                    _tok = Tok.Bare; _tokStart = start; _tokEnd = i; _pos = i;
                    return;
                }
                if ((ch == '-' || ch == '+') && start + 1 < n && IsNameStart(s[start + 1]))
                {
                    // -inf, -nan(ind): a sign before a word is a number only when the word is one.
                    int special = SpecialNumberLength(s, start + 1);
                    if (special == 0) throw Error(start, "a number has no digits");
                    _tok = Tok.Num; _tokStart = start; _tokEnd = _pos = start + 1 + special;
                    return;
                }
                if (ch == '-' || ch == '+' || ch == '.' || (ch >= '0' && ch <= '9'))
                {
                    int i = start;
                    if (s[i] == '-' || s[i] == '+') i++;
                    int digits = 0;
                    while (i < n && s[i] >= '0' && s[i] <= '9') { i++; digits++; }
                    if (i < n && s[i] == '.') { i++; while (i < n && s[i] >= '0' && s[i] <= '9') { i++; digits++; } }
                    if (digits == 0) throw Error(start, "a number has no digits");
                    if (i < n && (s[i] == 'e' || s[i] == 'E'))
                    {
                        int j = i + 1;
                        if (j < n && (s[j] == '-' || s[j] == '+')) j++;
                        int k = j;
                        while (k < n && s[k] >= '0' && s[k] <= '9') k++;
                        if (k > j) i = k;
                    }
                    // Windows' C runtime writes infinities and NaNs as 1.#INF, -1.#IND, 1.#QNAN.
                    if (i < n && s[i] == '#') { i++; while (i < n && IsNameChar(s[i])) i++; }
                    _tok = Tok.Num; _tokStart = start; _tokEnd = i; _pos = i;
                    return;
                }
                throw Error(start, $"unexpected character '{ch}'");
            }

            /// <summary>
            /// The length of the word at <paramref name="i"/> when it is <c>inf</c>, <c>infinity</c> or
            /// <c>nan</c> in any case (<c>nan</c> may carry a <c>(ind)</c> or <c>(snan)</c> tag); else 0.
            /// </summary>
            static int SpecialNumberLength(string s, int i)
            {
                int j = i;
                while (j < s.Length && IsNameChar(s[j])) j++;
                int length = j - i;
                if (length == 3 && IsWord(s, i, "inf") || length == 8 && IsWord(s, i, "infinity")) return length;
                if (length != 3 || !IsWord(s, i, "nan")) return 0;
                if (j < s.Length && s[j] == '(')
                {
                    int close = j + 1;
                    while (close < s.Length && IsNameChar(s[close])) close++;
                    if (close < s.Length && s[close] == ')') j = close + 1;
                }
                return j - i;
            }

            static bool IsWord(string s, int i, string word) =>
                string.Compare(s, i, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0;

            FbxFormatException Error(int at, string what)
            {
                int line = 1;
                for (int i = 0; i < at && i < _s.Length; i++) if (_s[i] == '\n') line++;
                return new FbxFormatException($"ASCII FBX, line {line}: {what}.");
            }

            string TokenText => _s.Substring(_tokStart, _tokEnd - _tokStart);

            // -------------------------------------------------------------- nodes

            List<FbxNode> NodeList(bool insideBraces, int depth)
            {
                if (depth >= MaxDepth) throw Error(_tokStart, $"nodes nest deeper than {MaxDepth} levels");
                var nodes = new List<FbxNode>();
                while (true)
                {
                    switch (_tok)
                    {
                        case Tok.End:
                            if (insideBraces) throw Error(_tokStart, "the file ends before a '}'");
                            return nodes;
                        case Tok.Close:
                            if (!insideBraces) throw Error(_tokStart, "a '}' closes nothing");
                            Next();
                            return nodes;
                        case Tok.Key:
                            nodes.Add(ReadNode(depth));
                            break;
                        default:
                            throw Error(_tokStart, $"a node name ('Name:') was expected, not '{TokenText}'");
                    }
                }
            }

            FbxNode ReadNode(int depth)
            {
                string name = TokenText;
                int nameAt = _tokStart;
                Next();
                List<object> values = null;
                long arrayLength = -1;
                while (true)
                {
                    if (_tok == Tok.Comma) { Next(); continue; }
                    if (_tok == Tok.Count)
                    {
                        if (!long.TryParse(TokenText, NumberStyles.None, CultureInfo.InvariantCulture, out arrayLength) || arrayLength > int.MaxValue)
                            throw Error(_tokStart, "an array length is too large");
                        Next();
                        continue;
                    }
                    if (_tok == Tok.Str) { (values ?? (values = new List<object>())).Add(_s.Substring(_tokStart, _tokEnd - _tokStart).Replace("&quot;", "\"")); Next(); continue; }
                    if (_tok == Tok.Num) { (values ?? (values = new List<object>())).Add(Number(_tokStart, _tokEnd)); Next(); continue; }
                    if (_tok == Tok.Bare) { (values ?? (values = new List<object>())).Add(TokenText); Next(); continue; }
                    break;
                }

                if (arrayLength >= 0)
                {
                    if (values != null) throw Error(nameAt, $"'{name}' has both an array length and values");
                    if (_tok != Tok.Open) throw Error(_tokStart, $"the array '{name}' has no '{{'");
                    Next();
                    object array = ReadArrayBody(name, (int)arrayLength);
                    return new FbxNode(name, new[] { array });
                }

                List<FbxNode> children = null;
                if (_tok == Tok.Open)
                {
                    Next();
                    children = NodeList(true, depth + 1);
                }
                return new FbxNode(name, values, children);
            }

            /// <summary>After "Name: *N {": an optional "a:" and N numbers, then "}".</summary>
            object ReadArrayBody(string name, int expected)
            {
                int at = _tokStart;
                // Never trust N for the allocation: a value takes at least two characters ("0,").
                int capacity = Math.Min(expected, (_s.Length - _pos) / 2 + 1);
                long[] longs = new long[capacity];
                double[] doubles = null;
                int count = 0;
                bool fitsInt = true;
                if (_tok == Tok.Key)
                {
                    if (TokenText != "a") throw Error(_tokStart, $"the array '{name}' holds '{TokenText}:' instead of 'a:'");
                    Next();
                    while (true)
                    {
                        if (_tok == Tok.Comma) { Next(); continue; }
                        if (_tok != Tok.Num) break;
                        if (count == expected) throw Error(at, $"the array '{name}' says *{expected} but holds more values");
                        if (count == capacity)
                        {
                            capacity = Math.Min(expected, capacity * 2 + 16);
                            if (doubles != null) Array.Resize(ref doubles, capacity); else Array.Resize(ref longs, capacity);
                        }
                        bool whole = IsWholeNumber(_tokStart, _tokEnd);
                        if (doubles == null && whole && long.TryParse(_s.Substring(_tokStart, _tokEnd - _tokStart), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long l))
                        {
                            longs[count++] = l;
                            if (l < int.MinValue || l > int.MaxValue) fitsInt = false;
                        }
                        else
                        {
                            if (doubles == null)
                            {
                                doubles = new double[capacity];
                                for (int i = 0; i < count; i++) doubles[i] = longs[i];
                                longs = null;
                            }
                            doubles[count++] = ParseDouble(_tokStart, _tokEnd);
                        }
                        Next();
                    }
                }
                if (_tok != Tok.Close) throw Error(_tokStart, $"the array '{name}' is not closed by '}}'");
                Next();
                if (count != expected) throw Error(at, $"the array '{name}' says *{expected} but holds {count} values");

                if (doubles != null)
                {
                    if (doubles.Length != count) Array.Resize(ref doubles, count);
                    return doubles;
                }
                if (!fitsInt)
                {
                    if (longs.Length != count) Array.Resize(ref longs, count);
                    return longs;
                }
                var ints = new int[count];
                for (int i = 0; i < count; i++) ints[i] = (int)longs[i];
                return ints;
            }

            bool IsWholeNumber(int start, int end)
            {
                for (int i = start; i < end; i++)
                {
                    char c = _s[i];
                    if (c == '.' || c == 'e' || c == 'E' || c == '#') return false;
                }
                return true;
            }

            object Number(int start, int end)
            {
                if (IsWholeNumber(start, end) &&
                    long.TryParse(_s.Substring(start, end - start), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long l))
                {
                    if (l >= int.MinValue && l <= int.MaxValue) return (int)l;
                    return l;
                }
                return ParseDouble(start, end);
            }

            double ParseDouble(int start, int end)
            {
                string text = _s.Substring(start, end - start);
                int hash = text.IndexOf('#');
                if (hash >= 0)
                {
                    string kind = text.Substring(hash + 1).ToUpperInvariant();
                    bool negative = text.StartsWith("-", StringComparison.Ordinal);
                    if (kind.StartsWith("INF", StringComparison.Ordinal)) return negative ? double.NegativeInfinity : double.PositiveInfinity;
                    return double.NaN;
                }
                // inf, -inf, nan, -nan(ind): the tokenizer lets a number hold letters only in these words.
                int letter = text[0] == '-' || text[0] == '+' ? 1 : 0;
                if (letter < text.Length && (text[letter] == 'i' || text[letter] == 'I'))
                    return text[0] == '-' ? double.NegativeInfinity : double.PositiveInfinity;
                if (letter < text.Length && (text[letter] == 'n' || text[letter] == 'N'))
                    return double.NaN;
                if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                    throw Error(start, $"'{text}' is not a number");
                return d;
            }
        }
    }
}
