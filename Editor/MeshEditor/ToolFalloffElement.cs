using BaviGeometry.MeshEditor.Core;
using BaviGeometry.MeshEditor.UI;
using UnityEditor;
using UnityEditor.Toolbars;
using UnityEngine;
using UnityEngine.UIElements;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// The two knobs every tool shares, in the Scene toolbar right after the Tool menu (2.0.37; the
    /// owner's review of 2.0.36: the falloff and Connected Only belong to most tools, not to
    /// proportional editing, and the toolbar must not grow):
    ///
    /// | Knob | Shown as | A click |
    /// |---|---|---|
    /// | Falloff | The current curve's picture and ▾, no words; the tooltip names it | Opens <see cref="FalloffPicker"/>: the eight curves. Shift+O cycles |
    /// | Connected Only | Three joined dots, pressed while on | Turns it on or off (Ctrl+O) |
    ///
    /// Both serve every brush and proportional editing. Next to the Tool menu they read as the
    /// active tool's settings, with the weight brushes' paint mode and rate after them.
    /// </summary>
    [EditorToolbarElement(Id, typeof(SceneView))]
    class ToolFalloffElement : VisualElement, IAccessContainerWindow
    {
        public const string Id = "MeshEditor/ToolFalloff";
        public EditorWindow containerWindow { get; set; }

        const int IconWidth = 26, IconHeight = 14;

        readonly EditorToolbarDropdown _falloff;
        readonly EditorToolbarToggle _connected;
        readonly IVisualElementScheduledItem _refreshSchedule;
        FalloffType _shown = (FalloffType)(-1);
        bool _shownPro, _shownSoft;

        public ToolFalloffElement()
        {
            style.flexDirection = FlexDirection.Row;

            _falloff = new EditorToolbarDropdown();
            _falloff.clicked += OpenPicker;
            _falloff.style.marginRight = 0;
            _falloff.style.borderTopRightRadius = _falloff.style.borderBottomRightRadius = 0;
            Add(_falloff);

            _connected = new EditorToolbarToggle(ToolbarIconTexture.Get(ToolbarIconTexture.Kind.Connected));
            _connected.style.marginLeft = 0;
            _connected.style.borderTopLeftRadius = _connected.style.borderBottomLeftRadius = 0;
            _connected.RegisterValueChangedCallback(evt =>
            {
                if (MeshEditorSession.IsActive && evt.newValue != MeshEditorSession.Instance.Proportional.ConnectedOnly)
                    MeshEditorSession.Instance.SetConnectedOnly(evt.newValue);
            });
            Add(_connected);

            _refreshSchedule = schedule.Execute(Refresh).Every(100);
            RegisterCallback<DetachFromPanelEvent>(evt => _refreshSchedule?.Pause());
            RegisterCallback<AttachToPanelEvent>(evt => _refreshSchedule?.Resume());
        }

        void OpenPicker()
        {
            if (!MeshEditorSession.IsActive) return;
            UnityEditor.PopupWindow.Show(_falloff.worldBound, new FalloffPicker(MeshEditorSession.Instance));
        }

        void Refresh()
        {
            if (!MeshEditorSession.IsActive) return;
            var prop = MeshEditorSession.Instance.Proportional;
            FalloffType type = prop.Falloff;
            bool soft = FalloffPicker.ShowsSoft(MeshEditorSession.Instance);
            if (type != _shown || EditorGUIUtility.isProSkin != _shownPro || soft != _shownSoft)
            {
                _shown = type;
                _shownPro = EditorGUIUtility.isProSkin;
                _shownSoft = soft;
                _falloff.icon = FalloffCurveTexture.Get(type, IconWidth, IconHeight, soft);
                _connected.icon = ToolbarIconTexture.Get(ToolbarIconTexture.Kind.Connected);
                // The toolbar's icon box is square; the curve is wider than high.
                Image image = _falloff.Q<Image>();
                if (image != null)
                {
                    image.style.width = IconWidth;
                    image.style.height = IconHeight;
                    image.scaleMode = ScaleMode.StretchToFill;
                }
            }
            _falloff.tooltip = $"Falloff: {Falloff.Name(type)}{(prop.SoftEnds ? ", Soft Ends on" : "")}. Controls how strength fades from the " +
                               "center to the edge for all brushes and proportional editing. Click to choose a curve or toggle Soft Ends." +
                               (UI.Shortcuts.ShortcutRegistry.KeyText("transform.proportional.cycleFalloff") is string cycle && cycle.Length > 0 ? "; " + cycle + " cycles." : ".");
            _connected.SetValueWithoutNotify(prop.ConnectedOnly);
            _connected.tooltip = $"Connected Only: {(prop.ConnectedOnly ? "on" : "off")}{UI.Shortcuts.ShortcutRegistry.Paren("transform.proportional.connected")}. " +
                                 "Restricts brushes and proportional editing to connected mesh parts instead of nearby separate parts.";
        }
    }
}
