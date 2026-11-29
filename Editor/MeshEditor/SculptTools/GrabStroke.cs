using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.SculptTools
{
    /// <summary>
    /// ONE GRAB STROKE — the whole of it after the raycast, for the Grab brush and Elastic Grab.
    /// The two brushes were two copies of this (about 250 identical lines); they now differ only
    /// in what they configure here: how far the reach goes (1 or 2.5 brush radii) and where the
    /// curve eases to zero.
    ///
    /// THE REACH is measured in the picture (Docs/21-two-spaces.md): a ball of the brush radius,
    /// in world units, around the point clicked, over every vertex where it is drawn. That is what
    /// the ring shows. Connected Only keeps the ball's vertices on the piece pressed (2.0.89).
    ///
    /// THE MIRROR is carried, not measured: each vertex takes the direct weight of the vertex that
    /// drives it across the plane (<see cref="MirrorCarry"/>), and that vertex drives it. With
    /// MirrorMatch.Spatial an unpaired vertex takes the weight of its own mirror image instead,
    /// placed where the other side is drawn (Core/ImagePlacement.cs), and the image's anchor
    /// drives it (Docs/34).
    ///
    /// THE MASK is the written vertex's own, applied to the direct and the carried weight by the
    /// same expression, so a centre vertex's two parts cancel exactly.
    ///
    /// THE OTHER LEG (2.0.85, no setting): with a mirror live, a point on the other side is pushed
    /// no harder than a mirrored pose would push it (SculptTools/TwinLimit.cs), so the mirror never
    /// carries a push back onto the clicked side that the brush did not make. Where the two sides
    /// are drawn as mirror images it changes nothing.
    ///
    /// EVERYTHING WRITTEN is a bind-space delta, through each vertex's own skin frame and the mirror
    /// rule (a mirrored part through its driver's frame). With one mesh that is so since 2.0.85, as
    /// it always was with several: one frame for the whole brush (the pressed vertex's) turned a rim
    /// vertex skinned to another bone away from the drag near a joint. Where every vertex is drawn
    /// through the same frame (P off, or a rig at its bind pose) the one frame is used, which is
    /// each vertex's own, bit for bit the arithmetic of before. Nothing here stores a picture position.
    /// </summary>
    internal sealed class GrabStroke
    {
        readonly string _undoLabel;
        readonly float _reachRadii;
        readonly float _easeFrom;

        /// <param name="undoLabel">The undo entry a press records.</param>
        /// <param name="reachRadii">How many brush radii the stroke reaches (Grab 1, Elastic 2.5).</param>
        /// <param name="easeFrom">
        /// From this fraction of the reach the curve is eased to zero (Falloff.EaseOut): 1 for Grab
        /// (the curve itself), 0.6 for Elastic (2.0.86).
        /// </param>
        internal GrabStroke(string undoLabel, float reachRadii, float easeFrom = 1f)
        {
            _undoLabel = undoLabel;
            _reachRadii = reachRadii;
            _easeFrom = easeFrom;
        }

        /// <summary>How far a stroke reaches, in world units: what the ring must show.</summary>
        internal float ReachRadius(SculptBrushSettings brush) => brush.Radius * _reachRadii;

        bool _isStroking;
        Vector3 _grabWorldPos;
        int _grabWelded = -1;
        bool _pushPullActive;
        Vector3 _pushNormal;            // local-space surface normal for push/pull
        bool _frameFallbackReported;

        internal bool IsStroking => _isStroking;

        /// <summary>Where the stroke took hold, in the picture: the anchor of the drag plane.</summary>
        internal Vector3 GrabWorldPos => _grabWorldPos;

        struct AffectedVertex
        {
            public int WeldedIndex;
            public Vector3 StartLocalPos;
            /// <summary>
            /// Per-component weight with the mirror sign baked in: on a mirrored axis
            /// direct − mirrored (it cancels at the centre), on the others direct + mirrored.
            /// </summary>
            public Vector3 CompositeWeight;
            /// <summary>Centre Blend's hold flags (CentreBlendRule.Hold): 0 under Soft.</summary>
            public int Hold;
        }

        // ── THE MIRROR RULE and the composite weight (2.0.22; Docs/20) ──
        //
        // CompositeWeight folds the direct and mirrored parts into ONE per-component weight applied
        // to ONE delta: delta_v = oW·d + mX·R_X(d) + mY·R_Y(d) + mZ·R_Z(d). That IS the shape mirror
        // while one frame serves every vertex. With a frame per vertex each mirrored term takes the
        // DRIVEN vertex's delta instead, mirrored in bind space.
        struct MirrorParts
        {
            public float Direct;
            public Vector3 Mirror;
            public int DriverX, DriverY, DriverZ;   // the vertex that drives each mirrored part, -1 when none
        }
        struct MirrorFrames
        {
            public float Direct;
            public Vector3 Mirror;
            public int FrameX, FrameY, FrameZ;      // into _driverWorldToEdit, -1 when none
        }

        bool _perVertex;                            // this press writes through each vertex's own frame
        readonly TwinLimit _twinLimit = new TwinLimit();
        readonly PressSkin _skin = new PressSkin();   // the meshes' skin at the press, for the frames and the limit

        // Kept from stroke to stroke, sized by the largest reach so far; given back at the
        // session's end (Drop).
        List<AffectedVertex> _affected = new List<AffectedVertex>();
        Matrix4x4[] _affectedWorldToEdit;           // a frame per vertex: each affected vertex's frame
        MirrorFrames[] _affectedMirrorFrames;       // a frame per vertex with a mirror: aligned with _affected
        Matrix4x4[] _driverWorldToEdit;             // the distinct driver frames, once per stroke
        Matrix4x4 _strokeWorldToEdit = Matrix4x4.identity;   // the mesh's frame: the fold's, where one frame draws every vertex

        Footprint _direct = new Footprint();
        Footprint[] _mirrored = { new Footprint(), new Footprint(), new Footprint() };
        ImagePlacement[] _images = { new ImagePlacement(), new ImagePlacement(), new ImagePlacement() };
        Dictionary<int, int> _slot = new Dictionary<int, int>();
        List<MirrorParts> _parts = new List<MirrorParts>();
        List<int> _partsWelded = new List<int>();

        /// <summary>
        /// The session's end: <see cref="Cancel"/>, and the buffers go too. Cancel keeps them for
        /// the next press, so they keep the size of the largest reach (Elastic Grab's 2.5 radii
        /// can be most of a 5x80k session). The brush tools are static in the Scene view handler,
        /// which calls this through them (MeshEditorSceneViewHandler.DropToolsAfterSession).
        /// </summary>
        internal void Drop()
        {
            Cancel();
            _affected = new List<AffectedVertex>();
            _direct = new Footprint();
            _mirrored = new[] { new Footprint(), new Footprint(), new Footprint() };
            foreach (ImagePlacement placement in _images) placement.Drop();
            _slot = new Dictionary<int, int>();
            _parts = new List<MirrorParts>();
            _partsWelded = new List<int>();
            _keptPartsPool = new List<MirrorParts>();
            _keptParts = null;
            _framePool = System.Array.Empty<Matrix4x4>();
            _framePoolCount = 0;
            _mirrorFramePool = System.Array.Empty<MirrorFrames>();
            _frameStamp = System.Array.Empty<int>();
            _frameAt = System.Array.Empty<int>();
            _frameGeneration = 0;
        }

        internal void Cancel()
        {
            _isStroking = false;
            _affected.Clear();
            _affectedWorldToEdit = null;
            _affectedMirrorFrames = null;
            _driverWorldToEdit = null;
            _strokeWorldToEdit = Matrix4x4.identity;
            _grabWelded = -1;
            _pushPullActive = false;
            _pushNormal = Vector3.zero;
        }

        /// <summary>
        /// The press, after the raycast: undo, the footprint and its carried mirror, the frames.
        /// The hit came from the current picture: the Scene view made it current on this press
        /// (MeshEditorSession.EnsurePictureCurrent) before it raycast.
        /// </summary>
        internal void Begin(MeshEditorSession session, BVHHit hit, bool pushPull)
        {
            EditableMeshData data = session.EditData;
            // Nothing of the last stroke survives a press, even one that throws below: a drag
            // after a failed press would otherwise write the last stroke's start positions back.
            Cancel();
            _pressPooled = SpeedPaths.PooledPressFrames;   // read once: the whole press takes one path (fix 9)

            // Undo first: it is where the symmetry maps — and with them the carry — are brought
            // up to date, and the maps refuse to rebuild once the stroke is under way.
            session.RecordUndo(_undoLabel, includeWeights: false);   // a shape stroke: no weights to keep (2.0.76)
            _grabWelded = data.Weld.OriginalToWelded[hit.NearestVertexOriginal];

            Vector3[] drawn = session.PictureAtPress();
            _grabWorldPos = PictureSnapshot.CentreOf(hit, drawn, data);

            _perVertex = !OneFrameDrawsEveryVertex(session);
            _skin.Read(session);
            try
            {
                MeasureDirect(session, data, drawn);
                BuildAffected(session, data, hit.ClosestPoint, drawn);
                BuildFrames(session, data);
            }
            finally { _skin.Release(); }

            _pushPullActive = pushPull;
            if (_pushPullActive)
                _pushNormal = data.Normals[hit.NearestVertexOriginal].normalized;
            _strokeApplied = false;
            _isStroking = true;
        }

        bool _strokeApplied;   // this stroke has applied once, in full

        /// <summary>
        /// A drag's apply: the stroke's first in full, every later one only what the drag marked
        /// (EditableMeshData.ApplyMarkedToMesh, Docs/35 A). Every affected vertex is marked on every drag.
        /// </summary>
        void ApplyTick(MeshEditorSession session, EditableMeshData data)
        {
            if (_strokeApplied) data.ApplyMarkedToMesh(session.ActiveMesh);
            else
            {
                data.ApplyToMesh(session.ActiveMesh);
                _strokeApplied = true;
            }
        }

        void MeasureDirect(MeshEditorSession session, EditableMeshData data, Vector3[] drawn)
        {
            SculptBrushSettings brush = session.SculptBrush;
            float reach = ReachRadius(brush);
            FootprintMeasure.Ball(drawn, data.Weld.WeldedCount, _grabWorldPos, reach, _direct);
            // Connected Only: the same ball and the same falloff, on the piece pressed only (2.0.89).
            // Weighed by the distance along the surface instead (2.0.87-2.0.88), the far side of a cut
            // inside one piece, its sides apart and joined beyond, was far round the cut's end and
            // moved less, and the cut opened (the owner's Trousers).
            if (brush.ConnectedOnly) _direct.KeepPiece(data.WeldedPiece, data.WeldedPiece[_grabWelded]);
            _direct.Weigh(reach, brush.Falloff, _easeFrom, brush.SoftEnds);
        }

        void BuildAffected(MeshEditorSession session, EditableMeshData data, Vector3 localHitPoint, Vector3[] drawn)
        {
            float[] mask = session.GetToolMaskWeights();
            bool anyMirror = false;
            SculptBrushSettings brush = session.SculptBrush;
            // The twin rule (SculptTools/TwinLimit.cs), whenever a mirror is live: the other leg's direct push
            // first, so the carry takes the limited weights; the mirror images below, once they are measured.
            bool twinRule = _twinLimit.Begin(session, data, _skin, _grabWelded, localHitPoint, _grabWorldPos, ReachRadius(brush), brush.Falloff, _easeFrom, drawn, brush.SoftEnds);
            if (twinRule) _twinLimit.LimitDirect(_direct);
            for (int axis = 0; axis < 3; axis++)
            {
                if (session.IsMirrorAxisActive(axis))
                {
                    // Connected Only: the mirror moves the piece pressed and its mirror image, nothing else (MirrorPieces).
                    MirrorPieces pieces = brush.ConnectedOnly ? session.MirrorPiecesFor(axis) : null;
                    MirrorCarry.Carry(_direct, session.CarryMapFor(axis), _mirrored[axis], pieces);
                    // MirrorMatch.Spatial (Docs/34): every unpaired vertex takes the weight of its
                    // mirror image, measured like a vertex — in the ball, or along the walk — and
                    // its anchor drives it.
                    MirrorImages images = session.MirrorImagesFor(axis);
                    if (images != null)
                    {
                        int carried = _mirrored[axis].Count;
                        float reach = ReachRadius(brush);
                        // Only the images that can land in the ball (exact twins leave most far-side vertices an image).
                        session.PlaceMirrorImagesNear(images, data.WeldedPositions, drawn, _images[axis], _grabWorldPos, reach, _skin);
                        _images[axis].AddBall(_grabWorldPos, reach, brush.Falloff, _easeFrom, _mirrored[axis],
                            brush.ConnectedOnly ? data.WeldedPiece : null, brush.ConnectedOnly ? data.WeldedPiece[_grabWelded] : -1, brush.SoftEnds, pieces);
                        if (twinRule) _twinLimit.LimitImages(axis, _mirrored[axis], carried);
                    }
                    else _images[axis].Clear();
                    anyMirror = true;
                }
                else { _mirrored[axis].Clear(); _images[axis].Clear(); }
            }
            _twinLimit.Release();

            // Gather every part per vertex, in first-seen order: the direct footprint, then X, Y, Z.
            // _partsWelded[k] is the vertex whose parts are _parts[k].
            _slot.Clear();
            _parts.Clear();
            _partsWelded.Clear();
            int SlotOf(int w)
            {
                if (_slot.TryGetValue(w, out int s)) return s;
                s = _parts.Count;
                _slot.Add(w, s);
                _parts.Add(new MirrorParts { DriverX = -1, DriverY = -1, DriverZ = -1 });
                _partsWelded.Add(w);
                return s;
            }
            float MaskOf(int w) => mask != null && (uint)w < (uint)mask.Length ? mask[w] : 1f;

            for (int i = 0; i < _direct.Count; i++)
            {
                int w = _direct.Welded[i];
                int s = SlotOf(w);
                MirrorParts p = _parts[s];
                p.Direct = _direct.Weight[i] * MaskOf(w);
                _parts[s] = p;
            }
            for (int axis = 0; axis < 3; axis++)
            {
                Footprint m = _mirrored[axis];
                for (int i = 0; i < m.Count; i++)
                {
                    int w = m.Welded[i];
                    int s = SlotOf(w);
                    MirrorParts p = _parts[s];
                    float weight = m.Weight[i] * MaskOf(w);   // the receiver's mask, the direct expression
                    if (axis == 0) { p.Mirror.x = weight; p.DriverX = m.Source[i]; }
                    else if (axis == 1) { p.Mirror.y = weight; p.DriverY = m.Source[i]; }
                    else { p.Mirror.z = weight; p.DriverZ = m.Source[i]; }
                    _parts[s] = p;
                }
            }

            List<MirrorParts> keptParts = null;
            if (_perVertex && anyMirror)
            {
                if (_pressPooled)
                {
                    // Fix 9: the stroke's own list, reused press after press.
                    _keptPartsPool.Clear();
                    keptParts = _keptPartsPool;
                }
                else keptParts = new List<MirrorParts>(_parts.Count);
            }

            // Centre Blend (Core/CentreBlend.cs, 2.0.78): under Narrow Band or Clip at Plane each part's
            // weight becomes its voted share, so only the strongest part is left away from the plane,
            // and the write holds a centre vertex on its plane and stops any vertex at a plane it would
            // cross. Soft leaves both alone, to the bit.
            CentreBlend blend = MeshEditorSession.CentreBlend;
            SymmetryMap[] blendMaps = blend != CentreBlend.Soft && anyMirror ? session.LiveMirrorMaps() : null;
            float band = blendMaps != null ? CentreBlendRule.BandOf(blend, session.EditFrameScale()) : 0f;

            _affected.Clear();
            for (int k = 0; k < _parts.Count; k++)
            {
                int w = _partsWelded[k];
                MirrorParts p = _parts[k];
                int hold = 0;
                if (blendMaps != null)
                {
                    CentreBlendRule.Of(w, data.WeldedPositions[w], band, blendMaps, out Vector3 outside, out int onPlanes, out int livePlanes);
                    CentreBlendRule.Share(ref p.Direct, ref p.Mirror, outside);
                    hold = CentreBlendRule.HoldFlags(livePlanes, onPlanes);
                }
                else if (anyMirror)
                    CentreBlendRule.SoftShare(ref p.Direct, ref p.Mirror);   // Soft: averaged, as proportional editing (2026-11-29)
                float oW = p.Direct, mX = p.Mirror.x, mY = p.Mirror.y, mZ = p.Mirror.z;
                Vector3 cw;
                cw.x = oW - mX + mY + mZ;
                cw.y = oW + mX - mY + mZ;
                cw.z = oW + mX + mY - mZ;
                if (Mathf.Abs(cw.x) < FootprintMeasure.MinFalloff && Mathf.Abs(cw.y) < FootprintMeasure.MinFalloff
                    && Mathf.Abs(cw.z) < FootprintMeasure.MinFalloff)
                    continue;
                // Side Lock X: only the brush's own side moves. Its side is the side of the click.
                if (session.SideLockX && !SculptAxisLock.IsOnBrushSide(w, localHitPoint.x >= 0 ? 1f : -1f, 0, data, session.SymmetryX))
                    continue;
                _affected.Add(new AffectedVertex { WeldedIndex = w, StartLocalPos = data.WeldedPositions[w], CompositeWeight = cw, Hold = hold });
                keptParts?.Add(p);
            }
            _keptParts = keptParts;
        }

        List<MirrorParts> _keptParts;

        /// <summary>
        /// True when one frame draws every vertex, so each vertex's own frame IS that frame: one mesh
        /// with P off (every vertex drawn through the mesh's frame), or one mesh whose rig is at its
        /// bind pose (every skin frame is the mesh's frame; SourceFrame.SessionIsAtBindPose). Then the
        /// press uses the mesh's frame itself, not a blend within float noise of it, so a bind-pose
        /// avatar gets bit for bit the arithmetic of before, and no frame is worked out per vertex.
        /// Several meshes always take each vertex's own frame: the edit frame is another mesh's.
        /// </summary>
        static bool OneFrameDrawsEveryVertex(MeshEditorSession session)
            => session.EditSet.Owners.Count < 2 && (!session.SkinnedDisplayActive || SourceFrame.SessionIsAtBindPose(session));

        void BuildFrames(MeshEditorSession session, EditableMeshData data)
        {
            _affectedWorldToEdit = null;
            _affectedMirrorFrames = null;
            _driverWorldToEdit = null;
            _frameFallbackReported = false;

            // The mesh's frame: what the fold writes through where one frame draws every vertex, and
            // what push/pull measures its normal in. Each affected vertex gets its own below otherwise.
            _strokeWorldToEdit = data.WorldToLocal;
            if (!_perVertex) return;
            if (_pressPooled)
            {
                BuildFramesPooled(session, data);
                return;
            }

            _affectedWorldToEdit = new Matrix4x4[_affected.Count];
            for (int i = 0; i < _affected.Count; i++)
                _affectedWorldToEdit[i] = WorldToEditOf(session, data, _affected[i].WeldedIndex);
            if (_keptParts == null) return;

            // The driver frames, collected once so a mouse-move costs an array index. A driver is
            // often outside the footprint (a mask can drop it), so it is not looked up in _affected.
            var frameIndex = new Dictionary<int, int>();
            var frames = new List<Matrix4x4>();
            int IndexOfFrame(int welded)
            {
                if (welded < 0) return -1;
                if (frameIndex.TryGetValue(welded, out int existing)) return existing;
                int added = frames.Count;
                frames.Add(WorldToEditOf(session, data, welded));
                frameIndex.Add(welded, added);
                return added;
            }
            _affectedMirrorFrames = new MirrorFrames[_affected.Count];
            for (int i = 0; i < _affected.Count; i++)
            {
                MirrorParts p = _keptParts[i];
                _affectedMirrorFrames[i] = new MirrorFrames
                {
                    Direct = p.Direct,
                    Mirror = p.Mirror,
                    FrameX = p.Mirror.x != 0f ? IndexOfFrame(p.DriverX) : -1,
                    FrameY = p.Mirror.y != 0f ? IndexOfFrame(p.DriverY) : -1,
                    FrameZ = p.Mirror.z != 0f ? IndexOfFrame(p.DriverZ) : -1,
                };
            }
            _driverWorldToEdit = frames.ToArray();
            _keptParts = null;
        }

        Matrix4x4 WorldToEditOf(MeshEditorSession session, EditableMeshData data, int welded)
        {
            MeshEditorCounters.PressFrameInversions++;
            int split = data.Weld.WeldedToOriginal[welded][0];
            // The skin read at the press gives the same frame, worked out without Matrix4x4's column methods
            // (Core/PressSkin.cs); a frame it cannot invert goes the session's way, whose rule decides the fallback.
            if (_skin.TryWorldToEdit(split, out Matrix4x4 worldToEdit)) return worldToEdit;
            return session.UsableEditToWorldOfSplit(split, ref _frameFallbackReported, _undoLabel).inverse;
        }

        // ── The press's frames, pooled (SpeedPaths.PooledPressFrames; Docs/34, S3 fix 9) ──
        //
        // The old path above allocates the frame arrays, a Dictionary, a List and its copy on every
        // press that takes a frame per vertex, and works out a driver's frame (a blended skin frame and its
        // inverse) again although the driver is usually an affected vertex whose frame it has just
        // worked out: Elastic Grab with Symmetry X on 5x80k inverts about 25,000 frames for 17,000
        // vertices. This path keeps one pooled table: the affected vertices' frames first, in
        // their order, then each driver that is not an affected vertex, and every vertex's frame is
        // worked out once (a stamp per welded vertex says where it is). Each entry is the same call
        // on the same vertex as the old path's, so the same matrix; the drag reads the same values
        // through other indices. The calls that remain come in the old order, so an unusable frame
        // is reported for the same vertex.

        bool _pressPooled;                                            // this press takes fix 9's path
        List<MirrorParts> _keptPartsPool = new List<MirrorParts>();
        Matrix4x4[] _framePool = System.Array.Empty<Matrix4x4>();     // affected frames, then other drivers'
        int _framePoolCount;
        MirrorFrames[] _mirrorFramePool = System.Array.Empty<MirrorFrames>();
        int[] _frameStamp = System.Array.Empty<int>();                // per welded vertex: == _frameGeneration when in the table
        int[] _frameAt = System.Array.Empty<int>();                   // its index in _framePool
        int _frameGeneration;

        void BuildFramesPooled(MeshEditorSession session, EditableMeshData data)
        {
            int n = _affected.Count;
            int weldedCount = data.Weld.WeldedCount;
            if (_frameStamp.Length < weldedCount)
            {
                _frameStamp = new int[weldedCount];
                _frameAt = new int[weldedCount];
                _frameGeneration = 0;
            }
            if (++_frameGeneration == int.MaxValue) { System.Array.Clear(_frameStamp, 0, _frameStamp.Length); _frameGeneration = 1; }

            _framePoolCount = 0;
            EnsureFramePool(n);
            for (int i = 0; i < n; i++)
            {
                int w = _affected[i].WeldedIndex;
                _framePool[i] = WorldToEditOf(session, data, w);
                _frameStamp[w] = _frameGeneration;
                _frameAt[w] = i;
            }
            _framePoolCount = n;
            if (_keptParts == null)
            {
                _affectedWorldToEdit = _framePool;
                return;
            }

            if (_mirrorFramePool.Length < n) _mirrorFramePool = new MirrorFrames[System.Math.Max(n, 64)];
            for (int i = 0; i < n; i++)
            {
                MirrorParts p = _keptParts[i];
                _mirrorFramePool[i] = new MirrorFrames
                {
                    Direct = p.Direct,
                    Mirror = p.Mirror,
                    FrameX = p.Mirror.x != 0f ? PooledFrameOf(session, data, p.DriverX) : -1,
                    FrameY = p.Mirror.y != 0f ? PooledFrameOf(session, data, p.DriverY) : -1,
                    FrameZ = p.Mirror.z != 0f ? PooledFrameOf(session, data, p.DriverZ) : -1,
                };
            }
            // Only now: a driver added above may have grown the table into a new array.
            _affectedWorldToEdit = _framePool;
            _driverWorldToEdit = _framePool;
            _affectedMirrorFrames = _mirrorFramePool;
            _keptParts = null;
        }

        int PooledFrameOf(MeshEditorSession session, EditableMeshData data, int welded)
        {
            if (welded < 0) return -1;
            if (_frameStamp[welded] == _frameGeneration) return _frameAt[welded];
            EnsureFramePool(_framePoolCount + 1);
            int k = _framePoolCount++;
            _framePool[k] = WorldToEditOf(session, data, welded);
            _frameStamp[welded] = _frameGeneration;
            _frameAt[welded] = k;
            return k;
        }

        void EnsureFramePool(int count)
        {
            if (_framePool.Length >= count) return;
            System.Array.Resize(ref _framePool, System.Math.Max(count, System.Math.Max(64, _framePool.Length * 2)));
        }

        // ── The mouse ──

        Vector2 _pressMouse;

        /// <summary>
        /// The Scene view's events for either brush: F/Shift+F adjust, press, drag, release. The
        /// Scene view has made the picture current on a press (ReadsPictureOnPress) before this runs.
        /// </summary>
        internal void OnSceneGUI(MeshEditorSession session, SceneView sceneView, Event evt)
        {
            SculptBrushSettings brush = session.SculptBrush;
            if (brush.IsAdjusting)
            {
                HandleAdjustMode(sceneView, evt, brush);
                return;
            }

            if (evt.type == EventType.MouseDown && evt.button == 0 && !evt.alt)
            {
                BVHHit hit = session.RaycastPicture(evt.mousePosition);
                if (hit.Valid)
                {
                    Begin(session, hit, evt.control);   // Ctrl: push/pull for this stroke
                    _pressMouse = evt.mousePosition;
                    evt.Use();
                }
                return;
            }

            if (evt.type == EventType.MouseDrag && _isStroking)
            {
                Drag(session, WorldDelta(_pressMouse, evt.mousePosition, sceneView.camera));
                evt.Use();
                sceneView.Repaint();
                return;
            }

            if (evt.type == EventType.MouseUp && evt.button == 0 && _isStroking)
            {
                End(session);
                sceneView.Repaint();
                evt.Use();
            }
        }

        static void HandleAdjustMode(SceneView sceneView, Event evt, SculptBrushSettings brush)
        {
            if (evt.type == EventType.MouseMove || evt.type == EventType.MouseDrag)
            {
                brush.UpdateAdjust(evt.mousePosition);
                evt.Use();
                sceneView.Repaint();
            }
            else if (evt.type == EventType.MouseDown && evt.button == 0)
            {
                brush.EndAdjust();
                evt.Use();
            }
            else if (evt.type == EventType.KeyDown)
            {
                if (evt.keyCode == KeyCode.Escape)
                {
                    brush.CancelAdjust();
                    evt.Use();
                }
                else if (evt.keyCode == KeyCode.F || evt.keyCode == KeyCode.Return)
                {
                    brush.EndAdjust();
                    evt.Use();
                }
            }
        }

        /// <summary>
        /// The drag since the press, in world units: both mouse positions projected onto the
        /// plane through the grab point that faces the camera.
        /// </summary>
        internal Vector3 WorldDelta(Vector2 pressMouse, Vector2 currentMouse, Camera camera)
        {
            var dragPlane = new Plane(-camera.transform.forward, _grabWorldPos);
            Ray currentRay = HandleUtility.GUIPointToWorldRay(currentMouse);
            Ray startRay = HandleUtility.GUIPointToWorldRay(pressMouse);
            if (!dragPlane.Raycast(currentRay, out float currentDist)) currentDist = 0f;
            if (!dragPlane.Raycast(startRay, out float startDist)) startDist = 0f;
            return currentRay.GetPoint(currentDist) - startRay.GetPoint(startDist);
        }

        /// <summary>One mouse-move: the world-space drag since the press.</summary>
        internal void Drag(MeshEditorSession session, Vector3 worldDelta)
        {
            EditableMeshData data = session.EditData;
            float strength = session.SculptBrush.Strength;

            Vector3 localDelta;
            if (_pushPullActive)
            {
                // The push normal's component of the drag, measured in the mesh's frame: where one
                // frame draws every vertex it is the space the grabbed vertex moves in. With a frame
                // per vertex the normal is carried to the Scene below instead.
                float pushAmount = Vector3.Dot(_strokeWorldToEdit.MultiplyVector(worldDelta), _pushNormal);
                localDelta = _pushNormal * pushAmount * strength;
            }
            else
                localDelta = _strokeWorldToEdit.MultiplyVector(worldDelta) * strength;   // d = A⁻¹ D

            Vector3 ownerWorldDelta = worldDelta * strength;
            if (_perVertex && _pushPullActive)
            {
                int split = data.Weld.WeldedToOriginal[_grabWelded][0];
                Matrix4x4 hitFrame = session.UsableEditToWorldOfSplit(split, ref _frameFallbackReported, _undoLabel);
                Vector3 worldNormal = hitFrame.inverse.transpose.MultiplyVector(_pushNormal).normalized;
                ownerWorldDelta = worldNormal * Vector3.Dot(worldDelta, worldNormal) * strength;
            }

            for (int i = 0; i < _affected.Count; i++)
            {
                AffectedVertex av = _affected[i];
                Vector3 write;
                if (_affectedWorldToEdit == null)
                    write = Vector3.Scale(localDelta, av.CompositeWeight);            // one frame draws every vertex: the fold
                else if (_affectedMirrorFrames == null)
                    write = Vector3.Scale(_affectedWorldToEdit[i].MultiplyVector(ownerWorldDelta), av.CompositeWeight);
                else
                    write = MirrorRuleDelta(i, ownerWorldDelta);
                if (av.Hold != 0) write = CentreBlendRule.Hold(av.StartLocalPos, write, av.Hold);
                data.WeldedPositions[av.WeldedIndex] = av.StartLocalPos + write;
                data.MarkDisplayVertexDirty(av.WeldedIndex);
            }
            ApplyTick(session, data);
        }

        /// <summary>
        /// THE MIRROR RULE for the composite weight: the direct term takes this vertex's frame,
        /// each mirrored term the DRIVER's, mirrored in bind space. With every frame the same
        /// matrix this is Vector3.Scale(d, CompositeWeight) term for term.
        /// </summary>
        Vector3 MirrorRuleDelta(int i, Vector3 ownerWorldDelta)
        {
            MirrorFrames parts = _affectedMirrorFrames[i];
            Vector3 total = parts.Direct != 0f
                ? _affectedWorldToEdit[i].MultiplyVector(ownerWorldDelta) * parts.Direct
                : Vector3.zero;
            if (parts.FrameX >= 0)
                total += MirrorOnAxis(_driverWorldToEdit[parts.FrameX].MultiplyVector(ownerWorldDelta), 0) * parts.Mirror.x;
            if (parts.FrameY >= 0)
                total += MirrorOnAxis(_driverWorldToEdit[parts.FrameY].MultiplyVector(ownerWorldDelta), 1) * parts.Mirror.y;
            if (parts.FrameZ >= 0)
                total += MirrorOnAxis(_driverWorldToEdit[parts.FrameZ].MultiplyVector(ownerWorldDelta), 2) * parts.Mirror.z;
            return total;
        }

        static Vector3 MirrorOnAxis(Vector3 delta, int axis)
        {
            delta[axis] = -delta[axis];
            return delta;
        }

        /// <summary>The release.</summary>
        internal void End(MeshEditorSession session)
        {
            _isStroking = false;
            // The release writes nothing the last drag did not mark (Core/MovedVertexLog.cs, S3).
            session.EditData.MovedVertices?.NextCommitAddsNoWrites();
            session.EditData.ApplyToMesh(session.ActiveMesh);
            session.EditData.MarkBVHDirty();
        }

        /// <summary>The stroke's affected set: welded index and composite weight, in the order written.</summary>
        internal void CopyAffected(List<int> welded, List<Vector3> compositeWeights)
        {
            welded.Clear();
            compositeWeights?.Clear();
            foreach (AffectedVertex av in _affected)
            {
                welded.Add(av.WeldedIndex);
                compositeWeights?.Add(av.CompositeWeight);
            }
        }

        /// <summary>
        /// For tests: every vertex the press reached with its raw parts, before Center Line shares them out (its direct
        /// weight and its mirrored weight per axis, masked). Where both parts reach a vertex the composite is their
        /// share (CentreBlendRule.SoftShare or Share), so a part cannot be read back from it there.
        /// </summary>
        internal void CopyRawParts(List<int> welded, List<float> direct, List<Vector3> mirror)
        {
            welded.Clear();
            direct.Clear();
            mirror.Clear();
            for (int k = 0; k < _parts.Count; k++)
            {
                welded.Add(_partsWelded[k]);
                direct.Add(_parts[k].Direct);
                mirror.Add(_parts[k].Mirror);
            }
        }
    }
}
