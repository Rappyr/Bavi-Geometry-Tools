using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.SimpleTransfer.UI
{
    /// <summary>
    /// What only this window draws: the viewer's background and its colour key (swatches and their labels). Everything else is the shared look of
    /// Docs/37 (<see cref="BaviGui"/>, <see cref="SettingRows"/>, <see cref="FixedList"/>); until 2.0.96 this class
    /// held a private copy of the older cards, which no longer matched the other transfer windows.
    /// </summary>
    internal static class SimpleTransferStyle
    {
        static bool Pro => EditorGUIUtility.isProSkin;
        public static Color ViewerBackground => Pro ? new Color(0.16f, 0.16f, 0.16f) : new Color(0.72f, 0.72f, 0.72f);

        static GUIStyle _legend;

        /// <summary>A colour key's label: small, at normal colour (it names a colour; it is not a unit or a count).</summary>
        public static GUIStyle LegendStyle => _legend ??= new GUIStyle(EditorStyles.miniLabel)
        {
            alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip
        };

        /// <summary>
        /// How many layout groups the cards have open. A card that returns early without its End leaves this above
        /// zero and Unity then reports "Invalid GUILayout state" at a rect far away from the cause;
        /// <see cref="CheckBalanced"/> names the card instead.
        /// </summary>
        internal static int Depth;

        /// <summary>Call after drawing a card: complains once, naming it, and recovers.</summary>
        internal static void CheckBalanced(string card)
        {
            if (Depth == 0) return;
            Debug.LogError($"[Simple Transfer] The {card} card left {Depth} layout group(s) unbalanced " +
                           $"({Event.current.type}): a Begin without its End, or an End too many.");
            Depth = 0;
        }

        /// <summary>A small coloured square, as used in the colour key.</summary>
        public static void Swatch(Rect r, Color colour)
        {
            if (Event.current.type != EventType.Repaint) return;
            Rect s = BaviGui.Middle(new Rect(r.x, r.y, 10f, r.height), 10f);
            GUI.DrawTexture(s, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, colour, 0f, 2f);
        }
    }
}
