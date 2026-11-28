using System;
using System.Collections.Generic;
using System.Linq;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    public partial class MeshEditorSession
    {
        // ── Symmetry ▸ Pose (2.0.84) ──
        //
        // The owner's idea of 2026-10-16: on a pose that is not mirrored, the other leg shows the rest-pose
        // mirror turned by the pose difference, and a brush near the centre can reach the other leg and push
        // the clicked leg back. Make the pose itself mirrored instead, as an explicit helper that can be put
        // back: copy one side's pose to the other, or spread both legs into an A pose so trouser legs that
        // overlap past the centre line at rest come apart. The maths is Core/PoseSymmetry.cs, what may move
        // Core/PoseRig.cs, the way back Core/PoseRecord.cs.
        //
        // | Item | What it moves |
        // |---|---|
        // | Mirror Left Side to Right | Every right bone with a left partner, to the mirror of its partner (the avatar's left: bones named .L, Left, or a humanoid's Left) |
        // | Mirror Right Side to Left | The same the other way |
        // | Spread Legs 10°, 20°, 30° | Both legs back to their rest pose, then turned outward by the angle, as an exact mirror |
        // | Restore Pose | Every bone the items moved, back to how it was before the first one |
        //
        // Every item prints one Console line. Leaving edit mode puts the pose back as well.

        /// <summary>The angles the Spread Legs items offer.</summary>
        internal static readonly int[] SpreadAngles = { 10, 20, 30 };

        /// <summary>True when a Pose item has moved bones that Restore Pose can put back.</summary>
        internal static bool CanRestorePose => PoseRecord.HasRecord;

        /// <summary>Mirror the left side's pose onto the right (or the right's onto the left). Returns the Console line.</summary>
        internal string MirrorPose(bool leftToRight)
        {
            if (PoseRefused(out string refusal, out List<SkinnedMeshRenderer> edited)) return Say(refusal);
            PoseRig rig = PoseRig.Build(edited);
            string from = leftToRight ? "left" : "right", onto = leftToRight ? "right" : "left";
            if (rig.Pairs.Count == 0)
                return Say(Sentences($"[Mesh Editor] Pose: no {from} bone with a {onto} partner was found, so nothing was changed.", LeftAlone(rig)));

            var flat = new List<PoseRig.Pair>();
            Dictionary<Transform, Matrix4x4> targets = PoseSymmetry.MirrorTargets(rig.Pairs, leftToRight, flat);
            var meshOf = new Dictionary<Transform, SkinnedMeshRenderer>();
            foreach (PoseRig.Pair pair in rig.Pairs) meshOf[leftToRight ? pair.Right : pair.Left] = pair.Mesh;
            bool hadRecord = PoseRecord.HasRecord;
            PoseRecord.Add(BonesToRecord(rig, targets.Keys));
            Dictionary<Transform, Matrix4x4> placed = PlacesOf(targets.Keys);
            PoseSymmetry.ApplyParentsFirst(targets);
            List<Transform> moved = MovedSince(placed);
            PoseRecord.NoteMoved(targets.Keys);
            if (!hadRecord && moved.Count == 0) PoseRecord.Clear();   // nothing changed: nothing to put back
            AfterPoseChange();

            string leftAlone = LeftAlone(rig, null, flat, from);
            if (moved.Count == 0)
                return Say(Sentences(targets.Count == 0
                    ? "[Mesh Editor] Pose: nothing was changed."
                    : $"[Mesh Editor] Pose: every {onto} bone already mirrored its {from} partner, so no bone moved.", leftAlone));
            return Say(Sentences($"[Mesh Editor] Pose: mirrored the {from} side onto the {onto}: {Moved(rig, moved, meshOf)}.",
                                 leftAlone, Fallbacks(rig.Pairs), PutBack));
        }

        /// <summary>Both legs back to their rest pose, then turned outward by <paramref name="degrees"/>, as an exact mirror. Returns the Console line.</summary>
        internal string SpreadLegs(float degrees)
        {
            if (PoseRefused(out string refusal, out List<SkinnedMeshRenderer> edited)) return Say(refusal);
            PoseRig rig = PoseRig.Build(edited);
            List<PoseRig.Pair> legs = rig.LegPairs();
            if (legs.Count == 0)
                return Say(Sentences("[Mesh Editor] Pose: Spread Legs found no thighs with a partner (a humanoid's upper legs, or bones named "
                                   + "UpperLeg, UpLeg or Thigh for one side), so nothing was changed.", LeftAlone(rig)));

            var flat = new List<PoseRig.Pair>();
            List<PoseSymmetry.Leg> left = PoseSymmetry.SpreadLeft(rig, legs, degrees, flat);
            // Every pair whose left bone is a thigh that is spread, or hangs below one: the legs' mirror, outfit bones under the body's included.
            List<PoseRig.Pair> legPairs = rig.Pairs.Where(p => left.Any(l => p.Left.IsChildOf(l.Pair.Left))).ToList();
            var leftTargets = new Dictionary<Transform, Matrix4x4>();
            var meshOf = new Dictionary<Transform, SkinnedMeshRenderer>();
            foreach (PoseSymmetry.Leg leg in left)
                foreach (KeyValuePair<Transform, Matrix4x4> t in leg.Targets) { leftTargets[t.Key] = t.Value; meshOf[t.Key] = leg.Pair.Mesh; }
            foreach (PoseRig.Pair pair in legPairs) meshOf[pair.Right] = pair.Mesh;

            bool hadRecord = PoseRecord.HasRecord;
            List<Transform> willSet = leftTargets.Keys.Concat(legPairs.Select(p => p.Right)).Distinct().ToList();
            PoseRecord.Add(BonesToRecord(rig, willSet));
            Dictionary<Transform, Matrix4x4> placed = PlacesOf(willSet);
            PoseSymmetry.ApplyParentsFirst(leftTargets);
            // The right legs from the left ones as they now stand.
            Dictionary<Transform, Matrix4x4> rightTargets = PoseSymmetry.MirrorTargets(legPairs, leftToRight: true, flat);
            PoseSymmetry.ApplyParentsFirst(rightTargets);
            var set = new HashSet<Transform>(leftTargets.Keys);
            set.UnionWith(rightTargets.Keys);
            List<Transform> moved = MovedSince(placed);
            PoseRecord.NoteMoved(set);
            if (!hadRecord && moved.Count == 0) PoseRecord.Clear();   // nothing changed: nothing to put back
            AfterPoseChange();

            string leftAlone = LeftAlone(rig, set, flat, "left");
            List<PoseRig.Pair> spread = left.Select(l => l.Pair).ToList();
            if (spread.Count == 0) return Say(Sentences("[Mesh Editor] Pose: nothing was changed.", leftAlone));
            string legWords = string.Join("; ", spread.Select(l => $"{l.Left.name} and {l.Right.name} {ArmatureOf(rig, l.Left)}"));
            string what = $"{spread.Count} {(spread.Count == 1 ? "pair" : "pairs")} of legs ({legWords})";
            if (moved.Count == 0)
                return Say(Sentences($"[Mesh Editor] Pose: the legs already stood spread {degrees:0.#}° as an exact mirror: {what}; no bone moved.", leftAlone));
            return Say(Sentences($"[Mesh Editor] Pose: spread the legs {degrees:0.#}° (both back to their rest pose, then turned outward, as an exact mirror): "
                                 + $"{what}; {Moved(rig, moved, meshOf)}.",
                                 leftAlone, Fallbacks(legPairs), PutBack));
        }

        /// <summary>Put back every bone the Pose items moved. Returns the Console line.</summary>
        internal string RestorePose()
        {
            if (!PoseRecord.HasRecord) return Say("[Mesh Editor] Pose: nothing to restore; Symmetry ▸ Pose has not moved a bone since the last restore.");
            if (AnimationMode.InAnimationMode())
                return Say("[Mesh Editor] Pose: the Animation window is previewing, so the pose was not put back; stop the preview, then Restore Pose.");
            PoseRecord.Result result = PoseRecord.Restore();
            // Setting a prefab instance's overrides applies the instance from its prefab again; the record puts
            // back what the instance showed, and the session's working meshes are checked once more.
            if (result.OverridesRemoved + result.OverridesPutBack > 0) EditSet.KeepWorkingMeshesAfterUnityUndo();
            AfterPoseChange();
            return Say(!result.AnythingToSay
                ? "[Mesh Editor] Pose: every bone was already as before the first Symmetry ▸ Pose change; nothing needed putting back."
                : $"[Mesh Editor] Pose: put back the pose from before the first Symmetry ▸ Pose change ({result.Details()}).");
        }

        /// <summary>
        /// Leaving edit mode: Symmetry ▸ Pose is an editing helper, so the bones it moved go back, and one
        /// Console line says so. While the Animation window previews, a write would not stay (the preview puts
        /// back the values it found when it started, the helper pose), so the record is kept and the bones go
        /// back when the preview stops. Called by <see cref="Exit"/>; a failure is reported and the exit goes on.
        /// </summary>
        static void RestorePoseAtExit()
        {
            try
            {
                if (!PoseRecord.HasRecord) return;
                if (AnimationMode.InAnimationMode())
                {
                    PoseRecord.RestoreWhenPreviewEnds();
                    Debug.Log("[Mesh Editor] Pose: edit mode ended while the Animation window previews, so the bones Symmetry ▸ Pose moved "
                            + "stay posed for now (a change made during a preview does not stay); they go back when the preview stops.");
                    return;
                }
                PoseRecord.Result result = PoseRecord.Restore();
                if (!result.AnythingToSay) return;   // nothing had moved: nothing to say
                Debug.Log($"[Mesh Editor] Pose: edit mode ended, so the pose from before the first Symmetry ▸ Pose change was put back "
                        + $"({result.Details()}); Symmetry ▸ Pose is an editing helper.");
            }
            catch (Exception e)
            {
                Debug.LogError("[Mesh Editor] Pose: putting back the bones Symmetry ▸ Pose moved failed as edit mode ended; "
                             + "Restore Pose may be offered again in the next edit session.\n" + e);
            }
        }

        const string PutBack = "Pose ▸ Restore Pose puts them back; leaving edit mode does too.";

        bool PoseRefused(out string refusal, out List<SkinnedMeshRenderer> edited)
        {
            edited = new List<SkinnedMeshRenderer>();
            foreach (MeshEditOwner owner in EditSet.Owners)
                if (owner?.Renderer is SkinnedMeshRenderer smr && smr != null) edited.Add(smr);
            refusal = AnimationMode.InAnimationMode()
                ? "[Mesh Editor] Pose: the Animation window is previewing, so nothing was changed; stop the preview, then try again."
                : edited.Count == 0
                    ? "[Mesh Editor] Pose: none of the edited meshes is skinned, so there is no pose to change; nothing was changed."
                    : null;
            return refusal != null;
        }

        /// <summary>The posed display shows the new pose at once, the pose note measures again, every Scene view repaints.</summary>
        void AfterPoseChange()
        {
            EnsurePictureCurrent();
            MeasurePoseNoteAgain();
            SceneView.RepaintAll();
        }

        static string Say(string line)
        {
            Debug.Log(line);
            return line;
        }

        /// <summary>The sentences that have something to say, one space apart.</summary>
        static string Sentences(params string[] parts) => string.Join(" ", parts.Where(p => !string.IsNullOrEmpty(p)));

        /// <summary>Every bone any item may move (both sides of every pair), and the ones this item moves.</summary>
        static IEnumerable<Transform> BonesToRecord(PoseRig rig, IEnumerable<Transform> moving)
        {
            foreach (Transform bone in moving) yield return bone;
            foreach (PoseRig.Pair pair in rig.Pairs) { yield return pair.Left; yield return pair.Right; }
        }

        // ── The words ──

        static string Bones(int n) => n == 1 ? "1 bone" : n + " bones";

        /// <summary>Where each bone stands in the Scene now, to tell afterwards which ones an item moved.</summary>
        static Dictionary<Transform, Matrix4x4> PlacesOf(IEnumerable<Transform> bones)
        {
            var places = new Dictionary<Transform, Matrix4x4>();
            foreach (Transform bone in bones) if (bone != null) places[bone] = bone.localToWorldMatrix;
            return places;
        }

        /// <summary>
        /// The bones that stand somewhere else in the Scene than in <paramref name="places"/>: an item that sets a
        /// bone to where it already stands (an already mirrored pose, the same item twice) has not moved it.
        /// Float rounding (a millionth of the numbers involved) does not count.
        /// </summary>
        static List<Transform> MovedSince(Dictionary<Transform, Matrix4x4> places)
        {
            var moved = new List<Transform>();
            foreach (KeyValuePair<Transform, Matrix4x4> place in places)
            {
                if (place.Key == null) continue;
                Matrix4x4 now = place.Key.localToWorldMatrix, was = place.Value;
                float size = 1f;
                for (int i = 0; i < 16; i++) size = Mathf.Max(size, Mathf.Abs(was[i]));
                float worst = 0f;
                for (int i = 0; i < 16; i++) worst = Mathf.Max(worst, Mathf.Abs(now[i] - was[i]));
                if (worst > 1e-6f * size) moved.Add(place.Key);
            }
            return moved;
        }

        /// <summary>
        /// "in Armature": the bone's ancestor just below the avatar root (or its own top); "under Hips" when
        /// that ancestor is itself a bone (bones straight under the avatar, no armature object).
        /// </summary>
        static string ArmatureOf(PoseRig rig, Transform bone)
        {
            Transform root = rig.Roots.FirstOrDefault(r => bone.IsChildOf(r));
            Transform t = bone;
            while (t.parent != null && t.parent != root) t = t.parent;
            return (rig.Contains(t) ? "under " : "in ") + t.name;
        }

        /// <summary>
        /// "moved 6 bones: 4 in Armature (Body), 2 in Trousers_Armature (Trousers)", or "moved 2 bones in
        /// Armature (Body)": the moved bones by armature, with the meshes their mirror was measured in.
        /// </summary>
        static string Moved(PoseRig rig, ICollection<Transform> moved, Dictionary<Transform, SkinnedMeshRenderer> meshOf)
        {
            var armatures = new List<string>();
            var meshes = new Dictionary<string, List<string>>();
            var counts = new Dictionary<string, int>();
            foreach (Transform bone in moved)
            {
                string armature = ArmatureOf(rig, bone);
                string mesh = meshOf.TryGetValue(bone, out SkinnedMeshRenderer r) && r != null ? r.name : "?";
                if (!counts.ContainsKey(armature)) { armatures.Add(armature); counts[armature] = 0; meshes[armature] = new List<string>(); }
                counts[armature]++;
                if (!meshes[armature].Contains(mesh)) meshes[armature].Add(mesh);
            }
            string Words(string a) => $"{a} ({string.Join(", ", meshes[a])})";
            return armatures.Count == 1
                ? $"moved {Bones(moved.Count)} {Words(armatures[0])}"
                : $"moved {Bones(moved.Count)}: " + string.Join(", ", armatures.Select(a => $"{counts[a]} {Words(a)}"));
        }

        /// <summary>
        /// What was left alone and why, as one or two sentences. <paramref name="moved"/>: bones the item did
        /// move although they have no partner (Spread Legs puts a whole leg back to rest, a pouch bone included).
        /// <paramref name="flat"/>: pairs whose source or centre bone is scaled to zero, so there is no turn to copy.
        /// </summary>
        static string LeftAlone(PoseRig rig, ICollection<Transform> moved = null, IReadOnlyList<PoseRig.Pair> flat = null, string from = "left")
        {
            var parts = new List<string>();
            List<Transform> centre = rig.CentreBones.Where(b => moved == null || !moved.Contains(b)).ToList();
            List<Transform> unpaired = rig.Unpaired.Where(b => moved == null || !moved.Contains(b)).ToList();
            if (centre.Count > 0)
                parts.Add($"{Bones(centre.Count)} on the center line or with no side in the name ({Names(centre)})");
            if (unpaired.Count > 0)
                parts.Add($"{Bones(unpaired.Count)} named for one side with no partner ({Names(unpaired)})");
            if (flat != null && flat.Count > 0)
                parts.Add($"{flat.Count} {(flat.Count == 1 ? "pair" : "pairs")} whose {from} bone or center bone is scaled to zero, so there is no turn to mirror "
                        + $"({string.Join(", ", flat.Take(3).Select(p => p.Left.name + " / " + p.Right.name))}{(flat.Count > 3 ? ", …" : "")})");
            if (rig.NoSharedMesh.Count > 0)
                parts.Add($"{rig.NoSharedMesh.Count} left and right {(rig.NoSharedMesh.Count == 1 ? "pair" : "pairs")} that no one mesh is skinned to both of, "
                        + $"so their mirror cannot be measured ({string.Join(", ", rig.NoSharedMesh.Take(3).Select(p => p.left.name + " / " + p.right.name))}{(rig.NoSharedMesh.Count > 3 ? ", …" : "")})");
            return Sentences(parts.Count > 0 ? "Left alone: " + string.Join("; ", parts) + "." : null,
                rig.OtherRenderers == 0 ? $"No other skinned mesh was found under {string.Join(", ", rig.Roots.Select(r => r.name))}, so only the edited meshes' bones were posed." : null);
        }

        /// <summary>Said only when it was needed: pairs with no centre bone, mirrored across their mesh's own centre line.</summary>
        static string Fallbacks(IEnumerable<PoseRig.Pair> pairs)
        {
            List<PoseRig.Pair> fallback = pairs.Where(p => p.CentreFallback).ToList();
            if (fallback.Count == 0) return "";
            return $"{fallback.Count} {(fallback.Count == 1 ? "pair has" : "pairs have")} no center bone with a bind pose, so {(fallback.Count == 1 ? "it was" : "they were")} "
                 + $"mirrored across the center line of {string.Join(", ", fallback.Select(p => p.Mesh.name).Distinct())} as it is now.";
        }

        /// <summary>
        /// Up to four names, outermost first, each once, then how many more; when a name stands for more than one
        /// bone (a body's Hips and an outfit's), it says so, so the names agree with the count before them.
        /// </summary>
        static string Names(List<Transform> bones)
        {
            List<IGrouping<string, Transform>> groups = bones.OrderBy(PoseRig.Depth).GroupBy(b => b.name).ToList();
            string shown = string.Join(", ", groups.Take(4).Select(g => g.Key));
            if (groups.Count > 4) shown += $" and {groups.Count - 4} more";
            if (groups.Count == bones.Count) return shown;
            int each = groups[0].Count();
            return groups.All(g => g.Count() == each)
                ? $"{shown}; {each} bones carry each name"
                : $"{shown}; some names stand for more than one bone";
        }
    }
}
