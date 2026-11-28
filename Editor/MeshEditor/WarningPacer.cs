using System.Collections.Generic;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// When a repeated warning gets the full warning and when only the status bar's line (Docs/51; the owner,
    /// 2026-11-27: "if it's triggered repeatedly past a certain amount we stop it from spamming").
    /// <list type="bullet">
    /// <item>The first time is always the full warning: it is a real failure (only a vertex the tool lowered counts).</item>
    /// <item>A stroke or fill again within <see cref="GraceSeconds"/> of the last full warning: the bar's line only, so a
    /// run of strokes over the same spot does not flash the notification at each release.</item>
    /// <item>A command (Assign, Remove) is one deliberate press: full each time, under the cap.</item>
    /// <item>At most <see cref="MostPerWindow"/> full warnings in <see cref="WindowSeconds"/>; past that only the bar.</item>
    /// </list>
    /// 2026-11-28, the owner: "Now it simply doesn't trigger the warning when you need it to." The first build kept a first
    /// stroke or fill quiet (the full warning only from the second time in 10 s), meant against false warnings that were
    /// fixed at their source the same day, so a real single stroke showed only the bar line.
    /// </summary>
    internal sealed class WarningPacer
    {
        internal const double GraceSeconds = 10.0;
        internal const double WindowSeconds = 60.0;
        internal const int MostPerWindow = 3;

        readonly Queue<double> _shown = new Queue<double>();
        double _lastShown = double.NegativeInfinity;

        /// <summary>Something to warn about happened at <paramref name="now"/> (seconds). True: the full warning; false: the bar's line only.</summary>
        internal bool Trigger(double now, bool command)
        {
            while (_shown.Count > 0 && now - _shown.Peek() > WindowSeconds) _shown.Dequeue();
            if (_shown.Count >= MostPerWindow) return false;
            if (!command && now - _lastShown <= GraceSeconds) return false;
            _shown.Enqueue(now);
            _lastShown = now;
            return true;
        }
    }
}
