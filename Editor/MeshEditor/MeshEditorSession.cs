using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.MeshEditor.Rendering;
using BaviGeometry.MeshEditor.SculptTools;
using BaviGeometry.Shapes;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    public enum ProportionalSymmetryMode
    {
        Legacy,
        WeightedAverage,
        SpatialWeightedAverage
    }

    /// <summary>
    /// One Mesh Editor editing session over an aggregate renderer set. Owns the working mesh, the edit
    /// buffer (<see cref="EditData"/>), the shape document (<see cref="Shapes"/>), the
    /// selection, symmetry maps, vertex groups, undo history, and the display composite.
    ///
    /// Partial files: <c>.Shapes</c> (document, cursor, commands), <c>.History</c>
    /// (undo/redo), <c>.Save</c> (exit and save flow), <c>.Display</c> (preview composite),
    /// <c>.VertexGroups</c> (weights, masks, per-item revert).
    ///
    /// The session is a singleton by necessity: Scene View callbacks cannot receive
    /// injected dependencies. Callers must check <see cref="IsActive"/> before
    /// <see cref="Instance"/>.
    /// </summary>
    public partial class MeshEditorSession
    {
        static MeshEditorSession _instance;
        public static MeshEditorSession Instance => _instance;
        public static bool IsActive => _instance != null;

        // ── What is being edited ──
        public Renderer ActiveRenderer { get; private set; }
        public MeshEditSet EditSet { get; private set; }

        /// <summary>
        /// The working mesh the renderer shows while editing. A projection of the document:
        /// its vertex buffer is the edit buffer (plus previews), its blendshape frames are the
        /// document's committed frames. Never saved as is.
        /// </summary>
        public Mesh ActiveMesh { get; internal set; }

        public EditableMeshData EditData { get; private set; }
        public VertexSelection Selection { get; private set; }
        public ProportionalEdit Proportional { get; private set; }

        // ── Symmetry ──
        //
        // THE RULE, and it is a lifetime rather than a guard: an axis's map exists exactly while
        // that axis is IN USE, and at no other time. It is built when the axis is first switched
        // on — or when Side Lock X is, or when someone asks that axis for a mirror-fidelity
        // number — and it is dropped when the last of those goes away. Entry builds none, a
        // disabled axis has none, and a reader never builds one.
        //
        // WHY A LIFETIME AND NOT A GUARD AT EVERY READER. 2.0.23 narrowed the automatic rebuilds
        // to the enabled axes, and two successive reviews then found the narrowing defeated by
        // call sites that read all three maps as unconditional arguments: DragCache's four were
        // guarded, and ProportionalRadiusRenderer and SculptBrushRenderer were then found doing
        // the same thing on a repaint path. Guarding readers cannot be finished, because nothing
        // stops the next one being written. An axis with NO MAP has nothing to rebuild, whoever
        // reads it and however often, so the class of defect is gone rather than its instances.
        //
        // WHAT IT SAVES, and whose request it is. The owner's words are the specification: "If
        // there's a cost associated with building the symmetry map on all axis I think it's worth
        // noting that symmetry X is the only one that we actually need." Entry used to build
        // three, per owner. Measured by MeshEditPerformanceBenchmarks with BAVI_PERF=1, one run
        // each: MeshEditorSession.EnterSet on one 80,000-vertex mesh went from 394.7 ms to
        // 273.7 ms, and on five from 1567.2 ms to 1178.2 ms — all of it for maps a session that
        // mirrors on X alone would never read.
        //
        // The other half of the owner's sentence — build it faster — is answered in
        // SymmetryMap.Build itself, which now times itself. On a 69,695-vertex fixture with 1.50%
        // of its vertices unmatched, one X map is about 33 ms, where the same fixture cost 65.1 ms
        // before the build was rewritten. BenchSymmetryMapBuild_OwnerScale is where that number
        // comes from, and it is a measurement rather than the estimate ("50-85 ms") that used to
        // stand in these comments.
        //
        // And a second saving that no timing shows: the maps that are no longer built are also no
        // longer KEPT, so none of them can be rebuilt after a stroke for the rest of the session.
        SymmetryMap _symmetryX;
        SymmetryMap _symmetryY;
        SymmetryMap _symmetryZ;

        /// <summary>
        /// Mirror pairs across the mesh X plane, in bind-pose space — or NULL when the X axis is
        /// not in use, which is the state a session starts in.
        ///
        /// Reading this never builds a map. It keeps one that already exists on the geometry,
        /// which is where finding 4's rebuild lands: see
        /// <see cref="KeepSymmetryMapsOnTheGeometry"/>. To make a map exist, put the axis in use
        /// (<see cref="SymmetryXEnabled"/>, <see cref="SideLockX"/>) or ask for one by name with
        /// <see cref="EnsureSymmetryMap"/>.
        ///
        /// NULL IS THE HONEST ANSWER for an axis nobody is using, and every reader in the package
        /// already handles it: the two mirror-overlay helpers open with
        /// <c>if (!enabled || map == null) return;</c>, <c>SculptAxisLock.IsOnBrushSide</c> falls
        /// back to a positional side test, <c>WeightPaintSymmetryUtility.AddSpec</c> drops an axis
        /// with no map, <c>ResolveDominantSide</c> answers +1, and <c>MirrorFidelity</c> has a
        /// sentence of its own for it.
        /// </summary>
        public SymmetryMap SymmetryX
        {
            get { KeepSymmetryMapsOnTheGeometry(); return _symmetryX; }
            private set => _symmetryX = value;
        }

        /// <summary>Mirror pairs across the mesh Y plane, or null. See <see cref="SymmetryX"/>.</summary>
        public SymmetryMap SymmetryY
        {
            get { KeepSymmetryMapsOnTheGeometry(); return _symmetryY; }
            private set => _symmetryY = value;
        }

        /// <summary>Mirror pairs across the mesh Z plane, or null. See <see cref="SymmetryX"/>.</summary>
        public SymmetryMap SymmetryZ
        {
            get { KeepSymmetryMapsOnTheGeometry(); return _symmetryZ; }
            private set => _symmetryZ = value;
        }

        /// <summary>
        /// Mirror edits across the mesh X plane. Switching it ON is where the X map is paid for:
        /// one build, on that keypress, for that axis alone. Switching it OFF gives the map back,
        /// unless <see cref="SideLockX"/> is still using it.
        /// </summary>
        public bool SymmetryXEnabled
        {
            get => _symmetryXEnabled;
            set
            {
                if (value == _symmetryXEnabled) return;
                _symmetryXEnabled = value;
                if (value) { EnsureSymmetryMap(SymmetryAxis.X); ReportMirrorFidelity(SymmetryAxis.X); }
                else ReleaseSymmetryMapIfUnused(SymmetryAxis.X);
            }
        }

        /// <summary>Mirror edits across the mesh Y plane. See <see cref="SymmetryXEnabled"/>.</summary>
        public bool SymmetryYEnabled
        {
            get => _symmetryYEnabled;
            set
            {
                if (value == _symmetryYEnabled) return;
                _symmetryYEnabled = value;
                if (value) { EnsureSymmetryMap(SymmetryAxis.Y); ReportMirrorFidelity(SymmetryAxis.Y); }
                else ReleaseSymmetryMapIfUnused(SymmetryAxis.Y);
            }
        }

        /// <summary>Mirror edits across the mesh Z plane. See <see cref="SymmetryXEnabled"/>.</summary>
        public bool SymmetryZEnabled
        {
            get => _symmetryZEnabled;
            set
            {
                if (value == _symmetryZEnabled) return;
                _symmetryZEnabled = value;
                if (value) { EnsureSymmetryMap(SymmetryAxis.Z); ReportMirrorFidelity(SymmetryAxis.Z); }
                else ReleaseSymmetryMapIfUnused(SymmetryAxis.Z);
            }
        }
        bool _symmetryXEnabled;
        bool _symmetryYEnabled;
        bool _symmetryZEnabled;
        /// <summary>Per axis: 0 never looked, 1 measured clean, 2 warned. See <see cref="ReportMirrorFidelity"/>.</summary>
        readonly int[] _mirrorFidelityVerdict = new int[3];

        /// <summary>
        /// Say, when symmetry is switched on, that this rig's skinning is not mirror-symmetric, so
        /// a symmetric edit will not render symmetrically. Silent on a healthy rig, on any
        /// legitimately posed one, and on ordinary hand-weighting noise. See
        /// <see cref="MirrorFidelity"/> for the quantity and for why the alarm is a share of the
        /// sampled vertices rather than the single worst one.
        ///
        /// FINDING 5. This used to latch per axis for the whole session, so a rig posed, broken or
        /// repaired afterwards was never looked at again. It now measures on every rising edge of
        /// the toggle and says something only when the verdict for that axis CHANGES — so flicking
        /// symmetry off and on repeats nothing, repairing the rig and toggling says so once, and
        /// the warning itself states that it is a snapshot taken at that moment.
        ///
        /// FINDING E. A report that could NOT be measured — no skinning, no usable pair, a bone
        /// list the renderer has lost — used to fall into the same slot as a clean one, because
        /// <see cref="MirrorFidelity.Report.IsSignificant"/> is false for both. So a session that
        /// had warned once could print the reassuring "now measures mirror-symmetric" line over
        /// zero sampled vertices, on the strength of a measurement that never happened. Silence is
        /// the only honest answer, and the previous verdict stands: nothing was learned, so
        /// nothing changed, and the next readable look still says whatever it finds.
        ///
        /// FAULT B, and what it is NOT. The owner ran the 2.0.22 checklist and reported that they
        /// never saw this line. The hypothesis handed to the fix was that symmetry state persists,
        /// so a session entered with an axis already on gives no rising edge and never measures.
        /// That is not what happens: <see cref="_symmetryXEnabled"/> and its two siblings are
        /// plain instance fields on a per-session object, <see cref="EnterSet"/> builds a new
        /// session every time, and nothing writes symmetry to EditorPrefs or SessionState. Every
        /// session starts with all three axes off, so the first Ctrl+X in a session ALWAYS
        /// measures. The maps are built in <see cref="EnterSet"/> before any toggle can arrive, so
        /// they are never missing at that moment either.
        ///
        /// What actually kept the owner in the dark is three silences, all of them correct as
        /// interruptions and all of them indistinguishable from a feature that never ran:
        ///   - A first look that MEASURES CLEAN prints nothing: verdict 1 with previous 0 skips
        ///     both branches below. Eleven of their fifteen run logs that morning are this.
        ///   - A look that could not be measured prints nothing (finding E, above).
        ///   - The same verdict twice prints nothing (finding 5, above) — so a Console that was
        ///     cleared, filtered, or simply not being watched at the moment it fired loses the
        ///     line for good. Four of those fifteen logs carry the warning in full.
        /// And nothing could ask. That is what <see cref="CheckMirrorFidelity()"/> is for.
        ///
        /// NOTE FOR WHOEVER MAKES SYMMETRY PERSIST. The moment an axis can be on before the first
        /// toggle of a session, the gap the hypothesis described becomes real: restore the flag
        /// through the backing FIELD and this never runs, or through the property and it runs
        /// before the maps exist. Either way, call <see cref="CheckMirrorFidelity()"/> once after
        /// the maps are built. MirrorFidelityTests pins the current answer so the change cannot
        /// be made quietly.
        /// </summary>
        void ReportMirrorFidelity(SymmetryAxis axis)
        {
            int slot = (int)axis;
            if ((uint)slot >= (uint)_mirrorFidelityVerdict.Length) return;

            // FINDING 7. With Side Lock X on, every mirrored write on X is deliberately skipped —
            // DragCache builds no MirrorX list at all — so warning that the X mirror will not
            // render mirrored is an interruption about something the editor is not doing. The
            // verdict is left alone rather than recorded, exactly as an unmeasurable look is, so
            // the next rising edge still measures. Turning Side Lock X back OFF is not a rising
            // edge and does not re-ask; Symmetry ▸ Diagnostics ▸ Check Symmetry is how you ask.
            if (axis == SymmetryAxis.X && SideLockX) return;

            MirrorFidelity.Report report = MirrorFidelity.Measure(this, axis);
            if (!report.Measured) return;

            int verdict = report.IsSignificant ? 2 : 1;
            int previous = _mirrorFidelityVerdict[slot];
            if (verdict == previous) return;
            _mirrorFidelityVerdict[slot] = verdict;

            if (verdict == 2) Debug.LogWarning(MirrorFidelity.Describe(report));
            else if (previous == 2) Debug.Log(MirrorFidelity.DescribeRepaired(report));
        }

        /// <summary>
        /// Measure mirror fidelity because the user asked — Symmetry ▸ Diagnostics ▸ Check Symmetry
        /// asks it per axis (<see cref="CheckSymmetry"/>; Symmetry / Check Mirror Fidelity, its own
        /// item until 2.0.84) — and print the numbers whatever they are.
        ///
        /// WHY THIS IS UNCONDITIONAL WHERE <see cref="ReportMirrorFidelity"/> IS NOT. That one is
        /// an interruption, and an interruption has to earn its place: it stays silent on a
        /// healthy avatar, on a legitimately posed one, on ordinary hand-weighting noise, and on
        /// a verdict it has already given. This one is an answer to a question, and a question
        /// deserves an answer even when the answer is "0.02, nothing to report". Without it the
        /// only evidence the feature exists is a line that may never be printed, which is
        /// precisely what the owner ran into.
        ///
        /// WHICH AXES. The ones that are switched on, because that is the mirror the user is
        /// editing with. If none is on they are not asking about an edit, they are asking what
        /// this mesh is like, and the honest answer is all three — including an axis that pairs
        /// nothing, which says so instead of being skipped.
        ///
        /// The verdict is recorded, not reset, so asking and then toggling does not repeat the
        /// same line; a verdict that CHANGES after this is still announced. A look that could not
        /// measure leaves the previous verdict alone, exactly as the automatic path does.
        ///
        /// Cost: one measurement per axis. Sampling is capped at
        /// <see cref="MirrorFidelity.DefaultSampleLimit"/>, so the loop is flat above 4096 welded
        /// vertices; what scales is reading the renderer's bone weights, about 2.5 MB of managed
        /// garbage on the owner's 78812-vertex Trousers. Single-digit milliseconds per axis. That
        /// is fine for a menu item and would not be fine per repaint, which is why there is no
        /// status-bar readout of this number.
        /// </summary>
        public void CheckMirrorFidelity()
        {
            bool anyAxisOn = _symmetryXEnabled || _symmetryYEnabled || _symmetryZEnabled;
            if (!anyAxisOn || _symmetryXEnabled) CheckMirrorFidelity(SymmetryAxis.X);
            if (!anyAxisOn || _symmetryYEnabled) CheckMirrorFidelity(SymmetryAxis.Y);
            if (!anyAxisOn || _symmetryZEnabled) CheckMirrorFidelity(SymmetryAxis.Z);
        }

        /// <summary>
        /// Measure one axis on request and print it. See <see cref="CheckMirrorFidelity()"/>.
        ///
        /// ASKING IS A USE OF THAT AXIS, so this is one of the three places a map is built on
        /// purpose — and, when the axis is not otherwise in use, one of the places it is given
        /// back. A question that left three maps behind would make the session pay a rebuild per
        /// stroke, for three axes, for having asked once.
        /// </summary>
        public void CheckMirrorFidelity(SymmetryAxis axis)
        {
            EnsureSymmetryMap(axis);
            MirrorFidelity.Report report = MirrorFidelity.Measure(this, axis);

            int slot = (int)axis;
            if (report.Measured && (uint)slot < (uint)_mirrorFidelityVerdict.Length)
                _mirrorFidelityVerdict[slot] = report.IsSignificant ? 2 : 1;

            // FINDING 7, and the contradiction the review of it left behind. With Side Lock X on,
            // Measure returns NotMeasured(MirrorNotApplied) — always, it is the first thing it
            // tests — so DescribeOnDemand prints the side-lock sentence in full: not measured,
            // because nothing is written across this plane, turn Side Lock X off and ask again.
            // A second sentence was appended here saying the opposite, that the number IS a
            // reading of the mesh. Both cannot be true of one line, and the one that is not is
            // this one: with the lock on there is no number in the line to read. Deleted rather
            // than reworded, because DescribeOnDemand already says everything there is to say.
            string line = MirrorFidelity.DescribeOnDemand(report);
            if (report.IsSignificant) Debug.LogWarning(line);
            else Debug.Log(line);

            ReleaseSymmetryMapIfUnused(axis);
        }

        /// <summary>
        /// Whether Gradient Fill and Line Fill fill a point with no exact mirror partner from its mirror
        /// image's place (the spatial fallback, <see cref="GetSpatialPaintSymmetry"/>). Since 2.0.85 it
        /// follows Unpaired Points (<see cref="MirrorMatch"/>): on under Follow Their Mirror Image, off under
        /// Stay Still, so a stroke and a fill never treat an unpaired point differently. Until 2.0.84 it was
        /// a toggle of its own in the Sym ▾ (Spatial Fallback for Gradient and Line Fill, on by default),
        /// which could disagree with Mirror Match and which nobody had a reason to set apart from it.
        /// </summary>
        internal static bool UseSpatialFillFallback => MirrorMatch == MirrorMatch.Spatial;

        SpatialSymmetryMap _spatialPaintSymmetryX;
        SpatialSymmetryMap _spatialPaintSymmetryY;
        SpatialSymmetryMap _spatialPaintSymmetryZ;

        /// <summary>
        /// When true, edits are locked to the selection's side of the X axis. No vertices cross
        /// the center plane and mirror is suppressed.
        ///
        /// THE SECOND REASON TO HAVE THE X MAP, and it holds with symmetry X itself switched OFF:
        /// <c>SymmetryHelper.BuildSideFilters</c> and <c>SculptAxisLock.IsOnBrushSide</c> read
        /// <c>SymmetryX.SideLabels</c> to say which half of the mesh a vertex belongs to. Without
        /// a map those readers fall back to a positional test, which classifies by where a vertex
        /// is rather than by which half it came from — a different tool, quietly substituted. So
        /// switching Side Lock X on puts the X axis in use and builds the X map exactly as Ctrl+X
        /// does, and switching it off gives the map back unless symmetry X is still on.
        /// </summary>
        public bool SideLockX
        {
            get => _sideLockX;
            set
            {
                if (value == _sideLockX) return;
                _sideLockX = value;
                if (value) EnsureSymmetryMap(SymmetryAxis.X);
                else ReleaseSymmetryMapIfUnused(SymmetryAxis.X);
            }
        }
        bool _sideLockX;

        /// <summary>
        /// How a proportional transform with a mirror plane on combines a vertex's parts
        /// (TransformTools/TransformReach). WeightedAverage and SpatialWeightedAverage both pick
        /// the averaged path and, since 2.0.25, do the same thing: the field's mirror is carried
        /// through the symmetry map (MeshEditorSession.CarryMapFor), so there is no spatial pairing of its
        /// own any more. Legacy picks the partitioned path. Kept for serialization; no UI exposes it.
        /// </summary>
        public ProportionalSymmetryMode ProportionalSymmetryMode = ProportionalSymmetryMode.SpatialWeightedAverage;

        // ── Context ──
        public ClippingDetector ClippingDetector { get; private set; } = new ClippingDetector();
        public List<ContextMeshData> ContextMeshes { get; private set; } = new List<ContextMeshData>();

        // ── Sculpt brush ──
        public SculptBrushSettings SculptBrush { get; private set; } = new SculptBrushSettings();

        // ── Source mesh and save target ──
        Mesh _originalMesh;
        /// <summary>
        /// The asset the mesh in view was opened from (its identity: what a save's lineage joins and
        /// what the renderer gets back). Never modified. After a topology operation it no longer has
        /// the session's vertices: payload readers use <see cref="TopologyBase"/>.
        /// </summary>
        public Mesh OriginalMesh => _originalMesh;

        /// <summary>
        /// The mesh in view's topology base (Docs/24, "Two roles of a mesh"): the origin's own data,
        /// as the file had it, in the session's topology. What Reset Bone Weights and every revert of
        /// the skin read. The asset itself until a topology operation.
        /// </summary>
        internal Mesh TopologyBase => EditSet != null ? EditSet.Owners[FocusedOwnerId].SourceMesh : null;

        // Positions the cursor target had right after it was loaded (basis + shape delta,
        // before any user edit). The Erase Changes brush returns vertices to these.
        Vector3[] _cleanPositions;
        internal Vector3[] CleanPositions => _cleanPositions;

        // Saved mesh asset: when set, Exit() points the renderer at it instead of the original.
        Mesh _savedMesh;
        public Mesh SavedMesh => _savedMesh;
        internal void SetSavedMesh(Mesh mesh)
        {
            _savedMesh = mesh;
            EditSet.Owners[FocusedOwnerId].SavedMesh = mesh;
        }

        // ── Tool state ──
        public EditorTool ActiveTool = EditorTool.SculptGrab;
        EditorTool _previousTool = EditorTool.BoxSelect;
        public PivotMode Pivot = PivotMode.Median;
        public TransformOrientation Orientation = TransformOrientation.Global;
        public float SymmetryTolerance;
        public MirrorReference MirrorReference = MirrorReference.Basis;

        // ── Display settings ──
        public bool XRayMode = false;
        public bool ShowAllVertices = false;
        /// <summary>
        /// Group Weights (the toolbar, 2026-11-25; a cycle at the owner's word): the painted group's weights as shaded
        /// faces and dots, as dots only (the less covering look), or off (the mesh's own material while a weight tool stays
        /// chosen). Pressing a weight tool on the mesh while it is off shows the last look again, so nobody paints blind.
        /// Reset at every Tab like X-Ray (page 33, decision 18b), carried through a topology rebuild.
        /// </summary>
        public GroupWeightsView GroupWeightsView = StartingGroupWeightsView;

        /// <summary>The look Group Weights had before it was turned off: a press with a weight tool brings it back.</summary>
        public GroupWeightsView GroupWeightsShownView = StartingGroupWeightsView;

        /// <summary>Faces, or Dots for whoever turned the faces off before 2026-11-25 (View ▸ Weights on Faces ▸ Off).</summary>
        static GroupWeightsView StartingGroupWeightsView
            => Rendering.OverlaySettings.StartsOnWeightDots ? GroupWeightsView.Dots : GroupWeightsView.Faces;

        /// <summary>Set the Group Weights look, remembering the last shown one.</summary>
        public void SetGroupWeightsView(GroupWeightsView view)
        {
            if (view != GroupWeightsView.Off) GroupWeightsShownView = view;
            GroupWeightsView = view;
            MarkOverlayDirty();
        }

        /// <summary>The toolbar button's click: Faces, then Dots, then Off, then Faces.</summary>
        public void CycleGroupWeightsView() => SetGroupWeightsView(GroupWeightsView switch
        {
            GroupWeightsView.Faces => GroupWeightsView.Dots,
            GroupWeightsView.Dots => GroupWeightsView.Off,
            _ => GroupWeightsView.Faces,
        });

        /// <summary>Whether the group weights are drawn now: shown by the tab or tool (<see cref="ShowGroupWeights"/>) and Group Weights not Off.</summary>
        public bool DrawsGroupWeights => ShowGroupWeights && GroupWeightsView != GroupWeightsView.Off;

        /// <summary>Whether the faces are shaded too: <see cref="DrawsGroupWeights"/> with Group Weights on Faces (Dots draws only the dots).</summary>
        public bool DrawsGroupWeightFaces => DrawsGroupWeights && GroupWeightsView == GroupWeightsView.Faces;
        public bool ShowWireframe = true;
        public VertexGPURenderer GPURenderer { get; private set; }

        /// <summary>The overlay drawn from GPU buffers (Docs/23); null where the GPU cannot run it, and the GL wireframe is drawn instead.</summary>
        public OverlayRenderer Overlay { get; private set; }
        public bool HideUnityGizmo = true;
        public bool ShowWeightInfo = false;
        public bool ShowMirrorDebug = false;
        public int MirrorDebugMode = 0;

        /// <summary>
        /// True while a sculpt or transform drag is in progress. The Scene View handler owns
        /// this; the display path reads it so a drag defers the same work in the aggregate
        /// session that it already defers for a single mesh.
        /// </summary>
        internal bool ToolDragActive;

        // Skinned display: show wireframe/vertices at posed positions (BakeMesh).
        public bool UseSkinnedDisplay;
        public bool IsSkinnedMesh => ActiveRenderer is SkinnedMeshRenderer;
        public bool SkinnedDisplayActive => UseSkinnedDisplay && (EditSet != null && EditSet.Owners.Count > 1
            ? EditData != null && EditData.HasDisplayPositions : SkinnedDisplay != null && SkinnedDisplay.HasData);
        internal SkinnedDisplayProvider SkinnedDisplay { get; private set; }

        public const string NewShapesVisibleOnExitPref = "BMeshEditor_NewShapesVisibleOnExit";

        /// <summary>Show shapes created this session at 100 on their renderer after exit.</summary>
        public static bool NewShapesVisibleOnExit
        {
            get => EditorPrefs.GetBool(NewShapesVisibleOnExitPref, true);
            set => EditorPrefs.SetBool(NewShapesVisibleOnExitPref, value);
        }

        /// <summary>
        /// The frame that places split vertex <paramref name="splitIndex"/>'s own mesh — that mesh's
        /// live edit frame, not the aggregate's. What a per-vertex skin frame falls back to when it
        /// is unusable (SkinFrameGuard); the aggregate's frame is another mesh's (finding 43).
        /// </summary>
        internal Matrix4x4 OwnerEditToWorldOfSplit(int splitIndex)
        {
            if (EditSet.Owners.Count > 1 && !InOwnerContext)
            {
                MeshEditOwner owner = EditSet.Owners[EditSet.Data.SplitOwners[splitIndex]];
                return owner.LocalData.LocalToWorld * owner.EditToLocal;
            }
            return EditData.LocalToWorld;
        }

        internal Matrix4x4 ComputeVertexEditToWorld(int splitIndex)
        {
            if (EditSet.Owners.Count > 1) return InOwnerContext ? EditSet.ComputeVertexEditToWorld(splitIndex + EditSet.Data.OwnerSplitOffsets[FocusedOwnerId], UseSkinnedDisplay) * EditSet.Owners[FocusedOwnerId].LocalToEdit : EditSet.ComputeVertexEditToWorld(splitIndex, UseSkinnedDisplay);
            return SkinnedDisplayActive ? SkinnedDisplay.ComputeVertexBoneMatrix(splitIndex) : EditData.LocalToWorld;
        }

        /// <summary>
        /// The session's run log (Logs/Bavi-Geometry/MeshEditor): Enter, saves and their
        /// decisions, exit, plus every "[Mesh Editor]" Console line in between. Never null
        /// while the session is active; a no-op object when run logs are off.
        /// </summary>
        public RunLog Log { get; private set; }

        // ── Events ──
        public event Action OnEnter;
        public event Action OnExit;
        public event Action OnSelectionChanged;
        public event Action OnMeshModified;

        /// <summary>
        /// Raised at the very end of every <see cref="Exit"/>, once <see cref="Instance"/> is null:
        /// the moment whatever outlives the session gives back what it kept for it (page 22,
        /// "Lifecycle"). The Scene view handler gives back its static tools' buffers here, and the
        /// Mesh Editor window lets the session go. Static, unlike <see cref="OnExit"/>, because its
        /// listeners outlive every session. It runs inside Exit rather than on the Scene view's
        /// next event, because that event may never come before the next session: a Scene view
        /// that is hidden, or a switch through <see cref="EnterSet"/>, which calls Exit itself.
        /// </summary>
        internal static event Action Ended;

        // ──────────────────────────────────────────────────
        // Lifecycle
        // ──────────────────────────────────────────────────

        public static MeshEditorSession Enter(
            Renderer activeRenderer,
            List<Renderer> contextRenderers = null,
            EditingMode mode = EditingMode.ModifyBaseMesh,
            int blendShapeIndex = -1,
            string blendShapeName = null)
            => EnterSet(new[] { activeRenderer }, contextRenderers, mode, blendShapeIndex, blendShapeName);

        // One session over the explicitly selected renderer set. The first owner has initial panel focus.
        //
        // ENTRY IS TWO HALVES (Docs/24, "One operation, step by step", step 7): the gather half
        // reads each renderer's mesh and builds the owners from the assets (MeshEditSet.Gather);
        // Start makes a session of a set. Tab runs both. A topology operation builds its set from
        // the session it replaces (MeshEditSet.FromTopology) and runs Start with what it carries,
        // which skips what a re-entry must not redo: resetting the history coordinator, a new run
        // log, new shapes on every mesh, reading polygons from files, loading group files and
        // building bone groups from the skin.
        public static MeshEditorSession EnterSet(
            IReadOnlyList<Renderer> renderers,
            List<Renderer> contextRenderers = null,
            EditingMode mode = EditingMode.ModifyBaseMesh,
            int blendShapeIndex = -1,
            string blendShapeName = null)
        {
            if (renderers == null || renderers.Count == 0) throw new ArgumentException("Select at least one mesh.", nameof(renderers));
            Renderer activeRenderer = renderers[0];
            if (_instance != null)
                Exit();
            BonePairs.ForgetAll();   // pair each avatar again: its bones may have moved since the last session

            Mesh mesh = GetMeshFromRenderer(activeRenderer);
            if (mesh == null)
            {
                Debug.LogError("[Mesh Editor] Could not get mesh from renderer.");
                return null;
            }

            RunLog log = null;
            MeshEditSet set;
            try
            {
                log = RunLog.Begin("MeshEditor", mesh.name, "[Mesh Editor]");
                log.Section("Session");
                log.Setting("renderer", activeRenderer.name);
                log.Setting("sourceMesh", mesh.name);
                log.Setting("verticesSplit", mesh.vertexCount);
                log.Setting("blendShapes", mesh.blendShapeCount);
                log.Setting("mode", mode);
                log.Setting("blendShapeIndex", blendShapeIndex);
                log.Setting("blendShapeName", blendShapeName);

                // Working copy: the renderer shows this while editing; the asset is never touched.
                set = MeshEditSet.Gather(renderers, ComputeMeshToWorldMatrix(activeRenderer, mesh));
            }
            catch
            {
                log?.End(false);
                throw;
            }
            var entry = new SessionEntry
            {
                Log = log,
                Mode = mode,
                BlendShapeIndex = blendShapeIndex,
                BlendShapeName = blendShapeName,
                ContextRenderers = contextRenderers
            };
            return Start(set, entry, null);
        }

        /// <summary>What Tab asked for, beside the set: the run log it began, the edit target, the context meshes.</summary>
        sealed class SessionEntry
        {
            public RunLog Log;
            public EditingMode Mode;
            public int BlendShapeIndex;
            public string BlendShapeName;
            public List<Renderer> ContextRenderers;
        }

        /// <summary>
        /// The second half of entry: make a session of <paramref name="set"/>. With
        /// <paramref name="carry"/> null this is Tab (<paramref name="entry"/> says what for);
        /// otherwise it is the session a topology operation starts, and every semantic structure
        /// comes from the carry (Docs/24, "What is carried"). A failure disposes the set and leaves
        /// no session behind; the caller decides what comes back (a topology operation resumes the
        /// session it suspended).
        /// </summary>
        static MeshEditorSession Start(MeshEditSet set, SessionEntry entry, TopologyCarry carry)
        {
            bool reentry = carry != null;
            var owner = set.Owners[0];
            var session = new MeshEditorSession();
            session.ActiveRenderer = owner.Renderer;
            session.UseSkinnedDisplay = owner.Renderer is SkinnedMeshRenderer;

            try
            {
                session.Log = reentry ? carry.Log : entry.Log;
                session._originalMesh = owner.OriginMesh;
                // The mesh in view's saved version (null at Tab). A re-entry after a partial batch save
                // has one; without it Exit wrote null over it, so the renderer got the origin back and
                // the next save's lineage started from the origin (review of 2026-10-10).
                session._savedMesh = owner.SavedMesh;
                session.EditSet = set;
                foreach (var member in session.EditSet.Owners)
                    if (member.Renderer is SkinnedMeshRenderer) session.UseSkinnedDisplay = true;
                if (reentry) session.UseSkinnedDisplay = carry.Previous.UseSkinnedDisplay;
                session.ActiveMesh = owner.WorkingMesh;
                // A re-entry takes over renderers the session it replaces showed; every shape weight
                // is zero while editing (the overlay and the composite show the shapes).
                if (reentry) session.EditSet.Attach(zeroNativeShapeWeights: true, switching: true);
                else session.EditSet.Attach(zeroNativeShapeWeights: session.EditSet.Owners.Count > 1);
                if (reentry) TopologyStepProbe?.Invoke("attached");

                // Edit buffer over the working mesh. For SkinnedMeshRenderers the vertices are in
                // bind-pose space, so use the bone + bindpose matrix for world transforms.
                session.EditData = session.EditSet.Data;
                session.Selection = new VertexSelection(session.EditData);
                session.Proportional = new ProportionalEdit();
                // Soft Ends, on for a new session (2.0.89); a re-entry takes the last session's (CopySettingsFrom).
                session.Proportional.SoftEnds = session.SculptBrush.SoftEnds = SoftEndsForNewSessions;
                if (!reentry)
                {
                    session.Log.Setting("verticesWelded", session.EditData.Weld.WeldedCount);
                    session.Log.Setting("meshOwners", session.EditSet.Owners.Count);
                    session.Log.Section("Run");
                }

                // The shape document: basis = the source mesh's vertices, channels = its shapes (lazy).
                session.Shapes = owner.Shapes;
                session.ShapeBaseline = owner.Baseline;

                if (reentry)
                {
                    // The positions the replaced session had, gathered (edit space, bit for bit): a
                    // round trip through each mesh's local space would move them by rounding.
                    session.LoadCarriedPositions(carry);
                }
                else
                {
                    // Starting cursor.
                    ShapeCursor cursor = ShapeCursor.Basis;
                    if (entry.Mode == EditingMode.ModifyBlendShape && entry.BlendShapeIndex >= 0)
                    {
                        ShapeId id = session.IdAtMeshIndex(entry.BlendShapeIndex);
                        if (id.IsValid) cursor = ShapeCursor.Channel(id);
                    }
                    session.Shapes.Cursor = cursor;
                    session.LoadCursor(cursor);
                    Array.Copy(session.EditData.Positions, session._cleanPositions, session.EditData.VertexCount);
                    session.NoteCleanWritten();
                }

                // Symmetry maps: NONE. Entry used to build all three right here, which is
                // 150-255 ms of every Tab on the owner's 69,482-vertex Trousers — and in a
                // multi-mesh session three per owner — for two tables a humanoid session never
                // reads. A map is built when its axis is first put in use (Ctrl+X, Side Lock X,
                // or Symmetry ▸ Diagnostics ▸ Check Symmetry) and not before. The lifetime rule is
                // written out beside the three fields.
                //
                // What IS taken here is the position snapshot the staleness check compares
                // against, so that the first map this session builds is checked from a known
                // moment rather than against an empty array.
                session.NoteSymmetryPairingChecked();

                // The mesh-reading timings, in the run log rather than the Console: entering the
                // editor is not a question anyone asked, and manual check 1's guarantee is that a
                // healthy avatar prints nothing at all. See EditableMeshData.BuildSummary. A
                // re-entry logs only the meshes it rebuilt.
                foreach (var member in session.EditSet.Owners)
                    if ((!reentry || carry.Rebuilt[member.Id]) && !string.IsNullOrEmpty(member.LocalData?.BuildSummary))
                        session.Log.Line(member.LocalData.BuildSummary);

                // Context mesh BVH trees (carried as they are by a re-entry: nothing in them changed).
                if (reentry) session.ContextMeshes.AddRange(carry.Previous.ContextMeshes);
                else if (entry.ContextRenderers != null)
                {
                    foreach (var r in entry.ContextRenderers)
                    {
                        if (r == null || session.EditSet.FindOwner(r) != null) continue;
                        var ctx = ContextMeshData.Build(r);
                        if (ctx != null)
                            session.ContextMeshes.Add(ctx);
                    }
                }

                session.CreateDotRenderer();

                // The surface as edges and faces, built once from the entry triangles (Docs/23,
                // rule 2), then the overlay that draws its edges.
                var topologyClock = System.Diagnostics.Stopwatch.StartNew();
                SurfaceTopology topology = session.EditSet.Topology;
                session.Log.Line($"Surface topology: {topology.EdgeCount} edges over {topology.WeldedCount} welded vertices and "
                    + $"{topology.TriangleCount} triangles, {topology.NonManifoldPairCount} welded pairs with more than two triangles, "
                    + $"{topology.DegenerateTriangleCount} degenerate triangles: {topologyClock.Elapsed.TotalMilliseconds:F1} ms");
                // The edge and face selection over that topology, in the remembered select mode,
                // then each mesh's polygons (Docs/25) and the faces built from them. A re-entry
                // carries the polygons (no FBX is read) and the selection.
                session.CreateElementSelection();
                if (reentry) session.UseCarriedPolygons();
                else session.ResolvePolygonsAtEntry();
                session.CreateOverlay();

                if (session.ActiveRenderer is SkinnedMeshRenderer)
                    session.SkinnedDisplay = new SkinnedDisplayProvider();

                if (reentry)
                {
                    session.UseCarriedVertexGroups(carry);
                    session.SyncActiveGroupByName = carry.Previous.SyncActiveGroupByName;
                    session.CarrySettingsFrom(carry.Previous);
                    session.LoadCarriedHidden(carry);
                    session.LoadCarriedSelection(carry);
                }
                else
                {
                    MeshEditorHistoryCoordinator.Reset();
                    session.InitializeVertexGroups();
                    session.SyncActiveGroupByName = SyncActiveGroupByNameDefault;
                    if (session.SyncActiveGroupByName && session.EditSet.Owners.Count > 1)
                        session.SyncActiveGroupsByName(0);
                }
                session.EditData.AfterApplyHook = session.ApplyDisplayCompositeAfterApply;

                // Last: giving every mesh its new shape runs each one in its own view, which
                // reads the clean positions, the vertex groups and the panel state set up above.
                if (!reentry && entry.Mode == EditingMode.NewBlendShape)
                {
                    ShapeCursor cursor = ShapeCursor.Channel(session.CreateEntryShapes(entry.BlendShapeName));
                    session.Shapes.Cursor = cursor;
                    session.LoadCursor(cursor);
                }
                if (reentry && carry.FocusedOwnerId != session.FocusedOwnerId) session.FocusOwner(carry.FocusedOwnerId);
                session.RebuildDisplayComposite();

                _instance = session;
                session.OnEnter?.Invoke();

                SceneView.RepaintAll();
                return session;
            }
            catch
            {
                session.GPURenderer?.Dispose();
                session.Overlay?.Dispose();
                session.SkinnedDisplay?.Dispose();
                session.EditSet?.Dispose();
                session.ClippingDetector.Clear();
                session.ContextMeshes.Clear();
                if (!reentry) session.Log?.End(false);
                if (_instance == session) _instance = null;
                throw;
            }
        }

        /// <summary>The GPU dot renderer, or none where the GPU cannot run it (entry and every resume).</summary>
        void CreateDotRenderer()
        {
            var gpuRenderer = new VertexGPURenderer();
            GPURenderer = gpuRenderer;
            if (gpuRenderer.Initialize())
                GPURenderer = gpuRenderer;
            else
            {
                gpuRenderer.Dispose();
                GPURenderer = null;
            }
        }

        /// <summary>The overlay drawn from GPU buffers (Docs/23), or none, and the wireframe is drawn the old way (entry and every resume).</summary>
        void CreateOverlay()
        {
            var overlay = new OverlayRenderer();
            if (overlay.Initialize()) Overlay = overlay;
            else
            {
                overlay.Dispose();
                Overlay = null;
                Log?.Line("The GPU overlay is not supported here (it needs shader model 4.5); the wireframe is drawn the old way.");
            }
        }

        public static void Exit()
        {
            if (_instance == null) return;

            try
            {
                _instance.OnExit?.Invoke();
            }
            finally
            {
                // The bones Symmetry ▸ Pose moved go back first, while every renderer is still the
                // session's: the Pose items are an editing helper (MeshEditorSession.Pose.cs).
                RestorePoseAtExit();

                // Clear subscribers so nothing fires after the session is gone.
                _instance.OnEnter = null;
                _instance.OnExit = null;
                _instance.OnSelectionChanged = null;
                _instance.OnMeshModified = null;

                // The owner lifecycle restores assignments and original preview values before
                // destroying temporary meshes. Keep the focused facade destination synchronized.
                _instance.EditSet.Owners[_instance.FocusedOwnerId].SavedMesh = _instance._savedMesh;
                _instance.EditSet.NewShapeExitWeight = NewShapesVisibleOnExit ? 100f : 0f;
                // What hiding switched off is drawn again (Docs/30), before the owners give back
                // their renderers by their own rules (a Join's inputs, a new mesh not written).
                HiddenRenderers.RestoreAll();
                _instance.EditSet.Dispose();
                // Every session kept for undo across topology operations goes with it (Docs/24):
                // they are suspended, so no renderer is touched; their in-memory meshes are destroyed.
                MeshEditorTopologyStack.DisposeAll();

                _instance.GPURenderer?.Dispose();
                _instance.Overlay?.Dispose();
                _instance.Overlay = null;
                _instance.Elements = null;
                _instance._gesture = null;
                _instance.SkinnedDisplay?.Dispose();
                _instance.ClippingDetector.Clear();
                _instance.ContextMeshes.Clear();
                _instance.ClearHistory();
                // A weight stroke still live at exit ends here, and its buffers go: anything that
                // kept the old session finds no reach to paint from.
                _instance.WeightBrushReach.Drop();
                MeshEditorHistoryCoordinator.Reset();

                UnityEditor.Tools.hidden = false;

                if (_instance.Log != null)
                {
                    _instance.Log.Metric("savedMesh", _instance._savedMesh != null ? _instance._savedMesh.name : "none");
                    _instance.Log.End(true);
                }

                _instance = null;
                EditSessionLock.Release();
                RaiseEnded();

                SceneView.RepaintAll();
            }
        }

        /// <summary>
        /// <see cref="Ended"/>, one listener at a time: a listener that throws is reported, and
        /// the others still let the session go. The session itself has already ended.
        /// </summary>
        static void RaiseEnded()
        {
            Action ended = Ended;
            if (ended == null) return;
            foreach (Action listener in ended.GetInvocationList())
            {
                try { listener(); }
                catch (Exception e)
                {
                    Debug.LogError("[Mesh Editor] Letting go of the ended session failed in "
                        + listener.Method.DeclaringType?.Name + "." + listener.Method.Name
                        + "; the session itself has ended.\n" + e);
                }
            }
        }

        // ──────────────────────────────────────────────────
        // SkinnedMeshRenderer weight bookkeeping
        // ──────────────────────────────────────────────────

        /// <summary>
        /// The cursor shape's delta is baked into the edit buffer, so its SMR weight must be
        /// zero or it would show twice. Other weights are left alone for layered preview.
        /// </summary>
        void ConfigureSmrWeightsForEdit()
        {
            if (!(ActiveRenderer is SkinnedMeshRenderer smr) || ActiveMesh == null)
                return;

            int index = ActiveBlendShapeIndex;
            if (index >= 0 && index < ActiveMesh.blendShapeCount)
                smr.SetBlendShapeWeight(index, 0f);
        }

        // ──────────────────────────────────────────────────
        // Transforms
        // ──────────────────────────────────────────────────

        /// <summary>
        /// Mesh-to-world matrix. For SkinnedMeshRenderers the mesh vertices are in bind-pose
        /// space, so the correct transform is rootBone.localToWorld × bindposes[rootBone].
        /// Plain MeshRenderers use their own transform.
        /// </summary>
        public Matrix4x4 ComputeMeshToWorldMatrix()
            => EditSet != null && EditSet.Owners.Count > 1 && !InOwnerContext ? EditSet.EditToWorld : ComputeMeshToWorldMatrix(ActiveRenderer, ActiveMesh);

        internal static Matrix4x4 ComputeMeshToWorldMatrix(Renderer renderer, Mesh mesh)
        {
            if (renderer == null || mesh == null)
                return Matrix4x4.identity;

            if (renderer is SkinnedMeshRenderer smr)
            {
                var bones = smr.bones;
                var bindposes = mesh.bindposes;
                int usable = bones != null && bindposes != null
                    ? Mathf.Min(bones.Length, bindposes.Length) : 0;

                int rootIdx = -1;
                if (smr.rootBone != null)
                    for (int i = 0; i < usable; i++)
                        if (bones[i] == smr.rootBone) { rootIdx = i; break; }

                // Finding 27, Docs/20-editing-a-posed-mesh.md. Falling through to
                // renderer.transform here put the WHOLE session — every brush radius, every
                // falloff distance, every drag conversion — in a frame the skinning never uses.
                // Any bone's own skin frame is in the space the skin is actually in, so prefer
                // one. This is a structural condition, not a threshold, so saying it cannot
                // false-positive; it is said once per renderer, not once per frame.
                if (rootIdx < 0)
                {
                    for (int i = 0; i < usable; i++)
                        if (bones[i] != null) { rootIdx = i; break; }
                    if (rootIdx >= 0) ReportMissingRootBone(smr, bones[rootIdx]);
                }

                if (rootIdx >= 0)
                    return bones[rootIdx].localToWorldMatrix * bindposes[rootIdx];
            }
            return renderer.transform.localToWorldMatrix;
        }

        /// <summary>
        /// <see cref="ComputeMeshToWorldMatrix(Renderer, Mesh)"/> from arrays a display pass has
        /// already read (<see cref="RendererReads"/>; S3, SpeedPaths.CachedRendererArrays): the same
        /// steps on the same contents, so the same matrix, without reading the bones and the bind
        /// poses again. Reads the bind poses itself when <paramref name="reads"/> holds another mesh's.
        /// </summary>
        internal static Matrix4x4 ComputeMeshToWorldMatrix(Renderer renderer, Mesh mesh, RendererReads reads)
        {
            if (reads == null) return ComputeMeshToWorldMatrix(renderer, mesh);
            if (renderer == null || mesh == null)
                return Matrix4x4.identity;

            if (renderer is SkinnedMeshRenderer smr)
            {
                Transform[] bones = reads.Bones;
                List<Matrix4x4> read = reads.BindposesFor(mesh);
                Matrix4x4[] own = read == null ? mesh.bindposes : null;
                int bindposeCount = read != null ? read.Count : own != null ? own.Length : 0;
                int usable = bones != null && (read != null || own != null)
                    ? Mathf.Min(bones.Length, bindposeCount) : 0;

                int rootIdx = -1;
                if (smr.rootBone != null)
                    for (int i = 0; i < usable; i++)
                        if (bones[i] == smr.rootBone) { rootIdx = i; break; }

                // Finding 27: the same fallback, and the same once-per-renderer line, as above.
                if (rootIdx < 0)
                {
                    for (int i = 0; i < usable; i++)
                        if (bones[i] != null) { rootIdx = i; break; }
                    if (rootIdx >= 0) ReportMissingRootBone(smr, bones[rootIdx]);
                }

                if (rootIdx >= 0)
                    return bones[rootIdx].localToWorldMatrix * (read != null ? read[rootIdx] : own[rootIdx]);
            }
            return renderer.transform.localToWorldMatrix;
        }

        static readonly HashSet<int> _missingRootBoneReported = new HashSet<int>();

        static void ReportMissingRootBone(SkinnedMeshRenderer smr, Transform standIn)
        {
            if (!_missingRootBoneReported.Add(smr.GetInstanceID())) return;
            string why = smr.rootBone == null ? "has no root bone" : "has a root bone that is not in its bone list";
            Debug.Log($"[Mesh Editor] \"{smr.name}\" {why}, so the session's frame comes from bone "
                + $"\"{standIn.name}\" instead of the object's transform. The skinning never uses the "
                + "object's transform, so radii and drags measured against it would be in the wrong space.");
        }

        // ──────────────────────────────────────────────────
        // Tools
        // ──────────────────────────────────────────────────

        public void SetActiveTool(EditorTool tool)
        {
            if (tool != ActiveTool)
            {
                _previousTool = ActiveTool;
                ActiveTool = tool;
            }
        }

        public void SwapToPreviousTool()
        {
            SetActiveTool(_previousTool);
        }

        internal bool IsSpatialPaintFallbackTool(EditorTool tool)
        {
            return tool == EditorTool.WeightGradientFill
                || tool == EditorTool.WeightLineFill;
        }

        internal bool ShouldUseSpatialPaintFallback(SymmetryAxis axis)
        {
            if (!UseSpatialFillFallback || EditData == null || !IsSpatialPaintFallbackTool(ActiveTool))
                return false;

            return axis switch
            {
                SymmetryAxis.X => !SideLockX && SymmetryXEnabled && SymmetryX != null && SymmetryX.IsBuilt && SymmetryX.UnmatchedCount > 0,
                SymmetryAxis.Y => SymmetryYEnabled && SymmetryY != null && SymmetryY.IsBuilt && SymmetryY.UnmatchedCount > 0,
                SymmetryAxis.Z => SymmetryZEnabled && SymmetryZ != null && SymmetryZ.IsBuilt && SymmetryZ.UnmatchedCount > 0,
                _ => false
            };
        }

        internal SpatialSymmetryMap GetSpatialPaintSymmetry(SymmetryAxis axis)
        {
            // Keeps the exact map current first, because the fallback test below reads its
            // UnmatchedCount. It never builds one: an axis with no map is an axis that is
            // switched off, and ShouldUseSpatialPaintFallback answers false for it.
            KeepSymmetryMapsOnTheGeometry();
            if (!ShouldUseSpatialPaintFallback(axis))
                return null;

            switch (axis)
            {
                case SymmetryAxis.X:
                    return _spatialPaintSymmetryX ??= SpatialSymmetryMap.Build(EditData, axis, strictBijection: true);
                case SymmetryAxis.Y:
                    return _spatialPaintSymmetryY ??= SpatialSymmetryMap.Build(EditData, axis, strictBijection: true);
                case SymmetryAxis.Z:
                    return _spatialPaintSymmetryZ ??= SpatialSymmetryMap.Build(EditData, axis, strictBijection: true);
                default:
                    return null;
            }
        }

        /// <summary>
        /// Rebuild the mirror maps that are IN USE now, and drop everything derived from them.
        /// The fallback whenever this file cannot decide whether the pairing is still the pairing.
        /// It was also the <c>Symmetry / Rebuild Map</c> menu item until 2.0.85; the item went because
        /// the maps rebuild on their own (2.0.23), and Check Symmetry (<see cref="CheckSymmetry"/>) now
        /// pairs again first and prints what each map pairs. It is silent: every rebuild writes its
        /// summary to the run log (<see cref="RebuildSymmetryAxis"/>), and the one that is asked for is
        /// answered by Check Symmetry's own lines.
        ///
        /// IT REBUILDS WHAT EXISTS, which under the lifetime rule is exactly the set of axes
        /// something is reading. Rebuilding an axis that is switched off would be building a
        /// table nothing will look at — the cost this release exists to remove — and it would
        /// also leave that table behind to be kept current for the rest of the session.
        /// </summary>
        /// <remarks>
        /// It reaches the per-owner maps as well. Finding 18: <c>panel.X/Y/Z</c> are built with
        /// <c>??=</c> in <c>UseOwnerContext</c> and nothing ever cleared them, so the one escape
        /// hatch the product offered told a multi-mesh user the problem was fixed while their
        /// per-mesh pairing was untouched.
        /// </remarks>
        public void InvalidateSymmetryMaps()
        {
            if (EditData == null)
                return;

            for (int k = 0; k < 3; k++)
            {
                var axis = (SymmetryAxis)k;
                if (SymmetryMapOf(k) == null && !SymmetryAxisInUse(axis))
                {
                    _symmetryAxisStale[k] = false;
                    continue;
                }
                _symmetryAxisStale[k] = true;
                RebuildSymmetryAxis(axis);
            }
            DropMapsDerivedFromTheSymmetryPairing();
            NoteSymmetryPairingChecked();
            MarkOverlayDirty();
        }

        // ──────────────────────────────────────────────────
        // Keeping the maps on the geometry
        // ──────────────────────────────────────────────────

        // The welded positions the maps in use were last checked against. One copy for all three
        // axes: they are always looked at together, and at 12 bytes a welded vertex a second copy
        // would cost more than it saves (830 KB on the owner's 69,482-vertex Trousers).
        Vector3[] _symmetryCheckedPositions;
        int _symmetryCheckedCommitVersion = -1;
        readonly bool[] _symmetryAxisStale = new bool[3];

        // The buffer the snapshot above was taken from, its welded array, and the moved-vertex log
        // started with it (Docs/34, S3). The check after an edit walks that log instead of every
        // vertex only while all three are still the ones it started with; see
        // TryCheckPairingFromMovedVertices.
        EditableMeshData _symmetryCheckedData;
        Vector3[] _symmetryCheckedArray;
        int _symmetryCheckedLogGeneration = -1;

        /// <summary>
        /// How many axis maps this session has built since <see cref="EnterSet"/> — first builds
        /// and rebuilds alike, since entry no longer makes any. The cost guarantee in the tests is
        /// pinned on this, so it is a count of real <see cref="SymmetryMap.Build"/> calls and
        /// nothing else.
        /// </summary>
        internal int SymmetryMapRebuilds { get; private set; }

        /// <summary>True while at least one map in use is known not to describe the geometry.</summary>
        internal bool SymmetryMapsStale
            => (_symmetryAxisStale[0] && _symmetryX != null)
            || (_symmetryAxisStale[1] && _symmetryY != null)
            || (_symmetryAxisStale[2] && _symmetryZ != null);

        /// <summary>The map field for an axis index, without the property's upkeep. 0 = X.</summary>
        SymmetryMap SymmetryMapOf(int k) => k == 0 ? _symmetryX : k == 1 ? _symmetryY : k == 2 ? _symmetryZ : null;

        /// <summary>
        /// Is this axis in use? THE LIFETIME RULE IN ONE PLACE: an axis is in use while its
        /// mirror is switched on, and X is also in use while <see cref="SideLockX"/> is, because
        /// the side filter reads <c>SymmetryX.SideLabels</c> with symmetry itself off. Anything
        /// that starts reading a map for some third reason belongs in here, not in a guard at the
        /// reader.
        ///
        /// Asking for a mirror-fidelity number is deliberately NOT in this list: it is a question
        /// rather than a state, so it builds the map it needs and hands it back —
        /// <see cref="CheckMirrorFidelity(SymmetryAxis)"/>.
        /// </summary>
        internal bool SymmetryAxisInUse(SymmetryAxis axis)
        {
            switch (axis)
            {
                case SymmetryAxis.X: return _symmetryXEnabled || _sideLockX;
                case SymmetryAxis.Y: return _symmetryYEnabled;
                case SymmetryAxis.Z: return _symmetryZEnabled;
                default: return false;
            }
        }

        /// <summary>
        /// Record that the maps in use now describe the current welded positions. Called at
        /// entry, where there are none — the snapshot has to start somewhere — and after every
        /// walk of the buffer that took a verdict on them.
        /// </summary>
        void NoteSymmetryPairingChecked()
        {
            if (EditData == null) return;
            Vector3[] welded = EditData.WeldedPositions;
            if (_symmetryCheckedPositions == null || _symmetryCheckedPositions.Length != welded.Length)
                _symmetryCheckedPositions = new Vector3[welded.Length];
            Array.Copy(welded, _symmetryCheckedPositions, welded.Length);
            _symmetryCheckedCommitVersion = EditData.CommittedVersion;
            StartMovedVertexLogForTheCheck();
        }

        /// <summary>
        /// The snapshot now equals the buffer, so the moved-vertex log starts empty from here, and
        /// the session remembers which buffer, array and log generation it started (Docs/34, S3).
        /// </summary>
        void StartMovedVertexLogForTheCheck()
        {
            _symmetryCheckedData = EditData;
            _symmetryCheckedArray = EditData.WeldedPositions;
            _symmetryCheckedLogGeneration = EditData.StartMovedVertexLog().Generation;
        }

        /// <summary>
        /// THE PAIRING CHECK FROM THE MOVED VERTICES (Docs/34, S3,
        /// <see cref="SpeedPaths.StalenessFromMovedVertices"/>). The same verdict as
        /// <see cref="SymmetryAxesWhosePairingBroke"/> followed by <see cref="NoteSymmetryPairingChecked"/>,
        /// with the same snapshot left behind, by walking only the vertices the tools marked since
        /// the last check. False, having done nothing, when it cannot prove that: then the caller
        /// runs the old full walk.
        ///
        /// WHY THE VERDICT IS THE SAME. The old walk asks each vertex whose position differs from
        /// the snapshot (exact compare) whether it breaks a testable axis, and ORs the answers; it
        /// skips an axis once that axis has broken. So its verdict is "the testable axes that some
        /// changed vertex breaks", which does not depend on the order the vertices are visited in,
        /// nor on visiting vertices that did not change (they fail the exact compare). This walk
        /// visits a set that holds every changed vertex (the log is complete), asks each the same
        /// questions with the same tolerances, and so gets the same bits. The snapshot: the old
        /// path copies all N; a vertex nothing wrote since the last check already holds its bits
        /// in the snapshot, so copying every logged vertex, changed or not, leaves the same array
        /// bit for bit (a -0 over a +0 is equal yet new bits: LogRule_AMarkedWriteOfMinusZero).
        ///
        /// WHEN IT DECLINES. Switched off; the log incomplete (something wrote without marking:
        /// undo, redo, a shape command, a topology operation, the mesh views; see MovedVertexLog);
        /// the buffer, its array or the log's generation not the ones the snapshot was taken with;
        /// the snapshot missing or of another length (the old walk then answers "every axis").
        /// </summary>
        bool TryCheckPairingFromMovedVertices(out int broke)
        {
            broke = 0;
            if (!SpeedPaths.StalenessFromMovedVertices) return false;
            EditableMeshData data = EditData;
            MovedVertexLog log = data.MovedVertices;
            Vector3[] now = data.WeldedPositions;
            Vector3[] then = _symmetryCheckedPositions;
            if (log == null || !log.Complete || log.Generation != _symmetryCheckedLogGeneration
                || !ReferenceEquals(data, _symmetryCheckedData) || !ReferenceEquals(now, _symmetryCheckedArray)
                || now == null || then == null || then.Length != now.Length)
                return false;

            // Which axes are worth asking about: exactly as SymmetryAxesWhosePairingBroke.
            int testable = 0;
            for (int k = 0; k < 3; k++)
            {
                if (_symmetryAxisStale[k]) continue;
                SymmetryMap map = k == 0 ? _symmetryX : k == 1 ? _symmetryY : _symmetryZ;
                if (map != null && map.IsBuilt) testable |= 1 << k;
            }

            float avgEdge = data.AverageEdgeLength > 0f ? data.AverageEdgeLength : 0.001f;
            float tol = avgEdge * 0.5f;
            float tolSq = tol * tol;
            float centerTol = Mathf.Max(avgEdge * 0.25f, tol * 0.5f, 1e-5f);

            int[] moved = log.Vertices;
            int count = log.Count;
            for (int i = 0; i < count; i++)
            {
                int w = moved[i];
                // The snapshot's copy, for this vertex, made whether or not it changed, as the old
                // full copy does: a -0 written over a +0 passes the exact compare (-0 == +0) but
                // changes the bits, and the snapshot must hold the bits the full copy would.
                Vector3 was = then[w];
                then[w] = now[w];
                if (now[w].Equals(was)) continue;
                if (testable == 0) continue;   // every axis decided: the rest is the copy

                for (int k = 0; k < 3; k++)
                {
                    int bit = 1 << k;
                    if ((testable & bit) == 0) continue;
                    SymmetryMap map = k == 0 ? _symmetryX : k == 1 ? _symmetryY : _symmetryZ;

                    int partner = map.GetMirror(w);
                    if (partner < 0) continue;   // no claim (see SymmetryAxesWhosePairingBroke)

                    if (partner == w)
                    {
                        if (Mathf.Abs(now[w][k]) > centerTol) { broke |= bit; testable &= ~bit; }
                        continue;
                    }
                    if ((uint)partner >= (uint)now.Length) { broke |= bit; testable &= ~bit; continue; }

                    Vector3 reflected = now[w];
                    reflected[k] = -reflected[k];
                    if ((now[partner] - reflected).sqrMagnitude > tolSq) { broke |= bit; testable &= ~bit; }
                }
            }

            _symmetryCheckedCommitVersion = data.CommittedVersion;
            MeshEditorCounters.PairingChecksFromMoved++;
            MeshEditorCounters.PairingCheckVertices += count;
            StartMovedVertexLogForTheCheck();
            return true;
        }

        /// <summary>
        /// Make the map for one axis exist, and be current. THE ONLY WAY A MAP IS EVER CREATED,
        /// and there are exactly four callers: the three axis toggles, <see cref="SideLockX"/>,
        /// <see cref="CheckMirrorFidelity(SymmetryAxis)"/> (through
        /// <c>MirrorFidelity.MapFor</c>), and the Vertex Groups mirror commands, which are the
        /// four places something genuinely needs a pairing. A reader that merely touches
        /// <see cref="SymmetryX"/> gets null instead, which is what keeps this from spreading.
        ///
        /// WHAT IT COSTS, WHERE IT LANDS. One <see cref="SymmetryMap.Build"/>: about 33 ms on a
        /// 69,695-vertex fixture, measured, where the same build cost 65.1 ms before 2.0.23 made
        /// it fast. It lands on the keypress that put the axis in use, where a user is expecting
        /// something to happen, rather than being spread over Tab (which paid for three) or over
        /// a repaint (which must never pay for any).
        ///
        /// INSIDE A LIVE STROKE this is still safe, and deliberately not deferred. A stroke's
        /// mirrored writes are fixed at mouse-down — <c>DragCache</c> builds its MirrorX/Y/Z
        /// lists there and <c>ApplyMove</c> reads a map only when the matching list is non-empty,
        /// and the sculpt brushes latch <c>symEnabled</c> in <c>ComputeAffectedVertices</c> — so
        /// an axis that was off at mouse-down contributes nothing to the stroke in progress and a
        /// map created now cannot re-index anything a half-built cache is holding. What must
        /// never happen mid-stroke is REPLACING a map a live cache was built against, and that is
        /// still forbidden; see <see cref="KeepSymmetryMapsOnTheGeometry"/>.
        /// </summary>
        internal SymmetryMap EnsureSymmetryMap(SymmetryAxis axis)
        {
            int k = (int)axis;
            if (EditData == null || (uint)k >= 3u) return null;

            // Inside an owner context the three fields hold that owner's panel maps over that
            // owner's local buffer, and the same rule applies to them: built when the axis is in
            // use, not before. See UseOwnerContext.
            if (InOwnerContext) return EnsureOwnerSymmetryMap(k);

            // Any breakage the maps already in use have suffered is recorded FIRST, so that
            // adding a map cannot move the snapshot out from under a verdict nobody has taken yet.
            KeepSymmetryMapsOnTheGeometry();

            if (SymmetryMapOf(k) == null)
            {
                _symmetryAxisStale[k] = true;   // no map at all is the extreme of out of date
                RebuildSymmetryAxis(axis);
                MarkOverlayDirty();
            }
            return SymmetryMapOf(k);
        }

        /// <summary>
        /// Give an axis's map back when the last thing using it has gone away, with everything
        /// derived from it. The other half of the lifetime rule, and the half that makes the
        /// first half true: a map left behind by a switched-off axis is a map every repaint path
        /// that passes all three as arguments would go on keeping current, which is the cost
        /// this release removes.
        ///
        /// Re-enabling the axis pays for one build, on that keypress. That is the price of the
        /// rule and it is the honest one: the alternative is keeping a pairing current for an
        /// axis nobody is mirroring with.
        /// </summary>
        void ReleaseSymmetryMapIfUnused(SymmetryAxis axis)
        {
            int k = (int)axis;
            if ((uint)k >= 3u || SymmetryAxisInUse(axis)) return;
            if (SymmetryMapOf(k) == null) return;

            SetSymmetryMap(k, null);
            _symmetryAxisStale[k] = false;      // no map makes no claim, so there is none to doubt
            DropMapsDerivedFromAxisPairing(k);
            MarkOverlayDirty();
        }

        /// <summary>
        /// Lend a symmetry map to a one-shot command, then take it back.
        ///
        /// A menu command that mirrors weights needs the X pairing for the length of one click,
        /// and wanting it for that click does not put the axis in use. Building it with
        /// <see cref="EnsureSymmetryMap"/> and walking away leaves a map nothing reads, which
        /// <see cref="KeepSymmetryMapsOnTheGeometry"/> then keeps current after every committed
        /// edit for the rest of the session — a rebuild per stroke, bought by one click.
        /// <see cref="CheckMirrorFidelity"/> borrows the same way, for the same reason.
        ///
        /// The release is in a finally: a command that throws must not leave the map behind.
        /// </summary>
        internal void BorrowSymmetryMap(SymmetryAxis axis, Action<SymmetryMap> use)
        {
            if (use == null) return;
            try { use(EnsureSymmetryMap(axis)); }
            finally { ReleaseSymmetryMapIfUnused(axis); }
        }

        void SetSymmetryMap(int k, SymmetryMap map)
        {
            if (k == 0) _symmetryX = map;
            else if (k == 1) _symmetryY = map;
            else if (k == 2) _symmetryZ = map;
        }

        /// <summary>
        /// FINDING 4, the fix. A symmetry map is a frozen index-to-index table: <c>GetMirror</c>
        /// is a dictionary lookup and never looks at a position again. Until now the only thing
        /// that rebuilt one was the user picking <c>Symmetry / Rebuild Map</c> by hand, so every
        /// edit that moved a vertex — a rotate, a sculpt stroke, an undo, a change of edit target,
        /// a shape command — left the pairing describing geometry that no longer existed. A
        /// mirrored edit then wrote an arithmetically perfect delta into the vertex that USED to
        /// be the partner. The owner hit it by rotating a selection 90 degrees and reported the
        /// symmetry "mapping as if it was in the prior position".
        ///
        /// Three things have to be true at once, and this method is where they meet.
        ///
        /// 1. NEVER INSIDE A LIVE STROKE. <see cref="SymmetryMap.Build"/> is about 33 ms an axis on a
        ///    70k-vertex fixture, the mirror appliers in <c>DragCache</c> read these maps on every
        ///    mouse-move, and a rebuild changes the pairing a half-built drag cache is holding.
        ///    THE GUARD THAT HOLDS EVERYWHERE IS <see cref="ToolDragActive"/>, which the Scene
        ///    view handler raises on the mouse press itself and clears on mouse-up. It is the one
        ///    that covers the sculpt brushes, and nothing else does: they end every mouse-move
        ///    with the full <c>ApplyToMesh</c> (GrabBrushTool.cs:483 and its siblings), so
        ///    <see cref="EditableMeshData.CommittedVersion"/> moves dozens of times inside one
        ///    sculpt stroke and a map would look stale on each of them.
        ///
        ///    The stamp is a SECOND guard and covers a narrower case: the transform gizmos, whose
        ///    per-frame write is <c>ApplyToMeshPartial</c>, which deliberately does not move
        ///    CommittedVersion — so a gizmo drag is safe even in the frames before the handler
        ///    has raised the flag. An earlier version of this comment called both halves
        ///    structural, which is false for the brushes and would have made someone confident
        ///    deleting the flag. Keying this on <c>MeshVersion</c> instead would rebuild a map
        ///    per frame for the length of every drag — the obvious patch, and a fatal one.
        ///
        /// 2. NOTHING WHEN NOTHING MOVED. One integer compare. A session that enters and sits
        ///    there costs exactly what it cost before this existed.
        ///
        /// 3. NOTHING WHEN THE PAIRING SURVIVED THE EDIT. This is what makes the common case
        ///    free. The map states a testable invariant — for every pair, the partner is the
        ///    vertex's reflection to within the same tolerance Build used — so
        ///    <see cref="SymmetryAxesWhosePairingBroke"/> re-tests it over the vertices that
        ///    actually moved. Measured (S3, release code): the full walk is 0.30 ms on 80k and 0.78
        ///    ms on the owner's 218k outfit; since S3 the check walks only the vertices the tools
        ///    marked when it can prove they are all that moved (TryCheckPairingFromMovedVertices),
        ///    0.024 and 0.042 ms after a Grab; one rebuild is about 10 ms on 80k (34 before S3's
        ///    threaded first pass). A MIRRORED
        ///    edit moves both halves of every pair together and leaves the residual where it was,
        ///    so it rebuilds nothing at all; and a stroke on an UNMATCHED vertex — the asymmetric
        ///    detail, which is 1.5% of the owner's Trousers and most of what a sculptor is
        ///    actually working on — rebuilds nothing either, because the map never promised
        ///    anything about it. A one-sided drag or a side-locked one on a PAIRED vertex breaks
        ///    the residual and pays for one rebuild, once, after the stroke.
        ///
        /// 4. NOTHING FOR AN AXIS THAT DID NOT BREAK. The verdict is per axis, because the
        ///    invariant is: a vertex that is no longer where the X map says has not thereby moved
        ///    out from under the Y map. Only the axes named by the verdict are marked, and only
        ///    the families derived from those axes are dropped.
        ///
        /// 5. NOTHING AT ALL FOR AN AXIS WITH NO MAP, which since the lifetime rule is every axis
        ///    that is switched off. This method keeps maps; it never makes one. That is what
        ///    closes the hole two reviews kept finding: the narrowing used to hold only while
        ///    every reader tested its axis flag before touching the property, and the two mirror
        ///    overlays did not. Now the property answers null for them and there is nothing to
        ///    rebuild. Creating a map is <see cref="EnsureSymmetryMap"/>, which has four callers.
        ///
        /// KNOWN CONSEQUENCE, and it is a behaviour change worth saying out loud. A rebuild
        /// re-derives <c>SideLabels</c> too, which <c>SymmetryHelper.IsOnOriginalSide</c> uses
        /// precisely because they were frozen. After a rebuild a vertex pushed across the centre
        /// plane is on its new side, and a vertex pulled away from its mirror by more than the
        /// tolerance is unmatched rather than paired to where it used to belong. That is what the
        /// map means — a pair it would not make today is not a pair — but it means a one-sided
        /// sculpt now loses the mirror partner for the vertices it moved, where before the stale
        /// table kept offering one. Docs/10-verification.md section 10 has the manual check.
        /// </summary>
        /// <param name="beforeAction">
        /// True only from <see cref="EnsureSymmetryMapsBeforeAction"/>, which <see cref="RecordUndo"/>
        /// calls before an action's first write. It lets the look through the drag flag, because at
        /// that instant the stroke has not touched a vertex and no drag cache exists yet — so it is
        /// the last safe moment to rebuild, and the one that guarantees a stroke begins on a
        /// pairing that matches the mesh.
        /// </param>
        void KeepSymmetryMapsOnTheGeometry(bool beforeAction = false)
        {
            if (EditData == null) return;
            // Inside an owner context the three fields hold that owner's panel maps over that
            // owner's local buffer, and the stamp here describes the aggregate. Those maps are
            // handled where their own buffer is refilled; see UseOwnerContext.
            if (InOwnerContext) return;
            // Nothing is in use, so there is nothing to keep current and nothing to walk the
            // buffer for. This is the whole of a session that has not pressed Ctrl+X.
            if (_symmetryX == null && _symmetryY == null && _symmetryZ == null) return;
            if (ToolDragActive && !beforeAction) return;

            if (EditData.CommittedVersion != _symmetryCheckedCommitVersion)
            {
                // The moved vertices only when the log proves they are all that changed (S3);
                // otherwise the full walk and the full copy, as before.
                if (!TryCheckPairingFromMovedVertices(out int broke))
                {
                    broke = SymmetryAxesWhosePairingBroke();
                    NoteSymmetryPairingChecked();
                    MeshEditorCounters.PairingChecksFull++;
                    MeshEditorCounters.PairingCheckVertices += EditData.WeldedPositions != null ? EditData.WeldedPositions.Length : 0;
                }
                for (int i = 0; i < 3; i++)
                {
                    if ((broke & (1 << i)) == 0) continue;
                    _symmetryAxisStale[i] = true;
                    DropMapsDerivedFromAxisPairing(i);
                }
            }

            // Every map that exists is a map something is using, so they are all brought up to
            // date together — one stall instead of one per reader, and no axis left behind for a
            // later reader to discover. This is also what a stroke gets at its first write: the
            // old version of this asked about ONE axis and returned early when that axis was
            // sound, so with two axes on and only the other one broken, the whole stroke ran on a
            // map already known to be wrong.
            bool rebuilt = false;
            for (int k = 0; k < 3; k++)
            {
                if (!_symmetryAxisStale[k] || SymmetryMapOf(k) == null) continue;
                RebuildSymmetryAxis((SymmetryAxis)k);
                rebuilt = true;
            }
            if (rebuilt) MarkOverlayDirty();
        }

        /// <summary>
        /// Called from <see cref="RecordUndo"/>, which every tool calls before its first write.
        /// A stroke cannot rebuild a map halfway through, so this is where the guarantee that it
        /// STARTED on a current one is made — for EVERY axis it might read, not for one of them.
        /// Costs one integer compare in a session with no map, which is a session with no axis in
        /// use, because then nothing mirrors and nothing reads a pairing.
        /// </summary>
        /// <remarks>
        /// FINDING 7 and the hole the review of it left. <see cref="SideLockX"/> counts as a
        /// reader even though it is not a symmetry axis, because <c>SymmetryHelper.BuildSideFilters</c>
        /// reads <c>SymmetryX.SideLabels</c> with symmetry itself switched off; under the lifetime
        /// rule it simply makes X one of the axes in use, so there is no separate test for it here
        /// any more. What the old version got wrong is subtler: it picked the first enabled axis,
        /// asked about that one, and returned early when it was sound. Two axes on and an edit
        /// that broke only the other one — a mirrored X drag that lifts a centre vertex off the Y
        /// plane, say — and the stroke began on a map already known to be stale and could not get
        /// a better one while it ran.
        ///
        /// The second half of the guarantee is that every axis in use HAS a map by now. It always
        /// will, because the toggle that put it in use built it; this closes the case of a future
        /// path that puts an axis in use without going through <see cref="EnsureSymmetryMap"/>,
        /// and it is free when nothing is missing.
        /// </remarks>
        void EnsureSymmetryMapsBeforeAction()
        {
            // An action begins: from here, a commit counts as marked only if this action marked
            // what it wrote (MovedVertexLog). Both buffers, because inside a mesh view EditData is
            // that mesh's copy and the aggregate is the one the pairing check reads.
            EditData?.MovedVertices?.ActionStarted();
            EditSet?.Data?.MovedVertices?.ActionStarted();
            if (EditData == null || InOwnerContext) return;

            for (int k = 0; k < 3; k++)
            {
                var axis = (SymmetryAxis)k;
                if (SymmetryAxisInUse(axis) && SymmetryMapOf(k) == null) EnsureSymmetryMap(axis);
            }
            KeepSymmetryMapsOnTheGeometry(beforeAction: true);
        }

        void RebuildSymmetryAxis(SymmetryAxis axis)
        {
            int k = (int)axis;
            if ((uint)k >= 3u || !_symmetryAxisStale[k] || EditData == null) return;
            _symmetryAxisStale[k] = false;
            SymmetryMapRebuilds++;
            // No tolerance argument, exactly as every other Build call site in the package: the
            // auto value is the only one that has ever been used, and SymmetryAxesWhosePairingBroke
            // re-derives that same value so both sides of the test mean the same thing. Wiring
            // SymmetryTolerance through is finding 1 on page 19 and belongs to whoever takes that on.
            SymmetryMap built;
            switch (axis)
            {
                case SymmetryAxis.X: built = _symmetryX = SymmetryMap.Build(EditData, SymmetryAxis.X); break;
                case SymmetryAxis.Y: built = _symmetryY = SymmetryMap.Build(EditData, SymmetryAxis.Y); break;
                case SymmetryAxis.Z: built = _symmetryZ = SymmetryMap.Build(EditData, SymmetryAxis.Z); break;
                default: return;
            }
            NoteSymmetryBuildInTheRunLog(built);
        }

        /// <summary>
        /// Where a rebuild says what it built. The run log file, never the Console.
        ///
        /// FINDING 3. <c>SymmetryMap.Build</c> used to print its own line unconditionally, which
        /// was fair while the only two things that built a map were entering the editor and the
        /// user picking <c>Symmetry / Rebuild Map</c>. Rebuilds are automatic now, so that line
        /// would land in the Console several times a stroke and break the one guarantee manual
        /// check 1 makes — that a healthy avatar produces no lines at all. The numbers are still
        /// worth having (the owner's 1048-unmatched reading came out of a log), so they go to
        /// <c>Logs/Bavi-Geometry/MeshEditor/</c> with the rest of the session's record.
        /// </summary>
        void NoteSymmetryBuildInTheRunLog(SymmetryMap built)
        {
            if (built == null || Log == null || !Log.IsWriting) return;
            Log.Line(built.BuildSummary);
        }

        /// <summary>
        /// Everything whose contents are a function of the welded positions and that nothing else
        /// invalidates: both spatial families, and the per-owner panel maps of finding 18. All
        /// three axes, for <see cref="InvalidateSymmetryMaps"/>.
        /// </summary>
        void DropMapsDerivedFromTheSymmetryPairing()
        {
            for (int k = 0; k < 3; k++)
                DropMapsDerivedFromAxisPairing(k);
        }

        /// <summary>
        /// The same, for one axis. Every family here is stored per axis, so an edit that broke
        /// the X pairing has no business rebuilding the Y and Z spatial maps — and on the owner's
        /// Trousers the Z spatial map costs a full build to produce zero pairs.
        /// </summary>
        void DropMapsDerivedFromAxisPairing(int k)
        {
            switch (k)
            {
                case 0: _spatialPaintSymmetryX = null; break;
                case 1: _spatialPaintSymmetryY = null; break;
                case 2: _spatialPaintSymmetryZ = null; break;
                default: return;
            }
            foreach (var panel in _ownerPanels.Values)
            {
                if (k == 0) panel.X = null;
                else if (k == 1) panel.Y = null;
                else panel.Z = null;
            }
        }

        /// <summary>
        /// Which axis maps have stopped describing the mesh, as a bit per axis (1 = X, 2 = Y,
        /// 4 = Z). Zero means every map still means what it says and nothing has to be rebuilt.
        ///
        /// THE INVARIANT, stated exactly, because everything here follows from it. A built map
        /// says three things and no more:
        ///   - for each PAIR (v, m) it records, m sits at v's reflection across the plane, to
        ///     within the tolerance Build accepted;
        ///   - for each CENTRE vertex, which maps to itself, the vertex sits on the plane, to
        ///     within the centre half-width;
        ///   - nothing whatever about a vertex it left UNMATCHED.
        /// So the test walks the vertices that moved since the last look and re-asks the first
        /// two questions. That is the entire promise, and re-asking it is two orders of magnitude
        /// cheaper than finding the answer out by rebuilding. This walk finds "moved" by an exact
        /// compare of every vertex with the snapshot (the old path of S3, and the fallback);
        /// <see cref="TryCheckPairingFromMovedVertices"/> asks the same questions of the marked
        /// vertices only, when the moved-vertex log proves nothing else changed.
        /// </summary>
        /// <remarks>
        /// WHAT THIS DELIBERATELY DOES NOT CATCH, and why that is the right trade. An unmatched
        /// vertex that a move has brought INTO range of a partner stays unmatched until something
        /// else rebuilds the map — the menu item, or the next edit that genuinely breaks a pair.
        /// Noticing it would mean a spatial search for every moved vertex with no partner, which
        /// is most of the cost of the rebuild it is trying to avoid.
        ///
        /// The earlier version of this method treated a missing partner as an immediate broken
        /// verdict for exactly that reason, and that is what made the cost argument false on a
        /// real mesh. The owner's Trousers carries 1048 unmatched vertices of 69482 on X before
        /// anyone touches it, and an unmatched vertex is precisely the kind that sits on an
        /// asymmetric detail a sculptor works on — so the first stroke on that detail forced a
        /// full rebuild, and in practice the check said "broken" after most strokes. A map that
        /// is slightly CONSERVATIVE — offering fewer pairs than a fresh build would, never a pair
        /// that is not a reflection — is a fair price. A map that stalls the editor for a quarter
        /// of a second after most strokes is not, and it is worse than the stale map of finding 4
        /// that it replaced.
        ///
        /// THE VERDICT IS PER AXIS. A vertex pulled one-sidedly breaks the X pairing; that says
        /// nothing about whether it is still where the Y map claims. Marking all three cost three
        /// rebuilds for one broken axis, and on the owner's mesh the Z map pairs nothing at all
        /// and still costs a full 33 ms to produce.
        ///
        /// The tolerances are re-derived here exactly as Build derives them (SymmetryMap.cs:80-82)
        /// from <c>AverageEdgeLength</c>, which is measured once at entry and never recomputed.
        /// That is deliberate on both sides: the tolerance describes the mesh's density, not the
        /// current deformation, and the test and the build have to mean the same thing by it.
        ///
        /// An axis already known to be stale is skipped rather than tested. Testing it would
        /// report "broken" for as long as it stayed unrebuilt, on every single edit.
        /// </remarks>
        int SymmetryAxesWhosePairingBroke()
        {
            Vector3[] now = EditData.WeldedPositions;
            Vector3[] then = _symmetryCheckedPositions;

            // The buffer itself was replaced or resized: no index here means what it used to, so
            // nothing can be salvaged by inspection.
            if (now == null || then == null || then.Length != now.Length) return 0b111;

            // Which axes are worth asking about at all. An axis already stale is skipped; so is
            // one with no built map, because there is no claim to falsify.
            int testable = 0;
            for (int k = 0; k < 3; k++)
            {
                if (_symmetryAxisStale[k]) continue;
                SymmetryMap map = k == 0 ? _symmetryX : k == 1 ? _symmetryY : _symmetryZ;
                if (map != null && map.IsBuilt) testable |= 1 << k;
            }
            if (testable == 0) return 0;

            float avgEdge = EditData.AverageEdgeLength > 0f ? EditData.AverageEdgeLength : 0.001f;
            float tol = avgEdge * 0.5f;
            float tolSq = tol * tol;
            float centerTol = Mathf.Max(avgEdge * 0.25f, tol * 0.5f, 1e-5f);

            int broke = 0;
            for (int w = 0; w < now.Length; w++)
            {
                // Exact compare, the same test SyncOwnerContext uses: a vertex that was written
                // with the value it already had has not moved, and Vector3's == would call a
                // sub-epsilon nudge no movement at all.
                if (now[w].Equals(then[w])) continue;

                for (int k = 0; k < 3; k++)
                {
                    int bit = 1 << k;
                    if ((testable & bit) == 0) continue;
                    SymmetryMap map = k == 0 ? _symmetryX : k == 1 ? _symmetryY : _symmetryZ;

                    int partner = map.GetMirror(w);

                    // No partner: the PAIRING makes no claim about this vertex, so moving it cannot
                    // falsify one. See the remarks above for what this costs and why it is worth
                    // it — this line is finding 1. The map's carry does link an unpaired vertex
                    // to a nearby counterpart (Carry, 2.0.25), and moving it can break that link;
                    // MirrorCarry checks each such link at a stroke's press instead of rebuilding
                    // the map here, which would make every asymmetric stroke pay for a build.
                    if (partner < 0) continue;

                    if (partner == w)
                    {
                        // A centre vertex maps to itself, which IS a claim: that it sits on the
                        // plane. It stops being one when it leaves the band, and then it needs a
                        // partner on the other side.
                        if (Mathf.Abs(now[w][k]) > centerTol) { broke |= bit; testable &= ~bit; }
                        continue;
                    }
                    if ((uint)partner >= (uint)now.Length) { broke |= bit; testable &= ~bit; continue; }

                    Vector3 reflected = now[w];
                    reflected[k] = -reflected[k];
                    if ((now[partner] - reflected).sqrMagnitude > tolSq) { broke |= bit; testable &= ~bit; }
                }

                // Every axis that could still be falsified has been. Nothing later in the buffer
                // can change the answer, so stop walking it.
                if (testable == 0) break;
            }
            return broke;
        }

        // ──────────────────────────────────────────────────
        // Symmetry helpers
        // ──────────────────────────────────────────────────

        // There is deliberately no "apply this world delta to a vertex and its mirror" helper
        // here. The one that used to sit at this spot — ApplyWithSymmetry, callerless since
        // before the refactor (Docs/19 finding 15) — handed the partner
        // SymmetryMap.MirrorDelta(worldDelta): a WORLD vector with a BIND-SPACE component
        // negated. That is finding 31's trap in one line, and it is wrong the moment the avatar
        // is turned in the scene, at the bind pose, on a healthy rig.
        //
        // The rule that replaced it lives where the mirrored writes actually happen, in
        // TransformTools/DragCache.cs: a mirrored write is the bind-space mirror of the DRIVEN
        // vertex's delta, d_v = A^-1 D then d_v' = R d_v. A new caller wanting mirrored edits
        // belongs there, not in a helper that takes a world delta and has no frame to convert it
        // with. Docs/20-editing-a-posed-mesh.md, Option B step 1.

        /// <summary>Mirror a selection across active symmetry axes.</summary>
        public void MirrorSelection()
        {
            var toAdd = new List<int>();
            foreach (int w in Selection.Selected)
            {
                if (SymmetryXEnabled) { int m = SymmetryX.GetMirror(w); if (m >= 0) toAdd.Add(m); }
                if (SymmetryYEnabled) { int m = SymmetryY.GetMirror(w); if (m >= 0) toAdd.Add(m); }
                if (SymmetryZEnabled) { int m = SymmetryZ.GetMirror(w); if (m >= 0) toAdd.Add(m); }
            }
            foreach (int w in toAdd)
                Selection.Select(w);
        }

        /// <summary>Mirror vertices of the current selection that are not themselves selected (for highlighting).</summary>
        public HashSet<int> GetSymmetryMirrorVertices()
        {
            // The partners a drag of the selection would write: on the planes it mirrors (Side
            // Lock X turns X off, IsMirrorAxisActive) and under each partner's own mask, the rule
            // TransformTools/TransformReach applies. A selected vertex the mask holds still
            // still drives its partner, so only the partner's mask counts.
            var mirrors = new HashSet<int>();
            bool x = IsMirrorAxisActive(0), y = IsMirrorAxisActive(1), z = IsMirrorAxisActive(2);
            if (!x && !y && !z) return mirrors;
            float[] mask = GetToolMaskWeights();
            foreach (int w in Selection.Selected)
            {
                if (x) AddDrawnPartner(SymmetryX.GetMirror(w), w, mask, mirrors);
                if (y) AddDrawnPartner(SymmetryY.GetMirror(w), w, mask, mirrors);
                if (z) AddDrawnPartner(SymmetryZ.GetMirror(w), w, mask, mirrors);
            }
            return mirrors;
        }

        void AddDrawnPartner(int partner, int w, float[] mask, HashSet<int> into)
        {
            if (partner < 0 || partner == w || Selection.IsSelected(partner)) return;
            if (mask != null && (uint)partner < (uint)mask.Length && mask[partner] < 1e-6f) return;
            into.Add(partner);
        }

        // ──────────────────────────────────────────────────
        // Helpers
        // ──────────────────────────────────────────────────

        static Mesh GetMeshFromRenderer(Renderer renderer)
        {
            if (renderer is SkinnedMeshRenderer smr)
            {
                // sharedMesh (bind pose), never BakeMesh: baked vertices are posed and would be
                // double-deformed when set back as sharedMesh.
                return smr.sharedMesh;
            }
            if (renderer is MeshRenderer)
            {
                var mf = renderer.GetComponent<MeshFilter>();
                return mf != null ? mf.sharedMesh : null;
            }
            return null;
        }

        static void SetMeshOnRenderer(Renderer renderer, Mesh mesh)
        {
            if (renderer is SkinnedMeshRenderer smr)
                smr.sharedMesh = mesh;
            else if (renderer is MeshRenderer)
            {
                var mf = renderer.GetComponent<MeshFilter>();
                if (mf != null) mf.sharedMesh = mesh;
            }
        }
    }

    public enum EditorTool
    {
        BoxSelect,
        CircleSelect,
        Move,
        Rotate,
        Scale,
        SculptGrab,
        SculptElasticGrab,
        SculptSmooth,
        SculptErase,
        SculptBlendshapeErase,
        WeightPaintDraw,
        WeightPaintSmooth,
        WeightPaintAverage,
        WeightPaintSmoothAll,
        WeightPaintRestore,
        WeightGradientFill,
        WeightLineFill,
        WeightFloodFill
    }

    public enum PivotMode
    {
        Active,
        Median
    }

    public enum TransformOrientation
    {
        Global,
        Local,
        Normal
    }

    /// <summary>
    /// What the cursor is on, as the toolbars see it. Derived from the shape document's
    /// cursor: basis, a draft (new, uncommitted shape), or an existing shape.
    /// </summary>
    public enum EditingMode
    {
        ModifyBaseMesh,
        NewBlendShape,
        ModifyBlendShape
    }

    /// <summary>
    /// Which vertex layout the mirror and split commands pair vertices on: the basis (the
    /// symmetric rest pose, default) or the currently visible, possibly deformed, layout.
    /// </summary>
    public enum MirrorReference
    {
        Basis,
        Active
    }
}
