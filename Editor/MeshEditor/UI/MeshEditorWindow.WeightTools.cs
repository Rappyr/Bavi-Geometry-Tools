using System;
using System.Collections.Generic;
using System.Text;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.UI
{
    /// <summary>
    /// The Weight Tools card, below the mesh sections in the Bones and Masks views. One set of
    /// controls acts on every mesh edits reach, using each mesh's own painted group and
    /// operations mask. Which meshes those are is **Edits reach** in the options bar.
    /// <para>
    /// Room follows use. Every block leads with its buttons and puts its name in that row's label
    /// column, which costs no height. Selection, Lock groups and Normalize stay open on the card's
    /// face; Smoothing and Cleanup sit in the recessed panel and fold to one row each (open at
    /// first since 2026-11-22). Auto-normalize is in the header, because it changes every
    /// stroke and must stay reachable while the card is closed.
    /// </para>
    /// </summary>
    public partial class MeshEditorWindow
    {
        const string WeightToolsOpenPref = "BMeshEditor_WeightToolsOpen";
        const string SmoothingOpenPref = "BMeshEditor_WeightSmoothingOpen";
        const string CleanupOpenPref = "BMeshEditor_WeightCleanupOpen";
        bool? _weightToolsOpen, _smoothingOpen, _cleanupOpen;
        Vector2 _weightToolsScroll;
        float _weightToolsContent;
        // On screen, so it is not remembered: see WeightToolSettings for the rule.
        float _assignWeight = 1f;

        bool WeightToolsOpen
        {
            get => _weightToolsOpen ??= EditorPrefs.GetBool(WeightToolsOpenPref, true);
            set { if (_weightToolsOpen == value) return; _weightToolsOpen = value; EditorPrefs.SetBool(WeightToolsOpenPref, value); }
        }

        // Smoothing and Cleanup start open (the owner, 2026-11-22: closed, new users did not find their settings), an
        // exception to page 37 rule 9; a fold the user set is kept.
        internal const bool SmoothingOpenByDefault = true, CleanupOpenByDefault = true;

        bool SmoothingOpen
        {
            get => _smoothingOpen ??= EditorPrefs.GetBool(SmoothingOpenPref, SmoothingOpenByDefault);
            set { if (_smoothingOpen == value) return; _smoothingOpen = value; EditorPrefs.SetBool(SmoothingOpenPref, value); }
        }

        bool CleanupOpen
        {
            get => _cleanupOpen ??= EditorPrefs.GetBool(CleanupOpenPref, CleanupOpenByDefault);
            set { if (_cleanupOpen == value) return; _cleanupOpen = value; EditorPrefs.SetBool(CleanupOpenPref, value); }
        }

        static readonly GUIContent _weightToolsTitle = new GUIContent("Weight Tools",
            "Selection, locks, normalizing, smoothing, and cleanup tools. Actions "
            + "apply to every mesh edits reach using each mesh's painted group. Right-click "
            + "this header to reset smoothing and cleanup settings to defaults.");
        static readonly GUIContent _selectionCaption = new GUIContent("Selection");
        static readonly GUIContent _lockCaption = new GUIContent("Lock groups");
        static readonly GUIContent _normalizeCaption = new GUIContent("Normalize");
        static readonly GUIContent _smoothingCaption = new GUIContent("Smoothing");
        static readonly GUIContent _cleanupCaption = new GUIContent("Cleanup");
        readonly GUIContent _subjectContent = new GUIContent();

        static readonly GUIContent[] _selectionButtons =
        {
            new GUIContent("Assign", "Write the Assign value to the painted group of each mesh edits reach on the selected vertices, limited by its operations mask."),
            new GUIContent("Remove", "Set the painted group of each mesh edits reach to 0 on the selected vertices, limited by its operations mask."),
            new GUIContent("Select", "Add vertices with weights in each mesh's painted group to the selection. The Assign value is ignored."),
            new GUIContent("Deselect", "Remove vertices with weights in each mesh's painted group from the selection. The Assign value is ignored."),
        };
        static readonly GUIContent[] _normalizeButtons =
        {
            new GUIContent("Normalize All Bones",
                "Scales unlocked bone groups on each mesh edits reach so every vertex's bone "
                + "weights sum to 1. Locked groups stay unchanged and the rest share what "
                + "is left. Applies to all vertices, ignoring selection and operations masks."),
        };
        // Selected is each mesh's highlighted row: its painted group on Bones, its tool mask on Masks (the owner,
        // 2026-11-22: Blender's Lock Selected and Lock Unselected, across every mesh at once). Lock Unselected was
        // Lock Others until then and does the same.
        static readonly GUIContent[] _lockButtons =
        {
            new GUIContent("Lock All", "Locks every bone and custom group on every mesh edits reach. Masks are not affected."),
            new GUIContent("Unlock All", "Unlocks every bone and custom group on every mesh edits reach. Masks are not affected."),
            new GUIContent("Lock Selected",
                "Locks the painted group of every mesh edits reach. With Sync groups by name on, click a group, then "
                + "press this to lock it on every mesh."),
            new GUIContent("Lock Unselected",
                "Locks every bone and custom group except the painted group, on every mesh edits reach, and unlocks the "
                + "painted group. With Auto-normalize on, painting has no effect where locked groups already sum to 1."),
        };
        static readonly GUIContent[] _maskLockButtons =
        {
            new GUIContent("Lock All", "Locks every mask on every mesh edits reach. Bone and custom groups are not affected."),
            new GUIContent("Unlock All", "Unlocks every mask on every mesh edits reach. Bone and custom groups are not affected."),
            new GUIContent("Lock Selected", "Locks the highlighted mask of every mesh edits reach."),
            new GUIContent("Lock Unselected",
                "Locks every mask except the highlighted one, on every mesh edits reach, and unlocks the highlighted one."),
        };
        static readonly GUIContent[] _smoothButtons =
        {
            new GUIContent("Smooth Selected", string.Empty),
            new GUIContent("Smooth All Bones", string.Empty),
        };
        static readonly GUIContent[] _cleanButtons = { new GUIContent("Clean", string.Empty) };

        const string SmoothPaintedTip =
            "Smooth each mesh's selected group (the one being painted), limited by that mesh's operations mask. Masks are not smoothed.";
        const string SmoothAllTip =
            "Smooth all unlocked bone groups on every mesh edits reach, "
            + "then normalize all bone weights. Spatial smoothing is ignored.";
        const string CleanTip =
            "Set weights below the Clean below threshold to 0 in the painted group of each mesh edits reach. The operations mask is ignored.";

        static readonly GUIContent _assignValueContent = new GUIContent("Assign value",
            "Weight value written by Assign. Ignored by Select and Deselect.");
        static readonly GUIContent _algorithmContent = new GUIContent("Algorithm",
            "Laplacian: standard neighbor averaging.\nTaubin: alternating shrink/inflate, prevents valleys.\n" +
            "Bilateral: value-aware, keeps sharp weight borders.\nMedian: replaces with the median, removes spikes.");
        static readonly GUIContent _lambdaContent = new GUIContent("Lambda (λ)",
            "Shrink factor per iteration (default 0.5). Applies to these buttons only; ignored by the Scene-view Smooth brush.");
        static readonly GUIContent _muContent = new GUIContent("Mu (μ)", "Inflate factor, more negative than -λ. Default -0.53.");
        static readonly GUIContent _sigmaContent = new GUIContent("Sharpness (σ)",
            "How much weight difference is tolerated. Lower keeps borders sharper. Default 0.1.");
        static readonly GUIContent _iterationsContent = new GUIContent("Iterations", "Smoothing passes");
        static readonly GUIContent _medianHintContent = new GUIContent("max 3",
            "Median uses a neighborhood window, so more than three passes adds no benefit. Your entered pass count is preserved when switching to another algorithm.");
        static readonly GUIContent _factorContent = new GUIContent("Factor", "Blend toward the smoothed value per pass");
        static readonly GUIContent _spatialContent = new GUIContent("Spatial smoothing",
            "Average by distance instead of by mesh edges. Smooth All Bones does not use it, and Taubin and Median fall back to plain distance averaging.");
        static readonly GUIContent _radiusContent = new GUIContent("Radius", "Distance for spatial smoothing");
        static readonly GUIContent _thresholdContent = new GUIContent("Clean below",
            "Weights above 0 and below this value are set to 0 by Clean, and by Clean in a group row's menu.");
        const string AutoNormalizeTip = "While painting, filling, or assigning, other unlocked bone groups on each affected "
            + "vertex rescale so total weight sums to 1 while keeping the painted value. A vertex with no other "
            + "bone keeps its weight: paint the bone that should take it first.\n\nUnlike "
            + "this, Normalize All Bones rescales all bone groups on every vertex proportionally.";
        static readonly GUIContent _autoNormalizeContent = new GUIContent("Auto-normalize", AutoNormalizeTip);
        static readonly GUIContent _autoNormalizeBox = new GUIContent(string.Empty, AutoNormalizeTip);

        /// <summary>The tooltip with the Scene view key in force (2.0.90; it was typed as Ctrl+N).</summary>
        internal static string AutoNormalizeTooltip()
        {
            // Built only when the key changed: the window repaints often (2.0.89 counts its allocations).
            string key = Shortcuts.ShortcutRegistry.KeyText("paint.autoNormalize");
            if (key != _autoNormalizeKey || _autoNormalizeTooltip == null)
            {
                _autoNormalizeKey = key;
                _autoNormalizeTooltip = key.Length == 0 ? AutoNormalizeTip : AutoNormalizeTip + "\n\nShortcut in the Scene view: " + key + ".";
            }
            return _autoNormalizeTooltip;
        }
        static string _autoNormalizeKey, _autoNormalizeTooltip;

        /// <summary>The meshes weight operations act on: ticked, and visible.</summary>
        internal static List<MeshEditOwner> ReachedMeshes(MeshEditorSession session)
        {
            var scope = new List<MeshEditOwner>();
            foreach (var owner in session.EditSet.Owners)
                if (owner.Editable && owner.Visible) scope.Add(owner);
            return scope;
        }

        static GUIStyle _cardOuterStyle;
        static GUIStyle CardOuterStyle => _cardOuterStyle ??= new GUIStyle { padding = new RectOffset(6, 6, 2, 4) };

        // The card takes at most about half the window; its body scrolls beyond that, so the
        // mesh sections above always keep room. At its defaults it needs about a quarter.
        const float BottomShare = 0.5f;

        void DrawWeightToolsCard(MeshEditorSession session)
        {
            var scope = ReachedMeshes(session);

            EditorGUILayout.BeginVertical(CardOuterStyle);
            Rect card = EditorGUILayout.BeginVertical(FrameStyle);
            bool open = WeightToolsOpen;
            Rect bar = GUILayoutUtility.GetRect(0f, HeaderHeight, GUILayout.ExpandWidth(true));
            DrawHeaderBar(bar, open);
            var row = new RowCutter(new Rect(bar.x + 4f, bar.y, bar.width - 8f, bar.height));
            // Auto-normalize changes every stroke, every fill and every Assign. It is cut first,
            // from the right, so it keeps its place however long the painted group's name is, and
            // it stays reachable while the card is closed.
            DrawAutoNormalizeToggle(session, ref row);
            WeightToolsOpen = open = HeaderFoldout(ref row, open, Fit(NameStyle, _weightToolsTitle.text, 2f), _weightToolsTitle, NameStyle);
            DrawWeightSubjectLine(session, row.Rest);
            ShowSettingsResetMenu(bar);

            if (open)
            {
                float limit = Mathf.Max(MinListHeight, position.height * BottomShare - HeaderHeight);
                float height = _weightToolsContent > 0f ? Mathf.Min(_weightToolsContent + 2f, limit) : limit;
                _weightToolsScroll = EditorGUILayout.BeginScrollView(_weightToolsScroll, GUILayout.Height(height));
                Rect content = EditorGUILayout.BeginVertical(BodyStyle);
                float labelWidth = EditorGUIUtility.labelWidth;
                EditorGUIUtility.labelWidth = CaptionColumn;

                if (scope.Count == 0)
                    EditorGUILayout.HelpBox("No mesh takes edits. Tick a mesh in its section header, or use Edits reach in the options bar.", MessageType.None);

                // What you reach for while painting sits on the card's face; what you set once is
                // recessed. Depth means how often it is used, not a second box of equal weight.
                // Nothing here is wrapped in one disabled scope: the two fold arrows must stay
                // clickable with no mesh in reach, because the settings behind them are global.
                DrawSelectionTools(session, scope);
                BlockRule();
                DrawLockTools(session, scope);
                BlockRule();
                DrawNormalizeTools(session, scope);
                EditorGUILayout.Space(6);
                BeginInset();
                DrawSmoothingTools(session, scope);
                BlockRule();
                DrawCleanupTools(session, scope);
                EndInset();

                EditorGUIUtility.labelWidth = labelWidth;
                EditorGUILayout.EndVertical();
                if (Event.current.type == EventType.Repaint) _weightToolsContent = content.height;
                EditorGUILayout.EndScrollView();
            }
            EditorGUILayout.EndVertical();
            DrawFrame(card);
            EditorGUILayout.EndVertical();
        }

        /// <summary>
        /// Auto-normalize, at the right end of the card header. It is a mode, not an operation:
        /// it changes what every brush stroke, fill and Assign does, and nothing about the
        /// Normalize All Bones button below.
        /// </summary>
        void DrawAutoNormalizeToggle(MeshEditorSession session, ref RowCutter row)
        {
            float wanted = Fit(EditorStyles.toggle, _autoNormalizeContent.text, 4f);
            // The text is dropped before the box is: the box is the control, the word is a label.
            bool withText = wanted <= row.Width * 0.5f;
            Rect r = Middle(row.Right(withText ? wanted : 16f), LineHeight);
            _autoNormalizeContent.tooltip = _autoNormalizeBox.tooltip = AutoNormalizeTooltip();
            bool now = GUI.Toggle(r, session.AutoNormalize, withText ? _autoNormalizeContent : _autoNormalizeBox, EditorStyles.toggle);
            if (now == session.AutoNormalize) return;
            session.AutoNormalize = now;
            SceneView.RepaintAll();
        }

        /// <summary>
        /// What the card's buttons act on, in the header's spare room. Every button's tooltip says
        /// "each mesh's painted group" and nothing else in the card names them; with three meshes
        /// one press writes into three different groups.
        /// </summary>
        void DrawWeightSubjectLine(MeshEditorSession session, Rect r)
        {
            // With one mesh its section header names the same group two rows above, so the line
            // would only repeat it. It earns its place when the meshes can disagree.
            string text = session.EditSet.Owners.Count > 1 ? WeightSubjectLabel(session) : string.Empty;
            _subjectContent.text = r.width < 60f ? string.Empty : Ellipsize(text, DimMiniStyle, r.width);
            _subjectContent.tooltip = WeightSubjectTooltip(session);
            GUI.Label(Middle(r, LineHeight), _subjectContent, DimMiniStyle);
        }

        /// <summary>"Painting: Upper Leg L · mask: Seams", or what it becomes when they differ.</summary>
        internal static string WeightSubjectLabel(MeshEditorSession session)
        {
            var scope = ReachedMeshes(session);
            if (scope.Count == 0) return string.Empty;

            string group = null, mask = null;
            bool sameGroup = true, sameMask = true;
            int groups = 0, masks = 0;
            foreach (var owner in scope)
            {
                VertexGroup active = owner.Groups.ActiveGroup;
                if (active != null)
                {
                    groups++;
                    string name = string.IsNullOrEmpty(active.Name) ? "(unnamed)" : active.Name;
                    if (group == null) group = name; else if (group != name) sameGroup = false;
                }
                int index = owner.WeightOperationMaskIndex;
                if (index < 0 || index >= owner.Groups.Groups.Count) continue;
                masks++;
                string maskName = owner.Groups.Groups[index].Name;
                if (mask == null) mask = maskName; else if (mask != maskName) sameMask = false;
            }

            string text = groups == 0 ? "Painting: none"
                : sameGroup ? "Painting: " + group
                : $"Painting: {groups} groups";
            if (masks == 0) return text;
            return text + (sameMask ? " · mask: " + mask : $" · {masks} masks");
        }

        /// <summary>One line per mesh, so a set that disagrees can be read without opening menus.</summary>
        internal static string WeightSubjectTooltip(MeshEditorSession session)
        {
            var text = new StringBuilder();
            foreach (var owner in ReachedMeshes(session))
            {
                VertexGroup active = owner.Groups.ActiveGroup;
                text.Append(owner.Renderer != null ? owner.Renderer.name : "Missing renderer")
                    .Append(" → ")
                    .Append(active == null ? "(no group)" : string.IsNullOrEmpty(active.Name) ? "(unnamed)" : active.Name)
                    .Append('\n');
            }
            text.Append("\nThe operations mask limits Assign and the smoothing passes. Clean and Normalize All Bones do not use it.");
            return text.ToString();
        }

        /// <summary>The settings are remembered now, so there has to be a way to put them back.</summary>
        void ShowSettingsResetMenu(Rect bar)
        {
            if (Event.current.type != EventType.ContextClick || !bar.Contains(Event.current.mousePosition)) return;
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Reset Smoothing and Cleanup Settings"), false, () =>
            {
                WeightToolSettings.ResetToDefaults();
                Repaint();
            });
            menu.ShowAsContext();
            Event.current.Use();
        }

        void DrawSelectionTools(MeshEditorSession session, List<MeshEditOwner> scope)
        {
            bool anyWritable = scope.Exists(o => o.Groups.ActiveGroup != null && !o.Groups.ActiveGroup.IsLocked);
            bool anyGroup = scope.Exists(o => o.Groups.ActiveGroup != null);
            switch (CaptionButtonRow(_selectionCaption, _selectionButtons, 110f, anyWritable, anyWritable, anyGroup, anyGroup))
            {
                case 0: AssignSelection(session, _assignWeight, "Assign Selection Weights"); break;
                case 1: AssignSelection(session, 0f, "Remove Selection Weights"); break;
                case 2: SelectFromGroups(session, scope, select: true); break;
                case 3: SelectFromGroups(session, scope, select: false); break;
            }
            _assignWeight = EditorGUILayout.Slider(_assignValueContent, _assignWeight, 0f, 1f);
        }

        /// <summary>
        /// The bulk locks, on the kind of group the open view lists. They are not undoable yet;
        /// locking is outside the history snapshot, as the per-row padlock is.
        /// </summary>
        void DrawLockTools(MeshEditorSession session, List<MeshEditOwner> scope)
        {
            VertexGroupType? kind = ShowsMasks ? VertexGroupType.Mask : (VertexGroupType?)null;
            bool anyUnlocked = false, anyLocked = false, anySpare = false, anySelectedUnlocked = false;
            foreach (var owner in scope)
            {
                foreach (var group in owner.Groups.Groups)
                {
                    if (!VertexGroupCollection.IsOfKind(group, kind)) continue;
                    if (group.IsLocked) anyLocked = true; else anyUnlocked = true;
                }
                if (!SpareIsOfKind(session, owner, kind)) continue;
                anySpare = true;
                anySelectedUnlocked |= !owner.Groups.Groups[SparedGroupIndex(session, owner, ShowsMasks)].IsLocked;
            }

            // Four buttons: one row where each fits its words, two rows of two in a narrow window (420 px).
            // 110 px at most, as Selection's: the two rows of four end at one place.
            switch (CaptionButtonRows(_lockCaption, ShowsMasks ? _maskLockButtons : _lockButtons, 110f,
                                      anyUnlocked, anyLocked, anySelectedUnlocked, anySpare))
            {
                case 0: foreach (var owner in scope) owner.Groups.LockAll(kind); break;
                case 1: foreach (var owner in scope) owner.Groups.UnlockAll(kind); break;
                case 2: LockSelectedGroups(session, scope, ShowsMasks); break;
                case 3: LockUnselectedGroups(session, scope, ShowsMasks); break;
            }
        }

        /// <summary>
        /// Lock Selected: each mesh's highlighted row (the painted group on Bones, the tool mask on Masks) is locked, on every
        /// mesh in <paramref name="scope"/>. A mesh whose highlighted row is not of the view's kind is left alone. Returns how
        /// many groups it locked.
        /// </summary>
        internal static int LockSelectedGroups(MeshEditorSession session, List<MeshEditOwner> scope, bool masksView)
        {
            VertexGroupType? kind = masksView ? VertexGroupType.Mask : (VertexGroupType?)null;
            int locked = 0;
            foreach (var owner in scope)
            {
                if (!SpareIsOfKind(session, owner, kind, masksView)) continue;
                VertexGroup group = owner.Groups.Groups[SparedGroupIndex(session, owner, masksView)];
                if (group.IsLocked) continue;
                group.IsLocked = true;
                locked++;
            }
            return locked;
        }

        /// <summary>
        /// Lock Unselected (Lock Others until 2026-11-22): every group of the view's kind but each mesh's highlighted row is
        /// locked, and that row unlocked, on every mesh in <paramref name="scope"/>.
        /// </summary>
        internal static void LockUnselectedGroups(MeshEditorSession session, List<MeshEditOwner> scope, bool masksView)
        {
            VertexGroupType? kind = masksView ? VertexGroupType.Mask : (VertexGroupType?)null;
            foreach (var owner in scope)
            {
                // A mesh whose highlighted row is not of this kind has nothing to spare,
                // so it is left alone rather than having every one of its groups locked.
                if (!SpareIsOfKind(session, owner, kind, masksView)) continue;
                owner.Groups.LockAllExceptActive(kind, SparedGroupIndex(session, owner, masksView));
            }
        }

        /// <summary>
        /// The row Lock Selected locks and Lock Unselected spares. On Bones it is the mesh's painted group; on Masks the
        /// highlighted row is its tool mask, and the two are not the same index.
        /// <para>
        /// The mask list writes <c>session.ToolMaskIndex</c>, which is the focused mesh's live
        /// value. The owner's own copy is only written when its panel is stored, which never
        /// happens in a single-mesh session — so reading it there would spare -1, or worse, the
        /// mask some earlier brush stroke happened to leave behind.
        /// </para>
        /// </summary>
        internal static int SparedGroupIndex(MeshEditorSession session, MeshEditOwner owner, bool masksView)
        {
            if (!masksView) return owner.Groups.ActiveIndex;
            return owner.Id == session.FocusedOwnerId ? session.ToolMaskIndex : owner.ToolMaskIndex;
        }

        bool SpareIsOfKind(MeshEditorSession session, MeshEditOwner owner, VertexGroupType? kind) =>
            SpareIsOfKind(session, owner, kind, ShowsMasks);

        static bool SpareIsOfKind(MeshEditorSession session, MeshEditOwner owner, VertexGroupType? kind, bool masksView)
        {
            int spare = SparedGroupIndex(session, owner, masksView);
            return spare >= 0 && spare < owner.Groups.Groups.Count
                   && VertexGroupCollection.IsOfKind(owner.Groups.Groups[spare], kind);
        }

        void DrawNormalizeTools(MeshEditorSession session, List<MeshEditOwner> scope)
        {
            if (CaptionButtonRow(_normalizeCaption, _normalizeButtons, 200f, scope.Exists(HasBoneGroups)) != 0) return;
            RunWeightOperation(session, "Normalize All Bone Weights", s =>
            {
                if (!HasBoneGroups(s.EditSet.Owners[s.FocusedOwnerId])) return;
                s.VertexGroups.NormalizeAllBoneWeights();
                s.CommitBoneWeightChanges();
            });
        }

        void DrawSmoothingTools(MeshEditorSession session, List<MeshEditOwner> scope)
        {
            bool anySmoothable = scope.Exists(o => o.Groups.ActiveGroup != null && !o.Groups.ActiveGroup.IsLocked &&
                                                   o.Groups.ActiveGroup.Type != VertexGroupType.Mask);
            bool anyBones = scope.Exists(HasBoneGroups);
            // Whether this button is off follows the painted group, not the open view: on the Masks
            // view the painted group is still the bone chosen on the Bones view until a mask row is
            // clicked, and the button works on it.
            // Only when some mesh paints a mask: with no group painted (on entry, 2026-11-25) the button says nothing.
            bool paintedIsMask = scope.Exists(o => o.Groups.ActiveGroup != null && o.Groups.ActiveGroup.Type == VertexGroupType.Mask)
                                 && !scope.Exists(o => o.Groups.ActiveGroup != null && o.Groups.ActiveGroup.Type != VertexGroupType.Mask);
            // Two summaries, not one: Smooth All Bones has no spatial path, so a shared string
            // would describe something it never does.
            string painted = WeightToolSettings.SmoothSummary();
            _smoothButtons[0].tooltip = SmoothPaintedTip
                + (paintedIsMask ? " Every mesh in reach is painting a mask, so this button is off." : string.Empty)
                + "\n\nSettings: " + painted;
            _smoothButtons[1].tooltip = SmoothAllTip + "\n\nSettings: " + WeightToolSettings.SmoothSummary(spatialApplies: false);

            bool open = SmoothingOpen;
            // No settings summary on the row (page 37 rules 5 and 6; it was cut at narrow widths): the buttons' tooltips say it.
            int clicked = CaptionFoldRow(_smoothingCaption, ref open, _smoothButtons, 110f, null, anySmoothable, anyBones);
            SmoothingOpen = open;
            if (open) DrawSmoothingSettings();
            switch (clicked)
            {
                case 0: RunWeightOperation(session, "Smooth Selected Group", SmoothPaintedGroup); break;
                case 1: RunWeightOperation(session, "Smooth All Bone Weights", SmoothAllBoneGroups); break;
            }
        }

        void DrawSmoothingSettings()
        {
            WeightToolSettings.Algorithm = (WeightSmoothAlgorithm)EditorGUILayout.EnumPopup(_algorithmContent, WeightToolSettings.Algorithm);
            if (WeightToolSettings.Algorithm == WeightSmoothAlgorithm.Taubin)
            {
                WeightToolSettings.TaubinLambda = EditorGUILayout.Slider(_lambdaContent, WeightToolSettings.TaubinLambda, 0.1f, 0.9f);
                WeightToolSettings.TaubinMu = EditorGUILayout.Slider(_muContent, WeightToolSettings.TaubinMu, -0.95f, -0.1f);
            }
            else if (WeightToolSettings.Algorithm == WeightSmoothAlgorithm.Bilateral)
            {
                WeightToolSettings.BilateralSigma = EditorGUILayout.Slider(_sigmaContent, WeightToolSettings.BilateralSigma, 0.01f, 0.5f);
            }

            // The cap belongs to the run, not to the field: a typed 5 is still 5 when the
            // algorithm changes back. The field used to rewrite itself on the next repaint.
            Rect iterations = EditorGUILayout.GetControlRect();
            if (WeightToolSettings.Algorithm == WeightSmoothAlgorithm.Median)
            {
                var cut = new RowCutter(iterations);
                Rect hint = cut.Right(40f);
                iterations = cut.Rest;
                GUI.Label(hint, _medianHintContent, DimMiniStyle);
            }
            WeightToolSettings.Iterations = EditorGUI.IntField(iterations, _iterationsContent, WeightToolSettings.Iterations);

            // Only the plain Taubin pass ignores the factor; the spatial path reads it for every
            // algorithm, so hiding it there would hide a value that drives the result.
            if (WeightToolSettings.FactorIsUsed())
                WeightToolSettings.Factor = EditorGUILayout.Slider(_factorContent, WeightToolSettings.Factor, 0f, 1f);
            // A toggle never takes a prefix label: "Spatial smoothing" does not fit the caption
            // column and would be clipped. It sits at the track's left edge instead, with its
            // label beside its box, like every other toggle in the window.
            var spatial = new RowCutter(EditorGUILayout.GetControlRect());
            spatial.Left(CaptionColumn - Gap);
            WeightToolSettings.Spatial = EditorGUI.ToggleLeft(spatial.Rest, _spatialContent, WeightToolSettings.Spatial);
            if (WeightToolSettings.Spatial)
                WeightToolSettings.Radius = EditorGUILayout.FloatField(_radiusContent, WeightToolSettings.Radius);
        }

        void DrawCleanupTools(MeshEditorSession session, List<MeshEditOwner> scope)
        {
            bool anyWritable = scope.Exists(o => o.Groups.ActiveGroup != null && !o.Groups.ActiveGroup.IsLocked);
            string summary = WeightToolSettings.CleanSummary();
            _cleanButtons[0].tooltip = CleanTip + "\n\nSettings: " + summary;

            bool open = CleanupOpen;
            int clicked = CaptionFoldRow(_cleanupCaption, ref open, _cleanButtons, 80f, null, anyWritable);   // Clean's tooltip has the threshold
            CleanupOpen = open;
            if (open)
                WeightToolSettings.CleanBelow = EditorGUILayout.FloatField(_thresholdContent, WeightToolSettings.CleanBelow);
            if (clicked != 0) return;
            RunWeightOperation(session, "Clean Weights", s =>
            {
                var group = s.VertexGroups.ActiveGroup;
                s.VertexGroups.CleanWeights(WeightToolSettings.CleanBelow);
                if (group != null && group.Type == VertexGroupType.Bone) s.CommitBoneWeightChanges();
            });
        }

        static bool HasBoneGroups(MeshEditOwner owner)
        {
            foreach (var group in owner.Groups.Groups)
                if (group.Type == VertexGroupType.Bone) return true;
            return false;
        }

        /// <summary>
        /// Run one weight operation on every mesh in reach as one history step. Each mesh runs in
        /// its own view with its own painted group and operations mask; writes outside a mesh's
        /// material limit are put back, and each changed skin is rebuilt once at the end.
        /// </summary>
        internal static void RunWeightOperation(MeshEditorSession session, string undoName, Action<MeshEditorSession> operation)
        {
            var scope = ReachedMeshes(session);
            if (scope.Count == 0) return;
            session.BeginOwnerWeightEvent();
            try
            {
                session.RecordUndo(undoName);
                foreach (var owner in scope)
                    session.RunForOwner(owner.Id, () =>
                    {
                        using (session.GuardSingleMeshWeights(true)) operation(session);
                    });
            }
            finally
            {
                session.EndOwnerWeightEvent();
                session.FlushOwnerSkinSync();
            }
            session.InvalidateToolMaskCache();
            session.MarkOverlayDirty();
            SceneView.RepaintAll();
        }

        void SmoothPaintedGroup(MeshEditorSession session)
        {
            var vgroups = session.VertexGroups;
            var group = vgroups.ActiveGroup;
            if (group == null || group.IsLocked || group.Type == VertexGroupType.Mask) return;
            float[] mask = session.GetMaskWeights();
            int index = vgroups.ActiveIndex;
            int passes = WeightToolSettings.IterationsInUse;
            float factor = WeightToolSettings.Factor;
            if (WeightToolSettings.Spatial)
            {
                float radius = WeightToolSettings.Radius;
                if (WeightToolSettings.Algorithm == WeightSmoothAlgorithm.Bilateral)
                    vgroups.SmoothWeightsBilateralSpatial(index, passes, factor, radius,
                        WeightToolSettings.BilateralSigma, session.EditData, mask);
                else
                    vgroups.SmoothWeightsSpatial(index, passes, factor, radius, session.EditData, mask);
            }
            else
            {
                switch (WeightToolSettings.Algorithm)
                {
                    case WeightSmoothAlgorithm.Taubin:
                        vgroups.SmoothWeightsTaubin(index, passes, WeightToolSettings.TaubinLambda, WeightToolSettings.TaubinMu, session.EditData, mask);
                        break;
                    case WeightSmoothAlgorithm.Bilateral:
                        vgroups.SmoothWeightsBilateral(index, passes, factor, WeightToolSettings.BilateralSigma, session.EditData, mask);
                        break;
                    case WeightSmoothAlgorithm.Median:
                        vgroups.SmoothWeightsMedian(index, passes, factor, session.EditData, mask);
                        break;
                    default:
                        vgroups.SmoothWeightsIterative(index, passes, factor, session.EditData, mask);
                        break;
                }
            }
            if (group.Type == VertexGroupType.Bone) session.CommitBoneWeightChanges();
            else vgroups.IsDirty = true;
        }

        void SmoothAllBoneGroups(MeshEditorSession session)
        {
            if (!HasBoneGroups(session.EditSet.Owners[session.FocusedOwnerId])) return;
            var vgroups = session.VertexGroups;
            float[] mask = session.GetMaskWeights();
            int passes = WeightToolSettings.IterationsInUse;
            float factor = WeightToolSettings.Factor;
            switch (WeightToolSettings.Algorithm)
            {
                case WeightSmoothAlgorithm.Taubin:
                    vgroups.SmoothAllBoneWeightsTaubin(passes, WeightToolSettings.TaubinLambda, WeightToolSettings.TaubinMu, session.EditData, mask);
                    break;
                case WeightSmoothAlgorithm.Bilateral:
                    vgroups.SmoothAllBoneWeightsBilateral(passes, factor, WeightToolSettings.BilateralSigma, session.EditData, mask);
                    break;
                case WeightSmoothAlgorithm.Median:
                    vgroups.SmoothAllBoneWeightsMedian(passes, factor, session.EditData, mask);
                    break;
                default:
                    vgroups.SmoothAllBoneWeightsIterative(passes, factor, session.EditData, mask);
                    break;
            }
            session.CommitBoneWeightChanges();
        }

        static void AssignSelection(MeshEditorSession session, float value, string undoName)
        {
            // Outside a mesh view the session writes every mesh's painted group; the boxes,
            // material limits and operations masks each apply per mesh.
            session.RecordUndo(undoName);
            session.AssignSelectionWeights(value);
            SceneView.RepaintAll();
        }

        static void SelectFromGroups(MeshEditorSession session, List<MeshEditOwner> scope, bool select)
        {
            // The card selects on the meshes edits reach, whatever tool is active.
            foreach (var owner in scope)
                session.RunForOwner(owner.Id, () =>
                {
                    if (session.VertexGroups.ActiveGroup == null) return;
                    if (select) session.VertexGroups.SelectFromGroup(session.Selection);
                    else session.VertexGroups.DeselectFromGroup(session.Selection);
                });
            SceneView.RepaintAll();
        }
    }
}
