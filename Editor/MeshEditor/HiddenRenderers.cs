using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// The renderers the editor switched off while something is hidden (Docs/30): the edited
    /// meshes, whose visible faces the overlay draws instead, and, while the selection is isolated
    /// (Shift+H), every other renderer in the scene. Only <see cref="Renderer.forceRenderingOff"/>
    /// is used, which the scene does not save, and only on renderers that were drawn before; the
    /// ids are kept in <see cref="SessionState"/> so a script reload that ends the session still
    /// switches them back on.
    /// </summary>
    [InitializeOnLoad]
    internal static class HiddenRenderers
    {
        const string StateKey = "BaviGeometry.MeshEditor.HiddenRenderers";
        static readonly HashSet<Renderer> _off = new HashSet<Renderer>();

        static HiddenRenderers()
        {
            // After a script reload no session is open: whatever was switched off comes back.
            EditorApplication.delayCall += RestoreAfterReload;
        }

        /// <summary>How many renderers are switched off now (tests, the run log).</summary>
        internal static int Count => _off.Count;

        internal static bool IsOff(Renderer renderer) => renderer != null && _off.Contains(renderer);

        /// <summary>
        /// Switch off exactly <paramref name="wanted"/> (of those this class switched off, or that
        /// are drawn now), and back on whatever it switched off before that is not wanted.
        /// <paramref name="leaveAlone"/> are renderers another rule now keeps off (a Join's inputs):
        /// they are let go of without being switched on.
        /// </summary>
        internal static void Apply(ICollection<Renderer> wanted, ICollection<Renderer> leaveAlone = null)
        {
            var back = new List<Renderer>();
            foreach (Renderer r in _off) if (r == null || !wanted.Contains(r)) back.Add(r);
            foreach (Renderer r in back)
            {
                _off.Remove(r);
                if (r != null && (leaveAlone == null || !leaveAlone.Contains(r))) r.forceRenderingOff = false;
            }
            foreach (Renderer r in wanted)
            {
                if (r == null || _off.Contains(r) || r.forceRenderingOff) continue;   // switched off by someone else: theirs
                r.forceRenderingOff = true;
                _off.Add(r);
            }
            Save();
        }

        /// <summary>The other renderers isolating switched off, read when it started; null while not isolating.</summary>
        internal static List<Renderer> Isolated;

        /// <summary>Switch everything back on (the session's exit).</summary>
        internal static void RestoreAll()
        {
            Isolated = null;
            Apply(new List<Renderer>());
        }

        /// <summary>The scene's renderers outside <paramref name="edited"/> that are drawn now: what isolating hides.</summary>
        internal static List<Renderer> OthersInScene(ICollection<Renderer> edited)
        {
            var others = new List<Renderer>();
            // FindObjectsOfType's order (by instance id), without its Unity 6 obsolete warning.
            foreach (Renderer r in Object.FindObjectsByType<Renderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.InstanceID))
            {
                if (r == null || edited.Contains(r) || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                if (r.forceRenderingOff && !_off.Contains(r)) continue;
                if (EditorUtility.IsPersistent(r)) continue;
                others.Add(r);
            }
            return others;
        }

        static void Save()
        {
            var ids = new int[_off.Count];
            int i = 0;
            foreach (Renderer r in _off) ids[i++] = r != null ? r.GetInstanceID() : 0;
            SessionState.SetIntArray(StateKey, ids);
        }

        static void RestoreAfterReload()
        {
            int[] ids = SessionState.GetIntArray(StateKey, null);
            if (ids == null || ids.Length == 0 || MeshEditorSession.IsActive) return;
            foreach (int id in ids)
                if (EditorUtility.InstanceIDToObject(id) is Renderer r && r != null) r.forceRenderingOff = false;
            SessionState.EraseIntArray(StateKey);
            if (ids.Length > 0) Debug.Log($"[Mesh Editor] {ids.Length} renderer(s) hidden while editing were shown again after the script reload.");
        }
    }
}
