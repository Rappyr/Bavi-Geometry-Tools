using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace BaviGeometry.WeightTransfer
{
    /// <summary>
    /// WHICH CLOTHING VERTICES MOVED AS ONE PIECE WITH THE BODY ROUND THEM (2026-11-18, Weight Transfer's viewer, ⋮ ▸ Check Only
    /// Where the Pose Bends; the owner: a "faster optimized way to sample the animations"). A vertex whose bones, and every body
    /// bone that moves body vertices near it, all moved the same way since the matching pose (one turn, one shift, one scale)
    /// clips exactly as it did there: nothing moved against anything else round it. Check Clipping takes the matching pose's
    /// result for it instead of measuring it again: the torso of a shirt while the elbows bend, shoes in a knee bend.
    ///
    /// | Input | Means |
    /// |---|---|
    /// | A bone's motion | Its world matrix now times its world matrix in the matching pose, inverted: where the bone takes a point of the matching pose |
    /// | Motion classes | Bones whose motions take every corner of the avatar's box to within <see cref="Tolerance"/> of each other share a class (<see cref="Classes"/>) |
    /// | The body's bone boxes | For each body bone, the box of the body vertices it moves (any weight), in the matching pose and now |
    /// | A vertex's reach | A box of <see cref="Reach"/> each way round it, in the matching pose and where its class takes it now: as far as the clipping check looks for the body (its own part within 10 cm) |
    ///
    /// A vertex counts as moved as one when every bone it is weighted to (either weights) is of one class, its matching pose's
    /// distance to the body is under 9 cm (closer than the reach, so its closest body point is inside it), and every body bone
    /// of another class has its boxes clear of the vertex's reach, in the matching pose and now: a leg raised into the belly
    /// comes into the shirt's reach and makes the shirt be measured there.
    /// </summary>
    internal static class MovedAsOne
    {
        /// <summary>How far two motions may take a corner of the avatar's box apart and still be one (metres): 0.01 mm.</summary>
        public const float Tolerance = 1e-5f;

        /// <summary>How far round a vertex the body must have moved with it (metres): the clipping check's own-part reach.</summary>
        public const float Reach = 0.1f;

        /// <summary>The motions met so far, one per class, by where they take the corners of the box.</summary>
        internal sealed class Classes
        {
            readonly Vector3[] _corners = new Vector3[8];
            readonly List<Vector3[]> _moved = new List<Vector3[]>();
            public readonly List<Matrix4x4> Motions = new List<Matrix4x4>();

            public Classes(Bounds region)
            {
                for (int k = 0; k < 8; k++)
                    _corners[k] = new Vector3(
                        (k & 1) == 0 ? region.min.x : region.max.x,
                        (k & 2) == 0 ? region.min.y : region.max.y,
                        (k & 4) == 0 ? region.min.z : region.max.z);
            }

            /// <summary>The class of a motion (−1 for none known), made when no class so far is the same.</summary>
            public int Of(Matrix4x4? motion)
            {
                if (motion == null) return -1;
                Matrix4x4 m = motion.Value;
                var moved = new Vector3[8];
                for (int k = 0; k < 8; k++) moved[k] = m.MultiplyPoint3x4(_corners[k]);
                for (int c = 0; c < _moved.Count; c++)
                {
                    bool same = true;
                    for (int k = 0; k < 8 && same; k++) same = (moved[k] - _moved[c][k]).sqrMagnitude <= Tolerance * Tolerance;
                    if (same) return c;
                }
                _moved.Add(moved);
                Motions.Add(m);
                return _moved.Count - 1;
            }

            /// <summary>The class of each motion.</summary>
            public int[] OfAll(Matrix4x4?[] motions)
            {
                var classes = new int[motions?.Length ?? 0];
                for (int b = 0; b < classes.Length; b++) classes[b] = Of(motions[b]);
                return classes;
            }
        }

        /// <summary>
        /// Each welded vertex of one mesh: moved as one piece with the body round it (see the class). <paramref name="stillA"/> and
        /// <paramref name="stillB"/> are the mesh in the matching pose (welded) with its two sets of weights (B may be null),
        /// <paramref name="firstSplit"/> each welded vertex's first split vertex, <paramref name="weightsA"/> and
        /// <paramref name="weightsB"/> the two sets (B may be null), <paramref name="meshClass"/> the class of each of the renderer's
        /// bones, <paramref name="stillSignedA"/> and <paramref name="stillSignedB"/> each side's signed distance in the matching pose
        /// (B may be null), and the body's bones' classes and boxes. Reads only.
        /// </summary>
        public static bool[] Vertices(Vector3[] stillA, Vector3[] stillB, int[] firstSplit, BoneWeight[] weightsA, BoneWeight[] weightsB, int[] meshClass,
            float[] stillSignedA, float[] stillSignedB, Classes classes, int[] bodyClass, Bounds[] bodyBoxStill, Bounds[] bodyBoxNow, out int count)
        {
            int n = stillA.Length;
            var unbent = new bool[n];
            // For each class, the body bones of another class that move any body vertex: only those can break a vertex of it.
            int classCount = classes.Motions.Count;
            var others = new List<int>[classCount];
            for (int c = 0; c < classCount; c++)
            {
                others[c] = new List<int>();
                for (int b = 0; b < bodyClass.Length; b++)
                    if (bodyClass[b] != c && (Meets(bodyBoxStill[b]) || Meets(bodyBoxNow[b]))) others[c].Add(b);
            }
            int Common(BoneWeight w, int c)
            {
                void One(int bone, float weight)
                {
                    if (weight <= 0f || c == -2) return;
                    int k = bone >= 0 && bone < meshClass.Length ? meshClass[bone] : -1;
                    c = k < 0 ? -2 : c == -1 ? k : c == k ? c : -2;
                }
                One(w.boneIndex0, w.weight0);
                One(w.boneIndex1, w.weight1);
                One(w.boneIndex2, w.weight2);
                One(w.boneIndex3, w.weight3);
                return c;
            }
            Parallel.For(0, n, i =>
            {
                int s = firstSplit[i];
                if (s < 0 || s >= weightsA.Length) return;
                int c = Common(weightsA[s], -1);
                if (weightsB != null && s < weightsB.Length) c = Common(weightsB[s], c);
                if (c < 0) return;   // bones of two motions, or one not known
                if (!Near(stillSignedA, i) || (stillSignedB != null && !Near(stillSignedB, i))) return;
                // The reach round the vertex with each set of weights, in the matching pose and where its class takes it now.
                var reachStill = new Bounds(stillA[i], Vector3.one * (2f * Reach));
                if (stillB != null && i < stillB.Length) reachStill.Encapsulate(new Bounds(stillB[i], Vector3.one * (2f * Reach)));
                Matrix4x4 motion = classes.Motions[c];
                var reachNow = new Bounds(motion.MultiplyPoint3x4(reachStill.center), Vector3.zero);
                for (int k = 0; k < 8; k++)
                    reachNow.Encapsulate(motion.MultiplyPoint3x4(new Vector3(
                        (k & 1) == 0 ? reachStill.min.x : reachStill.max.x,
                        (k & 2) == 0 ? reachStill.min.y : reachStill.max.y,
                        (k & 4) == 0 ? reachStill.min.z : reachStill.max.z)));
                foreach (int b in others[c])
                    if ((Meets(bodyBoxStill[b]) && bodyBoxStill[b].Intersects(reachStill)) || (Meets(bodyBoxNow[b]) && bodyBoxNow[b].Intersects(reachNow))) return;
                unbent[i] = true;
            });
            count = 0;
            foreach (bool u in unbent) if (u) count++;
            return unbent;
        }

        /// <summary>The vertex was within 9 cm of the body in the matching pose (its closest body point inside its reach).</summary>
        static bool Near(float[] signed, int i) => signed != null && i < signed.Length && Mathf.Abs(signed[i]) < 0.9f * Reach;

        /// <summary>A box of some vertex (a box of negative size has none).</summary>
        static bool Meets(Bounds a) => a.size.x >= 0f;

        /// <summary>A box of no vertex.</summary>
        public static Bounds Empty => new Bounds(Vector3.zero, -Vector3.one);

        /// <summary>
        /// Each body bone's box of the vertices it moves: <paramref name="positions"/> welded, <paramref name="weights"/> per
        /// split vertex, <paramref name="weldedToSplit"/> each welded vertex's first split vertex.
        /// </summary>
        public static Bounds[] BoneBoxes(Vector3[] positions, BoneWeight[] weights, int[] weldedToSplit, int boneCount)
        {
            var min = new Vector3[boneCount];
            var max = new Vector3[boneCount];
            var any = new bool[boneCount];
            void Add(int bone, float weight, Vector3 p)
            {
                if (weight <= 0f || bone < 0 || bone >= boneCount) return;
                if (!any[bone]) { min[bone] = max[bone] = p; any[bone] = true; return; }
                min[bone] = Vector3.Min(min[bone], p);
                max[bone] = Vector3.Max(max[bone], p);
            }
            for (int w = 0; w < positions.Length && w < weldedToSplit.Length; w++)
            {
                int i = weldedToSplit[w];
                if (i < 0 || i >= weights.Length) continue;
                BoneWeight bw = weights[i];
                Vector3 p = positions[w];
                Add(bw.boneIndex0, bw.weight0, p);
                Add(bw.boneIndex1, bw.weight1, p);
                Add(bw.boneIndex2, bw.weight2, p);
                Add(bw.boneIndex3, bw.weight3, p);
            }
            var boxes = new Bounds[boneCount];
            for (int b = 0; b < boneCount; b++)
            {
                if (!any[b]) { boxes[b] = Empty; continue; }
                boxes[b] = new Bounds();
                boxes[b].SetMinMax(min[b], max[b]);
            }
            return boxes;
        }
    }
}
