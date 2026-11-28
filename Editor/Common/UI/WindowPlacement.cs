using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// WHERE A SMALL WINDOW OPENS: centred on the Unity editor's main window. A utility window shown without a position opens
    /// in the screen's top-left corner (2.1.0, the owner: the Apply review "always pops up in the top left corner").
    ///
    /// | Use | Why |
    /// |---|---|
    /// | <see cref="ShowUtilityCentred"/> in place of ShowUtility | A position set only after ShowUtility keeps its size but not its place (the capture editor logged 0,0); Simple Shape Transfer's review and the Mesh Editor's save dialog set it before showing. It is set before, after, and once more on the next editor update, keeping the height the window has fitted by then |
    /// | <see cref="Resize"/> when a window fits its height to its content | It grows and shrinks about its centre, so it stays centred; a window the user moved stays where they put it, centred on that spot |
    /// | A batch editor (the test runner) has no screen and keeps every utility window at 0,0 | Tests read <see cref="Centred"/>, the place asked for |
    /// </summary>
    internal static class WindowPlacement
    {
        static Rect Main()
        {
            Rect main;
            try { main = EditorGUIUtility.GetMainWindowPosition(); }
            catch { main = new Rect(0f, 0f, 1600f, 900f); }
            return main.width < 1f || main.height < 1f ? new Rect(0f, 0f, 1600f, 900f) : main;
        }

        /// <summary>The rect of <paramref name="size"/> centred on the main editor window, its top on it.</summary>
        internal static Rect Centred(Vector2 size)
        {
            Rect main = Main();
            float x = main.x + (main.width - size.x) * 0.5f;
            float y = main.y + Mathf.Max(0f, (main.height - size.y) * 0.5f);
            return new Rect(Mathf.Round(x), Mathf.Round(y), size.x, size.y);
        }

        /// <summary>Show <paramref name="window"/> as a utility window of <paramref name="size"/>, centred on the editor. Returns the place asked for.</summary>
        internal static Rect ShowUtilityCentred(EditorWindow window, Vector2 size)
        {
            Rect at = Centred(size);
            window.position = at;
            window.ShowUtility();
            window.position = at;
            // Once more after the window is up: Unity places a new utility window on its first update.
            EditorApplication.delayCall += () =>
            {
                if (window == null) return;
                Rect now = window.position;
                Rect centred = Centred(new Vector2(now.width, now.height));
                if (Mathf.Abs(now.x - centred.x) > 2f || Mathf.Abs(now.y - centred.y) > 2f) window.position = centred;
            };
            return at;
        }

        /// <summary>
        /// <paramref name="current"/> at <paramref name="height"/>, about the same centre, its top never above the main window's.
        /// </summary>
        internal static Rect Resize(Rect current, float height)
        {
            float y = Mathf.Max(current.y + (current.height - height) * 0.5f, Main().y);
            return new Rect(current.x, Mathf.Round(y), current.width, height);
        }
    }
}
