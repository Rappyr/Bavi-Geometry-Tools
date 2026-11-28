using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.Overlays;
using UnityEngine;
using UnityEngine.UIElements;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// OUR SCENE VIEW OVERLAYS STAY WHERE THE USER PUTS THEM (the owner's reports of 2026-10-14 and
    /// 2026-10-15: the toolbars came back at the top left after a restart, the panels did not keep
    /// their places, "if everything we make is always loose and resets it will get annoying quickly").
    ///
    /// | Part | What | Why |
    /// |---|---|---|
    /// | <see cref="SetDisplayed"/> | Shows or hides an overlay with Unity's anchor locked, and clears its "contents rebuilt" mark after | Unity 2022.3 keeps a floating overlay as a corner of the Scene view and an offset from it, squeezes it inside a view too small for that place and keeps the squeeze apart. But showing an overlay rebuilds its contents, and a rebuild takes wherever the overlay is as its new place for good (Overlay.RebuildContent, UpdateSize; and again on the next layout, OnGeometryChanged with m_ContentsChanged). Ours are shown and hidden all the time. Seen in a batch editor (CHANGELOG 2.0.62) |
    /// | Watching (in <see cref="SetDisplayed"/>, every editor tick) | While one of ours is shown, where it is (docked in which container and where, or floating from which corner and how far, collapsed, its layout) is compared with where it was. A new place that follows a press on that overlay (a drag starts with one, on its handle; so does its context menu) and has held still for half a second is the user's: it is written to UserSettings/BaviGeometry/OverlayPlaces.json in the project | Unity saves overlay places only with the window layout, when it quits cleanly, and loses or moves them on the way (a layout reset, a restart after a crash, the rebuild above). A squeeze into a small view is not a new place (the corner and offset it is kept from do not change) |
    /// | Drawing it there | While shown, a floating overlay is drawn where its place says (<see cref="Redraw"/>) | Unity draws a floating overlay by moving it to its place when the place is set, or when the Scene view changes size. One shown after a restart or a script reload while edit mode was off is drawn at the top left corner (it had never been moved there), though its place is right: what the owner saw after every restart (2026-10-15), and what the tests, comparing places, could not see. Unity itself moves it on the first layout after showing (the "contents rebuilt" mark), which the lock above skips |
    /// | First places (<see cref="Preset"/>) | An overlay with no place written yet (a new user, or after View ▸ Reset Panel Positions) is put where it belongs among Unity's own: the toolbar right of Unity's Tools, just under the top bar, the view toggles beside it when both fit before the view gizmo, else under it; Adjust Last Operation docked at the bottom of the left column, above the status bar, as Blender's (2.0.66); Position under the view gizmo. Worked out from where Unity's own are in that Scene view, then written as the place, marked as a first place: a change of toolbar style lays such places out again | Docked in Unity's top bar (Unity's default), our two toolbars pushed Unity's View Options off a 1078 px view; and the owner wanted nothing on or over Unity's own panels or our bottom pills (2026-10-15) |
    /// | Clear of the status bar (<see cref="KeepClearOfStatusBar"/>) | One of ours docked at the bottom of a column stands far enough above the bottom for the status bar (left) or the mask field and Help (right) | A docked overlay at a column's bottom sits on the view's bottom edge, where our status bar is drawn |
    /// | Putting it back | When an overlay is shown and its place differs from the one written, it is put there first. A move while shown that no press on it explains is put back as soon as it holds still, and logged (UserSettings/BaviGeometry/OverlayPlaces.log, with the Unity call that moved it) | Until 2.0.64 any move was taken for the user's: in the owner's editor something moved the toolbars to the top left a few seconds after they appeared, the watch wrote that, and every start then put them back there (2026-10-15). The log names what does it |
    ///
    /// Reflection into Unity's internals (Overlay, OverlayCanvas, OverlayContainer of 2022.3); if a
    /// later Unity renames them, our overlays behave as Unity's own (OverlayPlacementTests name
    /// them). The file is per project and per user (UserSettings is not shared), so the batch
    /// editors and the tests, in other projects, never touch it.
    /// </summary>
    internal static class OverlayPlacement
    {
        const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        internal const string FileName = "UserSettings/BaviGeometry/OverlayPlaces.json";
        internal const string LogName = "UserSettings/BaviGeometry/OverlayPlaces.log";

        static readonly FieldInfo LockAnchor = BoolField("m_LockAnchor");
        static readonly FieldInfo ContentsChanged = BoolField("m_ContentsChanged");
        static readonly FieldInfo CollapsedWanted = BoolField("m_Collapsed");   // what was asked, not how it is drawn (a hidden overlay draws nothing)
        static readonly FieldInfo SnapOffset = typeof(Overlay).GetField("m_FloatingSnapOffset", Instance);
        static readonly FieldInfo SnapOffsetDelta = typeof(Overlay).GetField("m_SnapOffsetDelta", Instance);
        static readonly PropertyInfo SnapCorner = typeof(Overlay).GetProperty("floatingSnapCorner", Instance);
        static readonly PropertyInfo Root = typeof(Overlay).GetProperty("rootVisualElement", Instance);
        static readonly MethodInfo SetLayout = typeof(Overlay).GetProperty("layout", Instance)?.GetSetMethod(true);
        static readonly PropertyInfo ContainerOf = typeof(Overlay).GetProperty("container", Instance);
        static readonly PropertyInfo CanvasOf = typeof(Overlay).GetProperty("canvas", Instance);
        static readonly MethodInfo UpdateAbsolutePosition = typeof(Overlay).GetMethod("UpdateAbsolutePosition", Instance, null, Type.EmptyTypes, null);
        static readonly Type ContainerType = typeof(Overlay).Assembly.GetType("UnityEditor.Overlays.OverlayContainer");
        static readonly Type SectionType = typeof(Overlay).Assembly.GetType("UnityEditor.Overlays.OverlayContainerSection");
        static readonly MethodInfo DockAt = SectionType == null ? null
            : typeof(Overlay).GetMethod("DockAt", Instance, null, new[] { ContainerType, SectionType, typeof(int) }, null);
        static readonly MethodInfo GetOverlayIndex = ContainerType?.GetMethod("GetOverlayIndex", Instance);
        static readonly MethodInfo GetSectionCount = ContainerType?.GetMethod("GetSectionCount", Instance);

        /// <summary>Everything the record needs from Unity is there (the test checks it).</summary>
        internal static bool Supported =>
            LockAnchor != null && ContentsChanged != null && CollapsedWanted != null && SnapOffset != null && SnapOffsetDelta != null
            && SnapCorner != null && SnapCorner.GetSetMethod(true) != null && Root != null && SetLayout != null && ContainerOf != null
            && CanvasOf != null && UpdateAbsolutePosition != null && DockAt != null && GetOverlayIndex != null && GetSectionCount != null;

        static FieldInfo BoolField(string name)
        {
            FieldInfo field = typeof(Overlay).GetField(name, Instance);
            return field != null && field.FieldType == typeof(bool) ? field : null;
        }

        // ── Where an overlay is ──

        [Serializable]
        internal sealed class Place
        {
            public string id;
            public bool floating;
            public string container;   // docked: the container's name (overlay-toolbar__top, overlay-container--left…)
            public int section;        // docked: before (0) or after (1) the container's spacer
            public int index;          // docked: the place in that section
            public int corner;         // floating: the Scene view's corner it is kept from
            public Vector2 offset;     // floating: how far from that corner
            public bool collapsed;
            public int layout;
            public bool preset;        // a first place, not the user's: laid out again when the toolbar style changes

            internal bool SameAs(Place other)
            {
                if (other == null || floating != other.floating || collapsed != other.collapsed || layout != other.layout) return false;
                return floating
                    ? corner == other.corner && (offset - other.offset).sqrMagnitude < 0.25f
                    : container == other.container && section == other.section && index == other.index;
            }
        }

        [Serializable]
        sealed class Places { public List<Place> items = new List<Place>(); }

        const double SettleSeconds = 0.5;   // a drag moves it every frame: write once it has held still

        static Dictionary<string, Place> _places;

        /// <summary>
        /// What is watched of one overlay: whether it has been put back since it was made, where it was
        /// last seen, and when it last moved. Each overlay holds its own (an instance field), so nothing
        /// static keeps an overlay, and through it the Scene view, alive.
        /// </summary>
        internal sealed class Watcher
        {
            internal bool Checked;
            internal bool Hooked;
            internal Place Known;
            internal double StillSince = -1;   // when Known last held still (or was taken as the start)
            internal double MovedAt = -1;      // the last tick it was seen moving; -1 while still
            internal double PressedAt = -1;    // the last press on the overlay
            internal bool ByUser;              // the current move began after a press on it
            internal bool PuttingBack;         // our own moves raise Unity's events too
            internal string LastChange;        // the Unity call that last moved it
            internal double ShownAt = -1;      // when we last showed it: it is drawn where it belongs over the next moments
        }

        const double RedrawSeconds = 2.0;

        static string LogPath => Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", LogName);

        static void Log(string line)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath));
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 256 * 1024) File.Delete(LogPath);
                File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + line + Environment.NewLine);
            }
            catch (Exception) { }
        }

        static string Describe(Place p) => p == null ? "nowhere"
            : p.floating ? $"floating, kept from corner {p.corner} at {p.offset}{(p.collapsed ? ", collapsed" : "")}"
            : $"docked in {p.container} ({(p.section == 0 ? "before" : "after")} the spacer, #{p.index}){(p.collapsed ? ", collapsed" : "")}";

        static string Caller()
        {
            var frames = new System.Diagnostics.StackTrace(2, false).GetFrames();
            if (frames == null) return "";
            var names = new List<string>();
            foreach (var f in frames)
            {
                MethodBase m = f.GetMethod();
                if (m == null) continue;
                names.Add(m.DeclaringType?.Name + "." + m.Name);
                if (names.Count == 12) break;
            }
            return string.Join(" < ", names);
        }

        /// <summary>Once per overlay: note presses on it (the user's moves start with one) and what moves it.</summary>
        static void Hook(Overlay overlay, Watcher watcher)
        {
            if (watcher.Hooked || !(Root.GetValue(overlay) is VisualElement root)) return;
            watcher.Hooked = true;
            root.RegisterCallback<PointerDownEvent>(_ => watcher.PressedAt = EditorApplication.timeSinceStartup, TrickleDown.TrickleDown);
            root.RegisterCallback<MouseDownEvent>(_ => watcher.PressedAt = EditorApplication.timeSinceStartup, TrickleDown.TrickleDown);
            overlay.floatingPositionChanged += _ => { if (!watcher.PuttingBack) watcher.LastChange = Caller(); };
            overlay.floatingChanged += _ => { if (!watcher.PuttingBack) watcher.LastChange = Caller(); };
        }

        static string FilePath => Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", FileName);

        static Dictionary<string, Place> Stored()
        {
            if (_places != null) return _places;
            _places = new Dictionary<string, Place>();
            try
            {
                if (File.Exists(FilePath))
                    foreach (Place p in JsonUtility.FromJson<Places>(File.ReadAllText(FilePath))?.items ?? new List<Place>())
                        if (p != null && !string.IsNullOrEmpty(p.id)) _places[p.id] = p;
            }
            catch (Exception e) { Debug.LogWarning("[Mesh Editor] Could not read " + FileName + ": " + e.Message); }
            return _places;
        }

        static void Write()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                var all = new Places();
                all.items.AddRange(Stored().Values);
                File.WriteAllText(FilePath, JsonUtility.ToJson(all, true));
            }
            catch (Exception e) { Debug.LogWarning("[Mesh Editor] Could not write " + FileName + ": " + e.Message); }
        }

        /// <summary>Where <paramref name="overlay"/> is now, or null when it is in no container yet.</summary>
        internal static Place Read(Overlay overlay)
        {
            if (!Supported) return null;
            var container = ContainerOf.GetValue(overlay) as VisualElement;
            if (container == null) return null;
            var place = new Place
            {
                id = overlay.id,
                floating = overlay.floating,
                container = container.name,
                corner = Convert.ToInt32(SnapCorner.GetValue(overlay)),
                offset = (Vector2)SnapOffset.GetValue(overlay),
                collapsed = (bool)CollapsedWanted.GetValue(overlay),
                layout = (int)overlay.layout,
            };
            object[] args = { overlay, null, 0 };
            if ((bool)GetOverlayIndex.Invoke(container, args))
            {
                place.section = Convert.ToInt32(args[1]);
                place.index = (int)args[2];
            }
            return place;
        }

        /// <summary>The place written for <paramref name="id"/>, or null.</summary>
        internal static Place Remembered(string id) => Stored().TryGetValue(id, out Place p) ? p : null;

        /// <summary>Write where <paramref name="overlay"/> is now as its place.</summary>
        internal static void Remember(Overlay overlay)
        {
            Place place = Read(overlay);
            if (place == null) return;
            Stored()[overlay.id] = place;
            Write();
        }

        /// <summary>Forget every written place (tests).</summary>
        internal static void ForgetAll(bool deleteFile)
        {
            _places = new Dictionary<string, Place>();
            if (deleteFile && File.Exists(FilePath)) File.Delete(FilePath);
        }

        // ── Watching the user move one ──

        /// <summary>
        /// Draw a floating overlay where its place says, if it is drawn elsewhere. Unity draws it there
        /// only when the place is set or the view changes size; after a restart or a script reload with
        /// the overlay hidden, it is drawn at the top left until then.
        /// </summary>
        internal static void Redraw(Overlay overlay)
        {
            if (!Supported || !overlay.floating || !overlay.displayed || !(Root.GetValue(overlay) is VisualElement root)) return;
            if (root.resolvedStyle.position != Position.Absolute) return;   // the style is not resolved yet: the next tick
            // Never while the mouse holds it: Unity's drag moves the drawing ahead of the place.
            if (root.panel?.GetCapturingElement(PointerId.mousePointerId) is VisualElement held && root.Contains(held)) return;
            Vector2 at = overlay.floatingPosition;
            if (float.IsNaN(at.x) || float.IsNaN(at.y)) return;
            if (((Vector2)root.transform.position - at).sqrMagnitude > 0.25f) UpdateAbsolutePosition.Invoke(overlay, null);
        }

        /// <summary>
        /// While shown, every tick. A move that began after a press on the overlay is the user's: once
        /// it holds still it is written. Any other move is put back where the user left it, and logged.
        /// </summary>
        static void Watch(Overlay overlay, Watcher watcher)
        {
            if (watcher.ShownAt >= 0 && EditorApplication.timeSinceStartup - watcher.ShownAt < RedrawSeconds) Redraw(overlay);
            Place now = Read(overlay);
            if (now == null) return;
            double time = EditorApplication.timeSinceStartup;
            if (watcher.Known == null) { watcher.Known = now; watcher.StillSince = time; return; }
            if (!now.SameAs(watcher.Known))
            {
                if (watcher.MovedAt < 0)   // a move begins: is it the user's?
                    watcher.ByUser = watcher.PressedAt >= watcher.StillSince - 0.05 && time - watcher.PressedAt < 30.0;
                watcher.Known = now;
                watcher.MovedAt = time;
                return;
            }
            if (watcher.MovedAt < 0 || time - watcher.MovedAt < SettleSeconds) return;
            watcher.MovedAt = -1;
            watcher.StillSince = time;
            Place written = Remembered(overlay.id);
            if (watcher.ByUser)
            {
                if (now.floating && Reanchor(overlay, watcher)) { now = Read(overlay); watcher.Known = now; }
                if (written != null && written.SameAs(now)) return;
                Stored()[overlay.id] = now;
                Write();
                Log($"{overlay.id}: moved by the user to {Describe(now)}");
                return;
            }
            if (written != null && written.SameAs(now)) return;   // where it belongs (a reset put it there)
            if (written == null)
            {
                Log($"{overlay.id}: moved without a press to {Describe(now)} (nothing written to put back); by {watcher.LastChange}");
                return;
            }
            Log($"{overlay.id}: moved without a press to {Describe(now)}; put back to {Describe(written)}; by {watcher.LastChange}");
            Restore(overlay, watcher);
        }

        /// <summary>
        /// Keep a floating overlay from the corner of the quarter of the Scene view its middle is in, at
        /// the same place. Unity picks the corner by comparing the overlay's corners with the view's, so
        /// a toolbar dropped near the top was kept from the bottom right (seen 2026-10-15: 855 px from
        /// the right, 827 px from the bottom); in a smaller view, as at a start, it was pushed to the top
        /// left. Kept from the nearest corner, it stays as far from the edges it is near as it was put.
        /// </summary>
        static bool Reanchor(Overlay overlay, Watcher watcher)
        {
            object canvas = CanvasOf.GetValue(overlay);
            var area = canvas?.GetType().GetProperty("floatingContainer", Instance)?.GetValue(canvas) as VisualElement;
            if (area == null || !(Root.GetValue(overlay) is VisualElement root)) return false;
            Vector2 view = area.localBound.size, size = root.localBound.size, at = overlay.floatingPosition;
            if (!(view.x > 0f) || !(view.y > 0f) || float.IsNaN(size.x) || float.IsNaN(at.x)) return false;
            (int corner, Vector2 offset) = NearestCorner(at, size, view);
            if (Convert.ToInt32(SnapCorner.GetValue(overlay)) == corner && ((Vector2)SnapOffset.GetValue(overlay) - offset).sqrMagnitude < 0.25f) return false;
            watcher.PuttingBack = true;
            try
            {
                SnapCorner.GetSetMethod(true).Invoke(overlay, new[] { Enum.ToObject(SnapCorner.PropertyType, corner) });
                SnapOffset.SetValue(overlay, offset);
                SnapOffsetDelta.SetValue(overlay, Vector2.zero);
            }
            finally { watcher.PuttingBack = false; }
            return true;
        }

        /// <summary>
        /// The corner of the quarter of a <paramref name="view"/> the middle of an overlay at
        /// <paramref name="at"/> of <paramref name="size"/> is in (Unity's SnapCorner: 0 top left, 1 top
        /// right, 2 bottom left, 3 bottom right), and the offset Unity keeps from it: the overlay's top
        /// left minus the corner.
        /// </summary>
        internal static (int corner, Vector2 offset) NearestCorner(Vector2 at, Vector2 size, Vector2 view)
        {
            Vector2 middle = at + size * 0.5f;
            bool left = middle.x < view.x * 0.5f, top = middle.y < view.y * 0.5f;
            int corner = top ? (left ? 0 : 1) : (left ? 2 : 3);
            return (corner, new Vector2(left ? at.x : at.x - view.x, top ? at.y : at.y - view.y));
        }

        /// <summary>Put a shown overlay back, with the anchor locked so the move itself does not re-anchor it.</summary>
        static void Restore(Overlay overlay, Watcher watcher)
        {
            watcher.PuttingBack = true;
            LockAnchor?.SetValue(overlay, true);
            try { PutBack(overlay); }
            finally
            {
                LockAnchor?.SetValue(overlay, false);
                watcher.PuttingBack = false;
            }
            ContentsChanged?.SetValue(overlay, false);
            watcher.Known = null;
            watcher.MovedAt = -1;
        }

        // ── Showing and hiding ──

        /// <summary>
        /// Show or hide <paramref name="overlay"/>, every editor tick from its poll. Shown, it is first
        /// put where the user last left it (if it is somewhere else), and then watched with
        /// <paramref name="watcher"/> (the overlay's own); either way Unity's anchor is locked, so its
        /// place is kept.
        /// </summary>
        internal static void SetDisplayed(Overlay overlay, bool show, Watcher watcher)
        {
            bool showing = show && (!overlay.displayed || !watcher.Checked);
            if (Supported) Hook(overlay, watcher);
            if (overlay.displayed == show && !showing)
            {
                if (show && Supported) { Watch(overlay, watcher); KeepClearOfStatusBar(overlay); }
                return;
            }
            watcher.PuttingBack = true;
            LockAnchor?.SetValue(overlay, true);
            try
            {
                if (showing && ContainerOf?.GetValue(overlay) != null)
                {
                    PutBack(overlay);
                    watcher.Checked = true;
                    watcher.Known = null;   // where it is now (put back or not) is the start, not a move
                    watcher.MovedAt = -1;
                }
                overlay.displayed = show;
            }
            finally
            {
                LockAnchor?.SetValue(overlay, false);
                watcher.PuttingBack = false;
            }
            ContentsChanged?.SetValue(overlay, false);
            // Drawn where it belongs as soon as its style is resolved (the next layout), not at the top left.
            if (show && Supported)
            {
                watcher.ShownAt = EditorApplication.timeSinceStartup;
                if (overlay.floating && Root.GetValue(overlay) is VisualElement shown) shown.schedule.Execute(() => Redraw(overlay));
            }
        }

        /// <summary>
        /// Put <paramref name="overlay"/> where it was written to be, if it is elsewhere; with nothing
        /// written yet, at its first place (<see cref="Preset"/>), which is then written.
        /// </summary>
        static void PutBack(Overlay overlay)
        {
            Place want = Remembered(overlay.id);
            if (want == null)
            {
                want = Preset(overlay);
                if (want == null) return;
                Apply(overlay, want);
                Place placed = Read(overlay) ?? want;
                placed.preset = true;
                Stored()[overlay.id] = placed;
                Write();
                Log($"{overlay.id}: first place, {Describe(placed)}");
                return;
            }
            Apply(overlay, want);
        }

        /// <summary>Put <paramref name="overlay"/> at <paramref name="want"/>, if it is elsewhere.</summary>
        static void Apply(Overlay overlay, Place want)
        {
            Place now = Read(overlay);
            if (want == null || now == null || want.SameAs(now)) return;
            try
            {
                if (want.floating)
                {
                    if (!overlay.floating) overlay.Undock();
                    SnapCorner.GetSetMethod(true).Invoke(overlay, new[] { Enum.ToObject(SnapCorner.PropertyType, want.corner) });
                    SnapOffset.SetValue(overlay, want.offset);
                    SnapOffsetDelta.SetValue(overlay, Vector2.zero);
                }
                else
                {
                    VisualElement container = FindContainer(overlay, want.container);
                    if (container == null) return;
                    object section = Enum.ToObject(SectionType, want.section);
                    int count = (int)GetSectionCount.Invoke(container, new[] { section });
                    DockAt.Invoke(overlay, new object[] { container, section, Mathf.Clamp(want.index, 0, count) });
                }
                if (overlay.layout != (Layout)want.layout) SetLayout.Invoke(overlay, new object[] { (Layout)want.layout });
                if ((bool)CollapsedWanted.GetValue(overlay) != want.collapsed) overlay.collapsed = want.collapsed;
                if (want.floating && Root.GetValue(overlay) is VisualElement root)
                    root.schedule.Execute(() => Redraw(overlay));
            }
            catch (Exception e) { Debug.LogWarning($"[Mesh Editor] Could not put the '{overlay.displayName}' overlay back where it was: {e.Message}"); }
        }

        // ── First places (the owner, 2026-10-15) ──

        internal const string ToolbarId = "bmesh-editor-toolbar", ViewTogglesId = "bmesh-editor-view",
            AdjustId = "bmesh-adjust-last", PositionId = "bmesh-info";
        internal const string TopBar = "overlay-toolbar__top", LeftColumn = "overlay-container--left", RightColumn = "overlay-container--right";
        const float Margin = 5f;          // from Unity's own panels
        const float ToolbarHeight = 30f;  // a floating toolbar of ours, measured
        const float RowGap = 4f;
        const float TopBarHeight = 26f, ToolsWidth = 42f;   // Unity 2022.3's, measured: when they cannot be read yet

        /// <summary>
        /// Where <paramref name="overlay"/> goes before the user moves it, among Unity's own panels in
        /// its Scene view: the toolbar floating right of Unity's Tools and just under the top bar, the
        /// view toggles one row below; Adjust Last Operation docked in the left column under the Tools,
        /// Position in the right column under the view gizmo. Null for an overlay that is not ours.
        /// </summary>
        internal static Place Preset(Overlay overlay)
        {
            switch (overlay.id)
            {
                case AdjustId: return DockedLast(overlay, LeftColumn, 1);   // the bottom section, above the status bar
                case PositionId: return DockedLast(overlay, RightColumn, 0);
                case ToolbarId:
                case ViewTogglesId:
                    Vector2 row = ToolbarRow(overlay);
                    if (overlay.id == ViewTogglesId)
                    {
                        // Beside the toolbar when both fit before what Unity docks at the top of the right column (its view gizmo).
                        float beside = row.x + ToolbarWidth(overlay, ToolbarId) + RowGap * 2f;
                        if (beside + ToolbarWidth(overlay, ViewTogglesId) + Margin <= RightLimit(overlay)) row.x = beside;
                        else row.y += ToolbarHeight + RowGap;
                    }
                    return new Place { id = overlay.id, floating = true, container = "Floating", corner = 0, offset = row, layout = (int)Layout.HorizontalToolbar };
            }
            return null;
        }

        /// <summary>The first toolbar's top left: right of what Unity docks at the top of the left column (its Tools), under the top bar.</summary>
        internal static Vector2 ToolbarRow(Overlay overlay)
        {
            float top = TopBarHeight, left = ToolsWidth;
            try
            {
                object canvas = CanvasOf.GetValue(overlay);
                var canvasRoot = canvas?.GetType().GetProperty("rootVisualElement", Instance)?.GetValue(canvas) as VisualElement;
                VisualElement bar = FindContainer(overlay, TopBar), column = FindContainer(overlay, LeftColumn);
                if (canvasRoot != null && bar != null && column != null)
                {
                    Rect origin = canvasRoot.worldBound, barRect = bar.worldBound;
                    if (!float.IsNaN(barRect.yMax) && barRect.height > 0f) top = barRect.yMax - origin.y;
                    left = 0f;
                    var overlays = canvas.GetType().GetProperty("overlays", Instance)?.GetValue(canvas) as System.Collections.IEnumerable;
                    if (overlays != null)
                        foreach (Overlay o in overlays)
                        {
                            if (o == overlay || !o.displayed || ContainerOf.GetValue(o) != column || !(Root.GetValue(o) is VisualElement r)) continue;
                            Rect w = r.worldBound;
                            // Unity's own at the top of the column (the Tools), not a panel of ours lower down.
                            if (float.IsNaN(w.x) || w.yMin - origin.y > top + ToolbarHeight * 2f) continue;
                            left = Mathf.Max(left, w.xMax - origin.x);
                        }
                }
            }
            catch (Exception) { }
            return new Vector2(left + Margin, top + Margin);
        }

        static Place DockedLast(Overlay overlay, string containerName, int section)
        {
            VisualElement container = FindContainer(overlay, containerName);
            int index = 0;
            if (container != null && GetSectionCount != null)
                index = (int)GetSectionCount.Invoke(container, new[] { Enum.ToObject(SectionType, section) });
            return new Place { id = overlay.id, floating = false, container = containerName, section = section, index = index, layout = (int)overlay.layout };
        }

        /// <summary>A toolbar of ours as wide as it is drawn, or as measured for the toolbar style when it is not drawn yet.</summary>
        static float ToolbarWidth(Overlay any, string id)
        {
            Overlay toolbar = FindOverlay(any, id);
            if (toolbar != null && toolbar.displayed && Root.GetValue(toolbar) is VisualElement r && r.worldBound.width > 50f) return r.worldBound.width;
            bool view = id == ViewTogglesId;
            switch (UI.ToolbarStyle.Current)
            {
                case UI.ToolbarStyle.Kind.Icons: return view ? 180f : 426f;
                case UI.ToolbarStyle.Kind.Short: return view ? 362f : 535f;
                default: return view ? 494f : 701f;
            }
        }

        /// <summary>The left edge of what Unity docks at the top of the right column (its view gizmo), from the canvas's left.</summary>
        static float RightLimit(Overlay overlay)
        {
            try
            {
                object canvas = CanvasOf.GetValue(overlay);
                var canvasRoot = canvas?.GetType().GetProperty("rootVisualElement", Instance)?.GetValue(canvas) as VisualElement;
                VisualElement column = FindContainer(overlay, RightColumn);
                if (canvasRoot == null || column == null) return float.MaxValue;
                Rect origin = canvasRoot.worldBound;
                float limit = origin.width;
                var overlays = canvas.GetType().GetProperty("overlays", Instance)?.GetValue(canvas) as System.Collections.IEnumerable;
                if (overlays != null)
                    foreach (Overlay o in overlays)
                    {
                        if (o == overlay || !o.displayed || ContainerOf.GetValue(o) != column || !(Root.GetValue(o) is VisualElement r)) continue;
                        Rect w = r.worldBound;
                        if (float.IsNaN(w.x) || w.yMin - origin.y > TopBarHeight + ToolbarHeight * 2f) continue;
                        limit = Mathf.Min(limit, w.xMin - origin.x);
                    }
                return float.IsNaN(limit) ? float.MaxValue : limit;
            }
            catch (Exception) { return float.MaxValue; }
        }

        static Overlay FindOverlay(Overlay any, string id)
        {
            object canvas = CanvasOf.GetValue(any);
            var overlays = canvas?.GetType().GetProperty("overlays", Instance)?.GetValue(canvas) as System.Collections.IEnumerable;
            if (overlays != null)
                foreach (Overlay o in overlays)
                    if (o.id == id) return o;
            return null;
        }

        // ── Clear of the status bar ──

        const float LeftClearance = 32f;    // the status bar, 24 px, and a gap
        const float RightClearance = 58f;   // the status bar and the mask field and Help above it

        /// <summary>
        /// One of ours docked at the bottom of a column (after its spacer) stands clear of our status bar
        /// (left) and of the mask field and Help (right); anywhere else it has no such margin.
        /// </summary>
        internal static void KeepClearOfStatusBar(Overlay overlay)
        {
            if (!Supported || !(Root.GetValue(overlay) is VisualElement root)) return;
            Place now = Read(overlay);
            float clearance = now == null || now.floating || now.section != 1 ? 0f
                : now.container == LeftColumn ? LeftClearance
                : now.container == RightColumn ? RightClearance : 0f;
            StyleLength want = clearance > 0f ? new StyleLength(clearance) : new StyleLength(StyleKeyword.Null);
            if (root.style.marginBottom != want) root.style.marginBottom = want;
        }

        /// <summary>
        /// After a change of toolbar style: the places still at their first places (never moved by the user)
        /// are laid out again for the new widths.
        /// </summary>
        internal static void LayOutFirstPlacesAgain()
        {
            var keep = new Dictionary<string, Place>();
            foreach (var pair in Stored()) if (!pair.Value.preset) keep[pair.Key] = pair.Value;
            if (keep.Count == Stored().Count) return;
            _places = keep;
            Write();
            foreach (UnityEditor.SceneView view in UnityEditor.SceneView.sceneViews)
            {
                object canvas = typeof(EditorWindow).GetProperty("overlayCanvas", Instance)?.GetValue(view);
                var overlays = canvas?.GetType().GetProperty("overlays", Instance)?.GetValue(canvas) as System.Collections.IEnumerable;
                if (overlays == null) continue;
                foreach (Overlay o in overlays)
                {
                    if (Preset(o) == null || !o.displayed || Remembered(o.id) != null) continue;
                    // Laid out on the next tick, once the toolbars are drawn at their new widths.
                    EditorApplication.delayCall += () =>
                    {
                        if (o == null || !o.displayed || Remembered(o.id) != null) return;
                        LockAnchor?.SetValue(o, true);
                        try { PutBack(o); }
                        finally { LockAnchor?.SetValue(o, false); }
                        ContentsChanged?.SetValue(o, false);
                        if (o.floating && Root.GetValue(o) is VisualElement r) r.schedule.Execute(() => Redraw(o));
                    };
                }
            }
        }

        /// <summary>
        /// View ▸ Reset Panel Positions: forget every place the user gave our overlays and put them at
        /// their first places again (those shown now at once, the others when they are next shown).
        /// </summary>
        internal static void ResetAll()
        {
            ForgetAll(true);
            Log("reset: every place forgotten, the default positions again");
            foreach (UnityEditor.SceneView view in UnityEditor.SceneView.sceneViews)
            {
                object canvas = typeof(EditorWindow).GetProperty("overlayCanvas", Instance)?.GetValue(view);
                var overlays = canvas?.GetType().GetProperty("overlays", Instance)?.GetValue(canvas) as System.Collections.IEnumerable;
                if (overlays == null) continue;
                foreach (Overlay o in overlays)
                {
                    if (Preset(o) == null || !o.displayed) continue;
                    LockAnchor?.SetValue(o, true);
                    try { PutBack(o); }
                    finally { LockAnchor?.SetValue(o, false); }
                    ContentsChanged?.SetValue(o, false);
                    if (o.floating && Root.GetValue(o) is VisualElement root) root.schedule.Execute(() => Redraw(o));
                }
            }
        }

        static VisualElement FindContainer(Overlay overlay, string name)
        {
            object canvas = CanvasOf.GetValue(overlay);
            if (canvas == null) return null;
            var containers = canvas.GetType().GetProperty("containers", Instance)?.GetValue(canvas) as System.Collections.IEnumerable;
            if (containers == null) return null;
            foreach (object c in containers)
                if (c is VisualElement e && e.name == name) return e;
            return null;
        }
    }
}
