using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEngine;

namespace BaviGeometry.WeightTransfer
{
    /// <summary>
    /// MATCHING ▸ LOCK (2.1.0, glove-finger build; page 45, idea 1; the owner: "a feature that can Lock/Preserve any vertex
    /// groups/bones you specify"). The target's bones it names keep the outfit's own weights exactly; the transfer solves the
    /// rest of each vertex around them. A glove whose fingers took the next finger's weights (page 45) keeps the fingers its
    /// creator painted with Fingers on.
    ///
    /// | Part | The target's bones it locks |
    /// |---|---|
    /// | <see cref="Fingers"/> | Each finger of the source avatar's humanoid Animator (its proximal bone and every bone below it), as the target's bones paired with them by name, and every target bone below those |
    /// | <see cref="Hands"/> | Each humanoid hand bone and every bone below it (so the fingers too), the same way |
    /// | <see cref="Toes"/> | The bones below each humanoid foot (the toes, whatever they are called; Airi has 30) |
    /// | <see cref="Bones"/> | Each target bone of these names, itself only (picked in the Bones card: ⋮ ▸ Lock This Bone's Weights) |
    ///
    /// No bone name is guessed: the groups come from the humanoid Animator above the source renderer, which finds every finger
    /// bone of the project's six bases and nothing else (page 45: a word list caught Airi's toes, earrings and a keyring).
    /// Without a humanoid Animator the groups lock nothing; picked bones still do.
    ///
    /// What locked means, as the unmatched bones' "Keep their weights" does (<see cref="PreservedBoneInfo"/>), plus:
    ///
    /// | Where | What |
    /// |---|---|
    /// | Before the solve (<see cref="RedirectLocked"/>) | The body's weight on a locked bone goes to the nearest target bone above it that is solved (the hand, for a finger), so the rest of a vertex is not made of the little weight that leaked elsewhere, scaled up |
    /// | After Smooth unmatched bones | Put back again (that pass smooths the kept bones too, and reaches 1 cm across the fingers) |
    /// | Unmatched bones ▸ Solve them too | The locked bones stay locked; only the unmatched bones are solved |
    ///
    /// What it cannot do (page 45): it trusts the outfit's weights (a glove weighted to the hand only stays stiff); a locked
    /// bone takes one of a vertex's four bone slots first.
    /// </summary>
    [Serializable]
    public sealed class BoneLock
    {
        public bool Fingers;
        public bool Hands;
        public bool Toes;
        /// <summary>Target bone names locked one by one (each bone itself only).</summary>
        public List<string> Bones = new List<string>();

        public bool IsEmpty => !Fingers && !Hands && !Toes && (Bones == null || Bones.Count == 0);

        internal BoneLock Copy() => new BoneLock { Fingers = Fingers, Hands = Hands, Toes = Toes, Bones = Bones != null ? new List<string>(Bones) : new List<string>() };

        /// <summary>
        /// The groups and the picked bones in words: "Fingers + Left wrist", "Hands and fingers, Toes + 3 picked bones", or
        /// "None". Hands covers Fingers, so Fingers is not named beside it (a critic).
        /// </summary>
        public string Describe()
        {
            var groups = new List<string>(3);
            if (Hands) groups.Add("Hands and Fingers");
            else if (Fingers) groups.Add("Fingers");
            if (Toes) groups.Add("Toes");
            int picked = Bones != null ? Bones.Count : 0;
            string bones = picked == 0 ? null : picked <= 2 ? string.Join(", ", Bones) : $"{picked} picked bones";
            if (groups.Count == 0) return bones ?? "None";
            return string.Join(", ", groups) + (bones != null ? " + " + bones : "");
        }

        /// <summary>The group a bone is locked by, in the menu's words ("Fingers"), from its group sets; null when only picked.</summary>
        internal static string GroupWord(bool inFingers, bool inHands, bool inToes) =>
            inHands ? "Hands and Fingers" : inFingers ? "Fingers" : inToes ? "Toes" : null;

        static readonly HumanBodyBones[] FingerRoots =
        {
            HumanBodyBones.LeftThumbProximal, HumanBodyBones.LeftIndexProximal, HumanBodyBones.LeftMiddleProximal,
            HumanBodyBones.LeftRingProximal, HumanBodyBones.LeftLittleProximal,
            HumanBodyBones.RightThumbProximal, HumanBodyBones.RightIndexProximal, HumanBodyBones.RightMiddleProximal,
            HumanBodyBones.RightRingProximal, HumanBodyBones.RightLittleProximal,
        };

        /// <summary>
        /// The source avatar's bones of the ticked groups: each group's root bones and every transform below them (for Toes,
        /// below the feet, not the feet). Empty without a humanoid Animator or with no group ticked.
        /// </summary>
        internal HashSet<Transform> SourceGroupBones(SkinnedMeshRenderer source)
        {
            var set = new HashSet<Transform>();
            if (!Fingers && !Hands && !Toes) return set;
            Animator animator = HumanoidAnimator(source);
            if (animator == null) return set;
            void Below(Transform root, bool withRoot)
            {
                if (root == null) return;
                foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
                    if (withRoot || t != root) set.Add(t);
            }
            if (Fingers) foreach (HumanBodyBones b in FingerRoots) Below(Bone(animator, b), true);
            if (Hands) foreach (HumanBodyBones b in new[] { HumanBodyBones.LeftHand, HumanBodyBones.RightHand }) Below(Bone(animator, b), true);
            if (Toes) foreach (HumanBodyBones b in new[] { HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot }) Below(Bone(animator, b), false);
            return set;
        }

        /// <summary>
        /// The indices of <paramref name="targetBones"/> this locks on one target: the bones paired by name (<paramref name="mapping"/>)
        /// with a source bone of a ticked group, every target bone below one of those, and the picked bones by name.
        /// </summary>
        internal HashSet<int> Resolve(SkinnedMeshRenderer source, Transform[] sourceBones, Transform[] targetBones, BoneMappingResult mapping)
        {
            var locked = new HashSet<int>();
            if (targetBones == null || IsEmpty) return locked;
            HashSet<Transform> group = SourceGroupBones(source);
            if (group.Count > 0 && mapping?.TargetToSource != null && sourceBones != null)
            {
                var roots = new HashSet<Transform>();
                for (int t = 0; t < targetBones.Length && t < mapping.TargetToSource.Length; t++)
                {
                    int s = mapping.TargetToSource[t];
                    // The target's own bone may be the very transform (an outfit merged into the avatar's armature).
                    bool inGroup = (s >= 0 && s < sourceBones.Length && sourceBones[s] != null && group.Contains(sourceBones[s]))
                                   || (targetBones[t] != null && group.Contains(targetBones[t]));
                    if (!inGroup) continue;
                    locked.Add(t);
                    if (targetBones[t] != null) roots.Add(targetBones[t]);
                }
                // Every target bone below a locked one: an outfit's own finger-tip or nail bones, which no body bone pairs with.
                for (int t = 0; t < targetBones.Length; t++)
                {
                    if (locked.Contains(t) || targetBones[t] == null) continue;
                    for (Transform p = targetBones[t].parent; p != null; p = p.parent)
                        if (roots.Contains(p)) { locked.Add(t); break; }
                }
            }
            if (Bones != null && Bones.Count > 0)
            {
                var names = new HashSet<string>(Bones, StringComparer.Ordinal);
                for (int t = 0; t < targetBones.Length; t++)
                    if (targetBones[t] != null && names.Contains(targetBones[t].name)) locked.Add(t);
            }
            return locked;
        }

        /// <summary>
        /// For each locked bone, the target bone its share of the body's weight goes to: the nearest bone above it in the
        /// target's hierarchy that is one of <paramref name="targetBones"/> and not in <paramref name="kept"/> (the bones that are
        /// not solved). A locked bone with none above it is left out (its share is dropped, as before).
        /// </summary>
        internal static Dictionary<int, int> Redirects(ICollection<int> locked, ICollection<int> kept, Transform[] targetBones)
        {
            var redirect = new Dictionary<int, int>();
            if (locked == null || targetBones == null) return redirect;
            var index = new Dictionary<Transform, int>();
            for (int i = 0; i < targetBones.Length; i++)
                if (targetBones[i] != null && !index.ContainsKey(targetBones[i])) index[targetBones[i]] = i;
            foreach (int l in locked)
            {
                if (l < 0 || l >= targetBones.Length || targetBones[l] == null) continue;
                for (Transform p = targetBones[l].parent; p != null; p = p.parent)
                    if (index.TryGetValue(p, out int r) && !kept.Contains(r)) { redirect[l] = r; break; }
            }
            return redirect;
        }

        /// <summary>
        /// Moves the body's weight on each locked bone onto the bone <paramref name="redirect"/> names for it, in the source's
        /// weights remapped to the target's bones (<c>v * boneCount + bone</c>), before the solve.
        /// </summary>
        internal static void RedirectLocked(float[] remapped, int vertexCount, int boneCount, Dictionary<int, int> redirect)
        {
            if (remapped == null || redirect == null || redirect.Count == 0) return;
            for (int v = 0; v < vertexCount; v++)
            {
                int o = v * boneCount;
                foreach (KeyValuePair<int, int> pair in redirect)
                {
                    if (pair.Key >= boneCount || pair.Value >= boneCount) continue;
                    float w = remapped[o + pair.Key];
                    if (w <= 0f) continue;
                    remapped[o + pair.Value] += w;
                    remapped[o + pair.Key] = 0f;
                }
            }
        }

        static Transform Bone(Animator animator, HumanBodyBones bone)
        {
            try { return animator.GetBoneTransform(bone); }
            catch { return null; }
        }

        /// <summary>The nearest humanoid Animator above the source, or null (as the bone name check finds it).</summary>
        internal static Animator HumanoidAnimator(SkinnedMeshRenderer source)
        {
            if (source == null) return null;
            foreach (Animator animator in source.GetComponentsInParent<Animator>(true))
                if (animator != null && animator.isHuman && animator.avatar != null) return animator;
            return null;
        }
    }
}
