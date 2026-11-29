using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// The arithmetic of <see cref="CentreBlend.NarrowBand"/> and <see cref="CentreBlend.ClipAtPlane"/>
    /// (2.0.78), shared by the Grab stroke and the proportional transforms. Pure. Soft has one rule here,
    /// <see cref="SoftShare"/> (2026-11-29), the weighted average the proportional transforms always used.
    ///
    /// A vertex has up to four parts: its own (direct) and one mirrored part per live plane. Each part
    /// gets a VOTE. The strongest part votes 1. Another part's vote is 1 − (1 − fade)(1 − near): fade is
    /// the product of (1 − outside) over the planes it is mirrored across relative to the strongest
    /// (outside is 0 on the plane, 1 beyond the band, smoothstep between), and near is (its weight / the
    /// strongest weight)^16, which matters only within about a tenth of the strongest weight. The vertex moves by the parts' weighted deltas, each times its vote, over the
    /// votes' sum. So on the plane every part votes 1: the parts cancel across it as Soft's do and
    /// average along it. Beyond the band a clearly weaker part drops out and only the strongest is left.
    /// Two parts of (nearly) equal weight keep voting (nearly) alike wherever the vertex is: that happens
    /// when the brush or the selection is centred within a few millimetres of the plane, where neither
    /// side is the stronger, and a hard choice there would break the mirror (a test found it). Every vote is continuous in the weights and the
    /// position, and a vertex and its partner see the same parts with the roles swapped, so the two
    /// moves stay exact mirrors.
    /// </summary>
    internal static class CentreBlendRule
    {
        /// <summary>
        /// The narrow band's half width, in metres as the mesh is drawn at its bind pose (2.0.79). One
        /// width for every mesh of an edit, and the same whichever meshes are in it, so layers that lie on
        /// each other near the plane (trousers on a body) blend over the same band and deform alike. Until
        /// 2.0.79 it was two average edges of the whole edit, which changed with the meshes entered.
        /// </summary>
        internal const float NarrowBandMetres = 0.02f;

        /// <summary>The band in bind units for <paramref name="blend"/>: <see cref="NarrowBandMetres"/> over the edit frame's scale, or 0 for Clip at Plane.</summary>
        internal static float BandOf(CentreBlend blend, float metresPerBindUnit)
            => blend == CentreBlend.NarrowBand ? NarrowBandMetres / (metresPerBindUnit > 1e-12f ? metresPerBindUnit : 1f) : 0f;

        /// <summary>0 on the plane (a centre vertex of the map), 1 at or beyond <paramref name="band"/> from it, smoothstep between.</summary>
        internal static float Outside(float coordinate, bool onPlane, float band)
        {
            if (onPlane) return 0f;
            if (band <= 0f) return 1f;
            float u = Mathf.Clamp01(Mathf.Abs(coordinate) / band);
            return u * u * (3f - 2f * u);
        }

        /// <summary>
        /// Welded vertex <paramref name="w"/> at bind position <paramref name="bind"/>: per live plane
        /// (a map in <paramref name="maps"/>, bit k), whether it is on it (a centre vertex of the map), and
        /// how far outside the band it is. A plane that is not live counts as outside (1).
        /// </summary>
        internal static void Of(int w, Vector3 bind, float band, SymmetryMap[] maps, out Vector3 outside, out int onPlanes, out int livePlanes)
        {
            outside = Vector3.one;
            onPlanes = 0;
            livePlanes = 0;
            for (int k = 0; k < 3; k++)
            {
                SymmetryMap map = maps[k];
                if (map == null) continue;
                livePlanes |= 1 << k;
                bool on = map.SideLabels != null && (uint)w < (uint)map.SideLabels.Length && map.SideLabels[w] == VertexSide.Center;
                if (on) onPlanes |= 1 << k;
                outside[k] = Outside(bind[k], on, band);
            }
        }

        /// <summary>
        /// The part's vote: part 0 is the direct one, 1 to 3 the mirrors across X, Y, Z; <paramref name="weight"/>
        /// its weight, <paramref name="strongestWeight"/> the strongest part's.
        /// </summary>
        internal static float VoteOf(int part, int strongest, float weight, float strongestWeight, Vector3 outside)
        {
            if (part == strongest) return 1f;
            int across = Planes(part) ^ Planes(strongest);
            float fade = 1f;
            for (int k = 0; k < 3; k++)
                if ((across & (1 << k)) != 0) fade *= 1f - outside[k];
            float ratio = strongestWeight > 0f ? Mathf.Clamp01(weight / strongestWeight) : 1f;
            float near = ratio * ratio;   // ratio^16: only near-equal weights keep voting
            near *= near;
            near *= near;
            near *= near;
            return 1f - (1f - fade) * (1f - near);
        }

        static int Planes(int part) => part == 0 ? 0 : 1 << (part - 1);

        /// <summary>
        /// Replace the four weights by their voted share (weight × vote / the votes' sum), so the
        /// composite a Grab writes is Σ share × the part's delta. Nothing changes when every weight is 0.
        /// </summary>
        internal static void Share(ref float direct, ref Vector3 mirror, Vector3 outside)
        {
            int strongest = 0;
            float best = direct;
            if (mirror.x > best) { best = mirror.x; strongest = 1; }
            if (mirror.y > best) { best = mirror.y; strongest = 2; }
            if (mirror.z > best) { best = mirror.z; strongest = 3; }
            if (best <= 0f) return;
            float v0 = direct > 0f ? VoteOf(0, strongest, direct, best, outside) : 0f;
            float v1 = mirror.x > 0f ? VoteOf(1, strongest, mirror.x, best, outside) : 0f;
            float v2 = mirror.y > 0f ? VoteOf(2, strongest, mirror.y, best, outside) : 0f;
            float v3 = mirror.z > 0f ? VoteOf(3, strongest, mirror.z, best, outside) : 0f;
            float sum = v0 + v1 + v2 + v3;
            direct = direct * v0 / sum;
            mirror = new Vector3(mirror.x * v1 / sum, mirror.y * v2 / sum, mirror.z * v3 / sum);
        }

        /// <summary>
        /// SOFT, AVERAGED (the owner, 2026-11-29: "The brushes/radius must blend/average out correctly to avoid pulling
        /// one side or the other"). Replace each weight w_i by w_i · w_i / Σw: the parts averaged by their own weights,
        /// as proportional editing's averaged path has always combined them (DragCache.AccumulateAveraged). Across a
        /// plane the direct and mirrored parts still cancel by w0 − w1, exactly as before; along it they no longer add
        /// (w0 + w1, up to twice the drag on the center line) but average, (w0² + w1²) / (w0 + w1), never more than the
        /// stronger part. A part alone keeps its weight to the bit. Continuous, and a vertex and its twin see the same
        /// parts with the roles swapped, so their moves stay exact mirrors.
        /// </summary>
        internal static void SoftShare(ref float direct, ref Vector3 mirror)
        {
            float sum = direct + mirror.x + mirror.y + mirror.z;
            if (!(sum > 0f)) return;
            int parts = (direct > 0f ? 1 : 0) + (mirror.x > 0f ? 1 : 0) + (mirror.y > 0f ? 1 : 0) + (mirror.z > 0f ? 1 : 0);
            if (parts < 2) return;
            float inv = 1f / sum;
            direct *= direct * inv;
            mirror = new Vector3(mirror.x * mirror.x * inv, mirror.y * mirror.y * inv, mirror.z * mirror.z * inv);
        }

        // ── Held and not crossing ──
        // Bit k: on plane k the vertex may reach the plane but not cross it. Bit 3 + k: it is on plane
        // k (a centre vertex of the map) and keeps its coordinate there.

        /// <summary>The hold flags from the live planes and the planes the vertex is on (bit k for axis k in each).</summary>
        internal static int HoldFlags(int livePlanes, int onPlanes)
        {
            int flags = 0;
            for (int k = 0; k < 3; k++)
            {
                if ((livePlanes & (1 << k)) == 0) continue;
                flags |= (onPlanes & (1 << k)) != 0 ? 1 << (3 + k) : 1 << k;
            }
            return flags;
        }

        /// <summary><paramref name="delta"/> with each held coordinate kept and each crossing stopped at the plane.</summary>
        internal static Vector3 Hold(Vector3 start, Vector3 delta, int flags)
        {
            if (flags == 0) return delta;
            for (int k = 0; k < 3; k++)
            {
                if ((flags & (1 << (3 + k))) != 0) { delta[k] = 0f; continue; }
                if ((flags & (1 << k)) == 0) continue;
                float s = start[k], after = s + delta[k];
                if ((s > 0f && after < 0f) || (s < 0f && after > 0f)) delta[k] = -s;
            }
            return delta;
        }
    }
}
