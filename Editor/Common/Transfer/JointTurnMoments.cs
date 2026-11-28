using System;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// CHECK CLIPPING'S MOMENTS BY HOW FAR THE JOINTS TURN (2026-11-18, the owner: four moments a second "lose parts in which it
    /// did clip"; sample "where clipping is to be expected the worst ... when the joint bends either the most in the animation
    /// or the specific pinching point that is still visible"). Weight Transfer's viewer, ⋮ ▸ Check Clipping by Joint Turn.
    ///
    /// The test animation is sampled every <see cref="SampleSeconds"/> on the skeleton copy (bones only, no mesh is baked), and
    /// each sample's pose is compared with the moments already picked:
    ///
    /// | Rule | Why |
    /// |---|---|
    /// | A sample is picked when, against every moment picked before, some bone has turned <see cref="StepDegrees"/> or more | Evenly through each bend, so the point where skin pinches but can still be seen is passed every 10°, wherever in the bend it is |
    /// | Each bone's farthest turns from the matching pose are picked too, unless a moment within a quarter step is already there | "When the joint bends the most" |
    /// | A pose already picked is not picked again | The way back of a bend passes the same poses as the way out; a pose shared by two moves is checked once |
    /// | Scale and the bones' own moves count too: a change of 1% of a bone's scale, or a move of 1% of its length, counts as 1° | The scale tests (breasts, butt, thighs) are sampled by how much they change, as the turns are |
    ///
    /// Pure math over the sampled poses: <see cref="Pick"/> takes a function that poses the copy and reads the bones. Bones that
    /// never move in the loop are not compared; the ones that move most are compared first.
    /// </summary>
    public static class JointTurnMoments
    {
        /// <summary>
        /// How far any bone turns between two moments, at most (degrees). 10° (2026-11-18; 5° at first): at 5° Full range of
        /// motion took 372 moments and about 2.6 times the old plan's time on the owner's machine, and the owner: "simply reducing
        /// the amount is the way to make it process more efficiently/faster". "Where clipping starts" still adds finer moments.
        /// </summary>
        public const float StepDegrees = 10f;

        /// <summary>How often the animation is sampled (seconds); the viewer's Time moves in the same steps.</summary>
        public const float SampleSeconds = 0.01f;

        /// <summary>A bone's turn below this is not a "farthest turn" of its own (degrees).</summary>
        public const float PeakAtLeast = 2f;

        /// <summary>One bone's local pose: its rotation, position and scale against its parent.</summary>
        public struct BonePose
        {
            public Quaternion Rotation;
            public Vector3 Position, Scale;

            public BonePose(Quaternion rotation, Vector3 position, Vector3 scale)
            {
                Rotation = rotation;
                Position = position;
                Scale = scale;
            }
        }

        /// <summary>The moments picked, in time order, and for each whether the next one is its neighbor in the pose (within two steps).</summary>
        public sealed class Plan
        {
            public float[] Times;
            /// <summary>The moment and the next one are within two steps of each other: the poses between them are a bend between the two.</summary>
            public bool[] JoinsNext;
            /// <summary>How many samples were read, how many bones moved, and how many moments are farthest turns.</summary>
            public int Samples, MovingBones, Peaks;
            /// <summary>
            /// For each sample (every <see cref="SampleStep"/> seconds from 0), the moment (an index into <see cref="Times"/>) whose
            /// pose is nearest: the viewer shows its clipping while the animation plays (the way back of a bend shows the way out's).
            /// </summary>
            public int[] NearestAt;
            public float SampleStep;

            /// <summary>The moment whose pose is nearest the animation's at <paramref name="seconds"/> (−1 for none).</summary>
            public int NearestTo(float seconds)
            {
                if (NearestAt == null || NearestAt.Length == 0 || SampleStep <= 0f) return -1;
                int i = Mathf.RoundToInt(seconds / SampleStep) % NearestAt.Length;
                return NearestAt[i < 0 ? i + NearestAt.Length : i];
            }
        }

        /// <summary>
        /// One bone's distance between two poses, in degrees: its turn, or its scale or its own move as a percentage of its
        /// length in the matching pose (<paramref name="still"/>), 1% as 1°.
        /// </summary>
        public static float BoneDistance(BonePose a, BonePose b, BonePose still)
        {
            float d = Quaternion.Angle(a.Rotation, b.Rotation);
            d = Mathf.Max(d, 100f * Vector3.Distance(a.Position, b.Position) / Length(still));
            for (int k = 0; k < 3; k++)
            {
                float sa = Mathf.Abs(a.Scale[k]), sb = Mathf.Abs(b.Scale[k]);
                if (sa > 1e-6f && sb > 1e-6f) d = Mathf.Max(d, 100f * Mathf.Abs(Mathf.Log(sa / sb)));
            }
            return d;
        }

        /// <summary>How far two poses of the same bones are apart: the most any bone differs (<see cref="BoneDistance"/>).</summary>
        public static float Distance(BonePose[] a, BonePose[] b, BonePose[] still)
        {
            float most = 0f;
            for (int i = 0; i < a.Length && i < b.Length; i++) most = Mathf.Max(most, BoneDistance(a[i], b[i], still[i]));
            return most;
        }

        static float Length(BonePose still) => Mathf.Max(still.Position.magnitude, 0.01f);

        /// <summary>A sample's moving bones as plain numbers, so two samples compare without an arc cosine or a logarithm.</summary>
        struct Feature
        {
            public Quaternion Q;
            public Vector3 P;      // the position over the bone's length, in percent
            public Vector3 LogS;   // the logarithm of the scale, in percent
        }

        /// <summary>Every moving bone of <paramref name="a"/> and <paramref name="b"/> is closer than the step these limits were made for.</summary>
        static bool Within(Feature[] a, Feature[] b, float cosHalf, float percent)
        {
            float percent2 = percent * percent;
            for (int i = 0; i < a.Length; i++)
            {
                Quaternion p = a[i].Q, q = b[i].Q;
                float dot = Mathf.Abs(p.x * q.x + p.y * q.y + p.z * q.z + p.w * q.w);
                if (dot < cosHalf) return false;   // turned the step or more
                if ((a[i].P - b[i].P).sqrMagnitude >= percent2) return false;
                Vector3 s = a[i].LogS - b[i].LogS;
                if (Mathf.Abs(s.x) >= percent || Mathf.Abs(s.y) >= percent || Mathf.Abs(s.z) >= percent) return false;
            }
            return true;
        }

        /// <summary>
        /// The moments of a loop of <paramref name="seconds"/>: <paramref name="poseAt"/> poses the copy at a time and returns its
        /// bones (the same bones, in the same order, each time); <paramref name="still"/> is the matching pose's.
        /// </summary>
        public static Plan Pick(float seconds, Func<float, BonePose[]> poseAt, BonePose[] still,
            float step = StepDegrees, float sample = SampleSeconds)
        {
            int count = seconds > 0f ? Mathf.Max(1, Mathf.RoundToInt(seconds / sample)) : 1;
            var poses = new BonePose[count][];
            var times = new float[count];
            for (int i = 0; i < count; i++)
            {
                times[i] = Mathf.Round(seconds * i / count * 100f) / 100f;
                poses[i] = poseAt(times[i]);
            }

            // Each bone's turn from the matching pose at every sample; the bones that move, the farthest-moving first.
            int bones = still.Length;
            var turn = new float[bones][];
            var most = new float[bones];
            var moving = new List<int>();
            for (int b = 0; b < bones; b++)
            {
                turn[b] = new float[count];
                for (int i = 0; i < count; i++)
                {
                    turn[b][i] = BoneDistance(poses[i][b], still[b], still[b]);
                    most[b] = Mathf.Max(most[b], turn[b][i]);
                }
                if (most[b] >= 0.01f) moving.Add(b);
            }
            moving.Sort((x, y) => most[y].CompareTo(most[x]));
            var features = new Feature[count][];
            for (int i = 0; i < count; i++)
            {
                features[i] = new Feature[moving.Count];
                for (int k = 0; k < moving.Count; k++)
                {
                    int b = moving[k];
                    BonePose p = poses[i][b];
                    Vector3 s = p.Scale;
                    features[i][k] = new Feature
                    {
                        Q = p.Rotation,
                        P = p.Position * (100f / Length(still[b])),
                        LogS = 100f * new Vector3(Log(s.x), Log(s.y), Log(s.z)),
                    };
                }
            }
            float CosHalf(float degrees) => Mathf.Cos(0.5f * degrees * Mathf.Deg2Rad);

            // Evenly through every bend: a sample a step or more from every moment picked so far.
            var picked = new List<int>();
            float cosStep = CosHalf(step);
            for (int i = 0; i < count; i++)
            {
                bool near = false;
                // The last moments first: the motion is smooth, so the one just picked is the likeliest to be near.
                for (int k = picked.Count - 1; k >= 0 && !near; k--) near = Within(features[i], features[picked[k]], cosStep, step);
                if (!near) picked.Add(i);
            }

            // Each moving bone's farthest turns from the matching pose: where its turn stops growing (the first sample of a hold).
            var extra = new List<int>();
            foreach (int b in moving)
                for (int i = 0; i < count && count > 1; i++)
                {
                    float t = turn[b][i], before = turn[b][(i + count - 1) % count], after = turn[b][(i + 1) % count];
                    if (t >= PeakAtLeast && t > before && t >= after) extra.Add(i);
                }
            extra.Sort();
            int peaks = 0;
            float cosQuarter = CosHalf(0.25f * step);
            foreach (int i in extra)
            {
                bool near = false;
                for (int k = 0; k < picked.Count && !near; k++) near = Within(features[i], features[picked[k]], cosQuarter, 0.25f * step);
                if (near) continue;
                picked.Add(i);
                peaks++;
            }

            picked.Sort();
            var plan = new Plan
            {
                Times = new float[picked.Count], JoinsNext = new bool[picked.Count], Samples = count, MovingBones = moving.Count, Peaks = peaks,
            };
            float cosTwo = CosHalf(2f * step);
            for (int k = 0; k < picked.Count; k++)
            {
                plan.Times[k] = times[picked[k]];
                plan.JoinsNext[k] = k + 1 < picked.Count && Within(features[picked[k]], features[picked[k + 1]], cosTwo, 2f * step);
            }
            // Each sample's nearest moment by pose, the farthest bone deciding (no arc cosine: 2·√(2(1 − |q·q'|)) is the turn, near enough).
            plan.SampleStep = seconds > 0f ? seconds / count : sample;
            plan.NearestAt = new int[count];
            for (int i = 0; i < count; i++)
            {
                int best = 0;
                float bestDistance = float.MaxValue;
                for (int k = 0; k < picked.Count; k++)
                {
                    float d = Apart(features[i], features[picked[k]], bestDistance);
                    if (d < bestDistance) { bestDistance = d; best = k; }
                }
                plan.NearestAt[i] = best;
            }
            return plan;
        }

        /// <summary>How far two samples are apart in degrees (a percent of scale or length as a degree), stopping once past <paramref name="stopAt"/>.</summary>
        static float Apart(Feature[] a, Feature[] b, float stopAt)
        {
            float most = 0f;
            for (int i = 0; i < a.Length && most < stopAt; i++)
            {
                Quaternion p = a[i].Q, q = b[i].Q;
                float dot = Mathf.Min(1f, Mathf.Abs(p.x * q.x + p.y * q.y + p.z * q.z + p.w * q.w));
                float turn = 2f * Mathf.Sqrt(2f * (1f - dot)) * Mathf.Rad2Deg;
                Vector3 s = a[i].LogS - b[i].LogS;
                float d = Mathf.Max(turn, Mathf.Max((a[i].P - b[i].P).magnitude, Mathf.Max(Mathf.Abs(s.x), Mathf.Max(Mathf.Abs(s.y), Mathf.Abs(s.z)))));
                if (d > most) most = d;
            }
            return most;
        }

        static float Log(float s) => Mathf.Log(Mathf.Max(Mathf.Abs(s), 1e-6f));
    }
}
