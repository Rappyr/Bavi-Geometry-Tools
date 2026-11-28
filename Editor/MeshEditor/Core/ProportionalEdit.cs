using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// Blender-style proportional editing: the settings (on, radius, falloff, Connected Only),
    /// the F-key radius adjust, and the field they produce.
    ///
    /// THE FIELD is <see cref="ProportionalField"/>: measured where the mesh is drawn, in world
    /// units, so the radius ring shows what moves (Docs/21-two-spaces.md, stage 4). It used to be
    /// measured in bind space here, with a mirror field measured again around the reflected
    /// selection for every drag and every tint. The session keeps the field current
    /// (MeshEditorSession.Proportional.cs); TransformTools/TransformReach turns it into what a
    /// transform writes; the drag and the tint both read that.
    /// </summary>
    public class ProportionalEdit
    {
        public bool Enabled;
        public float Radius = 0.1f;
        public FalloffType Falloff = FalloffType.Smooth;

        /// <summary>
        /// When true, only vertices connected by mesh edges are affected (a walk along the
        /// surface). When false, all vertices within straight-line distance are affected.
        /// </summary>
        public bool ConnectedOnly = false;

        /// <summary>Soft Ends (2.0.89, Falloff.Soft): the curve starts and ends flat. On by default; the brushes share it.</summary>
        public bool SoftEnds = true;

        // ── Interactive radius adjustment (F key, matches sculpt brush UX) ──
        public bool IsAdjusting { get; private set; }
        public Vector2 AdjustCenter;
        float _adjustStartValue;

        public void BeginRadiusAdjust(Vector2 mousePos)
        {
            IsAdjusting = true;
            AdjustCenter = mousePos;
            _adjustStartValue = Radius;
        }

        public bool UpdateAdjust(Vector2 mousePos)
        {
            if (!IsAdjusting) return false;
            float delta = (mousePos.x - AdjustCenter.x) * 0.005f;
            Radius = Mathf.Max(0.01f, _adjustStartValue + delta * _adjustStartValue * 2f);
            return true;
        }

        public void EndAdjust() => IsAdjusting = false;

        public void CancelAdjust()
        {
            if (IsAdjusting) Radius = _adjustStartValue;
            IsAdjusting = false;
        }

        /// <summary>Moves whenever the weights a transform would apply may have changed — lets renderers cache derived data.</summary>
        public int Version { get; private set; }

        /// <summary>
        /// When true, the field is not brought up to date. Selection tools (box and circle paint)
        /// set it during their drag, so high-frequency Select/Deselect calls do not measure the
        /// field on every repaint; they clear it and call <see cref="MarkDirty"/> at MouseUp.
        /// </summary>
        public bool SuspendRebuild;

        bool _dirty = true;

        /// <summary>Measure the field again at the next update, whatever its keys say.</summary>
        public void MarkDirty() => _dirty = true;

        /// <summary>The field as last brought up to date.</summary>
        internal ProportionalField Field { get; } = new ProportionalField();

        /// <summary>
        /// Bring <see cref="Field"/> up to date for these inputs (MeshEditorSession.Proportional.cs).
        /// Returns true when it changed; moves <see cref="Version"/> then.
        /// </summary>
        internal bool UpdateField(in ProportionalField.Inputs inputs)
        {
            if (SuspendRebuild) return false;
            int measuresBefore = Field.Measures;
            bool changed = Field.Ensure(inputs, Radius, Falloff, ConnectedOnly, _dirty, SoftEnds);
            _dirty = false;
            if (Field.Measures != measuresBefore) MeshEditorCounters.ProportionalRecomputes++;
            if (changed) Version++;
            return changed;
        }

        /// <summary>Something besides the field changed what a transform would apply (the mask, a plane, Side Lock X).</summary>
        internal void BumpVersion() => Version++;
    }
}
