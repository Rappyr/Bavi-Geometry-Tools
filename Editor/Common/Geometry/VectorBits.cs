using System;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// "DID THIS VALUE CHANGE?" ASKED SO THE ANSWER IS EXACT (Docs/34, stage S3). The speed pass
    /// redoes work only for the vertices whose inputs changed, and its rule is the same result to
    /// the bit as redoing all of it. So "unchanged" has to mean the same bits, not the same value:
    ///
    /// | Case | <c>a == b</c> says | These say | Why it matters |
    /// |---|---|---|---|
    /// | +0 and -0 | equal | different | A box's min keeps whichever zero it met first, and a skinned sum can carry the sign |
    /// | NaN and the same NaN | different | different | Treated as changed: the work is redone, and redoing it gives what a full pass gives |
    ///
    /// Everything else is compared as floats first, which is the cheap test and decides almost
    /// every case; only two equal zeros fall through to the bit test.
    /// </summary>
    internal static class VectorBits
    {
        /// <summary>True when <paramref name="a"/> and <paramref name="b"/> differ in any bit, or either holds a NaN.</summary>
        internal static bool Differ(Vector3 a, Vector3 b)
        {
            if (a.x != b.x || a.y != b.y || a.z != b.z) return true;
            return Zero(a.x, b.x) || Zero(a.y, b.y) || Zero(a.z, b.z);
        }

        /// <summary>The same rule for all sixteen entries of a matrix.</summary>
        internal static bool Differ(in Matrix4x4 a, in Matrix4x4 b)
        {
            if (a.m00 != b.m00 || a.m10 != b.m10 || a.m20 != b.m20 || a.m30 != b.m30
                || a.m01 != b.m01 || a.m11 != b.m11 || a.m21 != b.m21 || a.m31 != b.m31
                || a.m02 != b.m02 || a.m12 != b.m12 || a.m22 != b.m22 || a.m32 != b.m32
                || a.m03 != b.m03 || a.m13 != b.m13 || a.m23 != b.m23 || a.m33 != b.m33) return true;
            return Zero(a.m00, b.m00) || Zero(a.m10, b.m10) || Zero(a.m20, b.m20) || Zero(a.m30, b.m30)
                || Zero(a.m01, b.m01) || Zero(a.m11, b.m11) || Zero(a.m21, b.m21) || Zero(a.m31, b.m31)
                || Zero(a.m02, b.m02) || Zero(a.m12, b.m12) || Zero(a.m22, b.m22) || Zero(a.m32, b.m32)
                || Zero(a.m03, b.m03) || Zero(a.m13, b.m13) || Zero(a.m23, b.m23) || Zero(a.m33, b.m33);
        }

        /// <summary>Two floats already known equal: do they still differ, as +0 and -0?</summary>
        static bool Zero(float a, float b) => a == 0f && BitConverter.SingleToInt32Bits(a) != BitConverter.SingleToInt32Bits(b);
    }
}
