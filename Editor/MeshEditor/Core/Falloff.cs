using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// The falloff curves (Blender's proportional-editing curves, the same eight shapes since 2.0.36): how strongly a vertex at <c>t</c> of the way from
    /// a brush's centre (0) to its rim (1) is affected. One copy for every brush, proportional
    /// editing and the footprint (Core/Footprint.cs); it used to live inside ProportionalEdit,
    /// which every brush then had to reach into.
    /// </summary>
    public static class Falloff
    {
        /// <summary>
        /// The curve with its outer part eased to zero: <see cref="Evaluate(float, FalloffType)"/> times
        /// <see cref="EaseOut"/>. Elastic Grab weighs by it (2.0.86). A wide reach stretches a curve's
        /// edge with it: Sphere and Root drop almost straight down at their edge, Constant stops dead,
        /// Linear and Inverse Square end on a corner, and over 2.5 brush radii and a long drag that edge
        /// shows as a fold. Eased, every curve ends flat at the reach; inside
        /// <paramref name="easeFrom"/> it is the curve unchanged. 1 is the curve itself.
        /// </summary>
        public static float Evaluate(float t, FalloffType type, float easeFrom)
        {
            float f = Evaluate(t, type);
            return easeFrom >= 1f ? f : f * EaseOut(t, easeFrom);
        }

        /// <summary>
        /// The same, with the curve's ends made soft (<see cref="Soft"/>) when <paramref name="soft"/>
        /// is set: Soft Ends, the geometry tools' setting (2.0.89).
        /// </summary>
        public static float Evaluate(float t, FalloffType type, float easeFrom, bool soft)
        {
            float f = soft ? Soft(t, type) : Evaluate(t, type);
            return easeFrom >= 1f ? f : f * EaseOut(t, easeFrom);
        }

        /// <summary>
        /// SOFT ENDS (2.0.89; Docs/12, "2.0.89: Soft Ends"). The curve, starting flat at the centre and
        /// ending flat at the rim. A coarse layer bends only at its vertices; between two of them it
        /// follows the straight line, while a denser layer under it follows the curve. A point at the
        /// centre (Root, Sharp, Linear, Random) or a steep drop at the rim (Sphere, Root, Constant, and
        /// the corner Linear and Inverse Square end on) bulges above that line, and the layer under it
        /// came through: on two real layers 3 mm apart, a coarse edge a quarter of the brush radius
        /// long, a 3 cm brush and a 2 cm grab, Constant by 17 mm, Sharp by 0.8 (SoftEndsLayeredTests).
        /// Soft, no curve does. The rounding and the ease are sized so no curve bends much harder than
        /// Smooth, the default, which is unchanged.
        ///
        /// | Curve | The centre | The rim |
        /// |---|---|---|
        /// | Smooth | as it is | as it is |
        /// | Sphere | as it is (flat) | eased from half the radius |
        /// | Root | rounded over a quarter of the radius | eased from half the radius |
        /// | Inverse Square | as it is (flat) | eased from three quarters |
        /// | Sharp | rounded over 0.4 of the radius (as round as Smooth there) | as it is (flat) |
        /// | Linear, Random | rounded over a quarter | eased from three quarters |
        /// | Constant | as it is (flat) | eased from 0.4 of the radius |
        /// </summary>
        public static float Soft(float t, FalloffType type)
        {
            t = Mathf.Clamp01(t);
            float round = SoftCentre(type), easeFrom = SoftRimFrom(type);
            float f = Evaluate(round > 0f ? Rounded(t, round) : t, type);
            return easeFrom < 1f ? f * EaseOut(t, easeFrom) : f;
        }

        /// <summary>Over what share of the radius <see cref="Soft"/> rounds the curve's centre; 0 where it starts flat.</summary>
        public static float SoftCentre(FalloffType type)
            => type == FalloffType.Sharp ? 0.4f
             : type == FalloffType.Root || type == FalloffType.Linear || type == FalloffType.Random ? 0.25f : 0f;

        /// <summary>From what share of the radius <see cref="Soft"/> eases the curve to zero; 1 where it ends flat.</summary>
        public static float SoftRimFrom(FalloffType type)
        {
            switch (type)
            {
                case FalloffType.Constant:
                    return 0.4f;
                case FalloffType.Sphere:
                case FalloffType.Root:
                    return 0.5f;
                case FalloffType.InverseSquare:
                case FalloffType.Linear:
                case FalloffType.Random:
                    return 0.75f;
                default:
                    return 1f;
            }
        }

        /// <summary>
        /// The distance with its centre rounded over <paramref name="c"/>: t * t / (2c) inside it,
        /// t - c / 2 past it, scaled so the rim stays at 1. Smooth where the two meet (same value,
        /// same slope), and flat at the centre, so any curve of it starts flat.
        /// </summary>
        static float Rounded(float t, float c)
        {
            float r = t < c ? t * t / (2f * c) : t - c * 0.5f;
            return r / (1f - c * 0.5f);
        }

        /// <summary>
        /// 1 up to <paramref name="easeFrom"/> of the way to the rim, then down to 0 at the rim along a
        /// smoothstep, flat at both ends: the weight and its slope both reach 0 at the rim, whatever
        /// curve it multiplies.
        /// </summary>
        public static float EaseOut(float t, float easeFrom)
        {
            if (t <= easeFrom) return 1f;
            if (t >= 1f) return 0f;
            float u = (t - easeFrom) / (1f - easeFrom);
            return 1f - u * u * (3f - 2f * u);
        }

        public static float Evaluate(float t, FalloffType type)
        {
            t = Mathf.Clamp01(t);
            switch (type)
            {
                case FalloffType.Smooth:
                    // Hermite smoothstep: 3t² - 2t³ (inverted: 1 at center, 0 at edge)
                    float s = 1f - t;
                    return s * s * (3f - 2f * s);

                case FalloffType.Sphere:
                    return Mathf.Sqrt(Mathf.Max(0f, 1f - t * t));

                case FalloffType.Root:
                    return Mathf.Sqrt(Mathf.Max(0f, 1f - t));

                case FalloffType.InverseSquare:
                    // Blender's: d(2 - d) with d = 1 - t, which is 1 - t². Until 2.0.36 this was
                    // (1 - t)², Blender's Sharp.
                    return 1f - t * t;

                case FalloffType.Sharp:
                    // Blender's: d² with d = 1 - t. Until 2.0.36 this was (1 - t)³.
                    float sh = 1f - t;
                    return sh * sh;

                case FalloffType.Linear:
                    return 1f - t;

                case FalloffType.Constant:
                    return 1f;

                case FalloffType.Random:
                    // Deterministic but varied — hash based on t
                    return (1f - t) * Frac(Mathf.Sin(t * 12345.6789f) * 43758.5453f);

                default:
                    return 1f - t;
            }
        }

        static float Frac(float v) => v - Mathf.Floor(v);

        /// <summary>The curve's name as Blender writes it: "Inverse Square", not "InverseSquare".</summary>
        public static string Name(FalloffType type) => type == FalloffType.InverseSquare ? "Inverse Square" : type.ToString();

        /// <summary>What the curve does, in one line, for its tooltip.</summary>
        public static string Description(FalloffType type)
        {
            switch (type)
            {
                case FalloffType.Smooth: return "Full near the center, easing out to nothing at the edge (the default).";
                case FalloffType.Sphere: return "Stays near full for most of the radius, then drops steeply at the edge.";
                case FalloffType.Root: return "Drops slowly at first, then quickly near the edge.";
                case FalloffType.InverseSquare: return "Rounded: 1 − t², near full well out from the center.";
                case FalloffType.Sharp: return "Strong only close to the center: (1 − t)².";
                case FalloffType.Linear: return "Falls evenly from the center to the edge.";
                case FalloffType.Constant: return "Full everywhere inside the radius, nothing outside.";
                default: return "Irregular strength under a linear limit, for a rough, uneven effect.";
            }
        }
    }
}
