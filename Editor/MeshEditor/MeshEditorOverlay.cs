using BaviGeometry.Common;
using BaviGeometry.MeshEditor.UI;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.MeshEditor;
using BaviGeometry.MeshEditor.SculptTools;
using UnityEditor;
using UnityEditor.Overlays;
using UnityEditor.Toolbars;
using UnityEngine;
using UnityEngine.UIElements;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// SceneView Overlay toolbar that appears when the mesh editor session is active.
    /// Single horizontal bar docked in the top toolbar zone. Unity's built-in overflow
    /// chevron (>>) handles items that don't fit the current SceneView width.
    /// </summary>
    [Overlay(typeof(SceneView), "bmesh-editor-toolbar", "Mesh Editor",
        defaultLayout = Layout.HorizontalToolbar, defaultDockZone = DockZone.TopToolbar, defaultDockPosition = DockPosition.Top)]
    public class MeshEditorOverlay : ToolbarOverlay
    {
        readonly OverlayPlacement.Watcher _place = new OverlayPlacement.Watcher();

        public MeshEditorOverlay() : base(
            // The tool and what a click selects; the pivot and orientation (2.0.38: the owner wants them
            // to the left); then the brush and transform knobs ending in Proportional Editing: the weight
            // brushes' paint mode and rate (only while one is the tool), the falloff and Connected Only
            // (every tool's), Proportional Editing. The knobs sit left of Proportional but are not its.
            ToolSelectorElement.Id,
            SelectModeElement.Id,
            PivotSelectorElement.Id,
            OrientationSelectorElement.Id,
            WeightBlendModeElement.Id,
            WeightPaintRateElement.Id,
            ToolFalloffElement.Id,
            ProportionalToggleElement.Id,
            SymmetryToggleElement.Id,
            SaveElement.Id
        )
        { }

        public override void OnCreated()
        {
            base.OnCreated();
            OverlayPlacement.SetDisplayed(this, MeshEditorSession.IsActive, _place);
            EditorApplication.update += PollSessionState;
        }

        public override void OnWillBeDestroyed()
        {
            EditorApplication.update -= PollSessionState;
            base.OnWillBeDestroyed();
        }

        void PollSessionState()
        {
            bool shouldShow = MeshEditorSession.IsActive;
            OverlayPlacement.SetDisplayed(this, shouldShow, _place);
        }

        public override VisualElement CreatePanelContent() => new Label("Mesh Editor");
    }

    // ────────────────────────────────────────────────────────────────
    // Tool Selector: Unified dropdown for all tools
    // ────────────────────────────────────────────────────────────────

    [EditorToolbarElement(Id, typeof(SceneView))]
    class ToolSelectorElement : EditorToolbarDropdown, IAccessContainerWindow
    {
        public const string Id = "MeshEditor/ToolSelector";
        public EditorWindow containerWindow { get; set; }
        IVisualElementScheduledItem _refreshSchedule;

        public ToolSelectorElement()
        {
            text = "Tool: Move";
            tooltip = "Active tool";
            clicked += ShowDropdown;
            _refreshSchedule = schedule.Execute(RefreshText).Every(200);
            RegisterCallback<DetachFromPanelEvent>(evt => _refreshSchedule?.Pause());
        }

        void RefreshText()
        {
            if (!MeshEditorSession.IsActive) return;
            var active = MeshEditorSession.Instance.ActiveTool;
            for (int i = 0; i < ToolList.All.Length; i++)
            {
                if (ToolList.All[i].Tool == active)
                {
                    string name = ToolList.All[i].Name;
                    text = ToolbarStyle.Short ? name : $"Tool: {name}";
                    tooltip = $"Tool: {ToolList.Label(i).Replace(" (", " (")}. Click to see all tools.";
                    return;
                }
            }
        }

        void ShowDropdown()
        {
            if (!MeshEditorSession.IsActive) return;
            // The same list as the Shift+right-click menu's Tool submenu (ToolList, 2.0.69).
            var menu = new GenericMenu();
            ToolList.AddTo(menu, MeshEditorSession.Instance, "");
            menu.ShowAsContext();
        }
    }

    // ────────────────────────────────────────────────────────────────
    // Pivot Selector: Active / Median
    // ────────────────────────────────────────────────────────────────

    [EditorToolbarElement(Id, typeof(SceneView))]
    class PivotSelectorElement : EditorToolbarDropdown, IAccessContainerWindow
    {
        public const string Id = "MeshEditor/PivotSelector";
        public EditorWindow containerWindow { get; set; }
        IVisualElementScheduledItem _refreshSchedule;

        public PivotSelectorElement()
        {
            text = "Pvt: Median";
            tooltip = "Transform pivot point";
            clicked += ShowDropdown;
            _refreshSchedule = schedule.Execute(RefreshText).Every(200);
            RegisterCallback<DetachFromPanelEvent>(evt => _refreshSchedule?.Pause());
        }

        void RefreshText()
        {
            if (!MeshEditorSession.IsActive) return;
            PivotMode pivot = MeshEditorSession.Instance.Pivot;
            Texture2D picture = ToolbarStyle.Icons ? ToolbarStyle.Builtin(pivot == PivotMode.Median ? "ToolHandleCenter" : "ToolHandlePivot") : null;
            icon = picture;
            text = picture != null ? "" : ToolbarStyle.Short ? pivot.ToString() : $"Pvt: {pivot}";
            tooltip = $"Pivot: {Label(pivot)}. The point that Rotate and Scale pivot around: the selection's median or the active vertex.";
        }

        /// <summary>
        /// Blender's names (2.0.69, the owner's decision 9): Median Point; Active Vertex rather than
        /// Blender's Active Element, as it turns about the active vertex also in edge and face mode.
        /// </summary>
        internal static string Label(PivotMode pivot) => pivot == PivotMode.Median ? "Median Point" : "Active Vertex";

        void ShowDropdown()
        {
            var menu = new GenericMenu();
            // Median Point first, as Blender lists it.
            foreach (PivotMode pivot in new[] { PivotMode.Median, PivotMode.Active })
            {
                PivotMode p = pivot;
                menu.AddItem(new GUIContent(Label(p)), MeshEditorSession.IsActive && MeshEditorSession.Instance.Pivot == p, () =>
                {
                    if (!MeshEditorSession.IsActive) return;
                    MeshEditorSession.Instance.Pivot = p;
                    RefreshText();
                    SceneView.RepaintAll();
                });
            }
            menu.ShowAsContext();
        }
    }

    // ────────────────────────────────────────────────────────────────
    // Orientation Selector: Global / Local / Normal
    // ────────────────────────────────────────────────────────────────

    [EditorToolbarElement(Id, typeof(SceneView))]
    class OrientationSelectorElement : EditorToolbarDropdown, IAccessContainerWindow
    {
        public const string Id = "MeshEditor/OrientationSelector";
        public EditorWindow containerWindow { get; set; }
        IVisualElementScheduledItem _refreshSchedule;

        public OrientationSelectorElement()
        {
            text = "Ori: Global";
            tooltip = "Transform handle orientation";
            clicked += ShowDropdown;
            _refreshSchedule = schedule.Execute(RefreshText).Every(200);
            RegisterCallback<DetachFromPanelEvent>(evt => _refreshSchedule?.Pause());
        }

        void RefreshText()
        {
            if (!MeshEditorSession.IsActive) return;
            TransformOrientation orientation = MeshEditorSession.Instance.Orientation;
            Texture2D picture = !ToolbarStyle.Icons ? null
                : orientation == TransformOrientation.Global ? ToolbarStyle.Builtin("ToolHandleGlobal")
                : orientation == TransformOrientation.Local ? ToolbarStyle.Builtin("ToolHandleLocal")
                : ToolbarIconTexture.Get(ToolbarIconTexture.Kind.OrientNormal);
            icon = picture;
            text = picture != null ? "" : ToolbarStyle.Short ? orientation.ToString() : $"Ori: {orientation}";
            tooltip = $"Orientation: {orientation}. The axes that the gizmo and entered values use: world, mesh local, or surface normal.";
        }

        void ShowDropdown()
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Global"), MeshEditorSession.IsActive && MeshEditorSession.Instance.Orientation == TransformOrientation.Global, () =>
            {
                if (MeshEditorSession.IsActive)
                {
                    MeshEditorSession.Instance.Orientation = TransformOrientation.Global;
                    RefreshText();
                    SceneView.RepaintAll();
                }
            });
            menu.AddItem(new GUIContent("Local"), MeshEditorSession.IsActive && MeshEditorSession.Instance.Orientation == TransformOrientation.Local, () =>
            {
                if (MeshEditorSession.IsActive)
                {
                    MeshEditorSession.Instance.Orientation = TransformOrientation.Local;
                    RefreshText();
                    SceneView.RepaintAll();
                }
            });
            menu.AddItem(new GUIContent("Normal"), MeshEditorSession.IsActive && MeshEditorSession.Instance.Orientation == TransformOrientation.Normal, () =>
            {
                if (MeshEditorSession.IsActive)
                {
                    MeshEditorSession.Instance.Orientation = TransformOrientation.Normal;
                    RefreshText();
                    SceneView.RepaintAll();
                }
            });
            menu.ShowAsContext();
        }
    }

    // ────────────────────────────────────────────────────────────────
    // Symmetry Toggles: X, Y, Z
    // ────────────────────────────────────────────────────────────────

    [EditorToolbarElement(Id, typeof(SceneView))]
    class SymmetryToggleElement : EditorToolbarDropdownToggle, IAccessContainerWindow
    {
        public const string Id = "MeshEditor/SymmetryToggle";
        public EditorWindow containerWindow { get; set; }
        IVisualElementScheduledItem _refreshSchedule;

        public SymmetryToggleElement()
        {
            text = "Sym";
            tooltip = "Symmetry. The toggle turns X symmetry on or off; the dropdown contains axis options, Side Lock X, Presets, Center Line, Unpaired Points, and Pose.";
            this.RegisterValueChangedCallback(OnToggleChanged);
            dropdownClicked += ShowDropdown;
            _refreshSchedule = schedule.Execute(RefreshState).Every(200);
            RegisterCallback<DetachFromPanelEvent>(evt => _refreshSchedule?.Pause());
        }

        void OnToggleChanged(ChangeEvent<bool> evt)
        {
            if (!MeshEditorSession.IsActive) return;
            MeshEditorSession.Instance.SymmetryXEnabled = evt.newValue;
            SceneView.RepaintAll();
        }

        void RefreshState()
        {
            if (!MeshEditorSession.IsActive) return;
            var s = MeshEditorSession.Instance;
            SetValueWithoutNotify(s.SymmetryXEnabled);
            string axes = "";
            if (s.SymmetryXEnabled) axes += "X";
            if (s.SymmetryYEnabled) axes += "Y";
            if (s.SymmetryZEnabled) axes += "Z";
            icon = ToolbarStyle.Icons ? ToolbarIconTexture.Get(ToolbarIconTexture.Kind.Symmetry) : null;
            text = ToolbarStyle.Icons ? axes
                : ToolbarStyle.Short ? (axes.Length > 0 ? $"Sym {axes}" : "Sym")
                : axes.Length > 0 ? $"Sym: {axes}" : "Sym: Off";
            tooltip = Tooltip(axes);
        }

        /// <summary>
        /// The Sym button's tooltip (2.0.85, short): the axes, the preset in force (or the two settings when
        /// they match none), and where the rest is. The whole sentence of each setting is in the menu's labels.
        /// </summary>
        internal static string Tooltip(string axes)
        {
            SymmetryPresets.Preset preset = SymmetryPresets.Current;
            string settings = preset != null
                ? $"Preset {preset.Name}: {preset.When}"
                : $"{MirrorMatchMenu.Describe(MeshEditorSession.CentreBlend)}. {MirrorMatchMenu.Describe(MeshEditorSession.MirrorMatch)}";
            return $"Symmetry: {(axes.Length > 0 ? axes : "off")}. {settings}.\n" +
                   $"The toggle turns X on and off{UI.Shortcuts.ShortcutRegistry.Paren("symmetry.x")}; the arrow has the axes, Side Lock X, Presets, Center Line, Unpaired Points and Pose. " +
                   "Shift+right-click ▸ Symmetry ▸ Diagnostics checks the mesh and colors what the mirror does.";
        }

        void ShowDropdown()
        {
            if (!MeshEditorSession.IsActive) return;
            BuildMenu(MeshEditorSession.Instance).ShowAsContext();
        }

        /// <summary>The Sym ▾ menu for <paramref name="s"/>, built apart from showing it so a test can read its items.</summary>
        internal static GenericMenu BuildMenu(MeshEditorSession s)
        {
            var menu = new GenericMenu();
            // The keys in force, as the Shift+right-click Symmetry shows them (2.0.90; the ▾ had none).
            string Key(string id) => UI.Shortcuts.ShortcutRegistry.Hint(id);
            menu.AddItem(new GUIContent("X Axis" + Key("symmetry.x")), s.SymmetryXEnabled, () => { s.SymmetryXEnabled = !s.SymmetryXEnabled; SceneView.RepaintAll(); });
            menu.AddItem(new GUIContent("Y Axis" + Key("symmetry.y")), s.SymmetryYEnabled, () => { s.SymmetryYEnabled = !s.SymmetryYEnabled; SceneView.RepaintAll(); });
            menu.AddItem(new GUIContent("Z Axis" + Key("symmetry.z")), s.SymmetryZEnabled, () => { s.SymmetryZEnabled = !s.SymmetryZEnabled; SceneView.RepaintAll(); });
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("Side Lock X" + Key("symmetry.sideLockX")), s.SideLockX, () => { s.SideLockX = !s.SideLockX; SceneView.RepaintAll(); });
            menu.AddSeparator("");
            // Presets, Centre Line, Unpaired Points and Pose: the same items as Shift+right-click ▸ Symmetry.
            // The fills' own spatial fallback toggle is gone (2.0.85): they follow Unpaired Points.
            MirrorMatchMenu.AddTo(menu, "");
            return menu;
        }
    }

    // ────────────────────────────────────────────────────────────────
    // Exit and Save
    // ────────────────────────────────────────────────────────────────

    /// <summary>
    /// The toolbar's only save control. Nothing is written to disk and no renderer is repointed
    /// until the user has seen the review of every change and chosen what to keep; the old
    /// quick-save, Save As and per-shape saves wrote a version without that review.
    /// The element id is unchanged so saved toolbar layouts keep their slot.
    /// </summary>
    [EditorToolbarElement(Id, typeof(SceneView))]
    class SaveElement : EditorToolbarButton, IAccessContainerWindow
    {
        public const string Id = "MeshEditor/Save";
        public EditorWindow containerWindow { get; set; }

        public SaveElement()
        {
            text = "Exit and Save\u2026";
            tooltip = "Exit and Save (" + UI.Shortcuts.ShortcutRegistry.KeyText("session.exitTab") + "): review all unsaved changes, choose which ones to keep, and exit edit mode.";
            clicked += () =>
            {
                if (MeshEditorSession.IsActive) MeshEditorSession.RequestExit();
            };
            schedule.Execute(() => text = ToolbarStyle.Short ? "Exit\u2026" : "Exit and Save\u2026").Every(200);
        }
    }

    [EditorToolbarElement(Id, typeof(SceneView))]
    class WeightBlendModeElement : EditorToolbarDropdown, IAccessContainerWindow
    {
        public const string Id = "MeshEditor/WeightBlendMode";
        public EditorWindow containerWindow { get; set; }
        IVisualElementScheduledItem _refreshSchedule;
        internal static readonly WeightBlendMode[] SupportedModes = {
            WeightBlendMode.Replace,
            WeightBlendMode.Add,
            WeightBlendMode.Subtract,
        };

        public WeightBlendModeElement()
        {
            text = "Paint: Replace";
            tooltip = "Blend mode for paint tools that write weights directly";
            clicked += ShowDropdown;
            _refreshSchedule = schedule.Execute(RefreshState).Every(200);
            RegisterCallback<DetachFromPanelEvent>(evt => _refreshSchedule?.Pause());
        }

        void RefreshState()
        {
            if (!MeshEditorSession.IsActive)
            {
                style.display = DisplayStyle.None;
                return;
            }

            var session = MeshEditorSession.Instance;
            bool visible = IsDirectWeightBlendTool(session.ActiveTool);
            style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            if (!visible) return;

            WeightBlendMode mode = NormalizeSupportedMode(session.SculptBrush.PaintBlendMode);
            if (session.SculptBrush.PaintBlendMode != mode)
                session.SculptBrush.PaintBlendMode = mode;

            text = ToolbarStyle.Short ? GetLabel(mode) : $"Paint: {GetLabel(mode)}";
        }

        void ShowDropdown()
        {
            if (!MeshEditorSession.IsActive) return;

            var session = MeshEditorSession.Instance;
            if (!IsDirectWeightBlendTool(session.ActiveTool)) return;

            var menu = new GenericMenu();
            WeightBlendMode currentMode = NormalizeSupportedMode(session.SculptBrush.PaintBlendMode);
            if (session.SculptBrush.PaintBlendMode != currentMode)
                session.SculptBrush.PaintBlendMode = currentMode;

            for (int i = 0; i < SupportedModes.Length; i++)
            {
                WeightBlendMode captured = SupportedModes[i];
                menu.AddItem(new GUIContent(GetLabel(captured)), currentMode == captured, () =>
                {
                    session.SculptBrush.PaintBlendMode = captured;
                    SceneView.RepaintAll();
                });
            }

            menu.ShowAsContext();
        }

        /// <summary>
        /// The paint mode one step on (Replace, Add, Subtract, wrapping round): the bindable key "Cycle Paint
        /// Mode" (2.0.90). Returns the status line, or null when the tool has no paint mode.
        /// </summary>
        internal static string CycleMode(MeshEditorSession session)
        {
            if (!IsDirectWeightBlendTool(session.ActiveTool)) return null;
            WeightBlendMode current = NormalizeSupportedMode(session.SculptBrush.PaintBlendMode);
            int at = System.Array.IndexOf(SupportedModes, current);
            WeightBlendMode next = SupportedModes[(at + 1) % SupportedModes.Length];
            session.SculptBrush.PaintBlendMode = next;
            return "Paint Mode: " + GetLabel(next);
        }

        internal static bool IsDirectWeightBlendTool(EditorTool tool)
        {
            return tool == EditorTool.WeightPaintDraw
                || tool == EditorTool.WeightGradientFill
                || tool == EditorTool.WeightLineFill
                || tool == EditorTool.WeightFloodFill;
        }

        internal static string GetLabel(WeightBlendMode mode)
        {
            return mode switch
            {
                WeightBlendMode.Replace => "Replace",
                WeightBlendMode.Add => "Add",
                WeightBlendMode.Subtract => "Subtract",
                WeightBlendMode.Multiply => "Multiply",
                _ => mode.ToString()
            };
        }

        internal static WeightBlendMode NormalizeSupportedMode(WeightBlendMode mode)
        {
            return mode == WeightBlendMode.Multiply ? WeightBlendMode.Replace : mode;
        }
    }

}
