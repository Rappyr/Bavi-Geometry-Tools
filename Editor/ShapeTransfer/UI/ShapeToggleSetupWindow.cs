using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// THE SHAPE TOGGLE SETUP WINDOW (2.0.97; the owner: "select the body and the blendshapes they want to transfer…
    /// turning it into a one click or a streamlined optional setup"). Pick the body, tick its shapes, press Set Up: the
    /// avatar's Advanced Shape Transfer component gets a new group that carries them onto the outfit at upload (made with
    /// its object when the avatar has none), and each shape gets a VRCFury toggle (<see cref="ShapeToggleSetup"/>).
    ///
    /// | Card | Holds |
    /// |---|---|
    /// | Body | The body renderer (⋮ as in the transfer windows), the avatar it belongs to (read only) |
    /// | Shapes | The body's shapes with a search, All and None; a row says "transferred" when a group already carries it, "has toggle" when a VRCFury toggle sets it, "not saved yet" for a shape ticked from a Mesh Editor session |
    /// | VRCFury toggle | Make toggles, menu folder, saved, default on, slider |
    /// | (run bar) | What Set Up will do, or what is missing; Set Up |
    ///
    /// It opens pre-filled from the Mesh Editor's shape ⋮ (that body, that shape ticked), a skinned mesh renderer's ⋮,
    /// the component's "+ Shape Toggles…", the window's shape ⋮ and Tools ▸ Bavi-Geometry ▸ Shape Toggle Setup.
    /// </summary>
    public class ShapeToggleSetupWindow : EditorWindow
    {
        const float BarHeight = 30f;

        [SerializeField] SkinnedMeshRenderer _body;
        [SerializeField] List<string> _ticked = new List<string>();
        [SerializeField] string _groupName = string.Empty;   // 2.1.0, eleventh round: empty, the made-up name
        // 2.1.0, eleventh round: the toggle card Copy to Component draws too (the owner: two different setups "feel strange").
        readonly ToggleCard _toggle = new ToggleCard { On = true };

        string _status;
        BaviGui.StatusKind _statusKind;
        Vector2 _scroll;
        FixedList _list;

        // The rows, and what the scene says about each: rebuilt when the body, the ticks or the scene change.
        List<string> _rows = new List<string>();
        int _onMesh;
        Dictionary<string, string> _transferredBy = new Dictionary<string, string>();
        HashSet<string> _toggled = new HashSet<string>();
        bool _dirty = true;

        // 2.1.0, eleventh round: "Name & Location" as in Copy to Component; the avatar is said in the bar.
        static readonly GUIContent BodyTitle = new GUIContent("Name & Location", "The source renderer the shapes were sculpted on, and the transfer group's name");
        static readonly GUIContent ShapesTitle = new GUIContent("Shapes to Transfer", "The body's shapes to copy onto the outfit and to toggle");
        // "Source renderer", as in every other window (2.1.0, twelfth round, the owner; it said "Body").
        static readonly GUIContent BodyLabel = new GUIContent("Source renderer", "Source SkinnedMeshRenderer containing the sculpted blendshapes. The transfer setup is added to its avatar.");
        static readonly GUIContent GroupNameLabel = new GUIContent("Group name", "The transfer group's name in the avatar's Advanced Shape Transfer component");
        const string GroupNameControl = "BaviShapeToggleSetup.GroupName";
        static readonly GUIContent SetUpContent = new GUIContent("Set Up", "Creates the transfer group and toggles. Press Ctrl+Z to undo.");

        [MenuItem(BaviMenu.ShapeToggleSetup, priority = BaviMenu.ShapeToggleSetupPriority)]
        static void FromMenu()
        {
            GameObject selected = Selection.activeGameObject;
            Open(selected != null ? selected.GetComponent<SkinnedMeshRenderer>() : null, null);
        }

        /// <summary>Open the setup with <paramref name="body"/> (when given) and <paramref name="shapes"/> ticked.</summary>
        public static void Open(SkinnedMeshRenderer body, IList<string> shapes)
        {
            var window = GetWindow<ShapeToggleSetupWindow>("Shape Toggle Setup");
            window.minSize = new Vector2(380f, 360f);
            if (body != null && body != window._body)
            {
                window._body = body;
                window._ticked.Clear();
            }
            if (shapes != null)
                foreach (string s in shapes)
                    if (!string.IsNullOrEmpty(s) && !window._ticked.Contains(s)) window._ticked.Add(s);
            window._status = null;
            window._dirty = true;
            window.Show();
            window.Focus();
        }

        void OnEnable()
        {
            _list = new FixedList("BaviShapeToggleSetup_ListLimit", 12)
            {
                Selectable = true,
                EmptyText = "Pick the body above.",
                NoMatchText = "No shape matches the search.",
            };
            _dirty = true;
        }

        void OnFocus() => _dirty = true;
        void OnHierarchyChange()
        {
            _dirty = true;
            Repaint();
        }

        void Rebuild()
        {
            _dirty = false;
            _rows = new List<string>();
            _transferredBy = new Dictionary<string, string>();
            _toggled = new HashSet<string>();
            _onMesh = 0;
            Mesh mesh = _body != null ? _body.sharedMesh : null;
            if (mesh != null)
                for (int i = 0; i < mesh.blendShapeCount; i++) _rows.Add(mesh.GetBlendShapeName(i));
            _onMesh = _rows.Count;
            // A shape ticked from a Mesh Editor session that is not saved yet: listed after the mesh's own.
            foreach (string t in _ticked)
                if (!_rows.Contains(t)) _rows.Add(t);
            if (_body == null) return;
            GameObject avatar = AvatarRoots.Of(_body.transform);
            foreach (string row in _rows)
            {
                string group = ShapeToggleSetup.TransferringGroup(avatar, _body, row);
                if (group != null) _transferredBy[row] = group;
            }
            _toggled = VrcFuryToggles.ShapesWithToggles(avatar);
        }

        void OnGUI()
        {
            if (_dirty && Event.current.type == EventType.Layout) Rebuild();
            float labelWidth = EditorGUIUtility.labelWidth, fieldWidth = EditorGUIUtility.fieldWidth;
            EditorGUIUtility.labelWidth = BaviGui.LabelColumnWidth();
            EditorGUIUtility.fieldWidth = BaviGui.NumberFieldWidth;
            BaviGui.ResetRows("ShapeToggleSetup");
            try
            {
                GUILayout.BeginArea(new Rect(0f, 0f, position.width, Mathf.Max(0f, position.height - BarHeight)));
                _scroll = EditorGUILayout.BeginScrollView(_scroll);
                EditorGUILayout.BeginVertical(PageStyle);
                DrawBody();
                DrawShapes();
                DrawToggleCard();
                EditorGUILayout.EndVertical();
                EditorGUILayout.EndScrollView();
                GUILayout.EndArea();
                DrawBar(new Rect(0f, position.height - BarHeight, position.width, BarHeight));
            }
            finally
            {
                EditorGUIUtility.labelWidth = labelWidth;
                EditorGUIUtility.fieldWidth = fieldWidth;
            }
        }

        static GUIStyle _page;
        static GUIStyle PageStyle => _page ??= new GUIStyle { padding = new RectOffset(6, 6, 6, 2) };

        void DrawBody()
        {
            BaviGui.BeginFixedSection(BodyTitle);
            float column = EditorGUIUtility.labelWidth;
            var body = (SkinnedMeshRenderer)BaviGui.ObjectRow(BodyLabel, column, _body, typeof(SkinnedMeshRenderer),
                () => ObjectRowMenus.ShowSource(_body, SetBody));
            if (body != _body) SetBody(body);
            if (_body != null && _body.sharedMesh == null) BaviGui.ProblemLine(column, "This renderer has no mesh.");
            var row = BaviGui.LabelRow(GroupNameLabel, column);
            Rect field = BaviGui.Middle(row.Rest, BaviGui.LineHeight);
            GUI.SetNextControlName(GroupNameControl);
            _groupName = EditorGUI.TextField(field, _groupName ?? string.Empty);
            // While empty: the name the setup makes up, inside the field.
            List<string> ticked = TickedRows();
            if (string.IsNullOrEmpty(_groupName) && _body != null && ticked.Count > 0 && Event.current.type == EventType.Repaint
                && GUI.GetNameOfFocusedControl() != GroupNameControl)
                GUI.Label(new Rect(field.x + 3f, field.y, field.width - 6f, field.height), ShapeToggleSetup.GroupName(_body, ticked), BaviGui.DimLabelStyle);
            BaviGui.EndSection(true);
        }

        void SetBody(SkinnedMeshRenderer body)
        {
            _body = body;
            _ticked.Clear();
            _status = null;
            _dirty = true;
            Repaint();
        }

        void DrawShapes()
        {
            int ticked = TickedRows().Count;
            BaviGui.BeginFixedSection(ShapesTitle);   // no counts in headers (2.1.0, eleventh round)
            _list.Searchable = _rows.Count > 6;
            _list.EmptyText = _body == null ? "Pick the body above." : "This mesh has no blendshapes.";
            _list.SearchRowRight = _rows.Count == 0 ? null : (BaviGui.HeaderControls)((ref RowCutter r) =>
            {
                if (GUI.Button(BaviGui.Middle(r.Right(44f), BaviGui.LineHeight), new GUIContent("None", "Untick every shape listed"), EditorStyles.miniButton))
                    SetShown(false);
                if (GUI.Button(BaviGui.Middle(r.Right(36f), BaviGui.LineHeight), new GUIContent("All", "Tick every shape listed"), EditorStyles.miniButton))
                    SetShown(true);
            });
            _list.OnSpace = rows => SetRows(rows, !AllTicked(rows));
            _list.Draw(_rows.Count,
                (i, text) => _rows[i].IndexOf(text, System.StringComparison.OrdinalIgnoreCase) >= 0,
                (r, i) =>
                {
                    string name = _rows[i];
                    bool on = _ticked.Contains(name);
                    bool now = FixedList.ToggleRow(r, on, name, Note(i, name), () => ShowRowMenu(name, i), tooltip: Tip(i, name),
                        noteIsWarning: i >= _onMesh, list: _list, index: i);
                    if (now != on) SetRows(_list.RowsFor(i), now);
                });
            BaviGui.EndSection(true);
        }

        string Note(int i, string name)
        {
            if (i >= _onMesh) return "not saved yet";
            bool carried = _transferredBy.ContainsKey(name), toggled = _toggled.Contains(name);
            if (carried && toggled) return "transferred · has toggle";
            if (carried) return "transferred";
            if (toggled) return "has toggle";
            return null;
        }

        string Tip(int i, string name)
        {
            if (i >= _onMesh) return name + ": made in the Mesh Editor and not saved yet. The transfer and the toggle find it once the edit is saved.";
            if (_transferredBy.TryGetValue(name, out string group)) return $"{name}: the group '{group}' already copies it onto the outfit; Set Up adds only its toggle.";
            return name;
        }

        bool AllTicked(List<int> rows)
        {
            foreach (int i in rows) if (!_ticked.Contains(_rows[i])) return false;
            return true;
        }

        void SetRows(List<int> rows, bool on)
        {
            foreach (int i in rows)
            {
                string name = _rows[i];
                if (on && !_ticked.Contains(name)) _ticked.Add(name);
                else if (!on) _ticked.Remove(name);
            }
            _status = null;
            Repaint();
        }

        void SetShown(bool on)
        {
            foreach (int i in _list.Shown)
            {
                string name = _rows[i];
                if (on && !_ticked.Contains(name)) _ticked.Add(name);
                else if (!on) _ticked.Remove(name);
            }
            _status = null;
        }

        void ShowRowMenu(string name, int index)
        {
            var menu = new GenericMenu();
            _list.AddSelectionTicks(menu, index, "Shapes", SetRows);
            menu.AddItem(new GUIContent("Tick Only This"), false, () => { _ticked.Clear(); _ticked.Add(name); _status = null; Repaint(); });
            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("Tick All"), false, () => { foreach (string r in _rows) if (!_ticked.Contains(r)) _ticked.Add(r); _status = null; Repaint(); });
            menu.AddItem(new GUIContent("Untick All"), false, () => { _ticked.Clear(); _status = null; Repaint(); });
            menu.ShowAsContext();
        }

        void DrawToggleCard()
        {
            if (_toggle.Draw(TickedRows())) _status = null;   // a change makes the last run's "Done" line stale
        }

        /// <summary>The ticked shapes, in the list's order.</summary>
        List<string> TickedRows()
        {
            var list = new List<string>();
            foreach (string r in _rows) if (_ticked.Contains(r)) list.Add(r);
            return list;
        }

        void DrawBar(Rect r)
        {
            List<string> shapes = TickedRows();
            string blocker = _body == null ? "Pick the source renderer: the one you sculpted the shapes on."
                : shapes.Count == 0 ? "Tick the shapes to set up."
                : null;
            // Nothing to do: the button is grey and the line says why (a critic, Docs/37 rule 13).
            string plan = blocker == null ? Plan(shapes) : null;
            if (plan == NothingToDo) blocker = plan;
            string text;
            BaviGui.StatusKind kind = BaviGui.StatusKind.Waiting;
            if (!string.IsNullOrEmpty(_status)) { text = _status; kind = _statusKind; }
            else text = blocker ?? plan;
            if (!BaviGui.RunBar(r, SetUpContent, blocker == null, text, kind)) return;

            // After the GUI pass: it changes the scene.
            ShapeToggleSetup.Options options = _toggle.Options();
            SkinnedMeshRenderer body = _body;
            string groupName = _groupName;
            EditorApplication.delayCall += () =>
            {
                ShapeToggleSetup.Result result = ShapeToggleSetup.Show(ShapeToggleSetup.SetUp(body, shapes, options, groupName));
                _status = result.Line().Replace("[Shape Transfer] Shape toggles: ", "Done: ");
                _statusKind = BaviGui.StatusKind.Done;
                _dirty = true;
                Repaint();
            };
        }

        /// <summary>What Set Up will do, in one line.</summary>
        string Plan(List<string> shapes)
        {
            int carry = 0;
            foreach (string s in shapes) if (!_transferredBy.ContainsKey(s)) carry++;
            var parts = new List<string>();
            if (carry > 0)
            {
                GameObject avatar = AvatarRoots.Of(_body.transform);
                bool hasComponent = avatar.GetComponentInChildren<ShapeTransferComponent>(true) != null;
                parts.Add(hasComponent ? $"add a group to {avatar.name}'s component" : $"make the component under {avatar.name}");
            }
            string toggles = _toggle.Plan(shapes, _toggled);
            if (toggles != null) parts.Add("make " + toggles);
            return parts.Count == 0 ? NothingToDo : "Set Up will " + string.Join(" and ", parts) + ".";
        }

        const string NothingToDo = "Every ticked shape is transferred and has a toggle already.";
    }
}
