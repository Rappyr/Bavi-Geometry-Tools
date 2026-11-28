using BaviGeometry.MeshEditor.Core;
using BaviGeometry.MeshEditor.UI;
using BaviGeometry.MeshEditor.UI.Shortcuts;
using UnityEditor;
using UnityEditor.Toolbars;
using UnityEngine;
using UnityEngine.UIElements;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// The select mode in the Scene toolbar (Docs/23): Vertex, Edge, Face, one button each, the
    /// active one coloured as the proportional toggle is. Shift+1, Shift+2 and Shift+3 do the same.
    /// </summary>
    [EditorToolbarElement(Id, typeof(SceneView))]
    class SelectModeElement : VisualElement, IAccessContainerWindow
    {
        public const string Id = "MeshEditor/SelectMode";
        public EditorWindow containerWindow { get; set; }

        static readonly Color ActiveBg = new Color(0.24f, 0.49f, 0.78f);
        // The tooltip's key comes from the binding in force (2.0.90; it was typed): TooltipOf.
        static readonly (string label, string shortLabel, ToolbarIconTexture.Kind icon, string shortcutId, string tooltip, ElementMode mode)[] Modes =
        {
            ("Vertex", "Vert", ToolbarIconTexture.Kind.VertexMode, "selection.modeVertex", "", ElementMode.Vertex),
            ("Edge", "Edge", ToolbarIconTexture.Kind.EdgeMode, "selection.modeEdge", " Double-click an edge: its edge loop (on a rim, the rim; double-click again for the whole boundary). Alt+double-click: its edge ring.", ElementMode.Edge),
            ("Face", "Face", ToolbarIconTexture.Kind.FaceMode, "selection.modeFace", " A face is a polygon of the mesh's source file where its polygons are known, otherwise a triangle. Double-click an edge: the face loop across it.", ElementMode.Face),
        };

        /// <summary>"Edge select mode (Shift+2). Double-click …", with the key in force.</summary>
        internal static string TooltipOf(int i)
            => Modes[i].label + " select mode" + ShortcutRegistry.Paren(Modes[i].shortcutId) + "." + Modes[i].tooltip;

        // Words and icons are separate buttons: a button that holds an image no longer sizes itself by its text.
        readonly Button[] _buttons = new Button[Modes.Length];
        readonly Button[] _iconButtons = new Button[Modes.Length];
        readonly IVisualElementScheduledItem _refreshSchedule;

        public SelectModeElement()
        {
            style.flexDirection = FlexDirection.Row;
            for (int i = 0; i < Modes.Length; i++)
                _buttons[i] = AddButton(i, false);
            for (int i = 0; i < Modes.Length; i++)
                _iconButtons[i] = AddButton(i, true);
            _refreshSchedule = schedule.Execute(Refresh).Every(100);
            RegisterCallback<DetachFromPanelEvent>(evt => _refreshSchedule?.Pause());
            RegisterCallback<AttachToPanelEvent>(evt => _refreshSchedule?.Resume());
        }

        Button AddButton(int i, bool icon)
        {
            ElementMode mode = Modes[i].mode;
            var button = new Button(() => Choose(mode)) { text = icon ? "" : Modes[i].label, tooltip = TooltipOf(i) };
            button.style.height = 20;
            button.style.paddingLeft = button.style.paddingRight = icon ? 3 : 6;
            button.style.marginLeft = 0;
            button.style.marginRight = 0;
            bool first = i == 0, last = i == Modes.Length - 1;
            button.style.borderTopLeftRadius = button.style.borderBottomLeftRadius = first ? 3 : 0;
            button.style.borderTopRightRadius = button.style.borderBottomRightRadius = last ? 3 : 0;
            if (icon)
            {
                var picture = new Image { image = ToolbarIconTexture.Get(Modes[i].icon), scaleMode = ScaleMode.ScaleToFit };
                picture.style.width = 16;
                picture.style.height = 16;
                picture.style.alignSelf = Align.Center;
                button.Add(picture);
                button.style.display = DisplayStyle.None;
            }
            Add(button);
            return button;
        }

        static void Choose(ElementMode mode)
        {
            if (!MeshEditorSession.IsActive) return;
            MeshEditorSession.Instance.SelectMode = mode;
            SceneView.RepaintAll();
        }

        void Refresh()
        {
            if (!MeshEditorSession.IsActive) return;
            ElementMode current = MeshEditorSession.Instance.SelectMode;
            bool icons = ToolbarStyle.Icons;
            for (int i = 0; i < _buttons.Length; i++)
            {
                _buttons[i].text = ToolbarStyle.Short ? Modes[i].shortLabel : Modes[i].label;
                _buttons[i].style.display = icons ? DisplayStyle.None : DisplayStyle.Flex;
                _iconButtons[i].style.display = icons ? DisplayStyle.Flex : DisplayStyle.None;
                bool on = Modes[i].mode == current;
                _buttons[i].style.backgroundColor = on ? new StyleColor(ActiveBg) : StyleKeyword.Null;
                _buttons[i].style.color = on ? new StyleColor(Color.white) : StyleKeyword.Null;
                _iconButtons[i].style.backgroundColor = on ? new StyleColor(ActiveBg) : StyleKeyword.Null;
                string tip = TooltipOf(i);
                if (_buttons[i].tooltip != tip) _buttons[i].tooltip = _iconButtons[i].tooltip = tip;
            }
        }
    }
}
