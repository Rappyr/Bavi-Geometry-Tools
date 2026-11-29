using System;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.MeshEditor.SculptTools;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    public partial class MeshEditorSession
    {
        // ── Reach (Docs/21-two-spaces.md) ──
        //
        // What a reach tool asks the session, in one place: which mirror axes are live, who
        // carries whose weight across each, the picture a press measures in, the weight brushes'
        // one reach, the frame that draws a vertex (with its one fallback), and the scale between
        // the picture and bind space where a tool needs a bind-space distance.

        /// <summary>
        /// THE axis check: is a stroke mirrored across <paramref name="axis"/> (0 X, 1 Y, 2 Z)? On,
        /// with a map, and for X not under Side Lock X, which keeps a stroke on its own side. The
        /// tools that measure in the picture ask this; each tool's own copy goes as it moves over
        /// (Spatial Smooth's ignored Side Lock X, finding 40).
        /// </summary>
        internal bool IsMirrorAxisActive(int axis)
        {
            switch (axis)
            {
                case 0: return !SideLockX && SymmetryXEnabled && SymmetryX != null;
                case 1: return SymmetryYEnabled && SymmetryY != null;
                case 2: return SymmetryZEnabled && SymmetryZ != null;
                default: return false;
            }
        }

        /// <summary>
        /// Who takes whose weight across <paramref name="axis"/>'s plane, or null when that axis has
        /// no map: the pairs (a partner, or itself on the plane). With <see cref="MirrorMatch.Spatial"/>
        /// the unpaired vertices take their weight from their mirror images as well
        /// (<see cref="MirrorImagesFor"/>).
        /// </summary>
        internal CarryMap CarryMapFor(int axis)
        {
            SymmetryMap map = MapFor(axis);
            if (map == null || !map.IsBuilt) return null;
            return MirrorMatch == MirrorMatch.Spatial ? map.SpatialCarry(MirrorImagesFor(axis)) : map.PairCarry;
        }

        SymmetryMap MapFor(int axis) => axis == 0 ? SymmetryX : axis == 1 ? SymmetryY : axis == 2 ? SymmetryZ : null;

        readonly MirrorPieces[] _mirrorPieces = new MirrorPieces[3];

        /// <summary>
        /// Connected Only with a mirror: which piece the mirror across <paramref name="axis"/> may move
        /// from which (Core/MirrorPieces.cs: its own, or its exact mirror image). Null when the axis has
        /// no carry map. Kept until the carry map or the pieces are other objects.
        /// </summary>
        internal MirrorPieces MirrorPiecesFor(int axis)
        {
            CarryMap map = CarryMapFor(axis);
            if (map == null || (uint)axis > 2u) return null;
            int[] piece = EditData.WeldedPiece;
            // Exact twins only (2026-11-29): the image links that land within the old pairs' half edge count too.
            SymmetryMap symmetry = MapFor(axis);
            MirrorImages images = symmetry != null && symmetry.PerfectTwins ? MirrorImagesFor(axis) : null;
            MirrorPieces table = _mirrorPieces[axis];
            if (table == null || !table.IsFor(map, piece, images))
                _mirrorPieces[axis] = table = MirrorPieces.Build(map, piece, images, EditData.WeldedPositions, symmetry != null ? symmetry.PieceMatchTolerance : 0f);
            return table;
        }

        // ── How far the mirror reaches an unpaired vertex (Docs/34, stage S2) ──

        public const string MirrorMatchPref = "BMeshEditor_MirrorMatch";

        /// <summary>
        /// The mirror reach, in metres (2.0.76: fixed, no longer a preference). An unpaired vertex's
        /// mirror image is drawn through the frame of its anchor, the nearest vertex on the other
        /// side; this is how far that anchor may be. The anchor is the nearest vertex whatever the
        /// reach, so a reach only decides which images have one: every image whose anchor is within
        /// 4 cm follows (the owner's strap #20735 needed 4), and one farther off, a one-sided part
        /// with nothing near its mirror image, does not borrow a frame from an unrelated surface.
        /// </summary>
        public const float DefaultMirrorReach = 0.04f;

        static MirrorMatch? _mirrorMatch;
        static float _mirrorReach = DefaultMirrorReach;

        /// <summary>
        /// How a mirrored stroke reaches a vertex with no exact partner (Core/MirrorMatch.cs). A
        /// preference: it outlives the session and Unity. The proportional field follows at the next
        /// repaint, because the carry map it keys on is another object for each choice.
        /// </summary>
        public static MirrorMatch MirrorMatch
        {
            // A stored 1 is the removed Nearest (2.0.25 to 2.0.75): it reads as Spatial.
            get => _mirrorMatch ??= EditorPrefs.GetInt(MirrorMatchPref, (int)MirrorMatch.Spatial) == (int)MirrorMatch.Exact
                ? MirrorMatch.Exact : MirrorMatch.Spatial;
            set
            {
                if (_mirrorMatch == value) return;
                _mirrorMatch = value;
                EditorPrefs.SetInt(MirrorMatchPref, (int)value);
                if (IsActive) Instance.Proportional.BumpVersion();
                SceneView.RepaintAll();
            }
        }

        /// <summary>
        /// How far, in metres where the mesh is drawn at its bind pose, an unpaired vertex's mirror
        /// image may lie from the other side and still follow (<see cref="MirrorMatch.Spatial"/>):
        /// <see cref="DefaultMirrorReach"/>, never less, in effect, than the carry reach of two
        /// average edges (<see cref="MirrorImagesFor"/>). Not a setting; tests set it.
        /// </summary>
        public static float MirrorReach
        {
            get => _mirrorReach;
            internal set
            {
                if (_mirrorReach == value) return;
                _mirrorReach = value;
                if (IsActive) Instance.Proportional.BumpVersion();
                SceneView.RepaintAll();
            }
        }

        public const string CentreBlendPref = "BMeshEditor_CentreBlend";
        static CentreBlend? _centreBlend;

        /// <summary>
        /// How the drag tools blend a vertex's own and mirrored parts near a mirror plane
        /// (Core/CentreBlend.cs, 2.0.78): Soft (as before, the default), Narrow Band or Clip at Plane.
        /// A preference. Read at a stroke's press and a transform's start.
        /// </summary>
        public static CentreBlend CentreBlend
        {
            get => _centreBlend ??= (CentreBlend)Mathf.Clamp(EditorPrefs.GetInt(CentreBlendPref, (int)CentreBlend.Soft), 0, 2);
            set
            {
                if (_centreBlend == value) return;
                _centreBlend = value;
                EditorPrefs.SetInt(CentreBlendPref, (int)value);
                SceneView.RepaintAll();
            }
        }

        /// <summary>The map of each live mirror plane (null where it is not live), read once for a stroke or a transform (CentreBlendRule.Of).</summary>
        internal SymmetryMap[] LiveMirrorMaps()
        {
            var maps = new SymmetryMap[3];
            for (int k = 0; k < 3; k++) if (IsMirrorAxisActive(k)) maps[k] = MapFor(k);
            return maps;
        }

        /// <summary>For tests: forget the cached preferences, so the next read takes EditorPrefs again.</summary>
        internal static void ReloadMirrorPreferences() { _mirrorMatch = null; _mirrorReach = DefaultMirrorReach; _centreBlend = null; }

        /// <summary>
        /// The mirror reach in bind units: <see cref="MirrorReach"/> divided by the edit frame's
        /// scale. The reach is a mesh question (who may anchor whom), so it is answered in bind
        /// space; it is given in metres, as the mesh is drawn at its bind pose.
        /// </summary>
        internal float MirrorReachInBindUnits()
        {
            float scale = EditFrameScale();
            return MirrorReach / (scale > 1e-12f ? scale : 1f);
        }

        /// <summary>Metres per bind unit of the edit frame (its mean column length): one number for every mesh of the edit.</summary>
        internal float EditFrameScale()
        {
            Matrix4x4 frame = EditData != null ? EditData.LocalToWorld : Matrix4x4.identity;
            return (frame.MultiplyVector(Vector3.right).magnitude
                  + frame.MultiplyVector(Vector3.up).magnitude
                  + frame.MultiplyVector(Vector3.forward).magnitude) / 3f;
        }

        /// <summary>
        /// The image links across <paramref name="axis"/>'s plane under <see cref="MirrorMatch.Spatial"/>,
        /// or null (another choice, or no map). Built on first use and kept with the map
        /// (SymmetryMap.ImagesWithin). Ask it where a stroke fixes its maps: at a press, after
        /// RecordUndo, or at rest for the proportional field.
        /// </summary>
        internal MirrorImages MirrorImagesFor(int axis)
        {
            if (MirrorMatch != MirrorMatch.Spatial) return null;
            return MirrorImageLinksFor(axis);
        }

        /// <summary>
        /// The image links across <paramref name="axis"/>'s plane whatever Unpaired Points says, for what only PLACES a
        /// point with them: the twin rule's stand-in for a point without a twin (TwinLimit), which must limit a posed
        /// mesh's other leg under Stay Still too (the cold review, 2026-11-29). No weight is taken from them here.
        /// </summary>
        internal MirrorImages MirrorImageLinksFor(int axis)
        {
            SymmetryMap map = MapFor(axis);
            if (map == null || !map.IsBuilt || EditData == null) return null;
            MirrorImages before = map.ImagesBuilt;
            // Never less than the carry reach (two average edges): on a coarse mesh a few
            // centimetres can be under two edges.
            MirrorImages images = map.ImagesWithin(EditData, Mathf.Max(MirrorReachInBindUnits(), map.CarryReach));
            // A new set of links goes to the run log beside the map's own summary, so the owner's log
            // says how many unmatched vertices followed and how many had nothing within the reach.
            if (images != null && !ReferenceEquals(images, before) && Log != null && Log.IsWriting)
                Log.Line($"[Mesh Editor] Symmetry {map.Axis}, Mirror Match Spatial within {MirrorReach * 100f:0.##} cm:" + images.Describe());
            return images;
        }

        /// <summary>
        /// Place <paramref name="links"/>' images (Core/ImagePlacement.cs) for a stroke or the field:
        /// <paramref name="bind"/> the bind positions at the press, <paramref name="picture"/> where
        /// every welded vertex is drawn. Each image is drawn through its anchor's frame, the frame
        /// that draws the anchor (<see cref="UsableEditToWorldOfSplit"/>).
        /// </summary>
        internal void PlaceMirrorImages(MirrorImages links, Vector3[] bind, Vector3[] picture, ImagePlacement into)
        {
            if (links == null) { into.Clear(); return; }
            _imageSkin.Read(this);
            try { into.Place(links, bind, picture, ImageFrameSource(_imageSkin), ImageFastFrame(_imageSkin)); }
            finally { _imageSkin.Release(); }
        }

        /// <summary>
        /// <see cref="PlaceMirrorImages"/> for one ball, a Grab press: only the images that can lie within
        /// <paramref name="reach"/> of <paramref name="centre"/> (ImagePlacement.PlaceNear), with the press's own skin.
        /// Since 2026-11-29 most far-side vertices of a sloppy export have an image (exact twins only), so placing them
        /// all at every press would cost a frame each for vertices nowhere near the brush.
        /// </summary>
        internal void PlaceMirrorImagesNear(MirrorImages links, Vector3[] bind, Vector3[] picture, ImagePlacement into,
            Vector3 centre, float reach, PressSkin skin)
        {
            if (links == null) { into.Clear(); return; }
            into.PlaceNear(links, bind, picture, ImageFrameSource(skin), centre, reach, skin.StretchBound(UnposedStretch()), ImageFastFrame(skin));
        }

        readonly PressSkin _imageSkin = new PressSkin();

        /// <summary>
        /// The frame that draws a welded vertex, for placing mirror images: the press skin's blend where the mesh is
        /// posed (PressSkin.TryEditToWorld: the same frame <see cref="UsableEditToWorldOfSplit"/> gives, without its
        /// general 4x4 path), the mesh's one frame asked once per mesh where it is not, and the session's rule
        /// otherwise (an unusable frame, inside a mesh view). Placing an image of every far-side vertex the slow way
        /// cost about 1 to 3 µs a frame.
        /// </summary>
        Func<int, Matrix4x4> ImageFrameSource(PressSkin skin)
        {
            EditableMeshData data = EditData;
            bool reported = false;
            var unposed = new System.Collections.Generic.Dictionary<int, Matrix4x4>();
            return welded =>
            {
                int split = data.Weld.WeldedToOriginal[welded][0];
                Matrix4x4 frame = default;
                int mesh = -1;
                if (skin != null && skin.TryEditToWorld(split, out frame, out mesh)) return frame;
                if (mesh >= 0)
                {
                    if (!unposed.TryGetValue(mesh, out frame))
                        unposed[mesh] = frame = UsableEditToWorldOfSplit(split, ref reported, "Mirror image");
                    return frame;
                }
                return UsableEditToWorldOfSplit(split, ref reported, "Mirror image");
            };
        }

        /// <summary>
        /// The same frames as <see cref="ImageFrameSource"/>, readable on any thread (ImagePlacement places many images on
        /// several threads): the press skin's blend for a posed mesh, and for a mesh that is not posed its one frame, asked
        /// of the session here, on this thread, before any placement. False for the rest (an unusable frame, inside a mesh
        /// view): the placement then asks <see cref="ImageFrameSource"/> on the main thread.
        /// </summary>
        ImagePlacement.FastFrame ImageFastFrame(PressSkin skin)
        {
            EditableMeshData data = EditData;
            if (skin == null || data == null) return null;
            int meshes = EditSet != null && EditSet.Owners.Count > 1 && data.OwnerSplitOffsets != null ? EditSet.Owners.Count : 1;
            var unposed = new Matrix4x4[meshes];
            var have = new bool[meshes];
            bool reported = false;
            int splits = data.Weld.OriginalToWelded.Length;
            for (int o = 0; o < meshes; o++)
            {
                int split = meshes > 1 ? data.OwnerSplitOffsets[o] : 0;
                if ((uint)split >= (uint)splits) continue;
                if (skin.TryEditToWorld(split, out _, out int mesh) || mesh != o) continue;
                Matrix4x4 frame = UsableEditToWorldOfSplit(split, ref reported, "Mirror image");
                if (!SkinFrameGuard.IsInvertible(frame)) continue;   // the fallback's own case: leave it to the main thread
                unposed[o] = frame;
                have[o] = true;
            }
            int[][] toOriginal = data.Weld.WeldedToOriginal;
            return (int welded, out Matrix4x4 f) =>
            {
                int split = toOriginal[welded][0];
                if (skin.TryEditToWorld(split, out f, out int mesh)) return true;
                if ((uint)mesh < (uint)have.Length && have[mesh]) { f = unposed[mesh]; return true; }
                return false;
            };
        }

        /// <summary>The largest stretch (Frobenius norm of the 3x3 part) of a mesh's frame where it is not posed: the edit frame, or each mesh's own with several.</summary>
        float UnposedStretch()
        {
            float Frobenius(Matrix4x4 m) => Mathf.Sqrt(m.m00 * m.m00 + m.m01 * m.m01 + m.m02 * m.m02 + m.m10 * m.m10 + m.m11 * m.m11
                                                       + m.m12 * m.m12 + m.m20 * m.m20 + m.m21 * m.m21 + m.m22 * m.m22);
            float bound = EditData != null ? Frobenius(EditData.LocalToWorld) : 1f;
            if (EditSet != null && EditSet.Owners.Count > 1)
                foreach (MeshEditOwner owner in EditSet.Owners)
                    if (owner?.LocalData != null) bound = Mathf.Max(bound, Frobenius(owner.LocalData.LocalToWorld * owner.EditToLocal));
            return bound;
        }

        /// <summary>
        /// The picture a press measures in: world position of every welded vertex as drawn.
        /// The Scene view made it current on this press (EnsurePictureCurrent) before it raycast,
        /// so asking again would refresh it twice — and with a preview live that rebuilds every
        /// previewed mesh's composite. It is refreshed here only when it was never published or
        /// does not fit the mesh, which only a caller outside the Scene view can leave behind.
        /// </summary>
        internal Vector3[] PictureAtPress()
        {
            Vector3[] drawn = _picture.DisplayWelded;
            if (drawn == null || EditData == null || drawn.Length != EditData.Weld.WeldedCount)
                drawn = EnsurePictureCurrent().DisplayWelded;
            return drawn;
        }

        readonly PictureSnapshot _strokePicture = new PictureSnapshot();

        /// <summary>
        /// A copy of the picture at this press, for the tick brushes (Core/PictureSnapshot.cs):
        /// they measure and raycast in it until the stroke ends and releases it. One per
        /// session, reused stroke after stroke.
        /// </summary>
        internal PictureSnapshot BeginStrokePicture()
        {
            PictureAtPress();
            _strokePicture.Capture(_picture);
            return _strokePicture;
        }

        /// <summary>
        /// The weight brushes' reach (SculptTools/WeightBrushReach.cs): measured once per pointer
        /// event over every mesh, outside the mesh views, and read by each mesh's brush inside its
        /// own view. One per session, because with several meshes there is one brush per mesh
        /// and one reach for all of them. Dropped when the session ends (<see cref="Exit"/>).
        /// </summary>
        internal WeightBrushReach WeightBrushReach { get; } = new WeightBrushReach();

        bool _weightRefusalReported;

        /// <summary>
        /// Should a weight brush that refuses a press say so? Yes outside a weight event of several
        /// meshes, where each press is its own; and the first time within one
        /// (<see cref="BeginOwnerWeightEvent"/> resets it), because the dispatcher runs the same
        /// press in every mesh's view and one line is enough to say why nothing was painted.
        /// </summary>
        internal bool FirstWeightRefusalOfThisEvent()
        {
            if (!_ownerWeightEvent) return true;
            if (_weightRefusalReported) return false;
            _weightRefusalReported = true;
            return true;
        }

        /// <summary>
        /// Bring every symmetry map in use up to date for a stroke about to start, even with the
        /// drag flag already up. The same upkeep <see cref="RecordUndo"/> gives every tool before
        /// its first write (<see cref="EnsureSymmetryMapsBeforeAction"/>).
        ///
        /// WHY A STROKE ASKS FOR IT ITSELF. The weight brushes carry their mirror through these
        /// maps, which the stroke fixes at its press. A weight press raises the drag flag before
        /// the brush runs, and while it is up a read of a map skips the upkeep; with several
        /// meshes the brush's RecordUndo runs inside a mesh view, where the map fields hold that
        /// mesh's own maps and the session's are not looked at. Without this, the first weight
        /// stroke after a geometry edit would carry its mirror through the map from before it.
        /// </summary>
        /// <exception cref="InvalidOperationException">Inside a mesh view, where the map fields are that mesh's.</exception>
        internal void EnsureSymmetryMapsForStroke()
        {
            if (InOwnerContext)
                throw new InvalidOperationException("[Mesh Editor] The session's symmetry maps are brought up to date outside the mesh views: inside one, the map fields hold that mesh's own maps.");
            EnsureSymmetryMapsBeforeAction();
        }

        /// <summary>
        /// What a world ray hits on ONE mesh's own surface, handed back in the session's indices:
        /// the triangle moved by the mesh's triangle offset (the corners keep their order, so the
        /// barycentric weights still fit), the nearest vertex by its split offset, and the point
        /// into edit space. The weight brushes' reach measures around it when "Paint across meshes"
        /// is off: a drag then follows the stroking mesh's own surface, even where another mesh is
        /// drawn in front of it (owner decision D2 = i, the behaviour page 21 keeps).
        ///
        /// IT IS THE RAYCAST THAT MESH'S VIEW MAKES, WITHOUT OPENING THE VIEW. Inside a mesh's view
        /// the current mesh data is that mesh's own buffer, and whether a raycast reads the drawn
        /// surface or the bind one is decided by it (plan F11). Here the same buffer is raycast with
        /// the same flag, while it is what the view would make it (<see cref="OwnerMirrorIsCurrent"/>):
        /// a weight stroke never moves the geometry, so on every mouse-move of a stroke it is. Opening
        /// the view each time cost an allocation and a compare of every position of the mesh, for a
        /// raycast that reads nothing else (review fix). When the session's geometry has moved since
        /// the view last refilled the buffer, the view is opened, which refills it first; it is only
        /// read, as no weight event is open, so no write guard runs and nothing is marked.
        /// </summary>
        /// <exception cref="InvalidOperationException">Inside a mesh view, where the session's indices are not there.</exception>
        internal BVHHit RaycastPictureOfMesh(int ownerId, Ray worldRay)
        {
            if (InOwnerContext)
                throw new InvalidOperationException("[Mesh Editor] One mesh's surface is raycast from outside the mesh views: its hit is handed back in the session's indices, which a view does not have.");
            if ((uint)ownerId >= (uint)EditSet.Owners.Count)
                throw new ArgumentOutOfRangeException(nameof(ownerId), ownerId, $"The session has meshes 0 to {EditSet.Owners.Count - 1}.");
            // One mesh has no view: its surface is the session's.
            if (EditSet.Owners.Count == 1) return RaycastPicture(worldRay);
            MeshEditOwner owner = EditSet.Owners[ownerId];
            EditableMeshData local = owner.LocalData;
            _ownerPanels.TryGetValue(owner.Id, out OwnerPanelState panel);
            // The flag is UseDisplayPositions as it reads inside that view, where EditData is the
            // mesh's own buffer (SkinnedDisplayActive's several-meshes case).
            BVHHit hit = OwnerMirrorIsCurrent(panel, local.Weld.WeldedCount, EditData.MeshVersion)
                ? MeshRaycast.RaycastWorld(local, worldRay, (UseSkinnedDisplay && local.HasDisplayPositions) || _isDisplayCompositeActive)
                : RaycastPictureInView(ownerId, worldRay);
            if (!hit.Valid) return hit;
            EditableMeshData data = EditData;
            hit.TriangleIndex += data.OwnerTriangleOffsets[ownerId];
            if (hit.NearestVertexOriginal >= 0) hit.NearestVertexOriginal += data.OwnerSplitOffsets[ownerId];
            hit.ClosestPoint = owner.LocalToEdit.MultiplyPoint3x4(hit.ClosestPoint);
            return hit;
        }

        /// <summary>
        /// The same raycast inside the mesh's view, which first refills a buffer that is behind the
        /// session. A method of its own because the lambda's captured variables would otherwise be
        /// allocated on every call of <see cref="RaycastPictureOfMesh"/>, view or no view.
        /// </summary>
        BVHHit RaycastPictureInView(int ownerId, Ray worldRay)
        {
            BVHHit hit = default;
            RunForOwner(ownerId, () => hit = RaycastPicture(worldRay));
            return hit;
        }

        /// <summary>
        /// THE frame that draws split vertex <paramref name="split"/>, safe to invert: its skin
        /// frame (<see cref="ComputeVertexEditToWorld"/>), or, when that cannot be inverted (a bone
        /// scaled to zero, a vertex with no weight; SkinFrameGuard), the frame of the vertex's own
        /// mesh (<see cref="OwnerEditToWorldOfSplit"/>). Every tool that turns a world drag into a
        /// bind-space delta asks this, so one rule decides the fallback: the brushes (GrabStroke),
        /// the transforms (DragCache), the gizmo's pivot (PivotResolver) and the bind-length scale
        /// below. With several meshes the session's edit frame is another mesh's, so it is never
        /// the fallback (finding 43); with one mesh the vertex's own mesh frame is the edit frame.
        /// </summary>
        /// <param name="reported">The asking drag's flag: an unusable frame is reported once per drag.</param>
        /// <param name="what">The tool asking, for that Console line.</param>
        internal Matrix4x4 UsableEditToWorldOfSplit(int split, ref bool reported, string what)
        {
            Matrix4x4 frame = ComputeVertexEditToWorld(split);
            // The fallback is worked out only when it is needed: a drag asks this for every
            // vertex it writes.
            return SkinFrameGuard.IsInvertible(frame) ? frame
                : SkinFrameGuard.UsableOr(frame, OwnerEditToWorldOfSplit(split), ref reported, what);
        }

        /// <summary>
        /// World units per bind unit where welded vertex <paramref name="welded"/> is drawn: the
        /// mean column length of the frame that draws it. For the tools that measure a reach in
        /// the picture but keep a bind-space distance of their own (Spatial Smooth's kernel).
        /// The edit frame's scale, which those used to divide by, is another mesh's in a merged
        /// mesh whose parts are stored at different scales (page 21, the owner's Heels: 0.733).
        /// </summary>
        /// <param name="reported">The asking stroke's flag: an unusable frame is reported once per stroke (SkinFrameGuard).</param>
        /// <param name="what">The tool asking, for that Console line.</param>
        internal float WorldUnitsPerBindUnit(int welded, ref bool reported, string what)
        {
            EditableMeshData data = EditData;
            int split = (uint)welded < (uint)data.Weld.WeldedCount ? data.Weld.WeldedToOriginal[welded][0] : 0;
            Matrix4x4 frame = UsableEditToWorldOfSplit(split, ref reported, what);
            float scale = (frame.MultiplyVector(Vector3.right).magnitude
                         + frame.MultiplyVector(Vector3.up).magnitude
                         + frame.MultiplyVector(Vector3.forward).magnitude) / 3f;
            return scale > 1e-12f ? scale : 1f;
        }
    }
}
