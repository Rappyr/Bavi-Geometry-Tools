using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.UI
{
    /// <summary>
    /// HOW THE SCENE TOOLBAR NAMES THINGS (2.0.66, the owner: "the overlay toolbar is lengthy... experiment with
    /// icons or more compact words"). Three forms of the same controls, chosen in View ▸ Toolbar Style; each
    /// control's full name and keys stay in its tooltip.
    ///
    /// | Style | The tool | Select mode | Pivot, orientation | Symmetry | Exit |
    /// |---|---|---|---|---|---|
    /// | Labels | "Tool: Grab" | Vertex Edge Face | "Pvt: Median", "Ori: Global" | "Sym: X" | "Exit and Save…" |
    /// | Short | "Grab" | Vert Edge Face | "Median", "Global" | "Sym X" | "Exit…" |
    /// | Icons | "Grab" | three drawn icons | Unity's own icons (Normal drawn) | a drawn icon, the axes beside it | "Exit…" |
    ///
    /// The display toggles (X-Ray, Wireframe, All Vertices, Group Weights, Position Info, Vertex Weights, Shape Heatmap) follow
    /// the same style: their names, short names, or drawn icons (2.0.67: 180 px instead of 362).
    /// </summary>
    internal static class ToolbarStyle
    {
        internal enum Kind { Labels, Short, Icons }

        const string Pref = "BMeshEditor_ToolbarStyle";

        internal static Kind Current
        {
            // Short by default (2.1.0, the owner: "more beginner friendly while being compact"; Icons from 2026-10-15).
            // A style picked in View ▸ Toolbar Style is kept.
            get => (Kind)Mathf.Clamp(EditorPrefs.GetInt(Pref, (int)Kind.Short), 0, 2);
            set => EditorPrefs.SetInt(Pref, (int)value);
        }

        internal static bool Short => Current != Kind.Labels;
        internal static bool Icons => Current == Kind.Icons;

        /// <summary>One of Unity's own editor icons (the dark skin's when it is the skin), or null.</summary>
        internal static Texture2D Builtin(string name)
        {
            Texture2D found = null;
            if (EditorGUIUtility.isProSkin) found = EditorGUIUtility.FindTexture("d_" + name);
            return found != null ? found : EditorGUIUtility.FindTexture(name);
        }
    }
}
