using BaviGeometry.MeshEditor.UI;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    public static partial class MeshEditorSceneViewHandler
    {
        static void OnHierarchyGUI(int instanceId, Rect selectionRect)
        {
            // The callback runs once per visible row. Consuming the event prevents a second
            // row from toggling the session again, while rename text fields keep their keys.
            if (EditorWindow.focusedWindow == null
                || EditorWindow.focusedWindow.GetType().Name != "SceneHierarchyWindow"
                || EditorGUIUtility.editingTextField
                || !MeshEditorEntry.IsUnmodifiedTab(Event.current)) return;

            if (MeshEditorSession.IsActive)
            {
                Event.current.Use();
                GUIUtility.keyboardControl = 0;
                MeshEditorSession.RequestExit();
                return;
            }
            HandleEntryTab(Event.current, null);
#if UNITY_2023_2_OR_NEWER
            // Unity 6 also moves the Hierarchy's keyboard to its search field on Tab (UI Toolkit's Tab navigation), whatever
            // this GUI does with the key: the next F was typed into the search and the Scene view would not take the
            // keyboard from a field being typed in (the owner's Unity 6 check, 2026-11-20; measured with real keys). After
            // that move, the Scene view takes the keyboard; Tab there leaves the session as Tab here does.
            if (MeshEditorSession.IsActive)
                EditorApplication.delayCall += () =>
                {
                    SceneView view = SceneView.lastActiveSceneView;
                    if (!MeshEditorSession.IsActive || view == null) return;
                    view.Focus();
                    SceneKeyFocus.FocusCameraView(view);
                };
#endif
        }

        static void HandleEntryTab(Event input, SceneView sceneView)
        {
            if (!MeshEditorEntry.IsUnmodifiedTab(input) || EditorGUIUtility.editingTextField) return;
            input.Use();
            if (!MeshEditorEntry.TryEnterHierarchySelection(out string error))
            {
                Debug.LogError("[Mesh Editor] " + error);
                (sceneView != null ? sceneView : SceneView.lastActiveSceneView)?.ShowNotification(new GUIContent(error));
                return;
            }
            CancelAllDrags();
            MeshEditorWindow.ShowWindowNoFocus();
            SceneView.RepaintAll();
            // Keep the originating window focused so the next Tab uses the same route.
            if (sceneView != null) sceneView.Focus();
        }
    }
}
