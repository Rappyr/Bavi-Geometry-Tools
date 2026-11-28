using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// CONSOLE LINES BY WHO NEEDS THEM (2.0.93; the owner: "there is such a thing as too much information").
    /// The Console shows what a person acts on: one line when a run or a save ends, with its result, and
    /// warnings and errors. Everything else (timings, matching counts, solver internals, one line per file
    /// written) is detail. A detail line always goes into the open run logs whose prefix it carries
    /// (Docs/11), and into the Console only while Verbose Console Logs is on
    /// (Tools ▸ Bavi-Geometry ▸ Diagnostics). Safe to call from worker threads.
    /// </summary>
    public static class BaviLog
    {
        const string VerbosePrefKey = "BaviGeometry.VerboseConsole";

        /// <summary>Test hook: overrides the preference.</summary>
        internal static bool? VerboseOverride;

        // Read once on the main thread: EditorPrefs cannot be read from a worker thread.
        static volatile bool _verbose;

        [InitializeOnLoadMethod]
        static void Load() => _verbose = EditorPrefs.GetBool(VerbosePrefKey, false);

        /// <summary>Detail lines in the Console too. Off by default; stored in EditorPrefs (this machine).</summary>
        public static bool Verbose
        {
            get => VerboseOverride ?? _verbose;
            set
            {
                _verbose = value;
                EditorPrefs.SetBool(VerbosePrefKey, value);
            }
        }

        /// <summary>
        /// A detail line, with its tool's prefix ("[Shape Transfer] …"): the run logs always, the Console
        /// only with <see cref="Verbose"/> on.
        /// </summary>
        public static void Detail(string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            if (Verbose) Debug.Log(message);   // the run logs copy it from the Console
            else RunLog.CaptureDetail(message);
        }
    }
}
