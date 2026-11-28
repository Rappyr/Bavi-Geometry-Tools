using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE TRANSFER WINDOWS' TARGET MESHES (2.0.90): the meshes found under the target root, one row
    /// each in a list of fixed length (<see cref="FixedList"/>), so Advanced Shape Transfer and Weight
    /// Transfer show their targets the same way.
    ///
    ///     [x] NEO Outfit  prefab                                          ⋮
    ///        [x] Shirt                  [Mask]  12,034 vertices · 2 shapes  ⋮
    ///
    /// | Part | What |
    /// |---|---|
    /// | Tick | <see cref="TargetInfo.IsEnabled"/>: the transfer writes this mesh |
    /// | Name | The renderer's name, bold while it is the picked row (<see cref="Picked"/>). Clicking it selects the row (Ctrl and Shift add, as in Unity; 2.0.98, it ticked the row before) and picks it when <see cref="OnPick"/> is set |
    /// | Selection | A selected row's tick, Space and its ⋮ act on every selected row (<see cref="FixedList"/>) |
    /// | Badge | <see cref="Badge"/>, e.g. "Mask" when the chosen mask is on this mesh |
    /// | Note | Vertex count, and the shape count when <see cref="ShowShapeCount"/>; or <see cref="Problem"/> in the warning colour |
    /// | ⋮ | Select in Hierarchy, Tick Only This, Tick All, Untick All, and <see cref="ExtraMenu"/> |
    /// | Outfit line (2.1.0) | The meshes under their outfit (<see cref="OutfitHeadings"/>: the outfits Active shapes shows and Outfit as one mesh joins). Its tick ticks or unticks every mesh of it, the ones a search hides too (mixed while some are ticked); ⋮ Tick Only This Outfit, Select in Hierarchy |
    /// </summary>
    public sealed class TransferTargetList
    {
        readonly FixedList _list;
        readonly OutfitHeadings _outfits = new OutfitHeadings();

        /// <summary>Show "· N shapes" after the vertex count (Shape Transfer).</summary>
        public bool ShowShapeCount = true;

        /// <summary>Why this mesh cannot be written (open in the Mesh Editor…), or null. Drawn in the warning colour.</summary>
        public Func<TargetInfo, string> Problem;

        /// <summary>A short badge for the row, or null.</summary>
        public Func<TargetInfo, string> Badge;

        /// <summary>When set, clicking a name picks that row (a selection band) instead of ticking it.</summary>
        public Action<TargetInfo> OnPick;

        /// <summary>The picked row's renderer, drawn with the selection band.</summary>
        public SkinnedMeshRenderer Picked;

        /// <summary>Called after a row's ⋮ changed ticks (it runs after the GUI pass, so <see cref="Draw"/> cannot report it).</summary>
        public Action Changed;

        /// <summary>More items for a row's ⋮, added after the standard ones.</summary>
        public Action<GenericMenu, TargetInfo> ExtraMenu;

        /// <param name="limitPref">The EditorPrefs key that remembers the list's height.</param>
        public TransferTargetList(string limitPref, int rows = 6)
        {
            _list = new FixedList(limitPref, rows)
            {
                EmptyText = "No skinned mesh under the root.",
                NoMatchText = "No mesh matches the search.",
                Selectable = true,
            };
        }

        /// <summary>Ticked rows / all rows, for a card's header ("4 of 5 ticked", as the shapes say it).</summary>
        public static string Summary(IList<TargetInfo> targets)
        {
            int ticked = 0, all = 0;
            if (targets != null)
                foreach (TargetInfo t in targets)
                {
                    if (t == null || t.Renderer == null) continue;
                    all++;
                    if (t.IsEnabled) ticked++;
                }
            return all == 0 ? null : $"{ticked} of {all} ticked";
        }

        /// <summary>Draw the list. True when a tick changed.</summary>
        public bool Draw(List<TargetInfo> targets)
        {
            targets ??= new List<TargetInfo>();
            bool changed = false;
            _list.Searchable = targets.Count > 6;   // All and None show either way (FixedList)
            _list.SearchRowRight = (ref RowCutter r) =>
            {
                if (GUI.Button(BaviGui.Middle(r.Right(44f), BaviGui.LineHeight), new GUIContent("None", "Untick every mesh listed"), EditorStyles.miniButton))
                    changed |= SetAll(targets, false);
                if (GUI.Button(BaviGui.Middle(r.Right(36f), BaviGui.LineHeight), new GUIContent("All", "Tick every mesh listed"), EditorStyles.miniButton))
                    changed |= SetAll(targets, true);
            };
            // Space ticks the selected meshes, or unticks them when every one is ticked.
            _list.OnSpace = rows => changed |= SetRows(targets, rows, !AllTicked(targets, rows));
            // 2.1.0: under their outfits, as Active shapes lists them (the avatar of the first mesh).
            Transform avatar = null;
            foreach (TargetInfo t in targets)
                if (t != null && t.Renderer != null) { avatar = AvatarRoots.Of(t.Renderer.transform)?.transform; break; }
            _outfits.Refresh(avatar, null);
            _list.HeadingOf = i => targets[i] != null ? _outfits.Of(targets[i].Renderer).Key : OutfitHeadings.Other.Key;
            // The line acts on every mesh of its outfit, the ones the search hides too (a review: "This Outfit").
            _list.DrawHeading = (r, key, shown) =>
            {
                var rows = new List<int>();
                for (int i = 0; i < targets.Count; i++)
                    if ((targets[i] != null ? _outfits.Of(targets[i].Renderer).Key : OutfitHeadings.Other.Key) == key) rows.Add(i);
                changed |= DrawOutfit(r, targets, _outfits.ByKey(key), rows);
            };
            _list.Draw(targets.Count,
                (i, text) => targets[i] != null && (targets[i].Name ?? string.Empty).IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0,
                (r, i) => changed |= DrawRow(r, targets, i));
            return changed;
        }

        static bool AllTicked(List<TargetInfo> targets, List<int> rows)
        {
            foreach (int i in rows) if (targets[i] != null && targets[i].Renderer != null && !targets[i].IsEnabled) return false;
            return true;
        }

        static bool SetRows(List<TargetInfo> targets, List<int> rows, bool on)
        {
            bool changed = false;
            foreach (int i in rows)
            {
                TargetInfo t = i < targets.Count ? targets[i] : null;
                if (t == null || t.Renderer == null || t.IsEnabled == on) continue;
                t.IsEnabled = on;
                changed = true;
            }
            if (changed) GUI.changed = true;
            return changed;
        }

        bool SetAll(List<TargetInfo> targets, bool on)
        {
            bool changed = false;
            foreach (int i in _list.Shown)
                if (targets[i] != null && targets[i].IsEnabled != on) { targets[i].IsEnabled = on; changed = true; }
            if (changed) GUI.changed = true;
            return changed;
        }

        /// <summary>An outfit's line: a tick for all its meshes (mixed while some are ticked), its name, ⋮.</summary>
        bool DrawOutfit(Rect r, List<TargetInfo> targets, OutfitHeadings.Heading outfit, List<int> rows)
        {
            RowCutter row = OutfitHeadings.Line(r);
            Rect tick = row.Left(16f);
            Rect menu = row.Right(18f);
            int ticked = 0, usable = 0;
            foreach (int i in rows)
            {
                if (targets[i] == null || targets[i].Renderer == null) continue;
                usable++;
                if (targets[i].IsEnabled) ticked++;
            }
            bool changed = false;
            using (new EditorGUI.DisabledScope(usable == 0))
            {
                bool mixed = EditorGUI.showMixedValue;
                EditorGUI.showMixedValue = ticked > 0 && ticked < usable;
                // EditorGUI's toggle: GUI.Toggle ignores showMixedValue (a review).
                bool on = EditorGUI.Toggle(BaviGui.Middle(tick, 16f), ticked == usable && usable > 0);
                EditorGUI.showMixedValue = mixed;
                if (on != (ticked == usable && usable > 0)) changed = SetRows(targets, rows, ticked < usable);
            }
            row.Left(4f);
            OutfitHeadings.Name(ref row, outfit.Name, outfit.Badge, $"{rows.Count} {(rows.Count == 1 ? "mesh" : "meshes")} of this outfit");
            if (BaviGui.RowMenuButton(menu))
            {
                EditorWindow window = EditorWindow.focusedWindow;
                var m = new GenericMenu();
                var mine = new HashSet<int>(rows);
                m.AddItem(new GUIContent("Tick Only This Outfit"), false, () =>
                {
                    for (int i = 0; i < targets.Count; i++) if (targets[i] != null) targets[i].IsEnabled = mine.Contains(i) && targets[i].Renderer != null;
                    Changed?.Invoke();
                    if (window != null) window.Repaint();
                });
                if (outfit.Top != null) m.AddItem(new GUIContent("Select in Hierarchy"), false, () => OutfitHeadings.SelectInHierarchy(outfit));
                else m.AddDisabledItem(new GUIContent("Select in Hierarchy"));
                m.ShowAsContext();
            }
            return changed;
        }

        bool DrawRow(Rect r, List<TargetInfo> targets, int index)
        {
            TargetInfo target = targets[index];
            if (target == null) return false;
            bool missing = target.Renderer == null;
            bool picked = !missing && Picked != null && target.Renderer == Picked;
            BaviGui.DrawRowBackground(r, picked || _list.IsSelected(index));
            // Indented under its outfit's line.
            var row = new RowCutter(new Rect(r.x + 16f, r.y, r.width - 20f, r.height));
            Rect tick = row.Left(16f);
            Rect menu = row.Right(18f);

            string problem = missing ? "missing" : Problem?.Invoke(target);
            string note = problem ?? Note(target);
            float noteWidth = Mathf.Min(BaviGui.Fit(BaviGui.DimMiniRightStyle, note, 2f), row.Width * 0.5f);
            Rect noteRect = row.Right(noteWidth);
            string badge = missing ? null : Badge?.Invoke(target);
            Rect badgeRect = string.IsNullOrEmpty(badge) ? default : row.Right(BaviGui.PillBadgeWidth(badge));

            bool changed = false;
            using (new EditorGUI.DisabledScope(missing))
            {
                bool on = GUI.Toggle(BaviGui.Middle(tick, 16f), target.IsEnabled, new GUIContent(string.Empty, "Ticked: the transfer writes this mesh"));
                if (on != target.IsEnabled) changed = SetRows(targets, _list.RowsFor(index), on);
            }

            string name = target.Renderer != null ? target.Renderer.name : target.Name ?? "(missing)";
            BaviGui.FittedLabel(row.Rest, name, picked ? BaviGui.RowNameBoldStyle : BaviGui.RowNameStyle);
            if (!missing && _list.NameClick(row.Rest, index) && OnPick != null)
            {
                Picked = target.Renderer;
                OnPick(target);
            }

            if (!string.IsNullOrEmpty(badge)) BaviGui.PillBadge(badgeRect, badge);
            if (problem != null)
                BaviGui.FittedLabel(BaviGui.Middle(noteRect, BaviGui.LineHeight), problem, BaviGui.Tinted(BaviGui.DimMiniRightStyle, BaviGui.WarningText), problem);
            else BaviGui.FittedLabel(BaviGui.Middle(noteRect, BaviGui.LineHeight), note, BaviGui.DimMiniRightStyle);

            if (BaviGui.RowMenuButton(menu)) ShowMenu(targets, target, index);
            return changed;
        }

        string Note(TargetInfo target)
        {
            string vertices = $"{target.VertexCount:N0} vertices";
            if (!ShowShapeCount) return vertices;
            return $"{vertices} · {target.BlendShapeCount} {(target.BlendShapeCount == 1 ? "shape" : "shapes")}";
        }

        void ShowMenu(List<TargetInfo> targets, TargetInfo target, int index)
        {
            // A menu item runs after the GUI pass: repaint the window the list is in, so its counts follow at once.
            EditorWindow window = EditorWindow.focusedWindow;
            void Done() { Changed?.Invoke(); if (window != null) window.Repaint(); }
            var menu = new GenericMenu();
            // 2.0.98: a row of several selected acts on all of them.
            if (_list.AddSelectionTicks(menu, index, "Meshes", (rows, on) => { SetRows(targets, rows, on); Done(); }))
            {
                var objects = new List<UnityEngine.Object>();
                foreach (int i in _list.SelectedShown())
                    if (targets[i] != null && targets[i].Renderer != null) objects.Add(targets[i].Renderer.gameObject);
                menu.AddItem(new GUIContent($"Select the {objects.Count} in Hierarchy"), false, () => Selection.objects = objects.ToArray());
                menu.AddSeparator(string.Empty);
            }
            if (target.Renderer != null)
                menu.AddItem(new GUIContent("Select in Hierarchy"), false, () =>
                {
                    Selection.activeGameObject = target.Renderer.gameObject;
                    EditorGUIUtility.PingObject(target.Renderer.gameObject);
                });
            else menu.AddDisabledItem(new GUIContent("Select in Hierarchy"));
            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("Tick Only This"), false, () => { foreach (TargetInfo t in targets) if (t != null) t.IsEnabled = t == target; Done(); });
            menu.AddItem(new GUIContent("Tick All"), false, () => { foreach (TargetInfo t in targets) if (t != null) t.IsEnabled = true; Done(); });
            menu.AddItem(new GUIContent("Untick All"), false, () => { foreach (TargetInfo t in targets) if (t != null) t.IsEnabled = false; Done(); });
            ExtraMenu?.Invoke(menu, target);
            menu.ShowAsContext();
        }
    }
}
