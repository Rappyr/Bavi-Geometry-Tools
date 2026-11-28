using System;
using System.Collections.Generic;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

namespace BaviGeometry.MeshEditor.UI
{
    /// <summary>
    /// The form behind the command bar: a name (typed, or picked from a list such as bone
    /// names), the meshes to apply it to, and one confirm button. A mesh that cannot take the
    /// action says why on its row and is left out; nothing happens until the button is pressed.
    /// </summary>
    internal sealed class MeshBatchPopup : PopupWindowContent
    {
        /// <summary>What the form asks and does. Built by the window for each command.</summary>
        internal sealed class Request
        {
            public string Title;
            public string Confirm;
            /// <summary>One or two short sentences under the title. Optional.</summary>
            public string Description;
            public bool AsksName;
            public string NameLabel = "Name";
            public string InitialName = string.Empty;
            /// <summary>When set, the name is picked from this list instead of typed.</summary>
            public IReadOnlyList<string> Choices;
            public string MeshesLabel = "Meshes";
            /// <summary>Why a mesh cannot take the action with this name, or null when it can.</summary>
            public Func<MeshEditOwner, string, string> Check;
            /// <summary>A note for a mesh that can take it, such as its current name. Optional.</summary>
            public Func<MeshEditOwner, string, string> Detail;
            public Func<MeshEditOwner, bool> StartsTicked;
            /// <summary>True for a mesh the action would not change, such as a rename to its current name. Optional.</summary>
            public Func<MeshEditOwner, string, bool> Unchanged;
            /// <summary>Applies to the ticked meshes that pass the check; returns the ones changed.</summary>
            public Func<MeshEditorSession, List<int>, string, List<int>> Apply;
        }

        const float Width = 360f, Row = 20f, Pad = 10f, NoteWidth = 130f;
        const int MaxMeshRows = 8, MaxChoiceRows = 8;
        const string NameControl = "MeshBatchName";

        readonly MeshEditorSession _session;
        readonly Request _request;
        readonly EditorWindow _window;
        readonly HashSet<int> _ticked = new HashSet<int>();
        readonly List<string> _visibleChoices = new List<string>();
        string _name, _filter = string.Empty;
        Vector2 _meshScroll, _choiceScroll;
        SearchField _search;
        bool _focusPending = true;

        public MeshBatchPopup(MeshEditorSession session, Request request, EditorWindow window)
        {
            _session = session;
            _request = request;
            _window = window;
            _name = request.InitialName ?? string.Empty;
            if (Live && request.StartsTicked != null)
                foreach (var owner in session.EditSet.Owners)
                    if (request.StartsTicked(owner)) _ticked.Add(owner.Id);
        }

        bool Live => _session != null && MeshEditorSession.Instance == _session;
        int MeshCount => Live ? _session.EditSet.Owners.Count : 1;
        int ChoiceCount => _request.Choices?.Count ?? 0;

        static GUIStyle _descriptionStyle, _noteStyle, _blockedStyle, _choiceStyle;
        static GUIStyle DescriptionStyle => _descriptionStyle ??= new GUIStyle(EditorStyles.wordWrappedMiniLabel);
        static GUIStyle NoteStyle => _noteStyle ??= new GUIStyle(EditorStyles.miniLabel)
        {
            alignment = TextAnchor.MiddleRight, clipping = TextClipping.Clip,
            normal = { textColor = EditorGUIUtility.isProSkin ? new Color(0.62f, 0.62f, 0.62f) : new Color(0.4f, 0.4f, 0.4f) }
        };
        static GUIStyle BlockedStyle => _blockedStyle ??= new GUIStyle(NoteStyle)
        {
            normal = { textColor = EditorGUIUtility.isProSkin ? new Color(0.96f, 0.76f, 0.30f) : new Color(0.6f, 0.4f, 0f) }
        };
        static GUIStyle ChoiceStyle => _choiceStyle ??= new GUIStyle(EditorStyles.label)
        {
            alignment = TextAnchor.MiddleLeft, padding = new RectOffset(6, 4, 0, 0), clipping = TextClipping.Clip
        };

        float DescriptionHeight => string.IsNullOrEmpty(_request.Description)
            ? 0f : DescriptionStyle.CalcHeight(new GUIContent(_request.Description), Width - Pad * 2f) + 4f;

        float NameHeight
        {
            get
            {
                if (_request.Choices != null) return Row + 4f + Mathf.Max(1, Mathf.Min(ChoiceCount, MaxChoiceRows)) * 18f + 8f;
                return _request.AsksName ? Row + 6f : 0f;
            }
        }

        float MeshListHeight => Mathf.Min(MeshCount, MaxMeshRows) * Row;

        public override Vector2 GetWindowSize() =>
            new Vector2(Width, Pad + Row + 2f + DescriptionHeight + NameHeight + Row + MeshListHeight + 8f + Row + Pad);

        public override void OnGUI(Rect rect)
        {
            if (!Live)
            {
                GUI.Label(new Rect(Pad, Pad, rect.width - Pad * 2f, Row), "Edit mode has ended.", EditorStyles.miniLabel);
                return;
            }
            bool submit = Event.current.type == EventType.KeyDown &&
                (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter);
            if (submit) Event.current.Use();

            float x = Pad, w = rect.width - Pad * 2f, y = Pad;
            GUI.Label(new Rect(x, y, w, Row), _request.Title, EditorStyles.boldLabel);
            y += Row + 2f;
            if (!string.IsNullOrEmpty(_request.Description))
            {
                float h = DescriptionHeight;
                GUI.Label(new Rect(x, y, w, h - 4f), _request.Description, DescriptionStyle);
                y += h;
            }

            if (_request.Choices != null) y = DrawChoices(x, y, w);
            else if (_request.AsksName) y = DrawNameField(x, y, w);

            y = DrawMeshes(x, y, w);

            y += 8f;
            List<int> ready = ReadyOwners();
            bool nameOk = !(_request.AsksName || _request.Choices != null) || MeshBatchCommands.IsUsableName(_name);
            bool canApply = nameOk && ready.Count > 0;
            var cancel = new Rect(x + w - 164f, y, 80f, Row);
            var confirm = new Rect(x + w - 80f, y, 80f, Row);
            if (GUI.Button(cancel, "Cancel")) editorWindow.Close();
            using (new EditorGUI.DisabledScope(!canApply))
            {
                string label = canApply && ready.Count > 1 ? $"{_request.Confirm} ({ready.Count})" : _request.Confirm;
                if ((GUI.Button(confirm, label) || submit) && canApply) Apply(ready);
            }
        }

        float DrawNameField(float x, float y, float w)
        {
            var label = new Rect(x, y, 70f, Row);
            GUI.Label(label, _request.NameLabel);
            GUI.SetNextControlName(NameControl);
            _name = EditorGUI.TextField(new Rect(x + 74f, y + 1f, w - 74f, Row - 2f), _name);
            if (_focusPending && Event.current.type == EventType.Repaint)
            {
                _focusPending = false;
                EditorGUI.FocusTextInControl(NameControl);
                editorWindow.Repaint();
            }
            return y + Row + 6f;
        }

        float DrawChoices(float x, float y, float w)
        {
            _search ??= new SearchField();
            _filter = _search.OnGUI(new Rect(x, y + 1f, w, Row - 2f), _filter);
            if (_focusPending && Event.current.type == EventType.Repaint)
            {
                _focusPending = false;
                _search.SetFocus();
                editorWindow.Repaint();
            }
            y += Row + 4f;

            _visibleChoices.Clear();
            foreach (string choice in _request.Choices)
                if (string.IsNullOrEmpty(_filter) || choice.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0)
                    _visibleChoices.Add(choice);

            float height = Mathf.Max(1, Mathf.Min(ChoiceCount, MaxChoiceRows)) * 18f + 4f;
            var box = new Rect(x, y, w, height);
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(box, BaviGeometry.Common.BaviGui.ListFill);
                EditorGUI.DrawRect(new Rect(box.x, box.y, box.width, 1f), new Color(0f, 0f, 0f, 0.4f));
            }
            var inner = new Rect(box.x + 1f, box.y + 2f, box.width - 2f, box.height - 4f);
            if (ChoiceCount == 0)
            {
                GUI.Label(inner, "Every bone of these meshes already has a group.", EditorStyles.miniLabel);
                return y + height + 4f;
            }
            if (_visibleChoices.Count == 0)
            {
                GUI.Label(inner, "Nothing matches the search.", EditorStyles.miniLabel);
                return y + height + 4f;
            }
            var view = new Rect(0f, 0f, inner.width - (_visibleChoices.Count * 18f > inner.height ? 14f : 0f), _visibleChoices.Count * 18f);
            _choiceScroll = GUI.BeginScrollView(inner, _choiceScroll, view);
            for (int i = 0; i < _visibleChoices.Count; i++)
            {
                var r = new Rect(0f, i * 18f, view.width, 18f);
                bool selected = _visibleChoices[i] == _name;
                if (selected && Event.current.type == EventType.Repaint)
                    EditorGUI.DrawRect(r, EditorGUIUtility.isProSkin ? new Color(0.17f, 0.36f, 0.53f) : new Color(0.62f, 0.75f, 0.9f));
                if (GUI.Button(r, _visibleChoices[i], ChoiceStyle)) _name = _visibleChoices[i];
            }
            GUI.EndScrollView();
            return y + height + 4f;
        }

        float DrawMeshes(float x, float y, float w)
        {
            var owners = _session.EditSet.Owners;
            var header = new Rect(x, y, w, Row);
            GUI.Label(header, _request.MeshesLabel, EditorStyles.boldLabel);
            const float buttons = 44f;
            if (GUI.Button(new Rect(header.xMax - buttons * 2f, header.y + 1f, buttons, Row - 2f), "All", EditorStyles.miniButtonLeft))
                foreach (var owner in owners) _ticked.Add(owner.Id);
            if (GUI.Button(new Rect(header.xMax - buttons, header.y + 1f, buttons, Row - 2f), "None", EditorStyles.miniButtonRight))
                _ticked.Clear();
            y += Row;

            var list = new Rect(x, y, w, MeshListHeight);
            var view = new Rect(0f, 0f, list.width - (owners.Count > MaxMeshRows ? 14f : 0f), owners.Count * Row);
            _meshScroll = GUI.BeginScrollView(list, _meshScroll, view);
            for (int i = 0; i < owners.Count; i++)
            {
                var owner = owners[i];
                var r = new Rect(0f, i * Row, view.width, Row);
                string blocked = _request.Check?.Invoke(owner, _name);
                string note = blocked ?? _request.Detail?.Invoke(owner, _name);
                float noteWidth = string.IsNullOrEmpty(note) ? 0f : Mathf.Min(NoteWidth, NoteStyle.CalcSize(new GUIContent(note)).x + 4f);
                string meshName = owner.Renderer != null ? owner.Renderer.name : "Missing renderer";
                var toggle = new Rect(r.x, r.y + 1f, r.width - noteWidth - 6f, Row - 2f);
                // The toggle box takes about 16 px of the rectangle; the name gets the rest.
                string shownName = MeshEditorWindow.Ellipsize(meshName, EditorStyles.label, toggle.width - 18f);
                using (new EditorGUI.DisabledScope(blocked != null))
                {
                    bool on = _ticked.Contains(owner.Id) && blocked == null;
                    bool now = EditorGUI.ToggleLeft(toggle, new GUIContent(shownName, meshName), on);
                    if (now != on && blocked == null)
                    {
                        if (now) _ticked.Add(owner.Id); else _ticked.Remove(owner.Id);
                    }
                }
                if (noteWidth > 0f)
                {
                    GUIStyle style = blocked != null ? BlockedStyle : NoteStyle;
                    GUI.Label(new Rect(r.xMax - noteWidth, r.y, noteWidth, Row),
                        new GUIContent(MeshEditorWindow.Ellipsize(note, style, noteWidth), note), style);
                }
            }
            GUI.EndScrollView();
            return y + MeshListHeight;
        }

        List<int> ReadyOwners()
        {
            var ready = new List<int>();
            foreach (var owner in _session.EditSet.Owners)
                if (_ticked.Contains(owner.Id) && _request.Check?.Invoke(owner, _name) == null &&
                    !(_request.Unchanged?.Invoke(owner, _name) ?? false))
                    ready.Add(owner.Id);
            return ready;
        }

        void Apply(List<int> ready)
        {
            _request.Apply?.Invoke(_session, ready, _name);
            SceneView.RepaintAll();
            if (_window != null) _window.Repaint();
            editorWindow.Close();
            GUIUtility.ExitGUI();
        }
    }
}
