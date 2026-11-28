using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// THE PICTURE: where the overlay draws every welded vertex of the session, in world space —
    /// posed with Skinned Display on, edit frame × bind with it off, previews included. It is what
    /// the user points at, so it is where every pointing question is measured: which vertices a
    /// brush reaches, which vertex is under the cursor (Docs/21-two-spaces.md). Mesh questions —
    /// pairing, connectivity, what is written — stay in bind space and never read it.
    ///
    /// ONE WRITER. <c>MeshEditorSession.RefreshPicture</c> is the only code that publishes it:
    /// the Scene view's repaint and every press go through it, so the versions below mean one
    /// thing. Readers never write the array; a stroke that needs it fixed for its duration copies
    /// it (<see cref="PictureSnapshot"/>).
    ///
    /// Read it only after <c>MeshEditorSession.EnsurePictureCurrent</c> or a refresh in the same
    /// event: between an edit and the next refresh the display buffers can lag (the providers'
    /// throttles) or be cleared (a single-mesh apply), and this object does not hide that.
    /// </summary>
    internal sealed class Picture
    {
        /// <summary>Everything the drawn positions depend on, as the publisher read it. Compared field by field.</summary>
        internal struct Sources
        {
            public bool SkinnedDisplay;      // P
            public bool FromDisplay;         // the overlay has its own buffer (else edit buffer × frame)
            public int Assembly;             // multi-mesh: MeshEditSet.DisplayGeneration
            public int SkinRefresh;          // single mesh, posed: the provider's RefreshCount
            public int Composite;            // single mesh: the preview composite's generation
            public int MeshVersion;          // edit-frame picture: the edit buffer's version
            public Matrix4x4 Frame;          // edit-frame picture: the frame

            public bool SameAs(in Sources o) =>
                SkinnedDisplay == o.SkinnedDisplay && FromDisplay == o.FromDisplay && Assembly == o.Assembly
                && SkinRefresh == o.SkinRefresh && Composite == o.Composite && MeshVersion == o.MeshVersion && Frame == o.Frame;
        }

        /// <summary>What the picture depends on AT REST: everything but a stroke's own per-frame writes.</summary>
        internal struct Rest
        {
            public bool SkinnedDisplay;      // P
            public int Pose;                 // the rig: every posed mesh's bone hash
            public int Frames;               // every mesh's frame
            public int Previews;             // preview composites, single and multi
            public int Committed;            // committed edits (a stroke's mouse-up, undo, a command)

            public bool SameAs(in Rest o) =>
                SkinnedDisplay == o.SkinnedDisplay && Pose == o.Pose && Frames == o.Frames
                && Previews == o.Previews && Committed == o.Committed;
        }

        Vector3[] _display;              // the overlay's own welded buffer, when it has one
        Vector3[] _editWelded;           // otherwise the edit buffer, through _editFrame
        Matrix4x4 _editFrame;
        Vector3[] _framed;               // _editWelded × _editFrame, filled on first read
        int _framedVersion = -1;

        bool _published;
        Sources _sources;
        Rest _rest;
        bool _restPending;
        readonly System.Collections.Generic.HashSet<int> _restSeenBy = new System.Collections.Generic.HashSet<int>();

        /// <summary>Bumped whenever any drawn position may have changed: an edit, a pose, P, a preview, a frame.</summary>
        internal int Version { get; private set; }

        /// <summary>
        /// Bumped when the picture's rest inputs — P, the pose, the frames, the previews, the
        /// committed edits — have changed and settled: no stroke or transform is running, and two
        /// refreshes in a row saw the same inputs (a pose being animated never settles), or a
        /// press forced it current. A cache measured in the picture keys on this: it is rebuilt
        /// after a stroke, a pose, a P press or a preview change, and never during the user's own
        /// drag, where the stroke's snapshot governs. No clock is involved.
        /// </summary>
        internal int RestVersion { get; private set; }

        /// <summary>The rest inputs changed and have not settled into a new <see cref="RestVersion"/> yet.</summary>
        internal bool RestPending => _restPending;

        /// <summary>The committed edit version the picture was last published from: a press compares it to the mesh's.</summary>
        internal int PublishedCommitted => _rest.Committed;

        /// <summary>World position of every welded vertex as drawn. Do not write to it.</summary>
        internal Vector3[] DisplayWelded
        {
            get
            {
                if (_display != null) return _display;
                if (_editWelded == null) return null;
                if (_framedVersion != Version || _framed == null || _framed.Length != _editWelded.Length)
                {
                    if (_framed == null || _framed.Length != _editWelded.Length) _framed = new Vector3[_editWelded.Length];
                    Matrix4x4 m = _editFrame;
                    for (int w = 0; w < _framed.Length; w++) _framed[w] = m.MultiplyPoint3x4(_editWelded[w]);
                    _framedVersion = Version;
                    MeshEditorCounters.PictureFramings++;
                }
                return _framed;
            }
        }

        /// <summary>The length <see cref="DisplayWelded"/> would have, framing nothing; -1 where it would be null.</summary>
        internal int DisplayWeldedCount => _display != null ? _display.Length : _editWelded != null ? _editWelded.Length : -1;

        /// <summary>
        /// One vertex of <see cref="DisplayWelded"/>: the value that array would hold at
        /// <paramref name="w"/> if it were read now, without framing every vertex (Docs/34, S3 fix 7,
        /// for the rings, which draw a few). The overlay's own buffer; else the framed copy while it is
        /// current; else the very product the framing pass would store, the same frame times the
        /// same edit position. It leaves the framed copy as it is. Only while
        /// <see cref="DisplayWeldedCount"/> is above <paramref name="w"/>.
        /// </summary>
        internal Vector3 DisplayWeldedAt(int w)
        {
            if (_display != null) return _display[w];
            if (_framedVersion == Version && _framed != null && _framed.Length == _editWelded.Length) return _framed[w];
            Matrix4x4 m = _editFrame;
            return m.MultiplyPoint3x4(_editWelded[w]);
        }

        /// <summary>
        /// The buffer the picture is drawn from and the matrix that takes it to world space, for
        /// the GPU overlay (Docs/23, rule 1). The same positions as <see cref="DisplayWelded"/>,
        /// without its framing pass over every vertex (about 1 ms at 200k on each drag frame):
        /// the GPU applies the matrix. Identity when the picture has its own world buffer.
        /// </summary>
        internal Vector3[] SourceWelded(out Matrix4x4 toWorld)
        {
            if (_display != null) { toWorld = Matrix4x4.identity; return _display; }
            toWorld = _editFrame;
            return _editWelded;
        }

        /// <summary>
        /// Publish what the overlay draws (MeshEditorSession.RefreshPicture only).
        ///
        /// THE REST SETTLES on the second refresh BY THE SAME VIEW that sees the same rest
        /// (<paramref name="view"/>, a Scene view's id), never on one whose display was still
        /// held back (<paramref name="deferred"/>), and at once when forced (a press). Two Scene
        /// views repainting one animation frame used to settle each other, which measured the
        /// proportional field on every frame; a display still in its throttle used to settle a
        /// picture that was about to move.
        /// </summary>
        internal void Publish(Vector3[] displayWelded, Vector3[] editWelded, in Sources sources, in Rest rest,
            bool dragging, bool force, bool deferred = false, int view = 0)
        {
            bool buffersMoved = !ReferenceEquals(_display, displayWelded) || !ReferenceEquals(_editWelded, editWelded);
            _display = displayWelded;
            _editWelded = editWelded;
            _editFrame = sources.Frame;
            if (!_published || buffersMoved || !sources.SameAs(_sources))
            {
                _sources = sources;
                Version++;
            }

            bool stable;
            if (!_published || !rest.SameAs(_rest))
            {
                _rest = rest;
                _restPending = true;
                _restSeenBy.Clear();
                _restSeenBy.Add(view);
                stable = false;
            }
            else stable = !_restSeenBy.Add(view);   // this view has refreshed at this rest before
            stable &= !deferred;
            _published = true;

            if (_restPending && !dragging && (stable || force))
            {
                RestVersion++;
                _restPending = false;
            }
        }
    }
}
