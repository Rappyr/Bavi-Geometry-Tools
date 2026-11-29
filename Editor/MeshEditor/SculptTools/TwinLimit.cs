using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEngine;

namespace BaviGeometry.MeshEditor.SculptTools
{
    /// <summary>
    /// THE TWIN RULE'S LIMIT for one Grab or Elastic Grab press (2.0.83; the limit as of 2.0.84; on whenever a
    /// mirror is live since 2.0.85, with no setting). A point on the other leg is pushed by the brush no harder
    /// than it would be if it were drawn exactly at the mirror image of its twin, which is the push it gets when
    /// both legs are posed alike. Wherever the two sides are drawn as mirror images nothing changes, so Soft
    /// blends as before; where the other leg is drawn nearer the brush than the mirror of your leg (legs that
    /// touch), its push shrinks to what the mirror allows, and the mirror cannot carry a push back onto your leg
    /// that your own brush did not make. It acts only where the two sides are posed differently, so it is the
    /// automatic switch between "as before" and "the other leg cannot push your leg back".
    ///
    /// | Rule | Why |
    /// |---|---|
    /// | Which leg: the bones a point follows (a left or right weight of a half or more, by each mesh's own bone groups' sides), else its rest-pose side against the click's | Trouser legs can overlap past the centre line even in the rest pose (the owner); by position alone part of the clicked leg would count as the other. Each mesh of an edit reads its own bone groups, so a body and trousers edited together are told apart by their bones too |
    /// | The limit compares distances, not weights: a point is limited only when its twin's mirror image is farther from the brush than the point itself (by more than float rounding), and then to the push at that image | Where the sides are drawn as mirror images the two distances are the same, so nothing changes, to the bit, for every falloff (Random included, which does not fall with distance) and under Connected Only (the same straight line, on the piece pressed) |
    /// | The mirror image across X goes through the centre bones the twin hangs from (2.0.85): each bone's share of the twin is mirrored across the plane of its centre bone, the bone itself when it is neither left nor right, else its nearest ancestor that is neither and has a bind pose in that mesh. The plane is <c>W = S R S^-1</c>, S that bone's skin frame as the picture was drawn at the press, R the mirror of edit space | Symmetry ▸ Pose mirrors the pose through the centre bones (the hips for the legs, the chest for the arms). One plane for every point (the edit frame's, 2.0.84) limited points posed alike under a turned centre bone: a breast under a turned chest, a turned head, legs under turned hips when the root bone is not the hips. A point that follows only centre bones always gets its own place back, so a turned head needs no exception (2.0.84 left such points alone) |
    /// | Where every share of the twin has the same centre bone, the image is <c>W drawn</c>, one product. A twin split between centre bones turned differently (where a spine hands over to a chest) takes <c>M A^-1 drawn</c>, A its skin frame and M the same blend of each bone's frame mirrored across its own plane | Across one plane (its strongest bone's) the image of such a point lands beside where a mirrored pose draws it: up to 4.6 mm of a 1 cm drag limited on a chest turned 40° (GrabTwinRuleTests) |
    /// | The edit frame's plane where there is nothing better: a mesh with no posed display (P off draws every point through that frame, where its mirror is exact), a mesh with no left and right bone groups (no bone is known to be a centre bone), a share whose bone has no centre with a bind pose, and the Y and Z mirrors | The same mirror the pose note measures with (MirrorFidelity) |
    /// | The mirror images of unpaired vertices (Mirror Match = Mirror Image) are limited the same way: an image drawn on the other leg pushes its receiver no harder than the image would be pushed at the mirror of the receiver | An image is drawn where its anchor is drawn; on legs that touch, the other leg's anchors are inside the brush, and their images would push your leg's unpaired points back from outside the brush |
    ///
    /// Only the other leg is limited: your own leg follows the brush. Since 2026-11-29 (exact twins only) a point with no
    /// twin is limited at its mirror image's anchor instead; a point with nothing of its mesh across the plane is left alone.
    /// </summary>
    internal sealed class TwinLimit
    {
        /// <summary>
        /// Tests only: presses go without the limit, so a test can show that the limit changes nothing where the
        /// two sides are posed alike, and what it takes away where they are not. No menu or setting reaches it.
        /// </summary>
        internal static bool OffForTests;

        /// <summary>R: the mirror of edit space across its x = 0 plane.</summary>
        static readonly Matrix4x4 MirrorX = Matrix4x4.Scale(new Vector3(-1f, 1f, 1f));

        // A bone's side, from its bone group (detected, or set by the user) or worked out.
        const sbyte NotRead = 0, Left = 1, Right = 2, Neither = 3;

        SymmetryMap[] _maps;
        readonly MirrorImages[] _images = new MirrorImages[3];
        Vector3[] _drawn;
        Vector3 _grab;
        float _reach, _inverseReach, _slack, _easeFrom = 1f;
        bool _soft;
        FalloffType _falloff;
        readonly Matrix4x4[] _sceneMirror = new Matrix4x4[3];
        readonly int[] _clickSide = new int[3];
        int _clickLeg;

        MeshEditorSession _session;
        PressSkin _skin;
        int[] _weldedOwners, _firstSplit;

        /// <summary>One mesh of the edit, as one press reads it (index 0 alone with one mesh).</summary>
        sealed class MeshRead
        {
            /// <summary>Left and right bone weights by the mesh's own welded index; null with no left or no right bone group (legs then go by the rest-pose side).</summary>
            public List<float[]> Left, Right;
            public int WeldedOffset;
            /// <summary>Per bone index, the side its bone group was given (NotRead where it has none).</summary>
            public sbyte[] GroupSide;

            // The planes, read at the first mirror image this press asks of the mesh.
            public bool BonesRead;
            public Transform[] Bones;
            public int WithBind;                   // bones below this index have a bind pose in the mesh
            public Matrix4x4 EditToLocal;
            public Renderer Renderer;
            public Dictionary<Transform, int> IndexOf;
            public HumanoidBoneSideResolver Humanoid;
            public sbyte[] Side;                   // per bone index: NotRead, Left, Right or Neither
            public int[] Centre;                   // per bone index: its centre bone, -1 none (the edit frame's plane), -2 not yet worked out
            public Matrix4x4[] Plane;              // per centre bone index, its mirror in the Scene, where PlaneReady
            public bool[] PlaneReady;
            public Matrix4x4[] Mirrored;           // per bone index, W_c(b) S_b, where MirroredReady
            public bool[] MirroredReady;
        }

        MeshRead[] _meshes;
        readonly List<Matrix4x4> _bindposeScratch = new List<Matrix4x4>();

        /// <summary>
        /// Ready the limit for a press. Returns false when no mirror is live (nothing to limit), or in a test
        /// that turned the limit off (<see cref="OffForTests"/>). <paramref name="drawn"/> is the picture at the
        /// press, by welded vertex; <paramref name="skin"/> the meshes' skin as it was drawn, read at the press.
        /// </summary>
        internal bool Begin(MeshEditorSession session, EditableMeshData data, PressSkin skin, int grabWelded, Vector3 localHitPoint,
            Vector3 grabWorldPos, float reach, FalloffType falloff, float easeFrom, Vector3[] drawn, bool soft = false)
        {
            Release();
            if (OffForTests) return false;
            SymmetryMap[] maps = session.LiveMirrorMaps();
            if (maps[0] == null && maps[1] == null && maps[2] == null) return false;
            _maps = maps;
            _drawn = drawn;
            _grab = grabWorldPos;
            _reach = reach;
            _inverseReach = reach > 0f ? 1f / reach : 0f;
            _falloff = falloff;
            _easeFrom = easeFrom;
            _soft = soft;
            // Float rounding in W·drawn: a few parts in a million of the size of the numbers involved.
            _slack = 4e-6f * (grabWorldPos.magnitude + reach);
            _session = session;
            _skin = skin;
            for (int k = 0; k < 3; k++) _images[k] = maps[k] != null && maps[k].PerfectTwins ? session.MirrorImageLinksFor(k) : null;

            if (maps[0] != null) ReadMeshes(session, data);
            _clickLeg = LegOf(grabWelded);
            for (int k = 0; k < 3; k++)
            {
                _clickSide[k] = 0;
                if (maps[k] == null || (uint)grabWelded >= (uint)maps[k].SideLabels.Length) continue;
                int side = SideOf(maps[k], grabWelded);
                _clickSide[k] = side != 0 ? side : localHitPoint[k] < 0f ? -1 : 1;
            }

            // The edit frame's mirror as it lies in the Scene, per live axis: the plane where nothing better is known.
            Matrix4x4 edit = MirrorFidelity.LiveEditFrame(session.EditSet, data.LocalToWorld);
            Matrix4x4 editInverse = edit.inverse;
            for (int k = 0; k < 3; k++)
            {
                if (maps[k] == null) continue;
                Vector3 flip = Vector3.one;
                flip[k] = -1f;
                _sceneMirror[k] = edit * Matrix4x4.Scale(flip) * editInverse;
            }
            return true;
        }

        /// <summary>Let go of the press's arrays.</summary>
        internal void Release()
        {
            _maps = null;
            _standInReported = false;
            _images[0] = _images[1] = _images[2] = null;
            _drawn = null;
            _session = null;
            _skin = null;
            _meshes = null;
            _weldedOwners = _firstSplit = null;
        }

        /// <summary>The direct footprint: each point on the other leg, no harder than at its twin's mirror image.</summary>
        internal void LimitDirect(Footprint direct)
        {
            if (_maps == null) return;
            for (int i = 0; i < direct.Count; i++)
            {
                int w = direct.Welded[i];
                float weight = direct.Weight[i];
                for (int k = 0; k < 3; k++)
                {
                    SymmetryMap map = _maps[k];
                    if (map == null || (uint)w >= (uint)map.MirrorPairs.Length) continue;
                    int twin = map.MirrorPairs[w];
                    if (twin == w) continue;
                    if (twin < 0)
                    {
                        // Exact twins only (2026-11-29): a point with none is limited at where a mirrored pose would
                        // draw it: its own mirror image, placed through its image's anchor on the clicked side as the
                        // stroke places images, mirrored back across the anchor's center bone. Where the two sides are
                        // drawn as mirrors that is the point itself, so nothing changes, as for a twin.
                        if (!OnOtherLeg(map, k, w) || !StandInImage(k, w, out Vector3 at)) continue;
                        weight = LimitedAt(at, direct.DistanceWorld[i], weight);
                        continue;
                    }
                    if ((uint)twin >= (uint)_drawn.Length) continue;
                    if (!OnOtherLeg(map, k, w)) continue;
                    weight = Limited(k, twin, direct.DistanceWorld[i], weight);
                }
                direct.Weight[i] = weight;
            }
        }

        /// <summary>The anchor of <paramref name="w"/>'s mirror image across axis <paramref name="k"/>, or -1 (no link, or a self link).</summary>
        int AnchorOf(int k, int w)
        {
            MirrorImages images = _images[k];
            if (images == null || (uint)w >= (uint)images.LinkOf.Length) return -1;
            int link = images.LinkOf[w];
            return link >= 0 ? images.Anchors[link] : -1;
        }

        /// <summary>
        /// The mirror images just added to <paramref name="mirrored"/> (entries from <paramref name="from"/> on:
        /// receiver, distance, weight, the anchor as the source): an image drawn on the other leg (its anchor
        /// is there) is limited to the push at the mirror image of its receiver.
        /// </summary>
        internal void LimitImages(int axis, Footprint mirrored, int from)
        {
            if (_maps == null || (uint)axis >= 3u) return;
            SymmetryMap map = _maps[axis];
            if (map == null) return;
            for (int i = from; i < mirrored.Count; i++)
            {
                int receiver = mirrored.Welded[i], anchor = mirrored.Source[i];
                if ((uint)receiver >= (uint)_drawn.Length || (uint)anchor >= (uint)map.SideLabels.Length) continue;
                if (!OnOtherLeg(map, axis, anchor)) continue;
                mirrored.Weight[i] = Limited(axis, receiver, mirrored.DistanceWorld[i], mirrored.Weight[i]);
            }
        }

        /// <summary>
        /// The weight of a point reached at <paramref name="distance"/>, no more than the push at the mirror
        /// image of <paramref name="twin"/>; unchanged when that image is no farther from the brush.
        /// </summary>
        float Limited(int axis, int twin, float distance, float weight)
        {
            if (!(weight > 0f)) return weight;   // nothing to take away, so no image to place
            Vector3 image = axis == 0 ? ImageAcrossX(twin, _drawn[twin]) : _sceneMirror[axis].MultiplyPoint3x4(_drawn[twin]);
            return LimitedAt(image, distance, weight);
        }

        /// <summary>
        /// Point <paramref name="w"/> without a twin (exact twins only, 2026-11-29): where a mirrored pose would draw it.
        /// Its mirror image is placed through its image's anchor on the clicked side, as ImagePlacement places it
        /// (picture[anchor] + frame(anchor) · (reflect(bind w) − bind[anchor])), then mirrored back as a twin's image is,
        /// across the anchor's center bone. False when it has no anchor across the plane (a self link): left alone.
        /// </summary>
        bool StandInImage(int axis, int w, out Vector3 at)
        {
            at = default;
            int a = AnchorOf(axis, w);
            if (a < 0 || a == w || (uint)a >= (uint)_drawn.Length || _session?.EditData == null) return false;
            EditableMeshData data = _session.EditData;
            Vector3[] bind = data.WeldedPositions;
            if ((uint)w >= (uint)bind.Length || (uint)a >= (uint)bind.Length) return false;
            Vector3 offset = bind[w];
            offset[axis] = -offset[axis];
            offset -= bind[a];
            int split = data.Weld.WeldedToOriginal[a][0];
            Matrix4x4 frame;
            if (_skin == null || !_skin.TryEditToWorld(split, out frame, out _))
                frame = _session.UsableEditToWorldOfSplit(split, ref _standInReported, "Mirror image");
            Vector3 placed = _drawn[a] + frame.MultiplyVector(offset);
            at = axis == 0 ? ImageAcrossX(a, placed) : _sceneMirror[axis].MultiplyPoint3x4(placed);
            return true;
        }

        bool _standInReported;

        /// <summary>The weight of a point reached at <paramref name="distance"/>, no more than the push at <paramref name="image"/>.</summary>
        float LimitedAt(Vector3 image, float distance, float weight)
        {
            if (!(weight > 0f)) return weight;
            float atImage = Vector3.Distance(image, _grab) - _slack;
            if (atImage <= distance) return weight;
            float limit = Footprint.WeightAt(atImage, _reach, _inverseReach, _falloff, _easeFrom, _soft, out float f) ? f : 0f;
            return limit < weight ? limit : weight;
        }

        bool OnOtherLeg(SymmetryMap map, int axis, int point)
        {
            int leg = axis == 0 ? LegOf(point) : 0;
            return axis == 0 && leg != 0 && _clickLeg != 0
                ? leg != _clickLeg
                : SideOf(map, point) == -_clickSide[axis];
        }

        static int SideOf(SymmetryMap map, int w)
        {
            if ((uint)w >= (uint)map.SideLabels.Length) return 0;
            VertexSide side = map.SideLabels[w];
            return side == VertexSide.Negative ? -1 : side == VertexSide.Positive ? 1 : 0;
        }

        // ── The meshes: legs, by the bones a point follows ──

        void ReadMeshes(MeshEditorSession session, EditableMeshData data)
        {
            _firstSplit = data.WeldedFirstSplit;
            if (data.WeldedOwners != null && data.OwnerWeldedOffsets != null && session.EditSet != null)
            {
                // Several meshes in one aggregate (or one, gathered): each mesh's own bone groups, by its own welded index.
                int owners = data.OwnerWeldedOffsets.Length - 1;
                _meshes = new MeshRead[owners];
                for (int o = 0; o < owners; o++)
                {
                    _meshes[o] = new MeshRead { WeldedOffset = data.OwnerWeldedOffsets[o] };
                    if (o < session.EditSet.Owners.Count) Collect(session.EditSet.Owners[o]?.Groups, _meshes[o]);
                }
                _weldedOwners = data.WeldedOwners;
                return;
            }
            _meshes = new[] { new MeshRead() };
            Collect(session.VertexGroups, _meshes[0]);
        }

        static void Collect(VertexGroupCollection groups, MeshRead mesh)
        {
            if (groups == null) return;
            var l = new List<float[]>();
            var r = new List<float[]>();
            int bones = 0;
            foreach (VertexGroup g in groups.Groups)
                if (g != null && g.Type == VertexGroupType.Bone && g.BoneIndex >= bones) bones = g.BoneIndex + 1;
            var groupSide = new sbyte[bones];
            foreach (VertexGroup g in groups.Groups)
            {
                if (g == null || g.Type != VertexGroupType.Bone) continue;
                sbyte side = g.DetectedSide == BoneSide.Left ? Left : g.DetectedSide == BoneSide.Right ? Right : Neither;
                if (g.BoneIndex >= 0) groupSide[g.BoneIndex] = side;
                if (g.Weights == null) continue;
                if (side == Left) l.Add(g.Weights);
                else if (side == Right) r.Add(g.Weights);
            }
            mesh.GroupSide = groupSide;
            if (l.Count == 0 || r.Count == 0) return;
            mesh.Left = l;
            mesh.Right = r;
        }

        MeshRead MeshOf(int w, out int owner)
        {
            owner = 0;
            if (_meshes == null) return null;
            if (_weldedOwners != null)
            {
                if ((uint)w >= (uint)_weldedOwners.Length) return null;
                owner = _weldedOwners[w];
            }
            return (uint)owner < (uint)_meshes.Length ? _meshes[owner] : null;
        }

        /// <summary>
        /// -1 the left leg, 1 the right, 0 neither (or not known): a left or right weight of a half or more. Read
        /// from the skin the picture was drawn with where the mesh is posed (four influences, each bone's side by its
        /// group), else from the bone groups themselves: the same weights, the first in four reads.
        /// </summary>
        int LegOf(int w)
        {
            MeshRead mesh = MeshOf(w, out _);
            if (mesh == null || mesh.Left == null) return 0;
            float l = 0f, r = 0f;
            if (_skin != null && _firstSplit != null && (uint)w < (uint)_firstSplit.Length
                && _skin.TrySkinOf(_firstSplit[w], out BoneWeight bw, out _))
            {
                sbyte[] sides = mesh.GroupSide;
                void Share(int bone, float weight)
                {
                    if (!(weight > 0f) || (uint)bone >= (uint)sides.Length) return;
                    if (sides[bone] == Left) l += weight;
                    else if (sides[bone] == Right) r += weight;
                }
                Share(bw.boneIndex0, bw.weight0);
                Share(bw.boneIndex1, bw.weight1);
                Share(bw.boneIndex2, bw.weight2);
                Share(bw.boneIndex3, bw.weight3);
            }
            else
            {
                int local = w - mesh.WeldedOffset;
                foreach (float[] a in mesh.Left) if ((uint)local < (uint)a.Length) l += a[local];
                foreach (float[] a in mesh.Right) if ((uint)local < (uint)a.Length) r += a[local];
            }
            return l >= 0.5f && l > r ? -1 : r >= 0.5f && r > l ? 1 : 0;
        }

        // ── The mirror image across X, through the centre bones the twin hangs from (2.0.85) ──
        //
        // For a twin drawn by bones b with weights a_b, its skin frame is A = SUM a_b S_b. If the pose were
        // mirrored as Symmetry ▸ Pose mirrors it, each left or right bone would take the mirror of its partner
        // across the plane of the centre bone c(b) the pair hangs from, and a centre bone stays as it is, which
        // is its own mirror across its own plane. So the point would be drawn at M p, M = SUM a_b W_c(b) S_b, p
        // the twin's place in mesh space (a preview included: p = A^-1 drawn). Where every share has the same
        // centre bone (one bone, or a thigh and the hips), M = W_c A and the image is W_c drawn: one product.

        Vector3 ImageAcrossX(int twin, Vector3 drawn)
        {
            MeshRead mesh = MeshOf(twin, out int owner);
            // With no left and right bone groups no bone is known to be a centre bone: the edit frame's plane.
            if (mesh == null || mesh.Left == null || _skin == null || _firstSplit == null || (uint)twin >= (uint)_firstSplit.Length
                || !_skin.TrySkinOf(_firstSplit[twin], out BoneWeight bw, out Matrix4x4[] frames))
                return _sceneMirror[0].MultiplyPoint3x4(drawn);
            if (!mesh.BonesRead) ReadBones(owner, mesh, frames.Length);
            if (mesh.Bones == null) return _sceneMirror[0].MultiplyPoint3x4(drawn);

            int common = -3;
            bool mixed = false;
            void Share(int bone, float weight)
            {
                if (!(weight > 0f)) return;
                int c = CentreOf(mesh, bone);
                if (common == -3) common = c;
                else if (c != common) mixed = true;
            }
            Share(bw.boneIndex0, bw.weight0);
            Share(bw.boneIndex1, bw.weight1);
            Share(bw.boneIndex2, bw.weight2);
            Share(bw.boneIndex3, bw.weight3);
            if (common == -3) return _sceneMirror[0].MultiplyPoint3x4(drawn);   // no weight at all
            if (!mixed) return PlaneOf(mesh, frames, common).MultiplyPoint3x4(drawn);

            // Split between centre bones: M A^-1 drawn, each bone's frame mirrored across its own centre bone's plane.
            if (!PressSkin.TrySolveAffine(PressSkin.Blend(bw, frames), drawn, out Vector3 inMesh))
                return PlaneOf(mesh, frames, common).MultiplyPoint3x4(drawn);
            ReadyMirrored(mesh, frames, bw.boneIndex0, bw.weight0);
            ReadyMirrored(mesh, frames, bw.boneIndex1, bw.weight1);
            ReadyMirrored(mesh, frames, bw.boneIndex2, bw.weight2);
            ReadyMirrored(mesh, frames, bw.boneIndex3, bw.weight3);
            return PressSkin.Blend(bw, mesh.Mirrored).MultiplyPoint3x4(inMesh);
        }

        /// <summary>
        /// W_c(b) S_b for bone <paramref name="bone"/>, worked out once per press. An influence with no weight is left
        /// as it is: the blend multiplies it by zero.
        /// </summary>
        void ReadyMirrored(MeshRead mesh, Matrix4x4[] frames, int bone, float weight)
        {
            if (!(weight > 0f) || (uint)bone >= (uint)mesh.MirroredReady.Length || mesh.MirroredReady[bone]) return;
            mesh.Mirrored[bone] = PlaneOf(mesh, frames, CentreOf(mesh, bone)) * frames[bone];
            mesh.MirroredReady[bone] = true;
        }

        /// <summary>The mesh's bones and their bind poses, for the centre walk; its edit-to-local, for the planes.</summary>
        void ReadBones(int owner, MeshRead mesh, int frameCount)
        {
            mesh.BonesRead = true;
            MeshEditSet set = _session.EditSet;
            Renderer renderer;
            Matrix4x4 editToLocal = Matrix4x4.identity;
            if (set == null || set.Owners.Count < 2)
            {
                renderer = _session.ActiveRenderer;
                mesh.Humanoid = _session.HumanoidBoneSides;
            }
            else
            {
                if ((uint)owner >= (uint)set.Owners.Count) return;
                MeshEditOwner o = set.Owners[owner];
                renderer = o.Renderer;
                editToLocal = o.EditToLocal;
            }
            if (!(renderer is SkinnedMeshRenderer smr) || smr.sharedMesh == null) return;

            Transform[] bones = smr.bones;
            _bindposeScratch.Clear();
            smr.sharedMesh.GetBindposes(_bindposeScratch);
            int withBind = Mathf.Min(Mathf.Min(bones != null ? bones.Length : 0, _bindposeScratch.Count), frameCount);
            _bindposeScratch.Clear();

            mesh.Bones = bones;
            mesh.WithBind = withBind;
            mesh.EditToLocal = editToLocal;
            mesh.Renderer = renderer;
            mesh.IndexOf = new Dictionary<Transform, int>(withBind);
            for (int i = 0; i < withBind; i++)
                if (bones[i] != null && !mesh.IndexOf.ContainsKey(bones[i])) mesh.IndexOf.Add(bones[i], i);
            mesh.Side = new sbyte[frameCount];
            mesh.Centre = new int[frameCount];
            for (int i = 0; i < frameCount; i++) mesh.Centre[i] = -2;
            mesh.Plane = new Matrix4x4[frameCount];
            mesh.PlaneReady = new bool[frameCount];
            mesh.Mirrored = new Matrix4x4[frameCount];
            mesh.MirroredReady = new bool[frameCount];
        }

        /// <summary>The centre bone <paramref name="bone"/>'s share mirrors across: itself, or its nearest ancestor that is neither left nor right, with a bind pose in this mesh; -1 for none.</summary>
        int CentreOf(MeshRead mesh, int bone)
        {
            if ((uint)bone >= (uint)mesh.Centre.Length) return -1;
            int c = mesh.Centre[bone];
            if (c != -2) return c;
            c = -1;
            if (bone < mesh.WithBind && mesh.Bones[bone] != null)
            {
                if (!IsSided(mesh, bone)) c = bone;
                else
                    for (Transform p = mesh.Bones[bone].parent; p != null; p = p.parent)
                        if (mesh.IndexOf.TryGetValue(p, out int j) && !IsSided(mesh, j)) { c = j; break; }
            }
            mesh.Centre[bone] = c;
            return c;
        }

        /// <summary>
        /// A left or right bone: by its bone group's side where it has one (detected, or set by the user), else
        /// by the humanoid avatar, else by the L/R name rules (a bone with no weight in this mesh, such as a
        /// shoulder between the chest and the upper arm).
        /// </summary>
        bool IsSided(MeshRead mesh, int bone)
        {
            sbyte s = mesh.Side[bone];
            if (s == NotRead)
            {
                s = mesh.GroupSide != null && bone < mesh.GroupSide.Length ? mesh.GroupSide[bone] : NotRead;
                if (s == NotRead)
                {
                    Transform t = mesh.Bones[bone];
                    if (mesh.Humanoid == null && mesh.Renderer != null) mesh.Humanoid = HumanoidBoneSideResolver.Build(mesh.Renderer);
                    BoneSide side = mesh.Humanoid != null ? mesh.Humanoid.GetSide(t) : BoneSide.Unknown;
                    if (side == BoneSide.Unknown) side = VertexGroupCollection.ClassifySideByName(t.name);
                    s = side == BoneSide.Left ? Left : side == BoneSide.Right ? Right : Neither;
                }
                mesh.Side[bone] = s;
            }
            return s == Left || s == Right;
        }

        /// <summary>The mirror in the Scene across centre bone <paramref name="centre"/>'s plane: <c>S R S^-1</c>, S where the bone draws edit space now; the edit frame's for none.</summary>
        Matrix4x4 PlaneOf(MeshRead mesh, Matrix4x4[] frames, int centre)
        {
            if (centre < 0 || centre >= mesh.PlaneReady.Length) return _sceneMirror[0];
            if (!mesh.PlaneReady[centre])
            {
                Matrix4x4 frame = frames[centre] * mesh.EditToLocal;
                // A centre bone scaled to zero has no plane: the edit frame's.
                mesh.Plane[centre] = SkinFrameGuard.IsInvertible(frame) ? frame * MirrorX * frame.inverse : _sceneMirror[0];
                mesh.PlaneReady[centre] = true;
            }
            return mesh.Plane[centre];
        }
    }
}
