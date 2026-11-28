using System;
using System.Collections.Generic;
using System.Reflection;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// COPY TO COMPONENT (2.0.108, the owner: "an option to copy the settings to a component group for a non-destructive
    /// approach"). A review before anything is written: which component and group, what is copied, what differs from an
    /// existing group, what is not copied and why. Copy writes the group (one Undo step); the group runs at upload, and
    /// nothing is written to a mesh now.
    ///
    /// | Copied | Into the group |
    /// |---|---|
    /// | The source mesh | sourceRenderer |
    /// | The ticked shapes | blendShapes, × 1 each; globalMultiplier 1 |
    /// | Active shapes (2.1.0): the source's and the targets' | heldShapes, targetActiveShapes |
    /// | The ticked target meshes | targetMode Manual, these meshes (the owner: the exact meshes compared) |
    /// | The mask | overrideMask, maskName, maskInvert, maskSkipMissing |
    /// | Replace existing shapes and every setting of <see cref="GroupSettings.All"/> | by name |
    ///
    /// | Not copied | Why |
    /// |---|---|
    /// | Skip empty shapes, its threshold, the save folder | The component's own, for every group |
    /// | A target tagged EditorOnly | The build skips it |
    ///
    /// 2.1.0, ninth round (the owner: it "looks out of place", and should go "through the toggle setup as well as a
    /// optional step… nearly a one click solution with optional settings"): Name &amp; Location (the group's name; New group
    /// or Replace a group only when the component has groups; the component only when the avatar has several; what is not
    /// copied, Revert first and a replaced group's changes only when they apply) and the Toggle card both setups share
    /// (<see cref="ToggleCard"/>: On when VRCFury is there and a shape has no toggle yet), then Cancel and Copy, the bar
    /// saying what Copy does. 2.1.0, eleventh round: the owner found What it copies "mostly redundant" and Where unclear.
    /// Copy writes the group and the toggles as one Undo step (<see cref="CopyWithToggles"/>).
    /// </summary>
    internal sealed class CopyToComponentWindow : EditorWindow
    {
        /// <summary>What the Advanced Shape Transfer window copies, as it stands.</summary>
        internal sealed class Draft
        {
            public GameObject Root;
            public SkinnedMeshRenderer Source;
            public readonly List<string> Shapes = new List<string>();
            public readonly HashSet<string> Inverted = new HashSet<string>();   // Transfer Inverted (version 9): of Shapes
            public readonly List<SkinnedMeshRenderer> Targets = new List<SkinnedMeshRenderer>();
            // 2.1.0: the window's meshes left out (unticked, or ✕ in the viewer): not copied, named in the review.
            public readonly List<SkinnedMeshRenderer> LeftOut = new List<SkinnedMeshRenderer>();
            public HeldShape[] Held = new HeldShape[0];   // 2.1.0: the source's active shapes
            public TargetActiveShape[] TargetActive = new TargetActiveShape[0];   // 2.1.0: the targets' active shapes
            public bool FromScene;   // 2.1.0, eleventh round: Active shapes from the scene
            public bool ShrinkByName = true, ShrinkByShape = true;   // 2026-11-24: Auto's Shrink keys ▸ Name, Shape
            public string MaskName;
            public bool MaskInvert, MaskSkip, OverrideExisting;
            public readonly Dictionary<string, object> Settings = new Dictionary<string, object>();   // by group field name
            public ShapeTransferSettings WindowSettings;
            public string MaskWords;
            public string GenerationNote;                                     // set when Generated was made with other settings
            public readonly List<SkinnedMeshRenderer> Written = new List<SkinnedMeshRenderer>();   // showing a mesh the window wrote
            public Action<List<SkinnedMeshRenderer>> Revert;
            public Action<string> Done;
            /// <summary>The window's draft as it stands now: the review shows and copies what the window holds (a review: a snapshot went stale).</summary>
            public Func<Draft> Rebuild;
        }

        Draft _draft;
        ShapeTransferComponent _component;
        int _group;           // -1: a new group
        string _newName;
        bool _revert = true;
        Vector2 _scroll;
        // 2.1.0, ninth round: the toggle step; eleventh round: the card both setups share (ToggleCard).
        readonly ToggleCard _toggle = new ToggleCard();
        HashSet<string> _toggled = new HashSet<string>();
        double _toggledAt = double.MinValue;

        const string Prefs = "BaviCopyToComponent_";
        // 2.1.0, eleventh round (the owner: "a more intuitive label like 'Name & Location'"; What it copies "seems mostly
        // redundant adding unnecessary lines"): one card for the group, the toggle card, and only the lines that matter.
        // "Name" (a critic: no location is picked here; the bar says where it goes). Shape Toggle Setup's card also picks the body.
        static readonly GUIContent PlaceTitle = new GUIContent("Name", "Name of the transfer group added to the component shown in the bar.");
        static readonly GUIContent ComponentContent = new GUIContent("Component", "Select which Advanced Shape Transfer component on this avatar receives the group.");
        static readonly GUIContent GroupContent = new GUIContent("Group", "Create a new group or replace the source, shapes, meshes, mask, and settings of an existing group.");
        static readonly GUIContent[] GroupModes =
        {
            new GUIContent("New Group", "Add a group to the component"),
            new GUIContent("Replace a Group", "Replace an existing group's source, shapes, meshes, mask and settings"),
        };
        static readonly GUIContent ReplaceContent = new GUIContent("Replaces", "Existing group to overwrite with the copied settings (groups matching this source appear first).");
        static readonly GUIContent NameContent = new GUIContent("Group name", "The new group's name");
        static readonly GUIContent DiffersTitle = new GUIContent("Changes to the group", "Shows changes between the existing group's values and the new values from this window.");
        static readonly GUIContent NotCopiedContent = new GUIContent("Not copied", "Lists items or settings that cannot be copied into the group and why.");
        static readonly GUIContent RevertContent = new GUIContent("Revert first",
            "Puts each renderer this window wrote back on the mesh it had before this window's Apply (no file is deleted), so the upload group starts from the mesh the renderer shows.");

        internal static void Show(Draft draft)
        {
            foreach (CopyToComponentWindow open in Resources.FindObjectsOfTypeAll<CopyToComponentWindow>()) open.Close();   // one review at a time
            var window = CreateInstance<CopyToComponentWindow>();
            window.titleContent = new GUIContent("Copy to Component");
            window._draft = draft;
            window._component = FindComponents(draft).Length > 0 ? FindComponents(draft)[0] : null;
            window._group = -1;
            // The same name form as Shape Toggle Setup's ("Body: Smile", a critic).
            window._newName = draft.Source != null && draft.Shapes.Count > 0 ? ShapeToggleSetup.GroupName(draft.Source, new List<string>(draft.Shapes))
                : draft.Source != null ? draft.Source.name : "Group";
            window._revert = draft.Written.Count > 0;
            // The toggle starts On when it has something to make: VRCFury is there and a shape has no toggle yet
            // (the owner: a second group for a shape that is toggled already needs no new toggle).
            window.RefreshToggled();
            window._toggle.On = VrcFuryToggles.Available && window.ShapesWithoutToggle().Count > 0;
            window.minSize = new Vector2(420f, 260f);
            WindowPlacement.ShowUtilityCentred(window, new Vector2(500f, 330f));   // 2.1.0: it opened in the screen's top-left corner, as the Apply review did
        }

        /// <summary>The shapes a VRCFury toggle on the avatar sets already (read again at most once a second).</summary>
        void RefreshToggled()
        {
            if (EditorApplication.timeSinceStartup - _toggledAt < 1.0) return;
            _toggledAt = EditorApplication.timeSinceStartup;
            GameObject avatar = AvatarOf(_draft);
            _toggled = avatar != null && VrcFuryToggles.Available ? VrcFuryToggles.ShapesWithToggles(avatar) : new HashSet<string>();
        }

        List<string> ShapesWithoutToggle()
        {
            var list = new List<string>();
            foreach (string s in _draft.Shapes) if (!_toggled.Contains(s)) list.Add(s);
            return list;
        }

        void OnGUI()
        {
            if (_draft == null)
            {
                Close();
                return;
            }
            if (Event.current.type == EventType.Layout)
            {
                if (_draft.Rebuild != null)
                {
                    Draft fresh = _draft.Rebuild();
                    if (fresh != null) _draft = fresh;
                }
                RefreshToggled();
            }
            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = BaviGui.LabelColumnWidth();   // the shared column (a critic: 110 px here, 160 in the setup)
            BaviGui.ResetRows("CopyToComponent");
            try
            {
                const float bar = 30f;
                GUILayout.BeginArea(new Rect(0f, 0f, position.width, Mathf.Max(0f, position.height - bar)));
                _scroll = EditorGUILayout.BeginScrollView(_scroll);
                EditorGUILayout.BeginVertical(PageStyle);
                DrawPlace();
                _toggle.Draw(_draft.Shapes);
                EditorGUILayout.EndVertical();
                EditorGUILayout.EndScrollView();
                GUILayout.EndArea();
                DrawBar(new Rect(0f, position.height - bar, position.width, bar));
            }
            finally
            {
                EditorGUIUtility.labelWidth = labelWidth;
            }
        }

        static GUIStyle _page;
        static GUIStyle PageStyle => _page ??= new GUIStyle { padding = new RectOffset(6, 6, 6, 2) };

        bool Replacing => _group >= 0 && _component != null && _group < _component.groups.Length;

        // ── Name & Location ──

        void DrawPlace()
        {
            BaviGui.BeginFixedSection(PlaceTitle);
            float column = EditorGUIUtility.labelWidth;
            ShapeTransferComponent[] components = FindComponents(_draft);
            if (_component == null && components.Length > 0) _component = components[0];
            // The component only when there is a choice: one is used as it is, none is made (the bar says so).
            if (components.Length > 1)
            {
                RowCutter row = BaviGui.LabelRow(ComponentContent, column);
                var names = new string[components.Length];
                for (int c = 0; c < components.Length; c++)
                    names[c] = $"{components[c].name} · {components[c].groups.Length} {(components[c].groups.Length == 1 ? "group" : "groups")}";
                int at = Mathf.Max(0, System.Array.IndexOf(components, _component));
                int picked = EditorGUI.Popup(BaviGui.Middle(row.Rest, BaviGui.LineHeight), at, names);
                if (components[picked] != _component)
                {
                    _component = components[picked];
                    _group = -1;
                }
            }

            // New group, or replace one: the list of groups only when replacing.
            bool canReplace = _component != null && _component.groups.Length > 0;
            if (canReplace)
            {
                RowCutter row = BaviGui.LabelRow(GroupContent, column);
                int mode = BaviGui.Segments(row.Rest, Replacing ? 1 : 0, GroupModes, new[] { true, true });
                if (mode == 0) _group = -1;
                else if (_group < 0) _group = FirstReplaceable();
            }
            else _group = -1;

            if (Replacing)
            {
                RowCutter row = BaviGui.LabelRow(ReplaceContent, column);
                var labels = new List<string>();
                var indices = new List<int>();
                for (int pass = 0; pass < 2; pass++)
                    for (int g = 0; g < _component.groups.Length; g++)
                    {
                        TransferGroup group = _component.groups[g];
                        if ((group.sourceRenderer == _draft.Source) != (pass == 0)) continue;
                        labels.Add(group.groupName + (Differences(group).Count == 0 ? " (same settings)" : ""));
                        indices.Add(g);
                    }
                int shown = Mathf.Max(0, indices.IndexOf(_group));
                _group = indices[EditorGUI.Popup(BaviGui.Middle(row.Rest, BaviGui.LineHeight), shown, labels.ToArray())];
            }
            else
            {
                RowCutter row = BaviGui.LabelRow(NameContent, column);
                _newName = EditorGUI.TextField(BaviGui.Middle(row.Rest, BaviGui.LineHeight), _newName);
            }

            // Only what needs a word: what is not copied, Revert first.
            foreach (string reason in NotCopied())
            {
                RowCutter row = BaviGui.LabelRow(NotCopiedContent, column);
                BaviGui.FittedLabel(BaviGui.Middle(row.Rest, BaviGui.LineHeight), reason, BaviGui.Tinted(EditorStyles.label, BaviGui.WarningText), reason);
            }
            if (_draft.Written.Count > 0) _revert = SettingRows.SwitchRow(RevertContent, _revert);
            // Replacing: what changes in that group, folded.
            if (Replacing)
            {
                List<string> differs = Differences(_component.groups[_group]);
                if (differs.Count > 0)
                {
                    if (BaviGui.BeginBox(DiffersTitle, null, Prefs + "Differs", openByDefault: false))
                        foreach (string d in differs)
                        {
                            RowCutter row = BaviGui.LabelRow(GUIContent.none, column);
                            BaviGui.FittedLabel(BaviGui.Middle(row.Rest, BaviGui.LineHeight), d, EditorStyles.label, d);
                        }
                    BaviGui.EndGroup();
                }
            }
            BaviGui.EndSection(true);
        }

        /// <summary>The group a switch to Replace picks first: one with this source, else the first.</summary>
        int FirstReplaceable()
        {
            for (int g = 0; g < _component.groups.Length; g++) if (_component.groups[g].sourceRenderer == _draft.Source) return g;
            return 0;
        }

        ShapeToggleSetup.Options ToggleOptions() => _toggle.Options();

        // ── Cancel, Copy ──

        void DrawBar(Rect bar)
        {
            bool can = AvatarOf(_draft) != null && _draft.Source != null && _draft.Shapes.Count > 0 && _draft.Targets.Count > 0;
            string blocker = AvatarOf(_draft) == null || _draft.Source == null ? "Pick the source in Meshes first."
                : _draft.Shapes.Count == 0 ? "Tick the shapes first." : _draft.Targets.Count == 0 ? "Tick the target meshes first." : null;
            int clicked = BaviGui.RunBar(bar, new[] { new GUIContent("Cancel"), new GUIContent("Copy", "Saves the group and toggles without modifying any mesh files. Press Ctrl+Z to undo all changes.") },
                new[] { true, can }, 1, blocker ?? Plan(), BaviGui.StatusKind.Waiting);
            if (clicked == 0) Close();
            else if (clicked == 1)
            {
                Copy();
                Close();
            }
        }

        /// <summary>What Copy does, in one line: where the group goes, the toggles by their menu path, and that no mesh is written.</summary>
        string Plan()
        {
            GameObject avatar = AvatarOf(_draft);
            string where = Replacing ? $"Replaces the group '{_component.groups[_group].groupName}'"
                : _component != null ? $"Adds a group to {_component.name}"
                : $"Adds the component and a group under {(avatar != null ? avatar.name : "the avatar")}";
            string toggles = _toggle.Plan(_draft.Shapes, _toggled);
            return $"{where}{(toggles != null ? ", and " + toggles : "")}. No mesh is written now.";
        }

        /// <summary>
        /// The avatar the copy is for: the one the source mesh belongs to (its descriptor, else its topmost object), as the
        /// upload finds it; else the target root's. A review found the copy looking only above the outfit, so a component on
        /// another object of the avatar was missed and a second one added to the outfit.
        /// </summary>
        static GameObject AvatarOf(Draft draft) =>
            AvatarRoots.Of(draft.Source != null ? draft.Source.transform : draft.Root != null ? draft.Root.transform : null);

        /// <summary>Every Shape Transfer component of the avatar (the upload runs each of them).</summary>
        internal static ShapeTransferComponent[] FindComponents(Draft draft)
        {
            GameObject avatar = AvatarOf(draft);
            return avatar != null ? avatar.GetComponentsInChildren<ShapeTransferComponent>(true) : new ShapeTransferComponent[0];
        }

        /// <summary>Why something of the window's is not copied.</summary>
        List<string> NotCopied()
        {
            var reasons = new List<string>();
            if (_component != null && (_component.stripEmptyShapes != _draft.WindowSettings.StripEmptyShapes
                                       || !Mathf.Approximately(_component.emptyThreshold, _draft.WindowSettings.EmptyThreshold)))
                reasons.Add("Skip empty shapes: the component's own, for every group; the build uses the component's value.");
            int editorOnly = 0;
            foreach (SkinnedMeshRenderer t in _draft.Targets) if (t != null && t.gameObject.CompareTag("EditorOnly")) editorOnly++;
            if (editorOnly > 0) reasons.Add($"{editorOnly} EditorOnly {(editorOnly == 1 ? "mesh" : "meshes")}: the build skips them.");
            if (_group >= 0 && _component != null && _group < _component.groups.Length)
            {
                TransferGroup group = _component.groups[_group];
                bool scaled = !Mathf.Approximately(group.globalMultiplier, 1f);
                foreach (BlendShapeEntry e in group.blendShapes ?? new BlendShapeEntry[0]) scaled |= e != null && !Mathf.Approximately(e.multiplier, 1f);
                if (scaled) reasons.Add("The group's × on its shapes: set to 1, so the build makes what you compared.");
            }
            if (!string.IsNullOrEmpty(_draft.GenerationNote)) reasons.Add(_draft.GenerationNote);
            return reasons;
        }

        /// <summary>An existing group against the window: settings (by the window's names), shapes, meshes, the source.</summary>
        List<string> Differences(TransferGroup group)
        {
            var list = new List<string>();
            if (_component == null) return list;
            ShapeTransferSettings groupSettings = ShapeTransferSettings.FromComponentGroup(_component, group);
            string groupMask = !group.overrideMask || string.IsNullOrEmpty(group.maskName) ? "none"
                : group.maskName + (group.maskInvert ? " (inverted)" : "") + (group.maskSkipMissing ? ", skipping meshes without it" : "");
            foreach (string d in ShapeTransferWindow.SettingDifferences(groupSettings, _draft.WindowSettings, groupMask, _draft.MaskWords))
                if (!d.StartsWith("Skip empty shapes", StringComparison.Ordinal)) list.Add(d);
            if (group.sourceRenderer != _draft.Source) list.Add($"Source {(group.sourceRenderer != null ? group.sourceRenderer.name : "none")} → {(_draft.Source != null ? _draft.Source.name : "none")}");
            var had = new HashSet<string>();
            foreach (BlendShapeEntry e in group.blendShapes ?? new BlendShapeEntry[0]) if (e != null && !string.IsNullOrEmpty(e.name)) had.Add(e.name);
            int added = 0, removed = 0;
            foreach (string s in _draft.Shapes) if (!had.Contains(s)) added++;
            foreach (string s in had) if (!_draft.Shapes.Contains(s)) removed++;
            if (added + removed > 0) list.Add($"Shapes +{added} / −{removed}");
            // Transfer Inverted (version 9): a shape that turns inverted, or back.
            var wasInverted = new HashSet<string>();
            foreach (BlendShapeEntry e in group.blendShapes ?? new BlendShapeEntry[0]) if (e != null && e.inverted && !string.IsNullOrEmpty(e.name)) wasInverted.Add(e.name);
            var nowInverted = new List<string>();
            foreach (string s in _draft.Shapes) if (_draft.Inverted.Contains(s) && !wasInverted.Contains(s)) nowInverted.Add(s);
            var notInverted = new List<string>();
            foreach (string s in wasInverted) if (_draft.Shapes.Contains(s) && !_draft.Inverted.Contains(s)) notInverted.Add(s);
            if (nowInverted.Count > 0) list.Add("Inverted: " + string.Join(", ", nowInverted));
            if (notInverted.Count > 0) list.Add("No longer inverted: " + string.Join(", ", notInverted));
            if (group.activeFromScene != _draft.FromScene)
                list.Add($"Active Shapes {(group.activeFromScene ? "Auto" : "Manual")} → {(_draft.FromScene ? "Auto" : "Manual")}");
            if (_draft.FromScene && group.shrinkByName != _draft.ShrinkByName)
                list.Add($"Shrink keys by name {(group.shrinkByName ? "On" : "Off")} → {(_draft.ShrinkByName ? "On" : "Off")}");
            if (_draft.FromScene && group.shrinkByShape != _draft.ShrinkByShape)
                list.Add($"Shrink keys by shape {(group.shrinkByShape ? "On" : "Off")} → {(_draft.ShrinkByShape ? "On" : "Off")}");
            if (!_draft.FromScene && HeldWords(group.heldShapes) != HeldWords(_draft.Held))
                list.Add($"Active on the source {HeldWords(group.heldShapes)} → {HeldWords(_draft.Held)}");
            if (!_draft.FromScene && TargetKey(group.targetActiveShapes) != TargetKey(_draft.TargetActive))
                list.Add($"Active on the targets {TargetWords(group.targetActiveShapes)} → {TargetWords(_draft.TargetActive)}");
            if (group.targetMode != TargetMode.ManualAndRegex || !string.IsNullOrEmpty(group.targetRegex)
                || !new HashSet<SkinnedMeshRenderer>(group.manualTargets ?? new SkinnedMeshRenderer[0]).SetEquals(_draft.Targets))
                list.Add($"Target meshes → these {_draft.Targets.Count}");
            if (!group.enabled) list.Add("The group is Off: it stays Off");
            return list;
        }

        /// <summary>The targets' active shapes in words: "none", or "3 rows".</summary>
        static string TargetWords(TargetActiveShape[] rows)
        {
            int n = 0;
            foreach (TargetActiveShape t in rows ?? new TargetActiveShape[0]) if (t != null && !string.IsNullOrEmpty(t.name)) n++;
            return n == 0 ? "none" : n == 1 ? "1 shape" : $"{n} shapes";
        }

        /// <summary>The targets' active shapes as one string, to tell two lists apart.</summary>
        static string TargetKey(TargetActiveShape[] rows)
        {
            var parts = new List<string>();
            foreach (TargetActiveShape t in rows ?? new TargetActiveShape[0])
                if (t != null) parts.Add($"{(t.renderer != null ? t.renderer.GetInstanceID() : 0)}:{t.name}={t.weight:R}");
            parts.Sort(System.StringComparer.Ordinal);
            return string.Join(";", parts);
        }

        /// <summary>Held shapes in words: "none", or "Heels 100, Chest 40".</summary>
        static string HeldWords(HeldShape[] held)
        {
            var parts = new List<string>();
            foreach (HeldShape h in held ?? new HeldShape[0]) if (h != null && !string.IsNullOrEmpty(h.name)) parts.Add($"{h.name} {h.weight:0.##}");
            return parts.Count == 0 ? "none" : string.Join(", ", parts);
        }

        void Copy()
        {
            if (_draft.Rebuild != null) _draft = _draft.Rebuild() ?? _draft;   // what the window holds as Copy is pressed
            if (_draft.Revert != null && _revert && _draft.Written.Count > 0) _draft.Revert(_draft.Written);
            TransferGroup group = CopyWithToggles(_draft, _component, _group, _newName, ToggleOptions(),
                out ShapeTransferComponent comp, out ShapeToggleSetup.Result toggles, out List<string> back);
            string done = $"Copied to group '{group.groupName}' on {comp.name}";
            if (toggles.TogglesMade.Count > 0) done += toggles.TogglesMade.Count == 1 ? " with 1 toggle" : $" with {toggles.TogglesMade.Count} toggles";
            done += ". It runs at upload; nothing is written now.";
            if (back.Count > 0)
            {
                done += " The group reads back differently: " + string.Join(", ", back) + ".";
                Debug.LogWarning("[Shape Transfer] " + done);
            }
            if (toggles.TogglesMade.Count > 0 || toggles.TogglesFound.Count > 0) Debug.Log(toggles.Line());
            _draft.Done?.Invoke(done);
            Selection.activeObject = comp;
        }

        /// <summary>
        /// The whole copy as one Undo step (2.1.0, ninth round): the component when the avatar has none (an object of its own
        /// under the avatar, as Shape Toggle Setup makes it), the group (<see cref="CopyInto"/>), then the VRCFury toggles
        /// of <paramref name="toggleOptions"/> for its shapes (a shape that has one already keeps it).
        /// </summary>
        internal static TransferGroup CopyWithToggles(Draft draft, ShapeTransferComponent comp, int groupIndex, string newName,
            ShapeToggleSetup.Options toggleOptions, out ShapeTransferComponent into, out ShapeToggleSetup.Result toggles, out List<string> readBack)
        {
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Copy to Component");
            int undoGroup = Undo.GetCurrentGroup();
            GameObject avatar = AvatarOf(draft);
            if (comp == null)
            {
                // Never a second component: the avatar's first, when it has one (as Shape Toggle Setup does).
                ShapeTransferComponent[] found = FindComponents(draft);
                if (found.Length > 0) comp = found[0];
            }
            if (comp == null)
            {
                // As Shape Toggle Setup does: an object of its own under the avatar's root.
                var holder = new GameObject(ShapeToggleSetup.ComponentObjectName);
                Undo.RegisterCreatedObjectUndo(holder, "Copy to Component");
                holder.transform.SetParent(avatar.transform, false);
                comp = holder.AddComponent<ShapeTransferComponent>();
                comp.groups = new TransferGroup[0];
                // Nothing shares a component that is made now: it takes the window's Skip empty shapes.
                comp.stripEmptyShapes = draft.WindowSettings.StripEmptyShapes;
                comp.emptyThreshold = draft.WindowSettings.EmptyThreshold;
            }
            TransferGroup group = CopyInto(draft, comp, groupIndex, newName, out readBack);
            toggles = new ShapeToggleSetup.Result { Component = comp };
            if (toggleOptions != null && toggleOptions.MakeToggles && draft.Shapes.Count > 0)
                ShapeToggleSetup.Toggles(avatar, draft.Shapes, toggleOptions, toggles);
            Undo.CollapseUndoOperations(undoGroup);
            into = comp;
            return group;
        }

        /// <summary>
        /// Writes <paramref name="draft"/> into group <paramref name="groupIndex"/> of <paramref name="comp"/> (a new group
        /// named <paramref name="newName"/> when it is −1), with Undo; <paramref name="readBack"/> lists any setting the group
        /// reads back differently from the window (the round trip; empty when it is exact).
        /// </summary>
        internal static TransferGroup CopyInto(Draft draft, ShapeTransferComponent comp, int groupIndex, string newName, out List<string> readBack)
        {
            ShapeTransferUpgrade.Apply(comp, recordUndo: true);
            Undo.RecordObject(comp, "Copy to Component");
            TransferGroup group;
            if (groupIndex >= 0 && groupIndex < comp.groups.Length) group = comp.groups[groupIndex];
            else
            {
                group = new TransferGroup { groupName = string.IsNullOrWhiteSpace(newName) ? "New Group" : newName.Trim() };
                var list = new List<TransferGroup>(comp.groups) { group };
                comp.groups = list.ToArray();
            }
            if (groupIndex < 0) group.enabled = true;   // an existing group keeps its On / Off
            group.sourceRenderer = draft.Source;
            // The exact meshes compared; an existing group's listed meshes outside the window's target root are kept.
            var targets = new List<SkinnedMeshRenderer>(draft.Targets);
            if (groupIndex >= 0 && draft.Root != null && group.targetMode != TargetMode.All)
                foreach (SkinnedMeshRenderer r in group.manualTargets ?? new SkinnedMeshRenderer[0])
                    if (r != null && !r.transform.IsChildOf(draft.Root.transform) && !targets.Contains(r)) targets.Add(r);
            group.targetMode = TargetMode.ManualAndRegex;
            group.targetRegex = "";
            group.manualTargets = targets.ToArray();
            var shapes = new List<BlendShapeEntry>();
            foreach (string s in draft.Shapes) shapes.Add(new BlendShapeEntry(s, 1f) { inverted = draft.Inverted.Contains(s) });
            group.blendShapes = shapes.ToArray();
            var held = new List<HeldShape>();
            foreach (HeldShape h in draft.Held ?? new HeldShape[0]) if (h != null) held.Add(new HeldShape(h.name, h.weight));
            group.heldShapes = held.ToArray();
            var targetActive = new List<TargetActiveShape>();
            foreach (TargetActiveShape t in draft.TargetActive ?? new TargetActiveShape[0])
                if (t != null) targetActive.Add(new TargetActiveShape(t.renderer, t.name, t.weight));
            // A mesh kept from the existing group (outside the window's root) keeps its own rows (a review: they were lost).
            foreach (TargetActiveShape t in group.targetActiveShapes ?? new TargetActiveShape[0])
                if (t != null && t.renderer != null && targets.Contains(t.renderer) && !draft.Targets.Contains(t.renderer))
                    targetActive.Add(new TargetActiveShape(t.renderer, t.name, t.weight));
            group.targetActiveShapes = targetActive.ToArray();
            group.activeFromScene = draft.FromScene;   // 2.1.0, eleventh round
            group.shrinkByName = draft.ShrinkByName;   // 2026-11-24
            group.shrinkByShape = draft.ShrinkByShape;
            group.globalMultiplier = 1f;
            group.overrideExistingBlendshapes = draft.OverrideExisting;
            group.overrideMask = !string.IsNullOrEmpty(draft.MaskName);
            group.maskName = draft.MaskName ?? "";
            group.maskInvert = draft.MaskInvert;
            group.maskSkipMissing = draft.MaskSkip;
            foreach (string name in GroupSettings.All())
            {
                FieldInfo f = typeof(TransferGroup).GetField(name, BindingFlags.Public | BindingFlags.Instance);
                if (f != null && draft.Settings.TryGetValue(name, out object value)) f.SetValue(group, value);
            }
            PrefabUtility.RecordPrefabInstancePropertyModifications(comp);
            EditorUtility.SetDirty(comp);
            readBack = new List<string>();
            foreach (string d in ShapeTransferWindow.SettingDifferences(ShapeTransferSettings.FromComponentGroup(comp, group), draft.WindowSettings, "", ""))
                if (!d.StartsWith("Skip empty shapes", StringComparison.Ordinal)) readBack.Add(d);
            return group;
        }
    }
}
