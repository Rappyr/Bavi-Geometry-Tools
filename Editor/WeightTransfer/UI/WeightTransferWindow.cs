using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.WeightTransfer
{
    /// <summary>
    /// THE WEIGHT TRANSFER WINDOW (2.0.90: cards, like Simple Shape Transfer and the Mesh Editor; 2.0.95: the shared
    /// settings look of Docs/37, the same pieces as Advanced Shape Transfer). Top to bottom, in one scrolling column,
    /// with the run pinned at the foot:
    ///
    /// | Card | Holds | File |
    /// |---|---|---|
    /// | (banner) | Removed in 2.1.0's twelfth round (the owner); the FOR ADVANCED USERS note was a one-line strip here | — |
    /// | Meshes | Source renderer and target root, each with a ⋮ (a warning line only when one cannot be used); then the skinned meshes under the root, ticked to be written (<see cref="TransferTargetList"/>), the mask, and Active shapes (2.1.0, <see cref="ActiveShapesBox"/>, as Advanced Shape Transfer) | <c>WeightTransferWindow.Meshes.cs</c> |
    /// | Bones | How the source's bones map onto the picked target: mapped, no target bone, unmatched (<see cref="WeightTransferBoneRows"/>); where Advanced Shape Transfer has its Shapes | <c>WeightTransferWindow.Bones.cs</c> |
    /// | (Settings heading) | With the preset at its right, which sets every solver value (2.0.97; a row above the cards before) | <c>WeightTransferWindow.Settings.cs</c> |
    /// | Matching, Smoothing | The settings, in the same cards as Advanced Shape Transfer: unmatched bones, the method and its box, Positions; min weight and the passes | <c>WeightTransferWindow.Settings.cs</c> |
    /// | (Result heading), Output | Save folder, verbose logging (the mask is in Meshes since 2.0.97) | <c>WeightTransferWindow.Settings.cs</c> |
    /// | Viewer | 2.1.0, fourteenth round: under Output while narrow, beside the cards when wide; the generated weights in the transfer's pose or a test pose | <c>WeightTransferWindow.Viewer.cs</c>, <c>WeightTransferWindow.ViewerDraw.cs</c> |
    /// | Last run | What the last run wrote, and Revert Last Run | <c>WeightTransferWindow.Run.cs</c> |
    /// | (bottom bar) | What stops a run, or what it will do; Generate and Apply (2.1.0, fourteenth round: Transfer Weights before) | <c>WeightTransferWindow.Generate.cs</c> |
    ///
    /// Everything a row's presence depends on is settled on the layout event (<see cref="Sync"/>), so
    /// a layout pass and the repaint after it always draw the same rows. The run and the revert go
    /// through <see cref="EditorApplication.delayCall"/>, outside any GUI pass.
    /// </summary>
    public partial class WeightTransferWindow : EditorWindow
    {
        // The UI capture harness (_verification/multi-mesh BaviReleaseUiPreview) sets these three by
        // reflection and calls RefreshMaskCatalog: keep their names.
        [SerializeField] SkinnedMeshRenderer _sourceRenderer;
        [SerializeField] GameObject _targetRoot;
        List<TargetInfo> _discoveredTargets = new List<TargetInfo>();

        [SerializeField] WeightTransferSettings _settings = new WeightTransferSettings();
        // The preset last chosen: what Reset puts back.
        [SerializeField] WeightTransferSettings.Preset _basePreset = WeightTransferSettings.Preset.Default;
        // The settings round the values were saved in (0: before the twentieth round, when the defaults changed).
        [SerializeField] int _settingsRound;
        // Empty: the generated layout, Bavi-Generated beside each model (GeneratedLayout, Docs/36).
        [SerializeField] string _outputFolder = "";
        [SerializeField] bool _verboseLogging;
        [SerializeField] string _maskName;
        [SerializeField] bool _maskInvert;
        [SerializeField] bool _maskSkipMissing;
        // 2.1.0, glove-finger build: a mask writes where it is painted now (it kept the painted vertices before). A window
        // saved with a mask chosen has its Invert flipped once, so it writes what it wrote.
        [SerializeField] bool _maskMeaningChecked;
        // Targets the user unticked, so a script reload or a new search keeps the ticks.
        [SerializeField] List<SkinnedMeshRenderer> _unticked = new List<SkinnedMeshRenderer>();
        // The target the Bones card shows; picked by clicking its name, else the first ticked one.
        [SerializeField] SkinnedMeshRenderer _pickedTarget;
        [SerializeField] bool _pickedByUser;
        // 2.1.0: Active shapes, the source's and the targets' (the Meshes card's box, shared with Advanced Shape Transfer:
        // ActiveShapesBox, Docs/43).
        [SerializeField] List<BlendShapeActivation> _heldShapes = new List<BlendShapeActivation>();
        [SerializeField] List<TargetShapeActivation> _targetActive = new List<TargetShapeActivation>();
        // 2.1.0, eleventh round: Active shapes from the scene (the default), or the two lists above.
        [SerializeField] bool _activeFromScene = true;
        // 2026-11-24: Auto's Find shrink keys by shape (ShrinkShapes.ByShape).
        [SerializeField] bool _shrinkByShape = true;
        [SerializeField] bool _shrinkByName = true;
        readonly ActiveShapesBox _activeBox = new ActiveShapesBox("BaviWeightTransfer_ActiveListLimit");

        /// <summary>What Active shapes does in Weight Transfer (the box's tooltip).</summary>
        const string HeldTip = "Blendshapes enabled during matching (all other shapes are set to 0 in both position " +
            "modes, ignoring Inspector values). Source: body shape the outfit was made " +
            "for (e.g., Heels at 100). Targets: outfit fit keys as worn. Shrink keys stay off.";

        List<TransferMaskCatalog.MaskEntry> _maskCatalog = new List<TransferMaskCatalog.MaskEntry>();
        // Per renderer, the mesh it showed before its first run (passed to the service, which fills it).
        readonly Dictionary<int, Mesh> _originalMeshes = new Dictionary<int, Mesh>();

        Vector2 _scroll;

        // ── What the last layout event saw (Sync) ──
        bool _synced;
        SkinnedMeshRenderer _seenSource;
        Mesh _seenSourceMesh;
        GameObject _seenRoot;
        int _seenTicks = int.MinValue;
        bool _rediscoverPending;
        bool _bonesDirty = true;
        TransferMaskCatalog.MaskEntry _maskEntry;
        int _sourceBoneCount;
        string _blocker, _ready;
        WeightTransferSettings.Preset _presetShown = WeightTransferSettings.Preset.Default;

        // ── Constants and shared look ──
        // One line, or two when even the shortest status would be cut beside the buttons (2.1.0: "4 bones missing (see
        // Bo…" at narrow widths). Set on the Layout event from the last bar's shortest status.
        float BottomBarHeight = BaviGui.OneLineRunBarHeight;
        string _barShortest, _fitShortest;
        const string PrefPrefix = "BaviWeightTransfer_";


        static GUIStyle _pageStyle, _errorLabel;
        static GUIStyle PageStyle => _pageStyle ??= new GUIStyle { padding = new RectOffset(6, 6, 6, 2) };
        static GUIStyle ErrorLabelStyle => _errorLabel ??= new GUIStyle(BaviGui.DimLabelStyle) { normal = { textColor = BaviGui.ErrorText } };

        static float LineHeight => BaviGui.LineHeight;

        /// <summary>The "?" and the first-open card: the tool's guide (2.0.103, <see cref="ToolGuides"/>).</summary>
        static HelpCard.Content Help => ToolGuides.WeightTransfer;

        internal const string Title = "Weight Transfer";

        [MenuItem(BaviMenu.WeightTransfer, priority = BaviMenu.WeightTransferPriority)]
        public static void ShowWindow() => ShowDocked();

        /// <summary>
        /// Shows the window; a new one docks as a tab beside an open Advanced Shape Transfer (2.0.97, the owner's choice of
        /// two windows docked together).
        /// </summary>
        static WeightTransferWindow ShowDocked()
        {
            var window = GetWindow<WeightTransferWindow>(Title, true, TransferWindows.DockBeside(typeof(WeightTransferWindow)));
            window.minSize = new Vector2(380, 400);
            return window;
        }

        /// <summary>
        /// Shows the window on this source and avatar (each kept as it is when null): Advanced Shape Transfer's Meshes ⋮.
        /// The next layout event finds the targets and bones again (<see cref="Sync"/>).
        /// </summary>
        internal static void OpenWith(SkinnedMeshRenderer source, GameObject root)
        {
            WeightTransferWindow window = ShowDocked();
            if (source != null) window._sourceRenderer = source;
            if (root != null) window._targetRoot = root;
            window.Repaint();
        }

        [InitializeOnLoadMethod]
        static void RegisterWindow() => TransferWindows.Register(typeof(WeightTransferWindow), Title, OpenWith);

        string NextGuideStep() =>
            Blocker() != null ? "Pick Source renderer (body), Target root (outfit), and tick meshes that bend wrong."
            : _generated == null || !IsCurrent(_generated) ? "Pick a Preset under Settings if needed, then click Generate to preview."
            : "Pick Full range of motion under Animation, switch View to Clipping, and click Check Clipping.";

        /// <summary>The "?" in the title bar, beside the tab's ⋮ (Unity calls it by name).</summary>
        void ShowButton(Rect r) => HelpCard.TitleBarButton(r, Help);

        // ── The tutorial (2.1.0, the owner, 2026-11-21; Common/UI/Tutorial.cs, as Advanced Shape Transfer's) ──

        Tutorial _tutorial;

        /// <summary>
        /// Whether the window sees a step of <see cref="ToolGuides.WeightTransferTutorial"/> done; null for Active Shapes,
        /// the preset and the Viewer check, which have Next.
        /// </summary>
        internal bool? TutorialDone(string id)
        {
            switch (id)
            {
                case "source": return _sourceRenderer != null && _sourceRenderer.sharedMesh != null && SourceProblem() == null && _sourceBoneCount > 0;
                case "root": return _targetRoot != null && _discoveredTargets.Count > 0;
                case "generate": return _generated != null && IsCurrent(_generated);
                case "apply": return AppliedOnShow();
                default: return null;
            }
        }

        /// <summary>A step's card is opened when the step comes, so its outline is on show.</summary>
        void OpenForStep(string id)
        {
            if (id == "source" || id == "root" || id == "active") MeshesFold.Open = true;
        }

        static GUIStyle _tutorialBarStyle;
        static GUIStyle TutorialBarStyle => _tutorialBarStyle ??= new GUIStyle { padding = new RectOffset(6, 6, 6, 0) };

        void OnEnable()
        {
            _tutorial = new Tutorial(Help, TutorialDone);
            // After a script reload the found targets are gone (they are not serialized) while the
            // root is kept: the next layout event looks for them again, with the remembered ticks.
            _synced = false;
            // 2.1.0, eleventh round: the last source and target root, when they are in an open scene (RememberedPicks).
            if (_sourceRenderer == null) _sourceRenderer = RememberedPicks.Load<SkinnedMeshRenderer>("WeightTransfer.Source");
            if (_targetRoot == null) _targetRoot = RememberedPicks.Load<GameObject>("WeightTransfer.Root");
            _settings ??= new WeightTransferSettings();
            // A window saved before the twentieth round on the old Default (or Tight Clothing) moves to the new one; its own
            // values stay (WeightTransferSettings.Upgrade). A new window has this round's defaults already.
            if (_settingsRound < WeightTransferSettings.Round)
            {
                WeightTransferSettings.Upgrade(_settings, ref _basePreset);
                _settingsRound = WeightTransferSettings.Round;
            }
            _unticked ??= new List<SkinnedMeshRenderer>();
            // Lock ▸ Hands and fingers on by default: a window saved before it with nothing locked takes it once.
            if (!_lockDefaultApplied)
            {
                if (_lock == null || _lock.IsEmpty) _lock = new BoneLock { Hands = true };
                _lockDefaultApplied = true;
            }
            if (!_maskMeaningChecked)
            {
                if (!string.IsNullOrEmpty(_maskName)) _maskInvert = !_maskInvert;
                _maskMeaningChecked = true;
            }
            wantsMouseMove = true;   // the viewer's line under the picture names the vertex under the mouse
            // Not wantsLessLayoutEvents (tried in 2.1.0's twentieth round, a review): a card opened on a mouse press and a drag
            // before the next repaint would then lay out against the closed card and throw. A layout pass is cheap again since
            // the second pass's bone count is kept (CentreBonesFound).
        }

        void OnDisable()
        {
            RememberedPicks.Save("WeightTransfer.Source", _sourceRenderer);
            RememberedPicks.Save("WeightTransfer.Root", _targetRoot);
            DisableViewer();
            // The generation's meshes live in memory only; a reload would lose the generation anyway.
            if (_generated != null) DestroyPreviews(_generated.Result);
            _generated = _applied = null;
        }

        /// <summary>A mesh added under the root, or one removed, shows in the list without a click.</summary>
        void OnHierarchyChange()
        {
            _rediscoverPending = true;
            Repaint();
        }

        // Timings of a frame's parts, for the capture harness's playback probe (2.1.0, nineteenth round).
        float _syncMs;
        readonly float[] _sideMs = new float[2];

        void OnGUI()
        {
            _tutorial.TakeFloatingClick();   // the tutorial's bubble lies over the window: its clicks are its own
            if (Event.current.type == EventType.Layout)
            {
                // Generate and Apply, asked for by the bar in an earlier pass: before this layout draws anything.
                if (_generateRequested || _applyRequested) RunRequestedActions();
                var syncWatch = System.Diagnostics.Stopwatch.StartNew();
                Sync();
                _syncMs = (float)syncWatch.Elapsed.TotalMilliseconds;
                // The viewer follows the meshes and the settings on the layout event, so no pass changes half-way.
                if (ViewerShown) SyncViewer();
                BottomBarHeight = BaviGui.RunBarHeightFor(position.width, RestoreReview.ButtonContent,
                    new[] { GenerateContent, ApplyContent }, 1, _barShortest);
            }
            // The tutorial's click is applied before whether it shows is read (Advanced Shape Transfer's Finish error).
            if (Event.current.type == EventType.Layout && _tutorial.Running)
            {
                _tutorial.Update();
                if (_tutorial.Running && _tutorial.TakeEntered(out string stepId)) OpenForStep(stepId);
            }
            bool tutorial = _tutorial.Running;
            bool wide = position.width >= WideLayoutWidth;
            float side = wide ? SideWidth() : position.width;
            float height = Mathf.Max(0f, position.height - BottomBarHeight);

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
            EditorGUILayout.BeginVertical(PageStyle);
            // 2.1.0, twelfth round: no strip (the owner: "Remove 'Weight Transfers' warning strip"); the tool's help card says it.
            EditorGUILayout.Space(BaviGui.Gap);
            // The tutorial stands in the tip bar's place (as in Advanced Shape Transfer).
            if (!Tutorial.Has(Help)) HelpCard.FirstOpen(Help, NextGuideStep());
            float labelWidth = EditorGUIUtility.labelWidth, fieldWidth = EditorGUIUtility.fieldWidth;
            // The label column from the width the cards are drawn in: the side column when the viewer stands beside them.
            EditorGUIUtility.labelWidth = wide ? Mathf.Max(110f, Mathf.Min(160f, Mathf.Floor(side * 0.42f))) : BaviGui.LabelColumnWidth();
            EditorGUIUtility.fieldWidth = BaviGui.NumberFieldWidth;
            BaviGui.ResetRows("WeightTransfer");
            try
            {
                // What to transfer, then how (the settings, the preset on their heading), then what is written (2.0.97).
                var sideWatch = System.Diagnostics.Stopwatch.StartNew();
                DrawMeshesCard();
                DrawBonesCard();
                BaviGui.Heading(SettingsHeading, DrawPresetPullDown);
                _tutorial.Note("preset");
                DrawMatchingCard();
                DrawSmoothingCard();
                BaviGui.Heading(ResultHeading);
                DrawOutputCard();
                if (!wide)
                {
                    _tutorial.Note("check", above: true);
                    EditorGUILayout.BeginVertical();
                    DrawViewerCard();   // a result: under Output while narrow; beside the cards when wide (as Advanced Shape Transfer)
                    EditorGUILayout.EndVertical();
                    _tutorial.MarkLast("check");
                }
                if (_lastRun != null) DrawLastRunCard();
                _sideMs[Event.current.type == EventType.Layout ? 0 : 1] = (float)sideWatch.Elapsed.TotalMilliseconds;
                EditorGUILayout.EndVertical();
                EditorGUILayout.EndScrollView();
                if (tutorial && _tutorial.TakeScroll(height - barHeight, ref _scroll)) Repaint();
                GUILayout.EndArea();
                if (wide)
                {
                    if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(new Rect(side + 1f, 0f, 1f, height), BaviGui.FrameBorder);
                    BaviGui.ResetRows("WeightTransfer");
                    var pane = new Rect(side + 3f, 0f, position.width - side - 3f, height);
                    DrawViewerPane(pane);
                    _tutorial.Mark("check", new Rect(pane.x + 2f, pane.y + 2f, pane.width - 4f, pane.height - 4f), inScroll: false);
                }
            }
            finally
            {
                EditorGUIUtility.labelWidth = labelWidth;
                EditorGUIUtility.fieldWidth = fieldWidth;
            }

            DrawBottomBar(new Rect(0f, position.height - BottomBarHeight, position.width, BottomBarHeight));
            if (BaviGui.RunBarButtons.Count == 2)
            {
                _tutorial.Mark("generate", BaviGui.RunBarButtons[0], inScroll: false);
                _tutorial.Mark("apply", BaviGui.RunBarButtons[1], inScroll: false);
            }
            _tutorial.FloatingNote(new Rect(0f, 0f, position.width, position.height), position.height - BottomBarHeight);
        }

        // ── The layout event: settle what every pass of this frame draws ──

        // ── For the tests (WeightTransferWindowStateTests): the meshes, and what the layout event settles ──
        internal SkinnedMeshRenderer Source { get => _sourceRenderer; set => _sourceRenderer = value; }
        internal GameObject Root { get => _targetRoot; set => _targetRoot = value; }
        internal List<TargetInfo> Targets => _discoveredTargets;
        internal SkinnedMeshRenderer PickedTarget => _pickedTarget;
        internal void PickTarget(SkinnedMeshRenderer renderer)
        {
            _pickedTarget = renderer;
            _pickedByUser = true;
            _bonesDirty = true;
        }
        internal int BoneRowCount => _boneRows.Count;
        internal string RunBlocker => _blocker;
        internal string BonesHeaderWord => _boneCheck?.HeaderWord;
        internal string BonesRunBarWords => BoneNameCheck.Short(_boneCheck);
        internal string BoneFilterText(int i) => _boneFilterLabels[i].text;
        internal string StampPart(string key) => _stampNow != null && _stampNow.TryGetValue(key, out string v) ? v : null;
        internal void SimulateHierarchyChange() => OnHierarchyChange();

        /// <summary>A script reload: the found targets are lost (not serialized), the rest is kept.</summary>
        internal void SimulateScriptReload()
        {
            _discoveredTargets = new List<TargetInfo>();
            OnEnable();
        }

        internal void Sync()
        {
            bool sourceChanged = _sourceRenderer != _seenSource || (_sourceRenderer != null && _sourceRenderer.sharedMesh != _seenSourceMesh);
            bool rootChanged = _targetRoot != _seenRoot;
            if (!_synced || sourceChanged || rootChanged)
            {
                // A new root: instance ids can be reused after a reload, so the cached originals go.
                if (rootChanged) _originalMeshes.Clear();
                if (rootChanged || sourceChanged) ClearNotice();
                // A new source is left out of the targets, so the search runs again for it too.
                Rediscover(refreshMasks: true);
                _seenSource = _sourceRenderer;
                _seenSourceMesh = _sourceRenderer != null ? _sourceRenderer.sharedMesh : null;
                _seenRoot = _targetRoot;
                _sourceBoneCount = CountBones(_sourceRenderer);
                _synced = true;
                _rediscoverPending = false;
                _bonesDirty = true;
            }
            else if (_rediscoverPending)
            {
                _rediscoverPending = false;
                Rediscover();
                // A bone renamed or moved in the Hierarchy (the fix the bone name check asks for): the rows and the check again,
                // only when a bone's name or parent changed (a review: any Hierarchy change in the scene ran the whole check).
                if (BoneSignature() != _seenBoneSignature) _bonesDirty = true;
            }

            if (_discoveredTargets.RemoveAll(t => t == null || t.Renderer == null) > 0) _bonesDirty = true;

            int ticks = TickSignature();
            if (ticks != _seenTicks)
            {
                if (_seenTicks != int.MinValue) ClearNotice();
                _seenTicks = ticks;
                RememberTicks();
                _bonesDirty = true;
            }

            _maskEntry = FindMaskEntry(_maskName);
            if (_bonesDirty)
            {
                ResolvePickedTarget();
                RebuildBones();
                _bonesDirty = false;
            }
            _presetShown = _settings.Matching();
            _blocker = Blocker();
            _ready = _blocker == null ? ReadyText() : null;
            _stampNow = StampParts();
        }

        static int CountBones(SkinnedMeshRenderer renderer)
        {
            if (renderer == null) return 0;
            Transform[] bones = renderer.bones;
            return bones != null ? bones.Length : 0;
        }

        /// <summary>
        /// Find the targets under the root again, keeping the user's ticks. The mask groups are read
        /// again only when the set of meshes changed (or <paramref name="refreshMasks"/>): a hierarchy
        /// change elsewhere in the scene costs one search, not a read of every mesh's group file.
        /// </summary>
        void Rediscover(bool refreshMasks = false)
        {
            RememberTicks();
            var found = _targetRoot != null
                ? TargetDiscovery.DiscoverTargets(_targetRoot, _sourceRenderer)
                : new List<TargetInfo>();
            foreach (TargetInfo t in found)
                t.IsEnabled = t.Renderer != null && !_unticked.Contains(t.Renderer);
            bool sameMeshes = found.Count == _discoveredTargets.Count;
            for (int i = 0; sameMeshes && i < found.Count; i++)
                sameMeshes = _discoveredTargets[i] != null && found[i].Renderer == _discoveredTargets[i].Renderer
                             && found[i].Mesh == _discoveredTargets[i].Mesh;
            _discoveredTargets = found;
            _unticked.RemoveAll(r => r == null);
            if (!sameMeshes) _bonesDirty = true;
            if (refreshMasks || !sameMeshes) RefreshMaskCatalog();
        }

        void RememberTicks()
        {
            if (_discoveredTargets == null || _discoveredTargets.Count == 0) return;
            foreach (TargetInfo t in _discoveredTargets)
            {
                if (t == null || t.Renderer == null) continue;
                bool listed = _unticked.Contains(t.Renderer);
                if (!t.IsEnabled && !listed) _unticked.Add(t.Renderer);
                else if (t.IsEnabled && listed) _unticked.Remove(t.Renderer);
            }
        }

        int TickSignature()
        {
            unchecked
            {
                int hash = _discoveredTargets.Count;
                foreach (TargetInfo t in _discoveredTargets)
                {
                    if (t == null || t.Renderer == null) continue;
                    hash = hash * 31 + t.Renderer.GetInstanceID() * 2 + (t.IsEnabled ? 1 : 0);
                }
                return hash;
            }
        }

        /// <summary>The picked target stays while it is listed; otherwise the first ticked one is shown.</summary>
        void ResolvePickedTarget()
        {
            bool listed = false;
            TargetInfo firstTicked = null, first = null;
            foreach (TargetInfo t in _discoveredTargets)
            {
                if (t == null || t.Renderer == null) continue;
                first ??= t;
                if (t.IsEnabled) firstTicked ??= t;
                if (t.Renderer == _pickedTarget) listed = true;
            }
            if (listed && (_pickedByUser || IsTicked(_pickedTarget))) return;
            _pickedByUser = false;
            _pickedTarget = (firstTicked ?? first)?.Renderer;
        }

        bool IsTicked(SkinnedMeshRenderer renderer)
        {
            foreach (TargetInfo t in _discoveredTargets)
                if (t != null && t.Renderer == renderer) return t.IsEnabled;
            return false;
        }

        // ── Mask catalog (the harness calls RefreshMaskCatalog by name) ──

        void RefreshMaskCatalog()
        {
            var renderers = new List<SkinnedMeshRenderer>();
            foreach (TargetInfo t in _discoveredTargets)
                if (t != null && t.Renderer != null) renderers.Add(t.Renderer);
            _maskCatalog = TransferMaskCatalog.Gather(renderers);
            _maskEntry = FindMaskEntry(_maskName);
        }

        TransferMaskCatalog.MaskEntry FindMaskEntry(string name)
        {
            if (string.IsNullOrEmpty(name) || _maskCatalog == null) return null;
            foreach (TransferMaskCatalog.MaskEntry entry in _maskCatalog)
                if (entry != null && string.Equals(entry.Name, name, System.StringComparison.Ordinal)) return entry;
            return null;
        }

        TransferMaskSpec BuildMaskSpec() =>
            string.IsNullOrEmpty(_maskName)
                ? null
                : new TransferMaskSpec { MaskName = _maskName, Invert = _maskInvert, SkipTargetsMissingMask = _maskSkipMissing };

        // ── Small shared pieces of this window ──

        /// <summary>A fold whose open state is remembered per user (EditorPrefs, "BaviWeightTransfer_…").</summary>
        sealed class Fold
        {
            readonly string _key;
            readonly bool _default;
            bool? _open;

            public Fold(string name, bool openByDefault)
            {
                _key = PrefPrefix + name + "Open";
                _default = openByDefault;
            }

            public bool Open
            {
                get => _open ??= EditorPrefs.GetBool(_key, _default);
                set
                {
                    if (_open == value) return;
                    _open = value;
                    EditorPrefs.SetBool(_key, value);
                }
            }
        }

        /// <summary>A dim one-line message in a card body, the height of a row.</summary>
        static void DimRow(string text)
        {
            Rect r = GUILayoutUtility.GetRect(0f, BaviGui.RowHeight, GUILayout.ExpandWidth(true));
            BaviGui.FittedLabel(BaviGui.Middle(r, LineHeight), text, BaviGui.DimLabelStyle, text);
        }

    }
}
