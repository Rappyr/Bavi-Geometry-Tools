using BaviGeometry.Common;
using System.Collections.Generic;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.SculptTools
{
    static class WeightPaintBlendUtility
    {
        const float ReplaceSnapEpsilon = 1e-3f;

        // Framerate-independent exponential approach used by Draw / Average / Restore.
        // The snap epsilon clamps the asymptotic tail so weights reach the exact
        // target instead of stalling at ~0.001. RestoreApproachSpeed is the default
        // value users can override via MeshEditorSession.WeightPaintBrushSpeed.
        internal const float BrushSnapEpsilon = 1e-3f;
        internal const float RestoreApproachSpeed = 20f;
        // Legacy alias kept so external callers don't break — same value as BrushSnapEpsilon.
        internal const float RestoreSnapEpsilon = BrushSnapEpsilon;

        /// <summary>
        /// Framerate-independent approach toward <paramref name="target"/>.
        /// alpha = 1 - exp(-falloff * strength * dt * speed). Snap-to-target inside
        /// epsilon guarantees exact convergence (no asymptotic stall).
        /// </summary>
        internal static float ComputeBrushApproach(float current, float target,
            float falloff, float strength, float dt, float speed)
        {
            float alpha = 1f - Mathf.Exp(-falloff * strength * dt * speed);
            float result = Mathf.Lerp(current, target, alpha);
            if (Mathf.Abs(result - target) <= BrushSnapEpsilon)
                result = target;
            return result;
        }

        /// <summary>
        /// Restore-specific convenience wrapper — same exponential approach using
        /// the default RestoreApproachSpeed. Kept for backward compat with Round-3
        /// callers; new code should call <see cref="ComputeBrushApproach"/> with the
        /// session's <c>WeightPaintBrushSpeed</c>.
        /// </summary>
        internal static float ComputeRestoreValue(float current, float target,
            float falloff, float strength, float dt)
            => ComputeBrushApproach(current, target, falloff, strength, dt, RestoreApproachSpeed);

        public static WeightBlendMode ResolveMode(SculptBrushSettings brush, bool subtractOverride)
        {
            return subtractOverride ? WeightBlendMode.Subtract : brush.PaintBlendMode;
        }

        public static float ComposeBrush(float current, float value, float opacity, WeightBlendMode mode)
        {
            float clampedOpacity = Mathf.Clamp01(opacity);
            float result = mode switch
            {
                WeightBlendMode.Replace => Mathf.Lerp(current, value, clampedOpacity),
                WeightBlendMode.Add => current + value * clampedOpacity,
                WeightBlendMode.Subtract => current - value * clampedOpacity,
                WeightBlendMode.Multiply => current * Mathf.Lerp(1f, value, clampedOpacity),
                _ => current
            };

            if (mode == WeightBlendMode.Replace && clampedOpacity > 0f && Mathf.Abs(result - value) <= ReplaceSnapEpsilon)
                result = value;

            return Mathf.Clamp01(result);
        }

        public static float ComposeDirect(float current, float value, WeightBlendMode mode)
        {
            float result = mode switch
            {
                WeightBlendMode.Replace => value,
                WeightBlendMode.Add => current + value,
                WeightBlendMode.Subtract => current - value,
                WeightBlendMode.Multiply => current * value,
                _ => current
            };

            return Mathf.Clamp01(result);
        }

        /// <summary>
        /// Capture the current bone-group weights as the Restore-brush
        /// reference, keyed by group NAME. Name-keying is deliberate: bone groups
        /// are rebuilt as fresh VertexGroup instances by "Reset Bone Weights" and
        /// ReplaceVertexGroups, which would orphan reference keys and make the
        /// Restore brush silently no-op.
        /// Locked groups too (2026-11-29; Restore still never writes a locked group): so a bone group missing from the
        /// reference is one added after it (Add Missing Bone Groups), which had no weight then, and Restore takes it back
        /// to zero (<see cref="WeightPaintBrushTool"/>). Until then such a group was skipped, and its weight, with
        /// Auto-normalize on, kept the restored bones from coming back.
        /// </summary>
        internal static Dictionary<string, float[]> CaptureRestoreSnapshots(MeshEditorSession session)
        {
            var snapshots = new Dictionary<string, float[]>(System.StringComparer.Ordinal);
            if (session.VertexGroups != null)
            {
                foreach (var g in session.VertexGroups.Groups)
                {
                    if (g == null || g.Type != VertexGroupType.Bone || string.IsNullOrEmpty(g.Name)) continue;
                    // Two bone groups of one name (an AAO-merged mesh): a locked one never takes the unlocked one's entry.
                    if (g.IsLocked && snapshots.ContainsKey(g.Name)) continue;
                    snapshots[g.Name] = (float[])g.Weights.Clone();
                }
            }
            return snapshots;
        }
    }
}
