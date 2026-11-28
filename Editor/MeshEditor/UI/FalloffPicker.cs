using System;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.UI
{
    /// <summary>
    /// THE FALLOFF PICKER (the owner's requests of 2026-10-13; ROADMAP N3): the toolbar's falloff button,
    /// one of the knobs every tool shares, opens it. The eight curves as pictures with their names, in
    /// Blender's order, the current one highlighted; one click picks a curve and closes. The curve serves
    /// every brush and proportional editing. Connected Only, the other shared knob, is its own toolbar
    /// button since 2.0.37.
    ///
    /// | Part | What |
    /// |---|---|
    /// | Title | "Falloff", and under it "Every brush and proportional editing" |
    /// | Tiles | Four by two: the curve (<see cref="FalloffCurveTexture"/>), its name under it; hover for what it does |
    /// | Caption | "Influence from the centre (left) to the edge (right)", so the pictures read one way |
    /// | Soft Ends | A toggle under the tiles (2.0.89): every curve starts and ends flat for the tools that move vertices (<see cref="Falloff.Soft"/>); the tiles show it while such a tool is in hand |
    /// | Keys | Esc closes; Shift+O still cycles the curve in the Scene view. Plain keys stay the panel's, so none reaches Unity's own shortcuts |
    /// </summary>
    internal sealed class FalloffPicker : PopupWindowContent
    {
        const float Pad = 8f, TileWidth = 86f, TileHeight = 58f, CurveWidth = 60f, CurveHeight = 32f, Gap = 4f, Line = 16f;
        internal const int Columns = 4;

        static readonly FalloffType[] Order = (FalloffType[])Enum.GetValues(typeof(FalloffType));

        readonly MeshEditorSession _session;
        int _hover = -1;

        public FalloffPicker(MeshEditorSession session) => _session = session;

        bool Live => _session != null && MeshEditorSession.Instance == _session;

        static float Width => Pad * 2f + Columns * TileWidth + (Columns - 1) * Gap;
        static int Rows => (Order.Length + Columns - 1) / Columns;

        public override Vector2 GetWindowSize() =>
            new Vector2(Width, Pad + 18f + Line + 4f + Rows * TileHeight + (Rows - 1) * Gap + 4f + Line + 6f + Line + Line + Pad);

        /// <summary>
        /// Whether the curves are drawn with Soft Ends: it is on and the tool in hand moves vertices
        /// (the weight brushes keep the exact curves).
        /// </summary>
        internal static bool ShowsSoft(MeshEditorSession session) =>
            session != null && session.Proportional.SoftEnds && !MeshEditorSceneViewHandler.IsWeightPaintTool(session.ActiveTool);

        static readonly GUIContent _softContent = new GUIContent("Soft Ends",
            "Flattens each falloff curve at both the center and edge to prevent poke-through " +
            "and rim stretching. Applies to Grab, Elastic Grab, Shape Smooth, Undo Brush, Shape " +
            "Erase, and proportional transforms. Weight painting and Smooth are unchanged.");

        public override void OnOpen()
        {
            if (editorWindow != null) editorWindow.wantsMouseMove = true;
        }

        /// <summary>The tile a curve takes, in the picker's order (tests read it).</summary>
        internal static int IndexOf(FalloffType type) => Array.IndexOf(Order, type);

        /// <summary>Pick <paramref name="type"/> for proportional editing and every brush, and close (a click; tests).</summary>
        internal void Choose(FalloffType type)
        {
            if (!Live) return;
            _session.SetFalloff(type);
            editorWindow?.Close();
        }

        // ── Styles ──

        static GUIStyle _name, _sub, _caption;
        static Color Grey => EditorGUIUtility.isProSkin ? new Color(0.62f, 0.62f, 0.62f) : new Color(0.38f, 0.38f, 0.38f);
        static GUIStyle NameStyle => _name ??= new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.UpperCenter, clipping = TextClipping.Clip };
        static GUIStyle SubStyle => _sub ??= new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = Grey } };
        static GUIStyle CaptionStyle => _caption ??= new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter, normal = { textColor = Grey } };
        static Color SelectedColor => EditorGUIUtility.isProSkin ? new Color(0.17f, 0.36f, 0.53f, 0.9f) : new Color(0.62f, 0.75f, 0.9f, 0.9f);
        static Color HoverColor => EditorGUIUtility.isProSkin ? new Color(1f, 1f, 1f, 0.07f) : new Color(0f, 0f, 0f, 0.06f);
        static Color TileColor => EditorGUIUtility.isProSkin ? new Color(0f, 0f, 0f, 0.16f) : new Color(0f, 0f, 0f, 0.05f);

        public override void OnGUI(Rect rect)
        {
            Event e = Event.current;
            if (!Live)
            {
                GUI.Label(new Rect(Pad, Pad, rect.width - Pad * 2f, Line), "Edit mode has ended.", EditorStyles.miniLabel);
                return;
            }
            if (HandleKey(e)) return;

            float x = Pad, y = Pad, w = rect.width - Pad * 2f;
            GUI.Label(new Rect(x, y, w, 18f), "Falloff", EditorStyles.boldLabel);
            y += 18f;
            GUI.Label(new Rect(x, y, w, Line), "Every brush and proportional editing", SubStyle);
            y += Line + 4f;

            FalloffType current = _session.Proportional.Falloff;
            int hover = -1;
            for (int i = 0; i < Order.Length; i++)
            {
                Rect tile = TileRect(i, x, y);
                if (tile.Contains(e.mousePosition)) hover = i;
                FalloffType type = Order[i];
                if (e.type == EventType.Repaint)
                {
                    EditorGUI.DrawRect(tile, type == current ? SelectedColor : TileColor);
                    if (i == _hover && type != current) EditorGUI.DrawRect(tile, HoverColor);
                    var curve = new Rect(tile.x + (tile.width - CurveWidth) * 0.5f, tile.y + 5f, CurveWidth, CurveHeight);
                    GUI.DrawTexture(curve, FalloffCurveTexture.Get(type, (int)CurveWidth, (int)CurveHeight, ShowsSoft(_session)), ScaleMode.StretchToFill, true);
                }
                GUI.Label(new Rect(tile.x + 2f, tile.y + 5f + CurveHeight + 3f, tile.width - 4f, Line),
                    new GUIContent(Falloff.Name(type), Falloff.Name(type) + ": " + Falloff.Description(type)), NameStyle);
                if (e.type == EventType.MouseDown && e.button == 0 && tile.Contains(e.mousePosition))
                {
                    e.Use();
                    Choose(type);
                    GUIUtility.ExitGUI();
                }
            }
            if (hover != _hover)
            {
                _hover = hover;
                editorWindow?.Repaint();
            }
            y += Rows * TileHeight + (Rows - 1) * Gap + 4f;

            GUI.Label(new Rect(x, y, w, Line), "Influence from the center (left) to the edge (right)", CaptionStyle);
            y += Line + 6f;

            bool soft = GUI.Toggle(new Rect(x, y, w, Line), _session.Proportional.SoftEnds, _softContent);
            if (soft != _session.Proportional.SoftEnds) { _session.SetSoftEnds(soft); editorWindow?.Repaint(); }
            y += Line;
            GUI.Label(new Rect(x + 16f, y, w - 16f, Line), "Tools that move vertices; painting keeps the exact curves", SubStyle);

            if (e.type == EventType.MouseMove) editorWindow?.Repaint();
        }

        static Rect TileRect(int i, float x, float y) =>
            new Rect(x + (i % Columns) * (TileWidth + Gap), y + (i / Columns) * (TileHeight + Gap), TileWidth, TileHeight);

        /// <summary>Esc closes; any other key without Ctrl, Alt or Cmd stays here and does nothing (tests call it).</summary>
        internal bool HandleKey(Event e)
        {
            if (e == null || e.type != EventType.KeyDown || e.keyCode == KeyCode.None) return false;
            if (e.keyCode == KeyCode.Escape)
            {
                e.Use();
                editorWindow?.Close();
                return true;
            }
            if (e.control || e.alt || e.command) return false;
            e.Use();
            return true;
        }
    }
}
