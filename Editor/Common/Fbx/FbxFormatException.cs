using System;

namespace BaviGeometry.Common
{
    /// <summary>
    /// AN FBX FILE WE CANNOT READ (Docs/25, step L1): a version we do not read (6.x and older,
    /// 8.x and newer), a file that is not FBX, or a file that is cut short or damaged.
    ///
    /// The message is meant for the run log and the window as it is: plain words, the file's
    /// version where known, and the byte offset or line where the reader stopped. Every failure
    /// of <see cref="FbxReader"/> and of <see cref="FbxPolygonMesh"/> is this one type, so a caller
    /// catches one exception and says "no polygons from this file" without guessing.
    /// </summary>
    public sealed class FbxFormatException : Exception
    {
        public FbxFormatException(string message) : base(message) { }
        public FbxFormatException(string message, Exception inner) : base(message, inner) { }
    }
}
