using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEngine;

namespace BaviGeometry.MeshEditor.SculptTools
{
    public enum WeightBlendMode
    {
        Replace,
        Add,
        Subtract,
        Multiply
    }

    /// <summary>
    /// Shared settings for sculpt brushes (Grab, Elastic Grab).
    /// </summary>
    public class SculptBrushSettings
    {
        /// <summary>World-space brush radius.</summary>
        public float Radius = 0.1f;

        /// <summary>Brush strength multiplier (0..1).</summary>
        public float Strength = 0.5f;

        /// <summary>When true, only topology-connected vertices within radius are affected.</summary>
        public bool ConnectedOnly = false;

        /// <summary>
        /// Soft Ends (2.0.89): the curve starts flat at the centre and ends flat at the rim
        /// (Falloff.Soft), so a coarse layer does not let the one under it through. On by default.
        /// The geometry brushes read it (Grab, Elastic Grab, Shape Smooth, the Undo Brush, Shape
        /// Erase); the weight brushes keep the exact curves.
        /// </summary>
        public bool SoftEnds = true;

        /// <summary>Falloff curve shared by sculpt brushes, including Grab and Elastic Grab.</summary>
        public FalloffType Falloff = FalloffType.Smooth;

        /// <summary>Target weight for Draw / Gradient / Flood fill tools (0..1).</summary>
        public float TargetWeight = 1.0f;

        /// <summary>
        /// Composition mode for direct weight-writing paint tools.
        /// Smooth and Restore keep their own semantics.
        /// </summary>
        public WeightBlendMode PaintBlendMode = WeightBlendMode.Replace;

        // ── Interactive adjustment state (F / Shift+F / Ctrl+F) ──

        public bool IsAdjustingRadius;
        public bool IsAdjustingStrength;
        public bool IsAdjustingTargetWeight;
        public Vector2 AdjustCenter;      // Screen position where F was pressed
        public float AdjustStartValue;     // Value when adjustment started

        /// <summary>Begin interactive radius adjustment (F key).</summary>
        public void BeginRadiusAdjust(Vector2 mousePos)
        {
            IsAdjustingRadius = true;
            IsAdjustingStrength = false;
            IsAdjustingTargetWeight = false;
            AdjustCenter = mousePos;
            AdjustStartValue = Radius;
        }

        /// <summary>Begin interactive strength adjustment (Shift+F key).</summary>
        public void BeginStrengthAdjust(Vector2 mousePos)
        {
            IsAdjustingStrength = true;
            IsAdjustingRadius = false;
            IsAdjustingTargetWeight = false;
            AdjustCenter = mousePos;
            AdjustStartValue = Strength;
        }

        /// <summary>Begin interactive target weight adjustment (Ctrl+F key).</summary>
        public void BeginTargetWeightAdjust(Vector2 mousePos)
        {
            IsAdjustingTargetWeight = true;
            IsAdjustingRadius = false;
            IsAdjustingStrength = false;
            AdjustCenter = mousePos;
            AdjustStartValue = TargetWeight;
        }

        /// <summary>Update during adjustment. Returns true if still adjusting.</summary>
        public bool UpdateAdjust(Vector2 mousePos)
        {
            if (!IsAdjustingRadius && !IsAdjustingStrength && !IsAdjustingTargetWeight) return false;

            float delta = (mousePos.x - AdjustCenter.x) * 0.005f;

            if (IsAdjustingRadius)
                Radius = Mathf.Max(0.001f, AdjustStartValue + delta * AdjustStartValue * 2f);
            else if (IsAdjustingStrength)
                Strength = Mathf.Clamp01(AdjustStartValue + delta);
            else if (IsAdjustingTargetWeight)
                TargetWeight = Mathf.Clamp01(AdjustStartValue + delta);

            return true;
        }

        /// <summary>Confirm and end adjustment.</summary>
        public void EndAdjust()
        {
            IsAdjustingRadius = false;
            IsAdjustingStrength = false;
            IsAdjustingTargetWeight = false;
        }

        /// <summary>Cancel adjustment, restoring original value.</summary>
        public void CancelAdjust()
        {
            if (IsAdjustingRadius) Radius = AdjustStartValue;
            if (IsAdjustingStrength) Strength = AdjustStartValue;
            if (IsAdjustingTargetWeight) TargetWeight = AdjustStartValue;
            IsAdjustingRadius = false;
            IsAdjustingStrength = false;
            IsAdjustingTargetWeight = false;
        }

        public bool IsAdjusting => IsAdjustingRadius || IsAdjustingStrength || IsAdjustingTargetWeight;
    }
}
