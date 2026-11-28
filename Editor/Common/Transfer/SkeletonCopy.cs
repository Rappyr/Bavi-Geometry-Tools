using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BaviGeometry.Common
{
    /// <summary>
    /// A HIDDEN COPY OF AN AVATAR'S SKELETON (2.1.0, thirteenth round): the bones of some skinned meshes and their
    /// ancestors, as plain hidden transforms (no components), so a transfer or a viewer can pose and bake the meshes
    /// without moving anything in the scene. Weight Transfer's Pose row (<see cref="TransferPose"/>) and its viewer's pose
    /// test (<see cref="TestPoses"/>) use it.
    ///
    /// | Call | Does |
    /// |---|---|
    /// | <see cref="Of"/> | Copies every bone and root bone of the renderers and all their ancestors, local position, rotation and scale as in the scene |
    /// | <see cref="ResetToScene"/> | Every copy back to the scene's local values |
    /// | <see cref="SetDefaultPose"/> | The reference mesh's bones where it was bound; others by the reference's bone of the same name, or by their own mesh's bind relative to their parent, else they follow their parent |
    /// | <see cref="SpreadLegs"/> | The upper legs turned outward about the avatar's forward axis |
    /// | <see cref="Human"/>, <see cref="FindByName"/> | A copy by humanoid bone (the avatar's Animator), or by name |
    /// | <see cref="Bake"/> | A renderer's world positions on the copy, with a mesh of other weights if given, and shape weights |
    ///
    /// Dispose destroys every hidden object it made.
    /// </summary>
    public sealed class SkeletonCopy : IDisposable
    {
        readonly Dictionary<Transform, Transform> _copyOf = new Dictionary<Transform, Transform>();
        readonly List<(Transform original, Transform copy)> _byDepth = new List<(Transform, Transform)>();
        readonly Dictionary<SkinnedMeshRenderer, SkinnedMeshRenderer> _bakers = new Dictionary<SkinnedMeshRenderer, SkinnedMeshRenderer>();
        readonly Dictionary<SkinnedMeshRenderer, Mesh> _bakeTargets = new Dictionary<SkinnedMeshRenderer, Mesh>();
        readonly List<SkinnedMeshRenderer> _renderers = new List<SkinnedMeshRenderer>();
        GameObject _holder;

        // What the test animations find on this copy, kept: the copies never change (2.1.0, nineteenth round; an animation
        // playing found every bone again by name each frame, half of a frame's bake).
        internal readonly Dictionary<HumanBodyBones, Transform> BoneCache = new Dictionary<HumanBodyBones, Transform>();
        internal List<Transform> BreastCache, ButtCache;
        /// <summary>The hands and their fingers the finger tests move (<see cref="TestPoses.HandsOf"/>), found once.</summary>
        internal List<TestPoses.Hand> HandCache;
        internal TestPoses.Rig PoseRig;

        /// <summary>The avatar's Animator (the topmost one above the renderers), or null.</summary>
        public Animator Animator { get; private set; }

        /// <summary>The renderers the copy was made for.</summary>
        public IReadOnlyList<SkinnedMeshRenderer> Renderers => _renderers;

        /// <summary>Every copied transform, parents before children.</summary>
        public IEnumerable<Transform> Copies { get { foreach (var (_, c) in _byDepth) yield return c; } }

        /// <summary>A hidden copy of the skeleton of <paramref name="renderers"/>.</summary>
        public static SkeletonCopy Of(IReadOnlyList<SkinnedMeshRenderer> renderers)
        {
            var copy = new SkeletonCopy();
            copy._holder = new GameObject("Bavi Skeleton Copy") { hideFlags = HideFlags.HideAndDontSave };
            var originals = new HashSet<Transform>();
            foreach (SkinnedMeshRenderer r in renderers)
            {
                if (r == null || copy._renderers.Contains(r)) continue;
                copy._renderers.Add(r);
                if (r.bones != null) foreach (Transform b in r.bones) AddWithAncestors(b, originals);
                AddWithAncestors(r.rootBone, originals);
                for (Transform t = r.transform; t != null; t = t.parent)
                {
                    Animator a = t.GetComponent<Animator>();
                    if (a != null) copy.Animator = a;   // the topmost
                }
            }
            var ordered = new List<Transform>(originals);
            ordered.Sort((a, b) => Depth(a).CompareTo(Depth(b)));
            foreach (Transform o in ordered)
            {
                var go = new GameObject(o.name) { hideFlags = HideFlags.HideAndDontSave };
                Transform c = go.transform;
                Transform parent = o.parent != null && copy._copyOf.TryGetValue(o.parent, out Transform p) ? p : copy._holder.transform;
                c.SetParent(parent, false);
                if (parent == copy._holder.transform) c.SetPositionAndRotation(o.position, o.rotation);
                else
                {
                    c.localPosition = o.localPosition;
                    c.localRotation = o.localRotation;
                }
                c.localScale = parent == copy._holder.transform ? o.lossyScale : o.localScale;
                copy._copyOf[o] = c;
                copy._byDepth.Add((o, c));
            }
            return copy;
        }

        static void AddWithAncestors(Transform t, HashSet<Transform> set)
        {
            for (; t != null; t = t.parent) if (!set.Add(t)) return;
        }

        static int Depth(Transform t)
        {
            int d = 0;
            for (; t != null; t = t.parent) d++;
            return d;
        }

        /// <summary>The copy of <paramref name="original"/>, or null when it was not copied.</summary>
        public Transform CopyOf(Transform original) => original != null && _copyOf.TryGetValue(original, out Transform c) ? c : null;

        /// <summary>Every copy back to the scene's local position, rotation and scale.</summary>
        public void ResetToScene()
        {
            foreach (var (o, c) in _byDepth)
            {
                if (o == null) continue;
                if (c.parent == _holder.transform)
                {
                    c.SetPositionAndRotation(o.position, o.rotation);
                    c.localScale = o.lossyScale;
                }
                else
                {
                    c.localPosition = o.localPosition;
                    c.localRotation = o.localRotation;
                    c.localScale = o.localScale;
                }
            }
        }

        /// <summary>
        /// The default pose: each bone of <paramref name="reference"/> (the body) where the reference was bound, from its bind
        /// poses (placed by the reference's transform now); a bone of another mesh by the reference's bone of the same name
        /// (an outfit with its own armature); else by its own mesh's bind relative to its parent's; else it follows its
        /// parent. Position and rotation are set; scales stay as in the scene.
        /// </summary>
        public void SetDefaultPose(SkinnedMeshRenderer reference)
        {
            ResetToScene();
            var referenceWorld = new Dictionary<Transform, Matrix4x4>();
            var referenceByName = new Dictionary<string, Matrix4x4>();
            if (reference != null && reference.sharedMesh != null && reference.bones != null)
            {
                Matrix4x4[] binds = reference.sharedMesh.bindposes;
                Matrix4x4 place = reference.transform.localToWorldMatrix;
                for (int b = 0; b < reference.bones.Length && b < binds.Length; b++)
                {
                    Transform bone = reference.bones[b];
                    if (bone == null) continue;
                    Matrix4x4 world = place * binds[b].inverse;
                    referenceWorld[bone] = world;
                    if (!referenceByName.ContainsKey(bone.name)) referenceByName[bone.name] = world;
                }
            }
            // Each other mesh's own bind world matrix per bone, to place a bone the reference has not, against its parent.
            var ownWorld = new Dictionary<Transform, Matrix4x4>();
            foreach (SkinnedMeshRenderer r in _renderers)
            {
                if (r == null || r == reference || r.sharedMesh == null || r.bones == null) continue;
                Matrix4x4[] binds = r.sharedMesh.bindposes;
                Matrix4x4 place = r.transform.localToWorldMatrix;
                for (int b = 0; b < r.bones.Length && b < binds.Length; b++)
                    if (r.bones[b] != null && !ownWorld.ContainsKey(r.bones[b])) ownWorld[r.bones[b]] = place * binds[b].inverse;
            }
            foreach (var (o, c) in _byDepth)
            {
                if (o == null) continue;
                if (referenceWorld.TryGetValue(o, out Matrix4x4 world) || referenceByName.TryGetValue(o.name, out world)) SetWorld(c, world);
                else if (ownWorld.TryGetValue(o, out Matrix4x4 bind) && o.parent != null && ownWorld.TryGetValue(o.parent, out Matrix4x4 parentBind))
                {
                    Transform cp = CopyOf(o.parent);
                    if (cp != null) SetWorld(c, cp.localToWorldMatrix * (parentBind.inverse * bind));
                }
            }
        }

        static void SetWorld(Transform t, Matrix4x4 world)
        {
            Vector3 forward = world.GetColumn(2), up = world.GetColumn(1);
            if (forward.sqrMagnitude < 1e-12f || up.sqrMagnitude < 1e-12f) return;
            t.SetPositionAndRotation(world.GetColumn(3), Quaternion.LookRotation(forward, up));
        }

        /// <summary>
        /// The upper legs turned outward by <paramref name="degrees"/> about the avatar's forward axis (the Animator's, else
        /// the hips'): each one the way that moves its knee away from the other. An outfit's own armature follows by bone name.
        /// </summary>
        public void SpreadLegs(float degrees)
        {
            Transform left = Human(HumanBodyBones.LeftUpperLeg), right = Human(HumanBodyBones.RightUpperLeg);
            if (left == null || right == null || Mathf.Approximately(degrees, 0f)) return;
            Transform leftKnee = Human(HumanBodyBones.LeftLowerLeg), rightKnee = Human(HumanBodyBones.RightLowerLeg);
            Vector3 forward = Animator != null ? Animator.transform.forward : Vector3.forward;
            Vector3 across = right.position - left.position;   // left to right
            // An outfit with its own armature spreads its legs too (2.1.0, eighteenth round; the owner: "Pose only applies to
            // the source ... make it apply to both the source and target armature"): its bones of the body's bone names follow
            // them, as in the test animations, so the outfit's thighs part with the body's.
            TestPoses.Rig twins = TestPoses.Rig.For(this);
            Turn(left, leftKnee, forward, -across, degrees);
            Turn(right, rightKnee, forward, across, degrees);
            twins.FollowTwins();
        }

        static void Turn(Transform hip, Transform knee, Vector3 axis, Vector3 outward, float degrees)
        {
            Vector3 down = knee != null ? knee.position - hip.position : -Vector3.up;
            // The sign that moves the knee outward.
            float sign = Vector3.Dot(Quaternion.AngleAxis(degrees, axis) * down - down, outward) >= 0f ? 1f : -1f;
            hip.rotation = Quaternion.AngleAxis(sign * degrees, axis) * hip.rotation;
        }

        static readonly Dictionary<HumanBodyBones, string> NamePatterns = new Dictionary<HumanBodyBones, string>
        {
            { HumanBodyBones.Hips, @"^(hips?|pelvis)$" },
            { HumanBodyBones.Spine, @"^spine$" },
            { HumanBodyBones.Chest, @"^(chest|spine1|upperchest)$" },
            { HumanBodyBones.Neck, @"^neck$" },
            { HumanBodyBones.Head, @"^head$" },
            { HumanBodyBones.LeftUpperLeg, @"^(left ?(upper ?)?leg|(upper ?)?leg[._ ]?l|thigh[._ ]?l|left ?thigh|l[._ ]?thigh)$" },
            { HumanBodyBones.RightUpperLeg, @"^(right ?(upper ?)?leg|(upper ?)?leg[._ ]?r|thigh[._ ]?r|right ?thigh|r[._ ]?thigh)$" },
            { HumanBodyBones.LeftLowerLeg, @"^(left ?(knee|lower ?leg|calf|shin)|(knee|lower ?leg|calf|shin)[._ ]?l)$" },
            { HumanBodyBones.RightLowerLeg, @"^(right ?(knee|lower ?leg|calf|shin)|(knee|lower ?leg|calf|shin)[._ ]?r)$" },
            { HumanBodyBones.LeftFoot, @"^(left ?(foot|ankle)|(foot|ankle)[._ ]?l)$" },
            { HumanBodyBones.RightFoot, @"^(right ?(foot|ankle)|(foot|ankle)[._ ]?r)$" },
            { HumanBodyBones.LeftUpperArm, @"^(left ?(upper ?)?arm|(upper ?)?arm[._ ]?l)$" },
            { HumanBodyBones.RightUpperArm, @"^(right ?(upper ?)?arm|(upper ?)?arm[._ ]?r)$" },
            { HumanBodyBones.LeftLowerArm, @"^(left ?(elbow|lower ?arm|forearm)|(elbow|lower ?arm|forearm)[._ ]?l)$" },
            { HumanBodyBones.RightLowerArm, @"^(right ?(elbow|lower ?arm|forearm)|(elbow|lower ?arm|forearm)[._ ]?r)$" },
            { HumanBodyBones.LeftShoulder, @"^(left ?shoulder|shoulder[._ ]?l)$" },
            { HumanBodyBones.RightShoulder, @"^(right ?shoulder|shoulder[._ ]?r)$" },
        };

        /// <summary>
        /// The copy of a humanoid bone: from the avatar's Animator when it is humanoid, else by its usual names (a body's own
        /// armature first). Null when none is found.
        /// </summary>
        public Transform Human(HumanBodyBones bone)
        {
            if (Animator != null && Animator.isHuman)
            {
                Transform t = CopyOf(Animator.GetBoneTransform(bone));
                if (t != null) return t;
            }
            return NamePatterns.TryGetValue(bone, out string pattern) ? FindByName(pattern) : null;
        }

        /// <summary>
        /// The first copy, parents first, whose name matches <paramref name="pattern"/> (a regular expression, capitals
        /// ignored); among the reference armature's bones first when <paramref name="preferBonesOf"/> is given.
        /// </summary>
        public Transform FindByName(string pattern, SkinnedMeshRenderer preferBonesOf = null)
        {
            var regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            SkinnedMeshRenderer prefer = preferBonesOf != null ? preferBonesOf : (_renderers.Count > 0 ? _renderers[0] : null);
            if (prefer != null && prefer.bones != null)
                foreach (Transform b in prefer.bones)
                    if (b != null && regex.IsMatch(b.name)) return CopyOf(b);
            foreach (var (o, c) in _byDepth) if (o != null && regex.IsMatch(o.name)) return c;
            return null;
        }

        /// <summary>Every copy whose name matches <paramref name="pattern"/> (capitals ignored), parents first.</summary>
        public List<Transform> FindAllByName(string pattern)
        {
            var regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            var list = new List<Transform>();
            foreach (var (o, c) in _byDepth) if (o != null && regex.IsMatch(o.name)) list.Add(c);
            return list;
        }

        /// <summary>
        /// <paramref name="renderer"/>'s world positions on the copy: its mesh, or <paramref name="mesh"/> (the same vertices
        /// with other weights), with <paramref name="shapeWeights"/> (by shape index; null: every shape at 0).
        /// </summary>
        public Vector3[] Bake(SkinnedMeshRenderer renderer, Mesh mesh = null, float[] shapeWeights = null)
        {
            SkinnedMeshRenderer baker = Baker(renderer);
            if (baker == null) return null;
            baker.sharedMesh = mesh != null ? mesh : renderer.sharedMesh;
            Mesh m = baker.sharedMesh;
            for (int i = 0; m != null && i < m.blendShapeCount; i++)
                baker.SetBlendShapeWeight(i, shapeWeights != null && i < shapeWeights.Length ? shapeWeights[i] : 0f);
            // One mesh to bake into per renderer, kept (2.1.0, nineteenth round: a viewer playing an animation bakes every mesh
            // each frame, and made and destroyed a mesh for each).
            if (!_bakeTargets.TryGetValue(renderer, out Mesh target) || target == null)
                _bakeTargets[renderer] = target = new Mesh { name = renderer.name + " (baked)", hideFlags = HideFlags.HideAndDontSave };
            baker.BakeMesh(target, true);
            Vector3[] verts = target.vertices;
            Matrix4x4 toWorld = baker.transform.localToWorldMatrix;
            for (int i = 0; i < verts.Length; i++) verts[i] = toWorld.MultiplyPoint3x4(verts[i]);
            return verts;
        }

        sealed class QuickSkin
        {
            public Mesh Mesh;
            public string ShapeKey;
            public Vector3[] Base;            // mesh space, the shapes applied
            public BoneWeight[] Weights;
            public Matrix4x4[] Bind;
            public Matrix4x4[] Pose;          // per bone, this frame
        }

        readonly Dictionary<SkinnedMeshRenderer, QuickSkin> _quick = new Dictionary<SkinnedMeshRenderer, QuickSkin>();

        /// <summary>
        /// <paramref name="renderer"/>'s world positions on the copy, as <see cref="Bake(SkinnedMeshRenderer, Mesh, float[])"/>
        /// gives them, skinned here on every core (2.1.0, nineteenth round, for a viewer playing an animation: Unity's bake of
        /// 17 meshes took 18 ms a frame on one core). The shapes are applied once and kept while the mesh and their weights
        /// stay; each frame only the bones move. Four bones a vertex (the mesh's own weights), so it can differ from Unity's
        /// bake where the project's quality settings use fewer; the still picture and every check use Unity's bake.
        /// </summary>
        public Vector3[] BakeQuick(SkinnedMeshRenderer renderer, Mesh mesh, float[] shapeWeights)
        {
            Vector3[] world = null;
            return BakeQuick(renderer, mesh, shapeWeights, ref world);
        }

        /// <summary>
        /// As above, into <paramref name="world"/> (made or resized here), so a viewer playing an animation does not make a
        /// new array of every mesh's positions each frame (2.1.0, twentieth round: megabytes a frame on an outfit of 300,000
        /// vertices, and the collections they caused).
        /// </summary>
        public Vector3[] BakeQuick(SkinnedMeshRenderer renderer, Mesh mesh, float[] shapeWeights, ref Vector3[] world)
        {
            SkinnedMeshRenderer baker = Baker(renderer);
            if (baker == null) return null;
            mesh = mesh != null ? mesh : renderer.sharedMesh;
            if (mesh == null) return null;
            var key = new System.Text.StringBuilder();
            if (shapeWeights != null) foreach (float w in shapeWeights) key.Append(w.ToString("0.###")).Append(',');
            if (!_quick.TryGetValue(renderer, out QuickSkin q) || q.Mesh != mesh || q.ShapeKey != key.ToString())
            {
                q = new QuickSkin { Mesh = mesh, ShapeKey = key.ToString(), Base = mesh.vertices, Weights = mesh.boneWeights, Bind = mesh.bindposes };
                if (shapeWeights != null)
                {
                    var delta = new Vector3[q.Base.Length];
                    for (int s = 0; s < mesh.blendShapeCount && s < shapeWeights.Length; s++)
                    {
                        if (Mathf.Approximately(shapeWeights[s], 0f)) continue;
                        int frame = mesh.GetBlendShapeFrameCount(s) - 1;
                        float frameWeight = mesh.GetBlendShapeFrameWeight(s, frame);
                        if (frame < 0 || Mathf.Approximately(frameWeight, 0f)) continue;
                        mesh.GetBlendShapeFrameVertices(s, frame, delta, null, null);
                        float k = shapeWeights[s] / frameWeight;
                        for (int v = 0; v < q.Base.Length; v++) q.Base[v] += delta[v] * k;
                    }
                }
                q.Pose = new Matrix4x4[q.Bind.Length];
                _quick[renderer] = q;
            }
            if (q.Weights == null || q.Weights.Length != q.Base.Length) return world = Bake(renderer, mesh, shapeWeights);
            Transform[] bones = baker.bones;
            Matrix4x4 fallback = baker.transform.localToWorldMatrix;
            for (int b = 0; b < q.Pose.Length; b++)
                q.Pose[b] = b < bones.Length && bones[b] != null ? bones[b].localToWorldMatrix * q.Bind[b] : fallback;
            if (world == null || world.Length != q.Base.Length) world = new Vector3[q.Base.Length];
            Vector3[] into = world;
            QuickSkin skin = q;
            System.Threading.Tasks.Parallel.For(0, into.Length, v =>
            {
                BoneWeight w = skin.Weights[v];
                Vector3 p = skin.Base[v];
                Vector3 sum = Vector3.zero;
                float total = 0f;
                void Add(int b, float x)
                {
                    if (x <= 0f || b < 0 || b >= skin.Pose.Length) return;
                    sum += x * skin.Pose[b].MultiplyPoint3x4(p);
                    total += x;
                }
                Add(w.boneIndex0, w.weight0);
                Add(w.boneIndex1, w.weight1);
                Add(w.boneIndex2, w.weight2);
                Add(w.boneIndex3, w.weight3);
                into[v] = total > 0f ? sum / total : fallback.MultiplyPoint3x4(p);
            });
            return world;
        }

        /// <summary>
        /// What the quick bake reads for <paramref name="renderer"/> with <paramref name="mesh"/> and <paramref name="shapeWeights"/>
        /// (2026-11-19, for posing on the graphics card, <see cref="ClippingGpu"/>): the mesh's positions with the shapes applied
        /// (mesh space, one per split vertex), its weights and its bind poses. False without a copy of the renderer or weights.
        /// </summary>
        public bool QuickData(SkinnedMeshRenderer renderer, Mesh mesh, float[] shapeWeights, out Vector3[] shapedBase, out BoneWeight[] weights, out int boneCount)
        {
            shapedBase = null;
            weights = null;
            boneCount = 0;
            BakeQuick(renderer, mesh, shapeWeights);   // makes (or keeps) its data
            mesh = mesh != null ? mesh : renderer != null ? renderer.sharedMesh : null;
            if (mesh == null || !_quick.TryGetValue(renderer, out QuickSkin q) || q.Mesh != mesh || q.Weights == null || q.Weights.Length != q.Base.Length) return false;
            shapedBase = q.Base;
            weights = q.Weights;
            boneCount = q.Bind.Length;
            return true;
        }

        /// <summary>
        /// Each bone's skinning matrix at the copy's pose now (its world matrix times its bind pose), as the quick bake takes
        /// them, into <paramref name="into"/> (as many as the bind poses), then the fallback for a vertex with no weight (the
        /// copy's own world matrix) after them. False without a copy of the renderer.
        /// </summary>
        public bool PoseMatrices(SkinnedMeshRenderer renderer, Mesh mesh, Matrix4x4[] into) => PoseMatrices(renderer, mesh, into, null);

        /// <summary>
        /// As above; <paramref name="worlds"/> (cleared by the caller each pose) keeps each bone's world matrix, so meshes
        /// sharing bones read each once (2026-11-19: 35 skins of 180 bones read them 6,000 times a moment).
        /// </summary>
        public bool PoseMatrices(SkinnedMeshRenderer renderer, Mesh mesh, Matrix4x4[] into, Dictionary<Transform, Matrix4x4> worlds)
        {
            SkinnedMeshRenderer baker = Baker(renderer);
            mesh = mesh != null ? mesh : renderer != null ? renderer.sharedMesh : null;
            if (baker == null || mesh == null) return false;
            Matrix4x4[] bind = _quick.TryGetValue(renderer, out QuickSkin q) && q.Mesh == mesh ? q.Bind : mesh.bindposes;
            Transform[] bones = baker.bones;
            Matrix4x4 fallback = baker.transform.localToWorldMatrix;
            for (int b = 0; b < bind.Length && b < into.Length; b++)
            {
                Transform bone = b < bones.Length ? bones[b] : null;
                if (bone == null) { into[b] = fallback; continue; }
                if (worlds == null || !worlds.TryGetValue(bone, out Matrix4x4 world))
                {
                    world = bone.localToWorldMatrix;
                    if (worlds != null) worlds[bone] = world;
                }
                into[b] = world * bind[b];
            }
            if (bind.Length < into.Length) into[bind.Length] = fallback;
            return true;
        }

        /// <summary>
        /// <paramref name="renderer"/>'s world positions on the copy with <paramref name="active"/> on and every other shape at
        /// 0 (the transfers' rule while measuring).
        /// </summary>
        public Vector3[] Bake(SkinnedMeshRenderer renderer, IReadOnlyList<BlendShapeActivation> active)
        {
            Mesh mesh = renderer != null ? renderer.sharedMesh : null;
            if (mesh == null) return null;
            var weights = new float[mesh.blendShapeCount];
            if (active != null)
                foreach (BlendShapeActivation a in active)
                {
                    int index = mesh.GetBlendShapeIndex(a.Name);
                    if (index >= 0) weights[index] = a.Weight;
                }
            return Bake(renderer, null, weights);
        }

        SkinnedMeshRenderer Baker(SkinnedMeshRenderer renderer)
        {
            if (renderer == null) return null;
            if (_bakers.TryGetValue(renderer, out SkinnedMeshRenderer baker) && baker != null) return baker;
            var go = new GameObject(renderer.name + " (bake)") { hideFlags = HideFlags.HideAndDontSave };
            go.transform.SetParent(_holder.transform, false);
            go.transform.SetPositionAndRotation(renderer.transform.position, renderer.transform.rotation);
            go.transform.localScale = renderer.transform.lossyScale;
            baker = go.AddComponent<SkinnedMeshRenderer>();
            Transform[] bones = renderer.bones ?? Array.Empty<Transform>();
            var mapped = new Transform[bones.Length];
            for (int b = 0; b < bones.Length; b++) mapped[b] = CopyOf(bones[b]);
            baker.bones = mapped;
            baker.rootBone = CopyOf(renderer.rootBone);
            baker.sharedMesh = renderer.sharedMesh;
            baker.updateWhenOffscreen = true;
            // Never drawn (2.1.0, the owner: the avatar "seems to go purple" while the window is open): a hidden object is
            // still rendered by the Scene and Game views, and this one has no material, so it showed as Unity's missing-
            // material purple over the avatar. Baking reads the bones, not the picture, so it works the same.
            baker.forceRenderingOff = true;
            baker.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            baker.receiveShadows = false;
            _bakers[renderer] = baker;
            return baker;
        }

        public void Dispose()
        {
            foreach (Mesh target in _bakeTargets.Values) if (target != null) Object.DestroyImmediate(target);
            _bakeTargets.Clear();
            if (_holder != null) Object.DestroyImmediate(_holder);
            _holder = null;
            _copyOf.Clear();
            _byDepth.Clear();
            _bakers.Clear();
        }
    }
}
