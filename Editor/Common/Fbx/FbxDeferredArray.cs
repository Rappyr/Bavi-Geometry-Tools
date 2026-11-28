namespace BaviGeometry.Common
{
    /// <summary>
    /// A ZLIB ARRAY NOT DECODED YET (Docs/25, step L1). Decoding is most of the time a read takes
    /// (about 85% on the outfit), and most of a file's arrays are never needed for polygons:
    /// normals, tangents, weights and blendshape deltas (the body FBX has 832 blendshape
    /// geometries). So <see cref="FbxReader"/> keeps a compressed array as this placeholder, and
    /// <see cref="FbxNode"/> decodes it the first time the property is read. Never seen outside
    /// the two of them.
    ///
    /// The cheap checks (the length fits the bytes, the zlib header, the 1032-to-1 limit) are
    /// made when the file is read; the decoded size and the checksum when the array is decoded.
    /// Holds the file's bytes until then.
    /// </summary>
    internal sealed class FbxDeferredArray
    {
        readonly byte[] _file;
        readonly int _start, _stored, _length, _at;
        readonly char _type;
        readonly string _node;

        public FbxDeferredArray(byte[] file, int start, int stored, char type, int length, string node, int at)
        {
            _file = file;
            _start = start;
            _stored = stored;
            _type = type;
            _length = length;
            _node = node;
            _at = at;
        }

        /// <summary>The typed array. Throws <see cref="FbxFormatException"/> when the data is damaged.</summary>
        public object Decode() => FbxReader.DecodeZlibArray(_file, _start, _stored, _type, _length, _node, _at);
    }
}
