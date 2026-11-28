using BaviGeometry.Common;
using BaviGeometry.Shapes;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using BaviGeometry.MeshEditor;
using BaviGeometry.MeshEditor.Core;

namespace BaviGeometry.MeshEditor.UI
{
    /// <summary>
    /// Bones and Masks views, per mesh: the group list and the mesh's operations mask. Which
    /// list is shown is the window's view, the same for every mesh. Adding groups is in the
    /// command bar (MeshEditorWindow.Commands); a mask is deleted from its row menu. Shared
    /// weight tools are in MeshEditorWindow.WeightTools; the L/R rules are in the settings
    /// window; sidecar repair is Tools > Bavi-Geometry > Diagnostics > Relink Vertex Groups….
    /// </summary>
    public partial class MeshEditorWindow : EditorWindow
    {
        void DrawVertexGroupsTab()
        {
            if (!MeshEditorSession.IsActive)
            {
                EditorGUILayout.HelpBox("Enter edit mode to manage vertex groups.", MessageType.Info);
                return;
            }

            var session = MeshEditorSession.Instance;
            var vgroups = session.VertexGroups;
            if (vgroups == null) return;
            int ownerId = session.FocusedOwnerId;

            _panel.GroupListLimit = ResolveLimit(_panel.GroupListLimit, GroupListLimitPref, DefaultGroupListLimit);
            _vgroupScrollPos = BeginSizedList(_vgroupScrollPos, _panel.GroupListContent, _panel.GroupListLimit);
            int shown = 0;
            for (int i = 0; i < vgroups.Groups.Count; i++)
            {
                var group = vgroups.Groups[i];
                // Bones lists bone and custom groups; Masks lists mask groups.
                if (ShowsMasks != (group.Type == VertexGroupType.Mask)) continue;
                // The search above the sections (page 50, S-5).
                if (!MatchesSearch(group.Name)) continue;
                shown++;
                // Bones highlights the painted group; Masks highlights the tool mask.
                bool isActive = ShowsMasks ? session.ToolMaskIndex == i : vgroups.ActiveIndex == i;
                DrawGroupRow(session, vgroups, ownerId, i, group, isActive);
                // D (S-6): the painted row scrolled into view in its list.
                if (isActive && _revealRow && _revealOwner == ownerId && Event.current.type == EventType.Repaint)
                    _vgroupScrollPos = new Vector2(_vgroupScrollPos.x, RevealRowScroll(GUILayoutUtility.GetLastRect()));
            }
            if (shown == 0)
            {
                Rect none = GUILayoutUtility.GetRect(0f, RowHeight, GUILayout.ExpandWidth(true));
                GUI.Label(new Rect(none.x + 8f, none.y, none.width - 8f, none.height), EmptyGroupListText(session), DimLabelStyle);
            }
            _panel.GroupListContent = EndSizedList(_panel.GroupListContent);
            _panel.GroupListLimit = DrawListResizeGrip(_panel.GroupListLimit, GroupListLimitPref);

            // The operations mask names a group of this mesh, so it stays with the mesh.
            DrawOperationsMaskRow(session, vgroups);
        }

        string EmptyGroupListText(MeshEditorSession session)
        {
            if (ShowsMasks) return "No masks on this mesh. + New Mask… above adds one.";
            return session.IsSkinnedMesh ? "No bone groups on this mesh. + Add Bone Group… above adds one." : "This mesh has no bones.";
        }

        static readonly GUIContent _operationsMaskContent = new GUIContent("Operations mask",
            "Limits Weight Tools Assign and smoothing operations on this mesh. Painted (1) = full " +
            "effect, unpainted (0) = none. Clean, Normalize All Bones, and brushes ignore this mask.");
        static readonly GUIContent _noPairContent = new GUIContent(string.Empty,
            "No partner across for this bone, so a mirrored stroke paints nothing on the other side. Set one from this row's menu, or change Bone pairs in Settings → Bone L/R Detection.");
        static readonly string[] _badges = { "C", "B", "M" };
        static readonly string[] _badgeTips = { "Custom group", "Bone group", "Mask group" };
        static GUIContent _warnIcon;
        static GUIContent WarnIcon => _warnIcon ??= new GUIContent(EditorGUIUtility.IconContent("console.warnicon.sml").image, _noPairContent.tooltip);
        static GUIStyle _lockStyle;
        static GUIStyle LockStyle => _lockStyle ??= new GUIStyle("IN LockButton");

        /// <summary>[B] name ........ [⚠][⋮][lock]; clicking the name makes it the painted group.</summary>
        void DrawGroupRow(MeshEditorSession session, VertexGroupCollection vgroups, int ownerId, int index, VertexGroup group, bool isActive)
        {
            Rect r = GUILayoutUtility.GetRect(0f, RowHeight, GUILayout.ExpandWidth(true));
            DrawRowBackground(r, isActive);
            var row = new RowCutter(new Rect(r.x + 4f, r.y, r.width - 8f, r.height));
            Rect badge = row.Left(14f);
            Rect lockRect = row.Right(16f);
            Rect menu = row.Right(18f);
            bool noPair = session.ShowsNoPairMark(session.EditSet.Owners[ownerId], index);
            Rect warn = noPair ? row.Right(16f) : default;

            int type = (int)group.Type;
            _rowScratch.text = _badges[Mathf.Clamp(type, 0, 2)];
            _rowScratch.tooltip = _badgeTips[Mathf.Clamp(type, 0, 2)];
            GUI.Label(badge, _rowScratch, BadgeStyle);

            GUIStyle nameStyle = isActive ? RowNameBoldStyle : RowNameStyle;
            _rowScratch.text = Ellipsize(group.Name, nameStyle, row.Rest.width);
            _rowScratch.tooltip = ShowsMasks
                ? "Click to paint this mask and use it as the tool mask for sculpting"
                : "Click to paint this group";
            if (GUI.Button(row.Rest, _rowScratch, nameStyle))
            {
                // Masks tab: the row is also this mesh's tool mask. Either tab: the row becomes the
                // group brushes paint, and the other meshes follow it when groups are synced by name.
                if (ShowsMasks) session.ToolMaskIndex = index;
                session.SetActiveGroup(ownerId, index);
                Repaint();
            }

            if (noPair) GUI.Label(Middle(warn, 16f), WarnIcon);
            if (GUI.Button(Middle(menu, 16f), MenuIcon, EditorStyles.iconButton))
                ShowGroupContextMenu(session, vgroups, index);
            _rowScratch.text = string.Empty;
            _rowScratch.tooltip = group.IsLocked ? "Locked: tools will not modify this group" : "Lock this group";
            // With Sync groups by name on, the same-named group of every other mesh follows (2026-11-23).
            bool locked = GUI.Toggle(Middle(lockRect, 16f), group.IsLocked, _rowScratch, LockStyle);
            if (locked != group.IsLocked)
            {
                session.SetGroupLocked(ownerId, index, locked);
                Repaint();
            }
        }

        void DrawOperationsMaskRow(MeshEditorSession session, VertexGroupCollection vgroups)
        {
            var maskNames = new List<GUIContent> { new GUIContent("None") };
            var maskIndices = new List<int> { -1 };
            for (int i = 0; i < vgroups.Groups.Count; i++)
            {
                if (vgroups.Groups[i].Type != VertexGroupType.Mask) continue;
                maskNames.Add(new GUIContent(vgroups.Groups[i].Name));
                maskIndices.Add(i);
            }
            int current = Mathf.Max(0, maskIndices.IndexOf(session.MaskGroupIndex));
            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = 110f;
            int chosen = EditorGUILayout.Popup(_operationsMaskContent, current, maskNames.ToArray());
            EditorGUIUtility.labelWidth = labelWidth;
            session.MaskGroupIndex = maskIndices[chosen];
        }

        void SyncAndRepaint(MeshEditorSession session, VertexGroup group)
        {
            if (group != null && group.Type == VertexGroupType.Bone)
                session.CommitBoneWeightChanges();
            session.MarkOverlayDirty();
            SceneView.RepaintAll();
        }

        // ── Mask preview / Bake (Phase D) ────────────────────────────────────
        // Visible only on the Masks tab while editing a blendshape. Lets the user
        // pick a mask group, see the active shape's deformation attenuated by the
        // mask in real time (display-only), and bake the attenuation into the shape.
        void DrawMaskPreviewBakeSection(MeshEditorSession session, VertexGroupCollection vgroups)
        {
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("Mask Preview / Bake", EditorStyles.boldLabel);
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);

            // Collect mask groups.
            var maskIndices = new List<int>();
            for (int i = 0; i < vgroups.Groups.Count; i++)
            {
                if (vgroups.Groups[i] != null && vgroups.Groups[i].Type == VertexGroupType.Mask)
                    maskIndices.Add(i);
            }

            if (maskIndices.Count == 0)
            {
                EditorGUILayout.HelpBox(
                    "Create a mask group above (+ New Mask) and paint weights on it. " +
                    "Then return here to preview the active blendshape attenuated by " +
                    "that mask, and bake the attenuation when satisfied.",
                    MessageType.Info);
                EditorGUILayout.EndVertical();
                return;
            }

            EditorGUILayout.HelpBox(
                "Preview: display the active blendshape attenuated by a mask " +
                "(painted = full; unpainted = no contribution). Sculpt edits still " +
                "write unattenuated deltas. 'Bake' multiplies the working positions " +
                "by the mask and clears the preview.", MessageType.None);

            int currentPreview = session.MaskPreviewGroupIndex;
            int currentDropdown = 0; // 0 = None
            var labels = new List<GUIContent> { new GUIContent("None (no preview)") };
            for (int i = 0; i < maskIndices.Count; i++)
            {
                int gi = maskIndices[i];
                labels.Add(new GUIContent(vgroups.Groups[gi].Name));
                if (gi == currentPreview) currentDropdown = i + 1;
            }

            int newDropdown = EditorGUILayout.Popup(
                new GUIContent("Preview Mask",
                    "Choose a mask group to attenuate the active shape's display. " +
                    "Multiplicative: visible_delta = mask \u00D7 working_delta."),
                currentDropdown, labels.ToArray());

            if (newDropdown != currentDropdown)
            {
                int newGroupIndex = newDropdown == 0 ? -1 : maskIndices[newDropdown - 1];
                session.SetMaskPreview(newGroupIndex);
                SceneView.RepaintAll();
            }

            using (new EditorGUI.DisabledScope(!session.IsMaskPreviewActive))
            {
                if (GUILayout.Button(new GUIContent("Bake Mask Into Active Shape",
                    "Multiply the active shape's working positions by the mask. " +
                    "Equivalent to baking the preview permanently. Undoable.")))
                {
                    string maskName = session.IsMaskPreviewActive
                        ? vgroups.Groups[session.MaskPreviewGroupIndex].Name
                        : "<unknown>";
                    if (EditorUtility.DisplayDialog(
                        "Bake Mask Into Active Shape",
                        $"This will multiply '{session.ActiveBlendShapeName ?? "<active shape>"}'\u2019s deltas by mask '{maskName}'.\n\nUndoable. Continue?",
                        "Bake", "Cancel"))
                    {
                        session.BakeMaskIntoActiveShape();
                        SceneView.RepaintAll();
                    }
                }
            }

            EditorGUILayout.EndVertical();
        }

        void ShowGroupContextMenu(MeshEditorSession session, VertexGroupCollection vgroups, int groupIndex)
        {
            var group = vgroups.Groups[groupIndex];
            var menu = new GenericMenu();
            var menuGroups = new List<VertexGroup>(vgroups.Groups);
            void AddGroupMenuItem(GUIContent content, bool selected, GenericMenu.MenuFunction action)
            {
                AddOwnerItem(menu, content, selected, () => {
                    if (session.VertexGroups != vgroups || menuGroups.Count != vgroups.Groups.Count) return;
                    for (int i = 0; i < menuGroups.Count; i++)
                        if (menuGroups[i] != vgroups.Groups[i]) return;
                    action();
                });
            }
            bool canEdit = !group.IsLocked;

            // Invert
            if (canEdit)
            {
                int idx = groupIndex;
                AddGroupMenuItem(new GUIContent("Invert Weights"), false, () =>
                {
                    vgroups.InvertWeightsOnGroup(idx);
                    SyncAndRepaint(session, vgroups.Groups[idx]);
                });
            }
            else
            {
                menu.AddDisabledItem(new GUIContent("Invert Weights"));
            }

            // Clean
            if (canEdit)
            {
                int idx = groupIndex;
                float threshold = WeightToolSettings.CleanBelow;
                AddGroupMenuItem(new GUIContent($"Clean (threshold {threshold:G3})"), false, () =>
                {
                    vgroups.CleanWeightsOnGroup(idx, threshold);
                    SyncAndRepaint(session, vgroups.Groups[idx]);
                });
            }
            else
            {
                menu.AddDisabledItem(new GUIContent("Clean"));
            }

            menu.AddSeparator("");

            // Copy Group — only for Mask / Custom groups. Bone groups are tied
            // 1:1 to skeleton bones via BoneIndex; duplicating a bone group
            // creates an orphan group that points at the same bone index but
            // has no actual bone identity behind it.
            if (group.Type != VertexGroupType.Bone)
            {
                int idx = groupIndex;
                AddGroupMenuItem(new GUIContent("Duplicate"), false, () =>
                {
                    vgroups.CopyGroup(idx);
                    Repaint();
                });
            }

            menu.AddSeparator("");

            // Flip (swap weights across mirror axis within this group)
            //
            // THE LIFETIME RULE, at a menu. These three commands need the X pairing, and they are
            // the third reason a session has one — they work with symmetry switched off. But
            // BUILDING the map here would be about 33 ms (measured, 69,695 vertices) spent on opening a
            // menu, most of whose
            // items are not these, so the test for "can this be offered" is whether the session
            // has geometry to pair, and the map is built inside the command that was CHOSEN. Each
            // of the three lambdas below runs on a click, and BorrowSymmetryMap is what it calls:
            // the map is built for that click and handed straight back, because wanting the X
            // pairing for one command does not put the X axis in use.
            bool hasSymmetry = session.EditData != null;
            if (canEdit && hasSymmetry)
            {
                int idx = groupIndex;
                AddGroupMenuItem(new GUIContent("Flip (X axis)"), false, () =>
                {
                    session.BorrowSymmetryMap(SymmetryAxis.X, map => vgroups.FlipWeights(idx, map));
                    SyncAndRepaint(session, vgroups.Groups[idx]);
                });
            }
            else
            {
                menu.AddDisabledItem(new GUIContent("Flip (X axis)"));
            }

            // Mirror Across (copy positive → negative side within this group)
            if (canEdit && hasSymmetry)
            {
                int idx = groupIndex;
                AddGroupMenuItem(new GUIContent("Mirror Across (X axis)"), false, () =>
                {
                    session.BorrowSymmetryMap(SymmetryAxis.X, map => vgroups.MirrorAcrossWeights(idx, map));
                    SyncAndRepaint(session, vgroups.Groups[idx]);
                });
            }
            else
            {
                menu.AddDisabledItem(new GUIContent("Mirror Across (X axis)"));
            }

            menu.AddSeparator("");

            // Copy weights to counterpart group (spatially mirrored)
            int counterpart = vgroups.FindCounterpartGroup(groupIndex);
            if (counterpart >= 0 && canEdit && hasSymmetry)
            {
                string dstName = vgroups.Groups[counterpart].Name;
                int src = groupIndex;
                int dst = counterpart;
                AddGroupMenuItem(new GUIContent($"Copy Weights \u2192 {dstName} (mirrored)"), false, () =>
                {
                    session.BorrowSymmetryMap(SymmetryAxis.X, map => vgroups.CopyWeightsMirrored(src, dst, map));
                    SyncAndRepaint(session, vgroups.Groups[dst]);
                });
            }
            else if (counterpart >= 0)
            {
                menu.AddDisabledItem(new GUIContent("Copy Weights \u2192 (locked)"));
            }
            else
            {
                menu.AddDisabledItem(new GUIContent("Copy Weights \u2192 (no L\u2194R pair found)"));
            }

            // Set L/R mapping submenu (Bone groups only, when no counterpart detected).
            // Adds an explicit custom mapping to the saved Bone L/R rules so future
            // sessions resolve this bone correctly, then refreshes every mesh of the
            // session. The user picks a counterpart bone from the list of all other bone groups.
            if (group.Type == VertexGroupType.Bone && counterpart < 0)
            {
                int src = groupIndex;
                string srcName = group.Name;
                int added = 0;
                for (int j = 0; j < vgroups.Groups.Count; j++)
                {
                    if (j == src) continue;
                    var other = vgroups.Groups[j];
                    if (other == null || other.Type != VertexGroupType.Bone) continue;
                    string otherName = other.Name;
                    AddGroupMenuItem(new GUIContent($"Set L\u2194R Mapping/\u2192 {otherName}"), false, () =>
                    {
                        BoneSideDetectionGUI.AddCustomMapping(srcName, otherName);
                        Repaint();
                    });
                    added++;
                    // Avoid an unbounded submenu \u2014 cap at 32 entries.
                    if (added >= 32) break;
                }
                if (added == 0)
                    menu.AddDisabledItem(new GUIContent("Set L\u2194R Mapping/(no other bones)"));
            }

            // Lock / Unlock, followed by the same-named groups of the other meshes when synced
            menu.AddSeparator("");
            int lockOwner = session.FocusedOwnerId;
            int lockIndex = groupIndex;
            if (group.IsLocked)
            {
                AddGroupMenuItem(new GUIContent("Unlock"), false, () => { session.SetGroupLocked(lockOwner, lockIndex, false); Repaint(); });
            }
            else
            {
                AddGroupMenuItem(new GUIContent("Lock"), false, () => { session.SetGroupLocked(lockOwner, lockIndex, true); Repaint(); });
            }

            // Delete: masks and custom groups only; a bone group follows its bone.
            if (group.Type != VertexGroupType.Bone)
            {
                menu.AddSeparator("");
                int ownerId = session.FocusedOwnerId;
                string groupName = group.Name;
                menu.AddItem(new GUIContent(group.Type == VertexGroupType.Mask ? "Delete Mask…" : "Delete Group…"), false,
                    () => ConfirmAndDeleteGroup(session, ownerId, group, groupName));
            }

            menu.ShowAsContext();
        }

        /// <summary>Asks first, outside any mesh view, then removes one mask or custom group of one mesh.</summary>
        void ConfirmAndDeleteGroup(MeshEditorSession session, int ownerId, VertexGroup group, string groupName)
        {
            if (MeshEditorSession.Instance != session || ownerId < 0 || ownerId >= session.EditSet.Owners.Count) return;
            var owner = session.EditSet.Owners[ownerId];
            string meshName = owner.Renderer != null ? owner.Renderer.name : "this mesh";
            if (!EditorUtility.DisplayDialog("Delete Group", GroupDeleteConfirmationText(groupName, meshName), "Delete", "Cancel"))
                return;
            if (MeshEditorSession.Instance != session) return;
            RunOwnerAction(session, ownerId, () =>
            {
                int index = session.VertexGroups.Groups.IndexOf(group);
                if (index >= 0) MeshBatchCommands.RemoveMask(session, index);
                session.MarkOverlayDirty();
                SceneView.RepaintAll();
            });
        }

        /// <summary>What the group delete confirmation says.</summary>
        internal static string GroupDeleteConfirmationText(string groupName, string meshName) =>
            $"Delete '{groupName}' from {meshName}?\n\n" +
            "It is removed when you save; until then Exit and Save… lists it and can keep it.";

    }
}
