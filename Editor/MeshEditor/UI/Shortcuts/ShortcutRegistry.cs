using BaviGeometry.Common;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using BaviGeometry.MeshEditor.Core;

namespace BaviGeometry.MeshEditor.UI.Shortcuts
{
    /// <summary>
    /// Every Mesh Editor shortcut. Filled once by <see cref="ShortcutDefaults"/> on <c>InitializeOnLoad</c>;
    /// read by the Scene view's key dispatch (MeshEditorSceneViewHandler), the menus' key hints, the help
    /// panel and the status bar, and the rebind window.
    ///
    /// | List | What | Dispatched here |
    /// |---|---|---|
    /// | <see cref="All"/> | The commands a key runs; each can be rebound | Yes (<see cref="TryInvoke"/>) |
    /// | <see cref="Fixed"/> | The fixed controls (2.0.90): Tab, Esc, F, Shift+F, Ctrl+F, undo and redo, Delete, the modal keys, the mouse | No: the handler and the tools match them themselves. Listed so a rebind onto one shows a conflict |
    ///
    /// SAVED BINDINGS. <c>ProjectSettings/BaviMeshEditorShortcuts.json</c> holds the bindings that differ from
    /// the defaults, by <see cref="ShortcutDef.Id"/>. An id that is renamed goes into <see cref="RenamedIds"/>,
    /// so a binding saved under the old one is read under the new one. An old id is never given to another
    /// command: a saved file would then bind that other command.
    /// </summary>
    [InitializeOnLoad]
    public static class ShortcutRegistry
    {
        static readonly List<ShortcutDef> _defs = new List<ShortcutDef>();
        static readonly List<ShortcutDef> _fixed = new List<ShortcutDef>();
        static readonly Dictionary<string, ShortcutDef> _byId = new Dictionary<string, ShortcutDef>();

        /// <summary>The commands a key runs, in registration order (the first of two on one key wins).</summary>
        public static IReadOnlyList<ShortcutDef> All => _defs;

        /// <summary>The fixed controls, listed and checked for conflicts, never dispatched here (2.0.90).</summary>
        public static IReadOnlyList<ShortcutDef> Fixed => _fixed;

        /// <summary>
        /// Ids that were renamed: old → new (2.0.90). A saved or imported binding under an old id is read
        /// under the new one, and saved under the new one from then on.
        /// </summary>
        internal static readonly IReadOnlyDictionary<string, string> RenamedIds = new Dictionary<string, string>
        {
            { "sculpt.blendSmooth", "sculpt.shapeSmooth" },          // Blend Smooth until 2.0.72
            { "sculpt.blendErase", "sculpt.shapeErase" },            // Blend Erase until 2.0.89
            { "display.mirrorDebug", "symmetry.showUnmatched" },     // Symmetry ▸ Diagnostics since 2.0.85
            { "selection.linked", "selection.pickLinked" },          // L: Pick Linked
            { "selection.linkedAll", "selection.selectLinked" },     // Ctrl+L: Select Linked
            { "session.prevBlendShape", "session.previousShape" },
            { "session.nextBlendShape", "session.nextShape" },
        };

        /// <summary>Raised after any binding change — the rebind window subscribes to repaint.</summary>
        public static event System.Action OnChanged;

        static ShortcutRegistry()
        {
            ShortcutDefaults.Register();
            LoadProfile();
        }

        public static void Register(ShortcutDef def)
        {
            if (def == null || string.IsNullOrEmpty(def.Id))
            {
                Debug.LogError("[Mesh Editor] ShortcutDef must have a non-empty Id.");
                return;
            }
            if (_byId.ContainsKey(def.Id))
            {
                Debug.LogWarning($"[Mesh Editor] Duplicate shortcut id '{def.Id}' — ignored.");
                return;
            }
            if (RenamedIds.ContainsKey(def.Id))
            {
                Debug.LogError($"[Mesh Editor] Shortcut id '{def.Id}' was renamed; saved bindings under it belong to its new id. Choose another id.");
                return;
            }
            def.CurrentCombo = def.DefaultCombo;
            if (def.Fixed)
            {
                def.Rebindable = false;
                _fixed.Add(def);
            }
            else _defs.Add(def);
            _byId[def.Id] = def;
        }

        public static ShortcutDef GetById(string id)
        {
            if (id == null) return null;
            return _byId.TryGetValue(id, out var d) ? d : null;
        }

        /// <summary>
        /// The key of <paramref name="id"/> as a menu label's hint, "  (Ctrl+L)", from the binding in
        /// force, so a rebind shows in every menu (2.0.69); "" when it is unbound or unknown.
        /// </summary>
        public static string Hint(string id)
        {
            string key = KeyText(id);
            return key.Length == 0 ? "" : "  (" + key + ")";
        }

        /// <summary>The key of <paramref name="id"/> in force, "Ctrl+L", for text that names it; "" when unbound or unknown.</summary>
        public static string KeyText(string id)
        {
            ShortcutDef def = GetById(id);
            if (def == null) return "";
            if (!def.CurrentCombo.IsNone) return def.CurrentCombo.ToDisplay();
            return def.Fixed && def.KeyText != null ? def.KeyText() : "";
        }

        /// <summary>A tooltip's hint, " (Ctrl+L)" with one space, or "" when unbound.</summary>
        public static string Paren(string id)
        {
            string key = KeyText(id);
            return key.Length == 0 ? "" : " (" + key + ")";
        }

        /// <summary>Why the command <paramref name="id"/> cannot run now, in the menu's words, or null (also for an unknown id).</summary>
        public static string WhyUnavailable(string id, MeshEditorSession session)
        {
            ShortcutDef def = GetById(id);
            return def?.Unavailable == null || session == null ? null : def.Unavailable(session);
        }

        /// <summary>
        /// Dispatch a KeyDown event. Returns true when a binding took it; the event is then used.
        ///
        /// The event is used BEFORE the handler runs. A key left unused goes on to Unity's own shortcuts,
        /// and a handler can stop before its own <c>e.Use()</c>: <c>PopupWindow.Show</c> ends the GUI pass
        /// by throwing (ExitGUI). P's panel did, so Unity's "Stage/Enter Prefab Mode" (also P) opened the
        /// selected prefab (the owner's report of 2026-10-11).
        ///
        /// A key whose commands all refuse (<see cref="ShortcutDef.Unavailable"/>) is used too, and the first
        /// one's reason goes to the status bar (2.0.90): it used to go on to Unity, where Ctrl+2 without a
        /// painted group opened the Game view.
        /// </summary>
        public static bool TryInvoke(Event evt, MeshEditorSession session, SceneView sceneView)
        {
            if (evt == null || session == null) return false;
            var combo = KeyCombo.FromEvent(evt);
            if (combo.IsNone) return false;

            // Linear scan: about 80 entries, once per KeyDown. Two commands may share a key in different
            // states (each refuses where the other runs); the first that runs wins.
            ShortcutDef refused = null;
            string reason = null;
            for (int i = 0; i < _defs.Count; i++)
            {
                var d = _defs[i];
                if (d.CurrentCombo != combo) continue;
                string why = d.Unavailable?.Invoke(session);
                if (why != null)
                {
                    if (refused == null) { refused = d; reason = why; }
                    continue;
                }
                evt.Use();
                KeyDisplay.Did(d.DisplayName);
                d.Invoke?.Invoke(session, sceneView, evt);
                return true;
            }
            if (refused == null) return false;
            evt.Use();
            KeyDisplay.Refused(refused.DisplayName, reason);
            session.ReportSelectStatus(RefusalText(refused, reason));
            return true;
        }

        /// <summary>The status line for a refused key: "Paint Average (Ctrl+2): no painted group."</summary>
        internal static string RefusalText(ShortcutDef def, string reason)
            => $"{def.DisplayName} ({def.CurrentCombo.ToDisplay()}): {reason}.";

        /// <summary>Re-bind a shortcut to a new combo. Pass <see cref="KeyCombo.None"/> to clear.</summary>
        public static void SetBinding(string id, KeyCombo combo)
        {
            if (!_byId.TryGetValue(id, out var d)) return;
            if (!d.Rebindable) return;
            if (d.CurrentCombo == combo) return;
            d.CurrentCombo = combo;
            SaveProfile();
            OnChanged?.Invoke();
        }

        /// <summary>Restore a single shortcut to its factory default.</summary>
        public static void ResetBinding(string id)
        {
            if (!_byId.TryGetValue(id, out var d)) return;
            SetBinding(id, d.DefaultCombo);
        }

        /// <summary>Restore every shortcut to its factory default.</summary>
        public static void ResetAll()
        {
            for (int i = 0; i < _defs.Count; i++)
                _defs[i].CurrentCombo = _defs[i].DefaultCombo;
            SaveProfile();
            OnChanged?.Invoke();
        }

        /// <summary>
        /// Every other binding that collides with <paramref name="def"/>'s combo: the commands and the fixed
        /// controls with a key (a command bound to F or Ctrl+Z would take it from them). Unbound combos never
        /// collide.
        /// </summary>
        public static List<ShortcutDef> FindConflicts(ShortcutDef def)
        {
            var list = new List<ShortcutDef>();
            if (def == null || def.CurrentCombo.IsNone) return list;
            foreach (var other in _defs)
                if (other != def && other.CurrentCombo == def.CurrentCombo) list.Add(other);
            foreach (var other in _fixed)
                if (other != def && !other.CurrentCombo.IsNone && other.CurrentCombo == def.CurrentCombo) list.Add(other);
            return list;
        }

        /// <summary>
        /// Why <paramref name="combo"/> cannot be bound, or null. Alt and a letter: on Windows they open
        /// that letter's menu in Unity's main window, whatever the Scene view does with the key (2.0.49:
        /// Alt+H opened Help).
        /// </summary>
        public static string WhyNotBindable(KeyCombo combo)
        {
            if (combo.IsNone) return null;
            if ((combo.Mods & EventModifiers.Alt) != 0 && combo.Key >= KeyCode.A && combo.Key <= KeyCode.Z)
                return $"{combo.ToDisplay()} cannot be used: on Windows, Alt and a letter open Unity's {combo.Key} menu instead.";
            return null;
        }

        // ── Persistence ──────────────────────────────────────────────────

        const string ProfilePath = "ProjectSettings/BaviMeshEditorShortcuts.json";

        // While a test holds DefaultsScope, nothing is written to the project's file.
        static int _suppressSave;

        static void SaveProfile()
        {
            if (_suppressSave > 0) return;
            try { File.WriteAllText(ProfilePath, ProfileText(changedOnly: true)); }
            catch (System.Exception ex)
            {
                Debug.LogWarning($"[Mesh Editor] Failed to save shortcut profile: {ex.Message}");
            }
        }

        /// <summary>
        /// The profile as written to disk: the bindings that differ from the defaults (so a later default
        /// change reaches users who never rebound it), or every binding for an export. Always the current ids.
        /// </summary>
        internal static string ProfileText(bool changedOnly)
        {
            var sb = new StringBuilder(2048);
            sb.Append("{\n  \"version\": 1,\n  \"bindings\": {\n");
            bool first = true;
            for (int i = 0; i < _defs.Count; i++)
            {
                var d = _defs[i];
                if (changedOnly && d.CurrentCombo == d.DefaultCombo) continue;
                if (!first) sb.Append(",\n");
                first = false;
                sb.Append("    \"").Append(d.Id).Append("\": \"").Append(d.CurrentCombo.ToPersistString()).Append('"');
            }
            sb.Append("\n  }\n}\n");
            return sb.ToString();
        }

        static void LoadProfile()
        {
            if (!File.Exists(ProfilePath)) return;
            try { ApplyProfileText(File.ReadAllText(ProfilePath)); }
            catch (System.Exception ex)
            {
                Debug.LogWarning($"[Mesh Editor] Failed to load shortcut profile: {ex.Message}");
            }
        }

        /// <summary>
        /// Apply the bindings in <paramref name="json"/> over the current ones. An old id (<see cref="RenamedIds"/>)
        /// is read as its new one; an unknown id and a fixed control are skipped.
        /// </summary>
        internal static void ApplyProfileText(string json)
        {
            // Deliberately simple parser — the file only ever contains "id": "combo" pairs, one per line.
            // Avoids a dependency on Newtonsoft or JsonUtility nesting. Until 2.0.90 each search started 10
            // characters past the last value, which skipped the next id's opening quote: only the first
            // binding of a file with several was read right (ShortcutCoverageTests found it).
            int i = json.IndexOf("\"bindings\"");
            if (i < 0) return;
            i += "\"bindings\"".Length - 1;
            while (true)
            {
                int keyStart = json.IndexOf('"', i + 1);
                if (keyStart < 0) break;
                int keyEnd = json.IndexOf('"', keyStart + 1);
                if (keyEnd < 0) break;
                string id = json.Substring(keyStart + 1, keyEnd - keyStart - 1);
                if (id == "bindings") { i = keyEnd; continue; }

                int valStart = json.IndexOf('"', keyEnd + 1);
                if (valStart < 0) break;
                int valEnd = json.IndexOf('"', valStart + 1);
                if (valEnd < 0) break;
                string combo = json.Substring(valStart + 1, valEnd - valStart - 1);

                if (RenamedIds.TryGetValue(id, out string renamed)) id = renamed;
                if (_byId.TryGetValue(id, out var d) && d.Rebindable)
                {
                    var kc = KeyCombo.FromPersistString(combo);
                    if (!kc.IsNone || string.IsNullOrEmpty(combo))
                        d.CurrentCombo = kc;
                }
                i = valEnd;
            }
        }

        /// <summary>Export the full current profile (including factory-default rows) to an arbitrary path.</summary>
        public static void ExportProfile(string path)
        {
            try { File.WriteAllText(path, ProfileText(changedOnly: false)); }
            catch (System.Exception ex)
            {
                Debug.LogError($"[Mesh Editor] Failed to export shortcut profile: {ex.Message}");
            }
        }

        /// <summary>
        /// Import a profile from an arbitrary path: the defaults, then the file's bindings (old ids read as
        /// their new ones), saved as the project's profile.
        /// </summary>
        public static void ImportProfile(string path)
        {
            if (!File.Exists(path)) return;
            try
            {
                string json = File.ReadAllText(path);
                for (int i = 0; i < _defs.Count; i++)
                    _defs[i].CurrentCombo = _defs[i].DefaultCombo;
                ApplyProfileText(json);
                SaveProfile();
                OnChanged?.Invoke();
            }
            catch (System.Exception ex)
            {
                Debug.LogError($"[Mesh Editor] Failed to import shortcut profile: {ex.Message}");
            }
        }

        /// <summary>
        /// Test seam: every binding at its default for the scope's life, nothing written to the project's
        /// profile, and the bindings in force before it put back at its end. A test that presses a key holds
        /// one, so a binding the user saved in the project cannot change what it presses.
        /// </summary>
        internal static System.IDisposable DefaultsScope() => new Scope();

        sealed class Scope : System.IDisposable
        {
            readonly KeyCombo[] _saved;
            bool _done;

            internal Scope()
            {
                _saved = new KeyCombo[_defs.Count];
                for (int i = 0; i < _defs.Count; i++)
                {
                    _saved[i] = _defs[i].CurrentCombo;
                    _defs[i].CurrentCombo = _defs[i].DefaultCombo;
                }
                _suppressSave++;
            }

            public void Dispose()
            {
                if (_done) return;
                _done = true;
                for (int i = 0; i < _defs.Count && i < _saved.Length; i++) _defs[i].CurrentCombo = _saved[i];
                _suppressSave--;
                OnChanged?.Invoke();
            }
        }
    }
}
