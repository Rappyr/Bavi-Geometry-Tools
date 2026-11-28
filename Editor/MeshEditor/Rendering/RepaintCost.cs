using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace BaviGeometry.MeshEditor.Rendering
{
    /// <summary>
    /// WHAT A SCENE VIEW EVENT COSTS, measured on the user's own machine while they work (Docs/23,
    /// step M0). Switched on from Tools ▸ Bavi-Geometry ▸ Diagnostics ▸ Measure Repaint Cost, during
    /// a Mesh Editor session (until 2.0.69 the Shift+right-click menu's View ▸ Debug; until 2.0.90 under
    /// Tools ▸ Bavi ▸ Geometry). The path and priority are in <see cref="BaviGeometry.Common.BaviMenu"/>.
    /// It records the next <see cref="RepaintsToRecord"/> repaints, every layer of each, and the
    /// mouse events between them (where a tool does its work), then writes one [Mesh Editor] line
    /// to the Console and the run log and switches itself off.
    ///
    /// CPU time only: a draw call returns before the GPU has drawn, so the GPU's share shows in the
    /// repaint rate, not in the layers. Off, it costs one flag test per event.
    /// </summary>
    internal static class RepaintCost
    {
        internal const int RepaintsToRecord = 150;

        internal const int Picture = 0, Field = 1, Wire = 2, Clipping = 3, Dots = 4, Rings = 5, Brush = 6, Hover = 7, OverlaySync = 8, Selection = 9, WeightFaces = 10;
        static readonly string[] LayerNames = { "picture", "proportional field", "wireframe", "clipping", "vertex dots", "rings", "brush cursor", "hover raycast", "overlay upload", "edge and face selection", "weights on faces" };

        static readonly List<double>[] _layers = new List<double>[LayerNames.Length];
        static readonly double[] _thisRepaint = new double[LayerNames.Length];
        static readonly List<double> _repaints = new List<double>();
        static readonly List<double> _drags = new List<double>();
        static readonly List<double> _moves = new List<double>();
        static readonly List<double> _others = new List<double>();
        static readonly Stopwatch _event = new Stopwatch();
        static readonly Stopwatch _layer = new Stopwatch();
        static readonly Stopwatch _span = new Stopwatch();
        static int _depth;

        internal static bool Recording { get; private set; }

        const string MenuPath = BaviGeometry.Common.BaviMenu.MeasureRepaintCost;

        [UnityEditor.MenuItem(MenuPath, priority = BaviGeometry.Common.BaviMenu.MeasureRepaintCostPriority)]
        static void StartFromMenu()
        {
            Start();
            UnityEditor.SceneView.RepaintAll();
        }

        [UnityEditor.MenuItem(MenuPath, true)]
        static bool CanStartFromMenu() => MeshEditorSession.IsActive && !Recording;

        internal static void Start()
        {
            for (int i = 0; i < _layers.Length; i++) (_layers[i] ??= new List<double>()).Clear();
            _repaints.Clear(); _drags.Clear(); _moves.Clear(); _others.Clear();
            _span.Restart();
            _depth = 0;
            Recording = true;
            Debug.Log($"[Mesh Editor] Measuring the next {RepaintsToRecord} repaints: work as usual (hover, a stroke, a drag); the result follows here.");
        }

        internal static void BeginEvent()
        {
            if (!Recording || _depth++ > 0) return;
            for (int i = 0; i < _thisRepaint.Length; i++) _thisRepaint[i] = 0;
            _event.Restart();
        }

        internal static void EndEvent(EventType type)
        {
            if (!Recording || --_depth > 0) return;
            _event.Stop();
            double ms = _event.Elapsed.TotalMilliseconds;
            switch (type)
            {
                case EventType.Repaint:
                    _repaints.Add(ms);
                    for (int i = 0; i < _layers.Length; i++) _layers[i].Add(_thisRepaint[i]);
                    break;
                case EventType.MouseDrag: _drags.Add(ms); break;
                case EventType.MouseMove: _moves.Add(ms); break;
                case EventType.Layout: break;   // Unity's own pass before each event; not the editor's work
                default: _others.Add(ms); break;
            }
            if (_repaints.Count >= RepaintsToRecord) Report();
        }

        internal static void BeginLayer()
        {
            if (Recording) _layer.Restart();
        }

        internal static void EndLayer(int layer)
        {
            if (!Recording) return;
            _layer.Stop();
            _thisRepaint[layer] += _layer.Elapsed.TotalMilliseconds;
        }

        static void Report()
        {
            Recording = false;
            _span.Stop();
            var c = CultureInfo.InvariantCulture;
            var s = new StringBuilder();
            double seconds = _span.Elapsed.TotalSeconds;
            s.AppendFormat(c, "[Mesh Editor] Repaint cost (CPU), {0} repaints in {1:F1} s ({2:F0} a second; the Scene view repaints when something asks): ",
                _repaints.Count, seconds, _repaints.Count / System.Math.Max(seconds, 1e-3));
            s.AppendFormat(c, "a repaint {0}", Summary(_repaints));
            double layered = 0;
            for (int i = 0; i < _layers.Length; i++)
            {
                double median = Median(_layers[i]);
                layered += median;
                s.AppendFormat(c, "; {0} {1:F2}", LayerNames[i], median);
            }
            s.AppendFormat(c, "; the rest {0:F2} ms (medians)", System.Math.Max(0, Median(_repaints) - layered));
            s.AppendFormat(c, ". Mouse drags: {0} events, each {1}. Mouse moves: {2} events, each {3}. Other events: {4}, each {5}.",
                _drags.Count, Summary(_drags), _moves.Count, Summary(_moves), _others.Count, Summary(_others));
            var session = MeshEditorSession.Instance;
            if (session?.EditData != null)
                s.AppendFormat(c, " Session: {0} welded vertices, {1} meshes, P {2}, wireframe {3}, GPU overlay {4}.",
                    session.EditData.Weld.WeldedCount, session.EditSet.Owners.Count, session.UseSkinnedDisplay ? "on" : "off",
                    !session.ShowWireframe ? "off" : session.Overlay == null ? "GL" : "GPU",
                    session.Overlay != null ? "on" : "off");
            string line = s.ToString();
            Debug.Log(line);
            session?.Log?.Line(line);
        }

        static string Summary(List<double> values) =>
            values.Count == 0 ? "-" : string.Format(CultureInfo.InvariantCulture, "median {0:F2} ms, p90 {1:F2} ms", Median(values), Percentile90(values));

        static double Median(List<double> values)
        {
            if (values.Count == 0) return 0;
            var sorted = new List<double>(values);
            sorted.Sort();
            return sorted[sorted.Count / 2];
        }

        static double Percentile90(List<double> values)
        {
            var sorted = new List<double>(values);
            sorted.Sort();
            return sorted[System.Math.Min(sorted.Count - 1, (int)System.Math.Ceiling(sorted.Count * 0.9) - 1)];
        }
    }
}
