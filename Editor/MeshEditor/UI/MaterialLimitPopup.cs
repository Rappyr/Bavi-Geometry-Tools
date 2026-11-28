using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.UI
{
    /// <summary>
    /// The checklist behind a section header's **Materials** button: which material slots of
    /// one mesh scene edits may touch. It stays open while boxes are ticked.
    /// </summary>
    internal sealed class MaterialLimitPopup : PopupWindowContent
    {
        const float Width = 280f, Row = 20f, Pad = 8f;
        const int MaxVisibleRows = 12;
        readonly MeshEditorSession _session;
        readonly int _ownerId;
        Vector2 _scroll;

        static readonly GUIContent _title = new GUIContent("Limit to Materials",
            "Limits scene edits on this mesh to vertices of the ticked materials. When none are ticked, all materials are editable.");
        static readonly GUIContent _allContent = new GUIContent("All materials", "Clear the limit");
        static readonly GUIContent _protectContent = new GUIContent("Protect shared edges",
            "Keeps vertices on the border between ticked and unticked materials locked in place. When off, border vertices move with the ticked material.");

        public MaterialLimitPopup(MeshEditorSession session, int ownerId)
        {
            _session = session;
            _ownerId = ownerId;
        }

        MeshEditOwner Owner =>
            MeshEditorSession.Instance == _session && _session != null &&
            _ownerId >= 0 && _ownerId < _session.EditSet.Owners.Count
                ? _session.EditSet.Owners[_ownerId] : null;

        /// <summary>The button text: "All materials", the one slot's name, or "2 of 5 materials".</summary>
        internal static string Label(MeshEditOwner owner)
        {
            int slots = SlotCount(owner);
            int chosen = 0, last = -1;
            for (int slot = 0; slot < slots; slot++)
                if (owner.MaterialScope.Contains(slot)) { chosen++; last = slot; }
            if (chosen == 0) return "All materials";
            if (chosen == 1) return SlotName(owner, last);
            return $"{chosen} of {slots} materials";
        }

        internal static int SlotCount(MeshEditOwner owner) =>
            owner.WorkingMesh != null ? owner.WorkingMesh.subMeshCount : owner.WeldedMaterialSlots.Length > 0 ? 1 : 0;

        internal static string SlotName(MeshEditOwner owner, int slot) =>
            slot >= 0 && slot < owner.Materials.Length && owner.Materials[slot] != null
                ? owner.Materials[slot].name : $"Slot {slot} (empty)";

        public override Vector2 GetWindowSize()
        {
            var owner = Owner;
            int rows = owner != null ? Mathf.Min(SlotCount(owner), MaxVisibleRows) : 1;
            // Title, "All materials", the slot list, a rule, "Protect shared edges".
            return new Vector2(Width, Pad * 2f + Row * 3f + 9f + rows * Row);
        }

        public override void OnGUI(Rect rect)
        {
            var owner = Owner;
            if (owner == null)
            {
                GUI.Label(new Rect(Pad, Pad, rect.width - Pad * 2f, Row), "Edit mode has ended.", EditorStyles.miniLabel);
                return;
            }
            float x = Pad, w = rect.width - Pad * 2f, y = Pad;
            GUI.Label(new Rect(x, y, w, Row), _title, EditorStyles.boldLabel);
            y += Row;

            EditorGUI.BeginChangeCheck();
            bool all = EditorGUI.ToggleLeft(new Rect(x, y + 1f, w, Row - 2f), _allContent, owner.MaterialScope.Count == 0);
            if (all && owner.MaterialScope.Count > 0) owner.MaterialScope.Clear();
            y += Row;

            int slots = SlotCount(owner);
            float listHeight = Mathf.Min(slots, MaxVisibleRows) * Row;
            var listRect = new Rect(x, y, w, listHeight);
            var view = new Rect(0f, 0f, w - (slots > MaxVisibleRows ? 14f : 0f), slots * Row);
            _scroll = GUI.BeginScrollView(listRect, _scroll, view);
            for (int slot = 0; slot < slots; slot++)
            {
                var r = new Rect(12f, slot * Row + 1f, view.width - 12f, Row - 2f);
                bool on = EditorGUI.ToggleLeft(r, $"{slot}  {SlotName(owner, slot)}", owner.MaterialScope.Contains(slot));
                if (on) owner.MaterialScope.Add(slot); else owner.MaterialScope.Remove(slot);
            }
            GUI.EndScrollView();
            y += listHeight + 4f;

            if (Event.current.type == EventType.Repaint)
                EditorGUI.DrawRect(new Rect(x, y, w, 1f), EditorGUIUtility.isProSkin ? new Color(1f, 1f, 1f, 0.1f) : new Color(0f, 0f, 0f, 0.15f));
            y += 5f;
            using (new EditorGUI.DisabledScope(owner.MaterialScope.Count == 0))
                owner.ExclusiveMaterialScope = EditorGUI.ToggleLeft(new Rect(x, y + 1f, w, Row - 2f), _protectContent, owner.ExclusiveMaterialScope);

            if (EditorGUI.EndChangeCheck())
            {
                // Redraw so the Scene view and the section header show the new limit.
                _session.MarkOverlayDirty();
                SceneView.RepaintAll();
                editorWindow.Repaint();
            }
        }
    }
}
