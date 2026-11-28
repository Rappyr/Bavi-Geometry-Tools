using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE LAST SOURCE AND TARGET ROOT A WINDOW HAD (2.1.0, eleventh round; the owner: never fill them by guessing, "there
    /// could be multiple avatars in the scene… We could on the other hand retain the last selected in memory to avoid
    /// reselection"). A window keeps its picks when it closes and finds them again when it opens, while the object is in
    /// an open scene. Kept per project on this machine (EditorPrefs, by the object's GlobalObjectId).
    /// </summary>
    public static class RememberedPicks
    {
        static string Key(string name) => "BaviPick_" + Application.dataPath.GetHashCode().ToString("X8") + "_" + name;

        /// <summary>Remembers <paramref name="picked"/> (null forgets).</summary>
        public static void Save(string name, Object picked)
        {
            string id = picked != null ? GlobalObjectId.GetGlobalObjectIdSlow(picked).ToString() : string.Empty;
            EditorPrefs.SetString(Key(name), id);
        }

        /// <summary>The object remembered under <paramref name="name"/>, when it is loaded now; else null.</summary>
        public static T Load<T>(string name) where T : Object
        {
            string id = EditorPrefs.GetString(Key(name), string.Empty);
            if (string.IsNullOrEmpty(id) || !GlobalObjectId.TryParse(id, out GlobalObjectId parsed)) return null;
            return GlobalObjectId.GlobalObjectIdentifierToObjectSlow(parsed) as T;
        }
    }
}
