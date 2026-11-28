using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using BaviGeometry.Common;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// WHAT THE POSE ITEMS MAY MOVE (Symmetry ▸ Pose, 2.0.84): the skinned meshes of an avatar, the
    /// bones they are skinned to, which of those bones are left and right partners, and the centre bone
    /// each pair hangs from. Read once per item, from the scene as it is; nothing here changes a bone.
    ///
    /// | What | Rule |
    /// |---|---|
    /// | Meshes | Every skinned mesh of the edit, then every other skinned mesh under the same avatar root (the topmost ancestor with an Animator; with none, the nearest ancestor that holds the mesh and all its bones, so other avatars under a shared grouping object are not posed), so the body follows when the outfit is edited |
    /// | Bones | Every bone any of those meshes is skinned to |
    /// | Bind matrix | A bone's bind pose from a mesh that is skinned to it. A PAIR takes both from ONE mesh skinned to both, so both are in the same mesh space; an edited mesh first |
    /// | Pairs | A humanoid avatar's LeftX and RightX bones; every other bone by the L/R name rules (<see cref="LRDetectionSettings"/>), its partner searched in its own armature: the first ancestor whose bones include the partner's name, the partner at the same depth below it first (so a body Thigh.L pairs with the body's Thigh.R, an outfit's with the outfit's) |
    /// | Centre bone | The nearest common ancestor of the pair with a bind pose, in the pair's mesh first, then in another mesh of the avatar; else the pair's mesh's own place (said in the Console) |
    ///
    /// Why no FBX and no bone axes: outfits come with their own armature, armatures can be unpacked
    /// with no FBX behind them, and a right bone may be rolled half a turn against the left one. The
    /// meshes' own bind poses say where every bone was when the mesh was skinned, which is all the
    /// mirror needs (<see cref="PoseSymmetry"/>).
    /// </summary>
    internal sealed class PoseRig
    {
        /// <summary>One left bone and its right partner, with the mesh and centre their mirror is measured in.</summary>
        internal sealed class Pair
        {
            public Transform Left, Right;
            /// <summary>The mesh skinned to both: both bind matrices are in its space.</summary>
            public SkinnedMeshRenderer Mesh;
            public Matrix4x4 LeftBind, RightBind;
            /// <summary>The centre bone the mirror plane goes through, or null (<see cref="CentreFallback"/>).</summary>
            public Transform Centre;
            public Matrix4x4 CentreBind;
            /// <summary>No ancestor of the pair has a bind pose: the plane goes through <see cref="Mesh"/>'s own place.</summary>
            public bool CentreFallback;
            /// <summary>The humanoid bone the left one is, when the pair came from the Avatar.</summary>
            public HumanBodyBones? HumanLeft;

            /// <summary>Where the centre draws the mesh now: the skin frame of the centre bone, or the mesh's transform.</summary>
            public Matrix4x4 CentreFrame()
                => Centre != null ? Centre.localToWorldMatrix * CentreBind : Mesh.transform.localToWorldMatrix;
        }

        readonly List<SkinnedMeshRenderer> _renderers = new List<SkinnedMeshRenderer>();
        readonly Dictionary<SkinnedMeshRenderer, Dictionary<Transform, Matrix4x4>> _binds = new Dictionary<SkinnedMeshRenderer, Dictionary<Transform, Matrix4x4>>();
        readonly List<Transform> _bones = new List<Transform>();
        readonly HashSet<Transform> _boneSet = new HashSet<Transform>();
        readonly Dictionary<Transform, BoneSide> _sides = new Dictionary<Transform, BoneSide>();
        readonly Dictionary<Transform, HumanBodyBones> _human = new Dictionary<Transform, HumanBodyBones>();

        /// <summary>The meshes: the edited ones first (<see cref="EditedCount"/>), then the others under the same avatar roots.</summary>
        internal IReadOnlyList<SkinnedMeshRenderer> Renderers => _renderers;
        internal int EditedCount { get; private set; }
        /// <summary>The avatar roots searched for other meshes.</summary>
        internal readonly List<Transform> Roots = new List<Transform>();
        /// <summary>Every bone of every mesh, each once, in the order the meshes list them.</summary>
        internal IReadOnlyList<Transform> Bones => _bones;
        internal readonly List<Pair> Pairs = new List<Pair>();
        /// <summary>Bones with no side: on the centre line (hips, spine, head) or named for neither side. Never moved.</summary>
        internal readonly List<Transform> CentreBones = new List<Transform>();
        /// <summary>Bones named for one side whose partner was not found. Never moved.</summary>
        internal readonly List<Transform> Unpaired = new List<Transform>();
        /// <summary>Partners that no one mesh is skinned to both of, so no mirror can be measured for them. Never moved.</summary>
        internal readonly List<(Transform left, Transform right)> NoSharedMesh = new List<(Transform, Transform)>();

        internal int OtherRenderers => _renderers.Count - EditedCount;
        internal bool Contains(Transform bone) => bone != null && _boneSet.Contains(bone);
        internal bool IsEdited(SkinnedMeshRenderer renderer) => _renderers.IndexOf(renderer) is int i && i >= 0 && i < EditedCount;
        internal BoneSide SideOf(Transform bone) => bone != null && _sides.TryGetValue(bone, out BoneSide s) ? s : BoneSide.Unknown;
        internal bool TryHuman(Transform bone, out HumanBodyBones human) => _human.TryGetValue(bone, out human);

        /// <summary>True for a bone of a pair the mirror can be measured for.</summary>
        internal bool IsPaired(Transform bone)
        {
            foreach (Pair pair in Pairs) if (pair.Left == bone || pair.Right == bone) return true;
            return false;
        }

        /// <summary>The bind pose <paramref name="renderer"/> has for <paramref name="bone"/>.</summary>
        internal bool TryBind(SkinnedMeshRenderer renderer, Transform bone, out Matrix4x4 bind)
        {
            bind = default;
            return renderer != null && bone != null && _binds.TryGetValue(renderer, out var binds) && binds.TryGetValue(bone, out bind);
        }

        /// <summary>A mesh skinned to <paramref name="a"/> (and to <paramref name="b"/> when given): an edited one first, else any.</summary>
        internal SkinnedMeshRenderer MeshWith(Transform a, Transform b = null)
        {
            foreach (SkinnedMeshRenderer r in _renderers)
                if (TryBind(r, a, out _) && (b == null || TryBind(r, b, out _))) return r;
            return null;
        }

        // ── Gathering ──

        /// <summary>The rig of the avatars the <paramref name="edited"/> meshes belong to.</summary>
        internal static PoseRig Build(IReadOnlyList<SkinnedMeshRenderer> edited)
        {
            var rig = new PoseRig();
            foreach (SkinnedMeshRenderer smr in edited)
                if (smr != null && !rig._renderers.Contains(smr)) rig._renderers.Add(smr);
            rig.EditedCount = rig._renderers.Count;

            var humanoids = new List<Animator>();
            foreach (SkinnedMeshRenderer smr in edited)
            {
                if (smr == null) continue;
                Transform root = AvatarRoot(smr, out Animator animator);
                if (!rig.Roots.Contains(root)) rig.Roots.Add(root);
                if (animator != null && animator.avatar != null && animator.avatar.isHuman && !humanoids.Contains(animator)) humanoids.Add(animator);
            }
            foreach (Transform root in rig.Roots)
                foreach (SkinnedMeshRenderer other in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    if (!rig._renderers.Contains(other)) rig._renderers.Add(other);

            foreach (SkinnedMeshRenderer smr in rig._renderers) rig.ReadBinds(smr);
            foreach (Animator animator in humanoids) rig.PairHumanoid(animator);
            rig.PairByName();
            rig.Classify();
            return rig;
        }

        /// <summary>
        /// The topmost ancestor (or the renderer's own object) with an Animator. With none, the nearest ancestor
        /// that holds both the renderer and every bone it is skinned to, not the top of the hierarchy: avatars
        /// with no Animator often sit together under one grouping object, and the others must not be posed.
        /// </summary>
        internal static Transform AvatarRoot(SkinnedMeshRenderer smr, out Animator animator) => BoneAvatarRoot.Of(smr, out animator);

        void ReadBinds(SkinnedMeshRenderer smr)
        {
            Mesh mesh = smr.sharedMesh;
            Transform[] bones = smr.bones;
            Matrix4x4[] bindposes = mesh != null ? mesh.bindposes : null;
            var binds = new Dictionary<Transform, Matrix4x4>();
            _binds[smr] = binds;
            if (bones == null || bindposes == null) return;
            int usable = Mathf.Min(bones.Length, bindposes.Length);
            for (int i = 0; i < usable; i++)
            {
                Transform bone = bones[i];
                if (bone == null || binds.ContainsKey(bone)) continue;
                binds[bone] = bindposes[i];
                if (_boneSet.Add(bone)) _bones.Add(bone);
            }
        }

        // ── Pairing ──

        readonly HashSet<Transform> _paired = new HashSet<Transform>();

        void PairHumanoid(Animator animator)
        {
            for (int i = 0; i < (int)HumanBodyBones.LastBone; i++)
            {
                var human = (HumanBodyBones)i;
                Transform bone = BoneOf(animator, human);
                if (bone == null || !_boneSet.Contains(bone) || _human.ContainsKey(bone)) continue;
                string name = human.ToString();
                _human[bone] = human;
                _sides[bone] = name.StartsWith("Left", StringComparison.Ordinal) ? BoneSide.Left
                             : name.StartsWith("Right", StringComparison.Ordinal) ? BoneSide.Right : BoneSide.Center;
            }
            for (int i = 0; i < (int)HumanBodyBones.LastBone; i++)
            {
                var human = (HumanBodyBones)i;
                string name = human.ToString();
                if (!name.StartsWith("Left", StringComparison.Ordinal)) continue;
                if (!Enum.TryParse("Right" + name.Substring(4), out HumanBodyBones partner)) continue;
                Transform a = BoneOf(animator, human), b = BoneOf(animator, partner);
                if (a == null || b == null || a == b || !_boneSet.Contains(a) || !_boneSet.Contains(b)) continue;
                if (_paired.Contains(a) || _paired.Contains(b)) continue;
                AddPair(a, b, human);
            }
        }

        static Transform BoneOf(Animator animator, HumanBodyBones human)
        {
            try { return animator.GetBoneTransform(human); }
            catch { return null; }
        }

        void PairByName()
        {
            LRDetectionSettings rules = LRDetectionSettings.Default;
            StringComparer comparer = rules.CaseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var rightByName = new Dictionary<string, List<Transform>>(comparer);
            foreach (Transform bone in _bones)
            {
                if (_human.ContainsKey(bone)) continue;
                BoneSide side = VertexGroupCollection.ClassifySideByName(bone.name);
                _sides[bone] = side;
                if (side != BoneSide.Right) continue;
                if (!rightByName.TryGetValue(bone.name, out List<Transform> list)) rightByName[bone.name] = list = new List<Transform>();
                list.Add(bone);
            }
            foreach (Transform a in _bones)
            {
                if (_human.ContainsKey(a) || _paired.Contains(a) || SideOf(a) != BoneSide.Left) continue;
                string partnerName = rules.FindCounterpartName(a.name);
                if (partnerName == null || !rightByName.TryGetValue(partnerName, out List<Transform> candidates)) continue;
                Transform b = PartnerInArmature(a, candidates);
                if (b != null) AddPair(a, b, null);
            }
        }

        /// <summary>
        /// The candidate in <paramref name="a"/>'s own armature: walking up from its parent, the first
        /// ancestor whose subtree holds a candidate; among several, the one as deep below that ancestor
        /// as <paramref name="a"/>, then one a mesh is skinned to with <paramref name="a"/>.
        /// </summary>
        Transform PartnerInArmature(Transform a, List<Transform> candidates)
        {
            for (Transform p = a.parent; p != null; p = p.parent)
            {
                Transform best = null;
                int bestScore = -1;
                int depthA = DepthBelow(a, p);
                foreach (Transform c in candidates)
                {
                    if (c == a || c == p || _paired.Contains(c) || !c.IsChildOf(p)) continue;
                    int score = (DepthBelow(c, p) == depthA ? 2 : 0) + (MeshWith(a, c) != null ? 1 : 0);
                    if (score > bestScore) { best = c; bestScore = score; }
                }
                if (best != null) return best;
            }
            return null;
        }

        static int DepthBelow(Transform t, Transform ancestor)
        {
            int depth = 0;
            for (Transform p = t; p != null && p != ancestor; p = p.parent) depth++;
            return depth;
        }

        internal static int Depth(Transform t)
        {
            int depth = 0;
            for (Transform p = t.parent; p != null; p = p.parent) depth++;
            return depth;
        }

        void AddPair(Transform a, Transform b, HumanBodyBones? human)
        {
            _paired.Add(a);
            _paired.Add(b);
            SkinnedMeshRenderer mesh = MeshWith(a, b);
            if (mesh == null) { NoSharedMesh.Add((a, b)); return; }
            TryBind(mesh, a, out Matrix4x4 leftBind);
            TryBind(mesh, b, out Matrix4x4 rightBind);
            var pair = new Pair { Left = a, Right = b, Mesh = mesh, LeftBind = leftBind, RightBind = rightBind, HumanLeft = human };
            FindCentre(pair);
            Pairs.Add(pair);
        }

        /// <summary>
        /// The nearest common ancestor of the pair with a bind pose: in the pair's mesh first, then in
        /// the other meshes (an outfit's bones parented under the body's: the body's hips). The plane
        /// must go through the centre the legs hang from, not the scene origin, so a leaning or turned
        /// hips still mirrors right.
        /// </summary>
        void FindCentre(Pair pair)
        {
            Transform common = pair.Left.parent;
            while (common != null && !pair.Right.IsChildOf(common)) common = common.parent;
            for (Transform q = common; q != null; q = q.parent)
            {
                if (TryBind(pair.Mesh, q, out Matrix4x4 bind)) { pair.Centre = q; pair.CentreBind = bind; return; }
                foreach (SkinnedMeshRenderer other in _renderers)
                    if (other != pair.Mesh && TryBind(other, q, out bind)) { pair.Centre = q; pair.CentreBind = bind; return; }
            }
            pair.CentreFallback = true;
        }

        void Classify()
        {
            foreach ((Transform left, Transform right) in NoSharedMesh) { _paired.Add(left); _paired.Add(right); }
            foreach (Transform bone in _bones)
            {
                BoneSide side = SideOf(bone);
                if (side == BoneSide.Left || side == BoneSide.Right)
                {
                    if (!_paired.Contains(bone)) Unpaired.Add(bone);
                }
                else CentreBones.Add(bone);
            }
        }

        // ── The legs ──

        static readonly Regex ThighName = new Regex("upper.?leg|up.?leg|thigh", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// The pairs whose left bone is a thigh: a humanoid's LeftUpperLeg, else a bone named UpperLeg,
        /// UpLeg or Thigh. A thigh under another thigh of the same side (a twist bone, an outfit's thigh
        /// parented under the body's) is not a leg of its own: it goes with the leg above it.
        /// </summary>
        internal List<Pair> LegPairs()
        {
            var thighs = new List<Pair>();
            foreach (Pair pair in Pairs)
                if (pair.HumanLeft.HasValue ? pair.HumanLeft.Value == HumanBodyBones.LeftUpperLeg : ThighName.IsMatch(pair.Left.name))
                    thighs.Add(pair);
            var legs = new List<Pair>();
            foreach (Pair pair in thighs)
            {
                bool under = false;
                foreach (Pair other in thighs)
                    if (other != pair && pair.Left.IsChildOf(other.Left)) { under = true; break; }
                if (!under) legs.Add(pair);
            }
            return legs;
        }
    }
}
