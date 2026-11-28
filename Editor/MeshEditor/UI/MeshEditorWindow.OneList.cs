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
    /// ONE LIST in the Bones and Masks views (Docs/50, the owner 2026-11-26): with several meshes, one section per
    /// armature instead of one per mesh. A section holds its meshes as lines (today's header line without its fold), then
    /// one list with a row per bone (<see cref="OneListModel"/>), then its operations mask. A row does what a mesh's row
    /// does, for every mesh that has it (<see cref="MeshEditorSession.ChooseInOneList"/>). The rows look as a mesh's rows
    /// do: [B] name … [⚠][⋮][lock].
    /// </summary>
    public partial class MeshEditorWindow
    {
        sealed class OneListSectionState
        {
            public bool Open = true;
            /// <summary>The section's mesh lines: closed by default (the owner, 2026-11-26: 21 lines pushed the bones out of view).</summary>
            public bool MeshesOpen;
            public Vector2 Scroll;
            public float Content;
        }

        readonly Dictionary<string, OneListSectionState> _oneListSections = new Dictionary<string, OneListSectionState>();
        float _oneListLimit;

        static readonly GUIContent _oneListContent = new GUIContent("One list",
            "One list for every mesh: a section per armature, a row per bone. Choosing a row paints it on every mesh that has that bone.");

        static Texture _oneListIcon;
        static Texture OneListIcon => _oneListIcon ??= EditorGUIUtility.IconContent("d_UnityEditor.SceneHierarchyWindow").image
            ?? EditorGUIUtility.IconContent("UnityEditor.SceneHierarchyWindow").image;

        /// <summary>The options bar's One list pill (Bones and Masks, two or more meshes): remembered for every session.</summary>
        void DrawOneListSwitch(Rect r)
        {
            bool on = MeshEditorSession.OneGroupList;
            EditorGUI.BeginChangeCheck();
            bool now = IconPillToggleButton(r, on, _oneListContent, OneListIcon);
            if (!EditorGUI.EndChangeCheck() || now == on) return;
            MeshEditorSession.ChooseOneGroupList(now);
            SceneView.RepaintAll();
        }

        /// <summary>Every section, in the scroll view of the mesh sections.</summary>
        void DrawOneListSections(MeshEditorSession session)
        {
            List<MeshEditOwner> order = SectionOrder(session);
            OneListModel model = session.OneListRows(ShowsMasks, order);
            _oneListLimit = ResolveLimit(_oneListLimit, GroupListLimitPref, DefaultGroupListLimit);
            // D's row (the owner's pick S-6): the row of the revealing mesh's painted group.
            OneListModel.Row revealRow = null;
            if (_revealOwner >= 0 && _revealRow && _revealOwner < session.EditSet.Owners.Count)
                revealRow = model.RowOf(_revealOwner, session.EditSet.Owners[_revealOwner].Groups?.ActiveGroup);
            bool repaint = Event.current.type == EventType.Repaint;
            foreach (OneListModel.Section section in model.Sections)
            {
                // A search shows the sections with a matching row, open, and only those rows.
                if (Searching && !section.Rows.Exists(r => MatchesSearch(r.Name))) continue;
                if (!_oneListSections.TryGetValue(section.Key, out OneListSectionState state))
                    _oneListSections[section.Key] = state = new OneListSectionState();
                Rect frame = EditorGUILayout.BeginVertical(FrameStyle);
                DrawOneListHeading(session, section, state, false);
                if (state.Open || Searching)
                {
                    EditorGUILayout.BeginVertical(BodyStyle);
                    DrawOneListMeshes(session, section, state);
                    EditorGUILayout.Space(4);
                    state.Scroll = BeginSizedList(state.Scroll, state.Content, _oneListLimit);
                    foreach (OneListModel.Row row in section.Rows)
                    {
                        if (!MatchesSearch(row.Name)) continue;
                        DrawOneListRow(session, section, row);
                        if (repaint && row == revealRow && section.Owners.Contains(_revealOwner))
                            state.Scroll.y = RevealRowScroll(GUILayoutUtility.GetLastRect());
                    }
                    if (section.Rows.Count == 0)
                    {
                        Rect none = GUILayoutUtility.GetRect(0f, RowHeight, GUILayout.ExpandWidth(true));
                        GUI.Label(new Rect(none.x + 8f, none.y, none.width - 8f, none.height),
                            ShowsMasks ? "No masks on these meshes. + New Mask… above adds one." : "No bone groups on these meshes.", DimLabelStyle);
                    }
                    state.Content = EndSizedList(state.Content);
                    _oneListLimit = DrawListResizeGrip(_oneListLimit, GroupListLimitPref);
                    DrawOneListOperationsMask(session, section);
                    EditorGUILayout.EndVertical();
                }
                EditorGUILayout.EndVertical();
                DrawFrame(frame);
                if (repaint && _revealOwner >= 0 && _revealRow && section.Owners.Contains(_revealOwner)) FinishReveal(frame.y);
                EditorGUILayout.Space(6);
            }
        }

        /// <summary>
        /// The section's heading: the fold, the armature's object and its badge, as the transfer windows' Active Shapes head
        /// an outfit. Folded, <paramref name="held"/> says in gray what it holds.
        /// </summary>
        void DrawOneListHeading(MeshEditorSession session, OneListModel.Section section, OneListSectionState state, bool perMesh)
        {
            Rect r = GUILayoutUtility.GetRect(0f, HeaderHeight, GUILayout.ExpandWidth(true));
            DrawHeaderBar(r, state.Open);
            var row = new RowCutter(new Rect(r.x + 4f, r.y, r.width - 8f, r.height));
            // The heading's ⋮ (page 37 rule 12), as the entry screen's outfit lines have it.
            if (GUI.Button(Middle(row.Right(18f), 16f), MenuIcon, EditorStyles.iconButton))
                ShowSectionMenu(session, section, perMesh);
            row.Right(2f);
            if (!state.Open)
            {
                string held = HeldText(session, section);
                Rect right = row.Right(Mathf.Min(Fit(DimMiniRightStyle, held, 4f), row.Width * 0.4f));
                GUI.Label(right, held, DimMiniRightStyle);
            }
            state.Open = HeaderArrow(ref row, state.Open);
            DrawSectionBox(session, section, row.Left(EditBoxWidth));
            row.Left(2f);
            string tooltip = section.Top != null ? RendererPathOf(section.Top) : "Meshes under no armature of an avatar";
            // The name and badge as Active Shapes draw an outfit's heading (OutfitHeadings cuts the Common row).
            var named = new BaviGeometry.Common.RowCutter(row.Rest);
            OutfitHeadings.Name(ref named, section.Name, section.Badge, tooltip);
            Event e = Event.current;
            if (e.type == EventType.MouseDown && e.button == 0 && row.Rest.Contains(e.mousePosition))
            {
                state.Open = !state.Open;
                e.Use();
            }
        }

        static readonly GUIContent _sectionBoxContent = new GUIContent();

        /// <summary>The heading's box: edits reach every mesh of the section, none, or some (drawn mixed); a click ticks them all, or from all, unticks them.</summary>
        void DrawSectionBox(MeshEditorSession session, OneListModel.Section section, Rect r)
        {
            int ticked = 0;
            foreach (int ownerId in section.Owners) if (session.EditSet.Owners[ownerId].Editable) ticked++;
            bool all = ticked == section.Owners.Count && ticked > 0;
            _sectionBoxContent.tooltip = all ? "Edits reach every mesh under this heading. Untick to leave them all alone."
                : ticked > 0 ? "Edits reach " + ticked + " of " + section.Owners.Count + " meshes under this heading. Click to tick them all."
                : "Edits reach no mesh under this heading. Tick to edit them all.";
            // EditorGUI.Toggle draws the mixed "–" (GUI.Toggle does not), as the entry screen's outfit lines; the tooltip from a label under it.
            Rect box = Middle(r, 16f);
            GUI.Label(box, _sectionBoxContent, GUIStyle.none);
            bool mixed = EditorGUI.showMixedValue;
            EditorGUI.showMixedValue = ticked > 0 && !all;
            bool now = EditorGUI.Toggle(box, all);
            EditorGUI.showMixedValue = mixed;
            if (now == all) return;
            SetEditable(session, section.Owners, !all);
        }

        static void SetEditable(MeshEditorSession session, IEnumerable<int> owners, bool on)
        {
            foreach (int ownerId in owners) session.EditSet.Owners[ownerId].Editable = on;
            session.MarkOverlayDirty();
            SceneView.RepaintAll();
        }

        /// <summary>The heading's ⋮: which meshes edits reach, its meshes' folds (the per-mesh lists), its object in the Hierarchy.</summary>
        void ShowSectionMenu(MeshEditorSession session, OneListModel.Section section, bool perMesh)
        {
            var menu = new GenericMenu();
            var mine = new HashSet<int>(section.Owners);
            menu.AddItem(new GUIContent("Tick Only These Meshes"), false, () =>
            {
                foreach (MeshEditOwner o in session.EditSet.Owners) o.Editable = mine.Contains(o.Id);
                session.MarkOverlayDirty();
                SceneView.RepaintAll();
                Repaint();
            });
            menu.AddItem(new GUIContent("Tick Every Mesh"), false, () =>
            {
                SetEditable(session, System.Linq.Enumerable.Select(session.EditSet.Owners, o => o.Id), true);
                Repaint();
            });
            if (perMesh)
            {
                menu.AddSeparator("");
                menu.AddItem(new GUIContent("Expand Meshes"), false, () => FoldMeshes(session, section, true));
                menu.AddItem(new GUIContent("Collapse Meshes"), false, () => FoldMeshes(session, section, false));
            }
            menu.AddSeparator("");
            if (section.Top != null)
                menu.AddItem(new GUIContent("Select in Hierarchy"), false, () =>
                {
                    Selection.activeTransform = section.Top;
                    EditorGUIUtility.PingObject(section.Top.gameObject);
                });
            else menu.AddDisabledItem(new GUIContent("Select in Hierarchy"));
            menu.ShowAsContext();
        }

        void FoldMeshes(MeshEditorSession session, OneListModel.Section section, bool open)
        {
            foreach (int ownerId in section.Owners) PanelFor(session.EditSet.Owners[ownerId].Renderer).Expanded = open;
            if (open && _meshGroupStates.TryGetValue(section.Key, out OneListSectionState s)) s.Open = true;
            Repaint();
        }

        static string RendererPathOf(Transform t)
        {
            string path = t.name;
            for (Transform p = t.parent; p != null; p = p.parent) path = p.name + "/" + path;
            return path;
        }

        static readonly GUIContent _oneListMeshesContent = new GUIContent("Meshes",
            "Each mesh of this section: its box (whether edits reach it), its painted group and its material limit.");

        /// <summary>
        /// The section's mesh lines under a fold, closed by default, as Combine &amp; Preview Mask folds (the owner, 2026-11-26:
        /// "make it collapsible by default"). Closed, it says what it holds in gray. A section of one mesh shows its line.
        /// </summary>
        void DrawOneListMeshes(MeshEditorSession session, OneListModel.Section section, OneListSectionState state)
        {
            if (section.Owners.Count == 1)
            {
                DrawOneListMeshLine(session, session.EditSet.Owners[section.Owners[0]]);
                return;
            }
            // The package's box (page 37 rule 9: a rarely needed box folds, closed by default): a recessed panel under an
            // 11 px bold caption strip a shade lighter, drawn here so the window's layout keeps its own spacing.
            Rect box = EditorGUILayout.BeginVertical(state.MeshesOpen ? MeshesBoxOpenStyle : MeshesBoxFoldedStyle);
            Rect strip = GUILayoutUtility.GetRect(0f, BaviGui.CaptionHeight, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(box, BaviGui.BoxBodyFill);
                EditorGUI.DrawRect(new Rect(box.x + 1f, strip.y, box.width - 2f, strip.height), BaviGui.CaptionFill);
                if (state.MeshesOpen) EditorGUI.DrawRect(new Rect(box.x + 1f, strip.yMax, box.width - 2f, 1f), BaviGui.InsetBorder);
                DrawFrameOf(box, BaviGui.InsetBorder);
            }
            var row = new RowCutter(new Rect(strip.x + 4f, strip.y, strip.width - 8f, strip.height));
            // Folded, it says what it holds (a count, gray), and a problem: meshes edits do not reach.
            if (!state.MeshesOpen)
            {
                int unticked = 0;
                foreach (int ownerId in section.Owners) if (!session.EditSet.Owners[ownerId].Editable) unticked++;
                string held = section.Owners.Count + " meshes" + (unticked > 0 ? ", " + unticked + " unticked" : "");
                Rect right = row.Right(Mathf.Min(Fit(DimMiniRightStyle, held, 4f), row.Width * 0.5f));
                GUI.Label(right, held, DimMiniRightStyle);
            }
            state.MeshesOpen = HeaderArrow(ref row, state.MeshesOpen);
            state.MeshesOpen = HeaderTitle(ref row, state.MeshesOpen, Mathf.Min(Fit(BaviGui.BoxCaptionStyle, _oneListMeshesContent.text, 2f), row.Width),
                _oneListMeshesContent, BaviGui.BoxCaptionStyle);
            Event e = Event.current;
            if (e.type == EventType.MouseDown && e.button == 0 && row.Rest.Contains(e.mousePosition))
            {
                state.MeshesOpen = !state.MeshesOpen;
                e.Use();
            }
            if (state.MeshesOpen)
                foreach (int ownerId in section.Owners) DrawOneListMeshLine(session, session.EditSet.Owners[ownerId]);
            EditorGUILayout.EndVertical();
        }

        static GUIStyle _meshesBoxOpen, _meshesBoxFolded;
        static GUIStyle MeshesBoxOpenStyle => _meshesBoxOpen ??= new GUIStyle { padding = new RectOffset(1, 1, 1, 2) };
        static GUIStyle MeshesBoxFoldedStyle => _meshesBoxFolded ??= new GUIStyle { padding = new RectOffset(1, 1, 1, 1) };

        static void DrawFrameOf(Rect r, Color c)
        {
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 1f), c);
            EditorGUI.DrawRect(new Rect(r.x, r.yMax - 1f, r.width, 1f), c);
            EditorGUI.DrawRect(new Rect(r.x, r.y, 1f, r.height), c);
            EditorGUI.DrawRect(new Rect(r.xMax - 1f, r.y, 1f, r.height), c);
        }

        /// <summary>A mesh of the section: its header line (tick, name, unsaved dot, Painting, materials), without the fold. A click on it focuses the mesh.</summary>
        void DrawOneListMeshLine(MeshEditorSession session, MeshEditOwner owner)
        {
            bool clicked = Event.current.type == EventType.MouseDown && Event.current.button == 0;
            Vector2 pointer = Event.current.mousePosition;
            Rect line = DrawSectionHeader(session, owner, PanelFor(owner.Renderer), asLine: true);
            // Shift+D (Show Mesh in List): the mesh's line at the top.
            if (Event.current.type == EventType.Repaint && _revealOwner == owner.Id && !_revealRow) FinishReveal(line.y);
            if (clicked && line.Contains(pointer) && MeshEditorSession.Instance == session) session.FocusOwner(owner.Id);
        }

        /// <summary>[B] name ........ [⚠][⋮][lock], for every mesh of the row.</summary>
        void DrawOneListRow(MeshEditorSession session, OneListModel.Section section, OneListModel.Row row)
        {
            bool active = false, anyLocked = false, allLocked = true, noPair = false, anyHolder = false;
            foreach (OneListModel.Holder h in row.Holders)
            {
                MeshEditOwner owner = session.EditSet.Owners[h.Owner];
                int index = owner.Groups.Groups.IndexOf(h.Group);
                if (index < 0) continue;
                anyHolder = true;
                active |= owner.Groups.ActiveIndex == index;
                anyLocked |= h.Group.IsLocked;
                allLocked &= h.Group.IsLocked;
                noPair |= !ShowsMasks && session.ShowsNoPairMark(owner, index);
            }
            allLocked &= anyHolder;   // a stale row with no group left is not "locked on every mesh"
            bool ambiguous = row.Ambiguous.Count > 0;

            Rect r = GUILayoutUtility.GetRect(0f, RowHeight, GUILayout.ExpandWidth(true));
            DrawRowBackground(r, active);
            var cut = new RowCutter(new Rect(r.x + 4f, r.y, r.width - 8f, r.height));
            Rect badge = cut.Left(14f);
            Rect lockRect = cut.Right(16f);
            Rect menu = cut.Right(18f);
            Rect warn = noPair || ambiguous ? cut.Right(16f) : default;

            int type = Mathf.Clamp((int)row.Kind, 0, 2);
            _rowScratch.text = _badges[type];
            _rowScratch.tooltip = _badgeTips[type];
            GUI.Label(badge, _rowScratch, BadgeStyle);

            GUIStyle nameStyle = active ? RowNameBoldStyle : RowNameStyle;
            _rowScratch.text = Ellipsize(row.Name, nameStyle, cut.Rest.width);
            _rowScratch.tooltip = OneListRowTooltip(session, section, row);
            if (GUI.Button(cut.Rest, _rowScratch, nameStyle))
            {
                OneListModel.Holder first = null;
                foreach (OneListModel.Holder h in row.Painted()) { first = h; break; }
                first ??= row.Holders[0];
                int index = session.EditSet.Owners[first.Owner].Groups.Groups.IndexOf(first.Group);
                if (index >= 0) session.ChooseInOneList(first.Owner, index);
                SceneView.RepaintAll();
                Repaint();
            }

            if (noPair || ambiguous)
            {
                var icon = new GUIContent(WarnIcon.image, ambiguous ? OneListAmbiguousText(session, row) : _noPairContent.tooltip);
                GUI.Label(Middle(warn, 16f), icon);
            }
            if (GUI.Button(Middle(menu, 16f), MenuIcon, EditorStyles.iconButton))
                ShowOneListRowMenu(session, section, row);

            // Mixed locks: the lock drawn faint, its tooltip names the meshes it locks; a click locks them all.
            _rowScratch.text = string.Empty;
            _rowScratch.tooltip = allLocked ? "Locked on every mesh: tools will not modify this group"
                : anyLocked ? "Locked on " + MeshNames(session, row, h => h.Group.IsLocked) + " only. Click to lock it on every mesh."
                : "Lock this group on every mesh";
            Color color = GUI.color;
            if (anyLocked && !allLocked) GUI.color = new Color(color.r, color.g, color.b, color.a * 0.5f);
            bool clickedLock = GUI.Toggle(Middle(lockRect, 16f), anyLocked, _rowScratch, LockStyle);
            GUI.color = color;
            if (clickedLock != anyLocked)
            {
                // From mixed a click locks every mesh; otherwise it flips them all.
                session.SetOneListLocked(row, anyLocked && !allLocked || clickedLock);
                Repaint();
            }
        }

        /// <summary>"On Body, Shirt. Not on Pocket: its skin does not use this bone."</summary>
        static string OneListRowTooltip(MeshEditorSession session, OneListModel.Section section, OneListModel.Row row)
        {
            var sb = new StringBuilder();
            sb.Append(row.Kind == VertexGroupType.Mask ? "Click to paint this mask and use it as the tool mask on " : "Click to paint this group on ");
            sb.Append(MeshNames(session, row, h => true)).Append('.');
            var lacking = new List<string>();
            foreach (int ownerId in section.Owners)
                if (!row.Holds(ownerId)) lacking.Add(MeshName(session.EditSet.Owners[ownerId]));
            if (lacking.Count > 0)
            {
                sb.Append(" Not on ").Append(string.Join(", ", lacking)).Append(row.Kind == VertexGroupType.Mask ? ": they are not sculpted while it is the tool mask."
                    : row.Bone != null ? ": a Draw stroke adds it where the skin uses this bone (Add missing bone groups)." : ".");
            }
            return sb.ToString();
        }

        static string OneListAmbiguousText(MeshEditorSession session, OneListModel.Row row)
        {
            var names = new List<string>();
            foreach (int ownerId in row.Ambiguous) names.Add(MeshName(session.EditSet.Owners[ownerId]));
            return $"{string.Join(", ", names)} has more than one group for {row.Name}, so this row paints none of them there. Choose one in that mesh's Painting menu.";
        }

        static string MeshNames(MeshEditorSession session, OneListModel.Row row, Func<OneListModel.Holder, bool> which)
        {
            var names = new List<string>();
            foreach (OneListModel.Holder h in row.Holders)
            {
                if (!which(h)) continue;
                string name = MeshName(session.EditSet.Owners[h.Owner]);
                if (!names.Contains(name)) names.Add(name);
            }
            return string.Join(", ", names);
        }

        static string MeshName(MeshEditOwner owner) => owner.Renderer != null ? owner.Renderer.name : "a missing mesh";

        /// <summary>The section's operations mask, chosen by name for each of its meshes; a mesh without it is blocked.</summary>
        void DrawOneListOperationsMask(MeshEditorSession session, OneListModel.Section section)
        {
            var names = new List<string>();
            foreach (int ownerId in section.Owners)
                foreach (VertexGroup g in session.EditSet.Owners[ownerId].Groups.Groups)
                    if (g != null && g.Type == VertexGroupType.Mask && !names.Contains(g.Name)) names.Add(g.Name);
            // What the meshes use now: one name, none, or a mix.
            string current = null;
            bool none = true, mixed = false, first = true;
            foreach (int ownerId in section.Owners)
            {
                MeshEditOwner owner = session.EditSet.Owners[ownerId];
                int index = ownerId == session.FocusedOwnerId ? session.MaskGroupIndex : owner.WeightOperationMaskIndex;
                string name = index >= 0 && index < owner.Groups.Groups.Count ? owner.Groups.Groups[index].Name : null;
                bool blocked = index == MeshEditorSession.BlockedMaskIndex;
                if (name == null && blocked) continue;   // a mesh without the section's mask
                if (first) { current = name; first = false; }
                else if (current != name) mixed = true;
                none &= name == null;
            }
            var labels = new GUIContent[names.Count + 1];
            labels[0] = new GUIContent("None");
            for (int i = 0; i < names.Count; i++) labels[i + 1] = new GUIContent(MenuSafeShapeName(names[i]));
            int chosen = none ? 0 : Mathf.Max(0, names.IndexOf(current) + 1);
            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = 110f;
            EditorGUI.showMixedValue = mixed;
            EditorGUI.BeginChangeCheck();
            int now = EditorGUILayout.Popup(_oneListOperationsMaskContent, chosen, labels);
            bool changed = EditorGUI.EndChangeCheck();
            EditorGUI.showMixedValue = false;
            EditorGUIUtility.labelWidth = labelWidth;
            if (changed) session.SetOneListOperationsMask(section, now == 0 ? null : names[now - 1]);
        }

        static readonly GUIContent _oneListOperationsMaskContent = new GUIContent("Operations mask",
            "Limits Weight Tools Assign and smoothing operations on this section's meshes, by the mask's name. A mesh without " +
            "that mask is left as it is. Clean, Normalize All Bones, and brushes ignore this mask.");

        // ── The row menu ──

        void ShowOneListRowMenu(MeshEditorSession session, OneListModel.Section section, OneListModel.Row row)
        {
            var menu = new GenericMenu();
            bool canEdit = false;
            foreach (OneListModel.Holder h in row.Painted()) canEdit |= !h.Group.IsLocked;
            bool hasSymmetry = session.EditData != null;

            void Item(string label, bool enabled, string undoName, Action<MeshEditorSession, VertexGroupCollection, int> op)
            {
                if (!enabled) { menu.AddDisabledItem(new GUIContent(label)); return; }
                menu.AddItem(new GUIContent(label), false, () => RunOnOneListRow(session, row, undoName, op));
            }

            Item("Invert Weights", canEdit, "Invert Weights", (s, g, i) => g.InvertWeightsOnGroup(i));
            float threshold = WeightToolSettings.CleanBelow;
            Item($"Clean (threshold {threshold:G3})", canEdit, "Clean Weights", (s, g, i) => g.CleanWeightsOnGroup(i, threshold));
            menu.AddSeparator("");
            Item("Flip (X axis)", canEdit && hasSymmetry, "Flip Weights",
                (s, g, i) => s.BorrowSymmetryMap(SymmetryAxis.X, map => g.FlipWeights(i, map)));
            Item("Mirror Across (X axis)", canEdit && hasSymmetry, "Mirror Weights Across",
                (s, g, i) => s.BorrowSymmetryMap(SymmetryAxis.X, map => g.MirrorAcrossWeights(i, map)));
            menu.AddSeparator("");
            // Each mesh copies to its own partner of this bone.
            Item("Copy Weights → Partner (mirrored)", canEdit && hasSymmetry && row.Kind != VertexGroupType.Mask, "Copy Weights to Partner",
                (s, g, i) =>
                {
                    int partner = g.FindCounterpartGroup(i);
                    if (partner >= 0 && !g.Groups[partner].IsLocked)
                        s.BorrowSymmetryMap(SymmetryAxis.X, map => g.CopyWeightsMirrored(i, partner, map));
                });

            // Set L↔R mapping (bone rows): one rule for every mesh, from this section's other bones.
            if (row.Kind == VertexGroupType.Bone)
            {
                int added = 0;
                foreach (OneListModel.Row other in section.Rows)
                {
                    if (other == row || other.Kind != VertexGroupType.Bone) continue;
                    string src = row.Name, dst = other.Name;
                    menu.AddItem(new GUIContent($"Set L↔R Mapping/→ {MenuSafeShapeName(dst)}"), false, () =>
                    {
                        BoneSideDetectionGUI.AddCustomMapping(src, dst);
                        Repaint();
                    });
                    if (++added >= 32) break;
                }
            }

            menu.AddSeparator("");
            bool allLocked = true;
            foreach (OneListModel.Holder h in row.Holders) allLocked &= h.Group.IsLocked;
            menu.AddItem(new GUIContent(allLocked ? "Unlock" : "Lock"), false, () =>
            {
                if (MeshEditorSession.Instance != session) return;
                session.SetOneListLocked(row, !allLocked);
                Repaint();
            });

            if (row.Kind != VertexGroupType.Bone)
            {
                menu.AddSeparator("");
                menu.AddItem(new GUIContent(row.Kind == VertexGroupType.Mask ? "Delete Mask…" : "Delete Group…"), false,
                    () => ConfirmAndDeleteOneListRow(session, row));
            }
            menu.ShowAsContext();
        }

        /// <summary>
        /// A row's weight item on every mesh that has the row and edits reach, as one undo step (as the Weight Tools do;
        /// the per-mesh row menu writes outside the history). A locked group is left alone.
        /// </summary>
        void RunOnOneListRow(MeshEditorSession session, OneListModel.Row row, string undoName, Action<MeshEditorSession, VertexGroupCollection, int> op)
        {
            RunOnOneListRowCore(session, row, undoName, op);
            Repaint();
        }

        internal static void RunOnOneListRowCore(MeshEditorSession session, OneListModel.Row row, string undoName, Action<MeshEditorSession, VertexGroupCollection, int> op)
        {
            if (MeshEditorSession.Instance != session) return;
            var holders = new List<OneListModel.Holder>();
            foreach (OneListModel.Holder h in row.Painted())
            {
                MeshEditOwner owner = session.EditSet.Owners[h.Owner];
                if (owner.Editable && owner.Visible && !h.Group.IsLocked && owner.Groups.Groups.Contains(h.Group)) holders.Add(h);
            }
            if (holders.Count == 0) return;
            session.BeginOwnerWeightEvent();
            try
            {
                session.RecordUndo(undoName);
                foreach (OneListModel.Holder h in holders)
                    session.RunForOwner(h.Owner, () =>
                    {
                        int index = session.VertexGroups.Groups.IndexOf(h.Group);
                        if (index < 0) return;
                        using (session.GuardSingleMeshWeights(true)) op(session, session.VertexGroups, index);
                        if (h.Group.Type == VertexGroupType.Bone) session.CommitBoneWeightChanges();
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

        /// <summary>Asks first, naming the meshes, then removes the row's custom group or mask from each of them.</summary>
        void ConfirmAndDeleteOneListRow(MeshEditorSession session, OneListModel.Row row)
        {
            if (MeshEditorSession.Instance != session) return;
            string meshes = MeshNames(session, row, h => true);
            if (!EditorUtility.DisplayDialog(row.Kind == VertexGroupType.Mask ? "Delete Mask" : "Delete Group",
                    GroupDeleteConfirmationText(row.Name, meshes), "Delete", "Cancel"))
                return;
            if (MeshEditorSession.Instance != session) return;
            foreach (OneListModel.Holder h in row.Holders)
                RunOwnerAction(session, h.Owner, () =>
                {
                    int index = session.VertexGroups.Groups.IndexOf(h.Group);
                    if (index >= 0) MeshBatchCommands.RemoveMask(session, index);
                });
            session.MarkOverlayDirty();
            SceneView.RepaintAll();
        }
    }
}
