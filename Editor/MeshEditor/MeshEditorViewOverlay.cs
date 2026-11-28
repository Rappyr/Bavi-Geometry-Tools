using UnityEditor;
using UnityEditor.Overlays;
using UnityEngine.UIElements;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// The Scene view's second Mesh Editor toolbar (2.0.36): the view toggles
    /// (<see cref="ViewTogglesElement"/>), docked at the right of the top toolbar, shown while editing.
    /// Apart from the main toolbar so the main one stays short, and so each can be moved on its own.
    /// </summary>
    [Overlay(typeof(SceneView), "bmesh-editor-view", "Mesh Editor View",
        defaultLayout = Layout.HorizontalToolbar, defaultDockZone = DockZone.TopToolbar, defaultDockPosition = DockPosition.Bottom)]
    public class MeshEditorViewOverlay : ToolbarOverlay
    {
        readonly OverlayPlacement.Watcher _place = new OverlayPlacement.Watcher();

        public MeshEditorViewOverlay() : base(ViewTogglesElement.Id) { }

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

        public override VisualElement CreatePanelContent() => new Label("Mesh Editor View");
    }
}
