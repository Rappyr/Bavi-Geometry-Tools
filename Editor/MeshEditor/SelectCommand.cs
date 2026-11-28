using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// A select-by-trait command with its options (Docs/26), as Blender's Adjust Last Operation panel
    /// shows them: it runs with the options it last had, and the panel (<see cref="AdjustLastOverlay"/>)
    /// changes them and runs it again in place of its own step. The options are remembered for the
    /// editor's life, as Blender remembers an operator's last options.
    /// </summary>
    internal abstract class SelectCommand
    {
        /// <summary>The command's name, as the menu and the panel write it.</summary>
        public abstract string Title { get; }

        /// <summary>Run on <paramref name="session"/>; the status line, or why nothing changed.</summary>
        public abstract string Run(MeshEditorSession session);

        /// <summary>The options, in the panel; true when one changed. A command with none draws nothing.</summary>
        public virtual bool DrawOptions() => false;

        /// <summary>Whether the command has options for the panel.</summary>
        public virtual bool HasOptions => true;

        protected static bool ExtendToggle(ref bool extend)
        {
            bool now = EditorGUILayout.Toggle(new GUIContent("Extend", "Add to the current selection; when off, replaces the selection."), extend);
            if (now == extend) return false;
            extend = now;
            return true;
        }

        protected static bool Angle(string label, string tooltip, ref float degrees, float min, float max = 180f)
        {
            float now = EditorGUILayout.Slider(new GUIContent(label, tooltip), degrees, min, max);
            if (Mathf.Approximately(now, degrees)) return false;
            degrees = now;
            return true;
        }
    }
}
