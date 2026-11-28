using UnityEditor;
using UnityEditor.Toolbars;
using UnityEngine.UIElements;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// The active weight brush's rate in the Scene toolbar (2.0.36; the owner uses it often): "Paint
    /// Speed: Normal ▾" while Draw, Restore or Average is the tool, "Smooth Rate: Normal ▾" while
    /// Smooth is; hidden for every other tool. The steps are <see cref="PaintRateMenu"/>'s.
    /// </summary>
    [EditorToolbarElement(Id, typeof(SceneView))]
    class WeightPaintRateElement : EditorToolbarDropdown, IAccessContainerWindow
    {
        public const string Id = "MeshEditor/WeightPaintRate";
        public EditorWindow containerWindow { get; set; }
        readonly IVisualElementScheduledItem _refreshSchedule;

        public WeightPaintRateElement()
        {
            text = "Paint Speed";
            clicked += ShowDropdown;
            style.display = DisplayStyle.None;
            _refreshSchedule = schedule.Execute(Refresh).Every(200);
            RegisterCallback<DetachFromPanelEvent>(evt => _refreshSchedule?.Pause());
            RegisterCallback<AttachToPanelEvent>(evt => _refreshSchedule?.Resume());
        }

        void Refresh()
        {
            var rate = MeshEditorSession.IsActive ? PaintRateMenu.ForTool(MeshEditorSession.Instance, MeshEditorSession.Instance.ActiveTool) : null;
            style.display = rate.HasValue ? DisplayStyle.Flex : DisplayStyle.None;
            if (!rate.HasValue) return;
            text = $"{rate.Value.Name}: {rate.Value.Step}";
            tooltip = rate.Value.Tooltip;
        }

        void ShowDropdown()
        {
            if (!MeshEditorSession.IsActive) return;
            var session = MeshEditorSession.Instance;
            var menu = new GenericMenu();
            PaintRateMenu.AddForTool(menu, session, session.ActiveTool);
            if (menu.GetItemCount() > 0) menu.ShowAsContext();
        }
    }
}
