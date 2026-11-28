using BaviGeometry.Common;
using BaviGeometry.Shapes;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using BaviGeometry.MeshEditor;
using BaviGeometry.MeshEditor.Core;

namespace BaviGeometry.MeshEditor.UI
{
    /// <summary>Blendshapes tab: the shape list with per-shape actions, the mixer, mask box, and bake.</summary>
    public partial class MeshEditorWindow : EditorWindow
    {
        // ──────────────────────────────────────────────────
        // Blendshapes Tab
        // ──────────────────────────────────────────────────

        void DrawBlendshapesTab()
        {
            if (_activeIndex < 0 || _activeIndex >= _entries.Count) return;

            DrawBlendShapeManagement();
        }

        // ──────────────────────────────────────────────────
        // Blendshape Management
        // ──────────────────────────────────────────────────

        void DrawBlendShapeManagement()
        {
            DrawBlendShapeMixer();
        }

        // ──────────────────────────────────────────────────
        // Blendshape Mixer
        // ──────────────────────────────────────────────────

        void DrawBlendShapeMixer()
        {
            EnsureLegacyClampDisabled();

            // ─── Gate: the entire mixer body is only meaningful during an
            // edit session. Outside edit mode, every operation that mutated
            // blendshapes had a parallel "no session" code path that wrote
            // directly to disk — that path was hard to keep bug-free and
            // hid changes from the user (no real-time preview). Gating the
            // UI behind a session collapses the workflow to one path:
            // enter edit mode, see your changes live, save on Exit.
            if (!MeshEditorSession.IsActive
                || MeshEditorSession.Instance.ActiveRenderer != _entries[_activeIndex].Renderer)
            {
                EditorGUILayout.HelpBox(
                    "Enter Edit Mode to view and modify blendshapes.\n" +
                    "All changes are previewed live and saved when you exit.",
                    MessageType.Info);
                if (GUILayout.Button("Enter Edit Mode", GUILayout.Height(28)))
                {
                    EnterEditMode();
                    Repaint();
                }
                return;
            }

            var activeRenderer = _entries[_activeIndex].Renderer;
            Mesh _liveMixerMesh = GetMeshFromRenderer(activeRenderer);
            int _liveBlendCount = _liveMixerMesh != null ? _liveMixerMesh.blendShapeCount : 0;
            if (_mixerPopulatedFor != activeRenderer || _mixerEntries.Count != _liveBlendCount)
                SoftRefreshMixerEntries();

            // ─── Find (new shapes come from the command bar; the slider range is in the options bar) ───
            float sliderMin = _rangeMins[_mixerRangeIndex];
            float sliderMax = _rangeMaxs[_mixerRangeIndex];
            var session = MeshEditorSession.Instance;

            Rect top = GUILayoutUtility.GetRect(0f, RowHeight, GUILayout.ExpandWidth(true));
            _panel.Search ??= new SearchField();
            _panel.ShapeFilter = _panel.Search.OnGUI(Middle(top, LineHeight), _panel.ShapeFilter);
            EditorGUILayout.Space(4);

            // ─── Shape list: Basis, the draft, then the shapes ───
            _panel.ShapeListLimit = ResolveLimit(_panel.ShapeListLimit, ShapeListLimitPref, DefaultShapeListLimit);
            _mixerScrollPos = BeginSizedList(_mixerScrollPos, _panel.ShapeListContent, _panel.ShapeListLimit);

            DrawBasisRow(session);

            string filter = _panel.ShapeFilter;
            // One badge column for the whole list, so every row's slider starts at the same x.
            float badgeWidth = 0f;
            foreach (var entry in _mixerEntries) if (entry.IsEmptyNewShape) badgeWidth = PillBadgeWidth(NewBadgeText);
            int shown = 0;
            for (int i = 0; i < _mixerEntries.Count; i++)
            {
                var me = _mixerEntries[i];
                // Basis stays listed; shape rows follow the Find text.
                if (!string.IsNullOrEmpty(filter) &&
                    (me.Name ?? string.Empty).IndexOf(filter, System.StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                // And the search above the sections, for every mesh at once (page 50, S-5).
                if (!MatchesSearch(me.Name)) continue;
                shown++;
                DrawShapeRow(session, me, i, sliderMin, sliderMax, badgeWidth);
            }
            if (shown == 0 && _mixerEntries.Count > 0)
            {
                Rect none = GUILayoutUtility.GetRect(0f, RowHeight, GUILayout.ExpandWidth(true));
                GUI.Label(new Rect(none.x + 24f, none.y, none.width - 24f, none.height), "No shape matches the search.", DimLabelStyle);
            }

            _panel.ShapeListContent = EndSizedList(_panel.ShapeListContent);
            _panel.ShapeListLimit = DrawListResizeGrip(_panel.ShapeListLimit, ShapeListLimitPref);

            // Live sync: when mixer values change, push them to SMR / composite.
            if (_mixerDirty)
            {
                _mixerDirty = false;
                PushMixerToSMR();
            }

            // The session reconfigures SMR weights on shape switch
            // (ConfigureSmrWeightsForEdit forces the active shape to 0). Re-push
            // mixer state so non-active weights survive the switch.
            int currentActive = session.ActiveBlendShapeIndex;
            if (currentActive != _lastPreviewedActiveShape)
            {
                _lastPreviewedActiveShape = currentActive;
                PushMixerToSMR();
            }

            // ─── Combine & preview mask ───
            Rect caption = GUILayoutUtility.GetRect(0f, RowHeight, GUILayout.ExpandWidth(true));
            _panel.CombineOpen = EditorGUI.Foldout(Middle(caption, LineHeight), _panel.CombineOpen, _combineContent, true, SubFoldoutStyle);
            if (!_panel.CombineOpen) return;

            EditorGUILayout.BeginVertical(IndentedStyle);
            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = 110f;
            _mixedShapeName = EditorGUILayout.TextField(_combinedNameContent, _mixedShapeName);
            DrawMixerMaskFields(session);
            EditorGUIUtility.labelWidth = labelWidth;

            EditorGUILayout.Space(2);
            Rect buttons = GUILayoutUtility.GetRect(0f, LineHeight + 2f, GUILayout.ExpandWidth(true));
            float half = (buttons.width - Gap) * 0.5f;
            if (GUI.Button(new Rect(buttons.x, buttons.y + 1f, half, LineHeight), _copyFromMeshContent))
            {
                CopyWeightsFromSMR();
                PushMixerToSMR();
            }
            using (new EditorGUI.DisabledScope(!HasMixerSelection()))
            {
                if (GUI.Button(new Rect(buttons.x + half + Gap, buttons.y + 1f, half, LineHeight), _mixBakeContent))
                    BakeMixedBlendShape();
            }
            EditorGUILayout.EndVertical();
        }

        static readonly GUIContent _basisRowContent = new GUIContent("Basis", "Sculpt the Basis itself");
        const string NewBadgeText = "New";
        static readonly GUIContent _newBadgeContent = new GUIContent(string.Empty,
            "Added this session and still empty. Exit and Save… leaves it out unless you sculpt it, " +
            "or tick its row in the review to keep it empty.");
        static readonly GUIContent _targetContent = new GUIContent(string.Empty,
            "Edit target: sculpt and transform edits on this mesh go to this shape. Preview values stay independent.");
        static readonly GUIContent _previewContent = new GUIContent(string.Empty, "Include this shape in the preview");
        static readonly GUIContent _invContent = new GUIContent("Inv", "Invert this preview weight");
        static readonly GUIContent _combineContent = new GUIContent("Combine & Preview Mask",
            "Bake the previewed shapes of this mesh into one shape, and limit the preview with a mask.");
        static readonly GUIContent _combinedNameContent = new GUIContent("Combined name", "Name of the shape Mix & Bake creates");
        static readonly GUIContent _copyFromMeshContent = new GUIContent("Copy from Mesh", "Reload the preview values from the mesh");
        static readonly GUIContent _mixBakeContent = new GUIContent("Mix & Bake", "Create one shape from the previewed shapes and their weights");
        static GUIContent _menuIcon;
        static GUIContent MenuIcon => _menuIcon ??= EditorGUIUtility.TrIconContent("_Menu", "More actions for this row");

        static GUIStyle _subFoldoutStyle, _indentedStyle, _newNameStyle, _newNameBoldStyle;
        static GUIStyle SubFoldoutStyle => _subFoldoutStyle ??= new GUIStyle(EditorStyles.foldout) { fontStyle = FontStyle.Bold };
        static GUIStyle IndentedStyle => _indentedStyle ??= new GUIStyle { padding = new RectOffset(14, 0, 2, 0) };
        // A shape added this session and still empty reads italic, badge or no badge.
        static GUIStyle NewNameStyle => _newNameStyle ??= new GUIStyle(RowNameStyle) { fontStyle = FontStyle.Italic };
        static GUIStyle NewNameBoldStyle => _newNameBoldStyle ??= new GUIStyle(RowNameStyle) { fontStyle = FontStyle.BoldAndItalic };

        /// <summary>
        /// The columns every row of the shape list shares, so Basis, the new shape and the shapes
        /// line up: [target][preview] name ........ [slider][value][Inv][⋮]
        /// </summary>
        struct ShapeRowColumns
        {
            public Rect Radio, Check, Name, Badge, Slider, Field, Inv, Menu;

            public ShapeRowColumns(Rect r, float badgeWidth = 0f)
            {
                var row = new RowCutter(new Rect(r.x + 4f, r.y, r.width - 8f, r.height));
                Radio = row.Left(16f);
                Check = row.Left(16f);
                Menu = row.Right(18f);
                Inv = row.Right(30f);
                Field = row.Right(40f);
                Slider = row.Right(Mathf.Clamp(row.Width * 0.4f, 48f, 200f));
                Badge = badgeWidth > 0f ? row.Right(badgeWidth) : default;
                Name = row.Rest;
            }

            /// <summary>The slider, value and Inv columns as one rectangle.</summary>
            public Rect Values => new Rect(Slider.x, Slider.y, Inv.xMax - Slider.x, Slider.height);
        }

        bool TargetRadio(Rect r, bool isTarget) =>
            GUI.Toggle(Middle(r, 16f), isTarget, _targetContent, EditorStyles.radioButton) && !isTarget;

        /// <summary>Basis: [target] name ........ [⋮]. Its menu discards unsaved base-mesh edits.</summary>
        void DrawBasisRow(MeshEditorSession session)
        {
            Rect r = GUILayoutUtility.GetRect(0f, RowHeight, GUILayout.ExpandWidth(true));
            bool isTarget = session.Mode == EditingMode.ModifyBaseMesh;
            bool dirty = session.IsShapeDirty(MeshEditorSession.BasisTarget);
            DrawRowBackground(r, isTarget);
            var c = new ShapeRowColumns(r);

            bool select = TargetRadio(c.Radio, isTarget);
            GUIStyle style = isTarget ? RowNameBoldStyle : RowNameStyle;
            _rowScratch.text = Ellipsize(dirty ? "* " + _basisRowContent.text : _basisRowContent.text, style, c.Name.width);
            _rowScratch.tooltip = _basisRowContent.tooltip;
            if (GUI.Button(c.Name, _rowScratch, style) && !isTarget) select = true;
            if (select)
            {
                session.SwitchBlendShape(MeshEditorSession.BasisTarget, null);
                SceneView.RepaintAll();
            }
            if (GUI.Button(Middle(c.Menu, 16f), MenuIcon, EditorStyles.iconButton))
                ShowBasisMenu(session, dirty);
        }

        void ShowBasisMenu(MeshEditorSession session, bool dirty)
        {
            var menu = new GenericMenu();
            int ownerId = session.FocusedOwnerId;
            if (dirty)
                menu.AddItem(new GUIContent("Discard Unsaved Basis Edits…"), false,
                    () => ConfirmAndDiscard(session, ownerId, MeshEditorSession.BasisTarget));
            else
                menu.AddDisabledItem(new GUIContent("Discard Unsaved Basis Edits…"));
            menu.ShowAsContext();
        }

        /// <summary>
        /// Asks first, outside any mesh view, then discards one mesh's unsaved Basis edits.
        /// Nothing is written to disk; the exit review still lists what remains.
        /// </summary>
        void ConfirmAndDiscard(MeshEditorSession session, int ownerId, int target)
        {
            if (MeshEditorSession.Instance != session || ownerId < 0 || ownerId >= session.EditSet.Owners.Count) return;
            var owner = session.EditSet.Owners[ownerId];
            string meshName = owner.Renderer != null ? owner.Renderer.name : "this mesh";
            bool dirty = false;
            session.RunForOwner(ownerId, () => dirty = session.IsShapeDirty(target));
            if (!dirty) return;
            if (!EditorUtility.DisplayDialog("Discard Unsaved Basis Edits",
                    BasisDiscardConfirmationText(meshName), "Discard", "Cancel"))
                return;
            if (MeshEditorSession.Instance != session) return;
            RunOwnerAction(session, ownerId, () => DiscardTarget(session, target));
        }

        /// <summary>Discards the unsaved edits of one target on the mesh in view.</summary>
        internal static void DiscardTarget(MeshEditorSession session, int target)
        {
            session.DiscardShapeChanges(target);
            session.MarkOverlayDirty();
            SceneView.RepaintAll();
        }

        /// <summary>What the Basis discard confirmation says.</summary>
        internal static string BasisDiscardConfirmationText(string meshName) =>
            $"Discard the unsaved sculpt on the Basis of {meshName}?\n\nThe Basis " +
            "goes back to its saved state. Shapes and their unsaved edits are kept.";

        readonly GUIContent _rowScratch = new GUIContent();

        /// <summary>[target][preview] name [New] ... [slider][value][Inv][⋮]</summary>
        void DrawShapeRow(MeshEditorSession session, MixerEntry me, int entryIndex, float sliderMin, float sliderMax,
            float badgeWidth = 0f)
        {
            Rect r = GUILayoutUtility.GetRect(0f, RowHeight, GUILayout.ExpandWidth(true));
            bool isTarget = session.ActiveBlendShapeIndex == me.Index;
            bool dirty = session.IsShapeDirty(me.Index);
            DrawRowBackground(r, isTarget);

            var c = new ShapeRowColumns(r, badgeWidth);
            Rect radio = c.Radio, check = c.Check, menu = c.Menu, inv = c.Inv, field = c.Field, slider = c.Slider;
            Rect nameRect = c.Name;

            if (GUI.Toggle(Middle(radio, 16f), isTarget, _targetContent, EditorStyles.radioButton) && !isTarget)
            {
                session.SwitchBlendShape(me.Index, me.Name);
                SceneView.RepaintAll();
            }

            EditorGUI.BeginChangeCheck();
            me.Included = GUI.Toggle(Middle(check, 16f), me.Included, _previewContent, EditorStyles.toggle);
            if (EditorGUI.EndChangeCheck()) _mixerDirty = true;

            string text = dirty ? "* " + me.Name : me.Name;
            GUIStyle nameStyle = me.IsEmptyNewShape
                ? (isTarget ? NewNameBoldStyle : NewNameStyle)
                : (isTarget ? RowNameBoldStyle : RowNameStyle);
            _rowScratch.text = Ellipsize(text, nameStyle, nameRect.width);
            _rowScratch.tooltip = me.Name;
            if (GUI.Button(nameRect, _rowScratch, nameStyle))
            {
                me.Included = !me.Included;
                _mixerDirty = true;
            }
            // Only a shape added this session and still empty carries the badge; the column is
            // there for every row of such a list, so the sliders line up.
            if (me.IsEmptyNewShape && c.Badge.width > 0f)
            {
                PillBadge(c.Badge, NewBadgeText);
                GUI.Label(c.Badge, _newBadgeContent);
            }

            // Dim the value controls when the shape is not previewed; touching them includes it.
            Color color = GUI.color;
            if (!me.Included) GUI.color = new Color(color.r, color.g, color.b, 0.5f);
            EditorGUI.BeginChangeCheck();
            me.Weight = EditorGUI.FloatField(Middle(field, LineHeight), me.Weight);
            me.Weight = SnappingSlider(Middle(slider, LineHeight), me.Weight, sliderMin, sliderMax);
            if (EditorGUI.EndChangeCheck())
            {
                me.Included = true;
                _mixerDirty = true;
            }
            GUI.color = color;

            if (GUI.Button(Middle(inv, LineHeight), _invContent, EditorStyles.miniButton))
            {
                me.Weight = -me.Weight;
                _mixerDirty = true;
            }
            if (GUI.Button(Middle(menu, 16f), MenuIcon, EditorStyles.iconButton))
                ShowShapeContextMenu(entryIndex);
        }

        void ShowShapeContextMenu(int entryIndex)
        {
            var me = _mixerEntries[entryIndex];
            var menu = new GenericMenu();
            var shapeId = me.Id;
            void AddShapeMenuItem(GUIContent content, bool selected, GenericMenu.MenuFunction action)
            {
                AddOwnerItem(menu, content, selected, () => {
                    entryIndex = _mixerEntries.FindIndex(entry => entry.Id == shapeId);
                    if (entryIndex < 0) return;
                    me = _mixerEntries[entryIndex];
                    action();
                });
            }

            // Mirror submenu with direction options
            AddShapeMenuItem(new GUIContent("Mirror/L \u2192 R"), false, () => MirrorBlendShape(entryIndex, ShapeMirrorDirection.LeftToRight));
            AddShapeMenuItem(new GUIContent("Mirror/R \u2192 L"), false, () => MirrorBlendShape(entryIndex, ShapeMirrorDirection.RightToLeft));
            AddShapeMenuItem(new GUIContent("Mirror/Both Sides (Symmetric)"), false, () => MirrorBlendShape(entryIndex, ShapeMirrorDirection.BothSides));

            // Mirror reference toggle: Basis (canonical symmetric rest pose) vs Active
            // (current visible/deformed layout). Persists on the session.
            var sessionForRefSubmenu = MeshEditorSession.Instance;
            if (sessionForRefSubmenu != null)
            {
                menu.AddSeparator("Mirror/");
                bool basisChecked = sessionForRefSubmenu.MirrorReference == MirrorReference.Basis;
                AddShapeMenuItem(new GUIContent("Mirror/Reference \u25b8 Basis"), basisChecked,
                    () => sessionForRefSubmenu.MirrorReference = MirrorReference.Basis);
                AddShapeMenuItem(new GUIContent("Mirror/Reference \u25b8 Active"), !basisChecked,
                    () => sessionForRefSubmenu.MirrorReference = MirrorReference.Active);
            }

            AddShapeMenuItem(new GUIContent("Apply to Basis"), false, () => ApplyBlendShapeToBasis(entryIndex));

            // Split into L + R \u2014 sharp seam by default; soft-seam variants expose
            // the centerFalloff blend so the user can soften the L/R boundary.
            // NOTE: GenericMenu interprets "/" as a submenu separator, so flat
            // labels must use "\u2013" or "\u2192" instead. See DATA_MANAGEMENT.md.
            AddShapeMenuItem(new GUIContent("Split into L + R \u2014 Sharp Seam"), false, () => SplitBlendShapeLR(entryIndex, 0f));
            AddShapeMenuItem(new GUIContent("Split into L + R \u2014 Soft Seam (0.02)"), false, () => SplitBlendShapeLR(entryIndex, 0.02f));
            AddShapeMenuItem(new GUIContent("Split into L + R \u2014 Soft Seam (0.05)"), false, () => SplitBlendShapeLR(entryIndex, 0.05f));

            // Find L/R partner for merge
            string partner = ShapeEditing.FindMirrorName(me.Name);
            int partnerIdx = _mixerEntries.FindIndex(e => e.Name == partner);
            var partnerId = partnerIdx >= 0 ? _mixerEntries[partnerIdx].Id : ShapeId.None;
            if (partnerIdx >= 0 && partnerIdx != entryIndex)
                AddShapeMenuItem(new GUIContent($"Merge with '{partner}'"), false, () => { int currentPartner = _mixerEntries.FindIndex(entry => entry.Id == partnerId); if (currentPartner >= 0) MergeBlendShapeLR(entryIndex, currentPartner); });
            else
                menu.AddDisabledItem(new GUIContent("Merge L+R (no partner found)"));

            // The shape toggle setup (2.0.97): the Advanced Shape Transfer component carries this shape onto the
            // outfit at upload, and a VRCFury toggle turns it on and off. It opens with this body and this shape
            // ticked; Set Up there is the one click. Through a hook in Common: the Mesh Editor does not reference
            // Shape Transfer (page 02). The shape is used once the edit is saved.
            menu.AddSeparator("");
            {
                var body = _entries[_activeIndex].Renderer as SkinnedMeshRenderer;
                var toggleItem = new GUIContent("Shape Toggle Setup (Outfit Follows)…");
                if (body != null && ShapeToggleHook.Available)
                    AddShapeMenuItem(toggleItem, false, () => ShapeToggleHook.OpenSetup(body, new[] { me.Name }));
                else menu.AddDisabledItem(toggleItem);
            }

            // Per-shape discard. Saving has no per-shape entry: nothing is written until the
            // exit review, which lists every change. Discarding asks first for the same reason.
            menu.AddSeparator("");
            {
                bool shapeDirty = MeshEditorSession.Instance.IsShapeDirty(me.Index);
                if (shapeDirty)
                    AddShapeMenuItem(new GUIContent("Discard Unsaved Edits…"), false, () => DiscardSingleShape(me.Index, me.Name));
                else
                    menu.AddDisabledItem(new GUIContent("Discard Unsaved Edits…"));
            }

            // Rename is always available for existing shapes
            menu.AddSeparator("");
            AddShapeMenuItem(new GUIContent("Rename"), false, () =>
            {
                BlendShapeRenamePopup.Show(me.Name, me.Index, this);
            });

            // Duplicate / Delete / Reorder — always available in-session.
            menu.AddSeparator("");
            AddShapeMenuItem(new GUIContent("Duplicate"), false, () => DuplicateBlendShape(entryIndex));
            AddShapeMenuItem(new GUIContent("Delete"), false, () => DeleteBlendShape(entryIndex));

            {
                Mesh ctxMesh = GetMeshFromRenderer(_entries[_activeIndex].Renderer);
                menu.AddSeparator("");
                if (me.Index > 0)
                    AddShapeMenuItem(new GUIContent("Move Up"), false, () => MoveBlendShape(entryIndex, -1));
                else
                    menu.AddDisabledItem(new GUIContent("Move Up"));

                if (ctxMesh != null && me.Index < ctxMesh.blendShapeCount - 1)
                    AddShapeMenuItem(new GUIContent("Move Down"), false, () => MoveBlendShape(entryIndex, 1));
                else
                    menu.AddDisabledItem(new GUIContent("Move Down"));
            }

            menu.ShowAsContext();
        }

        void DiscardSingleShape(int shapeIndex, string shapeName)
        {
            if (!MeshEditorSession.IsActive) return;
            var session = MeshEditorSession.Instance;
            string meshName = session.ActiveRenderer != null ? session.ActiveRenderer.name : "this mesh";
            if (!EditorUtility.DisplayDialog("Discard Unsaved Edits", DiscardConfirmationText(shapeName, meshName),
                    "Discard", "Cancel"))
                return;
            session.DiscardShapeChanges(shapeIndex);
            SceneView.RepaintAll();
        }

        /// <summary>What the discard confirmation says: which shape, on which mesh, and what stays.</summary>
        internal static string DiscardConfirmationText(string shapeName, string meshName) =>
            $"Discard the unsaved sculpt on '{shapeName}' ({meshName})?\n\n" +
            "The shape goes back to its saved state. Renames and other list changes are kept; " +
            "the exit review still lists them.";

        /// <summary>
        /// Rename a blendshape on the active mesh through the session. The shape keeps its
        /// identity (and any unsaved sculpt); the save dialog shows one row for it.
        /// </summary>
        internal void RenameBlendShapeOnMesh(int shapeIndex, string oldName, string newName)
        {
            var session = ActiveSessionForEntries();
            if (session == null) return;
            RenameBlendShapeById(session.CursorForTarget(shapeIndex).Id, oldName, newName);
        }

        internal void RenameBlendShapeById(ShapeId id, string oldName, string newName)
        {
            if (string.IsNullOrWhiteSpace(newName) || newName == oldName) return;

            var session = ActiveSessionForEntries();
            if (session == null)
            {
                Debug.LogError("[Mesh Editor] Rename requires an active edit session on this renderer.");
                return;
            }

            if (session.Shapes.ContainsName(newName))
            {
                EditorUtility.DisplayDialog("Rename Failed",
                    $"A blendshape named '{newName}' already exists.", "OK");
                return;
            }

            if (!id.IsValid || session.Shapes.FindById(id) == null) return;
            ShapeEditing.Rename(session, id, newName);

            SoftRefreshMixerEntries();
            Repaint();
            SceneView.RepaintAll();
        }

        static void EnsureLegacyClampDisabled()
        {
            if (_legacyClampChecked) return;
            _legacyClampChecked = true;

            if (PlayerSettings.legacyClampBlendShapeWeights)
            {
                PlayerSettings.legacyClampBlendShapeWeights = false;
                Debug.Log("[Mesh Editor] Disabled legacy BlendShape clamping (Player Settings) for extended range support.");
            }
        }

        bool HasMixerSelection()
        {
            foreach (var me in _mixerEntries)
                if (me.Included && me.Weight != 0f) return true;
            return false;
        }

        /// <summary>
        /// A horizontal slider with tick marks at the ends, the quarters and the middle, which
        /// snaps to them when snapping is on.
        /// </summary>
        float SnappingSlider(Rect rect, float value, float min, float max)
        {
            float range = max - min;
            float step = range / 4f;
            float[] snaps = { min, min + step, min + 2f * step, min + 3f * step, max };

            if (Event.current.type == EventType.Repaint)
            {
                const float thumbHalf = 6f;
                float left = rect.x + thumbHalf, width = rect.width - thumbHalf * 2f;
                Color tick = EditorGUIUtility.isProSkin ? new Color(1f, 1f, 1f, 0.18f) : new Color(0f, 0f, 0f, 0.2f);
                for (int i = 0; i < snaps.Length; i++)
                {
                    float x = Mathf.Round(left + (snaps[i] - min) / range * width);
                    bool major = i == 0 || i == snaps.Length - 1 || Mathf.Approximately(snaps[i], 0f);
                    float h = major ? 8f : 4f;
                    EditorGUI.DrawRect(new Rect(x, rect.center.y - h * 0.5f, 1f, h), tick);
                }
            }

            float newValue = GUI.HorizontalSlider(rect, value, min, max);
            if (_sliderSnapping && !Mathf.Approximately(newValue, value))
            {
                for (int i = 0; i < snaps.Length; i++)
                {
                    if (Mathf.Abs(newValue - snaps[i]) <= _snapThreshold)
                    {
                        newValue = snaps[i];
                        break;
                    }
                }
            }
            return newValue;
        }

        void CopyWeightsFromSMR()
        {
            if (MeshEditorSession.IsActive) { SoftRefreshMixerEntries(); return; }
            if (_activeIndex < 0 || _activeIndex >= _entries.Count) return;
            var entry = _entries[_activeIndex];
            if (!(entry.Renderer is SkinnedMeshRenderer smr)) return;

            Mesh mesh = smr.sharedMesh;
            if (mesh == null) return;

            // Ensure mixer entries are populated
            if (_mixerEntries.Count == 0 || _mixerPopulatedFor != entry.Renderer)
                RefreshMixerEntries();

            foreach (var me in _mixerEntries)
            {
                float w = smr.GetBlendShapeWeight(me.Index);
                me.Weight = w;
                me.Included = w != 0f;
            }
        }

        // Phase F/G: push mixer state to the SMR live during an edit session.
        // With Phase G the editor owns the visible mesh: ALL non-active SMR weights
        // are forced to 0 so the SMR contributes nothing on top, and our composite
        // hook adds the included shapes' contributions back in (so we can also
        // multiply them by the mask). The mixer's Included/Weight is the sole
        // source of truth and is mirrored to the session via SetMixerCompositeShapes.
        void PushMixerToSMR()
        {
            if (!MeshEditorSession.IsActive) return;
            var session = MeshEditorSession.Instance;
            var smr = session.ActiveRenderer as SkinnedMeshRenderer;
            var owner = session.EditSet.Owners[session.FocusedOwnerId];
            foreach (var me in _mixerEntries)
            {
                var id = session.IdAtMeshIndex(me.Index);
                if (id.IsValid) owner.Preview[id] = new ShapePreviewState { Included = me.Included, Weight = me.Weight };
            }
            if (session.EditSet.Owners.Count > 1) {
                session.RefreshDisplayComposite(); SceneView.RepaintAll(); return;
            }
            if (session.ActiveMesh == null) return;
            int active = session.ActiveBlendShapeIndex;
            int count = session.ActiveMesh.blendShapeCount;

            // Editor-owned composite: zero every SMR weight; the active shape's
            // deltas are baked into ActiveMesh and non-active shapes are added by
            // DisplayCompositeAfterApply.
            for (int i = 0; smr != null && i < count; i++)
                smr.SetBlendShapeWeight(i, 0f);

            // Build the contribution list (active excluded, only Included rows
            // with non-zero weight) for the composite.
            var contribs = new System.Collections.Generic.List<MeshEditorSession.MixerShapeContribution>();
            foreach (var me in _mixerEntries)
            {
                if (me.Index < 0 || me.Index >= count) continue;
                if (me.Index == active) continue;
                if (!me.Included) continue;
                if (me.Weight == 0f) continue;
                contribs.Add(new MeshEditorSession.MixerShapeContribution { Index = me.Index, Weight = me.Weight });
            }
            session.SetMixerCompositeShapes(contribs);
            SceneView.RepaintAll();
        }

        // Mixer mask fields (Phase E): the mask that limits previewed and mixed shapes of this
        // mesh, stored on the session so the display composite and the bake read one value.
        static readonly GUIContent _maskGroupContent = new GUIContent("Mask",
            "Multiplies the previewed and mixed shapes by this mask. Painted (1) = full effect, unpainted (0) = none.");
        static readonly GUIContent _invertMaskContent = new GUIContent("Invert mask", "Use (1 - mask) instead of the mask");
        static readonly GUIContent _splitOutputContent = new GUIContent("Split output",
            "Mix & Bake makes two shapes: '<name>_SplitA' with the mask and '<name>_SplitB' with the inverted mask.");

        void DrawMixerMaskFields(MeshEditorSession session)
        {
            var vgroups = session.VertexGroups;
            var maskNames = new List<GUIContent> { new GUIContent("None") };
            var maskIndices = new List<int> { -1 };
            if (vgroups != null)
            {
                for (int i = 0; i < vgroups.Groups.Count; i++)
                {
                    var g = vgroups.Groups[i];
                    if (g != null && g.Type == VertexGroupType.Mask)
                    {
                        maskNames.Add(new GUIContent(g.Name));
                        maskIndices.Add(i);
                    }
                }
            }
            if (maskNames.Count == 1) maskNames[0] = new GUIContent("None (this mesh has no masks)");

            int currentSel = Mathf.Max(0, maskIndices.IndexOf(session.MixerMaskGroupIndex));
            using (new EditorGUI.DisabledScope(maskNames.Count == 1))
            {
                int newSel = EditorGUILayout.Popup(_maskGroupContent, currentSel, maskNames.ToArray());
                if (newSel != currentSel) session.MixerMaskGroupIndex = maskIndices[newSel];
            }

            using (new EditorGUI.DisabledScope(session.MixerMaskGroupIndex < 0))
            {
                bool newInvert = EditorGUILayout.Toggle(_invertMaskContent, session.MixerMaskInvert);
                if (newInvert != session.MixerMaskInvert) session.MixerMaskInvert = newInvert;

                bool newSplit = EditorGUILayout.Toggle(_splitOutputContent, _mixerSplitOutput && session.MixerMaskGroupIndex >= 0);
                if (newSplit != _mixerSplitOutput && session.MixerMaskGroupIndex >= 0)
                {
                    _mixerSplitOutput = newSplit;
                    EditorPrefs.SetBool("BMeshEditor_MixerSplitOutput", _mixerSplitOutput);
                }
            }
        }

        void RefreshMixerEntries() {
            if (MeshEditorSession.IsActive) { SoftRefreshMixerEntries(); return; }
            _mixerEntries.Clear();
            _mixerPopulatedFor = null;
            if (_activeIndex < 0 || _activeIndex >= _entries.Count) return;

            var entry = _entries[_activeIndex];
            Mesh mesh = GetMeshFromRenderer(entry.Renderer);
            if (mesh == null) return;

            _mixerPopulatedFor = entry.Renderer;
            for (int i = 0; i < mesh.blendShapeCount; i++)
            {
                _mixerEntries.Add(new MixerEntry
                {
                    Name = mesh.GetBlendShapeName(i),
                    Index = i,
                    Included = false,
                    Weight = _defaultWeight
                });
            }
        }

        void BakeMixedBlendShape()
        {
            var session = ActiveSessionForEntries();
            if (session == null) return;

            // Split Output toggle: with a mixer mask, Mix & Bake produces two complementary shapes.
            if (_mixerSplitOutput && session.HasMixerMask)
            {
                BakeMixedBlendShapeSplit();
                return;
            }

            List<(ShapeId id, float weight)> contributions = CollectMixerContributions(session);
            if (contributions.Count == 0) return;

            if (_overwriteCheck && session.Shapes.ContainsName(_mixedShapeName))
            {
                if (!EditorUtility.DisplayDialog(
                    "Overwrite Blendshape?",
                    $"A blendshape named '{_mixedShapeName}' already exists.\nOverwrite it?",
                    "Overwrite", "Cancel"))
                    return;
            }

            ShapeId result = ShapeEditing.Mix(session, contributions, _mixedShapeName);
            if (!result.IsValid) return;

            SoftRefreshMeshes();
            SoftRefreshMixerEntries();
            string suffix = session.HasMixerMask
                ? $" with mask '{session.VertexGroups.Groups[session.MixerMaskGroupIndex].Name}'{(session.MixerMaskInvert ? " (inverted)" : "")}"
                : "";
            BaviLog.Detail($"[Mesh Editor] Baked mixed blendshape '{_mixedShapeName}' from {contributions.Count} shapes{suffix}.");
        }

        /// <summary>Included mixer rows with a non-zero weight, as (shape id, weight).</summary>
        List<(ShapeId id, float weight)> CollectMixerContributions(MeshEditorSession session)
        {
            var list = new List<(ShapeId id, float weight)>();
            foreach (var me in _mixerEntries)
            {
                if (!me.Included || me.Weight == 0f) continue;
                ShapeId id = session.IdAtMeshIndex(me.Index);
                if (id.IsValid) list.Add((id, me.Weight));
            }
            return list;
        }

        /// <summary>The session bound to the active entry's renderer, or null.</summary>
        MeshEditorSession ActiveSessionForEntries()
        {
            if (_activeIndex < 0 || _activeIndex >= _entries.Count) return null;
            var session = MeshEditorSession.Instance;
            return session != null && session.ActiveRenderer == _entries[_activeIndex].Renderer ? session : null;
        }

        // Bake two complementary shapes from one mix: _SplitA uses the mask, _SplitB the inverted mask.
        void BakeMixedBlendShapeSplit()
        {
            var session = ActiveSessionForEntries();
            if (session == null)
            {
                Debug.LogWarning("[Mesh Editor] Split Output requires an active edit session.");
                return;
            }
            if (!session.HasMixerMask)
            {
                Debug.LogWarning("[Mesh Editor] Split Output requires a mixer mask on this renderer.");
                return;
            }

            List<(ShapeId id, float weight)> contributions = CollectMixerContributions(session);
            if (contributions.Count == 0) return;

            string nameA = _mixedShapeName + "_SplitA";
            string nameB = _mixedShapeName + "_SplitB";
            if (_overwriteCheck && (session.Shapes.ContainsName(nameA) || session.Shapes.ContainsName(nameB)))
            {
                if (!EditorUtility.DisplayDialog(
                        "Overwrite Blendshapes?",
                        $"'{nameA}' and/or '{nameB}' already exist.\nOverwrite?",
                        "Overwrite", "Cancel"))
                    return;
            }

            (ShapeId a, ShapeId b) = ShapeEditing.MixSplit(session, contributions, _mixedShapeName);
            if (!a.IsValid && !b.IsValid)
            {
                Debug.LogWarning("[Mesh Editor] Split Output produced no displacement on either side.");
                return;
            }

            SoftRefreshMeshes();
            SoftRefreshMixerEntries();
            string maskName = session.VertexGroups.Groups[session.MixerMaskGroupIndex].Name;
            BaviLog.Detail($"[Mesh Editor] Split '{_mixedShapeName}' via mask '{maskName}' → '{nameA}' + '{nameB}'.");
        }

        // ──────────────────────────────────────────────────
        // Mirror / Merge / Apply-to-Basis
        // ──────────────────────────────────────────────────

        void MirrorBlendShape(int entryIndex, ShapeMirrorDirection direction)
        {
            var session = ActiveSessionForEntries();
            if (session == null) return;
            ShapeId id = session.IdAtMeshIndex(_mixerEntries[entryIndex].Index);
            if (!id.IsValid) return;
            ShapeEditing.Mirror(session, id, direction);
            SoftRefreshMeshes();
            SoftRefreshMixerEntries();
        }

        void MergeBlendShapeLR(int entryIndexA, int entryIndexB)
        {
            var session = ActiveSessionForEntries();
            if (session == null) return;
            ShapeId a = session.IdAtMeshIndex(_mixerEntries[entryIndexA].Index);
            ShapeId b = session.IdAtMeshIndex(_mixerEntries[entryIndexB].Index);
            if (!a.IsValid || !b.IsValid) return;
            ShapeEditing.MergeLR(session, a, b);
            SoftRefreshMeshes();
            SoftRefreshMixerEntries();
        }

        void SplitBlendShapeLR(int entryIndex, float centerFalloff = 0f)
        {
            var session = ActiveSessionForEntries();
            if (session == null) return;
            ShapeId id = session.IdAtMeshIndex(_mixerEntries[entryIndex].Index);
            if (!id.IsValid) return;
            ShapeEditing.SplitLR(session, id, centerFalloff);
            SoftRefreshMeshes();
            SoftRefreshMixerEntries();
        }

        void ApplyBlendShapeToBasis(int entryIndex)
        {
            var session = ActiveSessionForEntries();
            if (session == null) return;
            var me = _mixerEntries[entryIndex];
            ShapeId id = session.IdAtMeshIndex(me.Index);
            if (!id.IsValid) return;

            if (!EditorUtility.DisplayDialog(
                "Apply to Basis",
                $"Apply '{me.Name}' to the Basis at 100% weight?\n\nAn inverted " +
                "blendshape will replace it so you can undo this operation.",
                "Apply", "Cancel"))
                return;

            ShapeEditing.ApplyToBasis(session, id);
            SoftRefreshMeshes();
            SoftRefreshMixerEntries();
        }

        // ──────────────────────────────────────────────────
        // Delete / Duplicate / Reorder
        // ──────────────────────────────────────────────────

        void DeleteBlendShape(int entryIndex)
        {
            var session = ActiveSessionForEntries();
            if (session == null) return;
            var me = _mixerEntries[entryIndex];
            ShapeId id = session.IdAtMeshIndex(me.Index);
            if (!id.IsValid) return;

            if (!EditorUtility.DisplayDialog(
                "Delete Blendshape",
                $"Delete '{me.Name}'?\n\nThe shape is removed when you save; you can bring it back from the save dialog.",
                "Delete", "Cancel"))
                return;

            ShapeEditing.Delete(session, id);
            SoftRefreshMeshes();
            SoftRefreshMixerEntries();
        }

        void DuplicateBlendShape(int entryIndex)
        {
            var session = ActiveSessionForEntries();
            if (session == null) return;
            ShapeId id = session.IdAtMeshIndex(_mixerEntries[entryIndex].Index);
            if (!id.IsValid) return;
            ShapeEditing.Duplicate(session, id);
            SoftRefreshMeshes();
            SoftRefreshMixerEntries();
        }

        void MoveBlendShape(int entryIndex, int direction)
        {
            var session = ActiveSessionForEntries();
            if (session == null) return;
            ShapeId id = session.IdAtMeshIndex(_mixerEntries[entryIndex].Index);
            if (!id.IsValid) return;
            ShapeEditing.Move(session, id, direction);
            SoftRefreshMeshes();
            SoftRefreshMixerEntries();
        }

    }
}
