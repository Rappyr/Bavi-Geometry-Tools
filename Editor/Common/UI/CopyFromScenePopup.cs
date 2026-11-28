using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// ACTIVE SHAPES ▸ COPY FROM THE SCENE… (2.1.0, the owner: "Copy the current active/inactive shapes to the list"). Lists
    /// every shape set in the scene now (a weight not 0 in the renderer's Inspector) on the source and on the targets, by
    /// outfit, in the mesh picker's look; Replace puts the ticked ones in the lists (undoable on a component).
    ///
    ///     Copy from the scene
    ///     Source · Body_Base
    ///       ☑ Foot_HighHeel 100       ☑ Nail_point 25            (one per line)
    ///     Lime_kisekae Variant
    ///       ☑ Blouse_waist_slim 50 · Blouse
    ///     LUNALICE_Black01_Mono
    ///       ☐ R_Delete 100 · Lower_Tights          part toggle
    ///     53 shrink keys left at 0           [Cancel] [Replace with 4]
    ///
    /// | Shape | Comes |
    /// |---|---|
    /// | A shrink key or a section marker | Not listed; counted in the footer (never on) |
    /// | A part toggle (a word Delete, OFF, hide: <c>R_Delete</c>, <c>Highheels_OFF</c>) | Unticked: a part folded away would be measured where it is not |
    /// | A name ticked in Shapes (the list the transfer copies), on the source or a target | Unticked, "ticked in Shapes": a target is never measured with a shape it receives, and an active source shape is not copied |
    /// | Any other | Ticked |
    ///
    /// Modular Avatar's Blendshape Sync writes the body's weight into the clothing's Inspector while editing, so synced
    /// shapes are copied as they show.
    /// </summary>
    internal sealed class CopyFromScenePopup : PopupWindowContent
    {
        const float FooterHeight = 30f, TitleHeight = 22f, Indent = 22f;
        static readonly Regex PartToggle = new Regex(@"(^|[_\s.\-])(delete|del|off|hide|hidden)($|[_\s.\-\d])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        sealed class Entry
        {
            public string Heading;
            public SkinnedMeshRenderer Renderer;   // null for a heading line
            public bool IsSource;
            public string Name;
            public float Weight;
            public bool Ticked;
            public string Note;
            public bool Warn;
        }

        readonly List<Entry> _entries = new List<Entry>();
        readonly Action<List<BlendShapeActivation>, List<TargetShapeActivation>> _done;
        readonly float _width;
        readonly int _shrinkLeft;
        Vector2 _scroll;

        static GUIStyle _titleStyle;
        static GUIStyle TitleStyle => _titleStyle ??= new GUIStyle(EditorStyles.boldLabel) { fontSize = 12, normal = { textColor = BaviGui.TitleText } };

        /// <summary>A part toggle by its name: a word Delete, Del, OFF, hide or hidden.</summary>
        public static bool IsPartToggle(string name) => !string.IsNullOrEmpty(name) && PartToggle.IsMatch(name);

        public CopyFromScenePopup(SkinnedMeshRenderer source, List<(string name, IReadOnlyList<SkinnedMeshRenderer> meshes)> headings,
            ICollection<string> transferred, Action<List<BlendShapeActivation>, List<TargetShapeActivation>> done, float width)
        {
            _done = done;
            _width = Mathf.Max(340f, width);
            int shrink = 0;
            // The outfits listed are the transfer's: they are worn, the avatar's others are not (OutfitScope, 2.1.0).
            var all = new List<SkinnedMeshRenderer>();
            if (headings != null) foreach (var h in headings) foreach (SkinnedMeshRenderer m in h.meshes) if (m != null) all.Add(m);
            _scope = OutfitScope.For(source, all);
            if (source != null && source.sharedMesh != null)
            {
                _entries.Add(new Entry { Heading = "Source · " + source.name, IsSource = true });
                AddShapes(source, true, transferred, ref shrink);
            }
            var seen = new HashSet<SkinnedMeshRenderer>();
            if (headings != null)
                foreach ((string name, IReadOnlyList<SkinnedMeshRenderer> meshes) in headings)
                {
                    int headingAt = _entries.Count;
                    _entries.Add(new Entry { Heading = name });
                    foreach (SkinnedMeshRenderer m in meshes)
                        if (m != null && m != source && seen.Add(m)) AddShapes(m, false, transferred, ref shrink);
                    if (_entries.Count == headingAt + 1) _entries.RemoveAt(headingAt);   // nothing set under it
                }
            _shrinkLeft = shrink;
        }

        OutfitScope _scope;

        void AddShapes(SkinnedMeshRenderer r, bool isSource, ICollection<string> transferred, ref int shrink)
        {
            Mesh mesh = r.sharedMesh;
            if (mesh == null) return;
            Dictionary<string, float> changed = SceneShapes.ChangedOn(r, _scope);   // 2.1.0: Modular Avatar's Shape Changers too
            for (int i = 0; i < mesh.blendShapeCount; i++)
            {
                float w = SceneShapes.Weight(r, i, changed);
                if (w == 0f) continue;
                string name = mesh.GetBlendShapeName(i);
                if (ShrinkShapes.Ignored(mesh, name)) { shrink++; continue; }
                var e = new Entry { Renderer = r, IsSource = isSource, Name = name, Weight = Mathf.Clamp(w, 0f, 100f), Ticked = true };
                // A name this group transfers: on a target it would be measured against itself; on the source, active would
                // stop it being transferred (a review). Unticked either way.
                if (transferred != null && transferred.Contains(name)) { e.Ticked = false; e.Note = "ticked in Shapes"; e.Warn = true; }
                else if (IsPartToggle(name)) { e.Ticked = false; e.Note = "part toggle"; }
                _entries.Add(e);
            }
        }

        int Ticked
        {
            get
            {
                int n = 0;
                foreach (Entry e in _entries) if (e.Renderer != null && e.Ticked) n++;
                return n;
            }
        }

        public override Vector2 GetWindowSize() =>
            new Vector2(_width, Mathf.Clamp(TitleHeight + 6f + Mathf.Max(1, _entries.Count) * BaviGui.RowHeight + FooterHeight + 4f, 140f, 460f));

        public override void OnGUI(Rect rect)
        {
            Event e = Event.current;
            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape) { editorWindow?.Close(); e.Use(); return; }
            if (e.type == EventType.Repaint) EditorGUI.DrawRect(rect, BaviGui.CardBodyFill);
            var title = new Rect(rect.x + 8f, rect.y + 2f, rect.width - 16f, TitleHeight);
            GUI.Label(title, "Copy from the scene", TitleStyle);
            var footer = new Rect(rect.x, rect.yMax - FooterHeight, rect.width, FooterHeight);
            var list = new Rect(rect.x + 4f, title.yMax + 4f, rect.width - 8f, footer.y - title.yMax - 6f);
            DrawList(list);
            DrawFooter(footer);
        }

        void DrawList(Rect area)
        {
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(area, BaviGui.ListFill);
            if (_entries.Count == 0)
            {
                GUI.Label(new Rect(area.x + 6f, area.y + 2f, area.width - 12f, BaviGui.RowHeight),
                    "Nothing is set in the scene: every shape is at 0.", BaviGui.DimLabelStyle);
                return;
            }
            var content = new Rect(0f, 0f, area.width - (_entries.Count * BaviGui.RowHeight > area.height ? 14f : 0f), _entries.Count * BaviGui.RowHeight);
            _scroll = GUI.BeginScrollView(area, _scroll, content);
            for (int i = 0; i < _entries.Count; i++)
            {
                var r = new Rect(0f, i * BaviGui.RowHeight, content.width, BaviGui.RowHeight);
                if (r.yMax < _scroll.y || r.y > _scroll.y + area.height) continue;
                Entry entry = _entries[i];
                if (entry.Renderer == null)
                {
                    if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(r, BaviGui.CaptionFill);
                    BaviGui.FittedLabel(BaviGui.Middle(new Rect(r.x + 6f, r.y, r.width - 12f, r.height), BaviGui.LineHeight), entry.Heading, BaviGui.RowNameBoldStyle);
                    continue;
                }
                string label = entry.IsSource ? $"{entry.Name}  {entry.Weight:0.##}" : $"{entry.Name}  {entry.Weight:0.##} · {entry.Renderer.name}";
                var row = new Rect(r.x + Indent, r.y, r.width - Indent, r.height);
                bool now = FixedList.ToggleRow(row, entry.Ticked, label, entry.Note, null, false, false, label, entry.Warn);
                if (now != entry.Ticked) entry.Ticked = now;
            }
            GUI.EndScrollView();
        }

        void DrawFooter(Rect r)
        {
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(r, BaviGui.CardHeaderFill);
                EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 1f), BaviGui.FrameBorder);
            }
            var row = new RowCutter(new Rect(r.x + 8f, r.y, r.width - 14f, r.height));
            int ticked = Ticked;
            var confirm = new GUIContent($"Replace with {ticked}", "Replace both lists with the ticked shapes (Undo puts them back).");
            Rect button = BaviGui.Middle(row.Right(Mathf.Max(90f, BaviGui.Fit(BaviGui.PrimaryButtonStyle, confirm.text, 16f))), 22f);
            row.Right(BaviGui.Gap);
            Rect cancel = BaviGui.Middle(row.Right(64f), 22f);
            string left = _shrinkLeft == 1 ? "1 shrink key left at 0" : $"{_shrinkLeft} shrink keys left at 0";
            GUI.Label(BaviGui.Middle(row.Rest, BaviGui.LineHeight), new GUIContent(_shrinkLeft > 0 ? left : string.Empty,
                "Shrink keys pull the body in under clothing; they are always kept at 0 during the transfer."), BaviGui.DimLabelStyle);
            if (GUI.Button(cancel, "Cancel")) editorWindow?.Close();
            if (GUI.Button(button, confirm, BaviGui.PrimaryButtonStyle)) Confirm();
        }

        void Confirm()
        {
            var source = new List<BlendShapeActivation>();
            var targets = new List<TargetShapeActivation>();
            foreach (Entry e in _entries)
            {
                if (e.Renderer == null || !e.Ticked) continue;
                if (e.IsSource) source.Add(new BlendShapeActivation(e.Name, e.Weight));
                else targets.Add(new TargetShapeActivation(e.Renderer, e.Name, e.Weight));
            }
            editorWindow?.Close();
            _done?.Invoke(source, targets);
        }

        /// <summary>The lists Replace would make, ticks as they come (tests; the pop-up's own Confirm uses the user's ticks).</summary>
        internal void Defaults(out List<BlendShapeActivation> source, out List<TargetShapeActivation> targets)
        {
            source = new List<BlendShapeActivation>();
            targets = new List<TargetShapeActivation>();
            foreach (Entry e in _entries)
            {
                if (e.Renderer == null || !e.Ticked) continue;
                if (e.IsSource) source.Add(new BlendShapeActivation(e.Name, e.Weight));
                else targets.Add(new TargetShapeActivation(e.Renderer, e.Name, e.Weight));
            }
        }

        internal int ShrinkLeft => _shrinkLeft;
    }
}
