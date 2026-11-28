using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// Cuts fixed-width pieces off either end of a row; what is left is the flexible part. Every
    /// list row and header bar is laid out this way (<see cref="BaviGui"/>), so text is shortened
    /// with "…" by rectangle instead of being pushed off the row.
    /// </summary>
    public struct RowCutter
    {
        Rect _rest;
        readonly float _gap;

        public RowCutter(Rect row) : this(row, BaviGui.Gap) { }

        public RowCutter(Rect row, float gap)
        {
            _rest = row;
            _gap = gap;
        }

        /// <summary>What is left between the pieces cut so far.</summary>
        public Rect Rest => _rest;

        public float Width => _rest.width;

        public Rect Left(float width)
        {
            width = Mathf.Min(width, Mathf.Max(0f, _rest.width));
            var piece = new Rect(_rest.x, _rest.y, width, _rest.height);
            float used = Mathf.Min(_rest.width, width + _gap);
            _rest.xMin += used;
            return piece;
        }

        public Rect Right(float width)
        {
            width = Mathf.Min(width, Mathf.Max(0f, _rest.width));
            var piece = new Rect(_rest.xMax - width, _rest.y, width, _rest.height);
            float used = Mathf.Min(_rest.width, width + _gap);
            _rest.xMax -= used;
            return piece;
        }
    }
}
