#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Text;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// The component inspector's groups: a "Groups" heading, then one card per group, drawn with the shared card
    /// (2.0.95; it was a hand-drawn section inside a Groups card, one border deeper than everything else).
    /// </summary>
    public partial class ShapeTransferComponentInspector
    {
        /// <summary>What the inspector remembers about a group between draws. Never the group's data: that is read every draw.</summary>
        sealed class GroupView
        {
            public Rect HeaderRect;
            // 2.1.0: the shapes on while measuring (source and targets), the box shared with the window and Weight Transfer.
            public readonly ActiveShapesBox Active = new ActiveShapesBox(Prefs + "GroupActiveListLimit");
            // 2.1.0, ninth round: the targets under their outfits (the owner: "one big list instead of identifying it as one
            // outfit/prefab based upon hierarchy"), as the window's Meshes and Active shapes list them.
            public readonly OutfitHeadings Outfits = new OutfitHeadings();
            public readonly FixedList Targets = new FixedList(Prefs + "GroupTargetListLimit", 5)
            {
                Selectable = true,
                EmptyText = "No mesh: pick a source, or add meshes below.",
                NoMatchText = "No mesh matches the search.",
            };
            public readonly FixedList Shapes = new FixedList(Prefs + "GroupShapeListLimit", 8)
            {
                Selectable = true,
                EmptyText = "The source renderer has no shapes.",
                NoMatchText = "No shape matches the search.",
            };
            public readonly FixedList Bones = new FixedList(Prefs + "BoneListLimit", 4) { Searchable = false };
            public string TargetKey;
            public List<GroupTargetRow> TargetRows = new List<GroupTargetRow>();
            public string MaskKey;
            public List<TransferMaskCatalog.MaskEntry> MaskCatalog = new List<TransferMaskCatalog.MaskEntry>();
            public Mesh ShapesOf;
            public int ShapesCount = -1;
            public string[] ShapeNames = Array.Empty<string>();
        }

        readonly List<GroupView> _views = new List<GroupView>();

        static readonly GUIContent GroupsTitle = new GUIContent("Groups", "Each group transfers its own shapes from its own source onto its own targets");
        static readonly GUIContent AddGroupContent = new GUIContent("+ Group", "Add a new group with the default settings. To start from a group's settings, use its ⋮ ▸ Duplicate.");
        static readonly GUIContent ShapeTogglesContent = new GUIContent("+ Shape Toggles…",
            "Select the source body and blendshapes to create a transfer group for the outfit along with VRCFury toggles.");

        static SkinnedMeshRenderer FirstSource(ShapeTransferComponent comp)
        {
            if (comp.groups != null)
                foreach (TransferGroup g in comp.groups)
                    if (g != null && g.sourceRenderer != null) return g.sourceRenderer;
            return null;
        }
        static readonly GUIContent EnabledContent = new GUIContent(string.Empty, "On: the build and Apply All Groups Now run this group. Off: they skip it.");
        static readonly GUIContent SourceContent = new GUIContent("Source renderer", "The skinned mesh whose blendshapes this group transfers. It is never modified.");
        static readonly GUIContent TargetsContent = new GUIContent("Targets",
            "Target meshes updated by this group.\n\nAll meshes under the avatar: includes every " +
            "skinned mesh except the source, EditorOnly objects, and excluded meshes.\n\nChosen Meshes " +
            "and a Name Pattern: includes meshes matching the pattern plus manually added meshes.");
        static readonly GUIContent PreviewContent = new GUIContent("Preview",
            "Open this group in Advanced Shape Transfer with its source, targets, shapes, and settings to preview or generate it.");
        static readonly GUIContent ShapesContent = new GUIContent("Shapes to Transfer",
            "The source's shapes this group transfers, each with its own multiplier (×, 0 to 3). With none ticked the group is skipped.");
        static readonly GUIContent[] TargetModes =
        {
            new GUIContent("All Meshes Under the Avatar"),
            new GUIContent("Chosen Meshes and a Name Pattern"),
        };
        static readonly GUIContent PatternContent = new GUIContent("Name pattern",
            "Case-insensitive regular expression matching target mesh object names (for example, Body|Cloth_.*). Leave empty to use only manually added meshes.");
        static readonly GUIContent AddMeshesContent = new GUIContent("Add meshes",
            "Drop skinned meshes or an outfit's root here, or pick one: each skinned mesh under this avatar is added to this group's targets.");
        // 2.0.112 (the owner: "an exclusion based system … and give a drop field for it as well"). Before, a drop here
        // switched the group to Chosen meshes with only the meshes dropped.
        static readonly GUIContent ExcludeMeshesContent = new GUIContent("Exclude meshes",
            "Drop or select skinned meshes or outfit roots to exclude them from this group's targets. " +
            "Excluded meshes stay dimmed in the list; click ↺ to include one again or press Ctrl+Z to undo.");
        /// <summary>What Active shapes does in Advanced Shape Transfer (the window says the same).</summary>
        internal const string HeldTip = "Blendshapes held active during transfer while all other shapes stay at 0 (ignoring " +
            "Inspector values). Source shapes set the body pose the outfit was sculpted for (and " +
            "are not transferred); target shapes enable outfit fit keys. Shrink keys remain off.";
        static readonly GUIContent DeltaScaleContent = new GUIContent("Delta scale",
            "Scales displacement distance for all shapes in this group "
            + "(0.5 to 3; 1 = default).\n\nValues above 1 help loose outfits "
            + "keep up with outward body growth, but also amplify inward "
            + "shapes and can cause clipping—adjust in small increments.");
        static readonly GUIContent ReplaceContent = new GUIContent("Replace existing shapes",
            "On: a target shape with the same name as a transferred one is replaced. Off: the target keeps its own and that shape is skipped.");
        static readonly GUIContent GroupOutputContent = new GUIContent("Output", "Controls whether this group also writes blendshape normals in addition to vertex positions.");
        static GUIStyle _missingName, _excludedName, _times;
        static GUIStyle TimesStyle => _times ??= new GUIStyle(EditorStyles.label) { alignment = TextAnchor.MiddleCenter, padding = new RectOffset(0, 0, 0, 0), normal = { textColor = BaviGui.DimText } };
        static GUIStyle ExcludedNameStyle => _excludedName ??= new GUIStyle(BaviGui.RowNameStyle) { normal = { textColor = BaviGui.DimText } };
        static GUIStyle MissingNameStyle => _missingName ??= new GUIStyle(BaviGui.RowNameStyle) { fontStyle = FontStyle.Italic, normal = { textColor = BaviGui.DimText } };

        /// <summary>
        /// A group's fold states, kept for this editor session per component and group name (2.0.95: they were kept by
        /// the group's place in the list, or for every group at once, so opening one group's Own settings opened all).
        /// </summary>
        static string GroupKey(ShapeTransferComponent comp, SerializedProperty group, string part) =>
            "BaviShapeTransfer.Group." + comp.GetInstanceID() + "." + group.FindPropertyRelative("groupName").stringValue + "." + part;

        /// <summary>The box context of the component's own cards (Result, Last apply).</summary>
        internal const string ComponentBoxContext = "ShapeTransferComponent";

        /// <summary>
        /// The context a group's boxes remember their fold under: one per group name. 2.0.99 gave the settings' boxes one;
        /// Targets, Active shapes and Shapes to Transfer stayed under the component's, so folding one group's Targets folded
        /// every group's (2.1.0, the owner). The name, as <see cref="GroupKey"/>: a group keeps its folds when it moves.
        /// </summary>
        internal static string BoxContext(SerializedProperty group) =>
            ComponentBoxContext + ".Group." + group.FindPropertyRelative("groupName").stringValue;

        void DrawGroups(ShapeTransferComponent comp, SerializedProperty groups)
        {
            // 2.0.101 (the owner: "loose with unnecessary information … buttons that don't seem aligned or distinct"): no
            // "3 groups, 3 on" (each card shows its tick, and the master bar how many groups run), the help moved to the
            // master bar, and the two ways to add a group are one joined pair ending in the column of the cards' ⋮.
            BaviGui.Heading(GroupsTitle, (ref RowCutter r) =>
            {
                // 2.0.97: the shape toggle setup adds a group for the body's chosen shapes and their VRCFury toggles.
                int clicked = BaviGui.JoinedButtons(ref r, AddGroupContent, ShapeTogglesContent);
                if (clicked == 0) _afterApply = () => AddGroup(comp);
                if (clicked == 1) ShapeToggleSetupWindow.Open(FirstSource(comp), null);
            });
            if (groups.arraySize == 0) BaviGui.Note("No group: + Group adds one.");
            GameObject root = GroupTargets.AvatarRoot(comp);
            for (int g = 0; g < groups.arraySize; g++) DrawGroup(comp, root, groups, g);
        }

        void AddGroup(ShapeTransferComponent comp)
        {
            Modify(comp, "Add Transfer Group", c =>
            {
                var list = new List<TransferGroup>(c.groups ?? Array.Empty<TransferGroup>());
                // 2.1.0, twelfth round (the owner): a new group is blank, the defaults; Duplicate copies a group (2.0.99 copied
                // the last group's settings here).
                TransferGroup added = GroupFields.NewGroup(list.Count);
                list.Add(added);
                c.groups = list.ToArray();
            });
            _views.Add(new GroupView());
        }

        /// <summary>Why the build skips this group, or null when it runs (it may still skip single targets).</summary>
        static string GroupProblem(SerializedProperty group)
        {
            var source = group.FindPropertyRelative("sourceRenderer").objectReferenceValue as SkinnedMeshRenderer;
            if (source == null) return "no source";
            if (source.sharedMesh == null) return "the source has no mesh";
            bool noShapes = source.sharedMesh.blendShapeCount == 0;
            if (noShapes || TickedOnSource(group, source.sharedMesh) == 0)
            {
                // A chain (2.1.0, page 47, M-1): a group before this one may put its ticked shapes on its source.
                if (group.FindPropertyRelative("blendShapes").arraySize > 0 && RunsInAChain(group)) return null;
                return noShapes ? "the source has no shapes" : "no shapes ticked";
            }
            return null;
        }

        static ComponentApplyPlan _chainPlan;
        static int _chainPlanOf;
        static double _chainPlanAt = double.MinValue;

        /// <summary>
        /// Whether the group runs when the groups before it have written (<see cref="ComponentApplyPlan.Runs"/>). Asked only
        /// when its source lacks its ticked shapes now; the plan is kept for half a second, as headers ask it in every pass.
        /// </summary>
        static bool RunsInAChain(SerializedProperty group)
        {
            if (!(group.serializedObject.targetObject is ShapeTransferComponent comp)) return false;
            string path = group.propertyPath;   // groups.Array.data[3]
            int open = path.LastIndexOf('['), close = path.LastIndexOf(']');
            if (open < 0 || close <= open || !int.TryParse(path.Substring(open + 1, close - open - 1), out int index)) return false;
            double now = EditorApplication.timeSinceStartup;
            if (_chainPlan == null || _chainPlanOf != comp.GetInstanceID() || now - _chainPlanAt > 0.5)
            {
                _chainPlan = ComponentApplyPlan.For(comp);
                _chainPlanOf = comp.GetInstanceID();
                _chainPlanAt = now;
            }
            return _chainPlan.Runs(index);
        }

        /// <summary>
        /// The ticked shapes the source has (2.0.95: the header counted every entry, a shape the source no longer has
        /// too, so it said 27 where the list said 26, and a group of such entries passed as ready).
        /// </summary>
        static int TickedOnSource(SerializedProperty group, Mesh source)
        {
            if (source == null) return 0;
            var names = new HashSet<string>();
            for (int i = 0; i < source.blendShapeCount; i++) names.Add(source.GetBlendShapeName(i));
            // 2.1.0: an active source shape is not transferred, so it is not counted. A ticked shrink key is (2026-11-24); a
            // section marker is never listed.
            if (!group.FindPropertyRelative("activeFromScene").boolValue)   // from the scene, a ticked shape is never active
                foreach (BlendShapeActivation h in ActiveShapesBox.ReadSource(group.FindPropertyRelative("heldShapes"))) names.Remove(h.Name);
            names.RemoveWhere(ShrinkShapes.IsMarker);
            int count = 0;
            foreach (string name in ShapeTickList.IndexByName(group.FindPropertyRelative("blendShapes")).Keys)
                if (names.Contains(name)) count++;
            return count;
        }

        void DrawGroup(ShapeTransferComponent comp, GameObject root, SerializedProperty groups, int g)
        {
            SerializedProperty group = groups.GetArrayElementAtIndex(g);
            GroupView view = _views[g];
            SerializedProperty enabled = group.FindPropertyRelative("enabled");
            SerializedProperty name = group.FindPropertyRelative("groupName");
            var source = group.FindPropertyRelative("sourceRenderer").objectReferenceValue as SkinnedMeshRenderer;
            ResolveTargets(view, root, group, source);

            string openKey = GroupKey(comp, group, "Open");
            string title = string.IsNullOrEmpty(name.stringValue) ? "(unnamed group)" : name.stringValue;
            string summary = GroupSummary(group, view, enabled.boolValue, out bool problem);
            bool menuClicked = false, previewClicked = false;
            Color content = GUI.contentColor;
            if (!enabled.boolValue) GUI.contentColor = new Color(content.r, content.g, content.b, content.a * 0.6f);
            bool open = BaviGui.BeginSection(SessionState.GetBool(openKey, true), new GUIContent(title, title), summary,
                (ref RowCutter r) =>
                {
                    menuClicked = BaviGui.RowMenuButton(r.Right(18f), "Rename, duplicate, move, remove this group");
                    // 2.1.0, eleventh round (the owner: "a button in the group header that is labeled 'Preview' that opens a
                    // viewer or the advance transfer UI with the settings/selection").
                    r.Right(4f);
                    Rect preview = BaviGui.Middle(r.Right(BaviGui.Fit(EditorStyles.miniButton, PreviewContent.text, 12f)), BaviGui.LineHeight);
                    using (new EditorGUI.DisabledScope(source == null))
                        previewClicked = GUI.Button(preview, PreviewContent, EditorStyles.miniButton);
                    _tutorial.Mark(StepIn(g, "preview"), preview);
                },
                (ref RowCutter r) =>
                {
                    Rect box = BaviGui.Middle(r.Left(16f), 16f);
                    r.Left(2f);
                    EditorGUI.BeginProperty(box, GUIContent.none, enabled);
                    bool now = GUI.Toggle(box, enabled.boolValue, EnabledContent, EditorStyles.toggle);
                    if (now != enabled.boolValue) enabled.boolValue = now;
                    EditorGUI.EndProperty();
                }, problem);
            GUI.contentColor = content;
            if (Event.current.type == EventType.Repaint) view.HeaderRect = BaviGui.LastHeaderRect;
            SessionState.SetBool(openKey, open);
            if (menuClicked) ShowGroupMenu(comp, g, groups.arraySize, source, root);
            if (previewClicked)
            {
                TransferGroup picked = comp.groups[g];
                EditorApplication.delayCall += () => ShapeTransferWindow.OpenGroup(comp, picked, root);   // a window opens after the pass
            }

            if (open)
            {
                // A group that is off is drawn faded, as the Mesh Editor fades a mesh edits do not reach:
                // its settings can still be changed.
                Color color = GUI.color;
                if (!enabled.boolValue) GUI.color = new Color(color.r, color.g, color.b, color.a * 0.6f);
                // The header says "skipped"; why, once, here (a problem line: Docs/37 rule 6).
                _tutorial.Note(StepIn(g, "preview"));   // under the header, its arrow at Preview
                string why = enabled.boolValue ? GroupProblem(group) : null;
                if (why != null) BaviGui.ProblemLine(EditorGUIUtility.labelWidth, char.ToUpperInvariant(why[0]) + why.Substring(1) + ": the build skips this group.");
                // Every box of the group (Targets, Active shapes, Shapes to Transfer, the settings' inner boxes) remembers its
                // fold under this group (2.1.0, the owner: folding one group's Targets or Shapes folded every group's).
                BaviGui.SetBoxContext(BoxContext(group));
                try { DrawGroupBody(comp, group, view, source, g); }
                finally
                {
                    GUI.color = color;
                    BaviGui.SetBoxContext(ComponentBoxContext);
                }
            }
            BaviGui.EndSection(open);
        }

        /// <summary>
        /// The group's header line: "off", or why the build skips it (<paramref name="problem"/>, drawn in the warning
        /// colour); nothing while it is fine (2.1.0, eleventh round, the owner: no counts in headers; it said
        /// "3 meshes · 12 shapes").
        /// </summary>
        static string GroupSummary(SerializedProperty group, GroupView view, bool enabled, out bool problem)
        {
            problem = false;
            if (!enabled) return "off";
            string why = GroupProblem(group);
            if (why != null)
            {
                problem = true;
                return "skipped";   // the reason is said in the group, under its header (a critic: it was cut off narrow)
            }
            return null;
        }

        void ShowGroupMenu(ShapeTransferComponent comp, int g, int count, SkinnedMeshRenderer source, GameObject root)
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Rename…"), false, () => { _renameGroup = g; Repaint(); });
            menu.AddItem(new GUIContent("Duplicate"), false, () =>
            {
                Modify(comp, "Duplicate Transfer Group", c =>
                {
                    var copy = new TransferGroup();
                    EditorJsonUtility.FromJsonOverwrite(EditorJsonUtility.ToJson(c.groups[g]), copy);
                    copy.groupName = c.groups[g].groupName + " copy";
                    var list = new List<TransferGroup>(c.groups);
                    list.Insert(g + 1, copy);
                    c.groups = list.ToArray();
                });
                _views.Insert(g + 1, new GroupView());
                Repaint();
            });
            menu.AddSeparator(string.Empty);
            if (g > 0) menu.AddItem(new GUIContent("Move Up"), false, () => MoveGroup(comp, g, g - 1));
            else menu.AddDisabledItem(new GUIContent("Move Up"));
            if (g < count - 1) menu.AddItem(new GUIContent("Move Down"), false, () => MoveGroup(comp, g, g + 1));
            else menu.AddDisabledItem(new GUIContent("Move Down"));
            menu.AddSeparator(string.Empty);
            // 2.1.0 (Docs/46): this group's meshes back on their original mesh, after a list to tick.
            if (root != null) menu.AddItem(new GUIContent("Restore This Group's Meshes…"), false, () => RestoreGroup(comp, g));
            else menu.AddDisabledItem(new GUIContent("Restore This Group's Meshes…"));
            menu.AddSeparator(string.Empty);
            // 2.1.0: no Open Distance Visualizer (removed; the header's Preview opens the viewer, which shows distances).
            // 2.0.108's "Open in Advanced Shape Transfer" is the header's Preview button since 2.1.0's eleventh round.
            // 2.0.97: a VRCFury toggle for every ticked shape (the transfer is this group already).
            var ticked = new List<string>();
            foreach (BlendShapeEntry entry in comp.groups[g].blendShapes ?? new BlendShapeEntry[0])
                if (entry != null && !string.IsNullOrEmpty(entry.name)) ticked.Add(entry.name);
            var togglesItem = new GUIContent("Make VRCFury Toggles for the Ticked Shapes");
            if (source != null && ticked.Count > 0 && VrcFuryToggles.Available)
                menu.AddItem(togglesItem, false, () => ShapeToggleSetup.Show(ShapeToggleSetup.MakeToggles(source, ticked)));
            else menu.AddDisabledItem(togglesItem);
            menu.AddSeparator(string.Empty);
            // 2.0.99: settings are per group; this sets several groups at once, as a shared setting did.
            if (count > 1)
                menu.AddItem(new GUIContent("Copy Settings to Other Groups…"), false, () => CopySettingsToOthers(comp, g));
            else menu.AddDisabledItem(new GUIContent("Copy Settings to Other Groups… (the only group)"));
            menu.AddSeparator(string.Empty);
            if (count > 1)
                menu.AddItem(new GUIContent("Remove…"), false, () =>
                {
                    string groupName = comp.groups[g].groupName;
                    if (!EditorUtility.DisplayDialog("Remove Transfer Group",
                            $"Remove the group '{groupName}'? Ctrl+Z brings it back.", "Remove", "Cancel")) return;
                    Modify(comp, "Remove Transfer Group", c =>
                    {
                        var list = new List<TransferGroup>(c.groups);
                        list.RemoveAt(g);
                        c.groups = list.ToArray();
                    });
                    if (g < _views.Count) _views.RemoveAt(g);
                    Repaint();
                });
            else menu.AddDisabledItem(new GUIContent("Remove… (the only group)"));
            menu.ShowAsContext();
        }

        /// <summary>Copies group <paramref name="g"/>'s settings onto every other group, after a dialog that names them. One Undo step.</summary>
        void CopySettingsToOthers(ShapeTransferComponent comp, int g)
        {
            if (comp == null || comp.groups == null || g >= comp.groups.Length) return;
            var others = new List<string>();
            for (int i = 0; i < comp.groups.Length; i++)
                if (i != g && comp.groups[i] != null) others.Add(string.IsNullOrEmpty(comp.groups[i].groupName) ? "(unnamed group)" : comp.groups[i].groupName);
            string from = comp.groups[g].groupName;
            if (!EditorUtility.DisplayDialog("Copy Group Settings",
                    $"Copy the Matching, Smoothing and Output settings of '{from}' to {string.Join(", ", others)}?\n\n" +
                    "Their sources, targets, shapes, mask and Replace existing shapes are kept. Ctrl+Z undoes it.", "Copy", "Cancel")) return;
            Modify(comp, "Copy Group Settings", c =>
            {
                for (int i = 0; i < c.groups.Length; i++)
                    if (i != g) GroupSettings.Copy(c.groups[g], c.groups[i]);
            });
            Repaint();
        }

        void MoveGroup(ShapeTransferComponent comp, int from, int to)
        {
            Modify(comp, "Move Transfer Group", c =>
            {
                var list = new List<TransferGroup>(c.groups);
                TransferGroup moved = list[from];
                list.RemoveAt(from);
                list.Insert(to, moved);
                c.groups = list.ToArray();
            });
            if (from < _views.Count && to < _views.Count)
            {
                GroupView view = _views[from];
                _views.RemoveAt(from);
                _views.Insert(to, view);
            }
            Repaint();
        }

        // ── A group's body ──

        void DrawGroupBody(ShapeTransferComponent comp, SerializedProperty group, GroupView view, SkinnedMeshRenderer source, int g)
        {
            // The source: the shared row's look and ⋮ (Use Selected, Select in Hierarchy, Show Mesh Asset, Clear).
            SerializedProperty sourceProp = group.FindPropertyRelative("sourceRenderer");
            var row = SettingRows.Row(SourceContent);
            Rect menu = row.Right(18f);
            EditorGUI.PropertyField(BaviGui.Middle(row.Rest, BaviGui.LineHeight), sourceProp, GUIContent.none);
            if (BaviGui.RowMenuButton(menu))
            {
                var later = SettingRows.Later(sourceProp);
                ObjectRowMenus.ShowSource(source, picked => later(p => p.objectReferenceValue = picked));
            }
            _tutorial.MarkLast(StepIn(g, "source"));
            _tutorial.Note(StepIn(g, "source"));

            // What, then how, as the window reads (2.0.99): the mask with the targets, Replace with the shapes, then the
            // group's own settings in the window's blocks.
            // The tutorial's bubbles over the three boxes and their outlines round them (the group the steps are about).
            DrawGroupTargets(comp, group, view, source, g);   // its step outlines the drop row inside it
            _tutorial.Note(StepIn(g, "active"), above: true);
            EditorGUILayout.BeginVertical();
            DrawGroupActive(comp, group, view, source, g);
            EditorGUILayout.EndVertical();
            _tutorial.MarkLast(StepIn(g, "active"));
            _tutorial.Note(StepIn(g, "shapes"), above: true);
            EditorGUILayout.BeginVertical();
            DrawGroupShapes(group, view, source);
            EditorGUILayout.EndVertical();
            _tutorial.MarkLast(StepIn(g, "shapes"));
            DrawGroupSettings(comp, group, view, source);
        }

        // 2.1.0, twelfth round (the owner: "each category lacks separation… resemble the Editor UI for transfer where the
        // Matching & Smoothing are separated somewhat as 'Settings'"): the window's headings, a level under the group's title.
        static readonly GUIContent GroupSettingsHeading = new GUIContent("Settings", "Matching, smoothing, and output settings for this group.");

        /// <summary>
        /// Active shapes (2.1.0, Docs/43): the source's and the targets' shapes that are on while this group measures, under
        /// the targets. The box edits the group's <c>heldShapes</c> and <c>targetActiveShapes</c> through the SerializedObject
        /// (Undo, prefab overrides).
        /// </summary>
        void DrawGroupActive(ShapeTransferComponent comp, SerializedProperty group, GroupView view, SkinnedMeshRenderer source, int g)
        {
            SerializedProperty heldProp = group.FindPropertyRelative("heldShapes");
            SerializedProperty targetProp = group.FindPropertyRelative("targetActiveShapes");
            List<BlendShapeActivation> held = ActiveShapesBox.ReadSource(heldProp);
            List<TargetShapeActivation> targetRows = ActiveShapesBox.ReadTargets(targetProp);
            var targets = new List<SkinnedMeshRenderer>();
            foreach (GroupTargetRow t in view.TargetRows) if (GroupTargets.Writes(t) && t.Renderer != null) targets.Add(t.Renderer);
            SerializedProperty fromScene = group.FindPropertyRelative("activeFromScene");
            var transferred = new HashSet<string>(ShapeTickList.IndexByName(group.FindPropertyRelative("blendShapes")).Keys);
            if (!fromScene.boolValue) foreach (BlendShapeActivation h in held) transferred.Remove(h.Name);
            GameObject root = GroupTargets.AvatarRoot(comp);
            if (view.Active.Draw(root != null ? root.transform : null, source, targets, held, targetRows, transferred, HeldTip,
                    ActiveShapesBox.LaterFor(heldProp, targetProp), (name, meshes) => SplitOff(comp, g, name, meshes),
                    fromScene.boolValue, on => fromScene.boolValue = on,
                    group.FindPropertyRelative("shrinkByName").boolValue, group.FindPropertyRelative("shrinkByShape").boolValue, (byName, byShape) =>
                    {
                        group.FindPropertyRelative("shrinkByName").boolValue = byName;
                        group.FindPropertyRelative("shrinkByShape").boolValue = byShape;
                    }))
            {
                ActiveShapesBox.WriteSource(heldProp, held);
                ActiveShapesBox.WriteTargets(targetProp, targetRows);
            }
        }

        /// <summary>
        /// Active shapes ▸ an outfit's ⋮ ▸ Split Off Into Its Own Group (2.1.0, Docs/43, question 1): for an outfit that
        /// needs the body in another state (heeled shoes beside flat boots). A copy of group <paramref name="g"/> right after it
        /// writes only <paramref name="meshes"/> and takes their target rows; the group itself stops writing them (excluded
        /// with All; taken off the hand-added meshes otherwise). One Undo step.
        /// </summary>
        void SplitOff(ShapeTransferComponent comp, int g, string outfit, List<SkinnedMeshRenderer> meshes)
        {
            if (comp == null || comp.groups == null || g >= comp.groups.Length || meshes == null || meshes.Count == 0) return;
            string groupName = comp.groups[g].groupName;
            if (!EditorUtility.DisplayDialog("Split Off Into Its Own Group",
                    $"Make a new group for {outfit} ({meshes.Count} {(meshes.Count == 1 ? "mesh" : "meshes")}), with the settings, shapes and " +
                    $"active shapes of '{groupName}'? '{groupName}' stops writing those meshes. Ctrl+Z undoes it.", "Split Off", "Cancel")) return;
            bool stillMatched = false;
            Modify(comp, "Split Off Into Its Own Group", c =>
            {
                TransferGroup from = c.groups[g];
                var copy = new TransferGroup();
                EditorJsonUtility.FromJsonOverwrite(EditorJsonUtility.ToJson(from), copy);
                copy.groupName = $"{from.groupName} · {outfit}";
                copy.targetMode = TargetMode.ManualAndRegex;
                copy.targetRegex = string.Empty;
                copy.manualTargets = meshes.ToArray();
                copy.excludedTargets = new SkinnedMeshRenderer[0];
                var mine = new List<TargetActiveShape>();
                var theirs = new List<TargetActiveShape>();
                foreach (TargetActiveShape t in from.targetActiveShapes ?? new TargetActiveShape[0])
                    if (t != null) (meshes.Contains(t.renderer) ? theirs : mine).Add(t);
                copy.targetActiveShapes = theirs.ConvertAll(t => new TargetActiveShape(t.renderer, t.name, t.weight)).ToArray();
                from.targetActiveShapes = mine.ToArray();
                if (from.targetMode == TargetMode.All)
                {
                    var excluded = new List<SkinnedMeshRenderer>(from.excludedTargets ?? new SkinnedMeshRenderer[0]);
                    foreach (SkinnedMeshRenderer m in meshes) if (!excluded.Contains(m)) excluded.Add(m);
                    from.excludedTargets = excluded.ToArray();
                }
                else
                {
                    var manual = new List<SkinnedMeshRenderer>(from.manualTargets ?? new SkinnedMeshRenderer[0]);
                    manual.RemoveAll(m => meshes.Contains(m));
                    from.manualTargets = manual.ToArray();
                    if (!string.IsNullOrEmpty(from.targetRegex) && GroupTargets.IsValidPattern(from.targetRegex))
                        foreach (SkinnedMeshRenderer m in meshes)
                            if (m != null && System.Text.RegularExpressions.Regex.IsMatch(m.name, from.targetRegex, System.Text.RegularExpressions.RegexOptions.IgnoreCase)) stillMatched = true;
                }
                var list = new List<TransferGroup>(c.groups);
                list.Insert(g + 1, copy);
                c.groups = list.ToArray();
            });
            // Every group's view starts again (a review: an inserted view stayed after Ctrl+Z, which trims only from the
            // end, so each later group drew with its neighbour's lists and caches). Fold states live in SessionState.
            _views.Clear();
            if (stillMatched)
                Debug.LogWarning($"[Shape Transfer] '{groupName}': its name pattern still matches meshes of {outfit}, so both groups write them. " +
                                 "Narrow the pattern, or switch the group to All Meshes Under the Avatar.");
            Repaint();
        }

        void ResolveTargets(GroupView view, GameObject root, SerializedProperty group, SkinnedMeshRenderer source)
        {
            bool all = group.FindPropertyRelative("targetMode").intValue == (int)TargetMode.All;
            string pattern = group.FindPropertyRelative("targetRegex").stringValue;
            var key = new StringBuilder();
            key.Append(all).Append('|').Append(pattern).Append('|').Append(source != null ? source.GetInstanceID() : 0).Append('|').Append(_hierarchyVersion);
            List<SkinnedMeshRenderer> manual = Renderers(group.FindPropertyRelative("manualTargets"), key);
            key.Append('|');
            List<SkinnedMeshRenderer> excluded = Renderers(group.FindPropertyRelative("excludedTargets"), key);
            string k = key.ToString();
            if (k == view.TargetKey) return;
            view.TargetKey = k;
            view.TargetRows = GroupTargets.Resolve(root, source, all, pattern, manual, excluded);
            view.MaskKey = null;
        }

        /// <summary>The renderers of an array property, each also written into <paramref name="key"/>.</summary>
        static List<SkinnedMeshRenderer> Renderers(SerializedProperty array, StringBuilder key)
        {
            var list = new List<SkinnedMeshRenderer>(array != null ? array.arraySize : 0);
            for (int i = 0; array != null && i < array.arraySize; i++)
            {
                var r = array.GetArrayElementAtIndex(i).objectReferenceValue as SkinnedMeshRenderer;
                list.Add(r);
                key.Append(',').Append(r != null ? r.GetInstanceID() : 0);
            }
            return list;
        }

        void DrawGroupTargets(ShapeTransferComponent comp, SerializedProperty group, GroupView view, SkinnedMeshRenderer source, int g)
        {
            SerializedProperty mode = group.FindPropertyRelative("targetMode");
            // 2.0.112: with meshes excluded, how many of the avatar's are written ("3 of 5 meshes"), where it fits.
            int writes = 0, listed = 0;
            foreach (GroupTargetRow t in view.TargetRows)
            {
                if (t.Problem == null) listed++;
                if (GroupTargets.Writes(t)) writes++;
            }
            string ofCount = null;   // no counts in headers (2.1.0, eleventh round; it said "3 of 5 meshes")
            bool targetsOpen = BaviGui.BeginBox(TargetsContent, (ref RowCutter row) =>
            {
                float modeWidth = Mathf.Max(BaviGui.Fit(EditorStyles.popup, TargetModes[0].text, 4f), BaviGui.Fit(EditorStyles.popup, TargetModes[1].text, 4f));
                Rect modeRect = BaviGui.Middle(row.Right(Mathf.Min(modeWidth, row.Width - 60f)), BaviGui.LineHeight);
                EditorGUI.BeginProperty(modeRect, GUIContent.none, mode);
                int index = mode.intValue == (int)TargetMode.All ? 0 : 1;
                int picked = EditorGUI.Popup(modeRect, index, TargetModes);
                if (picked != index) mode.intValue = picked == 0 ? (int)TargetMode.All : (int)TargetMode.ManualAndRegex;
                EditorGUI.EndProperty();
                float countWidth = ofCount != null ? BaviGui.Fit(BaviGui.DimMiniRightStyle, ofCount, 8f) : 0f;
                if (ofCount != null && row.Width - 60f >= countWidth)
                    BaviGui.FittedLabel(BaviGui.Middle(row.Right(countWidth), BaviGui.LineHeight), ofCount, BaviGui.HeaderCountStyle);
            });
            bool all = mode.intValue == (int)TargetMode.All;
            if (!targetsOpen)
            {
                BaviGui.EndGroup();
                return;
            }

            if (!all)
            {
                SerializedProperty pattern = group.FindPropertyRelative("targetRegex");
                var row = SettingRows.Row(PatternContent);
                int matched = 0;
                foreach (GroupTargetRow t in view.TargetRows) if (t.Badge != null && t.Badge.StartsWith("pattern")) matched++;
                bool valid = GroupTargets.IsValidPattern(pattern.stringValue);
                // No count (the matched rows carry a "pattern" pill): only a problem is said.
                string count = string.IsNullOrEmpty(pattern.stringValue) ? "empty" : !valid ? "not valid: every mesh matches" : matched == 0 ? "no match" : string.Empty;
                if (matched == 0 && valid && !string.IsNullOrEmpty(pattern.stringValue)) valid = false;   // drawn in the warning colour
                Rect countRect = row.Right(Mathf.Min(BaviGui.Fit(BaviGui.DimMiniRightStyle, count, 4f), row.Width * 0.45f));
                EditorGUI.PropertyField(BaviGui.Middle(row.Rest, BaviGui.LineHeight), pattern, GUIContent.none);
                BaviGui.FittedLabel(BaviGui.Middle(countRect, BaviGui.LineHeight), count,
                    valid ? BaviGui.DimMiniRightStyle : BaviGui.Tinted(BaviGui.DimMiniRightStyle, BaviGui.WarningText), count);
            }

            List<GroupTargetRow> rows = view.TargetRows;
            view.Targets.Searchable = rows.Count > 6;
            view.Targets.EmptyText = source == null ? "Pick a source renderer." : all ? "No skinned mesh under the avatar." : "No mesh yet: type a name pattern or add meshes below.";
            // 2.0.98: Delete takes the selected meshes that were added by hand off the group (the others are taken by the mode or the pattern).
            // 2.0.112: with All, Delete excludes the selected meshes, or brings them back when every one is excluded (as ✕ and ↺).
            SerializedProperty manualProp = group.FindPropertyRelative("manualTargets");
            SerializedProperty excludedProp = group.FindPropertyRelative("excludedTargets");
            view.Targets.OnDelete = all
                ? selected => ToggleExcluded(excludedProp, rows, selected)
                : (Action<List<int>>)(selected => RemoveManual(manualProp, ManualIndices(rows, selected)));
            GameObject avatar = GroupTargets.AvatarRoot(comp);
            view.Outfits.Refresh(avatar != null ? avatar.transform : null, source);
            view.Targets.HeadingOf = i => view.Outfits.Of(rows[i].Renderer).Key;
            // The line acts on every mesh of its outfit, the ones the search hides too (a review: "This Outfit").
            view.Targets.DrawHeading = (r, key, shown) =>
            {
                var mine = new List<int>();
                for (int i = 0; i < rows.Count; i++) if (view.Outfits.Of(rows[i].Renderer).Key == key) mine.Add(i);
                DrawTargetOutfit(r, view.Outfits.ByKey(key), rows, mine, all ? excludedProp : manualProp, all);
            };
            view.Targets.Draw(rows.Count,
                (i, text) => (rows[i].Name ?? string.Empty).IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0,
                (r, i) => DrawTargetRow(r, rows, i, view.Targets, all ? excludedProp : manualProp, all));

            // The tutorial's targets step: the drop row and its Pick…, outlined, the bubble under it (the owner, 2026-11-21:
            // "tell them to drop meshes in the highlighted box or to use the picker").
            EditorGUILayout.BeginVertical();
            DrawAddMeshes(group, source, all, GroupTargets.AvatarRoot(comp), rows);
            EditorGUILayout.EndVertical();
            _tutorial.MarkLast(StepIn(g, "targets"));
            _tutorial.Note(StepIn(g, "targets"));
            DrawGroupMask(group, view);
            BaviGui.EndGroup();
        }

        static List<int> ManualIndices(List<GroupTargetRow> rows, List<int> selected)
        {
            var indices = new List<int>();
            foreach (int i in selected) if (i < rows.Count && rows[i].ManualIndex >= 0) indices.Add(rows[i].ManualIndex);
            return indices;
        }

        /// <summary>Takes these entries off the group's hand-added meshes, highest first so the others keep their places.</summary>
        static void RemoveManual(SerializedProperty manual, List<int> indices)
        {
            indices.Sort();
            for (int k = indices.Count - 1; k >= 0; k--)
            {
                int at = indices[k];
                if (at < 0 || at >= manual.arraySize) continue;
                int size = manual.arraySize;
                manual.DeleteArrayElementAtIndex(at);
                // An object reference element is first set to none by an older Unity, then removed by a second delete.
                if (manual.arraySize == size) manual.DeleteArrayElementAtIndex(at);
            }
        }

        /// <summary>
        /// All, Delete or a selected row's ✕ / ↺ (2.0.112): when every row is excluded, transfers onto them again; otherwise
        /// excludes the ones that are not. Rows the build cannot take anyway are never added to the list.
        /// </summary>
        internal static void ToggleExcluded(SerializedProperty excluded, List<GroupTargetRow> rows, List<int> selected)
        {
            bool allExcluded = true;
            foreach (int i in selected) if (i < rows.Count && !rows[i].Excluded) allExcluded = false;
            if (allExcluded) Include(excluded, rows, selected);
            else
            {
                var add = new List<SkinnedMeshRenderer>();
                foreach (int i in selected)
                    if (i < rows.Count && !rows[i].Excluded && rows[i].Problem == null && rows[i].Renderer != null) add.Add(rows[i].Renderer);
                AddUnique(excluded, add);
            }
        }

        /// <summary>Takes these rows off the excluded list: their entries, and any repeat of their meshes.</summary>
        internal static void Include(SerializedProperty excluded, List<GroupTargetRow> rows, List<int> selected)
        {
            var indices = new HashSet<int>();
            var renderers = new HashSet<SkinnedMeshRenderer>();
            foreach (int i in selected)
            {
                if (i >= rows.Count || !rows[i].Excluded) continue;
                indices.Add(rows[i].ExcludedIndex);
                if (rows[i].Renderer != null) renderers.Add(rows[i].Renderer);
            }
            var all = new List<int>();
            for (int i = 0; i < excluded.arraySize; i++)
                if (indices.Contains(i) || excluded.GetArrayElementAtIndex(i).objectReferenceValue is SkinnedMeshRenderer r && renderers.Contains(r))
                    all.Add(i);
            RemoveManual(excluded, all);
        }

        /// <summary>
        /// An outfit's line in the targets (2.1.0, ninth round; <see cref="OutfitHeadings"/>, as the window's Meshes): its name
        /// and badge, then the ✕ or ↺ its rows have, for all of them (All: exclude the outfit, or transfer onto it again;
        /// Chosen: remove its hand-added meshes), and ⋮ with the same and Select in Hierarchy.
        /// </summary>
        static void DrawTargetOutfit(Rect r, OutfitHeadings.Heading outfit, List<GroupTargetRow> rows, List<int> shown,
            SerializedProperty listProp, bool all)
        {
            RowCutter row = OutfitHeadings.Line(r);
            Rect menu = row.Right(18f);
            Rect remove = row.Right(18f);
            OutfitHeadings.Name(ref row, outfit.Name, outfit.Badge, $"{shown.Count} {(shown.Count == 1 ? "mesh" : "meshes")} of this outfit");

            bool everyExcluded = true;
            foreach (int i in shown) if (!rows[i].Excluded) everyExcluded = false;
            List<int> manual = all ? null : ManualIndices(rows, shown);
            string action = all ? (everyExcluded ? "Transfer Onto This Outfit Again" : "Exclude This Outfit From This Group")
                : "Remove This Outfit's Added Meshes From This Group";
            bool can = all || manual.Count > 0;
            using (new EditorGUI.DisabledScope(!can))
            {
                bool clicked = all && everyExcluded ? BaviGui.RowRestoreButton(remove, action) : BaviGui.RowRemoveButton(remove,
                    can ? action : "Included by the name pattern; update the pattern to exclude this mesh.");
                if (clicked)
                {
                    if (all) ToggleExcluded(listProp, rows, shown);
                    else RemoveManual(listProp, manual);
                }
            }
            if (!BaviGui.RowMenuButton(menu)) return;
            var later = SettingRows.Later(listProp);
            var m = new GenericMenu();
            if (!can) m.AddDisabledItem(new GUIContent(action + " (none was added by hand)"));
            else if (all) m.AddItem(new GUIContent(action), false, () => later(p => ToggleExcluded(p, rows, shown)));
            else m.AddItem(new GUIContent(action), false, () => later(p => RemoveManual(p, manual)));
            if (outfit.Top != null) m.AddItem(new GUIContent("Select in Hierarchy"), false, () => OutfitHeadings.SelectInHierarchy(outfit));
            else m.AddDisabledItem(new GUIContent("Select in Hierarchy"));
            m.ShowAsContext();
        }

        /// <summary>
        /// One target row: the name, how it came in (a badge), its vertices or why it is not written, then its ✕ or ↺ and
        /// its ⋮ (2.0.112: the remove was only an item of the ⋮, and Del, which few users know). With All the list is
        /// <paramref name="listProp"/> = excludedTargets, otherwise manualTargets.
        /// </summary>
        static void DrawTargetRow(Rect r, List<GroupTargetRow> rows, int index, FixedList list, SerializedProperty listProp, bool all)
        {
            GroupTargetRow t = rows[index];
            BaviGui.DrawRowBackground(r, list.IsSelected(index));
            var row = new RowCutter(new Rect(r.x + 16f, r.y, r.width - 20f, r.height));   // under its outfit's line
            Rect menu = row.Right(18f);
            Rect remove = row.Right(18f);
            row.Right(2f);
            string note = t.Problem ?? (t.Renderer != null ? $"{t.VertexCount:N0} vertices" : string.Empty);
            Rect noteRect = row.Right(Mathf.Min(BaviGui.Fit(BaviGui.DimMiniRightStyle, note, 2f), row.Width * 0.45f));
            Rect badgeRect = string.IsNullOrEmpty(t.Badge) ? default : row.Right(BaviGui.PillBadgeWidth(t.Badge));
            BaviGui.FittedLabel(BaviGui.Middle(row.Rest, BaviGui.LineHeight), t.Name ?? string.Empty,
                t.Problem != null ? MissingNameStyle : t.Excluded ? ExcludedNameStyle : BaviGui.RowNameStyle, t.Name);
            if (!string.IsNullOrEmpty(t.Badge)) BaviGui.PillBadge(badgeRect, t.Badge);
            BaviGui.FittedLabel(BaviGui.Middle(noteRect, BaviGui.LineHeight), note,
                t.Problem != null ? BaviGui.Tinted(BaviGui.DimMiniRightStyle, BaviGui.WarningText) : BaviGui.DimMiniRightStyle, note);
            list.NameClick(row.Rest, index);

            // The row's own button: it acts on every selected row when this one is selected, as the ⋮ does.
            List<int> acted = list.IsSelected(index) && list.SelectedCount > 1 ? list.SelectedShown() : new List<int> { index };
            if (all)
            {
                bool back = t.Excluded && t.Problem == null;
                bool clicked = back
                    ? BaviGui.RowRestoreButton(remove, "Transfer onto it again (Del)")
                    : BaviGui.RowRemoveButton(remove, t.Excluded ? "Take it off the excluded list (Del)" : "Exclude from this group (Del)");
                if (clicked) ToggleExcluded(listProp, rows, acted);
            }
            else
            {
                bool removable = t.ManualIndex >= 0;
                string tip = !removable ? "Included by the name pattern; update the pattern to exclude this mesh."
                    : t.Badge == "pattern + added" ? "Remove the hand-added entry (Del). The name pattern still matches it."
                    : "Remove from this group (Del)";
                using (new EditorGUI.DisabledScope(!removable))
                    if (BaviGui.RowRemoveButton(remove, tip)) RemoveManual(listProp, ManualIndices(rows, acted));
            }

            if (!BaviGui.RowMenuButton(menu)) return;
            var m = new GenericMenu();
            var later = SettingRows.Later(listProp);
            // 2.0.98: a row of several selected acts on all of them.
            if (list.IsSelected(index) && list.SelectedCount > 1)
            {
                List<int> selected = list.SelectedShown();
                var objects = new List<UnityEngine.Object>();
                foreach (int i in selected) if (rows[i].Renderer != null) objects.Add(rows[i].Renderer.gameObject);
                if (all)
                {
                    int excluded = 0;
                    foreach (int i in selected) if (rows[i].Excluded) excluded++;
                    if (excluded < selected.Count)
                        m.AddItem(new GUIContent($"Exclude the {selected.Count - excluded} From This Group"), false, () => later(p => ToggleExcluded(p, rows, selected)));
                    else m.AddItem(new GUIContent($"Transfer Onto the {selected.Count} Again"), false, () => later(p => Include(p, rows, selected)));
                }
                else
                {
                    List<int> manual = ManualIndices(rows, selected);
                    var removeMany = new GUIContent(manual.Count == 1 ? "Remove the 1 Added Mesh From This Group" : $"Remove the {manual.Count} Added Meshes From This Group");
                    if (manual.Count > 0) m.AddItem(removeMany, false, () => later(p => RemoveManual(p, manual)));
                    else m.AddDisabledItem(new GUIContent("Remove From This Group (none of them was added by hand)"));
                }
                m.AddItem(new GUIContent($"Select the {objects.Count} in Hierarchy"), false, () => Selection.objects = objects.ToArray());
                m.AddSeparator(string.Empty);
            }
            if (t.Renderer != null) m.AddItem(new GUIContent("Select in Hierarchy"), false, () =>
            {
                if (t.Renderer == null) return;
                Selection.activeGameObject = t.Renderer.gameObject;
                EditorGUIUtility.PingObject(t.Renderer.gameObject);
            });
            else m.AddDisabledItem(new GUIContent("Select in Hierarchy"));
            var one = new List<int> { index };
            if (all)
            {
                if (!t.Excluded) m.AddItem(new GUIContent("Exclude From This Group"), false, () => later(p => ToggleExcluded(p, rows, one)));
                else if (t.Problem == null) m.AddItem(new GUIContent("Transfer Onto It Again"), false, () => later(p => Include(p, rows, one)));
                else m.AddItem(new GUIContent("Take It Off the Excluded List"), false, () => later(p => Include(p, rows, one)));
            }
            else if (t.ManualIndex >= 0)
            {
                int at = t.ManualIndex;
                m.AddItem(new GUIContent("Remove From This Group"), false, () => later(p => RemoveManual(p, new List<int> { at })));
            }
            else m.AddDisabledItem(new GUIContent("Remove From This Group (matched by the pattern)"));
            m.ShowAsContext();
        }

        /// <summary>
        /// The row meshes are dropped or picked on (2.0.100: a drop box in either mode). Chosen meshes: "Add meshes", the
        /// meshes go into the group's hand-added list. All (2.0.112): "Exclude meshes", they go into its excluded list (a
        /// drop there switched the group to Chosen meshes before). Its Pick… lists the avatar's meshes by prefab and parent,
        /// with those the list holds already ticked and greyed.
        /// </summary>
        static void DrawAddMeshes(SerializedProperty group, SkinnedMeshRenderer source, bool all, GameObject avatar, List<GroupTargetRow> rows)
        {
            var already = new Dictionary<SkinnedMeshRenderer, string>();
            foreach (GroupTargetRow t in rows)
                if (t.Renderer != null && (all ? t.Excluded : t.ManualIndex >= 0)) already[t.Renderer] = all ? "excluded" : "added";
            SerializedProperty list = group.FindPropertyRelative(all ? "excludedTargets" : "manualTargets");
            var later = SettingRows.Later(list);
            List<SkinnedMeshRenderer> found = MeshDropBox.Row(all ? ExcludeMeshesContent : AddMeshesContent,
                all ? "Drop meshes to leave out" : "Drop meshes to add", source,
                avatar != null ? avatar.transform : null, all ? "Exclude" : "Add", already,
                picked => later(p => AddUnique(p, picked)));   // one Undo step, applied when the picker closes
            if (found.Count == 0) return;
            AddUnique(list, found);
        }

        /// <summary>Adds each renderer the list does not hold yet, at its end.</summary>
        internal static void AddUnique(SerializedProperty list, IEnumerable<SkinnedMeshRenderer> renderers)
        {
            var existing = new HashSet<SkinnedMeshRenderer>();
            for (int i = 0; i < list.arraySize; i++)
                if (list.GetArrayElementAtIndex(i).objectReferenceValue is SkinnedMeshRenderer r) existing.Add(r);
            foreach (SkinnedMeshRenderer r in renderers)
            {
                if (r == null || !existing.Add(r)) continue;
                int at = list.arraySize;
                list.InsertArrayElementAtIndex(at);
                list.GetArrayElementAtIndex(at).objectReferenceValue = r;
            }
        }

        // ── Shapes ──

        string[] ShapeNames(GroupView view, SkinnedMeshRenderer source)
        {
            Mesh mesh = source != null ? source.sharedMesh : null;
            int count = mesh != null ? mesh.blendShapeCount : 0;
            if (mesh == view.ShapesOf && count == view.ShapesCount) return view.ShapeNames;
            view.ShapesOf = mesh;
            view.ShapesCount = count;
            // Dividers and empty shapes are not listed (2026-11-24, the owner: "skip Empty shape keys since they do nothing").
            var names = new List<string>(count);
            for (int i = 0; i < count; i++)
            {
                string name = mesh.GetBlendShapeName(i);
                if (!ShrinkShapes.IsDivider(mesh, name)) names.Add(name);
            }
            view.ShapeNames = names.ToArray();
            return view.ShapeNames;
        }

        void DrawGroupShapes(SerializedProperty group, GroupView view, SkinnedMeshRenderer source)
        {
            SerializedProperty entries = group.FindPropertyRelative("blendShapes");
            // Read from the component every draw: Undo, a prefab revert or another inspector are honoured.
            Dictionary<string, int> ticks = ShapeTickList.IndexByName(entries);
            string[] names = ShapeNames(view, source);
            var onSource = new HashSet<string>(names);
            var rows = new List<string>(names);
            // A ticked name the source does not have is shown ("not on the source"); a ticked divider is not (it is skipped).
            Mesh sourceShapes = source != null ? source.sharedMesh : null;
            foreach (string name in ticks.Keys)
                if (!onSource.Contains(name) && (sourceShapes == null || sourceShapes.GetBlendShapeIndex(name) < 0)) rows.Add(name);

            int tickedOnSource = 0;
            foreach (string name in names) if (ticks.ContainsKey(name)) tickedOnSource++;
            // No counts in headers (2.1.0, eleventh round): the rows say which shapes are not on the source.
            string count = string.Empty;
            bool shapesOpen = BaviGui.BeginBox(ShapesContent, (ref RowCutter cut) =>
            {
                Rect r = cut.Right(Mathf.Min(BaviGui.Fit(BaviGui.DimMiniRightStyle, count, 4f), Mathf.Max(0f, cut.Width - 60f)));
                BaviGui.FittedLabel(BaviGui.Middle(r, BaviGui.LineHeight), count, BaviGui.DimMiniRightStyle, count);
            });
            if (!shapesOpen)
            {
                BaviGui.EndGroup();
                return;
            }

            var changes = new List<(string name, bool on)>();
            Mesh sourceMesh = source != null ? source.sharedMesh : null;
            // Transfer Inverted (version 9): the weight it is on at while measuring, as the run takes it (a row's or the
            // scene's weight above 0, else 100).
            bool fromSceneNow = group.FindPropertyRelative("activeFromScene").boolValue;
            bool byShape = fromSceneNow && group.FindPropertyRelative("shrinkByShape").boolValue;
            bool byName = !fromSceneNow || group.FindPropertyRelative("shrinkByName").boolValue;
            // What the run measures with, as it takes it (the owner, 2026-11-21: a Shape Changer on another outfit's mesh named a
            // shoe's group): from the scene with this group's outfits worn and the others not (OutfitScope), ticked or not; or
            // the Manual rows.
            var groupTargets = new List<SkinnedMeshRenderer>();
            if (view.TargetRows != null) foreach (GroupTargetRow t in view.TargetRows) if (t.Renderer != null && !t.Excluded) groupTargets.Add(t.Renderer);
            var heldNames = new HashSet<string>();
            var activeWeights = new Dictionary<string, float>();
            foreach (BlendShapeActivation h in fromSceneNow ? ActiveShapes.SourceFromScene(source, groupTargets, byShape, byName)
                         : ActiveShapesBox.ReadSource(group.FindPropertyRelative("heldShapes")))
            {
                if (h == null) continue;
                heldNames.Add(h.Name);
                if (h.Weight > 0f) activeWeights[h.Name] = h.Weight;
            }
            // Written inverted: asked for in its ⋮, or ticked and on while measuring above 0 (the owner, 2026-11-21), onto each
            // mesh without a shape of its name.
            bool Inverted(string n) => ticks.TryGetValue(n, out int at) && (ShapeTickList.IsInverted(entries, at) || activeWeights.ContainsKey(n));
            string Blocked(string n)
            {
                if (ShrinkShapes.Is(sourceMesh, n, byName, byShape)) return "shrink key";
                if (Inverted(n)) return $"inverted · on at {(activeWeights.TryGetValue(n, out float w) ? w : 100f):0.##}";
                return heldNames.Contains(n) ? "active" : null;
            }
            view.Shapes.Searchable = rows.Count > 6;
            view.Shapes.EmptyText = source == null ? "Pick a source renderer above." : "The source renderer has no shapes.";
            view.Shapes.SearchRowRight = rows.Count == 0 ? null : (BaviGui.HeaderControls)((ref RowCutter r) =>
            {
                if (GUI.Button(BaviGui.Middle(r.Right(44f), BaviGui.LineHeight), new GUIContent("None", "Untick every shape listed"), EditorStyles.miniButton))
                    foreach (int i in view.Shapes.Shown) changes.Add((rows[i], false));
                if (GUI.Button(BaviGui.Middle(r.Right(36f), BaviGui.LineHeight), new GUIContent("All", "Tick every shape listed except shrink keys"), EditorStyles.miniButton))
                    foreach (int i in view.Shapes.Shown) if (onSource.Contains(rows[i]) && Blocked(rows[i]) == null) changes.Add((rows[i], true));
            });
            var later = SettingRows.Later(entries);
            // 2.0.98: Space ticks the selected shapes, or unticks them when every one is ticked.
            view.Shapes.OnSpace = selected =>
            {
                bool all = true;
                foreach (int i in selected) if (!ticks.ContainsKey(rows[i])) all = false;
                foreach (int i in selected) if (all || onSource.Contains(rows[i])) changes.Add((rows[i], !all));
            };
            view.Shapes.Draw(rows.Count,
                (i, text) => rows[i].IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0,
                (r, i) =>
                {
                    string name = rows[i];
                    int entry = ticks.TryGetValue(name, out int at) ? at : -1;
                    bool shrink = ShrinkShapes.Is(sourceMesh, name, byName, byShape);
                    string tip = !shrink && Inverted(name)
                        ? ShapeTransferWindow.InvertedTip(name, activeWeights.TryGetValue(name, out float w) ? w : 100f, activeWeights.ContainsKey(name))
                        : !shrink && activeWeights.TryGetValue(name, out float aw) ? ShapeTransferWindow.ActiveTip(name, aw) : null;
                    DrawShapeRow(r, rows, i, onSource, entry, entries, changes, later, names, view.Shapes, Blocked(name), tip);
                });
            foreach (var (name, on) in changes) ShapeTickList.SetTicked(entries, name, on);


            var scale = SettingRows.Row(DeltaScaleContent);
            SettingRows.Slider(scale.Rest, group.FindPropertyRelative("globalMultiplier"), 0.5f, 3f);
            SettingRows.SwitchRow(group.FindPropertyRelative("overrideExistingBlendshapes"), ReplaceContent);
            BaviGui.EndGroup();
        }

        static void DrawShapeRow(Rect r, List<string> rows, int index, HashSet<string> sourceSet, int entry, SerializedProperty entries,
            List<(string, bool)> changes, Action<Action<SerializedProperty>> later, string[] sourceNames, FixedList list, string blocked = null,
            string invertedTip = null)
        {
            string name = rows[index];
            bool onSource = sourceSet.Contains(name);
            BaviGui.DrawRowBackground(r, list.IsSelected(index));
            var row = new RowCutter(new Rect(r.x + 4f, r.y, r.width - 8f, r.height));
            Rect tick = row.Left(16f);
            Rect menu = row.Right(18f);
            Rect field = row.Right(40f);
            Rect times = row.Right(12f);
            // 2.1.0: an active source shape is not transferred; the row says so, greyed. An inverted shape is written (its
            // inverted shape): its name stays plain. A shrink key is transferred when ticked (2026-11-24, the owner: "a valid
            // use case for stockings"): plain, with its note.
            bool inverted = blocked != null && blocked.StartsWith("inverted");
            bool shrinkKey = blocked == "shrink key";
            bool held = blocked != null && !inverted && !shrinkKey;
            string noteText = !onSource ? "not on the source" : blocked;
            Rect note = noteText == null ? default : row.Right(Mathf.Min(BaviGui.Fit(BaviGui.DimMiniRightStyle, noteText, 2f), row.Width * 0.4f));
            bool ticked = entry >= 0;

            bool now = GUI.Toggle(BaviGui.Middle(tick, 16f), ticked, GUIContent.none);
            BaviGui.FittedLabel(BaviGui.Middle(row.Rest, BaviGui.LineHeight), name, onSource && !held ? BaviGui.RowNameStyle : MissingNameStyle, name);
            list.NameClick(row.Rest, index);   // 2.0.98: the name selects (Ctrl, Shift as in Unity); it ticked the row before
            if (!onSource) BaviGui.FittedLabel(BaviGui.Middle(note, BaviGui.LineHeight), noteText, BaviGui.DimMiniRightStyle,
                "The group lists this shape, but the source renderer has none of that name: it is not transferred.");
            else if (held) BaviGui.FittedLabel(BaviGui.Middle(note, BaviGui.LineHeight), noteText, BaviGui.DimMiniRightStyle,
                invertedTip ?? "On in Active Shapes at 0: the body is measured with it off, and it is not written.");
            else if (shrinkKey) BaviGui.FittedLabel(BaviGui.Middle(note, BaviGui.LineHeight), noteText, BaviGui.DimMiniRightStyle,
                ShapeTransferWindow.ShrinkKeyTip);
            else if (inverted) BaviGui.FittedLabel(BaviGui.Middle(note, BaviGui.LineHeight), noteText, BaviGui.DimMiniRightStyle,
                invertedTip ?? noteText);

            using (new EditorGUI.DisabledScope(!ticked))
            {
                GUI.Label(BaviGui.Middle(times, BaviGui.LineHeight), new GUIContent("×", "Displacement multiplier for this blendshape (0 to 3)."), TimesStyle);
                Rect f = BaviGui.Middle(field, BaviGui.LineHeight);
                if (ticked)
                {
                    SerializedProperty multiplier = ShapeTickList.Multiplier(entries, entry);
                    EditorGUI.BeginProperty(f, GUIContent.none, multiplier);
                    EditorGUI.BeginChangeCheck();
                    float value = EditorGUI.FloatField(f, multiplier.floatValue);
                    if (EditorGUI.EndChangeCheck()) multiplier.floatValue = Mathf.Clamp(value, 0f, 3f);
                    EditorGUI.EndProperty();
                }
                else EditorGUI.FloatField(f, 1f);
            }
            if (now != ticked)
                foreach (int i in list.RowsFor(index))
                    if (sourceSet.Contains(rows[i]) || !now) changes.Add((rows[i], now));

            if (!BaviGui.RowMenuButton(menu)) return;
            var m = new GenericMenu();
            list.AddSelectionTicks(m, index, "Shapes", (selected, on) =>
            {
                var names = new List<string>();
                foreach (int i in selected) if (sourceSet.Contains(rows[i]) || !on) names.Add(rows[i]);
                later(p => ShapeTickList.SetTicked(p, names, on));
            });
            if (onSource)
            {
                // 2.0.97: tick it if needed, and a VRCFury toggle that turns it on and off on the body and the outfit.
                SkinnedMeshRenderer body = SourceOf(entries);
                var toggleItem = new GUIContent("Make VRCFury Toggle");
                if (body != null && VrcFuryToggles.Available) m.AddItem(toggleItem, false, () => ShapeToggleSetup.Show(ShapeToggleSetup.MakeToggles(body, new[] { name })));
                else m.AddDisabledItem(toggleItem);
                // Transfer Inverted (version 9, 2026-11-21, the owner): on while measuring, name + "_inverted" written instead.
                m.AddSeparator(string.Empty);
                bool isInverted = entry >= 0 && ShapeTickList.IsInverted(entries, entry);
                if (blocked == "shrink key") m.AddDisabledItem(new GUIContent(ShapeTransferWindow.TransferInvertedItem + "  (a shrink key)"), false);
                else m.AddItem(new GUIContent(ShapeTransferWindow.TransferInvertedItem), isInverted, () => later(p => ShapeTickList.SetInverted(p, name, !isInverted)));
                m.AddSeparator(string.Empty);
                m.AddItem(new GUIContent("Tick Only This"), false, () => later(p =>
                {
                    p.ClearArray();
                    ShapeTickList.SetTicked(p, name, true);
                }));
                m.AddSeparator(string.Empty);
                m.AddItem(new GUIContent("Tick All"), false, () => later(p => ShapeTickList.SetTicked(p, sourceNames, true)));
                m.AddItem(new GUIContent("Untick All"), false, () => later(p => ShapeTickList.SetTicked(p, sourceNames, false)));
                if (ticked)
                {
                    m.AddSeparator(string.Empty);
                    m.AddItem(new GUIContent("Reset × to 1"), false, () => later(p => ShapeTickList.SetMultiplier(p, name, 1f)));
                }
            }
            else m.AddItem(new GUIContent("Remove From the List"), false, () => later(p => ShapeTickList.SetTicked(p, name, false)));
            m.ShowAsContext();
        }

        /// <summary>The source renderer of the group whose shape entries <paramref name="entries"/> are.</summary>
        static SkinnedMeshRenderer SourceOf(SerializedProperty entries)
        {
            string path = entries.propertyPath;
            const string tail = "blendShapes";
            if (!path.EndsWith(tail, StringComparison.Ordinal)) return null;
            SerializedProperty source = entries.serializedObject.FindProperty(path.Substring(0, path.Length - tail.Length) + "sourceRenderer");
            return source != null ? source.objectReferenceValue as SkinnedMeshRenderer : null;
        }

        // ── Mask and own settings ──

        void DrawGroupMask(SerializedProperty group, GroupView view)
        {
            if (view.MaskKey != view.TargetKey)
            {
                view.MaskKey = view.TargetKey;
                var renderers = new List<SkinnedMeshRenderer>();
                foreach (GroupTargetRow t in view.TargetRows) if (t.Renderer != null && GroupTargets.Writes(t)) renderers.Add(t.Renderer);
                view.MaskCatalog = TransferMaskCatalog.Gather(renderers);
            }
            string name = GroupFields.MaskName(group);
            SerializedProperty invertProp = group.FindPropertyRelative("maskInvert");
            SerializedProperty skipProp = group.FindPropertyRelative("maskSkipMissing");
            bool invert = invertProp.boolValue, skip = skipProp.boolValue;
            if (TransferMaskPicker.Draw(view.MaskCatalog, ref name, ref invert, ref skip, () => view.MaskKey = null, EditorGUIUtility.labelWidth))
            {
                GroupFields.SetMask(group, name);
                invertProp.boolValue = invert;
                skipProp.boolValue = skip;
            }
        }

        /// <summary>
        /// The group's own settings (2.0.99), in the window's blocks: Matching (the method and its box, weight-aware
        /// matching, Positions), Smoothing (the smoothing boxes, Correct penetration) and Output (Recalculate normals).
        /// Each folds, closed at first, and remembers it for the group.
        /// </summary>
        void DrawGroupSettings(ShapeTransferComponent comp, SerializedProperty group, GroupView view, SkinnedMeshRenderer source)
        {
            FindSetting own = n => group.FindPropertyRelative(n);
            // The box context is this group's (set by DrawGroup for the whole group).
            BaviGui.SubHeading(GroupSettingsHeading, (ref RowCutter r) => ShapeTransferPresets.PullDown(ref r, own));   // 2.1.0: as the window's
            if (Fold(comp, group, "Matching", MatchingTitle))
            {
                ShapeTransferSettingsDrawer.Method(own);
                bool surface = own("transferMethod").intValue == (int)TransferMethod.SurfaceProjection;
                ShapeTransferSettingsDrawer.WeightMatching(own, surface, source != null ? source.bones : null, view.Bones);
                if (BaviGui.BeginBox(PositionsTitle, openByDefault: false)) ShapeTransferSettingsDrawer.Positions(own);
                BaviGui.EndGroup();
                ShapeTransferSettingsDrawer.OutfitAsOneMesh(own);
            }
            BaviGui.EndGroup();

            if (Fold(comp, group, "Smoothing", SmoothingTitle))
            {
                ShapeTransferSettingsDrawer.Smoothing(own);
                ShapeTransferSettingsDrawer.Penetration(own);
                ShapeTransferSettingsDrawer.Limits(own);   // 2.1.0, the owner: under Correct penetration
            }
            BaviGui.EndGroup();

            // No "Result" here: the component's own Result ▸ Output follows the groups, and two in a row read as one
            // twice (the capture); the group's Output (Recalculate normals) is one of its settings.
            if (Fold(comp, group, "Output", GroupOutputContent)) ShapeTransferSettingsDrawer.Normals(own);
            BaviGui.EndGroup();
        }

        /// <summary>A block of the group's settings: a box that folds, closed at first, remembered for this group in the editor session.</summary>
        static bool Fold(ShapeTransferComponent comp, SerializedProperty group, string part, GUIContent title)
        {
            string key = GroupKey(comp, group, part);
            bool none = false;
            bool open = BaviGui.BeginFoldGroup(SessionState.GetBool(key, false), title, ref none, false);
            SessionState.SetBool(key, open);
            return open;
        }
    }
}
#endif
