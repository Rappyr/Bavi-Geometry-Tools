using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.ShapeTransfer;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BaviGeometry.WeightTransfer
{
    /// <summary>
    /// THE VIEWER (2.1.0, fourteenth round; the owner: "Create a Viewer", "make the Viewer resemble the advance shape
    /// transfer one to some extent"). Its own preview picture (<see cref="PreviewPane"/>, never the Scene view), the meshes
    /// baked on a hidden copy of the skeleton (<see cref="SkeletonCopy"/>), so nothing on the avatar moves.
    ///
    /// | Part | Shows |
    /// |---|---|
    /// | Animation | None (the transfer's pose, as the meshes were measured), or a test animation (<see cref="TestPoses"/>): bones turned or scaled in a loop, with Time, ▶ and Check (every moment's clipping, marked under Time) |
    /// | Target Meshes | Generated (what Apply writes) or Current Mesh (the weights before Apply): the before and after |
    /// | Colour ▸ Distance (the first) | How each vertex got its weights, from the solver's own marks: matched (shaded as a part of its mesh's anchor distance), too far, hidden from the source, a loose part, kept |
    /// | Colour ▸ Clipping | Target vertices inside the source mesh in this pose (<see cref="ClippingCheck"/>, as Advanced Shape Transfer's viewer): with Generated, only what the new weights brought in. ⋮ Source Showing Through (a test toggle): the source vertices a mesh covered in the matching pose that show now (<see cref="ShowThroughCheck"/>), drawn on the source |
    /// | Colour ▸ Weights | One bone's weight on every mesh, in Blender's colours; ◀ ▶ (or [ ]) step through the bones, a click on a vertex shows its strongest bone (again: the next) |
    /// | Colour ▸ Change | Step ▸ All steps: how much each vertex's weights changed from the current mesh; blue where kept. Step ▸ one step: what it moved (<see cref="WeightStepRecord"/>) |
    /// | The badge by the mouse | The colour's one number and word ("3.2 mm of 4.1 cm"), a chip, a ring on the vertex. The line under the picture: the hint, the last Check, a clicked vertex's bones |
    /// | The list | Each mesh, with what its colour says in numbers; its eye (drag across several, Ctrl+click: that mesh alone) |
    ///
    /// Everything is settled on the layout event (<see cref="SyncViewer"/>); a clipping check runs only when the picture
    /// stops (not while a loop plays or the time is dragged).
    /// </summary>
    public partial class WeightTransferWindow
    {
        const float WideLayoutWidth = 820f;
        const float ViewWeld = 1e-5f;

        [SerializeField] int _viewShowing;        // 0 Generated, 1 Current Mesh
        // The colour modes, Distance first (2.1.0, fifteenth round; the owner: "probably the most useful and should be
        // default"). New field names, so a window saved with the old order does not open on the wrong mode.
        // 2.1.0, eighteenth round (the owner: "compile everything into a drop-down for selecting the visual mode"; three critics
        // on the names): Anchors (how each vertex got its weights; the default) and Distance to source are two views now. A new
        // field name, so a window saved with the old numbers does not open on the wrong view.
        const int ColAnchors = 0, ColDistance = 1, ColWeights = 2, ColChange = 3, ColClipping = 4;
        [SerializeField] int _viewMode;
        // Clipping drawn through the meshes in front of it (the owner: not by default; on by default since 2026-11-21, the
        // owner's pick of the strip's ⋮: this, the three filters, Check Clipping by Joint Turn and Measure Clipping on the GPU).
        [SerializeField] bool _viewClipThrough = true;
        // Change's step (2.1.0, fifteenth round, after two critics: Distance shows distance only): 0 All (the change from the
        // current mesh), else 1 + a WeightStep, what that one step moved.
        const int StepMatching = 0;
        [SerializeField] int _viewStep;
        [SerializeField] string _viewBone;
        // 0 Solid (the owner: Solid by default), 1 See-through, 2 Hidden.
        const int SourceSolid = 0, SourceSeeThrough = 1, SourceHidden = 2;
        [SerializeField] int _viewSource;
        [SerializeField] bool _viewWire;
        [SerializeField] string _viewPose = "";   // "" = no animation (the transfer's pose); else a test animation's ToString()
        [SerializeField] float _viewTime;
        // ⋮ Count Source Showing Through (Test) (2.1.0, a test toggle, off by default; the owner: "checking from the source if it is
        // occluded or not before and after"): Clipping counts the source vertices a mesh covered in the matching pose that show
        // now (ShowThroughCheck), drawn on the source, instead of the target vertices inside the source. Made the default on
        // 2026-11-17 without the owner's go-ahead and put back the next day (the owner: "you pushed the experimental changes
        // without my approval").
        [SerializeField] bool _viewShowThrough;
        // 2026-11-18, the owner's three problems with the old count (target vertices inside the source), each its own toggle in
        // the strip's ⋮ (ClippingFilters, JointTurnMoments, MovedAsOne). Off by default until 2026-11-19; then the owner's pick
        // for C-1: the three filters, Check Clipping by Joint Turn and Measure Clipping on the GPU on, the rest off.
        // Leave Out Clipping of the Matching Pose: a vertex counts only where the pose takes it 1 mm deeper than it was there
        // (the owner: the old count "detects clipping ... when the pose is static", straps "intersecting or near the body").
        [SerializeField] bool _clipStill = true;
        // Count Only Clipping Through Back Faces (the owner: "work only for backface would resolve false detections such as the
        // leg being pulled up into the body").
        [SerializeField] bool _clipBackFaces = true;
        // Count Only Clipping That Can Be Seen (the owner's yes, 2026-11-18, STATE C-2): a vertex counts only where the skin over
        // it can be seen from round it; the knee's crease and clipping under another mesh are left out.
        [SerializeField] bool _clipSeen = true;
        // Count Clipping on the GPU (Prototype), 2026-11-18, the count from pictures of the avatar: removed 2026-11-19 at the
        // owner's word, Measure Clipping on the GPU giving the first way's answers instead (page 06).
        // Check Clipping by Joint Turn (the owner: four moments a second lose clipping; sample where the joint bends most and
        // where the pinch can still be seen).
        [SerializeField] bool _checkByTurn = true;
        // Check Only Where the Pose Bends: Check Clipping takes the matching pose's result for each vertex the pose moved as one
        // piece with the body round it, and measures only the rest (the owner: "a faster optimized way to sample the animations").
        [SerializeField] bool _checkSkipUnbent;

        readonly Fold ViewerFold = new Fold("Viewer", true);
        bool ViewerShown => position.width >= WideLayoutWidth || ViewerFold.Open;

        /// <summary>The source mesh as drawn.</summary>
        sealed class ViewBody
        {
            public SkinnedMeshRenderer Renderer;
            public Mesh Mesh;
            public ClippingParts Parts;
            public WeldMap Weld;
            public int[] SplitTriangles;
            public BoneWeight[] Weights;
            public string[] BoneNames;
            public Vector3[] Positions;   // welded, this frame
            public Mesh Display;
            public Vector3[] DrawPositions;   // kept between frames (PreviewMeshes.Move)
            // Kept between frames and changes (2.1.0, twentieth round: an outfit of 300,000 vertices made megabytes a frame):
            // the quick bake's positions, the colours per welded and per split vertex, and whether the drawn copy has lines.
            public Vector3[] QuickSplit;
            public Color32[] ColoursWelded, DrawColours;
            public bool DrawnWire;
            // Source Showing Through: the positions in the matching pose (welded), and the welded edges (the areas).
            public Vector3[] Before;
            public int[] Edges;
            // Check Only Where the Pose Bends: each welded vertex's first split vertex, and each bone's box of the vertices it
            // moves in the matching pose (MovedAsOne).
            public int[] FirstSplit;
            public Bounds[] BoneBoxesStill;
            public Bounds StillBounds;   // the body in the matching pose, grown: where the motions are compared
        }

        /// <summary>One target mesh as drawn: its mesh before (Start) and the generation's (Gen), at this frame.</summary>
        sealed class ViewMesh
        {
            public SkinnedMeshRenderer Renderer;
            public Mesh Start;
            public WeldMap Weld;
            public int[] SplitTriangles, WeldedTriangles;
            public string[] BoneNames;
            public BoneWeight[] StartWeights, GenWeights;
            public WeightTransferTargetResult Gen;
            public Vector3[] PosStart, PosGen;   // welded, this frame (PosGen null without a generation)
            public Vector3[] BeforeStart, BeforeGen;   // Source Showing Through: welded, in the matching pose
            public ClippingMesh ClipStart, ClipGen;
            public ClippingResult ResStart, ResGen;
            // The check in the matching pose (with every vertex's signed distance), with the back-face filter as it was then:
            // Leave Out Clipping of the Matching Pose measures against it, and a mesh the pose did not bend takes it.
            public ClippingResult StillStart, StillGen;
            public bool StillBackFaces;
            // Count Clipping on the GPU with Leave Out Clipping of the Matching Pose: each vertex's signed distance in the matching
            // pose (NaN until a moment marks it), measured as the old count measures.
            // Check Only Where the Pose Bends: each welded vertex's first split vertex.
            public int[] FirstSplit;
            public int LoopBefore = -1, LoopAfter = -1, LoopNew = -1;
            public float LoopWorst;
            public int[] LoopNewAt;   // per moment checked: the clipping the new weights brought in (all of it without a generation)
            // Per moment checked, as LoopNewAt: the clipping with the current weights and with the generated, and the vertices inside
            // with each (welded indices; null: none), so the picture shows them while the animation plays (2026-11-18, the owner:
            // "you can't just play it and see it play out"); the results made from them for the moment on show.
            public int[] LoopBeforeAt, LoopAfterAt;
            public int[][] LoopInsideStart, LoopInsideGen;
            public ClippingResult ReplayStart, ReplayGen;
            public int ReplayMoment = -1;
            public Mesh Display;
            public Vector3[] DrawPositions;   // kept between frames (PreviewMeshes.Move)
            public Vector3[] QuickStart, QuickGen;          // the quick bake's positions, kept between frames
            public Color32[] ColoursWelded, DrawColours;    // kept between changes of colour
            public bool DrawnWire;
            public bool Hidden;
            public int Colour;
            public int NextArea;
            public string Problem;

            public bool ShowsGen(int showing) => showing == 0 && Gen != null && PosGen != null;
            public Vector3[] Shown(int showing) => ShowsGen(showing) ? PosGen : PosStart;
            public BoneWeight[] ShownWeights(int showing) => ShowsGen(showing) ? GenWeights : StartWeights;
        }

        ViewBody _viewBody;
        readonly List<ViewMesh> _viewMeshes = new List<ViewMesh>();
        SkeletonCopy _viewSkeleton;
        string _viewSkeletonKey, _viewPosedKey, _viewColoursKey, _viewProblem;
        Generation _viewGen;
        bool _clipStale = true, _viewPlaying, _framePending = true;
        // The Time slider held and dragged (2.1.0, twentieth round): the quick bake, as while playing; Unity's when let go.
        bool _viewScrubbing;
        // How many bakes so far (a check beside the editor keeps its own), and whether the last check failed.
        int _viewBakeVersion;
        bool _clipFailed;
        double _playFrom;
        float _bakeMs, _clipMs, _colourMs, _drawMs, _poseMs;
        int _clipVersion;
        // Source Showing Through: what the matching pose's bake was for, each side's cover (the matching pose, kept while that
        // stays), each side's result now, and the meshes in the order the results number them.
        string _beforeKey;
        ShowThroughResult _coverStart, _coverGen, _seeStart, _seeGen;
        List<ViewMesh> _seeMeshes;
        // The copies' world matrices in the matching pose, inverted (Check Only Where the Pose Bends: a bone's motion since).
        readonly Dictionary<Transform, Matrix4x4> _stillWorldInverse = new Dictionary<Transform, Matrix4x4>();
        // During Check Clipping with Check Only Where the Pose Bends: the meshes that take the matching pose's result whole at the
        // moment being checked (not baked, not measured)...
        HashSet<ViewMesh> _checkSkipped;
        // ...and for a mesh partly bent, the vertices that take it (MovedAsOne.Vertices); how many vertex checks were taken in all.
        Dictionary<ViewMesh, bool[]> _checkUnbent;
        long _checkVerticesTaken, _checkVertices;
        // The last Check's moments and time ("152 moments by joint turn, 21.4 s"), said after its result when the line has room.
        string _loopStats;

        /// <summary>Where a Check's time went, by phase (only while one runs): its run-log line says it.</summary>
        sealed class CheckTimes
        {
            public readonly System.Diagnostics.Stopwatch Plan = new System.Diagnostics.Stopwatch(), Bar = new System.Diagnostics.Stopwatch(),
                Bake = new System.Diagnostics.Stopwatch(), Classify = new System.Diagnostics.Stopwatch(), Body = new System.Diagnostics.Stopwatch(),
                Occluders = new System.Diagnostics.Stopwatch(), Meshes = new System.Diagnostics.Stopwatch();

            public override string ToString() =>
                $"plan {Plan.Elapsed.TotalSeconds:0.0} s, progress bar {Bar.Elapsed.TotalSeconds:0.0} s, bake {Bake.Elapsed.TotalSeconds - Classify.Elapsed.TotalSeconds:0.0} s, " +
                $"which vertices bent {Classify.Elapsed.TotalSeconds:0.0} s, the body's tree {Body.Elapsed.TotalSeconds:0.0} s, " +
                $"what can be seen's trees {Occluders.Elapsed.TotalSeconds:0.0} s, the meshes' checks {Meshes.Elapsed.TotalSeconds:0.0} s";
        }

        CheckTimes _checkTimes;
        string _checkProfile;
        // The last Check by joint turn's plan (each pose's nearest moment), and the moment whose clipping is on show while the
        // animation plays or the time is dragged (−1: none; the picture's own check then, when it stops).
        JointTurnMoments.Plan _loopPlan;
        int _replayMoment = -1;
        PreviewPane _pane;
        Material _viewSolid, _viewSeeThrough, _viewWireMaterial, _viewBehind;
        // The vertex under the mouse (welded index; mesh null with the body).
        ViewMesh _hoverMesh;
        bool _hoverBody;
        int _hoverVertex = -1;
        // The vertex last clicked (Weights: its bones are listed under the picture to pick), and which of its bones is on show.
        ViewMesh _pickedMesh;
        bool _pickedBody;
        int _pickedVertex = -1, _pickedRank;
        string _loopText;
        // The move at the worst moment of a loop made of moves (Full range of motion, Fingers curl one at a time), said after _loopText when the line has room; the result in the warning
        // colour while it found new clipping (2.1.0, twenty-second round, a critic: the line was cut and grey).
        string _loopMove;
        bool _loopWarn;
        // The moments the last Check looked at (null: not checked for this animation), and the mesh to frame after it.
        float[] _loopTimes;
        ViewMesh _frameWorstMesh;

        // ── The poses ──

        /// <summary>The test pose on show, or null (the transfer's pose).</summary>
        TestPose ShownTestPose()
        {
            if (string.IsNullOrEmpty(_viewPose)) return null;
            foreach (TestPose p in TestPoses.All) if (p.ToString() == _viewPose) return p;
            return null;
        }

        PositionMode ViewMode => _viewGen != null ? _viewGen.Mode : _settings.PositionMode;
        TransferPose ViewTransferPose => _viewGen != null ? _viewGen.Pose : _settings.TransferPose;
        float ViewSpread => _viewGen != null ? _viewGen.Spread : _settings.LegSpreadDegrees;

        string TransferPoseName()
        {
            if (ViewMode == PositionMode.RestPose) return "Bind Pose (Rest Pose)";
            switch (ViewTransferPose)
            {
                case TransferPose.DefaultPose: return "Bind Pose";
                case TransferPose.LegsSpread: return $"Legs Spread {ViewSpread:0.#}°";
                default: return "Scene";
            }
        }

        /// <summary>The copy in the transfer's pose, then (unless <paramref name="withTest"/> is false) the test pose on show at the time on show.</summary>
        void PoseSkeleton(bool withTest = true)
        {
            _viewSkeleton.ResetToScene();
            if (ViewMode == PositionMode.RestPose || ViewTransferPose != TransferPose.Scene)
            {
                _viewSkeleton.SetDefaultPose(_sourceRenderer);
                if (ViewTransferPose == TransferPose.LegsSpread) _viewSkeleton.SpreadLegs(ViewSpread);
            }
            if (withTest) ShownTestPose()?.Apply(_viewSkeleton, _viewTime);
        }

        // ── Turning on and off ──

        /// <summary>A new generation: the viewer shows it.</summary>
        void ViewerGenerated()
        {
            _viewShowing = 0;
            _viewPosedKey = null;
            ClearLoop();
            Repaint();
        }

        /// <summary>Forgets the last Check (a new generation, another animation).</summary>
        void ClearLoop()
        {
            foreach (ViewMesh m in _viewMeshes)
            {
                m.LoopBefore = m.LoopAfter = m.LoopNew = -1;
                m.LoopNewAt = m.LoopBeforeAt = m.LoopAfterAt = null;
                m.LoopInsideStart = m.LoopInsideGen = null;
                m.ReplayStart = m.ReplayGen = null;
                m.ReplayMoment = -1;
            }
            _loopPlan = null;
            _replayMoment = -1;
            _loopTimes = null;
            _loopText = null;
            _loopMove = null;
            _loopStats = null;
            _loopWarn = false;
        }

        void DisableViewer()
        {
            StopPlaying();
            // A check still running finishes on its own copies; its result is dropped.
            _clipJob = null;
            EditorApplication.update -= PollClipJob;
            _viewSkeleton?.Dispose();
            _viewSkeleton = null;
            _viewSkeletonKey = null;
            DisposeGpu();
            _viewPosedKey = null;
            if (_viewBody != null) DestroyCopy(_viewBody.Display);
            _viewBody = null;
            foreach (ViewMesh m in _viewMeshes) DestroyCopy(m.Display);
            _viewMeshes.Clear();
            _pane?.Dispose();
            _pane = null;
            DestroyCopy(_viewSolid);
            DestroyCopy(_viewSeeThrough);
            DestroyCopy(_viewWireMaterial);
            DestroyCopy(_viewBehind);
            _viewSolid = _viewSeeThrough = _viewWireMaterial = _viewBehind = null;
        }

        static void DestroyCopy(Object o)
        {
            if (o != null) Object.DestroyImmediate(o);
        }

        // ── The layout event ──

        void SyncViewer()
        {
            _viewGen = _generated;
            if (_viewShowing == 0 && _viewGen == null) _viewShowing = 1;
            Mesh sourceMesh = _sourceRenderer != null ? _sourceRenderer.sharedMesh : null;
            if (sourceMesh == null)
            {
                _viewProblem = "Pick the source renderer in Meshes.";
                _viewBody = null;
                ClearHover();
                ClearPicked();
                return;
            }
            if (!sourceMesh.isReadable)
            {
                _viewProblem = "The source's mesh cannot be read (Read/Write is off in its import settings).";
                _viewBody = null;
                ClearHover();
                ClearPicked();
                return;
            }

            // The body: built again when the source or its mesh change.
            if (_viewBody == null || _viewBody.Renderer != _sourceRenderer || _viewBody.Mesh != sourceMesh)
            {
                ClearHover();
                ClearPicked();
                if (_viewBody != null) DestroyCopy(_viewBody.Display);
                ClippingParts parts = ClippingParts.From(_sourceRenderer, VertexTransformMode.RestPose, ViewWeld, out _, out string problem);
                if (parts == null)
                {
                    _viewProblem = problem;
                    _viewBody = null;
                    return;
                }
                _viewBody = new ViewBody
                {
                    Renderer = _sourceRenderer, Mesh = sourceMesh, Parts = parts, Weld = parts.Weld, SplitTriangles = sourceMesh.triangles,
                    Weights = WeightsOf(sourceMesh), BoneNames = BoneNames(_sourceRenderer),
                };
                _viewPosedKey = null;
                _framePending = true;
                // Their bones are named in the body's terms; the matching pose's checks were against the old body.
                foreach (ViewMesh m in _viewMeshes)
                {
                    m.ClipStart = m.ClipGen = null;
                    m.StillStart = m.StillGen = null;
                }
                _beforeKey = null;
                if (string.IsNullOrEmpty(_viewBone) || System.Array.IndexOf(_viewBody.BoneNames, _viewBone) < 0) _viewBone = DefaultBone();
            }
            _viewProblem = null;

            // The ticked meshes, in the Meshes list's order.
            var keep = new HashSet<SkinnedMeshRenderer>();
            var ordered = new List<ViewMesh>();
            int colour = 0;
            foreach (TargetInfo t in _discoveredTargets)
            {
                if (t == null || t.Renderer == null || !t.IsEnabled || t.Renderer.sharedMesh == null) continue;
                keep.Add(t.Renderer);
                ViewMesh m = _viewMeshes.Find(v => v.Renderer == t.Renderer);
                Mesh start = StartMesh(t.Renderer);
                if (m == null || m.Start != start)
                {
                    if (m != null) DestroyCopy(m.Display);
                    m = NewViewMesh(t.Renderer, start, m);
                    _viewPosedKey = null;
                }
                WeightTransferTargetResult gen = _viewGen?.Of(t.Renderer);
                if (gen != null && (gen.OriginalMesh != start || gen.GeneratedMesh == null)) gen = null;   // made for another mesh
                if (gen != m.Gen)
                {
                    m.Gen = gen;
                    m.GenWeights = gen != null ? WeightsOf(gen.GeneratedMesh) : null;
                    m.ClipGen = null;
                    m.ResGen = null;
                    m.StillGen = null;
                    _viewPosedKey = null;
                }
                m.Colour = colour++;
                ordered.Add(m);
            }
            foreach (ViewMesh m in _viewMeshes)
                if (!keep.Contains(m.Renderer)) DestroyCopy(m.Display);
            if (ordered.Count != _viewMeshes.Count) _viewPosedKey = null;
            _viewMeshes.Clear();
            _viewMeshes.AddRange(ordered);
            if (_hoverMesh != null && !_viewMeshes.Contains(_hoverMesh)) ClearHover();
            if (_pickedMesh != null && !_viewMeshes.Contains(_pickedMesh)) ClearPicked();

            // The skeleton copy: the source's and the ticked meshes' bones.
            var skeletonKey = new System.Text.StringBuilder().Append(_sourceRenderer.GetInstanceID());
            foreach (ViewMesh m in _viewMeshes) skeletonKey.Append(',').Append(m.Renderer.GetInstanceID());
            if (_viewSkeleton == null || _viewSkeletonKey != skeletonKey.ToString())
            {
                _viewSkeleton?.Dispose();
                var renderers = new List<SkinnedMeshRenderer> { _sourceRenderer };
                foreach (ViewMesh m in _viewMeshes) renderers.Add(m.Renderer);
                _viewSkeleton = SkeletonCopy.Of(renderers);
                _viewSkeletonKey = skeletonKey.ToString();
                _viewPosedKey = null;
            }

            // A test pose this avatar lacks the bones for goes back to the transfer's pose.
            TestPose test = ShownTestPose();
            if (test == null || !test.IsAvailable(_viewSkeleton)) _viewPose = "";
            if (_viewPlaying && (test == null || test.Seconds <= 0f)) StopPlaying();

            // The meshes hidden: not baked (2.1.0, nineteenth round, the owner: playing was "very laggy"), and a step's scale
            // ends at the most it moved a mesh shown.
            var hidden = new System.Text.StringBuilder();
            foreach (ViewMesh m in _viewMeshes) hidden.Append(m.Hidden ? '1' : '0');

            // The positions: baked again when the pose, the time, the meshes, the generation or their active shapes change. Both
            // weights only for a clipping check, which runs when the picture is still, never while it plays. The quick bake while
            // it plays or the Time slider is dragged; let go, the same time is baked again by Unity's bake.
            if (_viewScrubbing && GUIUtility.hotControl == 0) _viewScrubbing = false;
            bool both = _viewMode == ColClipping && !_viewPlaying;
            string posed = $"{_viewPose}|{_viewTime:0.000}|{TransferPoseName()}|{_viewGen?.At.Ticks}|{both}|{_viewShowing}|{hidden}|{QuickBake}|{_clipStill}|" +
                           (_stampNow.TryGetValue("Active Shapes", out string a) ? a : "") + "|" +
                           (ViewMode == PositionMode.BakedPose && ViewTransferPose == TransferPose.Scene && _stampNow.TryGetValue("the bones' pose", out string p) ? p : "");
            bool moved = false;
            if (posed != _viewPosedKey)
            {
                _viewPosedKey = posed;
                BakeViewer(both);
                _clipStale = true;
                moved = true;
            }

            // While the animation plays or the time is dragged: the last Check's clipping at the nearest moment it checked.
            if (moved || (!_viewPlaying && !_viewScrubbing && _replayMoment >= 0)) ApplyReplay();

            // The clipping check runs beside the editor (2.1.0, twentieth round: 0.9 s on the AgentKrash outfit, 1.5 s at 440,000
            // vertices, each time the picture stopped in Clipping); its result is taken here once it is done, if the picture is
            // still the one it measured, else a new check starts.
            if (_clipJob != null && _clipJob.Task.IsCompleted) TakeClipJob();
            bool still = !_viewPlaying && GUIUtility.hotControl == 0;
            if (_viewMode == ColClipping && _clipStale && still && _clipJob == null) StartViewerChecks();

            // _clipVersion: each check's result (2026-11-18, the owner: after Worst the colours stayed; the GPU count's check runs in
            // this pass, so _clipStale was false again before the key was made, and the key did not change).
            string colours = $"{_viewMode}|{_viewStep}|{_viewBone}|{_viewShowing}|{_viewWire}|{_viewShowThrough}|{_clipStale}|{_clipVersion}|{hidden}|{_viewGen?.At.Ticks}|{_replayMoment}";
            var colourWatch = System.Diagnostics.Stopwatch.StartNew();
            if (colours != _viewColoursKey)
            {
                _viewColoursKey = colours;
                // The colours change: the drawn meshes are coloured again, and moved if the pose changed too; built again
                // only when they must be (2.1.0, twentieth round: each change built every drawn mesh in full, 60 to 120 ms on
                // an outfit of 440,000 vertices).
                UpdateViewDisplays(moved);
            }
            // Only the pose changed (a frame of an animation): the drawn meshes are moved, their colours kept (a frame rebuilt
            // every one in full, 9 to 55 ms of a 46 to 108 ms frame on the owner's machine).
            else if (moved) MoveViewDisplays();
            _colourMs = (float)colourWatch.Elapsed.TotalMilliseconds;
        }

        ViewMesh NewViewMesh(SkinnedMeshRenderer renderer, Mesh start, ViewMesh was)
        {
            var m = new ViewMesh { Renderer = renderer, Start = start, Hidden = was != null && was.Hidden };
            if (!start.isReadable)
            {
                m.Problem = "cannot be read (Read/Write is off)";
                return m;
            }
            m.Weld = MeshDataExtractor.ComputeWeldMap(start.vertices, ViewWeld);
            m.SplitTriangles = start.triangles;
            m.WeldedTriangles = new int[m.SplitTriangles.Length];
            for (int i = 0; i < m.SplitTriangles.Length; i++) m.WeldedTriangles[i] = m.Weld.OriginalToWelded[m.SplitTriangles[i]];
            m.StartWeights = WeightsOf(start);
            m.BoneNames = BoneNames(renderer);
            return m;
        }

        /// <summary>A mesh's weights, one per vertex: none stored (a mesh with shape keys only) is read as no weight (a reviewer).</summary>
        static BoneWeight[] WeightsOf(Mesh mesh)
        {
            BoneWeight[] w = mesh.boneWeights;
            return w != null && w.Length == mesh.vertexCount ? w : new BoneWeight[mesh.vertexCount];
        }

        static string[] BoneNames(SkinnedMeshRenderer r)
        {
            Transform[] bones = r.bones ?? System.Array.Empty<Transform>();
            var names = new string[bones.Length];
            for (int b = 0; b < bones.Length; b++) names[b] = bones[b] != null ? bones[b].name : null;
            return names;
        }

        /// <summary>The Weights colour's first bone: the hips, else the source bone with the most weight.</summary>
        string DefaultBone()
        {
            if (_viewBody == null) return null;
            foreach (string n in _viewBody.BoneNames) if (n != null && n.IndexOf("hip", System.StringComparison.OrdinalIgnoreCase) >= 0) return n;
            var sums = new float[_viewBody.BoneNames.Length];
            foreach (BoneWeight w in _viewBody.Weights)
            {
                if (w.boneIndex0 >= 0 && w.boneIndex0 < sums.Length) sums[w.boneIndex0] += w.weight0;
            }
            int best = 0;
            for (int b = 1; b < sums.Length; b++) if (sums[b] > sums[best]) best = b;
            return sums.Length > 0 ? _viewBody.BoneNames[best] : null;
        }

        // ── Baking ──

        /// <summary>
        /// The source and every mesh at this frame (with both weights when <paramref name="both"/>: Clipping counts before and after).
        /// <paramref name="checking"/>: a moment of Check Clipping, where Check Only Where the Pose Bends leaves out the meshes the
        /// pose moved as one piece with the body round them (<see cref="_checkSkipped"/>: not baked; they take the matching pose's
        /// result), and marks the vertices of the others that did (<see cref="_checkUnbent"/>).
        /// </summary>
        void BakeViewer(bool both, bool checking = false)
        {
            // A check running beside the editor measured an older picture once this goes up (TakeClipJob drops it).
            _viewBakeVersion++;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            ActiveNow(out List<BlendShapeActivation> sourceActive, out List<TargetShapeActivation> targetActive);
            // The matching pose baked once (again when what it shows changes), before the pose on show: Source Showing Through's
            // cover, Leave Out Clipping of the Matching Pose's depths, Check Only Where the Pose Bends' results.
            bool skipping = checking && _checkSkipUnbent && !_viewShowThrough && !UseGpu;
            if ((_viewShowThrough || _clipStill || skipping) && both) BakeBefore(sourceActive, targetActive);
            PoseSkeleton();
            _poseMs = (float)watch.Elapsed.TotalMilliseconds;
            // While an animation plays or the time is dragged, the quick bake (every core; the still picture and the checks use
            // Unity's own). Its positions go into arrays kept from frame to frame.
            bool quick = QuickBake;
            Vector3[] body = quick ? _viewSkeleton.BakeQuick(_sourceRenderer, null, ShapeWeights(_sourceRenderer.sharedMesh, sourceActive), ref _viewBody.QuickSplit)
                : _viewSkeleton.Bake(_sourceRenderer, sourceActive);
            _viewBody.Positions = Welded(body, _viewBody.Weld, _viewBody.Positions);
            _checkTimes?.Classify.Start();
            _checkSkipped = skipping && both ? UnbentMeshes() : null;
            _checkTimes?.Classify.Stop();
            foreach (ViewMesh m in _viewMeshes)
            {
                if (m.Weld == null || m.Hidden) continue;   // baked again when shown (the hidden meshes are in the pose key)
                if (_checkSkipped != null && _checkSkipped.Contains(m)) continue;   // takes the matching pose's result
                float[] weights = ShapeWeights(m.Start, ActiveShapes.Target(m.Renderer, targetActive, byName: !_activeFromScene || _shrinkByName));
                bool gen = m.Gen != null;
                bool needStart = !gen || _viewShowing == 1 || both;
                bool needGen = gen && (_viewShowing == 0 || both);
                m.PosStart = needStart ? Welded(quick ? _viewSkeleton.BakeQuick(m.Renderer, m.Start, weights, ref m.QuickStart) : _viewSkeleton.Bake(m.Renderer, m.Start, weights), m.Weld, m.PosStart) : null;
                m.PosGen = needGen ? Welded(quick ? _viewSkeleton.BakeQuick(m.Renderer, m.Gen.GeneratedMesh, weights, ref m.QuickGen) : _viewSkeleton.Bake(m.Renderer, m.Gen.GeneratedMesh, weights), m.Weld, m.PosGen) : null;
                if (m.PosStart == null && m.PosGen == null) m.PosStart = Welded(_viewSkeleton.Bake(m.Renderer, m.Start, weights), m.Weld);
                m.ResStart = m.ResGen = null;
            }
            _bakeMs = (float)watch.Elapsed.TotalMilliseconds;
        }

        /// <summary>The shapes on show: the generation's, else the Active Shapes setting's.</summary>
        void ActiveNow(out List<BlendShapeActivation> sourceActive, out List<TargetShapeActivation> targetActive)
        {
            if (_viewGen != null)
            {
                sourceActive = _viewGen.SourceActive;
                targetActive = _viewGen.TargetActive;
                return;
            }
            var renderers = new List<SkinnedMeshRenderer>();
            foreach (ViewMesh m in _viewMeshes) renderers.Add(m.Renderer);
            ActiveShapes.Effective(_sourceRenderer, renderers, _heldShapes, _targetActive, _activeFromScene, out sourceActive, out targetActive, _shrinkByShape, _shrinkByName);
        }

        /// <summary>
        /// The GPU route's posing (2026-11-19, <see cref="ClippingGpu.SetSkins"/>): the source's skin and each shown mesh's (its
        /// weights now, then the generated ones), as the quick bake reads them, each point's body bone, and the order.
        /// </summary>
        bool GpuSkins(out ClippingGpu.SkinData body, out List<ClippingGpu.SkinData> points, out List<(ViewMesh Mesh, bool Gen)> order, out int[] pointBones)
        {
            body = null;
            points = new List<ClippingGpu.SkinData>();
            order = new List<(ViewMesh, bool)>();
            pointBones = null;
            if (_viewSkeleton == null || _viewBody?.Weld == null) return false;
            ActiveNow(out List<BlendShapeActivation> sourceActive, out List<TargetShapeActivation> targetActive);
            if (!_viewSkeleton.QuickData(_sourceRenderer, null, ShapeWeights(_sourceRenderer.sharedMesh, sourceActive), out Vector3[] bodyBase, out BoneWeight[] bodyWeights, out int bodyBones))
                return false;
            body = new ClippingGpu.SkinData(bodyBase, bodyWeights, _viewBody.Weld, bodyBones);
            var bones = new List<int>();
            // Two blocks (2026-11-19): every mesh's weights now, then the generated ones, so a Check can measure the second alone
            // when the first's answers are kept (WeightTransferWindow.Gpu.cs).
            foreach (bool gen in new[] { false, true })
                foreach (ViewMesh m in _viewMeshes)
                {
                    if (m.Weld == null || m.Hidden || (gen && m.Gen == null)) continue;
                    float[] weights = ShapeWeights(m.Start, ActiveShapes.Target(m.Renderer, targetActive, byName: !_activeFromScene || _shrinkByName));
                    Mesh mesh = gen ? m.Gen.GeneratedMesh : m.Start;
                    if (!_viewSkeleton.QuickData(m.Renderer, mesh, weights, out Vector3[] b, out BoneWeight[] w, out int count)) return false;
                    points.Add(new ClippingGpu.SkinData(b, w, m.Weld, count));
                    bones.AddRange(ClipBones(m, gen ? m.GenWeights : m.StartWeights));
                    order.Add((m, gen));
                }
            pointBones = bones.ToArray();
            return true;
        }

        /// <summary>Each skin's matrices at the skeleton's pose now (<see cref="PoseSkeleton"/> first), in <see cref="GpuSkins"/>' order, the source's first.</summary>
        List<Matrix4x4[]> GpuMatrices(ClippingGpu.SkinData body, List<ClippingGpu.SkinData> points, List<(ViewMesh Mesh, bool Gen)> order)
        {
            // Each bone's world matrix read once; a generated mesh with its original's bind poses takes the original's matrices.
            _gpuWorlds.Clear();
            var all = new List<Matrix4x4[]>();
            var mats = new Matrix4x4[body.BoneCount + 1];
            _viewSkeleton.PoseMatrices(_sourceRenderer, null, mats, _gpuWorlds);
            all.Add(mats);
            for (int i = 0; i < order.Count; i++)
            {
                Mesh mesh = order[i].Gen ? order[i].Mesh.Gen.GeneratedMesh : order[i].Mesh.Start;
                int startAt = order[i].Gen ? order.FindIndex(o => o.Mesh == order[i].Mesh && !o.Gen) : -1;
                if (startAt >= 0 && startAt < i && SameBinds(order[i].Mesh.Start, mesh)) { all.Add(all[startAt + 1]); continue; }
                mats = new Matrix4x4[points[i].BoneCount + 1];
                _viewSkeleton.PoseMatrices(order[i].Mesh.Renderer, mesh, mats, _gpuWorlds);
                all.Add(mats);
            }
            return all;
        }

        readonly Dictionary<Transform, Matrix4x4> _gpuWorlds = new Dictionary<Transform, Matrix4x4>();
        readonly Dictionary<(Mesh, Mesh), bool> _sameBinds = new Dictionary<(Mesh, Mesh), bool>();

        /// <summary>Whether two meshes have the same bind poses (a generated mesh keeps its original's): asked once a pair.</summary>
        bool SameBinds(Mesh a, Mesh b)
        {
            if (a == null || b == null) return false;
            if (_sameBinds.TryGetValue((a, b), out bool same)) return same;
            Matrix4x4[] x = a.bindposes, y = b.bindposes;
            same = x.Length == y.Length;
            for (int i = 0; same && i < x.Length; i++) same = x[i] == y[i];
            _sameBinds[(a, b)] = same;
            return same;
        }

        /// <summary>The quick bake (<see cref="SkeletonCopy.BakeQuick(SkinnedMeshRenderer, Mesh, float[], ref Vector3[])"/>): while an animation plays or the Time slider is dragged.</summary>
        bool QuickBake => _viewPlaying || _viewScrubbing;

        /// <summary>
        /// Source Showing Through: the source and the meshes shown in the matching pose (no test animation), with both weights,
        /// baked again only when what they show changes; each side's cover is worked out again then (<see cref="ShowThroughCheck.Before"/>).
        /// </summary>
        void BakeBefore(List<BlendShapeActivation> sourceActive, List<TargetShapeActivation> targetActive)
        {
            var key = new System.Text.StringBuilder()
                .Append(TransferPoseName()).Append('|').Append(_viewGen?.At.Ticks).Append('|').Append(_viewBody.Mesh.GetInstanceID()).Append('|')
                .Append(_stampNow.TryGetValue("Active Shapes", out string a) ? a : "").Append('|')
                .Append(ViewMode == PositionMode.BakedPose && ViewTransferPose == TransferPose.Scene && _stampNow.TryGetValue("the bones' pose", out string p) ? p : "");
            foreach (ViewMesh m in _viewMeshes)
                key.Append('|').Append(m.Renderer.GetInstanceID()).Append(m.Hidden ? 'h' : 's').Append(m.Start != null ? m.Start.GetInstanceID() : 0);
            if (_viewBody.Before != null && key.ToString() == _beforeKey) return;
            _beforeKey = key.ToString();
            _coverStart = _coverGen = null;
            PoseSkeleton(withTest: false);
            // Check Only Where the Pose Bends: each copy's world matrix here, so a bone's motion since is known at any moment.
            _stillWorldInverse.Clear();
            foreach (Transform c in _viewSkeleton.Copies)
                if (c != null) _stillWorldInverse[c] = c.localToWorldMatrix.inverse;
            _viewBody.Before = Welded(_viewSkeleton.Bake(_sourceRenderer, sourceActive), _viewBody.Weld);
            _viewBody.FirstSplit ??= FirstSplitOf(_viewBody.Weld);
            _viewBody.BoneBoxesStill = MovedAsOne.BoneBoxes(_viewBody.Before, _viewBody.Weights, _viewBody.FirstSplit, BoneCount(_sourceRenderer));
            _viewBody.StillBounds = BoundsOf(_viewBody.Before, 0.5f);
            foreach (ViewMesh m in _viewMeshes)
            {
                m.BeforeStart = m.BeforeGen = null;
                m.StillStart = m.StillGen = null;   // measured again in the new matching pose
                if (m.Weld == null || m.Hidden) continue;
                float[] weights = ShapeWeights(m.Start, ActiveShapes.Target(m.Renderer, targetActive, byName: !_activeFromScene || _shrinkByName));
                m.BeforeStart = Welded(_viewSkeleton.Bake(m.Renderer, m.Start, weights), m.Weld);
                if (m.Gen != null) m.BeforeGen = Welded(_viewSkeleton.Bake(m.Renderer, m.Gen.GeneratedMesh, weights), m.Weld);
            }
        }

        static int[] FirstSplitOf(WeldMap weld)
        {
            var first = new int[weld.WeldedCount];
            for (int w = 0; w < first.Length; w++) first[w] = weld.WeldedToOriginal[w][0];
            return first;
        }

        static int BoneCount(SkinnedMeshRenderer r) => r != null && r.bones != null ? r.bones.Length : 0;

        /// <summary>The box round <paramref name="positions"/>, grown by <paramref name="grow"/> in all (half on each side).</summary>
        static Bounds BoundsOf(Vector3[] positions, float grow)
        {
            var box = new Bounds(positions.Length > 0 ? positions[0] : Vector3.zero, Vector3.zero);
            foreach (Vector3 p in positions) box.Encapsulate(p);
            box.Expand(grow);
            return box;
        }

        /// <summary>
        /// Check Only Where the Pose Bends, at the moment baked: the meshes every vertex of which moved as one piece with the body
        /// round it since the matching pose (not baked; they take the matching pose's result), and in <see cref="_checkUnbent"/>
        /// the vertices that did of the meshes partly bent (<see cref="MovedAsOne"/>), among the meshes whose matching pose's
        /// result is there to take.
        /// </summary>
        HashSet<ViewMesh> UnbentMeshes()
        {
            var skip = new HashSet<ViewMesh>();
            _checkUnbent = new Dictionary<ViewMesh, bool[]>();
            if (_viewBody?.BoneBoxesStill == null || _viewBody.Positions == null || _viewBody.FirstSplit == null) return skip;
            var classes = new MovedAsOne.Classes(_viewBody.StillBounds);
            int[] bodyClass = classes.OfAll(Motions(_sourceRenderer.bones));
            Bounds[] bodyNow = MovedAsOne.BoneBoxes(_viewBody.Positions, _viewBody.Weights, _viewBody.FirstSplit, BoneCount(_sourceRenderer));
            foreach (ViewMesh m in _viewMeshes)
            {
                if (m.Weld == null || m.Hidden || m.BeforeStart == null || m.StillBackFaces != _clipBackFaces) continue;
                bool gen = m.Gen != null;
                if (m.StillStart?.Signed == null || (gen && (m.StillGen?.Signed == null || m.BeforeGen == null))) continue;   // measured at this moment first
                m.FirstSplit ??= FirstSplitOf(m.Weld);
                int[] meshClass = classes.OfAll(Motions(m.Renderer.bones));
                bool[] unbent = MovedAsOne.Vertices(m.BeforeStart, gen ? m.BeforeGen : null, m.FirstSplit, m.StartWeights, gen ? m.GenWeights : null, meshClass,
                    m.StillStart.Signed, gen ? m.StillGen.Signed : null, classes, bodyClass, _viewBody.BoneBoxesStill, bodyNow, out int count);
                // With Count Only Clipping That Can Be Seen every mesh is baked and measured where it clips: it may hide another's.
                if (count == unbent.Length && !_clipSeen) skip.Add(m);
                else if (count > 0) _checkUnbent[m] = unbent;
            }
            return skip;
        }

        /// <summary>Each bone's motion since the matching pose (null: not copied, or the matching pose not baked).</summary>
        Matrix4x4?[] Motions(Transform[] bones)
        {
            bones ??= System.Array.Empty<Transform>();
            var motion = new Matrix4x4?[bones.Length];
            for (int b = 0; b < bones.Length; b++)
            {
                Transform c = _viewSkeleton.CopyOf(bones[b]);
                if (c != null && _stillWorldInverse.TryGetValue(c, out Matrix4x4 inverse)) motion[b] = c.localToWorldMatrix * inverse;
            }
            return motion;
        }

        /// <summary>Turns Source Showing Through on or off: the results of the other count are dropped, and the picture is checked again.</summary>
        void SetShowThrough(bool on)
        {
            _viewShowThrough = on;
            foreach (ViewMesh m in _viewMeshes) m.ResStart = m.ResGen = null;
            _seeStart = _seeGen = null;
            _seeMeshes = null;
            _focusMesh = null;
            _clipShownKept.Clear();
            ClearLoop();
            _clipStale = true;
            _clipVersion++;
            _viewPosedKey = null;   // baked again, with the matching pose when on
            Repaint();
        }

        static float[] ShapeWeights(Mesh mesh, List<BlendShapeActivation> active)
        {
            var weights = new float[mesh.blendShapeCount];
            if (active != null)
                foreach (BlendShapeActivation a in active)
                {
                    int i = mesh.GetBlendShapeIndex(a.Name);
                    if (i >= 0) weights[i] = a.Weight;
                }
            return weights;
        }

        /// <summary>The first split vertex of each welded one, into <paramref name="into"/> when it has the size (else a new array).</summary>
        static Vector3[] Welded(Vector3[] split, WeldMap weld, Vector3[] into = null)
        {
            if (split == null || weld == null) return null;
            Vector3[] welded = into != null && into.Length == weld.WeldedCount ? into : new Vector3[weld.WeldedCount];
            for (int w = 0; w < welded.Length; w++) welded[w] = split[weld.WeldedToOriginal[w][0]];
            return welded;
        }

        // ── Clipping ──

        /// <summary>
        /// Each mesh against the source mesh at this frame, before (its weights now) and after (the generation's), the same
        /// check as Advanced Shape Transfer's viewer (<see cref="ClippingCheck"/>).
        /// </summary>
        void RunViewerChecks()
        {
            WaitClipJob();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            _clipShownKept.Clear();
            if (_viewShowThrough)
            {
                SeeInputs see = SeeInputsNow();
                if (see != null)
                {
                    RunSee(see, out ShowThroughResult seeStart, out ShowThroughResult seeGen);
                    TakeSee(see, seeStart, seeGen);
                }
                _clipStale = false;
                _clipVersion++;
                _clipMs = (float)watch.Elapsed.TotalMilliseconds;
                return;
            }
            _checkTimes?.Body.Start();
            // ⋮ Measure Clipping on the GPU (2026-11-19): the same count on the card; the CPU's when it cannot.
            if (UseGpu)
            {
                _checkTimes?.Body.Stop();
                _checkTimes?.Meshes.Start();
                bool measured = GpuMeasureNow(picture: true);
                _checkTimes?.Meshes.Stop();
                if (measured)
                {
                    _clipFailed = false;
                    _clipStale = false;
                    _clipVersion++;
                    _clipMs = (float)watch.Elapsed.TotalMilliseconds;
                    return;
                }
                _checkTimes?.Body.Start();
            }
            ClippingBody body = new ClippingBody(_viewBody.Parts, _viewBody.Positions, null, quickBuild: true);
            _checkTimes?.Body.Stop();
            Vector3[] before = _viewBody.Before;
            ClippingParts parts = _viewBody.Parts;
            var stillBody = new System.Lazy<ClippingBody>(() => before != null ? new ClippingBody(parts, before, null, quickBuild: true) : null);
            ClippingBody StillBody() => stillBody.Value;
            bool wantStill = _clipStill || _checkSkipped != null;
            var checks = new List<MeshCheck>();
            foreach (ViewMesh m in _viewMeshes)
                if (m.Weld != null) checks.Add(CheckInputs(m, copy: false, wantStill));
            _checkTimes?.Occluders.Start();
            Occluders(_clipSeen, _viewBody.Positions, parts.Triangles, checks, out var occStart, out var occGen);
            _checkTimes?.Occluders.Stop();
            _checkTimes?.Meshes.Start();
            // The meshes side by side (2026-11-18: one after another, the small ones left most of the cores idle).
            bool clipStill = _clipStill, backFaces = _clipBackFaces;
            System.Threading.Tasks.Parallel.ForEach(checks, c => RunMeshCheck(c, body, StillBody, clipStill, backFaces, occStart, occGen));
            foreach (MeshCheck c in checks)
            {
                ViewMesh m = c.M;
                TakeMeshCheck(c, stillCurrent: true);
                if (_checkSkipped == null) continue;
                int vertices = m.Weld.WeldedCount * (m.Gen != null ? 2 : 1), taken = 0;
                if (c.Skip) taken = vertices;
                else if (c.Unbent != null) foreach (bool u in c.Unbent) if (u) taken += m.Gen != null ? 2 : 1;
                _checkVertices += vertices;
                _checkVerticesTaken += taken;
            }
            _checkTimes?.Meshes.Stop();
            _clipStale = false;
            _clipVersion++;
            _clipMs = (float)watch.Elapsed.TotalMilliseconds;
        }

        /// <summary>
        /// What one mesh's check reads, settled on this thread (a check beside the editor reads copies), and what it gives: the
        /// matching pose's results when asked for and not kept, and the results now (2026-11-18: with the clipping filters).
        /// </summary>
        sealed class MeshCheck
        {
            public ViewMesh M;
            public Vector3[] Start, Gen, BeforeStart, BeforeGen;
            public ClippingMesh ClipStart, ClipGen;
            public int[] BoneStart, BoneGen;   // each vertex's bone, when its ClippingMesh is still to be made
            public ClippingResult StillStart, StillGen, ResStart, ResGen;
            public bool Skip;                  // the pose did not bend it: it takes the matching pose's result
            public bool[] Unbent;              // the vertices the pose did not bend: each takes the matching pose's answer
        }

        MeshCheck CheckInputs(ViewMesh m, bool copy, bool wantStill)
        {
            // The matching pose's results are kept for one setting of Count Only Clipping Through Back Faces.
            if (m.StillBackFaces != _clipBackFaces)
            {
                m.StillStart = m.StillGen = null;
                m.StillBackFaces = _clipBackFaces;
            }
            var c = new MeshCheck { M = m, ClipStart = m.ClipStart, ClipGen = m.ClipGen };
            c.Skip = _checkSkipped != null && _checkSkipped.Contains(m);
            c.Unbent = !c.Skip && _checkUnbent != null && _checkUnbent.TryGetValue(m, out bool[] unbent) ? unbent : null;
            if (!c.Skip)
            {
                c.Start = m.PosStart != null ? copy ? (Vector3[])m.PosStart.Clone() : m.PosStart : null;
                c.Gen = m.PosGen != null ? copy ? (Vector3[])m.PosGen.Clone() : m.PosGen : null;
            }
            if (wantStill || c.Skip)
            {
                // Made new by each bake of the matching pose, never written into: read as they are.
                c.BeforeStart = m.BeforeStart;
                c.BeforeGen = m.Gen != null ? m.BeforeGen : null;
                c.StillStart = m.StillStart;
                c.StillGen = m.StillGen;
            }
            if (c.ClipStart == null && (c.Start != null || (c.StillStart == null && c.BeforeStart != null))) c.BoneStart = ClipBones(m, m.StartWeights);
            if (c.ClipGen == null && (c.Gen != null || (c.StillGen == null && c.BeforeGen != null))) c.BoneGen = ClipBones(m, m.GenWeights);
            return c;
        }

        /// <summary>
        /// Count Only Clipping That Can Be Seen's trees: the body and every mesh shown (hidden ones left out), with the current
        /// weights and with the generated ones (a mesh with no generation is the same in both); null when the toggle is off.
        /// Reads only the checks' positions (runs beside the editor too).
        /// </summary>
        static void Occluders(bool on, Vector3[] body, int[] bodyTriangles, List<MeshCheck> checks, out System.Lazy<BVHTree> start, out System.Lazy<BVHTree> gen)
        {
            start = gen = null;
            if (!on || body == null) return;
            var startSet = new List<Vector3[]>();
            var genSet = new List<Vector3[]>();
            var tris = new List<int[]>();
            bool anyGen = false;
            foreach (MeshCheck c in checks)
            {
                bool shown = !c.M.Hidden && c.Start != null;
                startSet.Add(shown ? c.Start : null);
                genSet.Add(shown ? c.Gen ?? c.Start : !c.M.Hidden ? c.Gen : null);
                tris.Add(c.M.WeldedTriangles);
                if (c.Gen != null) anyGen = true;
            }
            // Made only when a vertex is to be looked at.
            start = new System.Lazy<BVHTree>(() => ClippingCheck.Occluders(body, bodyTriangles, startSet, tris));
            gen = anyGen ? new System.Lazy<BVHTree>(() => ClippingCheck.Occluders(body, bodyTriangles, genSet, tris)) : start;
        }

        /// <summary>One mesh's check; reads only <paramref name="c"/> and the bodies (runs beside the editor too).</summary>
        static void RunMeshCheck(MeshCheck c, ClippingBody body, System.Func<ClippingBody> stillBody, bool clipStill, bool backFaces,
            System.Lazy<BVHTree> occStart, System.Lazy<BVHTree> occGen)
        {
            ViewMesh m = c.M;
            Vector3[] scratch = null;
            // The matching pose's check: every vertex's signed distance kept, the back-face filter as it is now.
            var stillFilters = new ClippingFilters { BackFacesOnly = backFaces, KeepSigned = true };
            if (c.StillStart == null && c.BeforeStart != null && stillBody() != null)
            {
                c.ClipStart ??= new ClippingMesh(c.BeforeStart, m.WeldedTriangles, c.BoneStart, null, m.Weld);
                c.StillStart = ClippingCheck.Run(stillBody(), c.ClipStart.WithRest(c.BeforeStart), 0f, ref scratch, stillFilters);
            }
            if (c.StillGen == null && c.BeforeGen != null && stillBody() != null)
            {
                c.ClipGen ??= new ClippingMesh(c.BeforeGen, m.WeldedTriangles, c.BoneGen, null, m.Weld);
                scratch = null;
                c.StillGen = ClippingCheck.Run(stillBody(), c.ClipGen.WithRest(c.BeforeGen), 0f, ref scratch, stillFilters);
            }
            if (c.Skip)
            {
                // Moved as one piece with the body round it: it clips as in the matching pose, and nothing went deeper.
                c.ResStart = Taken(c.StillStart, clipStill);
                c.ResGen = m.Gen != null ? Taken(c.StillGen, clipStill) : null;
                if (c.ResGen != null && c.ResStart != null) ClippingCheck.MarkInsideAtZero(c.ResGen, c.ResStart);
                return;
            }
            if (c.Start != null)
            {
                c.ClipStart ??= new ClippingMesh(c.Start, m.WeldedTriangles, c.BoneStart, null, m.Weld);
                scratch = null;
                c.ResStart = ClippingCheck.Run(body, c.ClipStart.WithRest(c.Start), 0f, ref scratch, Filters(c.StillStart, clipStill, backFaces, c.Unbent, occStart));
            }
            if (c.Gen != null)
            {
                c.ClipGen ??= new ClippingMesh(c.Gen, m.WeldedTriangles, c.BoneGen, null, m.Weld);
                scratch = null;
                c.ResGen = ClippingCheck.Run(body, c.ClipGen.WithRest(c.Gen), 0f, ref scratch, Filters(c.StillGen, clipStill, backFaces, c.Unbent, occGen));
                // What the new weights brought in: a vertex inside before too is marked (shown dimmer).
                if (c.ResStart != null) ClippingCheck.MarkInsideAtZero(c.ResGen, c.ResStart);
            }
        }

        /// <summary>
        /// The filters on now, measured against the matching pose's <paramref name="still"/>, and the vertices that take its answer
        /// (<paramref name="unbent"/>, null: none); null when there is nothing of either.
        /// </summary>
        static ClippingFilters Filters(ClippingResult still, bool clipStill, bool backFaces, bool[] unbent, System.Lazy<BVHTree> occluders) =>
            !clipStill && !backFaces && unbent == null && occluders == null ? null : new ClippingFilters
            {
                StillSigned = clipStill ? still?.Signed : null, BackFacesOnly = backFaces, Unbent = unbent, Still = unbent != null ? still : null,
                Occluders = occluders,
            };

        /// <summary>The matching pose's result for a mesh the pose did not bend: none with Leave Out Clipping of the Matching Pose (nothing went deeper).</summary>
        static ClippingResult Taken(ClippingResult still, bool clipStill) =>
            still == null ? null : clipStill ? ClippingResult.None(still.Inside.Length) : still;

        /// <summary>A mesh's check into the mesh; the matching pose's results only when <paramref name="stillCurrent"/> (still the matching pose baked).</summary>
        void TakeMeshCheck(MeshCheck c, bool stillCurrent)
        {
            ViewMesh m = c.M;
            m.ClipStart = c.ClipStart ?? m.ClipStart;
            m.ClipGen = c.ClipGen ?? m.ClipGen;
            if (stillCurrent && m.StillBackFaces == _clipBackFaces)
            {
                m.StillStart = c.StillStart ?? m.StillStart;
                m.StillGen = c.StillGen ?? m.StillGen;
            }
            m.ResStart = c.ResStart;
            m.ResGen = c.ResGen;
            m.NextArea = 0;
        }

        /// <summary>A clipping filter (or the count it applies to) turned on or off: every count is made again.</summary>
        void ClipFiltersChanged()
        {
            foreach (ViewMesh m in _viewMeshes) m.ResStart = m.ResGen = null;
            _focusMesh = null;
            _clipShownKept.Clear();
            ClearLoop();
            _clipStale = true;
            _clipVersion++;
            _viewPosedKey = null;   // baked again, with the matching pose when a filter needs it
            Repaint();
        }

        /// <summary>
        /// A clipping check running beside the editor (2.1.0, twentieth round), on copies of this frame's positions: what
        /// <see cref="RunViewerChecks"/> does, without holding the window still. One at a time (the body's parts are shared).
        /// </summary>
        sealed class ClipJob
        {
            // The picture it measures: the bake it read, and the body's parts (a review: the pose key alone did not name a new
            // source or new meshes, so an old check could be taken for them, with the old source's bones).
            public int BakeVersion;
            public ClippingParts Parts;
            public System.Threading.Tasks.Task Task;
            public readonly List<MeshCheck> Results = new List<MeshCheck>();
            public float Ms;
            // The clipping filters it ran with, and the matching pose it measured against (2026-11-18).
            public bool ClipStill, BackFaces, Seen;
            public string BeforeKey;
            // Source Showing Through: what it read, and each side's result (null: the other count ran).
            public SeeInputs See;
            public ShowThroughResult SeeStart, SeeGen;
        }

        /// <summary>What Source Showing Through reads, settled on this thread (this frame's positions copied: the next bake writes into the same arrays).</summary>
        sealed class SeeInputs
        {
            public readonly List<ViewMesh> Meshes = new List<ViewMesh>();
            public Vector3[] Body, BodyBefore;
            public int[] Triangles, Edges;
            public readonly List<Vector3[]> Start = new List<Vector3[]>(), Gen = new List<Vector3[]>();
            public readonly List<Vector3[]> BeforeStart = new List<Vector3[]>(), BeforeGen = new List<Vector3[]>();
            public readonly List<int[]> Tris = new List<int[]>();
            public bool AnyGen;
            public ShowThroughResult CoverStart, CoverGen;
            public string BeforeKey;
        }

        /// <summary>Source Showing Through's inputs now, or null before the matching pose is baked. A hidden mesh is left out (null), with its number kept.</summary>
        SeeInputs SeeInputsNow()
        {
            if (_viewBody?.Positions == null || _viewBody.Before == null) return null;
            _viewBody.Edges ??= ShowThroughCheck.EdgesOf(_viewBody.Parts.Triangles);
            var see = new SeeInputs
            {
                Body = (Vector3[])_viewBody.Positions.Clone(), BodyBefore = _viewBody.Before, Triangles = _viewBody.Parts.Triangles,
                Edges = _viewBody.Edges, CoverStart = _coverStart, CoverGen = _coverGen, BeforeKey = _beforeKey,
            };
            foreach (ViewMesh m in _viewMeshes)
            {
                if (m.Weld == null) continue;
                bool shown = !m.Hidden && m.PosStart != null && m.BeforeStart != null;
                bool gen = shown && m.PosGen != null && m.BeforeGen != null;
                Vector3[] start = shown ? (Vector3[])m.PosStart.Clone() : null;
                see.Meshes.Add(m);
                see.Tris.Add(m.WeldedTriangles);
                see.Start.Add(start);
                see.BeforeStart.Add(shown ? m.BeforeStart : null);
                // A mesh with no generation covers the same with either weights.
                see.Gen.Add(gen ? (Vector3[])m.PosGen.Clone() : start);
                see.BeforeGen.Add(gen ? m.BeforeGen : shown ? m.BeforeStart : null);
                if (gen) see.AnyGen = true;
            }
            return see;
        }

        /// <summary>Source Showing Through on <paramref name="see"/>: each side's cover when not kept, then each side now. Reads only its inputs (runs beside the editor).</summary>
        static void RunSee(SeeInputs see, out ShowThroughResult start, out ShowThroughResult gen)
        {
            see.CoverStart ??= ShowThroughCheck.Before(see.BodyBefore, see.Triangles, see.BeforeStart, see.Tris);
            start = ShowThroughCheck.Now(see.CoverStart, see.Body, see.Triangles, see.Edges, see.Start, see.Tris);
            gen = null;
            if (!see.AnyGen) return;
            see.CoverGen ??= ShowThroughCheck.Before(see.BodyBefore, see.Triangles, see.BeforeGen, see.Tris);
            gen = ShowThroughCheck.Now(see.CoverGen, see.Body, see.Triangles, see.Edges, see.Gen, see.Tris);
        }

        /// <summary>Source Showing Through's result into the meshes: each mesh's source vertices that show, as its clipping (in the source's vertex numbers).</summary>
        void TakeSee(SeeInputs see, ShowThroughResult start, ShowThroughResult gen)
        {
            if (see.BeforeKey == _beforeKey)
            {
                _coverStart = see.CoverStart;
                _coverGen = see.CoverGen;
            }
            _seeStart = start;
            _seeGen = gen;
            _seeMeshes = see.Meshes;
            for (int k = 0; k < see.Meshes.Count; k++)
            {
                ViewMesh m = see.Meshes[k];
                m.ResStart = start.PerMesh[k];
                m.ResGen = gen != null && m.Gen != null ? gen.PerMesh[k] : null;
                // What the new weights brought in: shown with the current weights too is marked (the ⋮ shows it).
                if (m.ResGen != null) ClippingCheck.MarkInsideAtZero(m.ResGen, m.ResStart);
                m.NextArea = 0;
            }
        }

        ClipJob _clipJob;

        void StartViewerChecks()
        {
            if (_viewBody?.Positions == null) return;
            // The GPU count runs here, on this thread (the graphics are this thread's); it is quick.
            if (UseGpu && !_viewShowThrough)
            {
                RunViewerChecks();
                AddCheckedMoment();
                return;
            }
            ClippingParts parts = _viewBody.Parts;
            var job = new ClipJob { BakeVersion = _viewBakeVersion, Parts = parts };
            if (_viewShowThrough)
            {
                SeeInputs see = SeeInputsNow();
                if (see == null) return;   // the matching pose is baked on the next pass
                _clipFailed = false;
                job.See = see;
                job.Task = System.Threading.Tasks.Task.Run(() =>
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    RunSee(see, out job.SeeStart, out job.SeeGen);
                    job.Ms = (float)watch.Elapsed.TotalMilliseconds;
                });
                _clipJob = job;
                EditorApplication.update -= PollClipJob;
                EditorApplication.update += PollClipJob;
                return;
            }
            _clipFailed = false;
            var bodyAt = (Vector3[])_viewBody.Positions.Clone();
            // The matching pose's positions are made new by each of its bakes, never written into: read as they are.
            Vector3[] bodyBefore = _clipStill ? _viewBody.Before : null;
            bool clipStill = _clipStill, backFaces = _clipBackFaces, seen = _clipSeen;
            int[] bodyTriangles = parts.Triangles;
            job.ClipStill = clipStill;
            job.BackFaces = backFaces;
            job.Seen = seen;
            job.BeforeKey = _beforeKey;
            // What the thread reads, settled here: the positions copied (the next bake writes into the same arrays), and each
            // vertex's bone (it reads the renderer's bones, which only this thread may).
            var inputs = new List<MeshCheck>();
            foreach (ViewMesh m in _viewMeshes)
                if (m.Weld != null) inputs.Add(CheckInputs(m, copy: true, wantStill: clipStill));
            job.Task = System.Threading.Tasks.Task.Run(() =>
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var body = new ClippingBody(parts, bodyAt, null, quickBuild: true);
                var stillBody = new System.Lazy<ClippingBody>(() => bodyBefore != null ? new ClippingBody(parts, bodyBefore, null, quickBuild: true) : null);
                ClippingBody StillBody() => stillBody.Value;
                Occluders(seen, bodyAt, bodyTriangles, inputs, out var occStart, out var occGen);
                System.Threading.Tasks.Parallel.ForEach(inputs, c => RunMeshCheck(c, body, StillBody, clipStill, backFaces, occStart, occGen));
                job.Results.AddRange(inputs);
                job.Ms = (float)watch.Elapsed.TotalMilliseconds;
            });
            _clipJob = job;
            EditorApplication.update -= PollClipJob;
            EditorApplication.update += PollClipJob;
        }

        /// <summary>Repaints once the check is done, so the next layout event takes its result.</summary>
        void PollClipJob()
        {
            if (this == null || _clipJob == null) { EditorApplication.update -= PollClipJob; return; }
            if (!_clipJob.Task.IsCompleted) return;
            EditorApplication.update -= PollClipJob;
            Repaint();
        }

        /// <summary>The finished check's result, on the layout event: kept when the picture is still the one it measured.</summary>
        void TakeClipJob()
        {
            ClipJob job = _clipJob;
            _clipJob = null;
            if (job.Task.IsFaulted)
            {
                Debug.LogException(job.Task.Exception?.InnerException ?? job.Task.Exception);
                _clipStale = false;   // no retry on every pass; the rows say it failed
                _clipFailed = true;
                _clipVersion++;
                return;
            }
            // The picture moved on (a new bake, a new source or meshes): _clipStale stays, and a new check starts.
            if (job.BakeVersion != _viewBakeVersion || _viewBody == null || job.Parts != _viewBody.Parts) return;
            // The other count than the one on show now (the ⋮ was turned while it ran): a new check starts.
            if ((job.See != null) != _viewShowThrough) return;
            _clipShownKept.Clear();
            if (job.See != null)
            {
                foreach (ViewMesh m in job.See.Meshes) if (!_viewMeshes.Contains(m)) return;   // the meshes changed: checked again
                TakeSee(job.See, job.SeeStart, job.SeeGen);
                _clipStale = false;
                _clipVersion++;
                _clipMs = job.Ms;
                return;
            }
            // Made with other clipping filters than the ones on now (a ⋮ turned while it ran): a new check starts.
            if (job.ClipStill != _clipStill || job.BackFaces != _clipBackFaces || job.Seen != _clipSeen) return;
            bool stillCurrent = job.BeforeKey == _beforeKey;
            foreach (MeshCheck c in job.Results)
                if (_viewMeshes.Contains(c.M)) TakeMeshCheck(c, stillCurrent);
            AddCheckedMoment();
            _clipStale = false;
            _clipVersion++;
            _clipMs = job.Ms;
        }

        /// <summary>A check still running is waited for and dropped (before a check on this thread: they share the body's parts).</summary>
        void WaitClipJob()
        {
            if (_clipJob == null) return;
            try { _clipJob.Task.Wait(); }
            catch (System.AggregateException) { }
            _clipJob = null;
        }

        /// <summary>Each welded vertex's bone in the body's terms, from <paramref name="weights"/>: its strongest bone by name, or the nearest parent the body has.</summary>
        int[] ClipBones(ViewMesh m, BoneWeight[] weights)
        {
            Transform[] bones = m.Renderer.bones ?? System.Array.Empty<Transform>();
            var mapped = new int[bones.Length];
            for (int b = 0; b < bones.Length; b++)
            {
                mapped[b] = -1;
                for (Transform t = bones[b]; t != null && mapped[b] < 0; t = t.parent) mapped[b] = _viewBody.Parts.BoneId(t.name);
            }
            var bone = new int[m.Weld.WeldedCount];
            for (int w = 0; w < bone.Length; w++)
            {
                int i = m.Weld.WeldedToOriginal[w][0];
                int bi = weights != null && i < weights.Length ? weights[i].boneIndex0 : -1;
                bone[w] = bi >= 0 && bi < mapped.Length ? mapped[bi] : -1;
            }
            return bone;
        }

        /// <summary>The clipping result of the side on show, or null.</summary>
        ClippingResult ShownClipping(ViewMesh m) => m.ShowsGen(_viewShowing) ? m.ResGen : m.ResStart;

        /// <summary>
        /// A vertex counts as clipping on show, with either weights (2026-11-17, the owner: Generated shows all of its clipping,
        /// the new stands out; until then Generated showed only the new, and ⋮ Current Clipping Too the rest).
        /// </summary>
        bool ClipsShown(ViewMesh m, int w)
        {
            ClippingResult r = ShownClipping(m);
            return r != null && r.Counts(w, true);
        }

        /// <summary>With Generated, clipping the current weights do not have (the mesh's full colour); with Current, all of it.</summary>
        bool ClipIsNew(ViewMesh m, int w)
        {
            ClippingResult r = ShownClipping(m);
            return r != null && (!m.ShowsGen(_viewShowing) || r.Counts(w, false));
        }

        /// <summary>Clipping's colour of a vertex: the mesh's, dimmed toward <paramref name="grey"/> where the current weights clip there too.</summary>
        Color32 ClipColour(ViewMesh m, int w, Color32 own, Color32 grey) =>
            !ClipsShown(m, w) ? grey : ClipIsNew(m, w) ? own : Color32.Lerp(own, grey, AlsoBeforeDim);

        /// <summary>How far clipping the current weights have too is dimmed toward the grey (0: not at all).</summary>
        const float AlsoBeforeDim = 0.6f;

        /// <summary>The vertices a result counts as inside (welded indices), or null for none.</summary>
        static int[] InsideOf(ClippingResult r)
        {
            if (r == null || r.InsideCount == 0) return null;
            var list = new List<int>(r.InsideCount);
            for (int i = 0; i < r.Inside.Length; i++) if (r.Inside[i]) list.Add(i);
            return list.ToArray();
        }

        /// <summary>
        /// The moment of the last Check whose clipping is on show at <paramref name="seconds"/>: a moment within 0.03 s of it; else,
        /// by joint turn, the moment whose pose is nearest (the way back of a bend shows the way out's); else the nearest in time.
        /// −1 without a Check.
        /// </summary>
        int ReplayMomentAt(float seconds)
        {
            if (_loopTimes == null || _loopTimes.Length == 0) return -1;
            int nearest = 0;
            for (int k = 1; k < _loopTimes.Length; k++)
                if (Mathf.Abs(_loopTimes[k] - seconds) < Mathf.Abs(_loopTimes[nearest] - seconds)) nearest = k;
            if (Mathf.Abs(_loopTimes[nearest] - seconds) <= 0.03f || _loopPlan == null) return nearest;
            int planned = _loopPlan.NearestTo(seconds);
            if (planned < 0 || planned >= _loopPlan.Times.Length) return nearest;
            int at = System.Array.IndexOf(_loopTimes, _loopPlan.Times[planned]);
            return at >= 0 ? at : nearest;
        }

        /// <summary>
        /// While the animation plays or the time is dragged, in Clipping, after a Check of this animation: each mesh's results are
        /// the Check's at <see cref="ReplayMomentAt"/> (made once a moment), so the picture and the rows follow the animation. Off
        /// the moment it stops: the picture's own check runs then.
        /// </summary>
        void ApplyReplay()
        {
            bool on = (_viewPlaying || _viewScrubbing) && _viewMode == ColClipping && !_viewShowThrough && _loopTimes != null;
            int k = on ? ReplayMomentAt(_viewTime) : -1;
            _replayMoment = k;
            if (k < 0) return;
            foreach (ViewMesh m in _viewMeshes)
            {
                if (m.Weld == null || m.LoopInsideStart == null || k >= m.LoopInsideStart.Length) continue;
                if (m.ReplayMoment != k)
                {
                    m.ReplayStart = ResultOf(m.LoopInsideStart[k], m.Weld.WeldedCount);
                    m.ReplayGen = m.Gen != null ? ResultOf(m.LoopInsideGen[k], m.Weld.WeldedCount) : null;
                    if (m.ReplayGen != null) ClippingCheck.MarkInsideAtZero(m.ReplayGen, m.ReplayStart);
                    // Its areas, for the dots and Next Clipping (2026-11-18, the owner: while playing the dots stayed where the
                    // picture last stopped). The dots are placed on the mesh as it is drawn (DrawClipMarkers).
                    int[] edges = (m.ClipStart ?? m.ClipGen)?.Edges;
                    if (edges != null)
                    {
                        if (m.PosStart != null) m.ReplayStart.Areas = ClippingCheck.Areas(edges, m.PosStart, m.ReplayStart);
                        if (m.ReplayGen != null && m.PosGen != null) m.ReplayGen.Areas = ClippingCheck.Areas(edges, m.PosGen, m.ReplayGen);
                    }
                    m.ReplayMoment = k;
                }
                m.ResStart = m.ReplayStart;
                m.ResGen = m.ReplayGen;
            }
        }

        static ClippingResult ResultOf(int[] inside, int vertexCount)
        {
            ClippingResult r = ClippingResult.None(vertexCount);
            if (inside == null) return r;
            foreach (int v in inside)
                if (v >= 0 && v < vertexCount)
                {
                    r.Inside[v] = true;
                    r.InsideCount++;
                }
            return r;
        }

        /// <summary>
        /// The picture's own check of a paused moment the last Check did not look at (2026-11-18, the owner: "check frame the
        /// active frame ... automatically when the user pauses"): added to the Check as one of its moments, a mark under Time,
        /// and each mesh's worst when it is worse.
        /// </summary>
        void AddCheckedMoment()
        {
            if (_loopTimes == null || _viewShowThrough || _viewMode != ColClipping || ShownTestPose() == null) return;
            float time = Mathf.Round(_viewTime * 100f) / 100f;
            int at = 0;
            while (at < _loopTimes.Length && _loopTimes[at] < time) at++;
            if (at < _loopTimes.Length && Mathf.Abs(_loopTimes[at] - time) < 0.005f) return;
            foreach (ViewMesh m in _viewMeshes)
                if (m.Weld != null && (m.ResStart == null || m.LoopNewAt == null || m.LoopNewAt.Length != _loopTimes.Length)) return;   // not every mesh measured
            _loopTimes = Inserted(_loopTimes, at, time);
            foreach (ViewMesh m in _viewMeshes)
            {
                if (m.Weld == null || m.LoopNewAt == null) continue;
                int before = ClipCount(m.ResStart, true);
                int after = m.ResGen != null ? ClipCount(m.ResGen, true) : before;
                int brought = m.ResGen != null ? ClipCount(m.ResGen, false) : before;
                m.LoopNewAt = Inserted(m.LoopNewAt, at, brought);
                m.LoopBeforeAt = Inserted(m.LoopBeforeAt, at, before);
                m.LoopAfterAt = Inserted(m.LoopAfterAt, at, after);
                m.LoopInsideStart = Inserted(m.LoopInsideStart, at, InsideOf(m.ResStart));
                m.LoopInsideGen = Inserted(m.LoopInsideGen, at, InsideOf(m.ResGen));
                m.ReplayMoment = -1;
                m.LoopBefore = Mathf.Max(m.LoopBefore, before);
                m.LoopAfter = Mathf.Max(m.LoopAfter, after);
                if (brought > m.LoopNew)
                {
                    m.LoopNew = brought;
                    m.LoopWorst = time;
                }
            }
        }

        static T[] Inserted<T>(T[] array, int at, T value)
        {
            var list = new List<T>(array ?? System.Array.Empty<T>());
            list.Insert(Mathf.Clamp(at, 0, list.Count), value);
            return list.ToArray();
        }

        int ClipCount(ClippingResult r, bool includeBefore)
        {
            if (r == null) return 0;
            int n = 0;
            for (int i = 0; i < r.Inside.Length; i++) if (r.Counts(i, includeBefore)) n++;
            return n;
        }

        /// <summary>
        /// The test pose's loop at about four moments a second (12 to 48), or a loop made of moves at its start and each move's
        /// peaks, or Knees bend every 2° (<see cref="TestPoses.CheckMoments"/>); then, but for Knees bend, four more moments where
        /// clipping starts on a mesh (2026-11-18, the owner: four a second "miss parts of the animation"). Each mesh
        /// before and after: the most clipping vertices each had, and when (the owner: "A Rotation/Pose/Animation test that checks
        /// for clipping Before/After").
        /// </summary>
        void CheckLoop()
        {
            TestPose test = ShownTestPose();
            if (test == null || _viewBody == null) return;
            float keep = _viewTime;
            _checkTimes = new CheckTimes();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var planTimes = new List<float>();
            // ⋮ Check Clipping by Joint Turn (2026-11-18): every 10° any joint turns (5° at first), each joint's farthest turns, no pose twice.
            JointTurnMoments.Plan byTurn = null;
            if (_checkByTurn)
            {
                EditorUtility.DisplayProgressBar("Weight Transfer", $"Finding the moments of {test.Name} to check", 0f);
                try
                {
                    _checkTimes?.Plan.Start();
                    byTurn = PlanKept(test);   // made once for the animation (2026-11-19: 1.3 s of a Check)
                    _checkTimes?.Plan.Stop();
                }
                finally { EditorUtility.ClearProgressBar(); }
                planTimes.AddRange(byTurn.Times);
            }
            else
            {
                // About four moments a second. A loop made of moves (Full range of motion, 16.5 s since the hand-rotation build)
                // at its start and each move's quarter, half and three quarters, so each move's farthest turn is checked (four a
                // second would have needed 66 moments; the cap of 48 would have missed the peaks).
                float[] plan = TestPoses.CheckMoments(test);
                int planned = plan != null ? plan.Length : Mathf.Clamp(Mathf.CeilToInt(test.Seconds * 4f), 12, 48);
                for (int k = 0; k < planned; k++) planTimes.Add(Mathf.Round((plan != null ? plan[k] : test.Seconds * k / planned) * 100f) / 100f);
            }
            // Each moment checked: each mesh's clipping with the current weights (before), the generated (after) and what the new
            // weights brought in (without a generation: all of it).
            var measured = new SortedDictionary<float, (int[] Before, int[] After, int[] Brought, int[][] InStart, int[][] InGen)>();
            bool finished = false;
            // ⋮ Measure Clipping on the GPU: each moment posed and measured on the card, no bake on the CPU.
            bool onGpu = UseGpu;
            if (onGpu && _clipStill)
            {
                ActiveNow(out List<BlendShapeActivation> sa, out List<TargetShapeActivation> ta);
                BakeBefore(sa, ta);   // the matching pose's key, so its depths are measured again when it changes
            }
            _checkVertices = _checkVerticesTaken = 0;
            bool Measure(float time, string pass, float progress)
            {
                if (measured.ContainsKey(time)) return true;
                _viewTime = time;
                _checkTimes.Bar.Start();
                bool cancel = EditorUtility.DisplayCancelableProgressBar("Weight Transfer", $"Checking {test.Name} at {time:0.00} s{pass}", progress);
                _checkTimes.Bar.Stop();
                if (cancel) return false;
                bool gpuDone = false;
                if (onGpu && UseGpu)
                {
                    _checkTimes.Meshes.Start();
                    gpuDone = GpuMeasureNow(picture: false, time);   // the Current weights' answers kept for this moment are taken
                    _checkTimes.Meshes.Stop();
                }
                if (!gpuDone)
                {
                    _checkTimes.Bake.Start();
                    BakeViewer(both: true, checking: true);
                    _checkTimes.Bake.Stop();
                    RunViewerChecks();
                }
                int n = _viewMeshes.Count;
                var before = new int[n];
                var after = new int[n];
                var brought = new int[n];
                var inStart = new int[n][];
                var inGen = new int[n][];
                for (int i = 0; i < n; i++)
                {
                    ViewMesh m = _viewMeshes[i];
                    before[i] = ClipCount(m.ResStart, true);
                    after[i] = m.ResGen != null ? ClipCount(m.ResGen, true) : before[i];
                    brought[i] = m.ResGen != null ? ClipCount(m.ResGen, false) : before[i];
                    inStart[i] = InsideOf(m.ResStart);
                    inGen[i] = InsideOf(m.ResGen);
                }
                measured[time] = (before, after, brought, inStart, inGen);
                return true;
            }
            try
            {
                finished = true;
                for (int k = 0; k < planTimes.Count && finished; k++) finished = Measure(planTimes[k], "", 0.5f * k / planTimes.Count);
                // 2026-11-18, the owner: four moments a second "miss parts of the animation". Where clipping starts (a mesh with no
                // new clipping at one moment and some at the next), four more moments, evenly spaced, so a peek is found where it
                // starts; only there (the owner: between every two that differ made Full range of motion four times as long). Knees
                // bend is already checked every 2° of its bend. By joint turn, only between two moments that are neighbors in the
                // pose (the way back of a bend is not checked, so the next moment in time can be a pose far away).
                if (finished && (byTurn != null || test.Name != TestPoses.KneesBendName))
                {
                    var extra = new List<float>();
                    for (int k = 0; k + 1 < planTimes.Count; k++)
                    {
                        if (byTurn != null && !byTurn.JoinsNext[k]) continue;
                        float a = planTimes[k], b = planTimes[k + 1];
                        if (!measured.TryGetValue(a, out var ma) || !measured.TryGetValue(b, out var mb) || !Starts(ma.Brought, mb.Brought)) continue;
                        for (int j = 1; j <= 4; j++)
                        {
                            float t = Mathf.Round((a + (b - a) * j / 5f) * 100f) / 100f;
                            if (t > a && t < b && !extra.Contains(t)) extra.Add(t);
                        }
                    }
                    for (int k = 0; k < extra.Count && finished; k++)
                        finished = Measure(extra[k], $" (between changes, {k + 1} of {extra.Count})", 0.5f + 0.5f * k / extra.Count);
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                _checkSkipped = null;
                _checkUnbent = null;
                _checkProfile = _checkTimes?.ToString();
                _checkTimes = null;
            }
            int moments = measured.Count;
            var times = new float[moments];
            measured.Keys.CopyTo(times, 0);
            for (int i = 0; i < _viewMeshes.Count; i++)
            {
                ViewMesh m = _viewMeshes[i];
                m.LoopBefore = m.LoopAfter = m.LoopNew = 0;
                m.LoopWorst = 0f;
                m.LoopNewAt = new int[moments];
                m.LoopBeforeAt = new int[moments];
                m.LoopAfterAt = new int[moments];
                m.LoopInsideStart = new int[moments][];
                m.LoopInsideGen = new int[moments][];
                m.ReplayMoment = -1;
                for (int k = 0; k < moments; k++)
                {
                    var r = measured[times[k]];
                    m.LoopBefore = Mathf.Max(m.LoopBefore, r.Before[i]);
                    m.LoopAfter = Mathf.Max(m.LoopAfter, r.After[i]);
                    m.LoopNewAt[k] = r.Brought[i];
                    m.LoopBeforeAt[k] = r.Before[i];
                    m.LoopAfterAt[k] = r.After[i];
                    m.LoopInsideStart[k] = r.InStart[i];
                    m.LoopInsideGen[k] = r.InGen[i];
                    if (r.Brought[i] > m.LoopNew)
                    {
                        m.LoopNew = r.Brought[i];
                        m.LoopWorst = times[k];
                    }
                }
            }
            _viewPosedKey = null;
            if (!finished)
            {
                ClearLoop();
                _viewTime = keep;
                Repaint();
                return;
            }
            _loopTimes = times;
            _loopPlan = byTurn;
            // The owner: "whatever it seemed to Detect isn't even visible". So the picture goes to the worst moment, in
            // Clipping, framed on its worst mesh, and the moments checked are marked under Time.
            int worst = WorstMoment(out int most, out ViewMesh worstMesh);
            string seconds = $"{watch.Elapsed.TotalSeconds:0.0} s";
            // What the Check did, for comparing the ⋮'s settings: said after the result when the line has room, and in its tooltip.
            _loopStats = $"{moments} moments" + (byTurn != null ? $" by joint turn ({byTurn.Peaks} farthest turns)" : "") + $", {seconds}" +
                         (onGpu && UseGpu ? ", measured on the GPU" : "") +
                         (_checkSkipUnbent && _checkVertices > 0 ? $", {100.0 * _checkVerticesTaken / _checkVertices:0}% of the vertex checks taken from the matching pose" : "");
            BaviLog.Detail($"[Weight Transfer] Check Clipping on {test.Name}: {_loopStats}; filters: matching pose {(_clipStill ? "left out" : "counted")}, " +
                           $"front faces {(_clipBackFaces ? "left out" : "counted")}, unseen {(_clipSeen ? "left out" : "counted")}; time: {_checkProfile}.");
            if (most == 0)
            {
                _viewTime = keep;
                _loopMove = null;
                _loopWarn = false;
                _loopText = _viewGen != null
                    ? $"{test.Name}: the new weights cause no new clipping at any of the {moments} moments checked ({seconds})."
                    : $"{test.Name}: no clipping at any of the {moments} moments checked ({seconds}).";
            }
            else
            {
                _viewTime = times[worst];
                _viewMode = ColClipping;
                string what = _viewGen != null ? "new clipping" : "clipping";
                int meshes = 0;
                foreach (ViewMesh m in _viewMeshes) if (m.LoopNewAt != null && m.LoopNewAt[worst] > 0) meshes++;
                // A loop made of moves names its move there (a critic: "Worst at 3.4 s" did not say which of the seven clipped), last,
                // so a narrow line cuts the move, not the mesh.
                _loopMove = TestPoses.MoveAt(test, times[worst]);
                _loopWarn = true;
                _loopText = $"Worst at {times[worst]:0.##} s: {most:N0} {what}" + (worstMesh == null ? "" : meshes > 1 ? $", most on {worstMesh.Renderer.name}" : $" on {worstMesh.Renderer.name}");
                if (worstMesh != null) worstMesh.Hidden = false;
                _frameWorstMesh = worstMesh;
            }
            Repaint();
        }

        /// <summary>
        /// Check Clipping by Joint Turn's moments (<see cref="JointTurnMoments"/>): the copy in the matching pose, then the test at
        /// every 0.01 s from there, the body's bones read each time (no mesh baked). The copy is left in the matching pose.
        /// </summary>
        JointTurnMoments.Plan PlanByTurn(TestPose test)
        {
            PoseSkeleton(withTest: false);
            // The matching pose of every copy, put back before each sample (as PoseSkeleton would, without its bind pose work).
            var copies = new List<Transform>();
            foreach (Transform c in _viewSkeleton.Copies) if (c != null) copies.Add(c);
            var keep = new (Vector3 P, Quaternion Q, Vector3 S)[copies.Count];
            for (int i = 0; i < copies.Count; i++) keep[i] = (copies[i].localPosition, copies[i].localRotation, copies[i].localScale);
            void PutBack()
            {
                for (int i = 0; i < copies.Count; i++)
                {
                    copies[i].localPosition = keep[i].P;
                    copies[i].localRotation = keep[i].Q;
                    copies[i].localScale = keep[i].S;
                }
            }
            var bones = new List<Transform>();
            foreach (Transform b in _sourceRenderer.bones ?? System.Array.Empty<Transform>())
            {
                Transform c = _viewSkeleton.CopyOf(b);
                if (c != null && !bones.Contains(c)) bones.Add(c);
            }
            JointTurnMoments.BonePose[] Read()
            {
                var pose = new JointTurnMoments.BonePose[bones.Count];
                for (int i = 0; i < bones.Count; i++) pose[i] = new JointTurnMoments.BonePose(bones[i].localRotation, bones[i].localPosition, bones[i].localScale);
                return pose;
            }
            JointTurnMoments.BonePose[] still = Read();
            try
            {
                return JointTurnMoments.Pick(test.Seconds, t =>
                {
                    PutBack();
                    test.Apply(_viewSkeleton, t);
                    return Read();
                }, still);
            }
            finally { PutBack(); }
        }

        /// <summary>Clipping starts between the two moments: a mesh with none at <paramref name="a"/> has some at <paramref name="b"/>.</summary>
        static bool Starts(int[] a, int[] b)
        {
            for (int i = 0; i < a.Length && i < b.Length; i++) if (a[i] == 0 && b[i] > 0) return true;
            return false;
        }

        /// <summary>The moment of the last Check with the most clipping on the meshes shown (new clipping with a generation).</summary>
        int WorstMoment(out int most, out ViewMesh worstMesh)
        {
            most = 0;
            worstMesh = null;
            int worst = 0;
            if (_loopTimes == null) return 0;
            for (int k = 0; k < _loopTimes.Length; k++)
            {
                int sum = MomentCount(k);
                if (sum > most)
                {
                    most = sum;
                    worst = k;
                }
            }
            int meshMost = 0;
            foreach (ViewMesh m in _viewMeshes)
                if (m.LoopNewAt != null && m.LoopNewAt[worst] > meshMost)
                {
                    meshMost = m.LoopNewAt[worst];
                    worstMesh = m;
                }
            return worst;
        }

        /// <summary>The clipping at moment <paramref name="k"/> of the last Check, over the meshes shown.</summary>
        int MomentCount(int k)
        {
            int sum = 0;
            foreach (ViewMesh m in _viewMeshes)
                if (m.LoopNewAt != null && k < m.LoopNewAt.Length) sum += m.LoopNewAt[k];
            return sum;
        }

        // ── Playing ──

        void StartPlaying()
        {
            TestPose test = ShownTestPose();
            if (test == null || test.Seconds <= 0f) return;
            _viewPlaying = true;
            _playFrom = EditorApplication.timeSinceStartup - _viewTime;
            EditorApplication.update -= PlayTick;
            EditorApplication.update += PlayTick;
        }

        void StopPlaying()
        {
            _viewPlaying = false;
            EditorApplication.update -= PlayTick;
        }

        void PlayTick()
        {
            if (this == null) { EditorApplication.update -= PlayTick; return; }
            TestPose test = ShownTestPose();
            if (!_viewPlaying || test == null || test.Seconds <= 0f) { StopPlaying(); return; }
            // To 0.01 s, so the Time field reads "6.71", not "6.708554".
            _viewTime = Mathf.Round((float)((EditorApplication.timeSinceStartup - _playFrom) % test.Seconds) * 100f) / 100f;
            Repaint();
        }
    }
}
