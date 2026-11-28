using BaviGeometry.Common;
using UnityEngine;

namespace BaviGeometry.WeightTransfer
{
    /// <summary>The steps after matching whose effect a Generate records for the viewer (<see cref="WeightStepRecord"/>).</summary>
    public enum WeightStep
    {
        /// <summary>Settings ▸ Proximity Blend: near the source, the nearest source face's weights.</summary>
        Proximity,
        /// <summary>Settings ▸ Smoothing (and Smooth preserved bones).</summary>
        Smoothing,
        /// <summary>Settings ▸ Cross-side Suppression: a left bone's weight taken off the right side, and back.</summary>
        CrossSide,
        /// <summary>Settings ▸ Mirror Smoothing.</summary>
        Mirror,
        /// <summary>Settings ▸ Mirror smoothing ▸ Centre pass (2.1.0, fifteenth round).</summary>
        CentrePass,
        /// <summary>Pieces with no vertex near the source: their weights borrowed from the nearest matched vertices.</summary>
        Islands,
    }

    /// <summary>
    /// WHAT EACH STEP OF A TRANSFER CHANGED (2.1.0, fifteenth round; the owner: "dissect what step affects", "identify/mark
    /// it from the process"). A Generate (<see cref="WeightTransferRequest.PreviewOnly"/>) hands one to the solver through
    /// <see cref="WeightInpaintingSettings.Steps"/>; each step's weights are compared before and after it ran. It only
    /// reads: the weights are the same with or without it (<c>WeightTransferGenerateApplyTests.Apply_WritesWhatASingleRunWrites</c>
    /// compares a Generate, which records, with a plain run, which does not).
    ///
    /// | Member | Holds |
    /// |---|---|
    /// | <see cref="Change"/> | Per step, per vertex of the mesh (not welded): how much the step moved its weights, half the sum of each bone's difference, 0 to 1. Null: the step did not run (off in the settings) |
    /// | <see cref="Mask"/> | The transfer mask as the run used it (1 transfer, 0 keep), or null without a mask |
    ///
    /// Which vertices were matched, filled in, hidden from the source or borrowed is <see cref="VisualizationData"/>'s
    /// (the solver's own marks).
    /// </summary>
    public sealed class WeightStepRecord
    {
        readonly float[][] _change = new float[System.Enum.GetValues(typeof(WeightStep)).Length][];

        /// <summary>The transfer mask as the run used it, or null.</summary>
        public float[] Mask;

        /// <summary>How much <paramref name="step"/> moved each vertex's weights (0 to 1), or null when it did not run.</summary>
        public float[] Change(WeightStep step) => _change[(int)step];

        /// <summary>A copy of the weights before a step.</summary>
        internal static float[] Before(float[] weights) => (float[])weights.Clone();

        /// <summary>
        /// Adds what a step did between <paramref name="before"/> and <paramref name="after"/> (welded, <paramref name="stride"/>
        /// weights per welded vertex) to each vertex of the mesh. A step that runs twice (cross-side, after mirror smoothing too)
        /// adds up, to at most 1.
        /// </summary>
        internal void Record(WeightStep step, float[] before, float[] after, int stride, WeldMap weld)
        {
            if (before == null || after == null || weld == null || stride <= 0) return;
            int welded = Mathf.Min(before.Length, after.Length) / stride;
            var perWelded = new float[welded];
            for (int w = 0; w < welded; w++)
            {
                float s = 0f;
                int o = w * stride;
                for (int b = 0; b < stride; b++) s += Mathf.Abs(after[o + b] - before[o + b]);
                perWelded[w] = s * 0.5f;
            }
            int count = weld.OriginalToWelded.Length;
            float[] change = _change[(int)step] ??= new float[count];
            for (int v = 0; v < count && v < change.Length; v++)
            {
                int w = weld.OriginalToWelded[v];
                if (w >= 0 && w < welded) change[v] = Mathf.Min(1f, change[v] + perWelded[w]);
            }
        }

        /// <summary>
        /// Adds what a step did to the final weights (one row of <paramref name="stride"/> per vertex of the mesh): the
        /// cross-target fix-up of borrowed pieces.
        /// </summary>
        internal void RecordUnwelded(WeightStep step, float[] before, float[] after, int stride)
        {
            if (before == null || after == null || stride <= 0) return;
            int count = Mathf.Min(before.Length, after.Length) / stride;
            float[] change = _change[(int)step] ??= new float[count];
            for (int v = 0; v < count && v < change.Length; v++)
            {
                float s = 0f;
                int o = v * stride;
                for (int b = 0; b < stride; b++) s += Mathf.Abs(after[o + b] - before[o + b]);
                change[v] = Mathf.Min(1f, change[v] + s * 0.5f);
            }
        }

        /// <summary>Marks <paramref name="step"/> as run, with no change yet (a step that ran but moved nothing still shows as run).</summary>
        internal void Ran(WeightStep step, int vertexCount) => _change[(int)step] ??= new float[vertexCount];
    }
}
