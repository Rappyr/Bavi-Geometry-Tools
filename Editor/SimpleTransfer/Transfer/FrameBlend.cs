using UnityEngine;

namespace BaviGeometry.SimpleTransfer
{
    /// <summary>A shape's offsets at a weight, blended between its frames the way Unity does.</summary>
    public static class FrameBlend
    {
        public static Vector3[] At(Mesh mesh, int shape, float weight)
        {
            int n = mesh.vertexCount;
            var result = new Vector3[n];
            int frames = mesh.GetBlendShapeFrameCount(shape);
            if (frames == 0) return result;
            var lower = new Vector3[n];
            float firstWeight = mesh.GetBlendShapeFrameWeight(shape, 0);
            if (frames == 1 || weight <= firstWeight)
            {
                // Below the first frame, Unity scales the first frame from zero.
                mesh.GetBlendShapeFrameVertices(shape, 0, lower, null, null);
                float k = firstWeight != 0f ? weight / firstWeight : 0f;
                for (int i = 0; i < n; i++) result[i] = lower[i] * k;
                return result;
            }
            int upperFrame = 1;
            while (upperFrame < frames - 1 && mesh.GetBlendShapeFrameWeight(shape, upperFrame) < weight) upperFrame++;
            float wLow = mesh.GetBlendShapeFrameWeight(shape, upperFrame - 1);
            float wHigh = mesh.GetBlendShapeFrameWeight(shape, upperFrame);
            var upper = new Vector3[n];
            mesh.GetBlendShapeFrameVertices(shape, upperFrame - 1, lower, null, null);
            mesh.GetBlendShapeFrameVertices(shape, upperFrame, upper, null, null);
            float t = wHigh > wLow ? (weight - wLow) / (wHigh - wLow) : 1f;
            for (int i = 0; i < n; i++) result[i] = Vector3.LerpUnclamped(lower[i], upper[i], t);
            return result;
        }
    }
}
