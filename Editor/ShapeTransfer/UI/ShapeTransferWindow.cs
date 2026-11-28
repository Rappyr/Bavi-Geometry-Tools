using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// THE ADVANCED SHAPE TRANSFER WINDOW (2.0.90: cards, like Simple Shape Transfer and the Mesh Editor; 2.0.95:
    /// the shared settings look of Docs/37, the same pieces as Weight Transfer and the component).
    ///
    /// | Card | Holds | Open at first |
    /// |---|---|---|
    /// | Meshes | Source renderer (⋮), target root (⋮), the target meshes (ticks), the mask, Active shapes (2.1.0, ActiveShapesBox) | yes |
    /// | Shapes | The source's shapes (ticks; a held one says "held"), with a search; Replace existing shapes | yes |
    /// | (Settings heading) | | |
    /// | Matching | Method, its box (anchor, visibility filtering), weight-aware matching; Positions in a box that folds | yes |
    /// | Smoothing | Boxes: spatial smoothing, smooth far from the source, limits, correct penetration | no |
    /// | (Result heading) | | |
    /// | Output | Skip empty shapes, normals, save folder | yes |
    /// | Viewer | The body and the ticked targets with one body blendshape: each target's clipping in its own colour, or a displacement heatmap (2.0.107, ShapeTransferWindow.Viewer.cs). At 820 px and wider it stands at the right of the cards | no |
    /// | Last run | What was written and what failed; Revert | after a run |
    ///
    /// A bar pinned at the foot says what is missing, or what will be written, beside Transfer. A card's header
    /// holds its title and, for a list, a count; never a summary of its settings (the owner, 2.0.95). The
    /// settings fields carry the component's field names and are drawn by <see cref="ShapeTransferSettingsDrawer"/>,
    /// the same code as the component.
    /// </summary>
    public partial class ShapeTransferWindow : EditorWindow
    {
        const string Prefs = "BaviShapeTransfer_";
        // One line, or two at the smallest widths (the status above the buttons; 2.1.0, set at the start of each OnGUI).
        float BottomBarHeight = BaviGui.OneLineRunBarHeight;

        // ── Meshes. Not serialized: they are written directly, so the window's SerializedObject never writes them back. ──
        private SkinnedMeshRenderer _sourceRenderer;
        private GameObject _targetRoot;
        private List<TargetInfo> _discoveredTargets = new List<TargetInfo>();
        private string[] _shapeNames = System.Array.Empty<string>();
        private readonly HashSet<string> _tickedShapes = new HashSet<string>();
        // Transfer Inverted (2026-11-21, the owner): ticked shapes whose inverted shape is written instead (⋮ of a Shapes row).
        private readonly HashSet<string> _invertedShapes = new HashSet<string>();

        /// <summary>Whether an inverted shape's weight comes from Active Shapes (else it is measured at 100).</summary>
        bool InvertedFromActive(string name)
        {
            ActiveNow(out List<BlendShapeActivation> source, out _);
            foreach (BlendShapeActivation h in source) if (h.Name == name && h.Weight > 0f) return true;
            return false;
        }

        /// <summary>The suffix of an inverted shape's name: <c>Foot_heel</c> writes <c>Foot_heel_inverted</c>.</summary>
        internal const string InvertedSuffix = "_inverted";

        /// <summary>Asked for in its ⋮ (Transfer Inverted): ticked and inverted, on at 100 when not active.</summary>
        bool IsInvertedExplicit(string name) => !string.IsNullOrEmpty(name) && _invertedShapes.Contains(name) && _tickedShapes.Contains(name);

        /// <summary>
        /// Written inverted (<c>name + "_inverted"</c>): asked for in its ⋮, or ticked and on while measuring above 0 (the
        /// owner, 2026-11-21: "whenever a mesh doesn't have said shape but it is active on the base mesh we generate a inverted
        /// shape when it's ticked"), onto each mesh without a shape of its name. Not a shrink key.
        /// </summary>
        bool IsInverted(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (IsInvertedExplicit(name)) return true;
            if (!_tickedShapes.Contains(name)) return false;
            if (IsShrinkKey(name)) return false;
            ActiveNow(out List<BlendShapeActivation> source, out _);
            foreach (BlendShapeActivation h in source) if (h.Name == name && h.Weight > 0f) return true;
            return false;
        }

        /// <summary>
        /// An inverted row's tooltip (the owner asked for a note): why the result is inverted, what it writes, and which meshes
        /// keep their own shape.
        /// </summary>
        internal static string InvertedTip(string name, float weight, bool fromActiveShapes) =>
            (fromActiveShapes ? $"{name} is on in Active Shapes at {weight:0.##}, so the body keeps it while measuring. "
                : $"{name} is not on in Active Shapes, so it is on at 100 while measuring. ") +
            $"Meshes without a {name} get {name}_inverted, which at 100 takes them back to the body with {name} at 0. A mesh with its own {name} keeps it.";

        /// <summary>An unticked active row's tooltip: it is on while measuring, and what ticking it does.</summary>
        internal static string ActiveTip(string name, float weight) =>
            $"On in Active Shapes at {weight:0.##}: the body is measured with it, and it is not written. Tick it to write {name}_inverted onto the meshes without a {name}.";

        /// <summary>The weight an inverted shape is on at while measuring: its Active Shapes weight, else 100 (as the run).</summary>
        float InvertedWeight(string name)
        {
            ActiveNow(out List<BlendShapeActivation> source, out _);
            foreach (BlendShapeActivation h in source) if (h.Name == name && h.Weight > 0f) return h.Weight;
            return 100f;
        }

        /// <summary>The shape an inverted shape's name stands for (<c>Foot_heel_inverted</c> → <c>Foot_heel</c>), or null.</summary>
        string InvertedOrigin(string written)
        {
            if (string.IsNullOrEmpty(written) || !written.EndsWith(InvertedSuffix)) return null;
            string origin = written.Substring(0, written.Length - InvertedSuffix.Length);
            return IsInverted(origin) ? origin : null;
        }

        /// <summary>The inverted shapes a request takes (null: none).</summary>
        List<string> InvertedForRequest()
        {
            var names = new List<string>();
            foreach (string name in _shapeNames) if (IsInvertedExplicit(name)) names.Add(name);   // the active ones: the run's own
            return names.Count > 0 ? names : null;
        }
        // How many ticked targets already have each shape name; null until asked again.
        private Dictionary<string, int> _shapesOnTargets;

        // ── Settings: the component's field names (see ShapeTransferComponent), edited through _so ──
        [SerializeField] TransferMethod transferMethod = TransferMethod.SurfaceProjection;
        [SerializeField] VertexTransformMode vertexTransformMode = VertexTransformMode.BindPose;   // 2.1.0, as a new group
        // 2.1.0: Active shapes, as a group's heldShapes (the source) and targetActiveShapes (the targets, one row per mesh);
        // the Meshes card's box, ActiveShapesBox (Docs/43).
        [SerializeField] HeldShape[] heldShapes = new HeldShape[0];
        [SerializeField] TargetActiveShape[] targetActiveShapes = new TargetActiveShape[0];
        // 2.1.0, eleventh round: Active shapes from the scene (the default), or the two lists above.
        [SerializeField] bool activeFromScene = true;
        // 2026-11-24: Auto's Shrink keys ▸ Name and Shape (the group's shrinkByName, shrinkByShape).
        [SerializeField] bool shrinkByName = true;
        [SerializeField] bool shrinkByShape = true;
        readonly ActiveShapesBox _activeBox = new ActiveShapesBox(Prefs + "ActiveListLimit");

        // The rows a run measures with, once per GUI pass (the Shapes card asks per row); outside a pass, read each time.
        int _guiPass, _activePass = -1;
        bool _inGui;
        List<BlendShapeActivation> _activeSource;
        List<TargetShapeActivation> _activeTargets;

        /// <summary>
        /// The rows a run measures with (2.1.0, eleventh round, <see cref="ActiveShapes.Effective"/>): from the scene or the
        /// lists, and the source's rows on the ticked targets by name.
        /// </summary>
        void ActiveNow(out List<BlendShapeActivation> source, out List<TargetShapeActivation> targets)
        {
            if (_inGui && _activePass == _guiPass && _activeSource != null)
            {
                source = _activeSource;
                targets = _activeTargets;
                return;
            }
            var renderers = new List<SkinnedMeshRenderer>();
            foreach (TargetInfo t in EnabledTargets()) renderers.Add(t.Renderer);
            var listedSource = new List<BlendShapeActivation>();
            foreach (HeldShape h in heldShapes ?? new HeldShape[0]) if (h != null && !string.IsNullOrEmpty(h.name)) listedSource.Add(new BlendShapeActivation(h.name, h.weight));
            var listedTargets = new List<TargetShapeActivation>();
            foreach (TargetActiveShape t in targetActiveShapes ?? new TargetActiveShape[0])
                if (t != null && t.renderer != null && !string.IsNullOrEmpty(t.name)) listedTargets.Add(new TargetShapeActivation(t.renderer, t.name, t.weight));
            ActiveShapes.Effective(_sourceRenderer, renderers, listedSource, listedTargets, activeFromScene, out source, out targets, shrinkByShape, shrinkByName);
            if (!_inGui) return;
            _activePass = _guiPass;
            _activeSource = source;
            _activeTargets = targets;
        }

        /// <summary>The targets' active shapes as a request takes them (null: none).</summary>
        List<TargetShapeActivation> TargetsForRequest()
        {
            ActiveNow(out _, out List<TargetShapeActivation> targets);
            return targets.Count > 0 ? new List<TargetShapeActivation>(targets) : null;
        }

        /// <summary>The names this window writes: the ticked shapes not active on the source and not shrink keys, and each inverted shape's written name.</summary>
        HashSet<string> TransferredNames()
        {
            var names = new HashSet<string>();
            foreach (string name in _shapeNames)
                if (IsInverted(name)) names.Add(name + InvertedSuffix);
                else if (_tickedShapes.Contains(name) && !IsHeld(name)) names.Add(name);
            return names;
        }

        static TargetActiveShape[] CopyTargetActive(TargetActiveShape[] from)
        {
            if (from == null) return new TargetActiveShape[0];
            var copy = new List<TargetActiveShape>();
            foreach (TargetActiveShape t in from) if (t != null) copy.Add(new TargetActiveShape(t.renderer, t.name, t.weight));
            return copy.ToArray();
        }

        /// <summary>
        /// The source's active shapes as the transfer measures them: less shrink keys (a review: the viewer applied a saved
        /// shrink row the run drops). Null: none.
        /// </summary>
        List<BlendShapeActivation> HeldForViewer() =>
            _sourceRenderer != null ? ActiveShapes.Source(_sourceRenderer.sharedMesh, HeldForRequest(), byName: DropShrinkByName) : null;

        /// <summary>The held shapes as a request takes them (null: none).</summary>
        List<BlendShapeActivation> HeldForRequest()
        {
            ActiveNow(out List<BlendShapeActivation> source, out _);
            return source.Count > 0 ? new List<BlendShapeActivation>(source) : null;
        }

        /// <summary>
        /// A shrink key of the source: by its name, or in Auto with Find shrink keys by shape on, by what it does. Never on while
        /// measuring; transferred when ticked (2026-11-24, the owner: "a valid use case for stockings").
        /// </summary>
        internal bool IsShrinkKey(string name) =>
            _sourceRenderer != null && ShrinkShapes.Is(_sourceRenderer.sharedMesh, name, !activeFromScene || shrinkByName,
                activeFromScene && shrinkByShape);

        /// <summary>Shrink keys by name are left out while measuring: always in Manual, with Shrink keys ▸ Name in Auto.</summary>
        bool DropShrinkByName => !activeFromScene || shrinkByName;

        /// <summary>A shrink key row's tooltip: what it is, and what ticking it does.</summary>
        internal const string ShrinkKeyTip =
            "A shrink key: it pulls the body in under clothing, so it stays at 0 while measuring. Tick it to transfer it, " +
            "for clothing that should hide along with the body (stockings, say).";

        /// <summary>
        /// Whether <paramref name="name"/> is not transferred: active on the source (at any weight). The bar, the stamp and the
        /// viewer skip it. A shrink key is transferred when ticked (2026-11-24; it was skipped before).
        /// </summary>
        bool IsHeld(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (IsInverted(name)) return true;   // on while measuring; its inverted shape is counted on its own
            ActiveNow(out List<BlendShapeActivation> source, out _);
            foreach (BlendShapeActivation h in source) if (h.Name == name) return true;
            return false;
        }

        /// <summary>
        /// The note a shape's row carries before any other: "inverted · on at N", "active" (not transferred), "shrink key"
        /// (transferred when ticked), or null.
        /// </summary>
        string BlockedNote(string name)
        {
            if (IsInverted(name) && !IsShrinkKey(name)) return $"inverted · on at {InvertedWeight(name):0.##}";
            if (IsActiveOnSource(name)) return "active";
            return IsShrinkKey(name) ? "shrink key" : null;
        }

        /// <summary>The held shapes in a key: a change makes the viewer's body and a generation out of date.</summary>
        string HeldKey() => SourceHeldKey() + TargetActiveKey();

        /// <summary>The source's active shapes in a key: a change moves the viewer's body (and nothing else of it).</summary>
        string SourceHeldKey()
        {
            ActiveNow(out List<BlendShapeActivation> source, out _);
            var b = new System.Text.StringBuilder();
            foreach (BlendShapeActivation h in source) b.Append(h.Name).Append('=').Append(h.Weight.ToString("R")).Append(';');
            return b.ToString();
        }

        bool IsActiveOnSource(string name)
        {
            ActiveNow(out List<BlendShapeActivation> source, out _);
            foreach (BlendShapeActivation h in source) if (h.Name == name) return true;
            return false;
        }

        /// <summary>The targets' active shapes in a key (each viewer mesh keys its own rows).</summary>
        string TargetActiveKey()
        {
            var b = new System.Text.StringBuilder();
            // 2.1.0: the targets' active shapes measure the targets: a change makes a generation out of date too.
            ActiveNow(out _, out List<TargetShapeActivation> targets);
            foreach (TargetShapeActivation t in targets)
                b.Append('#').Append(t.Renderer != null ? t.Renderer.GetInstanceID() : 0).Append(':').Append(t.Name).Append('=').Append(t.Weight.ToString("R")).Append(';');
            return b.ToString();
        }
        [SerializeField] bool visibilityFiltering = true;
        [SerializeField] float anchorDistance = 0f;
        [SerializeField] float anchorAutoMultiplier = 2f;
        [SerializeField] bool weightAwareMatching = false;
        [SerializeField] float weightMatchThreshold = 0.6f;
        [SerializeField] float weightMatchForeignPenalty = 6f;
        [SerializeField] string weightMatchPenalizedBones = "breast";
        [SerializeField] int nNeighbors = 30;
        [SerializeField] double tCoef = 1.0;
        [SerializeField] bool weldVertices = true;
        [SerializeField] float weldDistance = 1e-5f;
        [SerializeField] bool outfitAsOneMesh = true;
        [SerializeField] bool stripEmptyShapes = true;
        [SerializeField] float emptyThreshold = 0.0001f;
        [SerializeField] float sourceClampFactor = 0f;
        [SerializeField] int smoothIterations = 0;
        [SerializeField] float smoothStrength = 0.5f;
        [SerializeField] bool distanceSmoothEnabled = true;
        [SerializeField] float distanceSmoothRadius = 0.01f;
        [SerializeField] float distanceSmoothFalloff = 0.5f;
        [SerializeField] int distanceSmoothIterations = 2;
        [SerializeField] float distanceSmoothStart = 0f;
        [SerializeField] bool legsSpread = false;
        [SerializeField] float legSpreadDegrees = 10f;
        [SerializeField] float distanceAttenuationRadius = 0f;
        [SerializeField] float distanceAttenuationFalloff = 0.5f;
        [SerializeField] int centerSmoothAxis = 0;
        [SerializeField] float centerSmoothFalloff = 0.01f;
        [SerializeField] bool recalculateNormals = false;
        [SerializeField] bool correctPenetration = true;
        [SerializeField] float penetrationClearance = 0.003f;
        [SerializeField] PenetrationMode penetrationMode = PenetrationMode.Smart;
        [SerializeField] bool overrideExistingBlendshapes = false;
        [SerializeField] string outputFolder = "";
        [SerializeField] string maskName = "";
        [SerializeField] bool maskInvert = false;
        [SerializeField] bool maskSkipMissing = false;
        // 2.1.0, glove-finger build: a mask writes where it is painted now (it kept the painted vertices before). A window
        // saved with a mask chosen has its Invert flipped once, so it writes what it wrote (as the component's version 4).
        [SerializeField] bool _maskMeaningChecked;

        SerializedObject _so;
        SerializedObject So => _so != null && _so.targetObject != null ? _so : _so = new SerializedObject(this);
        SerializedProperty Find(string name) => So.FindProperty(name);

        // ── Lists ──
        TransferTargetList _targetList;
        FixedList _shapeList, _boneList, _resultList;
        List<TransferMaskCatalog.MaskEntry> _maskCatalog = new List<TransferMaskCatalog.MaskEntry>();

        // ── Revert, results ──
        // One row per renderer: what the last run wrote on it and the mesh it showed before (Revert Last Run goes back there).
        private List<MeshAssetMapping> _assetMappings = new List<MeshAssetMapping>();
        readonly List<string> _lastFailures = new List<string>();
        string _notice;
        BaviGui.StatusKind _noticeKind;

        Vector2 _scroll;

        /// <summary>The "?" and the first-open card: the tool's guide (2.0.103, <see cref="ToolGuides"/>).</summary>
        static HelpCard.Content Help => ToolGuides.AdvancedShapeTransfer;

        internal const string Title = "Advanced Shape Transfer";

        [MenuItem(BaviMenu.AdvancedShapeTransfer, priority = BaviMenu.AdvancedShapeTransferPriority)]
        public static void ShowWindow() => ShowDocked();

        /// <summary>
        /// Shows the window; a new one docks as a tab beside an open Weight Transfer (2.0.97, the owner's choice of
        /// two windows docked together).
        /// </summary>
        static ShapeTransferWindow ShowDocked()
        {
            bool isNew = !HasOpenInstances<ShapeTransferWindow>();
            var window = GetWindow<ShapeTransferWindow>(Title, true, TransferWindows.DockBeside(typeof(ShapeTransferWindow)));
            window.minSize = new Vector2(400, 420);   // raised in OnGUI to what the bar's four buttons need (2.1.0: SmallestWidth reads GUI styles)
            // 2.1.0, eleventh round (the owner: the viewer "made to be wider by default"): a new window that floats opens wide
            // enough for the viewer beside the cards. A docked one keeps its dock's width.
            if (isNew && !window.docked && window.position.width < DefaultWidth)
                window.position = new Rect(window.position.x, window.position.y, DefaultWidth, Mathf.Max(window.position.height, 760f));
            return window;
        }

        /// <summary>A new floating window's width: the viewer beside the cards (<c>WideLayoutWidth</c> and room to spare).</summary>
        const float DefaultWidth = 1120f;

        /// <summary>Shows the window on this source and avatar (each kept as it is when null): Weight Transfer's Meshes ⋮.</summary>
        internal static void OpenWith(SkinnedMeshRenderer source, GameObject root)
        {
            ShapeTransferWindow window = ShowDocked();
            if (source != null && source != window._sourceRenderer) window.SetSource(source);
            if (root != null && root != window._targetRoot) window.SetRoot(root);
        }

        [InitializeOnLoadMethod]
        static void RegisterWindow() => TransferWindows.Register(typeof(ShapeTransferWindow), Title, OpenWith);

        string NextGuideStep() =>
            Blocker() != null ? "Pick Source renderer (body), Target root (outfit), and shapes to copy."
            : _generated == null || !IsCurrent(_generated) ? "Click Generate at the bottom to preview safely (no files written yet)."
            : "Check the Viewer (no color spots = clean), then click Apply or Copy to Component….";

        /// <summary>The "?" in the title bar (Unity calls it for every window that has it).</summary>
        void ShowButton(Rect r) => HelpCard.TitleBarButton(r, Help);

        // ── The tutorial (2.1.0, the owner, 2026-11-21; Common/UI/Tutorial.cs) ──

        Tutorial _tutorial;

        /// <summary>
        /// Whether the window sees a step of <see cref="ToolGuides.AdvancedShapeTransferTutorial"/> done; null for a step
        /// it cannot see (the Active Shapes check, looking at the Viewer), which has Next.
        /// </summary>
        internal bool? TutorialDone(string id)
        {
            switch (id)
            {
                case "source": return _sourceRenderer != null && _sourceRenderer.sharedMesh != null && SourceProblem() == null && _shapeNames.Length > 0;
                case "root": return _targetRoot != null && _discoveredTargets.Count > 0;
                case "shapes": return TransferredShapeCount() > 0;
                case "generate": return _generated != null && IsCurrent(_generated);
                case "apply": return AppliedOnShow();
                default: return null;
            }
        }

        /// <summary>A step's card is opened when the step comes, so its outline is on show.</summary>
        void OpenForStep(string id)
        {
            if (id == "source" || id == "root" || id == "active") SetOpen("Meshes", true);
            else if (id == "shapes") SetOpen("Shapes", true);
        }

        private void OnEnable()
        {
            if (!_maskMeaningChecked)
            {
                if (!string.IsNullOrEmpty(maskName)) maskInvert = !maskInvert;
                _maskMeaningChecked = true;
            }
            _targetList = new TransferTargetList(Prefs + "TargetListLimit", 6)
            {
                ShowShapeCount = false,   // a critic: "208 vertices" as in the other windows, no shape count
                Problem = t => t.Renderer != null && EditSessionLock.IsLocked(t.Renderer) ? "open in the Mesh Editor" : null,
                Badge = MaskBadge,
            };
            _shapeList = new FixedList(Prefs + "ShapeListLimit", 10)
            {
                Selectable = true,
                EmptyText = "The source renderer has no shapes.",
                NoMatchText = "No shape matches the search.",
            };
            _boneList = new FixedList(Prefs + "BoneListLimit", 4) { Searchable = false };
            _resultList = new FixedList(Prefs + "ResultListLimit", 6) { Searchable = false, EmptyText = "Nothing written that can be reverted." };
            _tutorial = new Tutorial(Help, TutorialDone);
            EnableViewer();

            // 2.1.0, eleventh round: the last source and target root, when they are in an open scene (RememberedPicks).
            if (_sourceRenderer == null) _sourceRenderer = RememberedPicks.Load<SkinnedMeshRenderer>("ShapeTransfer.Source");
            if (_targetRoot == null) _targetRoot = RememberedPicks.Load<GameObject>("ShapeTransfer.Root");
            if (_sourceRenderer != null && _shapeNames.Length == 0)
                RefreshBlendShapes();
            if (_targetRoot != null && _discoveredTargets.Count == 0)
                RefreshTargets();
        }

        private void OnDisable()
        {
            RememberedPicks.Save("ShapeTransfer.Source", _sourceRenderer);
            RememberedPicks.Save("ShapeTransfer.Root", _targetRoot);
            DisableViewer();
        }

        private void OnGUI()
        {
            // The bar's four buttons and a short status (2.1.0, Restore… added one): measured with GUI styles, so only here.
            float smallest = SmallestWidth;
            if (Mathf.Abs(minSize.x - smallest) > 1f) minSize = new Vector2(smallest, minSize.y);
            BottomBarHeight = BaviGui.RunBarHeight(position.width, RestoreReview.ButtonContent, BarButtons, 2);
            _guiPass++;
            _inGui = true;
            _tutorial.TakeFloatingClick();   // the tutorial's bubble lies over the window: its clicks are its own
            So.Update();
            // Generate, Apply and Copy to Component, asked for by the bar in an earlier pass: before this layout draws anything.
            if (Event.current.type == EventType.Layout && (_generateRequested || _applyRequested || _copyRequested))
            {
                RunRequestedActions();
                So.Update();   // this layout and its repaint both draw the new state
            }
            // The viewer follows the meshes and the settings on the layout event, so no pass changes half-way.
            if (Event.current.type == EventType.Layout && ViewerShown) SyncViewer();
            bool wide = position.width >= WideLayoutWidth;
            float side = wide ? Mathf.Clamp(Mathf.Floor(position.width * 0.5f), 380f, 560f) : position.width;
            float labelWidth = EditorGUIUtility.labelWidth;
            // The label column from the width the cards are drawn in: the side column when the viewer stands beside them.
            EditorGUIUtility.labelWidth = wide ? Mathf.Max(110f, Mathf.Min(160f, Mathf.Floor(side * 0.42f))) : BaviGui.LabelColumnWidth();
            float fieldWidth = EditorGUIUtility.fieldWidth;
            EditorGUIUtility.fieldWidth = BaviGui.NumberFieldWidth;
            BaviGui.ResetRows("ShapeTransfer");

            float height = position.height - BottomBarHeight;
            // The tutorial in place of the tip bar while it runs; read once, so a click that ends it changes no later
            // layout of this pass. Its step is worked out on the layout event, as the rest of the window's state.
            // Its click (Finish, Exit, Close) is applied first, then whether it shows is read: read before, a layout pass
            // drew the bar's group around nothing and its repaint no group at all (the owner's console, 2026-11-21:
            // "Invalid GUILayout state" and an InvalidCastException in BeginScrollView after Finish).
            if (Event.current.type == EventType.Layout && _tutorial.Running)
            {
                _tutorial.Update();
                if (_tutorial.Running && _tutorial.TakeEntered(out string stepId)) OpenForStep(stepId);
            }
            bool tutorial = _tutorial.Running;
            GUILayout.BeginArea(new Rect(0f, 0f, side, height));
            float barHeight = 0f;
            if (tutorial)
            {
                // Above the scroll view, so the step stays in sight while the window scrolls to its row.
                EditorGUILayout.BeginVertical(TutorialBarStyle);
                barHeight = _tutorial.DrawBar(side - 12f) + TutorialBarStyle.padding.top;
                EditorGUILayout.EndVertical();
            }
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            EditorGUILayout.BeginVertical(OuterStyle);
            // The tip bar only for a window without a tutorial: here the tutorial stands in its place, and Walk Me Through
            // on the Meshes header brings it back.
            if (!tutorial && !Tutorial.Has(Help)) HelpCard.FirstOpen(Help, NextGuideStep());
            // What to transfer, then how (the settings), then what is written (2.0.97, the owner's yes to this order).
            DrawMeshesCard();
            DrawShapesCard();
            // 2.1.0: the preset on the heading, as Weight Transfer's (the owner's list: Default, Smooth, Breasts, …).
            BaviGui.Heading(SettingsHeading, (ref RowCutter r) => ShapeTransferPresets.PullDown(ref r, Find));
            DrawMatchingCard();
            DrawSmoothingCard();
            BaviGui.Heading(ResultHeading);
            DrawOutputCard();
            if (!wide)
            {
                _tutorial.Note("check", above: true);
                EditorGUILayout.BeginVertical();
                DrawViewerCard();   // a result: under Output while narrow; beside the cards when wide (2.0.107)
                EditorGUILayout.EndVertical();
                _tutorial.MarkLast("check");
            }
            DrawLastRunCard();
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndScrollView();
            if (tutorial && _tutorial.TakeScroll(height - barHeight, ref _scroll)) Repaint();
            GUILayout.EndArea();
            if (wide)
            {
                if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(new Rect(side + 1f, 0f, 1f, height), BaviGui.FrameBorder);
                BaviGui.ResetRows("ShapeTransfer");
                var pane = new Rect(side + 3f, 0f, position.width - side - 3f, height);
                DrawViewerPane(pane);
                _tutorial.Mark("check", new Rect(pane.x + 2f, pane.y + 2f, pane.width - 4f, pane.height - 4f), inScroll: false);
            }

            DrawBottomBar(new Rect(0f, position.height - BottomBarHeight, position.width, BottomBarHeight));
            if (BaviGui.RunBarButtons.Count == 3)
            {
                _tutorial.Mark("generate", BaviGui.RunBarButtons[1], inScroll: false);
                // The last step offers both ways (the owner: it proposed only Apply).
                _tutorial.Mark("apply", BaviGui.RunBarButtons[0], inScroll: false);
                _tutorial.Mark("apply", BaviGui.RunBarButtons[2], inScroll: false);
            }
            _tutorial.FloatingNote(new Rect(0f, 0f, position.width, position.height), position.height - BottomBarHeight);
            _inGui = false;

            EditorGUIUtility.labelWidth = labelWidth;
            EditorGUIUtility.fieldWidth = fieldWidth;
            So.ApplyModifiedPropertiesWithoutUndo();

        }

        static GUIStyle _outerStyle, _tutorialBarStyle;
        static GUIStyle OuterStyle => _outerStyle ??= new GUIStyle { padding = new RectOffset(6, 6, 6, 2) };
        /// <summary>The tutorial bar's margin: the cards' own, with no gap under it (the cards' padding gives that).</summary>
        static GUIStyle TutorialBarStyle => _tutorialBarStyle ??= new GUIStyle { padding = new RectOffset(6, 6, 6, 0) };

        // ── Source and targets ──

        private void RefreshBlendShapes()
        {
            Mesh mesh = _sourceRenderer != null ? _sourceRenderer.sharedMesh : null;
            if (mesh == null)
            {
                _shapeNames = System.Array.Empty<string>();
                return;
            }
            // Ticks are kept by name, so a shape added to or removed from the source does not reset the rest.
            // Dividers and empty shapes are not listed (2026-11-24, the owner: "skip Empty shape keys since they do nothing").
            var names = new List<string>(mesh.blendShapeCount);
            for (int i = 0; i < mesh.blendShapeCount; i++)
            {
                string name = mesh.GetBlendShapeName(i);
                if (!ShrinkShapes.IsDivider(mesh, name)) names.Add(name);
            }
            _shapeNames = names.ToArray();
        }

        private void RefreshTargets()
        {
            // Keep each renderer's tick, so a refresh after mesh edits keeps the user's choice.
            var previousEnabled = new Dictionary<SkinnedMeshRenderer, bool>();
            foreach (var t in _discoveredTargets)
                if (t != null && t.Renderer != null)
                    previousEnabled[t.Renderer] = t.IsEnabled;

            _discoveredTargets = TargetDiscovery.DiscoverTargets(_targetRoot, _sourceRenderer);
            foreach (var t in _discoveredTargets)
                if (t.Renderer != null && previousEnabled.TryGetValue(t.Renderer, out bool wasEnabled))
                    t.IsEnabled = wasEnabled;

            _shapesOnTargets = null;
            RefreshMaskCatalog();
        }

        private void RefreshMaskCatalog()
        {
            var renderers = new List<SkinnedMeshRenderer>();
            foreach (var t in _discoveredTargets)
                if (t != null && t.Renderer != null) renderers.Add(t.Renderer);
            _maskCatalog = TransferMaskCatalog.Gather(renderers);
        }

        List<TargetInfo> EnabledTargets()
        {
            var list = new List<TargetInfo>();
            foreach (var t in _discoveredTargets)
                if (t != null && t.IsEnabled && t.Renderer != null) list.Add(t);
            return list;
        }

        string MaskBadge(TargetInfo target)
        {
            if (string.IsNullOrEmpty(maskName) || target.Renderer == null) return null;
            foreach (var entry in _maskCatalog)
                if (entry.Name == maskName) return entry.Present.Contains(target.Renderer) ? "Mask" : null;
            return null;
        }

        /// <summary>How many ticked target meshes already have each shape name.</summary>
        Dictionary<string, int> ShapesOnTargets()
        {
            if (_shapesOnTargets != null) return _shapesOnTargets;
            _shapesOnTargets = new Dictionary<string, int>();
            foreach (var t in _discoveredTargets)
            {
                if (t == null || !t.IsEnabled || t.Renderer == null || t.Renderer.sharedMesh == null) continue;
                // The mesh's own shapes, the ones it had before the Shape Transfers on it (2.1.0, eleventh round): right after Apply
                // the renderer shows the written mesh, which has the shapes this window made, so every ticked row said "skipped
                // on N targets" though a run replaces them.
                Mesh mesh = StartMeshOf(t.Renderer);
                if (mesh == null) continue;
                for (int i = 0; i < mesh.blendShapeCount; i++)
                {
                    string name = mesh.GetBlendShapeName(i);
                    _shapesOnTargets.TryGetValue(name, out int n);
                    _shapesOnTargets[name] = n + 1;
                }
            }
            return _shapesOnTargets;
        }

        int TickedShapeCount()
        {
            int n = 0;
            foreach (string name in _shapeNames) if (_tickedShapes.Contains(name)) n++;
            return n;
        }

        /// <summary>The ticked shapes a transfer makes: the held ones left out (a review: the bar said 3 where 2 were made).</summary>
        int TransferredShapeCount()
        {
            int n = 0;
            foreach (string name in _shapeNames) if (IsInverted(name) || (_tickedShapes.Contains(name) && !IsHeld(name))) n++;
            return n;
        }

        void ClearNotice()
        {
            _noticeStamp = null;
            _notice = null;
            _noticeKind = BaviGui.StatusKind.Waiting;
        }
    }
}
