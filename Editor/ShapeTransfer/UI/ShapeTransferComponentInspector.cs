#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// THE ADVANCED SHAPE TRANSFER COMPONENT'S INSPECTOR (2.0.90: cards, like the window; 2.0.95: the shared settings
    /// look of Docs/37, the same pieces as the window).
    ///
    ///     ┌ Run at build      [ On ]  Runs 2 groups at upload        ? ┐   the master bar (2.0.101)
    ///     ── Groups ─────────────────────────────── [+ Group|+ Shape Toggles…]
    ///     ▾ ☑ Body to outfit                    3 meshes · 12 shapes   ⋮
    ///         source; ┌Targets┐ (mode, list, mask); ┌Shapes┐ (list, delta scale, replace);
    ///         ┌▸ Matching┐ ┌▸ Smoothing┐ ┌▸ Output┐ (recalculate normals): the group's own settings
    ///     ── Result ──
    ///     ▾ Output: skip empty shapes, save folder (every group's)
    ///     [ Apply All Groups Now ]   → the review (ComponentApplyPlan, ChangeReviewWindow) → Apply
    ///     [Restore…] [Apply All Groups Now]  → Restore to Original (Docs/46)
    ///     ▸ Last apply                                [Revert Last Apply]
    ///
    /// "Groups" and "Result" are headings, not cards (2.0.95): the cards under them are not nested a level deeper, so
    /// the inspector's control column is the window's. 2.0.99 (the owner's yes): every setting that depends on what a
    /// group transfers is the group's own (<see cref="GroupSettings"/>), drawn in the group with the window's blocks;
    /// the shared settings, and each group's Shared / Own switches, are gone.
    ///
    /// | Rule | Why |
    /// |---|---|
    /// | Every edit goes through the SerializedObject, or (structure, menus) Undo.RecordObject after it is applied | Undo, prefab overrides and multi-step edits stay consistent; a cached copy of the ticks once undid an Undo |
    /// | The settings are drawn by <see cref="ShapeTransferSettingsDrawer"/> | The window draws the same blocks; a group reads as the window does |
    /// | A group's mask is a row of the group | The build reads only the group's mask; the inspector-only shared mask was dropped in 2.0.90 |
    /// | Nothing here changes what the build does | The build hook reads the same serialized fields as before |
    /// </summary>
    [CustomEditor(typeof(ShapeTransferComponent))]
    public partial class ShapeTransferComponentInspector : Editor
    {
        const string Prefs = "BaviShapeTransfer_";

        static readonly GUIContent RunAtBuildContent = new GUIContent("Run at Build",
            "The master switch. On: when the VRChat SDK builds the avatar (an upload, Build & Test), every enabled group runs on " +
            "in-memory meshes, then this component is removed. Off: the build transfers nothing.");
        static readonly GUIContent ResultTitle = new GUIContent("Result",
            "Global output settings, previewing transfers with Apply All Groups Now, and the most recent apply results.");
        static readonly GUIContent MatchingTitle = new GUIContent("Matching", "Controls how each target vertex finds its corresponding point on the source mesh.");
        static readonly GUIContent PositionsTitle = new GUIContent("Positions", "Where vertex positions are measured, and the welding of split vertices");
        static readonly GUIContent SmoothingTitle = new GUIContent("Smoothing", "The steps that run on the transferred offsets, in this order");
        static readonly GUIContent OutputTitle = new GUIContent("Output", "For every group: whether empty shapes are skipped, and where Apply All Groups Now saves the meshes");
        static readonly GUIContent ApplyContent = new GUIContent("Apply All Groups Now",
            "Runs all enabled groups and writes versioned meshes so you can preview results before " +
            "upload. Shows a review first and reverts any previously applied meshes before reapplying.");
        static readonly GUIContent LastApplyTitle = new GUIContent("Last Apply", "Shows meshes written or failed during the last Apply All Groups Now; Revert puts each renderer back on its previous mesh.");
        // RS-10 (the owner, 2026-11-15): "Revert" made clear as the last apply's; Restore… is the full reset to the original mesh.
        static readonly GUIContent RevertAllContent = new GUIContent("Revert Last Apply",
            "Puts each listed renderer back on the mesh it used before the last Apply All Groups " +
            "Now. Restore…, next to Apply All Groups Now, returns to the original meshes.");

        /// <summary>The "?" and the first-open card: the tool's guide (2.0.103, <see cref="ToolGuides"/>).</summary>
        static HelpCard.Content Help => ToolGuides.ShapeTransferComponent;

        // ── The tutorial (2.1.0, the owner, 2026-11-21: "add a walk-through to the component but introduce the 'Preview' or
        // 'Viewer' workflow into it as well"; Common/UI/Tutorial.cs, as the windows') ──

        Tutorial _tutorial;
        /// <summary>The group the steps are about this pass: the first group that is on and lacks a source, targets or shapes, else the first that is on.</summary>
        int _tutorialGroup = -1;

        static bool HasShapes(TransferGroup group)
        {
            foreach (BlendShapeEntry e in group?.blendShapes ?? Array.Empty<BlendShapeEntry>())
                if (e != null && !string.IsNullOrEmpty(e.name)) return true;
            return false;
        }

        /// <summary>The group names target meshes: every mesh under the avatar, a pattern, or meshes dropped in.</summary>
        static bool HasTargets(TransferGroup group)
        {
            if (group == null) return false;
            if (group.targetMode == TargetMode.All || !string.IsNullOrEmpty(group.targetRegex)) return true;
            foreach (SkinnedMeshRenderer r in group.manualTargets ?? Array.Empty<SkinnedMeshRenderer>()) if (r != null) return true;
            return false;
        }

        static int TutorialGroupOf(ShapeTransferComponent comp)
        {
            TransferGroup[] groups = comp != null ? comp.groups ?? Array.Empty<TransferGroup>() : Array.Empty<TransferGroup>();
            int firstOn = -1;
            for (int g = 0; g < groups.Length; g++)
            {
                if (groups[g] == null || !groups[g].enabled) continue;
                if (firstOn < 0) firstOn = g;
                if (groups[g].sourceRenderer == null || !HasTargets(groups[g]) || !HasShapes(groups[g])) return g;
            }
            return firstOn >= 0 ? firstOn : groups.Length > 0 ? 0 : -1;
        }

        /// <summary>
        /// Whether the inspector sees a step of <see cref="ToolGuides.ShapeTransferComponentTutorial"/> done, for the group
        /// the steps are about; null for Targets, Active Shapes, Preview and the last step, which have Next or Finish.
        /// </summary>
        internal bool? TutorialDone(string id)
        {
            var comp = target as ShapeTransferComponent;
            TransferGroup[] groups = comp != null ? comp.groups ?? Array.Empty<TransferGroup>() : Array.Empty<TransferGroup>();
            int g = TutorialGroupOf(comp);
            switch (id)
            {
                case "source": return g >= 0 && groups[g].sourceRenderer != null;
                case "targets": return g >= 0 && HasTargets(groups[g]);
                case "shapes": return g >= 0 && HasShapes(groups[g]);
                default: return null;
            }
        }

        /// <summary>The step's id where the inspector draws group <paramref name="g"/>, or null when the steps are about another group.</summary>
        string StepIn(int g, string id) => g == _tutorialGroup ? id : null;

        readonly Dictionary<string, bool> _open = new Dictionary<string, bool>();
        FixedList _resultList;

        // Work that changes the array of groups or runs a transfer: after the GUI pass has applied its edits.
        Action _afterApply;
        int _renameGroup = -1;

        // Bumped when the hierarchy changes, so each group finds its targets again.
        static int _hierarchyVersion;

        void OnEnable()
        {
            // An older component's data is brought up to date once, as one Undo step (2.0.98: Recalculate normals to Shared, Off).
            foreach (UnityEngine.Object t in targets)
                if (t is ShapeTransferComponent c && ShapeTransferUpgrade.Apply(c, recordUndo: true)) serializedObject.Update();
            EditorApplication.hierarchyChanged -= OnHierarchyChanged;
            EditorApplication.hierarchyChanged += OnHierarchyChanged;
            _resultList = new FixedList(Prefs + "ResultListLimit", 6) { Searchable = false, EmptyText = "Nothing written that can be reverted." };
            _tutorial = new Tutorial(Help, TutorialDone);
        }

        static void OnHierarchyChanged() => _hierarchyVersion++;

        bool IsOpen(string key, bool fallback)
        {
            if (!_open.TryGetValue(key, out bool open)) _open[key] = open = EditorPrefs.GetBool(Prefs + key + "Open", fallback);
            return open;
        }

        void SetOpen(string key, bool open)
        {
            if (_open.TryGetValue(key, out bool was) && was == open) return;
            _open[key] = open;
            EditorPrefs.SetBool(Prefs + key + "Open", open);
        }

        public override void OnInspectorGUI()
        {
            var comp = (ShapeTransferComponent)target;
            serializedObject.Update();
            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = BaviGui.LabelColumnWidth();
            float fieldWidth = EditorGUIUtility.fieldWidth;
            EditorGUIUtility.fieldWidth = BaviGui.NumberFieldWidth;
            BaviGui.ResetRows("ShapeTransferComponent");
            // The inspector draws foldouts in hierarchy mode, which moves their arrows left of the rectangle
            // they are given; the cards place their arrows themselves.
            bool hierarchyMode = EditorGUIUtility.hierarchyMode;
            EditorGUIUtility.hierarchyMode = false;

            SerializedProperty groups = serializedObject.FindProperty("groups");
            while (_views.Count < groups.arraySize) _views.Add(new GroupView());
            while (_views.Count > groups.arraySize) _views.RemoveAt(_views.Count - 1);

            // The tutorial: its click applied first, then whether it shows read (the windows' Finish fix); the group it is
            // about, opened when its step comes.
            if (Event.current.type == EventType.Layout && _tutorial.Running)
            {
                _tutorial.Update();
                _tutorialGroup = TutorialGroupOf(comp);
                if (_tutorial.Running && _tutorial.TakeEntered(out string stepId) && _tutorialGroup >= 0 && _tutorialGroup < groups.arraySize &&
                    stepId != "build")
                {
                    SerializedProperty focus = groups.GetArrayElementAtIndex(_tutorialGroup);
                    SessionState.SetBool(GroupKey(comp, focus, "Open"), true);
                    // The step's box too (the owner's rule: boxes start closed; Active Shapes is), under the group's own folds.
                    string box = stepId == "targets" ? TargetsContent.text : stepId == "active" ? "Active shapes"
                        : stepId == "shapes" ? ShapesContent.text : null;
                    if (box != null)
                    {
                        BaviGui.SetBoxContext(BoxContext(focus));
                        BaviGui.SetBoxOpen(box, true);
                        BaviGui.SetBoxContext(ComponentBoxContext);
                    }
                }
            }
            bool tutorial = _tutorial.Running;
            if (!tutorial) _tutorialGroup = -1;

            try
            {
                // Counted once per pass (2.0.101): the master bar and Apply All Groups Now both read it.
                CountReady(groups, out int ready, out int enabled);
                string next = ready == 0
                    ? "Set Source renderer, target meshes, and Shapes to Transfer in a group."
                    : "Ready for upload (Run at Build). Click Preview on any group to test in the window.";
                // The tutorial stands in the tip bar's place (as in the windows).
                if (tutorial) _tutorial.DrawBar(EditorGUIUtility.currentViewWidth - 24f);
                else if (!Tutorial.Has(Help)) HelpCard.FirstOpen(Help, next);
                DrawHeading(ready, enabled);
                DrawGroups(comp, groups);
                BaviGui.Heading(ResultTitle);
                DrawOutput();
                DrawApply(comp, ready, enabled);
                DrawLastApply(comp);
            }
            finally
            {
                // Also when a popup ends the GUI pass early (ExitGUI).
                EditorGUIUtility.labelWidth = labelWidth;
                EditorGUIUtility.fieldWidth = fieldWidth;
                EditorGUIUtility.hierarchyMode = hierarchyMode;
            }
            serializedObject.ApplyModifiedProperties();

            if (_afterApply != null)
            {
                Action work = _afterApply;
                _afterApply = null;
                work();
                serializedObject.Update();
                Repaint();
            }
            if (_renameGroup >= 0)
            {
                int g = _renameGroup;
                _renameGroup = -1;
                if (g < comp.groups.Length && g < _views.Count)
                    PopupWindow.Show(_views[g].HeaderRect, new GroupRenamePopup(comp.groups[g].groupName,
                        name => Modify(comp, "Rename Transfer Group", c => c.groups[g].groupName = name)));
            }
        }

        /// <summary>A change outside the GUI pass (a menu, a popup, the array of groups), recorded for Undo.</summary>
        static void Modify(ShapeTransferComponent comp, string undoName, Action<ShapeTransferComponent> change)
        {
            if (comp == null) return;
            Undo.RecordObject(comp, undoName);
            change(comp);
            PrefabUtility.RecordPrefabInstancePropertyModifications(comp);
            EditorUtility.SetDirty(comp);
        }

        // ── Heading ──

        /// <summary>
        /// The component's first row: Run at build on the master bar (2.0.101; it was an ordinary settings row, the
        /// owner: "it is essentially the master switch"), with what it does now beside it and the component's help at
        /// its right. Unity's own component header names the component, so the inspector does not name it again (2.0.95).
        /// </summary>
        void DrawHeading(int ready, int enabled)
        {
            EditorGUILayout.Space(2f);
            SerializedProperty build = serializedObject.FindProperty("enableAtBuild");
            bool componentOn = !(target is ShapeTransferComponent comp) || comp.enabled;
            string status = BuildStatus(build.boolValue, componentOn, ready, enabled, out BaviGui.StatusKind state, out string shortStatus);
            BaviGui.MasterSwitchBar(build, RunAtBuildContent, status, state, (ref RowCutter r) =>
            {
                HelpCard.Button(r.Right(18f), Help);
                // The tutorial again, on the component's first bar (as the windows' Meshes header); not while it runs.
                if (!_tutorial.Running)
                {
                    r.Right(BaviGui.Gap);
                    Rect walk = BaviGui.Middle(r.Right(BaviGui.Fit(EditorStyles.miniButton, HelpCard.WalkContent.text, 16f)), BaviGui.LineHeight);
                    if (GUI.Button(walk, BaviGui.Tip(walk, HelpCard.WalkContent), EditorStyles.miniButton)) Tutorial.Restart(Help);
                }
            }, shortStatus);
            // The last step: Run at Build, with its own bubble (the step's other is under Apply All Groups Now).
            _tutorial.MarkLast("build");
            _tutorial.Note("build", text: ToolGuides.ComponentRunAtBuildNote, button: false);
        }

        /// <summary>
        /// What Run at build does now, in words (2.0.101; the Groups heading's "3 groups, 3 on" said less, further away):
        ///
        /// "At build", as the switch is named: the hook runs on every VRChat SDK build (an upload, Build & Test), not only
        /// an upload (a review, 2.0.101). "Skipped" counts the groups that are on but cannot run; a group that is off is
        /// not counted (its card says off).
        ///
        /// | State | Says (narrow inspector) | Colour |
        /// |---|---|---|
        /// | Off | Off: the build transfers nothing (Transfers nothing) | grey: a chosen state, not a problem (Docs/37 rule 11) |
        /// | On, the component unticked in its header (U6-4, 2026-11-20) | The component is off: the build transfers nothing (Transfers nothing) | grey, as Off |
        /// | On, some group ready | Nothing (2.1.0, twelfth round, the owner: "Runs at build" beside the Run at build switch was "absolutely pointless"; before, "Runs 2 groups at build, 1 skipped") | — ; each skipped group's header says "skipped" |
        /// | On, none ready | No group is ready: the build transfers nothing (Transfers nothing) | warning: on, yet nothing will run |
        /// </summary>
        internal static string BuildStatus(bool on, bool componentOn, int ready, int enabled, out BaviGui.StatusKind state, out string shortText)
        {
            shortText = "Transfers nothing";
            if (!on)
            {
                state = BaviGui.StatusKind.Waiting;
                return "Off: the build transfers nothing";
            }
            if (!componentOn)
            {
                state = BaviGui.StatusKind.Waiting;
                return "The component is off: the build transfers nothing";
            }
            state = BaviGui.StatusKind.Warning;
            if (ready == 0) return enabled == 0 ? "No group is on: the build transfers nothing" : "No group is ready: the build transfers nothing";
            state = BaviGui.StatusKind.Done;
            shortText = string.Empty;
            return string.Empty;
        }

        /// <summary>The groups that are on, and of those the ones the build runs (<see cref="GroupProblem"/> is null).</summary>
        internal         static void CountReady(SerializedProperty groups, out int ready, out int enabled)
        {
            ready = enabled = 0;
            for (int g = 0; g < groups.arraySize; g++)
            {
                SerializedProperty group = groups.GetArrayElementAtIndex(g);
                if (!group.FindPropertyRelative("enabled").boolValue) continue;
                enabled++;
                if (GroupProblem(group) == null) ready++;
            }
        }

        // ── Output ──

        /// <summary>
        /// The avatar's output, under the Result heading (2.0.99): Skip empty shapes and the save folder. Every other
        /// setting is a group's own (<see cref="GroupSettings"/>); until 2.0.99 a Settings heading held the shared ones.
        /// </summary>
        void DrawOutput()
        {
            FindSetting find = name => serializedObject.FindProperty(name);
            bool open = Card("SharedOutput", OutputTitle);
            if (open)
            {
                ShapeTransferSettingsDrawer.SkipEmpty(find);
                ShapeTransferSettingsDrawer.Folder(find);
            }
            BaviGui.EndSection(open);
        }

        /// <summary>A card of the component's own (not a group's), as the window's (its open state remembered under <paramref name="key"/>).</summary>
        bool Card(string key, GUIContent title)
        {
            bool open = BaviGui.BeginSection(IsOpen(key, true), title);
            SetOpen(key, open);
            return open;
        }

        // ── Apply and its results ──

        void DrawApply(ShapeTransferComponent comp, int ready, int enabled)
        {
            string why = enabled == 0 ? "No group is on." : ready == 0 ? "No group is ready: each needs a source renderer with shapes, and ticked shapes." : null;
            // Restore… at the left of the row (2.1.0, Docs/46: "a button on the bottom"); a plain button, the primary at the right.
            Rect line = GUILayoutUtility.GetRect(0f, 28f, GUILayout.ExpandWidth(true));
            var row = new RowCutter(line);
            Rect restore = row.Left(BaviGui.Fit(EditorStyles.miniButton, RestoreReview.ButtonContent.text, 16f));
            row.Left(4f);
            string restoreWhy = GroupTargets.AvatarRoot(comp) == null ? "The component is not under an avatar." : null;
            using (new EditorGUI.DisabledScope(restoreWhy != null))
                if (GUI.Button(BaviGui.Middle(restore, BaviGui.PlainButtonHeight), restoreWhy == null ? RestoreReview.ButtonContent : new GUIContent(RestoreReview.ButtonContent.text, restoreWhy), EditorStyles.miniButton))
                    _afterApply = () => RestoreAllGroups(comp);
            var shown = why != null ? new GUIContent(ApplyContent.text, why) : ApplyContent;
            using (new EditorGUI.DisabledScope(why != null))
                if (GUI.Button(row.Rest, shown, BaviGui.PrimaryButtonStyle)) _afterApply = () => ReviewThenApply(comp);
            _tutorial.Mark("build", row.Rest);
            _tutorial.Note("build", text: ToolGuides.ComponentApplyNote);
            // A line only when something is skipped: a button that runs every group needs no caption.
            string note = why ?? (ready == enabled ? null : $"{ready} of {enabled} groups ready; the others are skipped (point at their header to see why).");
            if (note != null) BaviGui.ProblemLine(0f, note);
            EditorGUILayout.Space(4f);
        }

        /// <summary>
        /// What the component's last Apply All Groups Now wrote (<see cref="ComponentApply"/>): one row per mesh it changed,
        /// with Revert All on the card's header. The record is the component's, so it is still here after another object
        /// was selected (2.1.0).
        /// </summary>
        void DrawLastApply(ShapeTransferComponent comp)
        {
            ComponentApply.Record record = ComponentApply.For(comp);
            if (record == null) return;
            var rows = record.Entries.FindAll(e => e.Changed && e.Renderer != null);
            // A row whose renderer no longer shows what the apply wrote (a Restore, an Undo; 2.1.0) is dimmed, and Revert Last
            // Apply is greyed when none does: there is nothing to revert. The record is not changed.
            bool anyOnShow = rows.Exists(e => e.Renderer.sharedMesh == e.After);
            if (rows.Count == 0 && record.Failures.Count == 0 && record.Notes.Count == 0 && string.IsNullOrEmpty(record.Summary)) return;
            // 2.1.0, eleventh round (the owner: no counts in headers, "we do not need more clutter"): the title only. A failure is said in a word.
            string summary = record.Failures.Count > 0 ? "failed" : null;
            bool revertAll = false;
            bool open = BaviGui.BeginSection(IsOpen("LastApply", false), LastApplyTitle, summary, (ref RowCutter r) =>
            {
                if (rows.Count == 0) return;
                Rect b = r.Right(BaviGui.Fit(EditorStyles.miniButton, RevertAllContent.text, 12f));
                using (new EditorGUI.DisabledScope(!anyOnShow))
                    if (GUI.Button(BaviGui.Middle(b, BaviGui.LineHeight), RevertAllContent, EditorStyles.miniButton)) revertAll = true;
            }, null, summary != null);   // "failed": a problem, in the warning colour
            SetOpen("LastApply", open);
            if (open)
            {
                foreach (string failure in record.Failures)
                    EditorGUILayout.LabelField(failure, BaviGui.Tinted(BaviGui.WrappedDimMiniStyle, BaviGui.ErrorText));
                // What ran other than asked (2.1.0, M-2): a ticked shape not on its source, a group that did not run. Not a failure.
                foreach (string note in record.Notes)
                    EditorGUILayout.LabelField(note, BaviGui.Tinted(BaviGui.WrappedDimMiniStyle, BaviGui.WarningText));
                if (rows.Count > 0)
                    _resultList.Draw(rows.Count, null, (r, i) =>
                    {
                        ComponentApply.Entry e = rows[i];
                        BaviGui.DrawRowBackground(r, false);
                        var row = new RowCutter(new Rect(r.x + 4f, r.y, r.width - 8f, r.height));
                        Rect menu = row.Right(18f);
                        string file = string.IsNullOrEmpty(e.AfterPath) ? string.Empty : System.IO.Path.GetFileNameWithoutExtension(e.AfterPath);
                        Rect note = row.Right(Mathf.Min(BaviGui.Fit(BaviGui.DimMiniRightStyle, file, 2f), row.Width * 0.4f));
                        bool gone = e.Renderer.sharedMesh != e.After;
                        BaviGui.FittedLabel(BaviGui.Middle(row.Rest, BaviGui.LineHeight), e.Renderer.name, gone ? DimRowName : BaviGui.RowNameStyle,
                            gone ? e.Renderer.name + ": no longer shown; the renderer now uses another mesh (after a Restore or an Undo)" : e.Renderer.name);
                        BaviGui.FittedLabel(BaviGui.Middle(note, BaviGui.LineHeight), file, BaviGui.DimMiniRightStyle, e.AfterPath);
                        if (BaviGui.RowMenuButton(menu)) ShowResultMenu(comp, e);
                    });
            }
            BaviGui.EndSection(open);
            if (revertAll) _afterApply = () => RevertAll(comp);
        }

        static GUIStyle _dimRowName;
        static GUIStyle DimRowName => _dimRowName ??= new GUIStyle(BaviGui.RowNameStyle) { normal = { textColor = BaviGui.DimText } };

        void ShowResultMenu(ShapeTransferComponent comp, ComponentApply.Entry entry) =>
            ObjectRowMenus.ShowWrittenMesh(entry.Renderer, entry.After, () =>
            {
                ComponentApply.RevertOne(comp, entry.Renderer);
                _hierarchyVersion++;
                Repaint();
            });
    }
}
#endif
