using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// Left and right bone pairs of one avatar, built once and read per mesh (the Mesh Editor's mirrored weight paint).
    ///
    /// | Part | How |
    /// |---|---|
    /// | Avatar root | The topmost ancestor with an Animator; with none, the nearest ancestor holding the mesh and all its bones |
    /// | Places | Each bone where a mesh was bound to it (its bind pose), in the root's space; the scene place only for bones no mesh lists. The scene may hold bones posed unevenly (Sio's twin tails) |
    /// | Armatures | Each child of the root is paired by itself: the avatar's own armature and each outfit's |
    /// | Outfits | An outfit has no humanoid rig. Its bone whose name holds the avatar's Hips name (the nearest one) stands for the Hips, the extra text is removed from every name below it (as VRCFury does), and children are matched by name. A tied bone takes its avatar bone's humanoid name, and two tied bones whose avatar bones are a pair are a pair. Modular Avatar's Merge Armature ties the same bones on all 14 outfits measured |
    /// | Rule | <see cref="BonePairRule"/>, in the <see cref="BonePairMode"/> of <see cref="BonePairSettings"/> |
    /// </summary>
    public sealed class BonePairs
    {
        readonly Dictionary<Transform, Transform> _partner = new Dictionary<Transform, Transform>();
        readonly Dictionary<Transform, BoneSide> _side = new Dictionary<Transform, BoneSide>();
        readonly Dictionary<Transform, BonePairStep> _step = new Dictionary<Transform, BonePairStep>();

        public Transform Root { get; private set; }
        public BonePairMode Mode { get; private set; }

        /// <summary>The bone across from <paramref name="bone"/>, or null (no partner, or on the center line).</summary>
        public Transform Partner(Transform bone) => bone != null && _partner.TryGetValue(bone, out var p) ? p : null;

        /// <summary>The bone's side by its place; Unknown for a bone this avatar does not hold.</summary>
        public BoneSide Side(Transform bone) => bone != null && _side.TryGetValue(bone, out var s) ? s : BoneSide.Unknown;

        /// <summary>Which step paired the bone.</summary>
        public BonePairStep Step(Transform bone) => bone != null && _step.TryGetValue(bone, out var s) ? s : BonePairStep.None;

        public bool Holds(Transform bone) => bone != null && _side.ContainsKey(bone);

        static readonly Dictionary<Transform, BonePairs> Cache = new Dictionary<Transform, BonePairs>();

        /// <summary>
        /// Pairs for the avatar <paramref name="smr"/> belongs to, in the mode set in the preferences; built once per avatar
        /// until <see cref="ForgetAll"/> (a Mesh Editor session starting, a Join, the rules or the mode changing).
        /// </summary>
        public static BonePairs Cached(SkinnedMeshRenderer smr)
        {
            if (smr == null) return null;
            Transform root = BoneAvatarRoot.Of(smr, out _);
            BonePairMode mode = BonePairSettings.Mode;
            if (root != null && Cache.TryGetValue(root, out var known) && known.Mode == mode && known.Holds(smr.bones)) return known;
            var built = For(smr, null, mode);
            if (root != null) Cache[root] = built;
            return built;
        }

        /// <summary>Forget every cached avatar's pairs; the next <see cref="Cached"/> builds them again.</summary>
        public static void ForgetAll() => Cache.Clear();

        bool Holds(Transform[] bones)
        {
            if (bones == null) return true;
            foreach (var b in bones) if (b != null && b.IsChildOf(Root) && !_side.ContainsKey(b)) return false;
            return true;
        }

        /// <summary>Pairs for the avatar <paramref name="smr"/> belongs to, in the mode set in the preferences (not cached).</summary>
        public static BonePairs For(SkinnedMeshRenderer smr) => For(smr, null, BonePairSettings.Mode);

        /// <summary>
        /// Pairs for the avatar <paramref name="smr"/> belongs to. <paramref name="first"/>: renderers whose bind pose
        /// places a bone before any other's (the meshes being edited).
        /// </summary>
        public static BonePairs For(SkinnedMeshRenderer smr, IList<SkinnedMeshRenderer> first, BonePairMode mode)
        {
            var pairs = new BonePairs { Mode = mode };
            if (smr == null) return pairs;
            Transform root = BoneAvatarRoot.Of(smr, out Animator animator);
            pairs.Root = root;
            pairs.Build(root, animator, first, mode);
            return pairs;
        }

        void Build(Transform root, Animator animator, IList<SkinnedMeshRenderer> first, BonePairMode mode)
        {
            // Renderers: the edited ones first, then every other under the root.
            var renderers = new List<SkinnedMeshRenderer>();
            if (first != null) foreach (var r in first) if (r != null && r.transform.IsChildOf(root) && !renderers.Contains(r)) renderers.Add(r);
            foreach (var r in root.GetComponentsInChildren<SkinnedMeshRenderer>(true)) if (!renderers.Contains(r)) renderers.Add(r);

            var bind = new Dictionary<Transform, Matrix4x4>();   // each bone's bind pose in the root's space
            var weighted = new HashSet<Transform>();
            var bones = new HashSet<Transform>();
            Matrix4x4 toRoot = root.worldToLocalMatrix;
            foreach (var r in renderers)
            {
                Transform[] rb = r.bones;
                Mesh mesh = r.sharedMesh;
                if (rb == null) continue;
                Matrix4x4[] binds = mesh != null ? mesh.bindposes : null;
                Matrix4x4 meshToRoot = toRoot * r.transform.localToWorldMatrix;
                for (int i = 0; i < rb.Length; i++)
                {
                    Transform b = rb[i];
                    if (b == null || !b.IsChildOf(root)) continue;
                    bones.Add(b);
                    if (binds != null && i < binds.Length && !bind.ContainsKey(b))
                        bind[b] = meshToRoot * binds[i].inverse;
                }
                if (mesh == null) continue;
                var weights = mesh.GetAllBoneWeights();
                var seen = new bool[rb.Length];
                for (int i = 0; i < weights.Length; i++)
                {
                    int bi = weights[i].boneIndex;
                    if (weights[i].weight > 0f && bi < seen.Length && !seen[bi]) { seen[bi] = true; if (rb[bi] != null) weighted.Add(rb[bi]); }
                }
            }

            // Humanoid bones, and every ancestor up to the root, so each armature is whole.
            var humanOf = new Dictionary<Transform, string>();
            Transform hips = null;
            if (animator != null && animator.avatar != null && animator.avatar.isHuman)
            {
                for (int i = 0; i < (int)HumanBodyBones.LastBone; i++)
                {
                    Transform t;
                    try { t = animator.GetBoneTransform((HumanBodyBones)i); } catch { t = null; }
                    if (t == null || !t.IsChildOf(root) || humanOf.ContainsKey(t)) continue;
                    humanOf[t] = ((HumanBodyBones)i).ToString();
                    bones.Add(t);
                }
                hips = animator.GetBoneTransform(HumanBodyBones.Hips);
            }
            foreach (var b in new List<Transform>(bones))
                for (Transform p = b.parent; p != null && p != root; p = p.parent) bones.Add(p);

            float lo = float.MaxValue, hi = float.MinValue;
            // A bone no mesh lists sits where the scene has it relative to its nearest bound ancestor, so one posed
            // bone in the scene does not move it (the scene may hold the avatar posed); with none bound, the scene place.
            var place = new Dictionary<Transform, Vector3>();
            Vector3 PlaceOf(Transform t)
            {
                if (place.TryGetValue(t, out var known)) return known;
                Vector3 p;
                if (bind.TryGetValue(t, out var m)) p = m.GetColumn(3);
                else
                {
                    Transform a = t.parent;
                    while (a != null && a != root && !bind.ContainsKey(a)) a = a.parent;
                    p = a != null && bind.TryGetValue(a, out var ma)
                        ? (Vector3)(ma * (a.worldToLocalMatrix * t.localToWorldMatrix)).GetColumn(3)
                        : root.InverseTransformPoint(t.position);
                }
                place[t] = p;
                return p;
            }
            foreach (var b in bones) { float y = PlaceOf(b).y; lo = Mathf.Min(lo, y); hi = Mathf.Max(hi, y); }
            float height = hi > lo ? hi - lo : 1f;

            // Armatures: each outfit (a child of the root whose bones tie to the avatar's Hips) by itself; every other bone,
            // the avatar's own and any loose bone under the root, together. With no humanoid avatar, one armature.
            var byTop = new Dictionary<Transform, List<Transform>>();
            foreach (var b in bones)
            {
                Transform top = b;
                while (top.parent != null && top.parent != root) top = top.parent;
                if (!byTop.TryGetValue(top, out var list)) byTop[top] = list = new List<Transform>();
                list.Add(b);
            }
            Transform avatarTop = null;
            if (hips != null) { avatarTop = hips; while (avatarTop.parent != null && avatarTop.parent != root) avatarTop = avatarTop.parent; }
            var avatarBones = new List<Transform>();
            var outfits = new List<(List<Transform> bones, Dictionary<Transform, Transform> tie)>();
            foreach (var kv in byTop)
            {
                var tied = hips != null && kv.Key != avatarTop ? TieToAvatar(kv.Value, hips) : null;
                if (tied != null && tied.Count > 0) outfits.Add((kv.Value, tied));
                else avatarBones.AddRange(kv.Value);
            }
            var armatures = new List<(List<Transform> bones, Dictionary<Transform, Transform> tie)> { (avatarBones, null) };
            armatures.AddRange(outfits);

            LRDetectionSettings rules = LRDetectionSettings.Default;
            foreach (var (list, tie) in armatures)
            {
                var index = new Dictionary<Transform, int>();
                for (int i = 0; i < list.Count; i++) index[list[i]] = i;
                var rule = new BonePairRule(list.Count) { Height = height };
                for (int i = 0; i < list.Count; i++)
                {
                    Transform b = list[i];
                    rule.Names[i] = b.name;
                    rule.Parent[i] = b.parent != null && index.TryGetValue(b.parent, out int pi) ? pi : -1;
                    rule.Depth[i] = DepthBelow(b, root);
                    rule.Place[i] = PlaceOf(b);
                    rule.Weighted[i] = weighted.Contains(b);
                    Transform human = tie != null && tie.TryGetValue(b, out var tied) ? tied : b;
                    rule.Human[i] = humanOf.TryGetValue(human, out string h) ? h : null;
                }

                var given = new List<(int, int, BonePairStep)>();
                if (rules.CustomMappings != null)
                    foreach (var m in rules.CustomMappings)
                    {
                        if (m == null) continue;
                        int a = IndexByName(list, m.Left, rules.CaseInsensitive), c = IndexByName(list, m.Right, rules.CaseInsensitive);
                        if (a >= 0 && c >= 0) given.Add((a, c, BonePairStep.Custom));
                    }
                if (tie != null && mode != BonePairMode.Off)
                {
                    var outfitOf = new Dictionary<Transform, Transform>();
                    foreach (var kv in tie) if (!outfitOf.ContainsKey(kv.Value)) outfitOf[kv.Value] = kv.Key;
                    foreach (var kv in tie)
                    {
                        if (humanOf.ContainsKey(kv.Value)) continue;   // the humanoid step pairs these
                        Transform across = Partner(kv.Value);
                        if (across != null && outfitOf.TryGetValue(across, out var mine) && index.ContainsKey(mine))
                            given.Add((index[kv.Key], index[mine], BonePairStep.Avatar));
                    }
                }

                rule.Solve(mode, given, n => rules.FindCounterpartName(n));
                for (int i = 0; i < list.Count; i++)
                {
                    Transform b = list[i];
                    _side[b] = rule.Side[i] == 0 ? BoneSide.Center : rule.Side[i] > 0 ? BoneSide.Left : BoneSide.Right;
                    _step[b] = rule.Step[i];
                    if (rule.Partner[i] >= 0) _partner[b] = list[rule.Partner[i]];
                }
            }
        }

        static int IndexByName(List<Transform> list, string name, bool ignoreCase)
        {
            if (string.IsNullOrEmpty(name)) return -1;
            var cmp = ignoreCase ? System.StringComparison.OrdinalIgnoreCase : System.StringComparison.Ordinal;
            for (int i = 0; i < list.Count; i++) if (string.Equals(list[i].name, name, cmp)) return i;
            return -1;
        }

        static int DepthBelow(Transform t, Transform root)
        {
            int d = 0;
            for (Transform p = t; p != null && p != root; p = p.parent) d++;
            return d;
        }

        /// <summary>
        /// An outfit's bones tied to the avatar's, by name only (places can be far off: a prefab moved, a hat 1 m away).
        /// The outfit bone whose name holds the avatar's Hips name, nearest the outfit's root, stands for the Hips; what
        /// its name has before and after "Hips" is the outfit's prefix and suffix. Below it, a child is tied when its name
        /// is the prefix, an avatar child's name and the suffix (Modular Avatar's own rule; VRCFury removes the same
        /// text). No child tied: no tie at all. Outfit bones with no such avatar bone are the outfit's own.
        /// </summary>
        static Dictionary<Transform, Transform> TieToAvatar(List<Transform> outfit, Transform hips)
        {
            var tie = new Dictionary<Transform, Transform>();
            Transform outfitHips = null;
            int best = int.MaxValue;
            foreach (var b in outfit)
            {
                if (b.name.IndexOf(hips.name, System.StringComparison.Ordinal) < 0) continue;
                int depth = 0;
                for (Transform p = b.parent; p != null; p = p.parent) depth++;
                if (depth < best) { best = depth; outfitHips = b; }
            }
            if (outfitHips == null) return tie;
            int at = outfitHips.name.IndexOf(hips.name, System.StringComparison.Ordinal);
            string prefix = outfitHips.name.Substring(0, at);
            string suffix = outfitHips.name.Substring(at + hips.name.Length);
            var members = new HashSet<Transform>(outfit);
            void Walk(Transform mine, Transform theirs)
            {
                tie[mine] = theirs;
                foreach (Transform child in mine)
                {
                    if (!members.Contains(child)) continue;
                    string name = child.name;
                    if (name.Length < prefix.Length + suffix.Length || !name.StartsWith(prefix, System.StringComparison.Ordinal)
                        || !name.EndsWith(suffix, System.StringComparison.Ordinal)) continue;
                    name = name.Substring(prefix.Length, name.Length - prefix.Length - suffix.Length);
                    Transform match = null;
                    foreach (Transform t in theirs) if (t.name == name) { match = t; break; }
                    if (match != null) Walk(child, match);
                }
            }
            Walk(outfitHips, hips);
            if (tie.Count < 2) tie.Clear();
            return tie;
        }
    }
}
