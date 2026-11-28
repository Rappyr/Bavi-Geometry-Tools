using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// WHICH OUTFIT A LISTED MESH IS IN (2.1.0, the owner: the component's targets were "one big list instead of identifying
    /// it as one outfit/prefab based upon hierarchy"). The headings are the mesh picker's (<see cref="MeshPickerGroup.Build"/>),
    /// the ones Active shapes shows and Outfit as one mesh joins: a prefab's outermost root, a child of the avatar, or the
    /// avatar's own meshes. The target lists (the transfer windows' Meshes, the component's Targets) draw them through
    /// <see cref="FixedList.HeadingOf"/>, with the line Active shapes draws (<see cref="Line"/>, <see cref="Name"/>).
    ///
    /// | Heading line | |
    /// |---|---|
    /// | Background | The caption fill, as a box's caption strip |
    /// | Name | Bold; then "prefab" or "avatar" as a badge |
    /// | Right | The list's own controls (a tick or ✕ for all its meshes, ⋮) |
    /// </summary>
    public sealed class OutfitHeadings
    {
        /// <summary>One heading.</summary>
        public sealed class Heading
        {
            public string Key;
            public string Name;
            /// <summary>Its object (null for <see cref="Other"/>).</summary>
            public Transform Top;
            public bool IsPrefab, IsAvatar;
            /// <summary>"prefab", "avatar", or null.</summary>
            public string Badge => IsPrefab ? "prefab" : IsAvatar ? "avatar" : null;
        }

        /// <summary>A mesh under none of the avatar's headings (not under it, or missing).</summary>
        public static readonly Heading Other = new Heading { Key = "\u0001other", Name = "Other meshes" };

        readonly Dictionary<SkinnedMeshRenderer, Heading> _of = new Dictionary<SkinnedMeshRenderer, Heading>();
        readonly Dictionary<string, Heading> _byKey = new Dictionary<string, Heading>();
        Transform _avatar;
        SkinnedMeshRenderer _source;
        double _at = double.MinValue;

        /// <summary>
        /// The headings of the meshes under <paramref name="avatar"/>, less <paramref name="source"/>: built again when either
        /// changes, else at most once a second, on a layout event (a mesh moved in the Hierarchy is seen then).
        /// </summary>
        public void Refresh(Transform avatar, SkinnedMeshRenderer source)
        {
            bool stale = Event.current == null || Event.current.type == EventType.Layout;
            if (avatar == _avatar && source == _source && !(stale && EditorApplication.timeSinceStartup - _at > 1.0)) return;
            _avatar = avatar;
            _source = source;
            _at = EditorApplication.timeSinceStartup;
            _of.Clear();
            _byKey.Clear();
            _byKey[Other.Key] = Other;
            if (avatar == null) return;
            foreach (MeshPickerGroup g in MeshPickerGroup.Build(avatar, source))
            {
                var h = new Heading
                {
                    Key = g.Top != null ? g.Top.GetInstanceID().ToString() : g.Name,
                    Name = g.Name, Top = g.Top, IsPrefab = g.IsPrefab, IsAvatar = g.IsAvatar,
                };
                _byKey[h.Key] = h;
                foreach (MeshPickerGroup.Entry e in g.Meshes) if (e.Renderer != null) _of[e.Renderer] = h;
            }
        }

        /// <summary>The heading <paramref name="renderer"/> is listed under (<see cref="Other"/> when none).</summary>
        public Heading Of(SkinnedMeshRenderer renderer) => renderer != null && _of.TryGetValue(renderer, out Heading h) ? h : Other;

        /// <summary>
        /// The heading of any renderer: a SkinnedMeshRenderer's as above; a MeshRenderer (Simple Shape Transfer writes those)
        /// under the outfit whose top object holds it, the deepest when several do (2.1.0, Docs/46).
        /// </summary>
        public Heading Of(Renderer renderer)
        {
            if (renderer is SkinnedMeshRenderer smr) return Of(smr);
            if (renderer == null) return Other;
            Heading best = Other;
            int bestDepth = -1;
            foreach (Heading h in _byKey.Values)
            {
                if (h.Top == null || !renderer.transform.IsChildOf(h.Top)) continue;
                int depth = 0;
                for (Transform t = h.Top; t != null; t = t.parent) depth++;
                if (depth > bestDepth) { best = h; bestDepth = depth; }
            }
            return best;
        }

        /// <summary>The heading of a key <see cref="Of"/> gave.</summary>
        public Heading ByKey(string key) => key != null && _byKey.TryGetValue(key, out Heading h) ? h : Other;

        /// <summary>A heading line's background; the room for its controls and name (cut the controls from the right first).</summary>
        public static RowCutter Line(Rect r)
        {
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(r, BaviGui.CaptionFill);
            BaviGui.DrawRowBackground(r, false);
            return new RowCutter(new Rect(r.x + 4f, r.y, r.width - 8f, r.height));
        }

        /// <summary>
        /// The fold arrow at the left of a heading line (the mesh picker's): drawn open or closed, true when clicked. A heading
        /// that folds draws it first, then its name.
        /// </summary>
        public static bool FoldArrow(ref RowCutter row, bool open)
        {
            Rect arrow = row.Left(12f);
            row.Left(2f);
            if (Event.current.type == EventType.Repaint)
                EditorStyles.foldout.Draw(BaviGui.Middle(arrow, 13f), GUIContent.none, false, false, open, false);
            if (Event.current.type != EventType.MouseDown || !arrow.Contains(Event.current.mousePosition)) return false;
            Event.current.Use();
            return true;
        }

        /// <summary>The heading's name in bold and its badge, from the left of what is left of <paramref name="row"/>.</summary>
        public static void Name(ref RowCutter row, string name, string badge, string tooltip, bool dim = false)
        {
            float nameWidth = Mathf.Min(BaviGui.Fit(BaviGui.RowNameBoldStyle, name, 2f),
                Mathf.Max(0f, row.Width - (badge != null ? BaviGui.PillBadgeWidth(badge) + 4f : 0f)));
            BaviGui.FittedLabel(BaviGui.Middle(row.Left(nameWidth), BaviGui.LineHeight), name, dim ? BaviGui.DimLabelStyle : BaviGui.RowNameBoldStyle, tooltip);
            if (badge == null || row.Width <= 20f) return;
            row.Left(4f);
            BaviGui.PillBadge(row.Left(Mathf.Min(BaviGui.PillBadgeWidth(badge), row.Width)), badge);
        }

        /// <summary>Selects and pings the heading's object.</summary>
        public static void SelectInHierarchy(Heading h)
        {
            if (h?.Top == null) return;
            Selection.activeTransform = h.Top;
            EditorGUIUtility.PingObject(h.Top.gameObject);
        }
    }
}
