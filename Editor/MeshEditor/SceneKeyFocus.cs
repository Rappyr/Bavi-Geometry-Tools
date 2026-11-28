using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// F REACHES THE MESH EDITOR, NOT UNITY'S FRAME SELECTED (2.1.0, the owner: pressing F to size a brush "commonly"
    /// moved the camera instead). Unity sends a key to the view that has keyboard focus; when that view does not use
    /// the key, Unity's own shortcut runs, and F is Frame Selected. The Mesh Editor reads its keys in the Scene view's
    /// own GUI and has always used F there, so F missed it whenever focus was somewhere else:
    ///
    /// | Where the keyboard was | F did | Now |
    /// |---|---|---|
    /// | The Scene view, during a move, rotate or scale (G, R, S; F is only Edge Slide's flip) | Frame Selected, mid-move | F is used (<see cref="TakeLeftoverF"/>) |
    /// | A toolbar or panel of the Mesh Editor in the Scene view, after a click on it | Frame Selected | F is passed on to the Scene view's GUI, as if pressed there (<see cref="Watch"/>) |
    /// | Another docked window (the Hierarchy, the Inspector, the Mesh Editor window), the mouse over the Scene view | Frame Selected (the Hierarchy's F) | The Scene view takes the keyboard when the mouse moves over it, as Blender's areas do; not while text is typed or from a menu or floating window. Unity 6: read from the panel's mouse move (it sends an unfocused view no IMGUI one) |
    /// | The Scene view itself, Unity 6 (its GUI is under rootVisualElement there) | Nothing: the hook below stopped F and its forward came back to it (until 2026-11-20) | Left to the Scene view's GUI |
    ///
    /// Only while a session is active; outside it F is Unity's again.
    /// </summary>
    internal static class SceneKeyFocus
    {
        static readonly HashSet<SceneView> Hooked = new HashSet<SceneView>();
        static readonly Dictionary<SceneView, Vector2> LastMouse = new Dictionary<SceneView, Vector2>();

        /// <summary>For tests: whether the Scene view would take the keyboard from <paramref name="focused"/> now.</summary>
        internal static System.Func<EditorWindow, bool> TypingProbe = IsTyping;

        /// <summary>
        /// Called for each Scene view event while a session is active: notes the mouse, hooks the view's panels once,
        /// and takes the keyboard on a mouse move (the table above).
        /// </summary>
        internal static void Watch(SceneView view, Event evt)
        {
            if (view == null || evt == null) return;
            if (evt.type == EventType.MouseMove || evt.type == EventType.MouseDrag) LastMouse[view] = evt.mousePosition;
            if (!Hooked.Contains(view)) Hook(view);
            if (evt.type == EventType.MouseMove && ShouldTakeKeyboard(view, EditorWindow.focusedWindow)) view.Focus();
        }

        /// <summary>
        /// After the session's handlers: an F nothing used (a move, rotate or scale was running, or a handler returned
        /// early) is used here, so Frame Selected does not run. Alt+F, and F typed into a field, are left alone.
        /// </summary>
        internal static void TakeLeftoverF(Event evt)
        {
            if (evt == null || evt.type != EventType.KeyDown || evt.keyCode != KeyCode.F || evt.alt) return;
            if (EditorGUIUtility.editingTextField) return;
            evt.Use();
        }

        /// <summary>
        /// Whether the Scene view takes the keyboard from <paramref name="focused"/> when the mouse moves over it: only
        /// from another docked window where nothing is being typed (a menu, a popup or a floating window keeps it).
        /// </summary>
        internal static bool ShouldTakeKeyboard(SceneView view, EditorWindow focused)
        {
            if (focused == null || focused == view) return false;
            if (!focused.docked) return false;
            if (GUIUtility.hotControl != 0) return false;
            return !TypingProbe(focused);
        }

        static bool IsTyping(EditorWindow window)
        {
            if (EditorGUIUtility.editingTextField) return true;
            VisualElement root = window != null ? window.rootVisualElement : null;
            Focusable focused = root != null && root.panel != null ? root.panel.focusController.focusedElement : null;
            return IsTextInput(focused as VisualElement);
        }

        /// <summary>Whether <paramref name="element"/> is a text field or inside one (UI Toolkit).</summary>
        internal static bool IsTextInput(VisualElement element)
        {
            for (VisualElement e = element; e != null; e = e.parent)
                for (System.Type t = e.GetType(); t != null && t != typeof(VisualElement); t = t.BaseType)
                    if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(TextInputBaseField<>)) return true;
            return false;
        }

        static void Hook(SceneView view)
        {
            Hooked.RemoveWhere(v => v == null);
            VisualElement root = view.rootVisualElement;
            if (root == null) return;
            Hooked.Add(view);
            root.RegisterCallback<KeyDownEvent>(e => OnPanelKeyDown(view, e), TrickleDown.TrickleDown);
            // Unity 6 sends an unfocused Scene view no IMGUI mouse move, so Watch never saw one there (the owner's
            // Unity 6 check, 2026-11-20: F went to the Hierarchy after Tab). The panel's own mouse move still comes.
            root.RegisterCallback<MouseMoveEvent>(e =>
            {
                if (!MeshEditorSession.IsActive) return;
                // The mouse in the Scene view's GUI coordinates (Unity 6: the camera area's own), for a key read from a command.
                VisualElement cameraArea = CameraView(view);
                if (cameraArea != null && InCameraView(e.target as VisualElement)) LastMouse[view] = cameraArea.WorldToLocal(e.mousePosition);
                if (ShouldTakeKeyboard(view, EditorWindow.focusedWindow)) view.Focus();
                if (EditorWindow.focusedWindow == view) FocusCameraView(view, e.target as VisualElement);
            }, TrickleDown.TrickleDown);
            // Unity 6: a click on a toolbar (the Mesh Editor's, Unity's tool overlays; not under rootVisualElement) left the
            // keyboard on that button, so the next key went to Unity's shortcuts while the mouse stayed there (measured: G
            // Cycle Tool Modes, X Toggle Pivot Orientation, W Move; the owner asked whether other keys had F's problem).
            // When anything else in the view's panel takes its focus (a click on a button: the button keeps the focus, and its
            // mouse release never reaches here), the camera area takes it back, unless it is a text field.
            VisualElement tree = root.panel?.visualTree;
            tree?.RegisterCallback<FocusInEvent>(e =>
            {
                if (!MeshEditorSession.IsActive || CameraView(view) == null) return;
                if (InCameraView(e.target as VisualElement) || IsTextInput(e.target as VisualElement)) return;
                EditorApplication.delayCall += () => { if (view != null && MeshEditorSession.IsActive) FocusCameraView(view); };
            }, TrickleDown.TrickleDown);
        }

        /// <summary>
        /// Unity 6: a key goes to the element the view's panel has focused, and with none (after <c>Focus()</c> from
        /// code, or a click on a toolbar) it never reached the Scene view's GUI, so Unity's own shortcut took it (F: Frame
        /// Selected in Window under Cursor; measured with real keys, 2026-11-20). With the mouse over the view's camera
        /// area, that area takes the panel's focus, unless something is typed in. Nothing in 2022 (no such element).
        /// </summary>
        internal static void FocusCameraView(SceneView view, VisualElement under = null)
        {
            VisualElement camera = CameraView(view);
            if (camera == null || (under != null && !InCameraView(under))) return;
            Focusable focused = camera.panel?.focusController?.focusedElement;
            if (focused == camera || EditorGUIUtility.editingTextField || IsTextInput(focused as VisualElement)) return;
            camera.Focus();
        }

        /// <summary>The mouse's last place over <paramref name="view"/>, in its GUI's coordinates; false when not known.</summary>
        internal static bool TryLastMouse(SceneView view, out Vector2 mouse)
        {
            mouse = default;
            return view != null && LastMouse.TryGetValue(view, out mouse);
        }

        /// <summary>
        /// The Scene view's own GUI as an element: in Unity 6 an IMGUIContainer under rootVisualElement named
        /// "unity-scene-view-camera-rect"; in Unity 2022 not under rootVisualElement (null).
        /// </summary>
        internal static VisualElement CameraView(SceneView view) =>
            view != null && view.rootVisualElement != null ? view.rootVisualElement.Q(CameraViewName) : null;

        const string CameraViewName = "unity-scene-view-camera-rect";

        static bool InCameraView(VisualElement element)
        {
            for (VisualElement e = element; e != null; e = e.parent)
                if (e.name == CameraViewName) return true;
            return false;
        }

        // A key aimed at one of the view's toolbars or panels (UI Toolkit, Unity 2022). F is stopped, which also keeps it
        // from Frame Selected, and sent to the Scene view's GUI after this event, where the Mesh Editor reads it as usual.
        // Unity 6 (the view's GUI is an element there, CameraView): nothing here. Until 2026-11-20 this stopped F aimed at
        // the view's GUI too and sent it again, the sent key came back here, and F, Shift+F and Ctrl+F never reached the
        // Mesh Editor (found with real keys in Unity 6, the owner's report); and an F over a toolbar is not under this
        // element there. Such an F comes back as Unity's Frame Selected command, which the session reads as F
        // (MeshEditorSceneViewHandler.TakeUnityFrameCommands).
        static void OnPanelKeyDown(SceneView view, KeyDownEvent e)
        {
            if (!MeshEditorSession.IsActive || view == null || CameraView(view) != null) return;
            if (e.keyCode != KeyCode.F || e.altKey) return;
            if (EditorGUIUtility.editingTextField || IsTextInput(e.target as VisualElement)) return;
            e.StopImmediatePropagation();
#if UNITY_2023_2_OR_NEWER
            // PreventDefault is obsolete from 2023.2 (Unity 6; not reached there, see above).
            view.rootVisualElement.focusController?.IgnoreEvent(e);
#else
            e.PreventDefault();
#endif
            var forwarded = new Event
            {
                type = EventType.KeyDown,
                keyCode = KeyCode.F,
                modifiers = e.modifiers,
                mousePosition = LastMouse.TryGetValue(view, out Vector2 mouse) ? mouse : view.position.size * 0.5f,
            };
            EditorApplication.delayCall += () =>
            {
                if (view == null || !MeshEditorSession.IsActive) return;
                view.SendEvent(forwarded);
            };
        }

        /// <summary>
        /// Unity 6's right-click menu over the Scene view (its shortcut "Scene View/Menu": Cut, Delete, Duplicate, Add
        /// Component… for the selected GameObjects) is kept from opening during a session: the right button cancels a move
        /// there, and the menu's Delete would act on the object being edited (the owner, 2026-11-20). Called on the right
        /// button's release in the Scene view's GUI, which Unity 6 handles just before that shortcut (measured with real
        /// clicks); the shortcut opens the menu only when the element under the mouse is the camera view, so the camera
        /// view takes no picking until the next editor update. Nothing in Unity 2022, which has no such menu.
        /// </summary>
        internal static void HoldOffSceneMenu(SceneView view)
        {
#if UNITY_2023_2_OR_NEWER
            VisualElement camera = CameraView(view);
            if (camera == null || camera.pickingMode == PickingMode.Ignore) return;
            camera.pickingMode = PickingMode.Ignore;
            EditorApplication.delayCall += () => { if (camera != null) camera.pickingMode = PickingMode.Position; };
#endif
        }
    }
}
