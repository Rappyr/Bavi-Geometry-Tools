using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE TEST POSES (2.1.0): code-made poses and short loops for Weight Transfer's viewer, which bakes the body and the
    /// clothing on a hidden skeleton copy (<see cref="SkeletonCopy"/>) and shows where the clothing ends up inside the
    /// body. The owner: "A common area of interest for users is breasts, butt/Hip, Legs when scaling. The breast area is
    /// the most common area of clipping", because systems like MarshmallowPB squish the breasts by scaling their bones.
    ///
    /// Rotation tests come first, then scale tests. Every turn is measured in the avatar's own frame (the Animator's
    /// forward and up, else from the hips, head and legs), so it works the same from a T-pose or an A-pose.
    ///
    /// | Pose | Group | Bones touched | Amount at the full pose |
    /// |---|---|---|---|
    /// | Arms down | Rotation | Upper arms | Aimed 70° below level |
    /// | Arms forward | Rotation | Upper arms | Aimed forward, 10° out to the side |
    /// | Arms up | Rotation | Upper arms | Aimed 65° above level |
    /// | Torso bend forward | Rotation | Spine, chest, upper chest | 50° forward in all |
    /// | Torso twist | Rotation | Spine, chest, upper chest | Swings 40° left and right in all |
    /// | Sit | Rotation | Upper and lower legs | Thighs forward and level, 6° apart; shins straight down |
    /// | Squat | Rotation | Upper and lower legs, spine, chest | Thighs 15° above level and 25° apart; shins back 30°; torso 25° forward |
    /// | Knees bend | Rotation | Lower legs | Both knees from straight to 150° and back over 6 s, smoothly, nothing else moving (2026-11-18, the owner: test the knee alone); Check Clipping looks at every 2° of the bend |
    /// | Kick | Rotation | Right upper and lower leg | The leg straight, 15° above level |
    /// | Legs together | Rotation | Upper legs | Straight down, 4° inward (the thighs press together) |
    /// | Walk | Rotation | Upper and lower legs, upper arms | Arms 75° down; legs swing 28°, knees bend up to 45°, arms swing 20° |
    /// | Breasts bounce | Rotation | Breast bones | Swing 12° up and down |
    /// | Breasts squished | Scale | Breast bones | 0.6 along the body's forward axis, 1.15 across; pressed in by 15% of their length |
    /// | Breasts pushed up | Scale | Breast bones | Turned up 15°, moved up 15% and inward 10% of their length; 0.9 across |
    /// | Breasts larger | Scale | Breast bones | 1.6 every way (1.3 until the eighteenth round) |
    /// | Butt squished | Scale | Butt bones | 0.65 along the body's forward axis, 1.12 across; pressed in by 10% of their length |
    /// | Butt larger | Scale | Butt bones | 1.6 every way (1.3 before) |
    /// | Thighs thicker | Scale | Upper legs (the lower legs kept as they were) | 1.4 across the thigh (1.25 before) |
    /// | Legs thicker | Scale | Upper and lower legs (the feet kept) | 1.35 across each (1.2 before) |
    /// | Full range of motion | Rotation | Every joint both ways, two at a time, 1.5 s each, as far as a supple body goes (nineteenth round as Range of motion, it replaced the twelve Joints tests; twenty-second round an Extreme version beside it; twenty-third round the one loop, the owner: "replace the normal range ... with the extreme version ... just call it a full range motion test"; the hand-rotation build added the upper arms' swing, the toes, the ankles' roll, the wrists, the forearms' twist, the fingers and the head) | Thighs 100° forward, 40° back, 55° apart; spine 60° forward, twisted 60°; arms twisted 80°; knees and elbows 140°; upper arms 80° up, 70° down, forward and behind; wrists 70° both ways; head nods 50°, turns 70° |
    /// | Hands bend and turn | Rotation | Lower arms and hands (2.1.0, hand-rotation build) | The hands bend 70° toward the palm and 70° back, turn 20° toward the thumb and 35° toward the little finger, and the forearms twist 80° each way (half in the lower arm, half in the hand) |
    /// | Legs spread, forward and back | Rotation | Upper legs | 30° apart, then 35° forward and back |
    /// | Fist | Rotation | Every finger joint (2.1.0, glove-finger build) | Fingers bent 85°, 100° and 65° toward the palm; the thumb turned 25° across it and bent 25°, 45° and 50° toward the palm and the little finger |
    /// | Fingers spread | Rotation | Each finger's first joint | Index 15° toward the thumb, ring 10° and little finger 22° the other way, the thumb 30° out; the middle finger stays |
    /// | Fingers curl one at a time | Rotation | Every finger joint, one finger at a time | Each finger to its fist and back alone, thumb to little finger, 1 s each |
    /// | Sit and squish | Scale | Sit, then the thighs flattened (0.85 up and down, 1.15 sideways) and the butt pressed (0.7 up and down) | |
    ///
    /// Bone names, checked on the owner's test avatars (Airi, Lime, Chocolat, Milltina, Liloumois, Shinano, Beryl):
    ///
    /// | Bones | Found by |
    /// |---|---|
    /// | Hips, spine, chest, arms, legs | <see cref="SkeletonCopy.Human"/> (the Animator when humanoid), else the usual names with any of "._ " between the words (Upper_leg_L, Lower_Leg.R, Knee_L, leg_L) |
    /// | Breast bones | The topmost bone of each chain under the chest whose name holds breast, bust, boob, oppai or starts with mune: breast_L (Airi), Breast_L_Root (Lime, Chocolat), Breast_L (Milltina), Breast_L_01 (Liloumois), Breast_root.L (Shinano), Oppai1_L (Beryl) |
    /// | Fingers | The humanoid Animator's finger bones; else, under each hand (Hand_L, Left wrist, …), the shallowest bone whose name holds thumb, index, middle, ring or little (pinky), and down its chain. A hand needs two fingers of two joints. Its palm is measured from its own knuckles (the side the fingers curl to) |
    /// | Butt bones | The topmost bone of each chain under the hips whose name holds butt, buttock, oshiri, or is Hip_L / Hips_L and the like: Hips_L (Airi, Beryl), Butt_L (Milltina), Butt.L (Shinano), Buttock_L_01 (Liloumois) |
    ///
    /// A breast or butt bone never holds a leg, an arm, the neck or the spine, so a rig that names its thigh Hip_L is safe.
    /// </summary>
    public static class TestPoses
    {
        const string Rotation = TestPose.RotationGroup;
        const string ScaleGroup = TestPose.ScaleGroup;

        static readonly TestPose[] _all =
        {
            new TestPose("Arms down", Rotation, 4f,
                "Upper arms turned to 70° below level: tests the shoulders, the armpits and the sides of the chest.",
                HasArms, (r, p) => ArmsTo(r, Envelope(p), -70f, 0f)),
            new TestPose("Arms forward", Rotation, 4f,
                "Upper arms turned to point forward: tests the shoulders, the upper back and the chest between the arms.",
                HasArms, (r, p) => ArmsTo(r, Envelope(p), 0f, 80f)),
            new TestPose("Arms up", Rotation, 4f,
                "Upper arms raised to 65° above level: tests the shoulders, the armpits and how high the top rides up.",
                HasArms, (r, p) => ArmsTo(r, Envelope(p), 65f, 0f)),
            new TestPose("Torso bend forward", Rotation, 4f,
                "Spine, chest and upper chest bent 50° forward in all: tests the belly, the waist and the back of the top and skirt.",
                HasTorso, (r, p) => BendTorso(r, 50f * Envelope(p))),
            new TestPose("Torso twist", Rotation, 4f,
                "Spine, chest and upper chest twisted 40° to each side in turn: tests the waist and the belly.",
                HasTorso, (r, p) => TwistTorso(r, 40f * Mathf.Sin(2f * Mathf.PI * p))),
            new TestPose("Sit", Rotation, 4f,
                "Thighs turned forward to level, knees bent so the shins point down: tests the butt, the hips, the crotch and the backs of the knees.",
                HasLegs, (r, p) => Sit(r, Envelope(p))),
            new TestPose("Squat", Rotation, 4f,
                "A deep squat: thighs 15° above level and 25° apart, shins back, torso 25° forward: tests the butt, the crotch and the knees at their most bent.",
                HasLegsAndTorso, (r, p) => Squat(r, Envelope(p))),
            // 2026-11-18, the owner: test the knee alone ("simplify the testing to a knee bending animation").
            new TestPose(KneesBendName, Rotation, KneesBendSeconds,
                "Both knees bend slowly from straight to 150° and back, nothing else moving: tests the backs and fronts of the knees.",
                HasLegs, (r, p) => KneesBend(r, KneesBendAt(p))),
            new TestPose("Kick", Rotation, 4f,
                "The right leg kicked straight forward to 15° above level: tests the back of the thigh, the butt and a skirt's hem.",
                HasLegs, (r, p) => Kick(r, Envelope(p))),
            new TestPose("Legs together", Rotation, 4f,
                "Thighs turned straight down and 4° inward, so the inner thighs press together: tests the inner thighs and the crotch.",
                HasLegs, (r, p) => LegsTogether(r, Envelope(p))),
            new TestPose("Walk", Rotation, 1.2f,
                "A walking loop: arms 75° down, legs swing 28° forward and back with the knees bending up to 45°, arms swing 20°.",
                HasArmsAndLegs, (r, p) => Walk(r, p)),
            new TestPose("Breasts bounce", Rotation, 1f,
                "The breast bones swing 12° up and down, as physics bones do when moving: tests the top of the chest and under the breasts.",
                HasBreasts, (r, p) => BreastsBounce(r, 12f * Mathf.Sin(2f * Mathf.PI * p))),
            new TestPose(RangeOfMotionName, Rotation, 16.5f,
                "Every joint both ways in one loop, two at a time, 1.5 s each, as far as a supple body goes: 0 s spine 60° forward and " +
                "35° back with the thighs 100° forward and 40° back; 1.5 s spine sideways with the thighs 55° out and 15° in; 3 s spine " +
                "turned 60° and thighs twisted 50°; 4.5 s shoulders up and down with the knees bending 140°; 6 s shoulders forward and " +
                "back with the ankles; 7.5 s upper arms twisted 80° with the legs spread and swinging; 9 s elbows bend 140°; 10.5 s " +
                "upper arms 80° up and 70° down with the toes; 12 s upper arms forward and behind with the ankles rolling in and out; " +
                "13.5 s wrists bend 70° both ways, the fingers close and spread, the head nods; 15 s forearms twist 80°, wrists turn " +
                "side to side, the head turns 70° and tilts.",
                HasEverything, RangeOfMotion),
            new TestPose("Legs spread, forward and back", Rotation, 4f,
                "The legs spread 30° apart, then swing 35° forward and back while spread (the owner's test): tests the inner thighs, the crotch and shoe soles that touch.",
                HasLegs, (r, p) => SpreadAndSwing(r, p)),
            // 2.1.0, hand-rotation build (the owner: "Add a motion test for the hand rotation").
            new TestPose(HandsName, Rotation, 4.5f,
                "The wrists, one move at a time (1.5 s each): the hands bend 70° toward the palm and 70° back, then turn 20° toward " +
                "the thumb and 35° toward the little finger, then the forearms twist 80° each way (half in the lower arm, half in the " +
                "hand): tests gloves, sleeve cuffs, bracelets and wristbands.",
                HasHands, (r, p) => HandsBendAndTurn(r, p)),
            // 2.1.0, glove-finger build (the owner: "Add finger poses", to check gloves by eye; page 45, question 6).
            new TestPose("Fist", Rotation, 3f,
                "Both hands close into fists: each finger's joints bend 85°, 100° and 65° toward the palm, the thumb folds over them: " +
                "tests gloves at the knuckles and between the fingers, and rings.",
                HasFingers, (r, p) => Fingers(r, Envelope(p), 0f)),
            new TestPose("Fingers spread", Rotation, 3f,
                "The fingers spread apart in the palm's plane (index 15° toward the thumb, ring 10° and little finger 22° the other " +
                "way, the thumb 30° out): tests the glove between the fingers, where it webs when a finger takes the next one's weights.",
                HasFingers, (r, p) => Fingers(r, 0f, Envelope(p))),
            new TestPose(FingersInTurnName, Rotation, 5f,
                "Each finger curls into the palm and back alone, one after another (thumb, index, middle, ring, little finger, 1 s each): " +
                "a glove finger that moves with its neighbor, or stays when its own finger curls, has the wrong finger's weights.",
                HasFingers, (r, p) => FingersInTurn(r, p)),
            new TestPose("Breasts squished", ScaleGroup, 2f,
                "The breast bones scaled to 0.6 along the body's forward axis and 1.15 across, and pressed in, then let go, as MarshmallowPB does when touched.",
                HasBreasts, (r, p) => BreastsSquished(r, Envelope(p))),
            new TestPose("Breasts pushed up", ScaleGroup, 3f,
                "The breast bones turned up 15°, moved up and toward the middle, and narrowed to 0.9, as by a push-up top: tests the neckline and the top of the chest.",
                HasBreasts, (r, p) => BreastsPushedUp(r, Envelope(p))),
            new TestPose("Breasts larger", ScaleGroup, 3f,
                "The breast bones scaled to 1.6 every way: tests the whole chest of the top.",
                HasBreasts, (r, p) => ScaleAll(r, r.Breasts, 1f + 0.6f * Envelope(p))),
            new TestPose("Butt squished", ScaleGroup, 2f,
                "The butt bones scaled to 0.65 along the body's forward axis and 1.12 across, and pressed in, then let go: tests the seat of skirts, shorts and tights.",
                HasButt, (r, p) => ButtSquished(r, Envelope(p))),
            new TestPose("Butt larger", ScaleGroup, 3f,
                "The butt bones scaled to 1.6 every way: tests the seat of skirts, shorts and tights.",
                HasButt, (r, p) => ScaleAll(r, r.Butt, 1f + 0.6f * Envelope(p))),
            new TestPose("Thighs thicker", ScaleGroup, 3f,
                "The upper legs scaled to 1.4 across the thigh (not along it); the lower legs are kept as they were: tests tights, shorts and thigh straps.",
                HasLegs, (r, p) => ThighsThicker(r, 1f + 0.4f * Envelope(p))),
            new TestPose("Legs thicker", ScaleGroup, 3f,
                "The upper and lower legs each scaled to 1.35 across (not along); the feet are kept as they were: tests tights, socks and boots.",
                HasLegs, (r, p) => LegsThicker(r, 1f + 0.35f * Envelope(p))),
            new TestPose("Sit and squish", ScaleGroup, 4f,
                "Sit, then the thighs flattened (0.85 up and down, 1.15 sideways) and the butt bones pressed (0.7 up and down), as on a seat.",
                HasLegs, (r, p) => SitAndSquish(r, Envelope(p))),
        };

        /// <summary>Every test pose, rotation tests first, then scale tests.</summary>
        public static IReadOnlyList<TestPose> All => _all;

        /// <summary>
        /// The Full range of motion loop's name (the viewer's quick button finds it by this). Range of motion until the
        /// twenty-third round, beside an Extreme range of motion; the owner kept the extreme angles under this name.
        /// </summary>
        public const string RangeOfMotionName = "Full range of motion";

        /// <summary>Whether <paramref name="pose"/> is the Full range of motion loop (its <see cref="RangeOfMotionMoves"/>, 1.5 s each).</summary>
        public static bool IsRangeOfMotion(TestPose pose) => pose != null && pose.Name == RangeOfMotionName;

        /// <summary>The Full range of motion loop's moves, one per 1.5 s, in the loop's order (the viewer names the one playing).</summary>
        public static readonly string[] RangeOfMotionMoves =
        {
            "spine and thighs forward and back", "spine sideways, thighs out and in", "spine and thighs twist",
            "shoulders up and down, knees bend", "shoulders forward and back, ankles up and down",
            "upper arms twist, legs spread and swing", "elbows bend",
            // 2.1.0, hand-rotation build: the joints no move turned until then, added after the first seven so their times stay.
            "upper arms up and down, toes up and down", "upper arms forward and behind, ankles roll in and out",
            "wrists bend, fingers close and spread, head nods", "forearms twist, wrists side to side, head turns and tilts",
        };

        /// <summary>The length of one move of a Range of motion loop, in seconds.</summary>
        public const float RangeOfMotionMoveSeconds = 1.5f;

        /// <summary>The finger test that curls each finger alone (2.1.0, glove-finger build); the viewer names the finger moving.</summary>
        public const string FingersInTurnName = "Fingers curl one at a time";

        /// <summary>Its fingers in the order they curl, one a second.</summary>
        public static readonly string[] FingersInTurnMoves = { "thumb", "index finger", "middle finger", "ring finger", "little finger" };

        /// <summary>The length of one move of <see cref="FingersInTurnName"/>, in seconds.</summary>
        public const float FingerMoveSeconds = 1f;

        /// <summary>The wrist test (2.1.0, hand-rotation build); the viewer names the move playing.</summary>
        public const string HandsName = "Hands bend and turn";

        /// <summary>Its moves in order, 1.5 s each.</summary>
        public static readonly string[] HandsMoves = { "hands bend up and down", "hands turn side to side", "forearms twist" };

        /// <summary>The length of one move of <see cref="HandsName"/>, in seconds.</summary>
        public const float HandMoveSeconds = 1.5f;

        /// <summary>The knee test (2026-11-18): both knees, straight to <see cref="KneesBendMost"/> and back over <see cref="KneesBendSeconds"/>.</summary>
        public const string KneesBendName = "Knees bend";
        public const float KneesBendSeconds = 6f, KneesBendMost = 150f;

        /// <summary>The knees' bend at <paramref name="phase"/> (0 to 1 over the loop): straight at the ends, the most at the middle, smooth.</summary>
        public static float KneesBendAt(float phase) => KneesBendMost * 0.5f * (1f - Mathf.Cos(2f * Mathf.PI * phase));

        /// <summary>The time in the loop's first half at which the knees are bent by <paramref name="degrees"/>.</summary>
        public static float KneesBendTime(float degrees) =>
            KneesBendSeconds * Mathf.Acos(Mathf.Clamp(1f - 2f * degrees / KneesBendMost, -1f, 1f)) / (2f * Mathf.PI);

        /// <summary>
        /// Where the viewer shows a test when it is picked: its middle, where most hold their full pose; Hands bend and turn at
        /// its first move's full bend toward the palm (its middle is the still moment between two moves).
        /// </summary>
        public static float ShowAt(TestPose pose)
        {
            if (pose == null) return 0f;
            return pose.Name == HandsName ? 0.25f * HandMoveSeconds : pose.Seconds * 0.5f;
        }

        /// <summary>A loop made of moves: its moves in order and the length of each; false for any other test.</summary>
        static bool MovesOf(TestPose pose, out string[] moves, out float every)
        {
            moves = null;
            every = 0f;
            if (pose == null) return false;
            if (IsRangeOfMotion(pose)) { moves = RangeOfMotionMoves; every = RangeOfMotionMoveSeconds; }
            else if (pose.Name == FingersInTurnName) { moves = FingersInTurnMoves; every = FingerMoveSeconds; }
            else if (pose.Name == HandsName) { moves = HandsMoves; every = HandMoveSeconds; }
            return moves != null;
        }

        /// <summary>
        /// The length of each move of a loop made of moves (Full range of motion, Fingers curl one at a time, Hands bend and
        /// turn), for the viewer's ticks on its time line and Check Clipping's moments; 0 for any other test.
        /// </summary>
        public static float MoveSeconds(TestPose pose) => MovesOf(pose, out _, out float every) ? every : 0f;

        /// <summary>
        /// The moments Check Clipping looks at for a loop made of moves: the start once (the transfer pose), then each move at a
        /// quarter, a half and three quarters of the way (both peaks of a move that swings both ways, the peak of one that bends
        /// once): 34 for Full range of motion. Knees bend: every 2° of its bend, 76. Null for any other test, which the viewer checks about four times a second. (A
        /// review: four a move from its start checked the transfer pose at every move's start and middle, 19 of 44 bakes.)
        /// </summary>
        public static float[] CheckMoments(TestPose pose)
        {
            // Knees bend: every 2° of the bend on the way down (the way back up passes the same poses), 76 moments.
            if (pose != null && pose.Name == KneesBendName)
            {
                var bend = new float[(int)(KneesBendMost / 2f) + 1];
                for (int i = 0; i < bend.Length; i++) bend[i] = KneesBendTime(2f * i);
                return bend;
            }
            if (!MovesOf(pose, out string[] moves, out float every)) return null;
            var times = new float[1 + 3 * moves.Length];
            for (int m = 0; m < moves.Length; m++)
                for (int q = 0; q < 3; q++) times[1 + 3 * m + q] = (m + 0.25f * (q + 1)) * every;
            return times;
        }

        /// <summary>How many moves a loop made of moves has; 0 for any other test.</summary>
        public static int MoveCount(TestPose pose) => MovesOf(pose, out string[] moves, out _) ? moves.Length : 0;

        /// <summary>
        /// The move of a loop made of moves at <paramref name="seconds"/>, with its times ("4.5–6 s: shoulders up and down, knees
        /// bend", "2–3 s: middle finger"); null for any other test.
        /// </summary>
        public static string MoveAt(TestPose pose, float seconds)
        {
            if (!MovesOf(pose, out string[] moves, out float every)) return null;
            // Clamped at the track's end (a review: wrapped, Fingers curl one at a time's 5 s named the thumb).
            int k = Mathf.Clamp(Mathf.FloorToInt(seconds / every + 1e-4f), 0, moves.Length - 1);
            return $"{k * every:0.#}–{(k + 1) * every:0.#} s: {moves[k]}";
        }

        /// <summary>The finger tests' names (the viewer frames a hand when one is picked).</summary>
        static readonly string[] FingerTestNames = { "Fist", "Fingers spread", FingersInTurnName };

        /// <summary>Whether <paramref name="pose"/> moves only the fingers (Fist, Fingers spread, Fingers curl one at a time).</summary>
        public static bool MovesFingers(TestPose pose) => pose != null && System.Array.IndexOf(FingerTestNames, pose.Name) >= 0;

        /// <summary>Whether <paramref name="pose"/> moves only the hands (the finger tests and Hands bend and turn): the viewer frames a hand.</summary>
        public static bool MovesHands(TestPose pose) => MovesFingers(pose) || (pose != null && pose.Name == HandsName);

        /// <summary>Whether <paramref name="pose"/> is Fingers spread, which is best seen from above (the palm's plane).</summary>
        public static bool IsSpread(TestPose pose) => pose != null && pose.Name == "Fingers spread";

        /// <summary>
        /// A box round the first hand of <paramref name="copy"/> (the avatar's left when it has one) and its fingers as the copy
        /// stands now, with room round it: the viewer frames it when a finger test is picked. False without fingers.
        /// </summary>
        public static bool TryHandBox(SkeletonCopy copy, out Bounds box) => TryHandBox(copy, false, out box);

        /// <summary>
        /// As <see cref="TryHandBox(SkeletonCopy, out Bounds)"/>; with <paramref name="bending"/> (Hands bend and turn) the box
        /// has room for the hand bent every way about the wrist, and a hand without fingers is boxed by its own bones.
        /// </summary>
        public static bool TryHandBox(SkeletonCopy copy, bool bending, out Bounds box)
        {
            box = default;
            List<Hand> hands = HandsOf(copy);
            Transform wristBone;
            if (hands.Count == 0)
            {
                if (!bending) return false;
                wristBone = Bone(copy, HumanBodyBones.LeftHand);
                if (wristBone == null) wristBone = Bone(copy, HumanBodyBones.RightHand);
                if (wristBone == null) return false;
                box = new Bounds(wristBone.position, Vector3.zero);
                foreach (Transform t in wristBone.GetComponentsInChildren<Transform>(true)) box.Encapsulate(t.position);
            }
            else
            {
                Hand h = hands[0];
                wristBone = h.Bone;
                box = new Bounds(h.Bone.position, Vector3.zero);
                foreach (Transform[] finger in h.Fingers)
                    if (finger != null)
                        foreach (Transform j in finger)
                        {
                            box.Encapsulate(j.position);
                            // The fingertip lies past the last joint: as far again as the joint before it.
                            if (j == finger[finger.Length - 1] && finger.Length >= 2) box.Encapsulate(j.position + (j.position - finger[finger.Length - 2].position));
                        }
            }
            if (bending)
            {
                // Bent about the wrist, the fingertips sweep a ball round it as long as the hand.
                Vector3 wrist = wristBone.position;
                float reach = 0f;
                foreach (Vector3 corner in Corners(box)) reach = Mathf.Max(reach, (corner - wrist).magnitude);
                // A hand with no bones under it (a mitten) is boxed as long as two thirds of its forearm (a review: a 4 cm box).
                if (wristBone.parent != null) reach = Mathf.Max(reach, 0.66f * (wrist - wristBone.parent.position).magnitude);
                reach = Mathf.Max(reach, 0.08f);
                box = new Bounds(wrist, Vector3.one * (2f * reach));
            }
            box.Expand(0.04f);
            return true;
        }

        static IEnumerable<Vector3> Corners(Bounds b)
        {
            for (int i = 0; i < 8; i++)
                yield return b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f));
        }

        // ---------------------------------------------------------------------------------------------------------
        // Bone finding
        // ---------------------------------------------------------------------------------------------------------

        // Names with any of "._ " between the words, for rigs without a humanoid Animator. SkeletonCopy.Human tries its
        // own patterns first.
        static readonly Dictionary<HumanBodyBones, string> MoreNames = new Dictionary<HumanBodyBones, string>
        {
            { HumanBodyBones.Chest, @"^(chest|upper[._ ]?chest|spine[._ ]?0?2)$" },
            { HumanBodyBones.LeftUpperLeg, @"^(left[._ ]?(upper[._ ]?)?leg|(upper[._ ]?)?leg[._ ]?(l|left)|thigh[._ ]?(l|left)|left[._ ]?thigh|l[._ ]?thigh|left[._ ]?up[._ ]?leg)$" },
            { HumanBodyBones.RightUpperLeg, @"^(right[._ ]?(upper[._ ]?)?leg|(upper[._ ]?)?leg[._ ]?(r|right)|thigh[._ ]?(r|right)|right[._ ]?thigh|r[._ ]?thigh|right[._ ]?up[._ ]?leg)$" },
            { HumanBodyBones.LeftLowerLeg, @"^(left[._ ]?(knee|lower[._ ]?leg|calf|shin)|(knee|lower[._ ]?leg|calf|shin)[._ ]?(l|left))$" },
            { HumanBodyBones.RightLowerLeg, @"^(right[._ ]?(knee|lower[._ ]?leg|calf|shin)|(knee|lower[._ ]?leg|calf|shin)[._ ]?(r|right))$" },
            { HumanBodyBones.LeftFoot, @"^(left[._ ]?(foot|ankle)|(foot|ankle)[._ ]?(l|left))$" },
            { HumanBodyBones.RightFoot, @"^(right[._ ]?(foot|ankle)|(foot|ankle)[._ ]?(r|right))$" },
            { HumanBodyBones.LeftUpperArm, @"^(left[._ ]?(upper[._ ]?)?arm|(upper[._ ]?)?arm[._ ]?(l|left))$" },
            { HumanBodyBones.RightUpperArm, @"^(right[._ ]?(upper[._ ]?)?arm|(upper[._ ]?)?arm[._ ]?(r|right))$" },
            { HumanBodyBones.LeftLowerArm, @"^(left[._ ]?(elbow|lower[._ ]?arm|fore[._ ]?arm)|(elbow|lower[._ ]?arm|fore[._ ]?arm)[._ ]?(l|left))$" },
            { HumanBodyBones.RightLowerArm, @"^(right[._ ]?(elbow|lower[._ ]?arm|fore[._ ]?arm)|(elbow|lower[._ ]?arm|fore[._ ]?arm)[._ ]?(r|right))$" },
            { HumanBodyBones.LeftShoulder, @"^(left[._ ]?shoulder|shoulder[._ ]?(l|left))$" },
            { HumanBodyBones.RightShoulder, @"^(right[._ ]?shoulder|shoulder[._ ]?(r|right))$" },
            // 2.1.0, glove-finger build: the hands, under which the finger tests find the fingers by name on a rig without a
            // humanoid Animator (HandsOf).
            { HumanBodyBones.LeftHand, @"^(left[._ ]?(hand|wrist)|(hand|wrist)[._ ]?(l|left))$" },
            { HumanBodyBones.RightHand, @"^(right[._ ]?(hand|wrist)|(hand|wrist)[._ ]?(r|right))$" },
            // 2.1.0, hand-rotation build: Full range of motion bends the toes and turns the head.
            { HumanBodyBones.LeftToes, @"^(left[._ ]?toes?|toes?[._ ]?(l|left)|l[._ ]?toes?)$" },
            { HumanBodyBones.RightToes, @"^(right[._ ]?toes?|toes?[._ ]?(r|right)|r[._ ]?toes?)$" },
            { HumanBodyBones.Neck, @"^(neck[._ ]?0?1?)$" },
            { HumanBodyBones.Head, @"^(head[._ ]?0?1?)$" },
        };

        static readonly Dictionary<HumanBodyBones, string> HandNames = new Dictionary<HumanBodyBones, string>
        {
            { HumanBodyBones.LeftHand, @"^(left[._ ]?hand|hand[._ ]?(l|left))$" },
            { HumanBodyBones.RightHand, @"^(right[._ ]?hand|hand[._ ]?(r|right))$" },
        };

        const RegexOptions NameOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

        /// <summary>Breast bone names: breast_L, Breast_L_Root, Breast_root.L, Breast_L_01, Bust, Boob, Oppai1_L, Mune_L.</summary>
        internal static readonly Regex BreastName = new Regex(@"breast|bust|boob|oppai|^mune([._ ]|$)", NameOptions);

        /// <summary>Butt bone names: Butt_L, Butt.L, Buttock_L_01, Oshiri_L, Hips_L, Hip.R, Left_Hip (never Button).</summary>
        internal static readonly Regex ButtName = new Regex(
            @"butt(?!on)|oshiri|^shiri([._ ]|$)|^hips?[._ ]?(l|r|left|right)([._ \d]|$)|^(left|right)[._ ]?(hips?|butt)$", NameOptions);

        /// <summary>The copy of a humanoid bone: <see cref="SkeletonCopy.Human"/>, else its usual names with any separators.</summary>
        internal static Transform Bone(SkeletonCopy copy, HumanBodyBones bone)
        {
            if (copy == null) return null;
            if (copy.BoneCache.TryGetValue(bone, out Transform known)) return known;
            Transform t = copy.Human(bone);
            // A hand by its hand names first: a "Wrist_L" helper above "Hand_L" is not the hand (a review).
            if (t == null && HandNames.TryGetValue(bone, out string hand)) t = copy.FindByName(hand);
            if (t == null && MoreNames.TryGetValue(bone, out string pattern)) t = copy.FindByName(pattern);
            copy.BoneCache[bone] = t;
            return t;
        }

        /// <summary>
        /// The topmost bone of each breast chain: under the chest (else the spine), named like a breast, its parent not, and
        /// holding no neck, shoulder or arm (and not inside one).
        /// </summary>
        internal static List<Transform> BreastRoots(SkeletonCopy copy)
        {
            if (copy?.BreastCache != null) return copy.BreastCache;
            Transform torso = Bone(copy, HumanBodyBones.Chest);
            if (torso == null) torso = Bone(copy, HumanBodyBones.Spine);
            List<Transform> roots = Roots(copy, torso, BreastName, HumanBodyBones.Neck, HumanBodyBones.Head, HumanBodyBones.LeftShoulder,
                HumanBodyBones.RightShoulder, HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm);
            if (copy != null) copy.BreastCache = roots;
            return roots;
        }

        /// <summary>
        /// The topmost bone of each butt chain: under the hips, named like a butt bone, its parent not, and holding no leg or
        /// spine (and not inside one).
        /// </summary>
        internal static List<Transform> ButtRoots(SkeletonCopy copy)
        {
            if (copy?.ButtCache != null) return copy.ButtCache;
            List<Transform> roots = Roots(copy, Bone(copy, HumanBodyBones.Hips), ButtName, HumanBodyBones.Spine, HumanBodyBones.LeftUpperLeg,
                HumanBodyBones.RightUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg);
            if (copy != null) copy.ButtCache = roots;
            return roots;
        }

        static List<Transform> Roots(SkeletonCopy copy, Transform under, Regex name, params HumanBodyBones[] notThese)
        {
            var roots = new List<Transform>();
            if (copy == null || under == null) return roots;
            var stops = new List<Transform>();
            foreach (HumanBodyBones b in notThese)
            {
                Transform t = Bone(copy, b);
                if (t != null) stops.Add(t);
            }
            foreach (Transform c in copy.Copies)
            {
                if (c == null || !name.IsMatch(c.name) || !IsBelow(c, under)) continue;
                if (c.parent != null && name.IsMatch(c.parent.name)) continue;   // inside a chain: its top is the root
                bool clash = false;
                foreach (Transform s in stops)
                    if (s == c || IsBelow(c, s) || IsBelow(s, c)) { clash = true; break; }
                if (!clash) roots.Add(c);
            }
            return roots;
        }

        // ── The fingers (2.1.0, glove-finger build) ──

        /// <summary>
        /// One hand of the copy: its bone, its side (−1 left, +1 right), and per finger (0 thumb, 1 index, 2 middle, 3 ring,
        /// 4 little) its joints from the hand outward (two or three), or null where the hand has no such finger.
        /// </summary>
        internal sealed class Hand
        {
            public Transform Bone;
            public float Side;
            public readonly Transform[][] Fingers = new Transform[5][];
        }

        static readonly HumanBodyBones[,] FingerJoints =
        {
            { HumanBodyBones.LeftThumbProximal, HumanBodyBones.LeftThumbIntermediate, HumanBodyBones.LeftThumbDistal },
            { HumanBodyBones.LeftIndexProximal, HumanBodyBones.LeftIndexIntermediate, HumanBodyBones.LeftIndexDistal },
            { HumanBodyBones.LeftMiddleProximal, HumanBodyBones.LeftMiddleIntermediate, HumanBodyBones.LeftMiddleDistal },
            { HumanBodyBones.LeftRingProximal, HumanBodyBones.LeftRingIntermediate, HumanBodyBones.LeftRingDistal },
            { HumanBodyBones.LeftLittleProximal, HumanBodyBones.LeftLittleIntermediate, HumanBodyBones.LeftLittleDistal },
            { HumanBodyBones.RightThumbProximal, HumanBodyBones.RightThumbIntermediate, HumanBodyBones.RightThumbDistal },
            { HumanBodyBones.RightIndexProximal, HumanBodyBones.RightIndexIntermediate, HumanBodyBones.RightIndexDistal },
            { HumanBodyBones.RightMiddleProximal, HumanBodyBones.RightMiddleIntermediate, HumanBodyBones.RightMiddleDistal },
            { HumanBodyBones.RightRingProximal, HumanBodyBones.RightRingIntermediate, HumanBodyBones.RightRingDistal },
            { HumanBodyBones.RightLittleProximal, HumanBodyBones.RightLittleIntermediate, HumanBodyBones.RightLittleDistal },
        };

        /// <summary>
        /// The fingers' words, for a rig without a humanoid Animator (Index_Proximal_L, IndexProximal.L, HandIndex1_L,
        /// LeftHandRing1, J_Bip_L_Index1, thumb_01_l): at the start of a word, or right after hand, left, right or finger, so
        /// "ring" is never Spring, String or Earring (a review).
        /// </summary>
        static readonly Regex[] FingerWords = { Word("thumb"), Word("index|pointer"), Word("middle"), Word("ring"), Word("little|pinky|pinkie") };

        static Regex Word(string words) => new Regex($@"(?<![a-z])({words})|(?<=hand|left|right|finger)({words})", NameOptions);

        /// <summary>Bones under the hand that are not finger joints: accessories, twist and helper bones, metacarpals, tips.</summary>
        static readonly Regex NotAJoint = new Regex(@"acc|jewel|ornament|twist|helper|nail|metacarpal|(?<![a-z])end$|[._ ]end([._ ]|$)", NameOptions);

        /// <summary>
        /// The copy's hands with at least two fingers of two joints each: the fingers from the humanoid Animator, else by their
        /// words under the hand (the shallowest bone named so, then down its chain). Found once per copy.
        /// </summary>
        internal static List<Hand> HandsOf(SkeletonCopy copy)
        {
            if (copy == null) return new List<Hand>();
            if (copy.HandCache != null) return copy.HandCache;
            var hands = new List<Hand>();
            for (int s = 0; s < 2; s++)
            {
                Transform bone = Bone(copy, s == 0 ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand);
                if (bone == null) continue;
                var hand = new Hand { Bone = bone, Side = s == 0 ? -1f : 1f };
                int found = 0;
                var claimed = new HashSet<Transform>();   // a bone is one finger's only
                for (int f = 0; f < 5; f++)
                {
                    var joints = new List<Transform>(3);
                    for (int j = 0; j < 3; j++)
                    {
                        Transform t = Bone(copy, FingerJoints[s * 5 + f, j]);
                        if (t != null && IsBelow(t, bone) && !claimed.Contains(t)) joints.Add(t);
                    }
                    if (joints.Count < 2) joints = ChainNamed(bone, FingerWords[f], claimed);
                    if (joints.Count < 2) continue;
                    hand.Fingers[f] = joints.ToArray();
                    claimed.UnionWith(joints);
                    found++;
                }
                if (found >= 2) hands.Add(hand);
            }
            copy.HandCache = hands;
            return hands;
        }

        /// <summary>
        /// The shallowest joint under <paramref name="hand"/> named with <paramref name="word"/> (not an accessory, helper,
        /// metacarpal or tip, nor a bone another finger holds), then down its chain (at most three joints), each the next
        /// joint named so (else the only child), skipping one at the same place (a twin of the joint, a glove's own bone).
        /// </summary>
        static List<Transform> ChainNamed(Transform hand, Regex word, HashSet<Transform> claimed)
        {
            bool Joint(Transform t) => t != null && word.IsMatch(t.name) && !NotAJoint.IsMatch(t.name) && !claimed.Contains(t);
            var chain = new List<Transform>(3);
            Transform top = null;
            int best = int.MaxValue;
            foreach (Transform t in hand.GetComponentsInChildren<Transform>(true))
            {
                if (t == hand || !Joint(t)) continue;
                int depth = 0;
                for (Transform p = t.parent; p != null && p != hand; p = p.parent) depth++;
                if (depth < best) { best = depth; top = t; }
            }
            for (Transform t = top; t != null && chain.Count < 3;)
            {
                chain.Add(t);
                Transform next = Next(t);
                // A joint at the same place as this one (a twin) is passed through to its own next joint.
                while (next != null && (next.position - t.position).sqrMagnitude < 1e-6f) next = Next(next);
                t = next;
            }
            return chain;

            Transform Next(Transform t)
            {
                Transform only = null;
                int count = 0;
                foreach (Transform c in t)
                {
                    if (Joint(c) && (c.position - t.position).sqrMagnitude >= 1e-6f) return c;
                    if (!NotAJoint.IsMatch(c.name)) { only = c; count++; }
                }
                foreach (Transform c in t) if (Joint(c)) return c;   // only twins: walked through by the caller
                return count == 1 ? only : null;
            }
        }

        /// <summary>Whether <paramref name="t"/> is a child, grandchild and so on of <paramref name="ancestor"/>.</summary>
        internal static bool IsBelow(Transform t, Transform ancestor)
        {
            if (t == null || ancestor == null) return false;
            for (Transform p = t.parent; p != null; p = p.parent) if (p == ancestor) return true;
            return false;
        }

        // ---------------------------------------------------------------------------------------------------------
        // What each pose needs
        // ---------------------------------------------------------------------------------------------------------

        static bool HasAll(SkeletonCopy c, params HumanBodyBones[] bones)
        {
            foreach (HumanBodyBones b in bones) if (Bone(c, b) == null) return false;
            return true;
        }

        static bool HasArms(SkeletonCopy c) => HasAll(c, HumanBodyBones.Hips, HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm,
            HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm);

        static bool HasLegs(SkeletonCopy c) => HasAll(c, HumanBodyBones.Hips, HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg,
            HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg);

        static bool HasTorso(SkeletonCopy c) => Bone(c, HumanBodyBones.Hips) != null
            && (Bone(c, HumanBodyBones.Spine) != null || Bone(c, HumanBodyBones.Chest) != null);

        static bool HasLegsAndTorso(SkeletonCopy c) => HasLegs(c) && HasTorso(c);
        static bool HasArmsAndLegs(SkeletonCopy c) => HasArms(c) && HasLegs(c);
        static bool HasBreasts(SkeletonCopy c) => BreastRoots(c).Count > 0;
        static bool HasButt(SkeletonCopy c) => ButtRoots(c).Count > 0;
        static bool HasFingers(SkeletonCopy c) => HandsOf(c).Count > 0;

        /// <summary>A hand below its lower arm on either side (a review: a hand found elsewhere was offered and never moved).</summary>
        static bool HasHands(SkeletonCopy c) =>
            IsBelow(Bone(c, HumanBodyBones.LeftHand), Bone(c, HumanBodyBones.LeftLowerArm))
            || IsBelow(Bone(c, HumanBodyBones.RightHand), Bone(c, HumanBodyBones.RightLowerArm));

        // ---------------------------------------------------------------------------------------------------------
        // The poses
        // ---------------------------------------------------------------------------------------------------------

        /// <summary>A go-and-back loop: rises from 0 to 1 in the first 30%, holds 1, falls back in the last 30%.</summary>
        internal static float Envelope(float phase)
        {
            if (phase < 0.3f) return Smooth(phase / 0.3f);
            if (phase < 0.7f) return 1f;
            return Smooth((1f - phase) / 0.3f);
        }

        static float Smooth(float x)
        {
            x = Mathf.Clamp01(x);
            return x * x * (3f - 2f * x);
        }

        static readonly (HumanBodyBones upper, HumanBodyBones lower, float side)[] ArmBones =
        {
            (HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, -1f),
            (HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, 1f),
        };

        static readonly (HumanBodyBones upper, HumanBodyBones lower, HumanBodyBones foot, float side)[] LegBones =
        {
            (HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, -1f),
            (HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, 1f),
        };

        /// <summary>The upper arms aimed <paramref name="upDegrees"/> above level, turned <paramref name="aheadDegrees"/> from the side toward the front.</summary>
        static void ArmsTo(Rig r, float weight, float upDegrees, float aheadDegrees)
        {
            foreach (var (upper, lower, side) in ArmBones)
            {
                Transform arm = r.Bone(upper);
                r.Aim(arm, r.Bone(lower), r.ArmDirection(side, upDegrees, aheadDegrees), weight);
            }
        }

        static List<Transform> TorsoBones(Rig r)
        {
            var list = new List<Transform>();
            foreach (HumanBodyBones b in new[] { HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest })
            {
                Transform t = r.Bone(b);
                if (t != null && !list.Contains(t)) list.Add(t);
            }
            return list;
        }

        static void BendTorso(Rig r, float degrees)
        {
            List<Transform> torso = TorsoBones(r);
            foreach (Transform t in torso) r.Swing(t, r.Right, degrees / torso.Count, r.Up, r.Forward);
        }

        static void TwistTorso(Rig r, float degrees)
        {
            List<Transform> torso = TorsoBones(r);
            foreach (Transform t in torso) r.Swing(t, r.Up, degrees / torso.Count, r.Forward, r.Right);
        }

        /// <summary>Thighs aimed by <paramref name="lift"/> and <paramref name="spread"/>, then shins by theirs (null: left alone).</summary>
        static void Legs(Rig r, float weight, float lift, float spread, float? shinLift, float shinSpread, bool left = true, bool right = true)
        {
            foreach (var (upper, lower, foot, side) in LegBones)
            {
                if ((side < 0f && !left) || (side > 0f && !right)) continue;
                Transform thigh = r.Bone(upper), knee = r.Bone(lower);
                r.Aim(thigh, knee, r.LegDirection(side, lift, spread), weight);
                if (shinLift.HasValue) r.Aim(knee, r.Tip(knee, r.Bone(foot)), r.LegDirection(side, shinLift.Value, shinSpread), weight);
            }
        }

        static void Sit(Rig r, float w) => Legs(r, w, 90f, 6f, 0f, 0f);

        static void Squat(Rig r, float w)
        {
            Legs(r, w, 105f, 25f, -30f, 8f);
            BendTorso(r, 25f * w);
        }

        static void Kick(Rig r, float w) => Legs(r, w, 105f, 0f, 105f, 0f, left: false);

        /// <summary>Both knees bent back by <paramref name="degrees"/>, the shins swinging toward the back (as Walk bends them).</summary>
        static void KneesBend(Rig r, float degrees)
        {
            foreach (var (_, lower, foot, _) in LegBones)
            {
                Transform knee = r.Bone(lower);
                if (knee == null) continue;
                Transform tip = r.Tip(knee, r.Bone(foot));
                Vector3 shin = tip != null ? tip.position - knee.position : -r.Up;
                r.Swing(knee, r.Right, degrees, shin, -r.Forward);
            }
        }

        static void LegsTogether(Rig r, float w) => Legs(r, w, 0f, -4f, null, 0f);

        static void Walk(Rig r, float phase)
        {
            ArmsTo(r, 1f, -75f, 0f);
            float a = 2f * Mathf.PI * phase;
            for (int i = 0; i < 2; i++)
            {
                var (upper, lower, foot, _) = LegBones[i];
                float s = Mathf.Sin(a + i * Mathf.PI), c = Mathf.Cos(a + i * Mathf.PI);
                Transform thigh = r.Bone(upper), knee = r.Bone(lower);
                r.Swing(thigh, r.Right, 28f * s, knee.position - thigh.position, r.Forward);
                // The knee bends while the leg swings forward, so the foot trails behind.
                Transform tip = r.Tip(knee, r.Bone(foot));
                Vector3 shin = tip != null ? tip.position - knee.position : -r.Up;
                r.Swing(knee, r.Right, 45f * Mathf.Max(0f, c), shin, -r.Forward);
                // Each arm swings against the leg on its own side.
                Transform arm = r.Bone(ArmBones[i].upper), elbow = r.Bone(ArmBones[i].lower);
                r.Swing(arm, r.Right, -20f * s, elbow.position - arm.position, r.Forward);
            }
        }

        // ── The joint tests ──

        /// <summary>A loop that goes 0, +1, 0, −1, 0 (both ways once), eased.</summary>
        internal static float Wave(float phase) => Mathf.Sin(2f * Mathf.PI * phase);

        static readonly HumanBodyBones[] ArmUppers = { HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm };
        static readonly HumanBodyBones[] ArmLowers = { HumanBodyBones.LeftLowerArm, HumanBodyBones.RightLowerArm };
        static readonly HumanBodyBones[] LegUppers = { HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg };
        static readonly HumanBodyBones[] LegLowers = { HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg };

        static bool HasEverything(SkeletonCopy c) => HasArmsAndLegs(c) && HasTorso(c);

        static void SideBendTorso(Rig r, float degrees)
        {
            List<Transform> torso = TorsoBones(r);
            foreach (Transform t in torso) r.Swing(t, r.Forward, degrees / torso.Count, r.Up, r.Right);
        }

        /// <summary>Both shoulder bones turned about <paramref name="axis"/>, mirrored, toward <paramref name="toward"/> when positive.</summary>
        static void Shoulders(Rig r, Vector3 axis, float degrees, Vector3 toward)
        {
            foreach (HumanBodyBones b in new[] { HumanBodyBones.LeftShoulder, HumanBodyBones.RightShoulder })
            {
                Transform s = r.Bone(b);
                if (s == null) continue;
                Vector3 along = r.TipDirection(s);
                r.Swing(s, axis, degrees, along, toward);
            }
        }

        /// <summary>Each limb bone turned about its own length, mirrored left and right.</summary>
        static void TwistLimbs(Rig r, HumanBodyBones[] uppers, HumanBodyBones[] lowers, float degrees)
        {
            for (int i = 0; i < uppers.Length; i++)
            {
                Transform bone = r.Bone(uppers[i]), child = r.Bone(lowers[i]);
                if (bone == null || child == null) continue;
                Vector3 along = child.position - bone.position;
                r.Swing(bone, along, i == 0 ? degrees : -degrees, r.Forward, r.Up);
            }
        }

        static void Elbows(Rig r, float degrees)
        {
            for (int i = 0; i < 2; i++)
            {
                Transform elbow = r.Bone(ArmLowers[i]);
                if (elbow == null) continue;
                Vector3 fore = r.TipDirection(elbow);
                r.Swing(elbow, Vector3.Cross(fore, r.Forward).sqrMagnitude > 1e-6f ? Vector3.Cross(fore, r.Forward) : r.Up, degrees, fore, r.Forward);
            }
        }

        static void ThighsSwing(Rig r, float degrees)
        {
            foreach (var (upper, lower, _, _) in LegBones)
            {
                Transform thigh = r.Bone(upper), knee = r.Bone(lower);
                if (thigh == null || knee == null) continue;
                r.Swing(thigh, r.Right, degrees, knee.position - thigh.position, r.Forward);
            }
        }

        static void ThighsOut(Rig r, float degrees)
        {
            foreach (var (upper, lower, _, side) in LegBones)
            {
                Transform thigh = r.Bone(upper), knee = r.Bone(lower);
                if (thigh == null || knee == null) continue;
                r.Swing(thigh, r.Forward, degrees, knee.position - thigh.position, side * r.Right);
            }
        }

        static void Knees(Rig r, float degrees)
        {
            foreach (var (_, lower, foot, _) in LegBones)
            {
                Transform knee = r.Bone(lower);
                Transform tip = r.Tip(knee, r.Bone(foot));
                if (knee == null) continue;
                Vector3 shin = tip != null ? tip.position - knee.position : -r.Up;
                r.Swing(knee, r.Right, degrees, shin, -r.Forward);
            }
        }

        static void Ankles(Rig r, float degrees)
        {
            foreach (var (_, _, foot, _) in LegBones)
            {
                Transform f = r.Bone(foot);
                if (f == null) continue;
                r.Swing(f, r.Right, degrees, r.Forward, r.Up);
            }
        }

        /// <summary>
        /// How far each joint of Full range of motion turns, in degrees (forward / back where the two differ): about the limits of
        /// a supple body, the thighs past level (as a high kick, or sitting with the knees up), wide apart, the spine and the limbs
        /// twisted far, the knees and elbows bent nearly closed (2.1.0, twenty-second round, the owner: "The range of motion
        /// doesn't even rotate the upper leg 90 degrees"; the nineteenth round's loop turned the thighs 45°, the knees 100°).
        /// </summary>
        sealed class Reach
        {
            public float SpineForward, SpineBack, SpineSide, SpineTwist;
            public float ThighForward, ThighBack, ThighOut, ThighIn, ThighTwist, ThighSpreadSwing, ThighSpread;
            public float ShoulderUp, ShoulderDown, ShoulderForward, ArmTwist, Elbow, Knee, AnkleUp, AnkleDown;
            // 2.1.0, hand-rotation build: the joints no move turned until then.
            public float ArmUp, ArmDown, ArmForwardUp, ArmBehindDown, ArmBehind, ToesUp, ToesDown, AnkleIn, AnkleOut;
            public float WristBend, WristBack, WristThumbward, WristLittleward, ForearmTwist;
            public float HeadForward, HeadBack, HeadTurn, HeadTilt;
        }

        static readonly Reach Full = new Reach
        {
            SpineForward = 60f, SpineBack = 35f, SpineSide = 40f, SpineTwist = 60f,
            ThighForward = 100f, ThighBack = 40f, ThighOut = 55f, ThighIn = 15f, ThighTwist = 50f, ThighSpreadSwing = 50f, ThighSpread = 45f,
            ShoulderUp = 35f, ShoulderDown = 20f, ShoulderForward = 35f, ArmTwist = 80f, Elbow = 140f, Knee = 140f, AnkleUp = 45f, AnkleDown = 55f,
            // The upper arms: 80° above level (nearly overhead) and 70° below (along the sides, as Arms down); forward 20°
            // above level, and behind the body 60° back from the side and 45° down (hands behind the back).
            ArmUp = 80f, ArmDown = -70f, ArmForwardUp = 20f, ArmBehindDown = -45f, ArmBehind = -60f,
            ToesUp = 40f, ToesDown = 35f, AnkleIn = 30f, AnkleOut = 20f,
            WristBend = 70f, WristBack = 70f, WristThumbward = 20f, WristLittleward = 35f, ForearmTwist = 80f,
            HeadForward = 50f, HeadBack = 45f, HeadTurn = 70f, HeadTilt = 35f,
        };

        /// <summary>
        /// Full range of motion: eleven segments of the loop, each a joint of the upper body and one of the lower body both ways
        /// at once (a missing shoulder, foot, toe, hand, finger or head bone is left out of its segment), as far as
        /// <see cref="Full"/> says. The first seven are the twenty-third round's, at the same times; the last four (2.1.0,
        /// hand-rotation build) turn the joints no move turned before.
        /// </summary>
        static void RangeOfMotion(Rig r, float phase)
        {
            Reach a = Full;
            int segments = RangeOfMotionMoves.Length;
            int seg = Mathf.Min(segments - 1, (int)(phase * segments));
            float local = phase * segments - seg;
            float wave = Mathf.Sin(2f * Mathf.PI * local), bend = Mathf.Sin(Mathf.PI * local);
            float Both(float forward, float back) => wave >= 0f ? forward * wave : back * wave;
            float up = Mathf.Max(0f, wave), down = Mathf.Max(0f, -wave);
            switch (seg)
            {
                case 0: BendTorso(r, Both(a.SpineForward, a.SpineBack)); ThighsSwing(r, Both(a.ThighForward, a.ThighBack)); break;
                case 1: SideBendTorso(r, a.SpineSide * wave); ThighsOut(r, Both(a.ThighOut, a.ThighIn)); break;
                case 2: TwistTorso(r, a.SpineTwist * wave); TwistLimbs(r, LegUppers, LegLowers, a.ThighTwist * wave); break;
                case 3: Shoulders(r, r.Forward, Both(a.ShoulderUp, a.ShoulderDown), r.Up); Knees(r, a.Knee * bend); break;
                case 4: Shoulders(r, r.Up, a.ShoulderForward * wave, r.Forward); Ankles(r, Both(a.AnkleUp, a.AnkleDown)); break;
                case 5: TwistLimbs(r, ArmUppers, ArmLowers, a.ArmTwist * wave); ThighsOut(r, a.ThighSpread * bend); ThighsSwing(r, a.ThighSpreadSwing * wave * bend); break;
                case 6: Elbows(r, a.Elbow * bend); break;
                case 7:
                    // Aimed, so a T-pose and an A-pose reach the same places.
                    if (wave >= 0f) ArmsTo(r, up, a.ArmUp, 0f); else ArmsTo(r, down, a.ArmDown, 0f);
                    Toes(r, Both(a.ToesUp, a.ToesDown));
                    break;
                case 8:
                    if (wave >= 0f) ArmsTo(r, up, a.ArmForwardUp, 90f); else ArmsTo(r, down, a.ArmBehindDown, a.ArmBehind);
                    AnklesRoll(r, Both(a.AnkleIn, a.AnkleOut));
                    break;
                case 9:
                    Wrists(r, Both(a.WristBend, a.WristBack), 0f, 0f);
                    // The fingers close into fists while the wrists bend to the palm, and spread while they bend back.
                    Fingers(r, up, down);
                    Nod(r, Both(a.HeadForward, a.HeadBack));
                    break;
                default:
                    Wrists(r, 0f, Both(a.WristThumbward, a.WristLittleward), a.ForearmTwist * wave);
                    // Tilted first, then turned about the avatar's up, so the tilt is toward the shoulder in the head's own frame
                    // (a review: turned first, a tilt about the avatar's forward was mostly a nod).
                    HeadTilt(r, a.HeadTilt * wave);
                    HeadTurn(r, a.HeadTurn * wave);
                    break;
            }
        }

        // ── The hand-rotation build's joints (2.1.0) ──

        static readonly (HumanBodyBones lower, HumanBodyBones hand, float side)[] WristBones =
        {
            (HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, -1f),
            (HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, 1f),
        };

        /// <summary>
        /// Hands bend and turn: three moves of 1.5 s, each both ways: the hands bend to the palm and back, turn toward the thumb
        /// and toward the little finger, then the forearms twist.
        /// </summary>
        static void HandsBendAndTurn(Rig r, float phase)
        {
            Reach a = Full;
            int moves = HandsMoves.Length;
            int move = Mathf.Min(moves - 1, (int)(phase * moves));
            float wave = Mathf.Sin(2f * Mathf.PI * (phase * moves - move));
            float Both(float forward, float back) => wave >= 0f ? forward * wave : back * wave;
            switch (move)
            {
                case 0: Wrists(r, Both(a.WristBend, a.WristBack), 0f, 0f); break;
                case 1: Wrists(r, 0f, Both(a.WristThumbward, a.WristLittleward), 0f); break;
                default: Wrists(r, 0f, 0f, a.ForearmTwist * wave); break;
            }
        }

        /// <summary>
        /// Both wrists: <paramref name="bend"/> toward the palm (negative: the back of the hand), <paramref name="sideways"/>
        /// toward the thumb (negative: the little finger), and <paramref name="twist"/> about the forearm, half in the lower arm
        /// and half in the hand, as a humanoid Avatar shares a forearm's twist by default (its Fore Arm Twist, 0.5). The same
        /// degrees are the same move on both hands: each hand's palm and thumb side are its own.
        /// </summary>
        static void Wrists(Rig r, float bend, float sideways, float twist)
        {
            foreach (var (lower, handBone, side) in WristBones)
            {
                Transform elbow = r.Bone(lower), hand = r.Bone(handBone);
                if (!WristFrame(r, elbow, hand, side, out Vector3 along, out Vector3 palm, out Vector3 thumbward)) continue;
                if (Mathf.Abs(twist) > 1e-4f)
                {
                    // About the forearm's own line (elbow to wrist), so the wrist stays where it is.
                    r.Swing(elbow, along, 0.5f * twist, palm, thumbward);
                    r.Swing(hand, along, 0.5f * twist, palm, thumbward);
                    WristFrame(r, elbow, hand, side, out along, out palm, out thumbward);
                }
                if (Mathf.Abs(bend) > 1e-4f) r.Swing(hand, Vector3.Cross(along, palm), bend, along, palm);
                if (Mathf.Abs(sideways) > 1e-4f) r.Swing(hand, palm, sideways, along, thumbward);
            }
        }

        /// <summary>
        /// A wrist's frame: <paramref name="along"/> the forearm (elbow to wrist), its <paramref name="palm"/> square to that
        /// (from the hand's knuckles when it has fingers, else down, as a T-pose's palms, else toward the body), and across it
        /// toward the thumb. False when the hand is not below the lower arm or the forearm has no length.
        /// </summary>
        static bool WristFrame(Rig r, Transform elbow, Transform hand, float side, out Vector3 along, out Vector3 palm, out Vector3 thumbward)
        {
            along = palm = thumbward = Vector3.zero;
            if (elbow == null || hand == null || !IsBelow(hand, elbow)) return false;
            along = hand.position - elbow.position;
            if (along.sqrMagnitude < 1e-12f) return false;
            along /= along.magnitude;
            Vector3 p = Vector3.zero;
            foreach (Hand h in r.Hands)
                if (h.Bone == hand) { PalmFrame(r, h, out p, out _, out _); break; }
            if (p.sqrMagnitude < 1e-12f)
            {
                // No fingers: palms down, as a T-pose's; a forearm within 30° of hanging down: palms to the body (a review: a
                // forearm leaning 5° took a palm facing back or forward by its lean).
                p = Vector3.ProjectOnPlane(-r.Up, along);
                if (p.sqrMagnitude < 0.25f) p = Vector3.ProjectOnPlane(-side * r.Right, along);
            }
            palm = Vector3.ProjectOnPlane(p, along);
            if (palm.sqrMagnitude < 1e-12f) return false;
            palm /= palm.magnitude;
            // A right hand's palm is along × thumbward (PalmFrame); the left mirrors it.
            thumbward = side * Vector3.Cross(palm, along);
            return true;
        }

        /// <summary>Both feet's toes bent up (positive) or down, about the avatar's right.</summary>
        static void Toes(Rig r, float degrees)
        {
            foreach (var (toes, foot) in new[] { (HumanBodyBones.LeftToes, HumanBodyBones.LeftFoot), (HumanBodyBones.RightToes, HumanBodyBones.RightFoot) })
            {
                Transform toe = r.Bone(toes);
                if (IsBelow(toe, r.Bone(foot))) r.Swing(toe, r.Right, degrees, r.Forward, r.Up);
            }
        }

        /// <summary>Both feet rolled about the avatar's forward: the soles toward each other when positive (in), apart when negative (out).</summary>
        static void AnklesRoll(Rig r, float degrees)
        {
            foreach (var (_, _, foot, side) in LegBones)
            {
                Transform f = r.Bone(foot);
                if (f != null) r.Swing(f, r.Forward, degrees, -r.Up, -side * r.Right);
            }
        }

        /// <summary>
        /// The neck and the head, the turn shared between those the avatar has; the neck only when the head is below it (a
        /// review: a neck found elsewhere halved the head's turn).
        /// </summary>
        static List<Transform> HeadBones(Rig r)
        {
            var list = new List<Transform>();
            Transform neck = r.Bone(HumanBodyBones.Neck), head = r.Bone(HumanBodyBones.Head);
            if (neck != null && (head == null || IsBelow(head, neck))) list.Add(neck);
            if (head != null && head != neck) list.Add(head);
            return list;
        }

        /// <summary>The head nodded forward (positive: the chin down) or back.</summary>
        static void Nod(Rig r, float degrees)
        {
            List<Transform> head = HeadBones(r);
            foreach (Transform t in head) r.Swing(t, r.Right, degrees / head.Count, r.Up, r.Forward);
        }

        /// <summary>The head turned about the avatar's up, toward its right when positive.</summary>
        static void HeadTurn(Rig r, float degrees)
        {
            List<Transform> head = HeadBones(r);
            foreach (Transform t in head) r.Swing(t, r.Up, degrees / head.Count, r.Forward, r.Right);
        }

        /// <summary>The head tilted toward a shoulder, the avatar's right when positive.</summary>
        static void HeadTilt(Rig r, float degrees)
        {
            List<Transform> head = HeadBones(r);
            foreach (Transform t in head) r.Swing(t, r.Forward, degrees / head.Count, r.Up, r.Right);
        }

        /// <summary>The legs spread 30° (rising in the first quarter), then swinging 35° forward and back while spread.</summary>
        static void SpreadAndSwing(Rig r, float phase)
        {
            float spread = 30f * Envelope(phase);
            ThighsOut(r, spread);
            ThighsSwing(r, 35f * Mathf.Sin(2f * Mathf.PI * phase) * Envelope(phase));
        }

        // ── The fingers (2.1.0, glove-finger build) ──

        /// <summary>Spread: each finger's first joint turned in the palm's plane, toward the thumb side when positive (thumb, index, middle, ring, little).</summary>
        static readonly float[] SpreadDegrees = { 30f, 15f, 0f, -10f, -22f };

        /// <summary>A fist: each joint of a finger (first, second, third) bent toward the palm by this much.</summary>
        static readonly float[] FistDegrees = { 85f, 100f, 65f };

        /// <summary>
        /// A fist's thumb: its first joint turned across the palm by <see cref="ThumbAcross"/>, then each joint bent toward the
        /// palm and the little finger at once (halfway between the two), so it folds over the curled fingers rather than down
        /// past them (a capture: bent toward the palm alone, it pointed down out of the fist).
        /// </summary>
        static readonly float[] ThumbFistDegrees = { 25f, 45f, 50f };
        const float ThumbAcross = 25f;

        /// <summary>
        /// Both hands' fingers: a fist by <paramref name="fist"/> (0 open, 1 closed) and spread by <paramref name="spread"/>
        /// (0 as they are, 1 fully apart). The palm is measured from the hand's own fingers, so it works from a T-pose or an
        /// A-pose, palms down or turned.
        /// </summary>
        static void Fingers(Rig r, float fist, float spread)
        {
            foreach (Hand h in r.Hands)
            {
                PalmFrame(r, h, out Vector3 palm, out Vector3 thumbward, out Vector3 fingers);
                for (int f = 0; f < 5; f++) CurlFinger(r, h, f, palm, thumbward, fingers, fist, spread);
            }
        }

        /// <summary>Fingers curl one at a time: each finger into a fist and back alone, thumb to little finger, one a second.</summary>
        static void FingersInTurn(Rig r, float phase)
        {
            int moves = FingersInTurnMoves.Length;
            int finger = Mathf.Min(moves - 1, (int)(phase * moves));
            float bend = Mathf.Sin(Mathf.PI * (phase * moves - finger));
            foreach (Hand h in r.Hands)
            {
                PalmFrame(r, h, out Vector3 palm, out Vector3 thumbward, out Vector3 fingers);
                CurlFinger(r, h, finger, palm, thumbward, fingers, bend, 0f);
            }
        }

        /// <summary>
        /// One finger: its first joint turned in the palm's plane (spread; a fist turns the thumb across the palm), then every
        /// joint bent toward the palm about the hinge square to the finger and the palm.
        /// </summary>
        static void CurlFinger(Rig r, Hand h, int f, Vector3 palm, Vector3 thumbward, Vector3 fingers, float fist, float spread)
        {
            Transform[] joints = h.Fingers[f];
            if (joints == null || joints.Length < 2) return;
            Vector3 along = joints[1].position - joints[0].position;
            if (along.sqrMagnitude < 1e-12f) return;
            float turn = SpreadDegrees[f] * spread - (f == 0 ? ThumbAcross * fist : 0f);
            // A finger turns toward the thumb side when positive; the thumb away from the fingers ("out"), which is defined for
            // any angle it makes with them (a review: "toward the thumb side" flipped for a thumb pointing straight sideways).
            if (Mathf.Abs(turn) > 1e-4f) r.Swing(joints[0], palm, turn, along, f == 0 ? -fingers : thumbward);
            if (fist <= 0f) return;
            along = joints[1].position - joints[0].position;   // after the turn
            // The thumb bends toward the palm and across it to the little finger; the others straight to the palm.
            Vector3 toward = f == 0 ? (palm - thumbward).normalized : palm;
            Vector3 hinge = Vector3.Cross(along, toward);
            if (hinge.sqrMagnitude < 1e-12f) return;
            float[] degrees = f == 0 ? ThumbFistDegrees : FistDegrees;
            // Each joint about the same hinge (a bend about it leaves it where it is), the way that brings the finger to the palm.
            for (int k = 0; k < joints.Length && k < degrees.Length; k++) r.Swing(joints[k], hinge, degrees[k] * fist, along, toward);
        }

        /// <summary>
        /// The hand's palm (the side its fingers curl to) and the direction across its knuckles toward the thumb, from its
        /// fingers as they are now. Right hand: the palm is the fingers' direction crossed with the thumb's side; the left
        /// mirrors it. A hand whose fingers give no frame faces the avatar's down, its thumb forward.
        /// </summary>
        static void PalmFrame(Rig r, Hand h, out Vector3 palm, out Vector3 thumbward, out Vector3 along)
        {
            along = Vector3.zero;
            for (int f = 1; f < 5; f++)
            {
                Transform[] j = h.Fingers[f];
                if (j == null) continue;
                Vector3 d = j[1].position - j[0].position;
                if (d.sqrMagnitude > 1e-12f) along += d.normalized;
            }
            if (along.sqrMagnitude < 1e-12f) along = h.Side * r.Right;
            along.Normalize();
            // Across the knuckles toward the thumb: from the farthest finger from the thumb to the nearest (little to index),
            // whichever two of the four the hand has; with one of them only, from it to the thumb (a review: a missing index
            // or little finger fell back to the avatar's forward, wrong for a hand turned palm forward).
            Transform to = null, from = null;
            for (int f = 1; f < 5; f++)
            {
                if (h.Fingers[f] == null) continue;
                if (to == null) to = h.Fingers[f][0];
                from = h.Fingers[f][0];
            }
            if (to != null && to == from && h.Fingers[0] != null) to = h.Fingers[0][0];
            thumbward = to != null && from != null && to != from ? Vector3.ProjectOnPlane(to.position - from.position, along) : Vector3.zero;
            if (thumbward.sqrMagnitude < 1e-12f) thumbward = Vector3.ProjectOnPlane(r.Forward, along);
            thumbward = thumbward.sqrMagnitude > 1e-12f ? thumbward.normalized : r.Forward;
            palm = Vector3.Cross(along, thumbward) * h.Side;
            palm = palm.sqrMagnitude > 1e-12f ? palm.normalized : -r.Up;
        }

        static void BreastsBounce(Rig r, float degrees)
        {
            foreach (Transform b in r.Breasts) r.Swing(b, r.Right, degrees, r.TipDirection(b), r.Up);
        }

        static void BreastsSquished(Rig r, float w)
        {
            foreach (Transform b in r.Breasts)
            {
                float length = Rig.Length(b);   // before the scale shortens it
                r.Scale(b, Factors(Rig.NearestAxis(b, r.Forward), 1f - 0.4f * w, 1f + 0.15f * w));
                r.Move(b, -r.Forward * (0.15f * length * w));
            }
        }

        static void BreastsPushedUp(Rig r, float w)
        {
            foreach (Transform b in r.Breasts)
            {
                float length = Rig.Length(b);
                r.Swing(b, r.Right, 15f * w, r.TipDirection(b), r.Up);
                r.Move(b, (r.Up * 0.15f - r.Right * (r.Side(b) * 0.1f)) * (length * w));
                r.Scale(b, Factors(Rig.NearestAxis(b, r.Right), 1f - 0.1f * w, 1f));
            }
        }

        static void ButtSquished(Rig r, float w)
        {
            foreach (Transform b in r.Butt)
            {
                float length = Rig.Length(b);
                r.Scale(b, Factors(Rig.NearestAxis(b, r.Forward), 1f - 0.35f * w, 1f + 0.12f * w));
                r.Move(b, r.Forward * (0.1f * length * w));
            }
        }

        static void ScaleAll(Rig r, List<Transform> bones, float factor)
        {
            foreach (Transform b in bones) r.Scale(b, Vector3.one * factor);
        }

        /// <summary>Each thigh scaled by <paramref name="factor"/> across, the lower leg kept as it was.</summary>
        static void ThighsThicker(Rig r, float factor)
        {
            foreach (var (upper, lower, _, _) in LegBones)
            {
                Transform thigh = r.Bone(upper), knee = r.Bone(lower);
                r.Scale(thigh, Factors(Rig.NearestAxis(thigh, knee.position - thigh.position), 1f, factor), knee);
            }
        }

        static void LegsThicker(Rig r, float factor)
        {
            ThighsThicker(r, factor);
            foreach (var (_, lower, foot, _) in LegBones)
            {
                Transform knee = r.Bone(lower), tip = r.Tip(knee, r.Bone(foot));
                if (tip == null) continue;
                r.Scale(knee, Factors(Rig.NearestAxis(knee, tip.position - knee.position), 1f, factor), tip);
            }
        }

        static void SitAndSquish(Rig r, float w)
        {
            Sit(r, w);
            foreach (var (upper, lower, _, _) in LegBones)
            {
                Transform thigh = r.Bone(upper), knee = r.Bone(lower);
                int along = Rig.NearestAxis(thigh, knee.position - thigh.position);
                int flat = Rig.NearestAxis(thigh, r.Up, along);
                var f = new Vector3(1f + 0.15f * w, 1f + 0.15f * w, 1f + 0.15f * w);
                f[along] = 1f;
                f[flat] = 1f - 0.15f * w;
                r.Scale(thigh, f, knee);
            }
            foreach (Transform b in r.Butt)
            {
                float length = Rig.Length(b);
                r.Scale(b, Factors(Rig.NearestAxis(b, r.Up), 1f - 0.3f * w, 1f + 0.1f * w));
                r.Move(b, r.Up * (0.1f * length * w));
            }
        }

        /// <summary><paramref name="along"/> on one local axis, <paramref name="across"/> on the other two.</summary>
        static Vector3 Factors(int axis, float along, float across)
        {
            var f = new Vector3(across, across, across);
            f[axis] = along;
            return f;
        }

        // ---------------------------------------------------------------------------------------------------------
        // An animation clip, for the Animation window
        // ---------------------------------------------------------------------------------------------------------

        /// <summary>
        /// <paramref name="pose"/> as a Generic clip on <paramref name="avatarRoot"/>'s transforms, sampled at 30 frames a
        /// second from <paramref name="copy"/>'s current pose (the transfer pose), with a curve for each transform it moves.
        /// The copy is back in its current pose afterwards. The clip is not saved: the caller saves it.
        /// </summary>
        internal static AnimationClip ToClip(TestPose pose, Transform avatarRoot, SkeletonCopy copy)
        {
            if (pose == null || avatarRoot == null || copy == null) return null;
            var pairs = new List<(Transform original, Transform copy, string path)>();
            foreach (Transform t in avatarRoot.GetComponentsInChildren<Transform>(true))
            {
                if (t == avatarRoot || t.parent == null) continue;
                Transform c = copy.CopyOf(t);
                if (c == null || c.parent != copy.CopyOf(t.parent)) continue;   // a copy at the top holds world values
                pairs.Add((t, c, AnimationUtility.CalculateTransformPath(t, avatarRoot)));
            }

            const float fps = 30f;
            int frames = pose.Seconds > 0f ? Mathf.Max(1, Mathf.CeilToInt(pose.Seconds * fps)) : 0;
            var keys = new List<Keyframe>[pairs.Count, 10];
            for (int i = 0; i < pairs.Count; i++) for (int k = 0; k < 10; k++) keys[i, k] = new List<Keyframe>();
            var moved = new bool[pairs.Count];

            List<(Transform t, Vector3 p, Quaternion q, Vector3 s)> start = Snapshot(copy);
            try
            {
                for (int f = 0; f <= frames; f++)
                {
                    float time = frames == 0 ? 0f : pose.Seconds * f / frames;
                    Restore(start);
                    pose.Apply(copy, time);
                    for (int i = 0; i < pairs.Count; i++)
                    {
                        Transform o = pairs[i].original, c = pairs[i].copy;
                        Vector3 p = c.localPosition, s = c.localScale;
                        Quaternion q = c.localRotation;
                        if ((p - o.localPosition).sqrMagnitude > 1e-12f || Quaternion.Angle(q, o.localRotation) > 0.01f
                            || (s - o.localScale).sqrMagnitude > 1e-12f) moved[i] = true;
                        float[] values = { p.x, p.y, p.z, q.x, q.y, q.z, q.w, s.x, s.y, s.z };
                        for (int k = 0; k < 10; k++) keys[i, k].Add(new Keyframe(time, values[k]));
                    }
                }
            }
            finally
            {
                Restore(start);
            }

            var clip = new AnimationClip { name = pose.Name, frameRate = fps };
            string[] properties =
            {
                "localPosition.x", "localPosition.y", "localPosition.z",
                "localRotation.x", "localRotation.y", "localRotation.z", "localRotation.w",
                "localScale.x", "localScale.y", "localScale.z",
            };
            for (int i = 0; i < pairs.Count; i++)
            {
                if (!moved[i]) continue;
                for (int k = 0; k < 10; k++)
                    clip.SetCurve(pairs[i].path, typeof(Transform), properties[k], new AnimationCurve(keys[i, k].ToArray()));
            }
            clip.EnsureQuaternionContinuity();
            if (pose.Seconds > 0f)
            {
                AnimationClipSettings settings = AnimationUtility.GetAnimationClipSettings(clip);
                settings.loopTime = true;
                AnimationUtility.SetAnimationClipSettings(clip, settings);
            }
            return clip;
        }

        static List<(Transform t, Vector3 p, Quaternion q, Vector3 s)> Snapshot(SkeletonCopy copy)
        {
            var list = new List<(Transform, Vector3, Quaternion, Vector3)>();
            foreach (Transform t in copy.Copies) list.Add((t, t.localPosition, t.localRotation, t.localScale));
            return list;
        }

        static void Restore(List<(Transform t, Vector3 p, Quaternion q, Vector3 s)> snapshot)
        {
            foreach (var (t, p, q, s) in snapshot)
            {
                if (t == null) continue;
                t.localPosition = p;
                t.localRotation = q;
                t.localScale = s;
            }
        }

        // ---------------------------------------------------------------------------------------------------------
        // The rig one Apply works on
        // ---------------------------------------------------------------------------------------------------------

        /// <summary>
        /// One Apply's view of a skeleton copy: the avatar's frame, the bones found once, the moves a pose makes, and the
        /// clothing's own bones made to follow the body's bones of the same name at the end.
        /// </summary>
        internal sealed class Rig
        {
            readonly SkeletonCopy _copy;
            readonly List<Transform> _all = new List<Transform>();
            readonly Dictionary<Transform, int> _index = new Dictionary<Transform, int>();
            readonly Vector3[] _startPosition, _startLocalScale, _startLossyScale;
            readonly Quaternion[] _startRotation;
            readonly HashSet<Transform> _touched = new HashSet<Transform>();
            string[] _twinKeys;
            readonly Dictionary<HumanBodyBones, Transform> _bones = new Dictionary<HumanBodyBones, Transform>();
            List<Transform> _breasts, _butt;

            /// <summary>The copy's rig, kept on it (2.1.0, nineteenth round), its start taken from the copy as it is now.</summary>
            internal static Rig For(SkeletonCopy copy)
            {
                if (copy.PoseRig == null) copy.PoseRig = new Rig(copy);
                else copy.PoseRig.Begin();
                return copy.PoseRig;
            }

            internal Rig(SkeletonCopy copy)
            {
                _copy = copy;
                foreach (Transform t in copy.Copies)
                {
                    if (t == null) continue;
                    _index[t] = _all.Count;
                    _all.Add(t);
                }
                int n = _all.Count;
                _startPosition = new Vector3[n];
                _startRotation = new Quaternion[n];
                _startLocalScale = new Vector3[n];
                _startLossyScale = new Vector3[n];
                Begin();
            }

            /// <summary>The start: each copy as it is now; nothing touched yet; the avatar's frame.</summary>
            internal void Begin()
            {
                _touched.Clear();
                int n = _all.Count;
                for (int i = 0; i < n; i++)
                {
                    Transform t = _all[i];
                    _startPosition[i] = t.position;
                    _startRotation[i] = t.rotation;
                    _startLocalScale[i] = t.localScale;
                    _startLossyScale[i] = t.lossyScale;
                }
                Hips = Bone(HumanBodyBones.Hips);
                FindFrame(out Vector3 forward, out Vector3 up);
                Forward = forward;
                Up = up;
                Right = Vector3.Cross(up, forward).normalized;
            }

            /// <summary>The hips' copy, or null.</summary>
            internal Transform Hips { get; private set; }

            /// <summary>The avatar's forward, up and right, in world space.</summary>
            internal Vector3 Forward { get; private set; }
            internal Vector3 Up { get; private set; }
            internal Vector3 Right { get; private set; }

            internal List<Transform> Breasts => _breasts ?? (_breasts = BreastRoots(_copy));
            internal List<Transform> Butt => _butt ?? (_butt = ButtRoots(_copy));
            internal List<Hand> Hands => HandsOf(_copy);

            internal Transform Bone(HumanBodyBones bone)
            {
                if (!_bones.TryGetValue(bone, out Transform t)) _bones[bone] = t = TestPoses.Bone(_copy, bone);
                return t;
            }

            // The Animator's forward and up; else up from the hips to the head and forward square to the line between the
            // thighs; else the world's.
            void FindFrame(out Vector3 forward, out Vector3 up)
            {
                forward = Vector3.forward;
                up = Vector3.up;
                Animator animator = _copy.Animator;
                if (animator != null)
                {
                    Transform root = _copy.CopyOf(animator.transform);
                    if (root == null) root = animator.transform;   // read only
                    forward = root.forward;
                    up = root.up;
                    return;
                }
                if (Hips == null) return;
                Transform top = Bone(HumanBodyBones.Head);
                if (top == null) top = Bone(HumanBodyBones.Neck);
                if (top == null) top = Bone(HumanBodyBones.Chest);
                if (top == null) top = Bone(HumanBodyBones.Spine);
                if (top != null && (top.position - Hips.position).sqrMagnitude > 1e-10f) up = (top.position - Hips.position).normalized;
                Transform left = Bone(HumanBodyBones.LeftUpperLeg), right = Bone(HumanBodyBones.RightUpperLeg);
                if (left == null || right == null)
                {
                    left = Bone(HumanBodyBones.LeftUpperArm);
                    right = Bone(HumanBodyBones.RightUpperArm);
                }
                Vector3 across = left != null && right != null ? Vector3.ProjectOnPlane(right.position - left.position, up) : Vector3.zero;
                if (across.sqrMagnitude > 1e-10f) forward = Vector3.Cross(across.normalized, up).normalized;
                else
                {
                    forward = Vector3.ProjectOnPlane(Vector3.forward, up);
                    forward = forward.sqrMagnitude > 1e-10f ? forward.normalized : Vector3.forward;
                }
            }

            /// <summary>-1 on the avatar's left of the hips, +1 on its right, 0 in the middle.</summary>
            internal float Side(Transform t)
            {
                if (t == null || Hips == null) return 0f;
                float d = Vector3.Dot(t.position - Hips.position, Right);
                return Mathf.Abs(d) < 1e-5f ? 0f : Mathf.Sign(d);
            }

            /// <summary>Sideways on <paramref name="side"/>, raised by <paramref name="upDegrees"/>, turned toward the front by <paramref name="aheadDegrees"/>.</summary>
            internal Vector3 ArmDirection(float side, float upDegrees, float aheadDegrees)
            {
                float up = upDegrees * Mathf.Deg2Rad, ahead = aheadDegrees * Mathf.Deg2Rad;
                return (Right * (side * Mathf.Cos(up) * Mathf.Cos(ahead)) + Up * Mathf.Sin(up) + Forward * (Mathf.Cos(up) * Mathf.Sin(ahead))).normalized;
            }

            /// <summary>Straight down, lifted toward the front by <paramref name="liftDegrees"/>, then out to <paramref name="side"/> by <paramref name="spreadDegrees"/>.</summary>
            internal Vector3 LegDirection(float side, float liftDegrees, float spreadDegrees)
            {
                float lift = liftDegrees * Mathf.Deg2Rad, spread = spreadDegrees * Mathf.Deg2Rad;
                Vector3 down = -Up * Mathf.Cos(lift) + Forward * Mathf.Sin(lift);
                return (down * Mathf.Cos(spread) + Right * (side * Mathf.Sin(spread))).normalized;
            }

            /// <summary>
            /// The bone's tip: <paramref name="preferred"/> when it is below the bone, else its child farthest away, else
            /// null.
            /// </summary>
            internal Transform Tip(Transform bone, Transform preferred)
            {
                if (bone == null) return null;
                if (preferred != null && IsBelow(preferred, bone)) return preferred;
                Transform best = null;
                float far = 0f;
                foreach (Transform c in bone)
                {
                    float d = (c.position - bone.position).sqrMagnitude;
                    if (d > far) { far = d; best = c; }
                }
                return best;
            }

            /// <summary>From the bone to its farthest descendant (a breast's tip); the avatar's forward when it has none.</summary>
            internal Vector3 TipDirection(Transform bone)
            {
                Transform far = Farthest(bone, out float distance);
                return far != null && distance > 1e-6f ? (far.position - bone.position).normalized : Forward;
            }

            /// <summary>The distance from the bone to its farthest descendant (the length of a breast or butt chain), or 0.</summary>
            internal static float Length(Transform bone)
            {
                Farthest(bone, out float distance);
                return distance;
            }

            static Transform Farthest(Transform bone, out float distance)
            {
                distance = 0f;
                Transform best = null;
                if (bone == null) return null;
                foreach (Transform c in bone.GetComponentsInChildren<Transform>(true))
                {
                    float d = (c.position - bone.position).magnitude;
                    if (d > distance) { distance = d; best = c; }
                }
                return best;
            }

            /// <summary>
            /// The local axis of <paramref name="bone"/> (0 x, 1 y, 2 z) closest to <paramref name="direction"/> either way,
            /// leaving out <paramref name="except"/>.
            /// </summary>
            internal static int NearestAxis(Transform bone, Vector3 direction, int except = -1)
            {
                int best = except == 0 ? 1 : 0;
                float most = -1f;
                for (int i = 0; i < 3; i++)
                {
                    if (i == except) continue;
                    Vector3 axis = i == 0 ? bone.right : i == 1 ? bone.up : bone.forward;
                    float d = Mathf.Abs(Vector3.Dot(axis, direction));
                    if (d > most) { most = d; best = i; }
                }
                return best;
            }

            /// <summary>The bone turned so its tip points along <paramref name="direction"/>, by <paramref name="weight"/> of the way.</summary>
            internal void Aim(Transform bone, Transform tip, Vector3 direction, float weight)
            {
                if (bone == null || tip == null) return;
                Vector3 now = tip.position - bone.position;
                if (now.sqrMagnitude < 1e-12f || direction.sqrMagnitude < 1e-12f) return;
                Quaternion turn = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(now, direction), weight);
                bone.rotation = turn * bone.rotation;
                _touched.Add(bone);
            }

            /// <summary>
            /// The bone turned by <paramref name="degrees"/> about <paramref name="axis"/>, the way that moves
            /// <paramref name="probe"/> toward <paramref name="positiveToward"/> when the degrees are positive.
            /// </summary>
            internal void Swing(Transform bone, Vector3 axis, float degrees, Vector3 probe, Vector3 positiveToward)
            {
                if (bone == null) return;
                float sign = Vector3.Dot(Quaternion.AngleAxis(1f, axis) * probe - probe, positiveToward) >= 0f ? 1f : -1f;
                bone.rotation = Quaternion.AngleAxis(sign * degrees, axis) * bone.rotation;
                _touched.Add(bone);
            }

            /// <summary>The bone moved by <paramref name="offset"/> in world space.</summary>
            internal void Move(Transform bone, Vector3 offset)
            {
                if (bone == null) return;
                bone.position += offset;
                _touched.Add(bone);
            }

            /// <summary>
            /// The bone's local scale multiplied by <paramref name="factors"/>. When <paramref name="keep"/> is given (a bone
            /// below), the child on the way to it is put back where it was and at the size it was, so only this bone's
            /// part of the mesh changes.
            /// </summary>
            internal void Scale(Transform bone, Vector3 factors, Transform keep = null)
            {
                if (bone == null) return;
                Transform child = keep;
                while (child != null && child.parent != bone) child = child.parent;
                Vector3 position = child != null ? child.position : Vector3.zero;
                Vector3 lossy = child != null ? child.lossyScale : Vector3.one;
                bone.localScale = Vector3.Scale(bone.localScale, factors);
                _touched.Add(bone);
                if (child == null) return;
                child.position = position;
                child.localScale = Vector3.Scale(child.localScale, Ratio(lossy, child.lossyScale));
                _touched.Add(child);
            }

            static Vector3 Ratio(Vector3 a, Vector3 b) => new Vector3(Div(a.x, b.x), Div(a.y, b.y), Div(a.z, b.z));
            static float Div(float a, float b) => Mathf.Abs(b) < 1e-8f ? 1f : a / b;

            /// <summary>
            /// Every bone of another mesh's armature with the same name as a body bone (suffixes such as " (1)" left out)
            /// follows that body bone: it keeps the offset it had at the start, and the body bone's change in size. The
            /// body is the mesh whose bones hold the hips (else the first). Parents go first.
            /// </summary>
            internal void FollowTwins()
            {
                var body = new HashSet<Transform>();
                SkinnedMeshRenderer bodyRenderer = null;
                foreach (SkinnedMeshRenderer r in _copy.Renderers)
                {
                    if (r == null || r.bones == null) continue;
                    if (bodyRenderer == null) bodyRenderer = r;
                    bool holdsHips = false;
                    foreach (Transform b in r.bones) if (b != null && _copy.CopyOf(b) == Hips && Hips != null) { holdsHips = true; break; }
                    if (holdsHips) { bodyRenderer = r; break; }
                }
                if (bodyRenderer == null) return;
                foreach (Transform b in bodyRenderer.bones)
                    for (Transform c = _copy.CopyOf(b); c != null && body.Add(c); c = c.parent) { }

                if (_twinKeys == null)
                {
                    _twinKeys = new string[_all.Count];
                    for (int i = 0; i < _all.Count; i++) _twinKeys[i] = BoneMapper.StripBoneSuffix(_all[i].name).ToLowerInvariant();
                }
                string[] keys = _twinKeys;
                var primary = new Dictionary<string, Transform>();
                for (int i = 0; i < _all.Count; i++)
                {
                    if (!body.Contains(_all[i])) continue;
                    // A body bone the pose moved wins over one it did not; else the first, parents first.
                    if (!primary.TryGetValue(keys[i], out Transform p) || (!_touched.Contains(p) && _touched.Contains(_all[i])))
                        primary[keys[i]] = _all[i];
                }
                for (int i = 0; i < _all.Count; i++)
                {
                    Transform f = _all[i];
                    if (body.Contains(f) || !primary.TryGetValue(keys[i], out Transform p)) continue;
                    Follow(f, i, p, _index[p]);
                }
            }

            void Follow(Transform f, int fi, Transform p, int pi)
            {
                Quaternion back = Quaternion.Inverse(_startRotation[pi]);
                Quaternion turn = back * _startRotation[fi];
                Vector3 offset = back * (_startPosition[fi] - _startPosition[pi]);
                f.SetPositionAndRotation(p.position + p.rotation * offset, p.rotation * turn);
                // Size: the follower's world size changes as the body bone's did.
                f.localScale = _startLocalScale[fi];
                Vector3 want = Vector3.Scale(_startLossyScale[fi], Ratio(p.lossyScale, _startLossyScale[pi]));
                f.localScale = Vector3.Scale(_startLocalScale[fi], Ratio(want, f.lossyScale));
            }
        }
    }
}
