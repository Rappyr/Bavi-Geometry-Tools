using UnityEditor;

namespace BaviGeometry.Common
{
    /// <summary>
    /// The bone pairing mode (<see cref="BonePairMode"/>), a preference kept in EditorPrefs per computer. Not stored in the
    /// user's project, so no migration (Docs/48). A number this version does not know reads as Strict.
    /// </summary>
    public static class BonePairSettings
    {
        public const string PrefsKey = "BMeshEditor_BonePairs";

        public static BonePairMode Mode
        {
            get
            {
                int v = EditorPrefs.GetInt(PrefsKey, (int)BonePairMode.Strict);
                return v >= 0 && v <= (int)BonePairMode.Off ? (BonePairMode)v : BonePairMode.Strict;
            }
            set
            {
                if (value == Mode) return;
                EditorPrefs.SetInt(PrefsKey, (int)value);
                Changed?.Invoke();
            }
        }

        /// <summary>Raised when the mode changes, so open sessions pair again.</summary>
        public static event System.Action Changed;
    }
}
