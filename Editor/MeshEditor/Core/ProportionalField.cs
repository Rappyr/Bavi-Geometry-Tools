using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// THE PROPORTIONAL FIELD, measured in the picture (Docs/21-two-spaces.md, stage 4). Which
    /// vertices a proportional Move, Rotate or Scale reaches and how strongly: the selection at
    /// weight 1, then every vertex within the radius of its nearest selected vertex, straight
    /// line, in world units where it is drawn, so the radius ring shows exactly what moves. With
    /// Connected Only the same, piece by piece: a vertex measures to the nearest selected vertex on
    /// its own piece, and a piece with nothing selected stays (2.0.89). The mirror is carried, not measured again: each
    /// vertex takes the direct weight of the vertex that drives it across each live plane.
    ///
    /// Geometry only, arrays in: nothing here reads the session. ProportionalEdit owns one and
    /// MeshEditorSession.Proportional.cs feeds it.
    ///
    /// THREE STEPS, EACH ONLY WHEN ITS INPUTS MOVED, NO CLOCK.
    ///
    /// | Step | What | Runs when |
    /// |---|---|---|
    /// | Measure | Distances to the nearest source, up to <see cref="Cutoff"/> | The selection, Connected Only or the vertex count changed; the picture's rest changed and this is a different picture; the radius grew past the cutoff; or forced |
    /// | Weigh | The falloff of those distances at the radius | After a measure, or the radius or falloff changed |
    /// | Carry | The mirror of the weighed field across each live plane | After a weigh, or the live planes, their maps or the bind positions changed |
    ///
    /// A radius that only shrinks, or grows inside the cutoff, re-weighs the same distances in
    /// O(entries). A radius growing past it measures again at twice the radius, so an F drag
    /// that keeps growing measures a logarithmic number of times, not once a frame.
    /// </summary>
    internal sealed class ProportionalField
    {
        /// <summary>What the field is measured from. Arrays are read, never kept past the call that passes them.</summary>
        internal struct Inputs
        {
            /// <summary>World position of every welded vertex where it is drawn (the picture, or a press's copy of it).</summary>
            public Vector3[] Picture;
            /// <summary>How many welded vertices.</summary>
            public int Count;
            /// <summary>Picture.Version of the picture measured in (a press's copy carries the version of the picture it copied).</summary>
            public int PictureVersion;
            /// <summary>Picture.RestVersion: the picture's rest inputs settled at a new state.</summary>
            public int RestVersion;
            /// <summary>Each welded vertex's piece (EditableMeshData.WeldedPiece), for Connected Only.</summary>
            public int[] Piece;
            /// <summary>The selected welded vertices: the sources.</summary>
            public IEnumerable<int> Selection;
            /// <summary>The selection's change counter.</summary>
            public uint SelectionCounter;
            /// <summary>The carry map of each live mirror plane, null where the plane is not live.</summary>
            public CarryMap CarryX, CarryY, CarryZ;
            /// <summary>Connected Only: which piece each live plane's mirror may move (MirrorPieces), null otherwise.</summary>
            public MirrorPieces PiecesX, PiecesY, PiecesZ;
            /// <summary>Bind positions the mirror images are placed from, and their version.</summary>
            public Vector3[] Bind;
            public int BindVersion;
            /// <summary>
            /// MirrorMatch.Spatial (Docs/34): each live plane's mirror images, placed in this picture
            /// (null where the plane is not live or the choice is another), and a number that moves
            /// whenever any placement moved.
            /// </summary>
            public ImagePlacement ImagesX, ImagesY, ImagesZ;
            public int ImagesVersion;
        }

        readonly Footprint _measured = new Footprint();
        readonly Footprint _direct = new Footprint();
        readonly Footprint[] _carried = { new Footprint(), new Footprint(), new Footprint() };
        readonly CarryMap[] _carriedBy = new CarryMap[3];
        readonly MirrorPieces[] _piecesBy = new MirrorPieces[3];
        readonly List<int> _sources = new List<int>();

        // Connected Only: the selection by piece, in ascending piece, each ascending; one piece's measure.
        readonly SortedDictionary<int, List<int>> _sourcesByPiece = new SortedDictionary<int, List<int>>();
        readonly Footprint _pieceMeasured = new Footprint();

        // The mirror images: measured (distance to the nearest selected vertex, or along the walk),
        // then weighed, per plane; appended to the carried part after the pairs.
        readonly Footprint[] _imagesMeasured = { new Footprint(), new Footprint(), new Footprint() };
        readonly Footprint[] _imagesWeighed = { new Footprint(), new Footprint(), new Footprint() };
        readonly ImagePlacement[] _imagesOf = new ImagePlacement[3];
        readonly KDTree _sourceTree = new KDTree();
        int _imagesVersion = int.MinValue;

        // What the last measure, weigh and carry were made from.
        bool _measuredOnce;
        uint _selectionCounter;
        bool _connected;
        int _count = -1;
        int _restVersion = int.MinValue;
        int _pictureVersion = int.MinValue;
        float _radius = -1f;
        FalloffType _falloff;
        bool _soft;
        int _bindVersion = int.MinValue;

        /// <summary>How far the last measure looked, in world units: re-weighing at any radius up to it is exact.</summary>
        internal float Cutoff { get; private set; } = -1f;

        /// <summary>Moves whenever <see cref="Direct"/> or a carried part may have changed.</summary>
        internal int Version { get; private set; }

        /// <summary>For tests and benchmarks: how many times each step ran.</summary>
        internal int Measures { get; private set; }
        internal int Weighs { get; private set; }
        internal int Carries { get; private set; }

        /// <summary>
        /// The direct field: every selected vertex at distance 0 and weight 1 (its source is
        /// itself), in ascending index, then every reached vertex with its falloff weight and
        /// its nearest source.
        /// </summary>
        internal Footprint Direct => _direct;

        /// <summary>The field carried across <paramref name="axis"/>'s plane, or null when that plane is not live.</summary>
        internal Footprint Carried(int axis) => _carriedBy[axis] != null ? _carried[axis] : null;

        /// <summary>The carry map the last carry used for <paramref name="axis"/>, or null.</summary>
        internal CarryMap CarryMapOf(int axis) => _carriedBy[axis];

        /// <summary>
        /// Bring the field up to date for these inputs. <paramref name="force"/> measures again
        /// whatever the keys say (ProportionalEdit.MarkDirty). Returns true when the field changed.
        /// </summary>
        internal bool Ensure(in Inputs inputs, float radius, FalloffType falloff, bool connected, bool force, bool soft = false)
        {
            bool measure = force || !_measuredOnce
                || inputs.SelectionCounter != _selectionCounter
                || connected != _connected
                || inputs.Count != _count
                || (inputs.RestVersion != _restVersion && inputs.PictureVersion != _pictureVersion)
                || radius > Cutoff;
            // The same picture under a newer rest: the field is current for it, so the newer rest
            // is remembered (else a later picture change under that rest would measure again).
            if (!measure && inputs.PictureVersion == _pictureVersion) _restVersion = inputs.RestVersion;
            bool pieces = !ReferenceEquals(inputs.PiecesX, _piecesBy[0])
                || !ReferenceEquals(inputs.PiecesY, _piecesBy[1])
                || !ReferenceEquals(inputs.PiecesZ, _piecesBy[2]);
            bool images = measure || pieces || inputs.ImagesVersion != _imagesVersion
                || !ReferenceEquals(inputs.ImagesX, _imagesOf[0])
                || !ReferenceEquals(inputs.ImagesY, _imagesOf[1])
                || !ReferenceEquals(inputs.ImagesZ, _imagesOf[2]);
            bool weigh = measure || images || radius != _radius || falloff != _falloff || soft != _soft;
            bool carry = weigh || inputs.BindVersion != _bindVersion
                || !ReferenceEquals(inputs.CarryX, _carriedBy[0])
                || !ReferenceEquals(inputs.CarryY, _carriedBy[1])
                || !ReferenceEquals(inputs.CarryZ, _carriedBy[2]);
            if (!carry) return false;

            if (measure)
            {
                // Cutoff: the radius on a key-driven measure; twice it when the radius has just
                // outgrown the last one, so a radius drag does not measure every frame.
                float cutoff = _measuredOnce && radius > Cutoff && !force
                    && inputs.SelectionCounter == _selectionCounter && connected == _connected && inputs.Count == _count
                    ? radius * 2f : radius;
                Measure(in inputs, cutoff, connected);
                _measuredOnce = true;
                _selectionCounter = inputs.SelectionCounter;
                _connected = connected;
                _count = inputs.Count;
                _restVersion = inputs.RestVersion;
                _pictureVersion = inputs.PictureVersion;
                Cutoff = cutoff;
                Measures++;
            }
            _piecesBy[0] = inputs.PiecesX;
            _piecesBy[1] = inputs.PiecesY;
            _piecesBy[2] = inputs.PiecesZ;
            if (images)
            {
                MeasureImages(in inputs, connected);
                _imagesVersion = inputs.ImagesVersion;
            }
            if (weigh)
            {
                Weigh(radius, falloff, soft);
                _radius = radius;
                _falloff = falloff;
                _soft = soft;
                Weighs++;
            }

            _carriedBy[0] = inputs.CarryX;
            _carriedBy[1] = inputs.CarryY;
            _carriedBy[2] = inputs.CarryZ;
            for (int axis = 0; axis < 3; axis++)
            {
                if (_carriedBy[axis] != null)
                {
                    MirrorCarry.Carry(_direct, _carriedBy[axis], _carried[axis], _connected ? _piecesBy[axis] : null);
                    // The images after the pairs, ascending receiver. An image's receiver is unpaired,
                    // so it is never also a pair's receiver.
                    Footprint weighed = _imagesWeighed[axis];
                    for (int i = 0; i < weighed.Count; i++)
                        _carried[axis].Add(weighed.Welded[i], weighed.DistanceWorld[i], weighed.Weight[i], weighed.Source[i]);
                }
                else _carried[axis].Clear();
            }
            _bindVersion = inputs.BindVersion;
            Carries++;
            Version++;
            return true;
        }

        void Measure(in Inputs inputs, float cutoff, bool connected)
        {
            // The sources in ascending order, so ties never depend on a HashSet's order.
            _sources.Clear();
            if (inputs.Selection != null)
                foreach (int s in inputs.Selection)
                    if ((uint)s < (uint)inputs.Count) _sources.Add(s);
            _sources.Sort();

            if (_sources.Count == 0 || cutoff <= 0f) { _measured.Clear(); return; }
            if (!connected)
            {
                FootprintMeasure.FromSources(inputs.Picture, inputs.Count, _sources, cutoff, _measured);
                return;
            }
            // Connected Only (2.0.89): straight line as without it, each piece to its own selection.
            // Measured along the surface instead (2.0.87-2.0.88), the far side of a cut inside one
            // piece, its sides apart and joined beyond, was far round the cut's end and moved less,
            // and the cut opened (the owner's Trousers).
            GroupSourcesByPiece(inputs.Piece);
            if (_sourcesByPiece.Count == 1)
            {
                FootprintMeasure.FromSources(inputs.Picture, inputs.Count, _sources, cutoff, _measured);
                _measured.KeepPiece(inputs.Piece, inputs.Piece[_sources[0]]);
                return;
            }
            _measured.Clear();
            foreach (var group in _sourcesByPiece)
            {
                FootprintMeasure.FromSources(inputs.Picture, inputs.Count, group.Value, cutoff, _pieceMeasured);
                _pieceMeasured.KeepPiece(inputs.Piece, group.Key);
                for (int i = 0; i < _pieceMeasured.Count; i++)
                    _measured.Add(_pieceMeasured.Welded[i], _pieceMeasured.DistanceWorld[i], _pieceMeasured.Source[i]);
            }
            _measured.SortByWelded();
        }

        void GroupSourcesByPiece(int[] piece)
        {
            _sourcesByPiece.Clear();
            foreach (int s in _sources)
            {
                if (!_sourcesByPiece.TryGetValue(piece[s], out List<int> group)) _sourcesByPiece[piece[s]] = group = new List<int>();
                group.Add(s);
            }
        }

        void Weigh(float radius, FalloffType falloff, bool soft)
        {
            _direct.Clear();
            // The selection itself at weight 1, set, not evaluated: the Random falloff is 0 at
            // the centre.
            for (int i = 0; i < _sources.Count; i++) _direct.Add(_sources[i], 0f, 1f, _sources[i]);
            _direct.AppendWeighed(_measured, radius, falloff, soft);
            for (int axis = 0; axis < 3; axis++)
            {
                _imagesWeighed[axis].Clear();
                _imagesWeighed[axis].AppendWeighed(_imagesMeasured[axis], radius, falloff, soft);
            }
        }

        /// <summary>
        /// Each live plane's mirror images, measured like vertices up to the cutoff: straight line
        /// to the nearest selected vertex; with Connected Only, to the nearest on the image's
        /// anchor's piece, for images on the surface only (ImagePlacement).
        /// </summary>
        void MeasureImages(in Inputs inputs, bool connected)
        {
            _imagesOf[0] = inputs.ImagesX;
            _imagesOf[1] = inputs.ImagesY;
            _imagesOf[2] = inputs.ImagesZ;
            bool any = false;
            for (int axis = 0; axis < 3; axis++)
            {
                _imagesMeasured[axis].Clear();
                any |= _imagesOf[axis] != null && _imagesOf[axis].LiveCount > 0;
            }
            if (!any || _sources.Count == 0 || Cutoff <= 0f) return;
            if (!connected)
            {
                _sourceTree.Build(inputs.Picture, _sources);
                BoxOf(inputs.Picture, _sources, out Vector3 min, out Vector3 max);
                for (int axis = 0; axis < 3; axis++)
                {
                    ImagePlacement placed = _imagesOf[axis];
                    if (placed != null && placed.LiveCount > 0) placed.MeasureToSources(_sourceTree, Cutoff, _imagesMeasured[axis], min, max);
                }
                return;
            }
            GroupSourcesByPiece(inputs.Piece);
            foreach (var group in _sourcesByPiece)
            {
                _sourceTree.Build(inputs.Picture, group.Value);
                BoxOf(inputs.Picture, group.Value, out Vector3 min, out Vector3 max);
                for (int axis = 0; axis < 3; axis++)
                {
                    ImagePlacement placed = _imagesOf[axis];
                    if (placed != null && placed.LiveCount > 0)
                        placed.MeasureToSources(_sourceTree, Cutoff, _imagesMeasured[axis], min, max, inputs.Piece, group.Key, _piecesBy[axis]);
                }
            }
            // In receiver order, as one pass gives, and one entry per receiver: Connected Only's own-frame fallback
            // (ImagePlacement.MayFallBack) can measure a receiver in its own piece's group as well as in its anchor's
            // (the cold review, 2026-11-29); the nearer one is kept.
            if (_sourcesByPiece.Count > 1)
                for (int axis = 0; axis < 3; axis++)
                {
                    _imagesMeasured[axis].SortByWelded();
                    KeepNearestPerReceiver(_imagesMeasured[axis]);
                }
        }

        /// <summary>Sorted by receiver: where a receiver is listed more than once, only its nearest entry stays.</summary>
        static void KeepNearestPerReceiver(Footprint f)
        {
            int kept = 0;
            for (int i = 0; i < f.Count; i++)
            {
                if (kept > 0 && f.Welded[kept - 1] == f.Welded[i])
                {
                    if (f.DistanceWorld[i] < f.DistanceWorld[kept - 1])
                    {
                        f.DistanceWorld[kept - 1] = f.DistanceWorld[i];
                        f.Weight[kept - 1] = f.Weight[i];
                        f.Source[kept - 1] = f.Source[i];
                    }
                    continue;
                }
                f.Welded[kept] = f.Welded[i];
                f.DistanceWorld[kept] = f.DistanceWorld[i];
                f.Weight[kept] = f.Weight[i];
                f.Source[kept] = f.Source[i];
                kept++;
            }
            f.Count = kept;
        }

        /// <summary>The box round <paramref name="sources"/> where they are drawn: an image farther than the cutoff from it is near none of them.</summary>
        static void BoxOf(Vector3[] picture, List<int> sources, out Vector3 min, out Vector3 max)
        {
            min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            max = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            foreach (int s in sources)
            {
                Vector3 p = picture[s];
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
            }
        }
    }
}
