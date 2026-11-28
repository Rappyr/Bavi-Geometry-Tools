using BaviGeometry.MeshEditor.Core;

namespace BaviGeometry.MeshEditor
{
    public partial class MeshEditorSession
    {
        // ── The pose note (2.0.80) ──
        //
        // The owner's Trousers, one leg raised: the other leg's change looked like it went the wrong
        // way. It is the shape mirror (page 20): the edit is mirrored on the mesh, and an unmirrored
        // pose shows it unmirrored. MirrorFidelity says so in the Console when an axis is switched on,
        // a snapshot that a pose made afterwards never updates. The asymmetry pill now says it while
        // it is true: measured again when the pose changes, at most every half second, never during a
        // drag. With the posed display off the mesh is drawn at its bind pose, where a mirrored edit
        // looks mirrored, so there is nothing to say.

        /// <summary>Seconds between two measurements while the pose keeps changing (a bone being turned in the Scene).</summary>
        internal const double PoseNoteInterval = 0.5;

        int _poseNoteSignature = int.MinValue;
        double _poseNoteMeasuredAt = double.NegativeInfinity;
        bool _poseNote;
        string _poseNoteDetail;

        /// <summary>
        /// Whether the pose drawn is not mirror-symmetric across a live mirror plane (MirrorFidelity's
        /// verdict), with its Console sentence in <paramref name="detail"/>. False with the posed display
        /// off. Cheap to ask every repaint: it measures only when the pose or the live planes changed,
        /// at most every <see cref="PoseNoteInterval"/> seconds, and never while a tool drags.
        /// </summary>
        internal bool PoseNotMirrored(out string detail)
        {
            detail = null;
            if (!UseSkinnedDisplay || EditData == null) { _poseNote = false; _poseNoteSignature = int.MinValue; return false; }
            int signature;
            unchecked
            {
                signature = EditSet.Owners.Count > 1 ? EditSet.PoseSignature : (SkinnedDisplay != null ? SkinnedDisplay.LastBoneHash : 0);
                signature = signature * 31 + (IsMirrorAxisActive(0) ? 1 : 0) + (IsMirrorAxisActive(1) ? 2 : 0) + (IsMirrorAxisActive(2) ? 4 : 0);
                signature = signature * 31 + EditData.LocalToWorld.GetHashCode();
            }
            double now = EditorClock.Now();
            if (signature != _poseNoteSignature && !ToolDragActive && now - _poseNoteMeasuredAt >= PoseNoteInterval)
            {
                _poseNoteSignature = signature;
                _poseNoteMeasuredAt = now;
                _poseNote = false;
                _poseNoteDetail = null;
                for (int k = 0; k < 3 && !_poseNote; k++)
                {
                    if (!IsMirrorAxisActive(k)) continue;
                    MirrorFidelity.Report report = MirrorFidelity.Measure(this, (SymmetryAxis)k);
                    if (!report.Measured || !report.IsSignificant) continue;
                    _poseNote = true;
                    _poseNoteDetail = MirrorFidelity.Describe(report, snapshot: false);
                }
            }
            detail = _poseNoteDetail;
            return _poseNote;
        }

        /// <summary>
        /// Measure on the next ask, whatever the interval: a Pose item (Symmetry ▸ Pose) changed the pose
        /// at once, and the pill must say so on the next repaint, not half a second later.
        /// </summary>
        internal void MeasurePoseNoteAgain()
        {
            _poseNoteSignature = int.MinValue;
            _poseNoteMeasuredAt = double.NegativeInfinity;
        }
    }
}
