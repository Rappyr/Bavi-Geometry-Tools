using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// WHICH SIDE OF A MESH IS THE AVATAR'S LEFT, as the sign of x in the mesh's own coordinates
    /// (ROADMAP O1). Shared by Split L/R (Mesh Editor) and the Blendshape Bake's auto-detect, so
    /// "_L" means the same half in both.
    ///
    /// | Rig | Rule |
    /// |---|---|
    /// | Humanoid (an Animator with a human Avatar) | Where its left upper arm, upper leg or eye is: in the mesh's own coordinates through the bone's bind pose when the renderer skins with it (exact, whatever the pose), else the bone's place in the scene |
    /// | Bones named by side (Upper_arm_L / Upper_arm_R, .L, Left_, by <see cref="LRDetectionSettings"/>' suffixes and prefixes) | Which side the left-named bones sit on against the right-named ones, through their bind poses |
    /// | Anything else | −X: Blender's left is +X, and the FBX import mirrors X into Unity's left-handed space |
    ///
    /// Split L/R used to put +X in "_L" (ShapeMath's own convention), which on a Unity avatar is
    /// usually the right side (G12, confirmed in the code on 2026-10-09).
    /// </summary>
    public static class AvatarLeftSide
    {
        static readonly HumanBodyBones[] LeftBones = { HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftEye, HumanBodyBones.LeftHand, HumanBodyBones.LeftFoot };

        /// <summary>+1 when the avatar's left is +X in the mesh, −1 when it is −X. <paramref name="how"/> says what decided it.</summary>
        public static float MeshSign(Renderer renderer, out string how)
        {
            var animator = renderer != null ? renderer.GetComponentInParent<Animator>() : null;
            if (animator != null && animator.avatar != null && animator.avatar.isHuman)
            {
                var smr = renderer as SkinnedMeshRenderer;
                Transform[] bones = smr != null ? smr.bones : null;
                Matrix4x4[] bindposes = smr != null && smr.sharedMesh != null ? smr.sharedMesh.bindposes : null;
                foreach (HumanBodyBones hbb in LeftBones)
                {
                    Transform bone;
                    try { bone = animator.GetBoneTransform(hbb); }
                    catch { continue; }
                    if (bone == null) continue;
                    float x = float.NaN;
                    int index = bones != null ? System.Array.IndexOf(bones, bone) : -1;
                    if (index >= 0 && bindposes != null && index < bindposes.Length)
                        x = bindposes[index].inverse.GetColumn(3).x;   // the bone's place in the mesh at bind
                    else if (renderer != null)
                        x = renderer.transform.InverseTransformPoint(bone.position).x;
                    if (!float.IsNaN(x) && Mathf.Abs(x) > 1e-5f)
                    {
                        how = $"the humanoid {hbb} bone is at {(x > 0f ? "+X" : "−X")}";
                        return Mathf.Sign(x);
                    }
                }
            }
            float byNames = SignFromBoneNames(renderer as SkinnedMeshRenderer, out int left, out int right);
            if (byNames != 0f)
            {
                how = $"{left} bones named left sit at {(byNames > 0f ? "+X" : "−X")} of {right} named right";
                return byNames;
            }
            how = "not a humanoid rig and no bones named by side: −X, as an FBX from Blender imports";
            return -1f;
        }

        /// <summary>The sign of (mean x of the left-named bones − mean x of the right-named ones) in the mesh at bind, or 0.</summary>
        static float SignFromBoneNames(SkinnedMeshRenderer smr, out int leftCount, out int rightCount)
        {
            leftCount = rightCount = 0;
            if (smr == null || smr.sharedMesh == null) return 0f;
            Transform[] bones = smr.bones;
            Matrix4x4[] bindposes = smr.sharedMesh.bindposes;
            LRDetectionSettings rules = LRDetectionSettings.Default;
            double leftX = 0, rightX = 0;
            for (int i = 0; i < bones.Length && i < bindposes.Length; i++)
            {
                if (bones[i] == null) continue;
                int side = SideOfName(rules, bones[i].name);
                if (side == 0) continue;
                float x = bindposes[i].inverse.GetColumn(3).x;
                if (side > 0) { leftX += x; leftCount++; }
                else { rightX += x; rightCount++; }
            }
            if (leftCount == 0 || rightCount == 0) return 0f;
            double d = leftX / leftCount - rightX / rightCount;
            return System.Math.Abs(d) > 1e-5 ? (float)System.Math.Sign(d) : 0f;
        }

        /// <summary>+1 for a left name, −1 for a right one, 0 otherwise (the rules' suffixes and prefixes; Blender's ".001" ignored).</summary>
        static int SideOfName(LRDetectionSettings rules, string name)
        {
            if (string.IsNullOrEmpty(name)) return 0;
            var cmp = rules.CaseInsensitive ? System.StringComparison.OrdinalIgnoreCase : System.StringComparison.Ordinal;
            string n = System.Text.RegularExpressions.Regex.Replace(name, @"\.\d{3}$", "");
            if (rules.SuffixPairs != null)
                foreach (var p in rules.SuffixPairs)
                {
                    if (p == null) continue;
                    if (!string.IsNullOrEmpty(p.Left) && n.EndsWith(p.Left, cmp)) return 1;
                    if (!string.IsNullOrEmpty(p.Right) && n.EndsWith(p.Right, cmp)) return -1;
                }
            if (rules.PrefixPairs != null)
                foreach (var p in rules.PrefixPairs)
                {
                    if (p == null) continue;
                    if (!string.IsNullOrEmpty(p.Left) && n.StartsWith(p.Left, cmp)) return 1;
                    if (!string.IsNullOrEmpty(p.Right) && n.StartsWith(p.Right, cmp)) return -1;
                }
            return 0;
        }
    }
}
