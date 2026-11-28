using BaviGeometry.Common;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    public static class TransformAlignment
    {
        public static Vector3 TransformDisplacement(
            Vector3 displacement,
            Matrix4x4 sourceLocalToWorld,
            Matrix4x4 targetWorldToLocal)
        {
            Vector3 worldDisp = sourceLocalToWorld.MultiplyVector(displacement);
            return targetWorldToLocal.MultiplyVector(worldDisp);
        }

        public static Vector3[] TransformDisplacements(
            Vector3[] displacements,
            Matrix4x4 sourceLocalToWorld,
            Matrix4x4 targetWorldToLocal)
        {
            var result = new Vector3[displacements.Length];
            for (int i = 0; i < displacements.Length; i++)
                result[i] = TransformDisplacement(displacements[i], sourceLocalToWorld, targetWorldToLocal);
            return result;
        }

        public static Matrix4x4 ComputeDisplacementTransform(
            Transform sourceTransform,
            Transform targetTransform)
        {
            return targetTransform.worldToLocalMatrix * sourceTransform.localToWorldMatrix;
        }

        public static Vector3[] TransformDisplacementsPrecomputed(
            Vector3[] displacements,
            Matrix4x4 sourceToTarget)
        {
            var result = new Vector3[displacements.Length];
            if (displacements.Length > 1000)
            {
                System.Threading.Tasks.Parallel.For(0, displacements.Length, i =>
                {
                    result[i] = sourceToTarget.MultiplyVector(displacements[i]);
                });
            }
            else
            {
                for (int i = 0; i < displacements.Length; i++)
                    result[i] = sourceToTarget.MultiplyVector(displacements[i]);
            }
            return result;
        }

        public static float ComputeScaleRatio(Transform source, Transform target)
        {
            float sourceScale = source.lossyScale.magnitude;
            float targetScale = target.lossyScale.magnitude;
            if (targetScale < 1e-7f) return 1f;
            return sourceScale / targetScale;
        }

        public static float AdjustThresholdForScale(
            float baseThreshold, Transform source, Transform target)
        {
            float ratio = ComputeScaleRatio(source, target);
            return baseThreshold * Mathf.Min(ratio, 1f / ratio);
        }
    }
}
