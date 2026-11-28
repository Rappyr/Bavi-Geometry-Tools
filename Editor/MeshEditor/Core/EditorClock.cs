using System;
using UnityEditor;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// The one clock the Mesh Editor's time-based throttles read: the skinned display's drag
    /// throttle and click cooldown, the proportional radius throttle, the modal Ctrl+Scroll
    /// debounce, and the weight brush's held-still Smooth ticks.
    ///
    /// Why it exists. Each of those read <see cref="EditorApplication.timeSinceStartup"/>
    /// directly, so a test or benchmark that drives sixty frames in a tight loop measured how
    /// fast the loop ran rather than what a frame costs: most "frames" landed inside a cooldown
    /// and did nothing. A test sets <see cref="Now"/> to its own clock and advances it one frame
    /// at a time; <see cref="Reset"/> puts the editor's clock back. Nothing in the editor sets it.
    /// </summary>
    internal static class EditorClock
    {
        static readonly Func<double> Editor = () => EditorApplication.timeSinceStartup;

        /// <summary>Seconds since the editor started, or a test's own clock.</summary>
        internal static Func<double> Now = Editor;

        /// <summary>Back to the editor's clock. Tests call it in their tear-down.</summary>
        internal static void Reset() => Now = Editor;
    }
}
