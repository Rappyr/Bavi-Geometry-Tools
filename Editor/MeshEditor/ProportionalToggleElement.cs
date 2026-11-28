using BaviGeometry.MeshEditor.UI;
using UnityEditor;
using UnityEditor.Toolbars;
using UnityEngine.UIElements;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// Proportional Editing in the Scene toolbar: one icon toggle (a dot in a ring, as Blender's), pressed
    /// while on (O). It sits with Pivot and Orientation, the other move, rotate and scale settings. Its
    /// falloff and Connected Only are the shared tool knobs (<see cref="ToolFalloffElement"/>), not
    /// its own (the owner's review of 2.0.36).
    /// </summary>
    [EditorToolbarElement(Id, typeof(SceneView))]
    class ProportionalToggleElement : EditorToolbarToggle, IAccessContainerWindow
    {
        public const string Id = "MeshEditor/ProportionalToggle";
        public EditorWindow containerWindow { get; set; }
        readonly IVisualElementScheduledItem _refreshSchedule;

        public ProportionalToggleElement() : base(ToolbarIconTexture.Get(ToolbarIconTexture.Kind.Proportional))
        {
            this.RegisterValueChangedCallback(evt =>
            {
                if (!MeshEditorSession.IsActive) return;
                MeshEditorSession.Instance.Proportional.Enabled = evt.newValue;
                SceneView.RepaintAll();
            });
            _refreshSchedule = schedule.Execute(Refresh).Every(100);
            RegisterCallback<DetachFromPanelEvent>(evt => _refreshSchedule?.Pause());
            RegisterCallback<AttachToPanelEvent>(evt => _refreshSchedule?.Resume());
        }

        void Refresh()
        {
            if (!MeshEditorSession.IsActive) return;
            bool on = MeshEditorSession.Instance.Proportional.Enabled;
            SetValueWithoutNotify(on);
            tooltip = $"Proportional Editing: {(on ? "on" : "off")}{UI.Shortcuts.ShortcutRegistry.Paren("transform.proportional.toggle")}. Moving, " +
                      "rotating, or scaling also affects nearby vertices based on the falloff curve. Use Ctrl+Scroll or F to adjust the radius.";
        }
    }
}
