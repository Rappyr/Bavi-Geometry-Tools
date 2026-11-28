using System;
using UnityEditor;
using UnityEditor.Toolbars;
using UnityEngine;
using UnityEngine.UIElements;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// The view toggles the owner uses often (2026-10-13), as buttons in the Scene toolbar, each
    /// coloured while on: X-Ray (X), Wireframe (Shift+Z), All Vertices (V), Group Weights (2026-11-25: a cycle of Faces,
    /// Dots and Off, its look in its name), Position Info (2.0.59, Docs/31 T4), Vertex Weights (W; "Weight Info" until
    /// 2026-11-25), and the Shape Heatmap (2.0.58, the owner's request; Docs/32), whose
    /// ▾ opens its scale, opacity and counts (2.0.63: they left the panel). Until 2.0.36 they had keys
    /// but no visible control except deep in the Shift+right-click menu's View.
    /// </summary>
    [EditorToolbarElement(Id, typeof(SceneView))]
    class ViewTogglesElement : VisualElement, IAccessContainerWindow
    {
        public const string Id = "MeshEditor/ViewToggles";
        public EditorWindow containerWindow { get; set; }

        static readonly Color ActiveBg = new Color(0.24f, 0.49f, 0.78f);

        /// <summary>
        /// The toggles: the label, the shortcut entry whose key the tooltip names (2.0.90: read from the binding
        /// in force, not typed), what the toggle does, and the setting.
        /// </summary>
        internal static readonly (string Label, string ShortcutId, string What, Func<MeshEditorSession, bool> Get, Action<MeshEditorSession, bool> Set)[] Toggles =
        {
            ("X-Ray", "display.xray", "see and select through the mesh.", s => s.XRayMode, (s, v) => s.XRayMode = v),
            ("Wireframe", "display.wireframe", "the mesh's edges.", s => s.ShowWireframe, (s, v) => s.ShowWireframe = v),
            ("All Vertices", "display.showAllVerts", "a dot on every vertex, not only the selected ones.", s => s.ShowAllVertices, (s, v) => s.ShowAllVertices = v),
            ("Group Weights", "display.groupWeights", "the painted group's weights on the mesh. Each click goes from shaded faces and dots, " +
                "to dots only, to off; pressing a weight tool on the mesh while it is off shows them again.",
                s => s.GroupWeightsView != GroupWeightsView.Off, (s, v) => s.CycleGroupWeightsView()),
            ("Position Info", "display.positionInfo", "while something is selected, its median and its active element as X, Y and Z, Global or in the mesh's own " +
                "coordinates. Type or drag a value to move the selection there.",
                s => Rendering.OverlaySettings.ShowPositionInfo, (s, v) => Rendering.OverlaySettings.ShowPositionInfo = v),
            ("Vertex Weights", "display.weightInfo", "with one vertex selected, its bone weights in a panel.", s => s.ShowWeightInfo, (s, v) => s.ShowWeightInfo = v),
            ("Shape Heatmap", "display.shapeHeatmap", "how far the edited shape moves each vertex, as a tint over the mesh. Black is exactly 0, " +
                "so tiny displacements stand out; the \u25BE beside it sets the scale and opacity, and shows the counts.",
                s => Rendering.OverlaySettings.ShowDisplacement, (s, v) => Rendering.OverlaySettings.ShowDisplacement = v),
        };

        /// <summary>A toggle's tooltip, "X-Ray (X): see and select through the mesh.", with the key in force (none while unbound).</summary>
        internal static string TooltipOf(int index)
            => Toggles[index].Label + UI.Shortcuts.ShortcutRegistry.Paren(Toggles[index].ShortcutId) + ": " + Toggles[index].What;

        /// <summary>The names in the Short toolbar style (<see cref="UI.ToolbarStyle"/>); the full name stays in the tooltip.</summary>
        static readonly string[] ShortLabels = { "X-Ray", "Wire", "All Verts", "Group", "Position", "Vert Weights", "Heatmap" };

        /// <summary>Group Weights' place among <see cref="Toggles"/>: a cycle, its look shown after its name ("Group Weights: Dots").</summary>
        internal const int GroupWeightsIndex = 3;

        /// <summary>The word for a Group Weights look, on the button and in View ▸ Group Weights.</summary>
        internal static string GroupWeightsWord(GroupWeightsView view) => view switch
        {
            GroupWeightsView.Dots => "Dots",
            GroupWeightsView.Off => "Off",
            _ => "Faces",
        };

        /// <summary>A button's text in the style in force: Group Weights carries its look, "Group Weights: Faces" or "Group: Faces".</summary>
        internal static string TextOf(int index, bool compact, GroupWeightsView view)
        {
            string name = compact ? ShortLabels[index] : Toggles[index].Label;
            return index == GroupWeightsIndex ? name + ": " + GroupWeightsWord(view) : name;
        }

        /// <summary>The pictures in the Icons style (2.0.67, the owner: "condense the display panel").</summary>
        static readonly UI.ToolbarIconTexture.Kind[] Icons =
        {
            UI.ToolbarIconTexture.Kind.XRay, UI.ToolbarIconTexture.Kind.Wireframe, UI.ToolbarIconTexture.Kind.AllVertices,
            UI.ToolbarIconTexture.Kind.GroupWeights, UI.ToolbarIconTexture.Kind.PositionInfo, UI.ToolbarIconTexture.Kind.WeightInfo, UI.ToolbarIconTexture.Kind.Heatmap,
        };

        // Words and icons are separate buttons: a button that holds an image no longer sizes itself by its text.
        readonly Button[] _buttons = new Button[Toggles.Length];
        readonly Button[] _iconButtons = new Button[Toggles.Length];
        readonly IVisualElementScheduledItem _refreshSchedule;

        /// <summary>Group Weights' picture: shaded faces, or dots alone while its look is Dots.</summary>
        Image _groupWeightsPicture;

        /// <summary>The style Group Weights' width was last measured for: its button keeps the width of its longest look, so a click never moves the buttons after it.</summary>
        bool? _measuredCompact;

        public ViewTogglesElement()
        {
            style.flexDirection = FlexDirection.Row;
            for (int i = 0; i < Toggles.Length; i++)
            {
                int index = i;
                var button = new Button(() => Flip(index)) { text = Toggles[i].Label, tooltip = TooltipOf(i) };
                button.style.height = 20;
                button.style.paddingLeft = 6;
                button.style.paddingRight = 6;
                button.style.marginLeft = 0;
                button.style.marginRight = 0;
                bool first = i == 0;
                button.style.borderTopLeftRadius = button.style.borderBottomLeftRadius = first ? 3 : 0;
                button.style.borderTopRightRadius = button.style.borderBottomRightRadius = 0;
                _buttons[i] = button;
                Add(button);
            }
            for (int i = 0; i < Toggles.Length; i++)
            {
                int index = i;
                var button = new Button(() => Flip(index)) { tooltip = TooltipOf(i) };
                button.style.height = 20;
                button.style.paddingLeft = button.style.paddingRight = 4;
                button.style.marginLeft = 0;
                button.style.marginRight = 0;
                bool first = i == 0;
                button.style.borderTopLeftRadius = button.style.borderBottomLeftRadius = first ? 3 : 0;
                button.style.borderTopRightRadius = button.style.borderBottomRightRadius = 0;
                var picture = new Image { image = UI.ToolbarIconTexture.Get(Icons[i]), scaleMode = ScaleMode.ScaleToFit };
                picture.style.width = 16;
                picture.style.height = 16;
                picture.style.alignSelf = Align.Center;
                if (i == GroupWeightsIndex) _groupWeightsPicture = picture;
                button.Add(picture);
                button.style.display = DisplayStyle.None;
                _iconButtons[i] = button;
                Insert(Toggles.Length + i, button);
            }
            // The Shape Heatmap's settings, beside its button (the last).
            Button settings = null;
            settings = new Button(() => OpenHeatmapSettings(settings))
            {
                text = "▾",
                tooltip = "Shape Heatmap settings: the scale (log or linear, its top), the opacity, and how many vertices are displaced.",
            };
            settings.style.height = 20;
            settings.style.width = 16;
            settings.style.paddingLeft = settings.style.paddingRight = 0;
            settings.style.marginLeft = settings.style.marginRight = 0;
            settings.style.borderTopLeftRadius = settings.style.borderBottomLeftRadius = 0;
            settings.style.borderTopRightRadius = settings.style.borderBottomRightRadius = 3;
            Add(settings);
            _refreshSchedule = schedule.Execute(Refresh).Every(100);
            RegisterCallback<DetachFromPanelEvent>(evt => _refreshSchedule?.Pause());
            RegisterCallback<AttachToPanelEvent>(evt => _refreshSchedule?.Resume());
        }

        static void OpenHeatmapSettings(VisualElement from)
        {
            if (!MeshEditorSession.IsActive) return;
            UnityEditor.PopupWindow.Show(from.worldBound, new DisplacementSettingsPopup());
        }

        static void Flip(int index)
        {
            if (!MeshEditorSession.IsActive) return;
            var session = MeshEditorSession.Instance;
            // Group Weights' Set cycles its look whatever the value; the others flip.
            Toggles[index].Set(session, !Toggles[index].Get(session));
            SceneView.RepaintAll();
        }

        void Refresh()
        {
            if (!MeshEditorSession.IsActive) return;
            var session = MeshEditorSession.Instance;
            bool compact = UI.ToolbarStyle.Short, icons = UI.ToolbarStyle.Icons;
            if (_measuredCompact != compact && _buttons[GroupWeightsIndex].panel != null)
            {
                float widest = 0f;
                foreach (GroupWeightsView view in new[] { GroupWeightsView.Faces, GroupWeightsView.Dots, GroupWeightsView.Off })
                    widest = Mathf.Max(widest, _buttons[GroupWeightsIndex].MeasureTextSize(TextOf(GroupWeightsIndex, compact, view),
                        0f, MeasureMode.Undefined, 0f, MeasureMode.Undefined).x);
                if (widest > 0f)
                {
                    _buttons[GroupWeightsIndex].style.minWidth = widest + 12f + 2f;   // the side paddings and borders
                    _measuredCompact = compact;
                }
            }
            if (_groupWeightsPicture != null)
            {
                Texture picture = UI.ToolbarIconTexture.Get(session.GroupWeightsView == GroupWeightsView.Dots
                    ? UI.ToolbarIconTexture.Kind.GroupWeightDots : UI.ToolbarIconTexture.Kind.GroupWeights);
                if (_groupWeightsPicture.image != picture) _groupWeightsPicture.image = picture;
            }
            for (int i = 0; i < _buttons.Length; i++)
            {
                _buttons[i].text = TextOf(i, compact, session.GroupWeightsView);
                _buttons[i].style.display = icons ? DisplayStyle.None : DisplayStyle.Flex;
                _iconButtons[i].style.display = icons ? DisplayStyle.Flex : DisplayStyle.None;
                bool on = Toggles[i].Get(session);
                _iconButtons[i].style.backgroundColor = on ? new StyleColor(ActiveBg) : StyleKeyword.Null;
                _buttons[i].style.backgroundColor = on ? new StyleColor(ActiveBg) : StyleKeyword.Null;
                _buttons[i].style.color = on ? new StyleColor(Color.white) : StyleKeyword.Null;
                // A rebind shows here too (2.0.90): set only when it changed, as this runs ten times a second.
                string tip = TooltipOf(i);
                if (_buttons[i].tooltip != tip) _buttons[i].tooltip = _iconButtons[i].tooltip = tip;
            }
        }
    }
}
