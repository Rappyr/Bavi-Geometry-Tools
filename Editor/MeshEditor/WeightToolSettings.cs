using UnityEditor;
using UnityEngine;
using BaviGeometry.MeshEditor.Core;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// The smoothing and cleanup settings of the Weight Tools card, kept between sessions.
    /// <para>
    /// The rule is: what is hidden must be remembered. The card folds these away behind a summary
    /// line, and a folded row that echoed a silently reset default would be a lie — it would read
    /// "Laplacian · 5 · 0.50" because everything went back to its default, not because anyone
    /// chose that. What stays on screen (the Assign value, Auto-normalize, the brush speeds) is
    /// not kept here and still resets with the session.
    /// </para>
    /// <para>
    /// Values live in static fields and are written to <see cref="EditorPrefs"/> on a deferred
    /// flush. Five of them are sliders: writing on every change would write the registry once per
    /// repaint of a drag.
    /// </para>
    /// </summary>
    public static class WeightToolSettings
    {
        const string Prefix = "BMeshEditor_Weight_";
        const string AlgorithmKey = Prefix + "SmoothAlgorithm";
        const string LambdaKey = Prefix + "TaubinLambda";
        const string MuKey = Prefix + "TaubinMu";
        const string SigmaKey = Prefix + "BilateralSigma";
        const string IterationsKey = Prefix + "SmoothIterations";
        const string FactorKey = Prefix + "SmoothFactor";
        const string SpatialKey = Prefix + "SmoothSpatial";
        const string RadiusKey = Prefix + "SmoothRadius";
        const string CleanBelowKey = Prefix + "CleanBelow";

        /// <summary>Median averages a window, so more than three passes only costs time.</summary>
        public const int MedianIterationCap = 3;

        static bool _loaded, _dirty;
        static WeightSmoothAlgorithm _algorithm = WeightSmoothAlgorithm.Laplacian;
        static float _lambda = 0.5f, _mu = -0.53f, _sigma = 0.1f, _factor = 0.5f, _radius = 0.02f, _cleanBelow = 0.01f;
        static int _iterations = 5;
        static bool _spatial;

        static WeightToolSettings()
        {
            // The static fields survive everything except a domain reload, and this hook runs
            // before that, so nothing a user set can be lost without being written first.
            AssemblyReloadEvents.beforeAssemblyReload += Flush;
            EditorApplication.quitting += Flush;
        }

        static void Load()
        {
            if (_loaded) return;
            _loaded = true;
            _algorithm = (WeightSmoothAlgorithm)EditorPrefs.GetInt(AlgorithmKey, (int)WeightSmoothAlgorithm.Laplacian);
            _lambda = EditorPrefs.GetFloat(LambdaKey, 0.5f);
            _mu = EditorPrefs.GetFloat(MuKey, -0.53f);
            _sigma = EditorPrefs.GetFloat(SigmaKey, 0.1f);
            _iterations = EditorPrefs.GetInt(IterationsKey, 5);
            _factor = EditorPrefs.GetFloat(FactorKey, 0.5f);
            _spatial = EditorPrefs.GetBool(SpatialKey, false);
            _radius = EditorPrefs.GetFloat(RadiusKey, 0.02f);
            _cleanBelow = EditorPrefs.GetFloat(CleanBelowKey, 0.01f);
        }

        static void Set<T>(ref T field, T value)
        {
            Load();
            if (Equals(field, value)) return;
            field = value;
            _dirty = true;
        }

        public static WeightSmoothAlgorithm Algorithm
        {
            get { Load(); return _algorithm; }
            set => Set(ref _algorithm, value);
        }

        public static float TaubinLambda
        {
            get { Load(); return _lambda; }
            set => Set(ref _lambda, value);
        }

        public static float TaubinMu
        {
            get { Load(); return _mu; }
            set => Set(ref _mu, value);
        }

        public static float BilateralSigma
        {
            get { Load(); return _sigma; }
            set => Set(ref _sigma, value);
        }

        /// <summary>What the user typed. Median runs at most <see cref="MedianIterationCap"/>.</summary>
        public static int Iterations
        {
            get { Load(); return _iterations; }
            set => Set(ref _iterations, Mathf.Max(1, value));
        }

        /// <summary>
        /// The passes an operation actually runs. The cap belongs here and not in the field, so a
        /// typed 5 is still 5 when the algorithm changes back.
        /// </summary>
        public static int IterationsInUse =>
            Algorithm == WeightSmoothAlgorithm.Median ? Mathf.Min(Iterations, MedianIterationCap) : Iterations;

        public static float Factor
        {
            get { Load(); return _factor; }
            set => Set(ref _factor, value);
        }

        public static bool Spatial
        {
            get { Load(); return _spatial; }
            set => Set(ref _spatial, value);
        }

        public static float Radius
        {
            get { Load(); return _radius; }
            set => Set(ref _radius, Mathf.Max(0.001f, value));
        }

        public static float CleanBelow
        {
            get { Load(); return _cleanBelow; }
            set => Set(ref _cleanBelow, Mathf.Max(0f, value));
        }

        /// <summary>
        /// True when the Factor is read by the operation that will run. The plain Taubin pass
        /// ignores it; the spatial path passes it through for every algorithm.
        /// </summary>
        /// <param name="spatialApplies">
        /// False for Smooth All Bones, which has no spatial path — so under Taubin it reads no
        /// factor at all, whether or not spatial smoothing is on.
        /// </param>
        public static bool FactorIsUsed(bool spatialApplies = true) =>
            (Spatial && spatialApplies) || Algorithm != WeightSmoothAlgorithm.Taubin;

        /// <summary>
        /// The dim line beside the folded Smoothing row: the values the operation will actually
        /// read, so a folded setting is never invisible.
        /// </summary>
        /// <param name="spatialApplies">
        /// False for Smooth All Bones, which has no spatial path and would otherwise be described
        /// by a summary claiming one.
        /// </param>
        public static string SmoothSummary(bool spatialApplies = true)
        {
            string text = Algorithm + " · " + IterationsInUse + (IterationsInUse == 1 ? " pass" : " passes");
            if (FactorIsUsed(spatialApplies)) text += " · " + Factor.ToString("0.00");
            if (Algorithm == WeightSmoothAlgorithm.Taubin) text += " · λ" + TaubinLambda.ToString("0.00") + " μ" + TaubinMu.ToString("0.00");
            if (Algorithm == WeightSmoothAlgorithm.Bilateral) text += " · σ" + BilateralSigma.ToString("0.00");
            if (Spatial && spatialApplies) text += " · spatial r" + Radius.ToString("0.000");
            return text;
        }

        /// <summary>The dim line beside the folded Cleanup row.</summary>
        public static string CleanSummary() => "below " + CleanBelow.ToString("0.000");

        /// <summary>Put every remembered value back to its default and forget the stored ones.</summary>
        public static void ResetToDefaults()
        {
            _loaded = true;
            _algorithm = WeightSmoothAlgorithm.Laplacian;
            _lambda = 0.5f; _mu = -0.53f; _sigma = 0.1f;
            _iterations = 5; _factor = 0.5f; _spatial = false; _radius = 0.02f; _cleanBelow = 0.01f;
            _dirty = false;
            foreach (string key in new[] { AlgorithmKey, LambdaKey, MuKey, SigmaKey, IterationsKey,
                                           FactorKey, SpatialKey, RadiusKey, CleanBelowKey })
                EditorPrefs.DeleteKey(key);
        }

        /// <summary>Write anything changed since the last flush. Cheap when nothing changed.</summary>
        public static void Flush()
        {
            if (!_dirty) return;
            _dirty = false;
            EditorPrefs.SetInt(AlgorithmKey, (int)_algorithm);
            EditorPrefs.SetFloat(LambdaKey, _lambda);
            EditorPrefs.SetFloat(MuKey, _mu);
            EditorPrefs.SetFloat(SigmaKey, _sigma);
            EditorPrefs.SetInt(IterationsKey, _iterations);
            EditorPrefs.SetFloat(FactorKey, _factor);
            EditorPrefs.SetBool(SpatialKey, _spatial);
            EditorPrefs.SetFloat(RadiusKey, _radius);
            EditorPrefs.SetFloat(CleanBelowKey, _cleanBelow);
        }
    }
}
