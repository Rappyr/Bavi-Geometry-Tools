#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// Apply All Groups Now and Revert All of a <see cref="ShapeTransferComponent"/> (2.1.0). Until 2.1.0 the inspector
    /// kept what the apply wrote in its own fields, and Unity rebuilds an inspector on every selection change, so Revert
    /// All was lost as soon as another object was selected.
    ///
    /// | Rule | Why |
    /// |---|---|
    /// | The record is kept per component, in <see cref="SessionState"/> and in a file under Library (by GlobalObjectId) | It survives a selection change, a script reload and a Unity restart (2.1.0, Apply review: without the file Apply built on its own last output after a restart, and with Replace existing shapes off could not write its shapes again) |
    /// | Groups run in order, each on the mesh the group before it left | The build does the same (<see cref="ShapeTransferBuildHook"/>), so two groups on one mesh both reach it; until 2.1.0 each group started again from the original and only the last group's shapes were kept |
    /// | Each target starts from the mesh it shows, once this component's last apply is reverted | The upload does (<see cref="ShapeTransferService.Execute"/> in build mode starts from the renderer's mesh). Until 2.1.0's Apply review, Apply first went back past every version that only added shapes, so it dropped shapes another transfer had added (the window's, another component's) that the upload keeps: Apply was not the upload's result (an owner's critic found it) |
    /// | The record holds, per renderer, the mesh it showed before the apply and the mesh it shows after | Revert puts that "before" mesh back, not the lineage's first mesh |
    /// | Revert changes only a renderer that still shows the mesh this apply left on it | A renderer changed since (by hand, by Undo, by another tool's transfer) is left as it is: Revert All undoes this apply only |
    /// | A new apply reverts the previous apply first | The previous apply's meshes are not built on |
    /// </summary>
    internal static class ComponentApply
    {
        const string StateKey = "BaviGeometry.ShapeTransfer.ComponentApply";

        /// <summary>One renderer the apply touched.</summary>
        internal sealed class Entry
        {
            public SkinnedMeshRenderer Renderer;
            /// <summary>The mesh it showed before the apply: what Revert puts back.</summary>
            public Mesh Before;
            /// <summary>The mesh the apply left on it.</summary>
            public Mesh After;
            /// <summary>Where <see cref="After"/> was saved; empty when the apply wrote nothing for it.</summary>
            public string AfterPath;

            /// <summary>The apply changed what this renderer shows.</summary>
            public bool Changed => Before != After && After != null;
        }

        /// <summary>What one component's last apply did.</summary>
        internal sealed class Record
        {
            public readonly List<Entry> Entries = new List<Entry>();
            public readonly List<string> Failures = new List<string>();
            /// <summary>What ran other than asked, and why: a ticked shape not on its source, a group that did not run (M-2).</summary>
            public readonly List<string> Notes = new List<string>();
            public string Summary;

            /// <summary>The renderers Revert can put back: changed, and still showing what the apply left.</summary>
            public int Revertable
            {
                get
                {
                    int n = 0;
                    foreach (Entry e in Entries)
                        if (e.Changed && e.Renderer != null) n++;
                    return n;
                }
            }
        }

        static Dictionary<int, Record> _records;

        static Dictionary<int, Record> Records
        {
            get
            {
                if (_records == null) Load();
                return _records;
            }
        }

        /// <summary>The component's last apply in this Unity session, or null.</summary>
        internal static Record For(ShapeTransferComponent comp) =>
            comp != null && Records.TryGetValue(comp.GetInstanceID(), out Record r) ? r : null;

        /// <summary>
        /// Run every enabled group of <paramref name="comp"/> and write versioned meshes (class summary). The previous
        /// apply of this component is reverted first. <paramref name="showProgress"/>: the progress bar with Cancel;
        /// Cancel keeps what was written and skips the rest.
        /// </summary>
        internal static Record Apply(ShapeTransferComponent comp, bool showProgress = true)
        {
            GameObject avatarRoot = GroupTargets.AvatarRoot(comp);
            // Saved by a newer Bavi-Geometry: nothing runs, and what the last apply wrote stays revertable (Docs/48).
            string newer = ShapeTransferUpgrade.NewerProblem(comp);
            if (newer != null)
            {
                Record kept = For(comp) ?? new Record();
                kept.Failures.Clear();
                kept.Failures.Add(newer);
                kept.Summary = "nothing run";
                Store(comp, kept);
                return kept;
            }
            ShapeTransferUpgrade.Apply(comp, recordUndo: true);   // an older component's data, as one Undo step (2.0.98)
            Record previous = For(comp);

            if (!AGroupCanStart(comp, avatarRoot))
            {
                // Nothing runs: what the last apply wrote stays revertable.
                Record kept = previous ?? new Record();
                kept.Failures.Clear();
                kept.Failures.Add("No group could run: each needs a source renderer with ticked shapes on it and at least one target mesh.");
                kept.Summary = "nothing to run";
                Store(comp, kept);
                return kept;
            }

            // Each target renderer's CURRENT mesh, before the revert below swaps it back and before any group writes. A mask
            // file is kept with the mesh the user painted on (often an earlier _vN output); looking it up on the reverted mesh
            // would miss it. The upload notes the same (ComponentUpload.MeshesBeforeAnyGroup).
            Dictionary<SkinnedMeshRenderer, Mesh> maskMeshOverrides = ComponentUpload.MeshesBeforeAnyGroup(new[] { comp }, avatarRoot);
            var renderers = new List<SkinnedMeshRenderer>(maskMeshOverrides.Keys);

            // Apply again: the revert drops a shape only the last apply wrote, with its slider; every group's write gives it
            // back (2.1.0, Docs/46 "Shape sliders": Shirt_v2's Belly_big at 60 came back at 0).
            var carried = new Dictionary<SkinnedMeshRenderer, Dictionary<string, float>>();
            foreach (SkinnedMeshRenderer renderer in renderers)
                if (renderer != null && renderer.sharedMesh != null) carried[renderer] = ShapeWeightsByName.Read(renderer);

            if (previous != null) Revert(comp, quiet: true);

            // Each target once: what it shows now is Revert's "before" and the mesh the groups start from, as at upload.
            var record = new Record();
            var byRenderer = new Dictionary<SkinnedMeshRenderer, Entry>();
            foreach (SkinnedMeshRenderer renderer in renderers)
            {
                var entry = new Entry { Renderer = renderer, Before = renderer.sharedMesh };
                record.Entries.Add(entry);
                byRenderer[renderer] = entry;
            }

            int enabled = 0, ran = 0;
            foreach (TransferGroup group in comp.groups) if (group != null && group.enabled) enabled++;
            int totalShapes = 0;
            long totalMs = 0;
            var usedOutputPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                bool cancelled = false;
                int turn = 0;
                for (int g = 0; g < comp.groups.Length && !cancelled; g++)
                {
                    TransferGroup group = comp.groups[g];
                    if (group == null || !group.enabled) continue;
                    int at = turn++;
                    // Built at its turn, after the groups before it have written (M-1): a chain of groups reaches its last mesh,
                    // as at upload. What it leaves out goes to the notes (M-2).
                    TransferRequest request = ShapeTransferService.RequestAtItsTurn(group, g, comp, avatarRoot, isBuildMode: false, record.Notes);
                    if (request == null) continue;
                    ran++;
                    if (showProgress)
                        request.Progress = (target, done) =>
                        {
                            if (EditorUtility.DisplayCancelableProgressBar("Advanced Shape Transfer",
                                    $"Group {at + 1} of {enabled}: {target}…", (at + done) / enabled)) cancelled = true;
                            return cancelled;
                        };
                    request.MaskMeshOverrides = maskMeshOverrides;
                    request.CarriedWeights = carried;
                    // No cache of originals: each group builds on what the renderer shows, as the build does. A target open in
                    // the Mesh Editor stops its whole group (Execute), so the review refuses to apply then (ComponentApplyPlan).
                    TransferResult result = ShapeTransferService.Execute(request, usedOutputPaths);
                    if (!result.Success)
                    {
                        if (result.Failures.Count > 0) record.Failures.AddRange(result.Failures);
                        else record.Failures.Add($"'{ShapeTransferService.GroupLabel(group, g)}' failed. The Console and the run log say why.");
                        if (result.Cancelled) cancelled = true;
                    }
                    foreach (MeshAssetMapping m in result.AssetMappings)
                        if (m?.Renderer != null && byRenderer.TryGetValue(m.Renderer, out Entry e))
                            e.AfterPath = m.GeneratedAssetPath;
                    foreach (TargetTransferResult r in result.Results) totalShapes += r.ShapesWritten;
                    totalMs += result.ElapsedMs;
                }
            }
            finally
            {
                if (showProgress) EditorUtility.ClearProgressBar();
            }

            int meshes = 0;
            foreach (Entry e in record.Entries)
            {
                e.After = e.Renderer != null ? e.Renderer.sharedMesh : null;
                if (!string.IsNullOrEmpty(e.AfterPath)) meshes++;
            }
            record.Summary = $"{meshes} {(meshes == 1 ? "mesh" : "meshes")}, {totalShapes} {(totalShapes == 1 ? "shape" : "shapes")}" +
                             (record.Failures.Count > 0 ? $" · {record.Failures.Count} failed" : $" · {totalMs} ms");
            Store(comp, record);

            if (record.Notes.Count > 0)
                Debug.LogWarning("[Shape Transfer] Apply All Groups Now left out:\n- " + string.Join("\n- ", record.Notes));
            if (meshes > 0)
                Debug.Log($"[Shape Transfer] Applied {ran} group(s): {meshes} mesh(es), {totalShapes} shape(s) in {totalMs}ms.");
            else
                Debug.LogWarning("[Shape Transfer] Apply completed with no results. Check that targets are found and shapes are ticked.");
            return record;
        }

        /// <summary>
        /// A group that can run before any other has written: on, a source with a ticked shape on it, a target mesh. Without one
        /// nothing would run, and the last apply is kept as it is.
        /// </summary>
        static bool AGroupCanStart(ShapeTransferComponent comp, GameObject avatarRoot)
        {
            if (comp?.groups == null) return false;
            foreach (TransferGroup group in comp.groups)
            {
                if (group == null || !group.enabled || group.sourceRenderer == null || group.sourceRenderer.sharedMesh == null) continue;
                List<string> ticked = ShapeTransferService.TickedNames(group);
                if (ticked.Count == 0 || ShapeTransferService.TickedNotOn(group, group.sourceRenderer.sharedMesh).Count == ticked.Count) continue;
                if (ShapeTransferService.ResolveGroupTargets(group, avatarRoot).Count > 0) return true;
            }
            return false;
        }

        /// <summary>
        /// Put every renderer of the component's last apply back on the mesh it showed before it, where it still shows
        /// what the apply left (class summary). The record is then gone. Returns how many renderers went back.
        /// </summary>
        internal static int Revert(ShapeTransferComponent comp, bool quiet = false)
        {
            Record record = For(comp);
            if (record == null) return 0;
            int back = 0, left = 0;
            for (int i = record.Entries.Count - 1; i >= 0; i--)
            {
                int r = RevertEntry(record.Entries[i]);
                if (r > 0) back++;
                else if (r < 0) left++;
            }
            Records.Remove(comp.GetInstanceID());
            Save();
            if (!quiet)
                Debug.Log(left == 0
                    ? $"[Shape Transfer] Reverted {back} {(back == 1 ? "mesh" : "meshes")} to the mesh they had before Apply All Groups Now."
                    : $"[Shape Transfer] Reverted {back} {(back == 1 ? "mesh" : "meshes")}; {left} changed since the apply and {(left == 1 ? "was" : "were")} left as {(left == 1 ? "it is" : "they are")}.");
            return back;
        }

        /// <summary>One renderer of the last apply back on its "before" mesh (a result row's ⋮ ▸ Revert).</summary>
        internal static bool RevertOne(ShapeTransferComponent comp, SkinnedMeshRenderer renderer)
        {
            Record record = For(comp);
            if (record == null) return false;
            int at = record.Entries.FindIndex(e => e.Renderer == renderer);
            if (at < 0) return false;
            bool back = RevertEntry(record.Entries[at]) > 0;
            record.Entries.RemoveAt(at);
            Save();
            return back;
        }

        /// <summary>1: put back. 0: nothing to do. -1: the renderer shows another mesh now, and is left as it is.</summary>
        static int RevertEntry(Entry e)
        {
            if (e.Renderer == null || !e.Changed) return 0;
            if (e.Renderer.sharedMesh != e.After)
            {
                Debug.Log($"[Shape Transfer] '{e.Renderer.name}' no longer shows '{e.After.name}' from Apply All Groups Now, so it was left as it is.");
                return -1;
            }
            Undo.RecordObject(e.Renderer, "Revert BlendShape Transfer");
            ShapeWeightsByName.SetMesh(e.Renderer, e.Before);   // weights by name (2.1.0)
            PrefabUtility.RecordPrefabInstancePropertyModifications(e.Renderer);
            return 1;
        }

        /// <summary>Forget every record (tests).</summary>
        internal static void ClearAll()
        {
            Records.Clear();
            _elsewhere.Clear();
            SessionState.EraseString(StateKey);
            try { if (File.Exists(FilePath)) File.Delete(FilePath); }
            catch (IOException) { }
        }

        /// <summary>Forget every record held only in memory, as a script reload does, and read them back (tests).</summary>
        internal static void ReloadForTests() => _records = null;

        /// <summary>
        /// Forget what this editor session held, as a Unity restart does: the file is read again (tests). The test saves its
        /// scene first: Unity finds no object of an unsaved scene by its GlobalObjectId, and Unity 6 gives such an object
        /// none at all (the Unity 6 review, 2026-11-19; until then the test named its objects by id here).
        /// </summary>
        internal static void RestartForTests()
        {
            _records = null;
            _elsewhere.Clear();
            SessionState.EraseString(StateKey);
        }

        static void Store(ShapeTransferComponent comp, Record record)
        {
            Records[comp.GetInstanceID()] = record;
            Save();
        }

        // ── Where the records are kept ──
        //
        // | Kept in | Keyed by | Why |
        // |---|---|---|
        // | SessionState | instance ids | Quick, and the same across a script reload in one editor session |
        // | Library/BaviGeometry/ComponentApply.json | GlobalObjectId (scene objects and mesh assets) | A Unity restart: without it, Apply built on its own last output after a restart, so with Replace existing shapes off it could not write its shapes again (a critic, 2.1.0). Library is this machine's copy of the project, as the record is |
        //
        // A record whose component is in a scene that is not open is kept in the file as it was (_elsewhere).

        [Serializable]
        class SavedEntry
        {
            public int renderer, before, after;
            public string path;
            // The file's identities (GlobalObjectId); empty in SessionState.
            public string rendererId, beforeId, afterId;
        }

        [Serializable]
        class SavedRecord
        {
            public int component;
            public string componentId;
            public string summary;
            public List<string> failures = new List<string>();
            public List<string> notes = new List<string>();
            public List<SavedEntry> entries = new List<SavedEntry>();
        }

        [Serializable]
        class SavedAll
        {
            public List<SavedRecord> records = new List<SavedRecord>();
        }

        static readonly List<SavedRecord> _elsewhere = new List<SavedRecord>();

        static string FilePath => Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "Library", "BaviGeometry", "ComponentApply.json");

        static void Save()
        {
            var session = new SavedAll();
            var file = new SavedAll();
            foreach (KeyValuePair<int, Record> kv in _records)
            {
                var saved = new SavedRecord { component = kv.Key, summary = kv.Value.Summary };
                saved.failures.AddRange(kv.Value.Failures);
                saved.notes.AddRange(kv.Value.Notes);
                var stored = new SavedRecord { componentId = Gid(EditorUtility.InstanceIDToObject(kv.Key)), summary = kv.Value.Summary };
                stored.failures.AddRange(kv.Value.Failures);
                stored.notes.AddRange(kv.Value.Notes);
                foreach (Entry e in kv.Value.Entries)
                {
                    saved.entries.Add(new SavedEntry
                    {
                        renderer = Id(e.Renderer), before = Id(e.Before), after = Id(e.After), path = e.AfterPath ?? string.Empty,
                    });
                    stored.entries.Add(new SavedEntry
                    {
                        rendererId = Gid(e.Renderer), beforeId = Gid(e.Before), afterId = Gid(e.After), path = e.AfterPath ?? string.Empty,
                    });
                }
                session.records.Add(saved);
                if (!string.IsNullOrEmpty(stored.componentId)) file.records.Add(stored);
            }
            file.records.AddRange(_elsewhere);
            SessionState.SetString(StateKey, JsonUtility.ToJson(session));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, JsonUtility.ToJson(file));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                BaviLog.Detail($"[Shape Transfer] The last apply's record could not be kept for the next Unity session: {ex.Message}");
            }
        }

        static void Load()
        {
            _records = new Dictionary<int, Record>();
            string json = SessionState.GetString(StateKey, string.Empty);
            if (!string.IsNullOrEmpty(json))
            {
                SavedAll all = Parse(json);
                if (all?.records == null) return;
                foreach (SavedRecord saved in all.records)
                {
                    if (!(EditorUtility.InstanceIDToObject(saved.component) is ShapeTransferComponent)) continue;
                    var record = new Record { Summary = saved.summary };
                    record.Failures.AddRange(saved.failures);
                    if (saved.notes != null) record.Notes.AddRange(saved.notes);
                    foreach (SavedEntry s in saved.entries)
                        record.Entries.Add(new Entry
                        {
                            Renderer = EditorUtility.InstanceIDToObject(s.renderer) as SkinnedMeshRenderer,
                            Before = EditorUtility.InstanceIDToObject(s.before) as Mesh,
                            After = EditorUtility.InstanceIDToObject(s.after) as Mesh,
                            AfterPath = s.path,
                        });
                    _records[saved.component] = record;
                }
                return;
            }

            // A new editor session: the file, by GlobalObjectId.
            _elsewhere.Clear();
            string text;
            try { text = File.Exists(FilePath) ? File.ReadAllText(FilePath) : null; }
            catch (IOException) { text = null; }
            SavedAll stored = string.IsNullOrEmpty(text) ? null : Parse(text);
            if (stored?.records == null) return;
            foreach (SavedRecord saved in stored.records)
            {
                if (!(FromGid(saved.componentId) is ShapeTransferComponent comp))
                {
                    _elsewhere.Add(saved);   // its scene is not open: kept as it was
                    continue;
                }
                var record = new Record { Summary = saved.summary };
                record.Failures.AddRange(saved.failures);
                if (saved.notes != null) record.Notes.AddRange(saved.notes);
                foreach (SavedEntry s in saved.entries)
                    record.Entries.Add(new Entry
                    {
                        Renderer = FromGid(s.rendererId) as SkinnedMeshRenderer,
                        Before = FromGid(s.beforeId) as Mesh,
                        After = FromGid(s.afterId) as Mesh,
                        AfterPath = s.path,
                    });
                _records[comp.GetInstanceID()] = record;
            }
        }

        static SavedAll Parse(string json)
        {
            try { return JsonUtility.FromJson<SavedAll>(json); }
            catch (ArgumentException) { return null; }
        }

        static int Id(Object o) => o != null ? o.GetInstanceID() : 0;

        /// <summary>The object's GlobalObjectId, or "" when it has none that can be found again (a mesh made in memory).</summary>
        static string Gid(Object o)
        {
            if (o == null) return string.Empty;
            GlobalObjectId id = GlobalObjectId.GetGlobalObjectIdSlow(o);
            return id.identifierType == 0 ? string.Empty : id.ToString();
        }

        static Object FromGid(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            return GlobalObjectId.TryParse(id, out GlobalObjectId parsed) ? GlobalObjectId.GlobalObjectIdentifierToObjectSlow(parsed) : null;
        }
    }
}
#endif
