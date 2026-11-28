using UnityEngine;

namespace BaviGeometry.SimpleTransfer
{
    /// <summary>The outcome of a transfer that was confirmed and run.</summary>
    public sealed class SimpleTransferResult
    {
        public bool Success;
        public string AssetPath;
        public Mesh Mesh;
        public int ShapesWritten;
        public bool RendererRepointed;
        public string Message;
        public string LogReference;
    }
}
