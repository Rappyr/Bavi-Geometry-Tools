using System.Collections.Generic;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.TransformTools
{
    /// <summary>
    /// SLIDE IN THE MODAL (Docs/32): G during the move switches to Edge Slide, or to Vertex Slide
    /// when the selected edges cannot slide, as Blender's G during G; G again goes back to the move.
    /// The slide is one undo step with the move it replaced, named for what it did.
    ///
    /// | Key | Does |
    /// |---|---|
    /// | Mouse | Sets the slide factor (<see cref="SlideSetup.Factor"/>) |
    /// | Digits, = | A typed factor, as G's numbers |
    /// | E | Even: every vertex slides the distance of the one the mouse reads |
    /// | F | With Even, Flipped: the loop keeps the shape of the edge it slides toward |
    /// | Ctrl+Scroll | The proportional radius (not Blender's: proportional editing reaches a slide here, the owner's wish) |
    /// </summary>
    public partial class ModalTransformState
    {
        SlideSetup _slide;
        bool _slideEven, _slideFlipped;
        float _slideFactor;
        long _undoSerial;
        // The mouse position at the moment G switched the move into a slide; the slide factor is
        // measured from it. The move began earlier with the mouse elsewhere, and measuring from
        // that older spot made a fresh slide start part-way along (the owner's report on 2.0.55).
        Vector2 _slideMouseStart;
        Vector3[] _slideOffsets = System.Array.Empty<Vector3>();
        Vector3[] _slideDrawn = System.Array.Empty<Vector3>();      // per slide vertex: where it is drawn at the start
        Matrix4x4[] _slideFrame = System.Array.Empty<Matrix4x4>();  // and its edit-to-world frame there
        readonly List<(int slide, Vector3 from, Vector3 to)> _guides = new List<(int, Vector3, Vector3)>();

        /// <summary>The running slide (tests), or null.</summary>
        internal SlideSetup Slide => _mode == ModalTransformMode.Slide ? _slide : null;
        internal float SlideFactor => _slideFactor;
        internal bool SlideEven => _slideEven;
        internal bool SlideFlipped => _slideFlipped;

        /// <summary>
        /// G while the transform runs: the move becomes a slide, or a slide the move again.
        /// Returns a refusal for the status bar, or null when it switched. <paramref name="vertexOnly"/>:
        /// Vertex Slide even where the edges could slide (the menu's Vertex Slide, Blender's Shift+V).
        /// </summary>
        internal string ToggleSlide(Vector2 mouseGui, bool vertexOnly = false)
        {
            if (!Active || _session == null) return null;
            if (_mode == ModalTransformMode.Slide)
            {
                DragCache.RestoreStartPositions(_session, _cache);
                _session.EnsurePictureCurrent();
                EndSlide();
                _mode = ModalTransformMode.Move;
                _typed.Reset();
                _session.RelabelLatestUndo(_undoSerial, "Move Vertices");
                // The move starts again from here, as the slide did: no jump by the mouse's travel.
                _startMouse = mouseGui;
                _lastMouse = mouseGui;
                LastMoveDelta = Vector3.zero;
                OnMouseMove(SceneView.lastActiveSceneView, mouseGui);
                return null;
            }
            if (_mode != ModalTransformMode.Move) return null;

            // The move's effect goes first: the slide's starts and sides are measured where the
            // vertices stood before the move, as the cache writes from there. Measured on the
            // moved vertices, every slide landed off by the move (the owner's report on 2.0.56:
            // fine with the mouse still, offset once it had moved during the move).
            DragCache.RestoreStartPositions(_session, _cache);
            _session.EnsurePictureCurrent();
            SlideSetup setup = vertexOnly ? _session.BuildSlideSetup(true) : _session.BuildSlideSetup(false) ?? _session.BuildSlideSetup(true);
            if (setup == null)
            {
                // Nothing can slide: the move goes on where it was.
                if (_typed.Active) ApplyTyped();
                else OnMouseMove(SceneView.lastActiveSceneView, _lastMouse);
                return "Slide: nothing selected has an edge to slide along";
            }
            _mode = ModalTransformMode.Slide;
            _axisLock = ModalAxisLock.None;
            _typed.Reset();
            _slideEven = _slideFlipped = false;
            _slideFactor = 0f;
            LastMoveDelta = Vector3.zero;
            _slide = setup;
            _slideMouseStart = mouseGui;
            _lastMouse = mouseGui;
            CaptureSlideFrames();
            PrepareSlideCache();
            SceneView view = SceneView.lastActiveSceneView;
            _slide.BeginMouse(Project, view != null ? Visible(view) : null, _slideMouseStart, mouseGui);
            _session.RelabelLatestUndo(_undoSerial, _slide.Title);
            DoSlide(mouseGui);
            return null;
        }

        /// <summary>E: Even on or off.</summary>
        internal void ToggleSlideEven()
        {
            if (Slide == null) return;
            _slideEven = !_slideEven;
            ReapplySlide();
        }

        /// <summary>F: Flipped on or off (it shows with Even).</summary>
        internal void ToggleSlideFlipped()
        {
            if (Slide == null) return;
            _slideFlipped = !_slideFlipped;
            ReapplySlide();
        }

        void ReapplySlide()
        {
            if (_typed.Active) { ApplyTyped(); return; }
            // Vertex Slide's mouse points depend on Even and Flipped.
            _slide.UpdateVertexMouse(Project, _slideMouseStart, _slideEven, _slideFlipped);
            DoSlide(_lastMouse);
        }

        void DoSlide(Vector2 mouseGui)
        {
            if (_slide == null) return;
            if (_slide.Kind == SlideSetup.SlideKind.Vertex)
            {
                _slide.UpdateActiveEdges(Project, _slideMouseStart, mouseGui);
                _slide.UpdateVertexMouse(Project, _slideMouseStart, _slideEven, _slideFlipped);
            }
            _slideFactor = _slide.Factor(mouseGui);
            ApplySlideNow();
        }

        void ApplySlideNow()
        {
            if (_slide == null || _session == null) return;
            if (_slideOffsets.Length < _slide.Count) _slideOffsets = new Vector3[_slide.Count];
            _slide.Offsets(_slideFactor, _slideEven, _slideFlipped, _slideOffsets);
            DragCache.ApplySlide(_session, _cache, _slideOffsets);
        }

        void PrepareSlideCache() => _cache.PrepareSlide(_slide, _session.ProportionalFieldAtPress(PressPicture));

        TransformCommand SlideCommand()
        {
            var c = TransformCommand.WithSessionSettings(_session, TransformCommand.Operation.Slide, new Vector3(_slideFactor, 0f, 0f));
            c.Even = _slideEven;
            c.Flipped = _slideFlipped;
            c.SlideKind = _slide != null ? _slide.Kind : SlideSetup.SlideKind.Edge;
            c.Setup = _slide;
            return c;
        }

        // ── The screen ──

        /// <summary>Each slide vertex's drawn start and frame, so a point near it is projected where it is seen (a posed rig too).</summary>
        void CaptureSlideFrames()
        {
            int n = _slide.Count;
            if (_slideDrawn.Length < n) { _slideDrawn = new Vector3[n]; _slideFrame = new Matrix4x4[n]; }
            Vector3[] drawn = _session.Picture?.DisplayWelded;
            EditableMeshData data = _session.EditData;
            bool reported = false;
            for (int i = 0; i < n; i++)
            {
                int w = _slide.Welded[i];
                int[] copies = data.Weld.WeldedToOriginal[w];
                Matrix4x4 frame = copies != null && copies.Length > 0
                    ? _session.UsableEditToWorldOfSplit(copies[0], ref reported, "Slide")
                    : data.LocalToWorld;
                _slideFrame[i] = frame;
                _slideDrawn[i] = drawn != null && w < drawn.Length ? drawn[w] : frame.MultiplyPoint3x4(_slide.Start[i]);
            }
        }

        Vector3 WorldOf(int slide, Vector3 offset) => _slideDrawn[slide] + _slideFrame[slide].MultiplyVector(offset);

        Vector2 Project(int slide, Vector3 offset) => HandleUtility.WorldToGUIPoint(WorldOf(slide, offset));

        /// <summary>Which slide vertices the camera sees (null in X-ray or without a camera: all of them).</summary>
        System.Func<int, bool> Visible(SceneView view)
        {
            if (_session.XRayMode || view.camera == null) return null;
            var projection = new ScreenProjection(view.camera, EditorGUIUtility.pixelsPerPoint);
            MeshEditorSession session = _session;
            return i => session.Seen(_slideDrawn[i], projection);
        }

        void DrawSlideGuides()
        {
            if (_slide == null) return;
            _slide.Guides(_slideFactor, _slideEven, _slideFlipped, _guides, out int markSlide, out Vector3 mark);
            UnityEngine.Rendering.CompareFunction zTest = Handles.zTest;
            // Pale yellow, so the guide stands apart from the selected loop's orange.
            using (new Handles.DrawingScope(new Color(1f, 0.9f, 0.4f, 1f)))
            {
                Handles.zTest = UnityEngine.Rendering.CompareFunction.Always;
                foreach (var (slide, from, to) in _guides)
                    Handles.DrawAAPolyLine(4f, WorldOf(slide, from - _slide.Start[slide]), WorldOf(slide, to - _slide.Start[slide]));
                if (markSlide >= 0)
                {
                    Vector3 at = WorldOf(markSlide, mark - _slide.Start[markSlide]);
                    Handles.color = Color.white;
                    Handles.DotHandleCap(0, at, Quaternion.identity, HandleUtility.GetHandleSize(at) * 0.035f, EventType.Repaint);
                }
            }
            Handles.zTest = zTest;
        }

        string SlideStatusText()
        {
            string factor = _typed.Active ? _typed.Describe(null, TypedValue.Kind.Factor, 1) : _slideFactor.ToString("0.0000");
            string even = _slideEven ? "on" : "off";
            return $"{factor}    Even: {even}" + (_slideEven ? $"    Flipped: {(_slideFlipped ? "on" : "off")}" : "");
        }

        /// <summary>The transform is over: the slide goes, its buffers stay for the next one.</summary>
        void EndSlide()
        {
            _slide = null;
            _guides.Clear();
        }

        /// <summary>The session's end: the buffers go too.</summary>
        void DropSlide()
        {
            EndSlide();
            _slideOffsets = System.Array.Empty<Vector3>();
            _slideDrawn = System.Array.Empty<Vector3>();
            _slideFrame = System.Array.Empty<Matrix4x4>();
            _guides.Capacity = 0;
        }
    }
}
