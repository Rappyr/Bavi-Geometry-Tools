using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// A ROW TO DROP MESHES ON (2.0.100, the owner: "We are missing a dropbox field for adding targets"). Its control
    /// column is a framed box that says what a drop does; dragging skinned meshes, or an object with skinned meshes under
    /// it (an outfit's root), onto it adds every skinned mesh found. "Pick…" beside it opens the avatar's meshes, under
    /// headings by prefab and parent, to tick several (2.0.112, <see cref="MeshPickerPopup"/>; it was Unity's object
    /// picker, which listed every mesh in the scene in one flat list). Without an avatar it is still Unity's picker.
    ///
    ///     Add meshes        ┌ Drop meshes to add ┐ [Pick…]
    ///
    /// While something that holds skinned meshes is dragged over it, the box lights in the selection colour (colour for
    /// state only, Docs/37), and the cursor says whether the drop is taken.
    /// </summary>
    public static class MeshDropBox
    {
        static readonly int Hint = "BaviGeometry.MeshDropBox".GetHashCode();
        static GUIStyle _text;
        static GUIStyle TextStyle => _text ??= new GUIStyle(BaviGui.DimLabelStyle) { alignment = TextAnchor.MiddleCenter };
        static readonly GUIContent PickContent = new GUIContent("Pick…", "Choose skinned meshes from a list of the avatar's meshes, by prefab and parent");
        const string PickedCommand = "BaviMeshPickerClosed";
        // The meshes the picker handed back, for the row whose control it was opened from (as Unity's object picker does):
        // the popup closes, then sends its window this command, and the row returns them in that event.
        static int _pickedId;
        static List<SkinnedMeshRenderer> _picked;

        /// <summary>
        /// Draws the row. Returns the skinned meshes dropped or picked in this event (none otherwise), without
        /// <paramref name="exclude"/> (the source) and without repeats.
        /// </summary>
        /// <param name="under">When given, only meshes under this object are taken (the avatar); others are refused.</param>
        /// <param name="pickVerb">The picker's button: what the row does with the meshes ("Add", "Exclude").</param>
        /// <param name="already">Meshes the list holds already, each with a note ("added"): the picker shows them ticked and greyed.</param>
        /// <param name="onPicked">When given, the picker's meshes go here, when it closes, instead of being returned by a later
        /// call (apply them with SettingRows.Later): no control has to be found again.</param>
        public static List<SkinnedMeshRenderer> Row(GUIContent label, string text, SkinnedMeshRenderer exclude = null, Transform under = null,
            string pickVerb = "Add", IDictionary<SkinnedMeshRenderer, string> already = null, System.Action<List<SkinnedMeshRenderer>> onPicked = null)
        {
            var found = new List<SkinnedMeshRenderer>();
            int id = GUIUtility.GetControlID(Hint, FocusType.Passive);
            var row = SettingRows.Row(label);
            Rect pick = BaviGui.Middle(row.Right(BaviGui.Fit(EditorStyles.miniButton, PickContent.text, 12f)), BaviGui.LineHeight);
            row.Right(BaviGui.Gap);
            Rect box = BaviGui.Middle(row.Rest, BaviGui.LineHeight);

            Event e = Event.current;
            bool over = box.Contains(e.mousePosition) && DragAndDrop.objectReferences.Length > 0;
            switch (e.type)
            {
                case EventType.DragUpdated:
                case EventType.DragPerform:
                    if (!box.Contains(e.mousePosition)) break;
                    List<SkinnedMeshRenderer> dragged = Collect(DragAndDrop.objectReferences, exclude, under);
                    DragAndDrop.visualMode = dragged.Count > 0 ? DragAndDropVisualMode.Copy : DragAndDropVisualMode.Rejected;
                    if (e.type == EventType.DragPerform && dragged.Count > 0)
                    {
                        DragAndDrop.AcceptDrag();
                        found.AddRange(dragged);
                        GUI.changed = true;
                    }
                    e.Use();
                    break;
                case EventType.ExecuteCommand:
                    if (e.commandName == PickedCommand && _pickedId == id && _picked != null)
                    {
                        foreach (SkinnedMeshRenderer r in _picked)
                            if (Takes(r, exclude, under) && !found.Contains(r)) found.Add(r);
                        _picked = null;
                        GUI.changed = true;
                        e.Use();
                    }
                    else if (e.commandName == "ObjectSelectorClosed" && EditorGUIUtility.GetObjectPickerControlID() == id)
                    {
                        if (EditorGUIUtility.GetObjectPickerObject() is SkinnedMeshRenderer picked && Takes(picked, exclude, under)) found.Add(picked);
                        GUI.changed = true;
                        e.Use();
                    }
                    break;
                case EventType.Repaint:
                    bool takes = over && Collect(DragAndDrop.objectReferences, exclude, under).Count > 0;
                    EditorGUI.DrawRect(box, takes ? BaviGui.SelectedRow : BaviGui.InsetFill);
                    DrawBorder(box, takes ? BaviGui.ToggleOnTint : BaviGui.InsetBorder);
                    GUI.Label(box, BaviGui.Ellipsize(text, TextStyle, box.width - 8f), TextStyle);
                    break;
            }
            BaviGui.Hint(box, label.tooltip);
            if (GUI.Button(pick, BaviGui.Tip(pick, PickContent), EditorStyles.miniButton))
            {
                if (under == null) EditorGUIUtility.ShowObjectPicker<SkinnedMeshRenderer>(null, true, string.Empty, id);   // a pick from Assets is refused (Takes)
                else
                {
                    EditorWindow owner = EditorWindow.focusedWindow ?? EditorWindow.mouseOverWindow;
                    PopupWindow.Show(pick, new MeshPickerPopup(under, exclude, pickVerb, already, picked =>
                    {
                        if (onPicked != null)
                        {
                            onPicked(picked.FindAll(r => Takes(r, exclude, under)));
                            if (owner != null) owner.Repaint();
                            return;
                        }
                        _pickedId = id;
                        _picked = picked;
                        if (owner != null) owner.SendEvent(EditorGUIUtility.CommandEvent(PickedCommand));
                    }, box.xMax - box.x + pick.width + BaviGui.Gap));
                }
            }
            return found;
        }

        /// <summary>
        /// Every skinned mesh in or under the objects that <see cref="Takes"/> accepts, without repeats. A prefab asset
        /// dragged from the Project window gives none: the transfer writes the scene's meshes, never an asset's (a review
        /// found the asset's renderers taken, and Apply would have written onto the prefab).
        /// </summary>
        public static List<SkinnedMeshRenderer> Collect(IEnumerable<Object> objects, SkinnedMeshRenderer exclude, Transform under = null)
        {
            var found = new List<SkinnedMeshRenderer>();
            foreach (Object o in objects)
            {
                GameObject go = o as GameObject ?? (o as Component)?.gameObject;
                if (go == null) continue;
                foreach (SkinnedMeshRenderer smr in go.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    if (Takes(smr, exclude, under) && !found.Contains(smr)) found.Add(smr);
            }
            return found;
        }

        /// <summary>A scene mesh, not <paramref name="exclude"/>, and under <paramref name="under"/> when one is given.</summary>
        public static bool Takes(SkinnedMeshRenderer smr, SkinnedMeshRenderer exclude, Transform under) =>
            smr != null && smr != exclude && !EditorUtility.IsPersistent(smr) && (under == null || smr.transform.IsChildOf(under));

        static void DrawBorder(Rect r, Color c)
        {
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 1f), c);
            EditorGUI.DrawRect(new Rect(r.x, r.yMax - 1f, r.width, 1f), c);
            EditorGUI.DrawRect(new Rect(r.x, r.y, 1f, r.height), c);
            EditorGUI.DrawRect(new Rect(r.xMax - 1f, r.y, 1f, r.height), c);
        }
    }
}
