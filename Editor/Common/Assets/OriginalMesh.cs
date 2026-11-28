using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BaviGeometry.Common
{
    /// <summary>
    /// RESTORE TO ORIGINAL (2.1.0, Docs/46; the owner, 2026-11-12: "it reverts the renderers to the FBX/Original Meshes prior
    /// to ANY changes assuming those meshes exist still"). Which mesh a renderer goes back to, by one rule of recorded facts,
    /// and the restore itself. No file is written: only each renderer's mesh changes, as one Undo step. Nothing is guessed
    /// from a name (RS-6).
    ///
    /// <see cref="Find"/> asks these in order; the first that holds decides. Every answer but "restored" leaves the renderer
    /// as it is.
    ///
    /// | # | The recorded fact | Answer |
    /// |---|---|---|
    /// | 1 | The renderer or its mesh is open in the Mesh Editor | Problem "open in the Mesh Editor" |
    /// | 2 | The renderer is switched off, and its mesh is a parent of the first version of a joined mesh under the same root (that mesh's renderer on or off; also through a later branch of it, and through a Join of a Join) | Badge "joined" (RS-5) |
    /// | | The starting mesh: the prefab's own mesh when the renderer is part of a prefab instance that has one (RS-11); else the mesh it shows | |
    /// | 4 | The starting mesh is not saved | Badge "not saved" |
    /// | 5 | It is in a model file (an FBX, a .blend) | The original is that mesh |
    /// | 6 | No record beside it names it: a mesh asset that looks like a version | Badge "no record". Any other mesh asset is the user's own: it is the original |
    /// | | Its record was written by a newer Bavi-Geometry | Badge "newer record" |
    /// | 7 | Its lineage began as a new mesh (Separate, Duplicate, Copy Selection to New Mesh, Join) | Badge "new mesh" (RS-1) |
    /// | 9 | Its lineage's source was never saved | Badge "no record" |
    /// | 10 | A version of its lineage was made by a bake (experimental; Bone Scale Bake changes the bones too) | Badge "baked" |
    /// | 11 | An old record (no mesh id, before 2.0.30) and the model file holds more than one mesh | Badge "old record" |
    /// | 12 | The source is gone: no file, or no mesh with that id in it | Problem "original missing" |
    /// | 8 | The source is itself a version (recorded, or looking like one: <see cref="GeneratedLayout.IsVersionLike"/>, the one rule of thumb, used only to keep) | Badge "new mesh" when the source's lineage began as one; else "no record" |
    /// | 13 | Anything else: transfers, Mesh Editor edits, Delete, Split, the rest of a Separate | The original is its source |
    /// | 14 | The original is the mesh it shows | Left out: nothing to do |
    ///
    /// A restorable renderer whose mesh holds masks is restored, and marked: the original has no masks (RS-12, the owner:
    /// "Revert it but warn and mark it when a mesh has a mask"). Rows 8 to 12 are checked in the order the source needs
    /// them (a source that is gone cannot be asked whether it is a version). No chain is walked: a lineage copies its
    /// source from the lineage it was made from, so one step reaches it.
    ///
    /// Answers for a starting mesh are kept until an asset changes (the pop-up asks again on every repaint after a change);
    /// rows 1 and 2 are asked every time.
    /// </summary>
    public static class OriginalMesh
    {
        /// <summary>The Undo step's name.</summary>
        public const string UndoName = "Restore to Original";

        static readonly Dictionary<int, OriginalMeshAnswer> _byMesh = new Dictionary<int, OriginalMeshAnswer>();
        static bool _hooked;

        /// <summary>Forget every kept answer (an asset changed; tests).</summary>
        public static void Forget() => _byMesh.Clear();

        /// <summary>The answer for one renderer.</summary>
        public static OriginalMeshAnswer Find(Renderer renderer) => FindAll(new[] { renderer })[0];

        /// <summary>The answer for each renderer, in order. Row 2 gathers each root's joined meshes once.</summary>
        public static List<OriginalMeshAnswer> FindAll(IReadOnlyList<Renderer> renderers)
        {
            if (!_hooked)
            {
                _hooked = true;
                EditorApplication.projectChanged += Forget;
            }
            var answers = new List<OriginalMeshAnswer>();
            var joinedByRoot = new Dictionary<Transform, Dictionary<string, string>>();
            if (renderers != null)
                foreach (Renderer r in renderers) answers.Add(Answer(r, joinedByRoot));
            return answers;
        }

        /// <summary>
        /// Put each of <paramref name="renderers"/> that can go back on its original mesh, as one Undo step: the rule is
        /// asked again (the scene may have changed since the pop-up), the sliders follow by name,
        /// and a prefab instance whose original is the prefab's mesh loses its mesh override. Returns how many went back.
        /// </summary>
        public static int Restore(IReadOnlyList<Renderer> renderers)
        {
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(UndoName);
            int restored = 0;
            var lines = new List<string>();
            foreach (OriginalMeshAnswer a in FindAll(renderers))
            {
                if (!a.CanRestore) continue;
                Object holder = HolderOf(a.Renderer);
                if (holder == null) continue;
                Undo.RecordObject(holder, UndoName);
                ShapeWeightsByName.SetMesh(a.Renderer, a.Original);
                if (PrefabUtility.IsPartOfPrefabInstance(holder))
                {
                    if (a.IsPrefabMesh) RevertMeshOverride(holder);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(holder);
                }
                EditorUtility.SetDirty(holder);
                if (a.Renderer.gameObject.scene.IsValid()) EditorSceneManager.MarkSceneDirty(a.Renderer.gameObject.scene);
                restored++;
                lines.Add($"'{a.Renderer.name}': {a.Why}" + (a.Masks != null ? $" (its masks {string.Join(", ", a.Masks)} stay with {Name(a.Shown)})" : ""));
            }
            Undo.CollapseUndoOperations(group);
            if (restored > 0)
                Debug.Log($"[Bavi-Geometry] Restored {restored} {(restored == 1 ? "mesh" : "meshes")} to the original mesh. Every edit, weight " +
                          "and transferred shape since the original is gone from them; the versions stay in their folders. Ctrl+Z undoes.\n- " +
                          string.Join("\n- ", lines));
            return restored;
        }

        // ── The rule ──

        static OriginalMeshAnswer Answer(Renderer renderer, Dictionary<Transform, Dictionary<string, string>> joinedByRoot)
        {
            var a = new OriginalMeshAnswer { Renderer = renderer };
            if (renderer == null) return Kept(a, "no mesh", "The renderer is gone.");
            Mesh own = MeshOf(renderer);
            Mesh shown = own;
            a.Shown = shown;

            // 1. Open in the Mesh Editor.
            if (EditSessionLock.IsLocked(renderer) || EditSessionLock.IsLocked(own))
                return Problem(a, "open in the Mesh Editor", "Close the Mesh Editor to restore it.");

            // 2. A Join's input: switched off, and named by a joined mesh shown under the same root (step 2 of Docs/46).
            if (!renderer.enabled && shown != null && MeshIdentity.TryGet(shown, out string guid, out long local))
            {
                Dictionary<string, string> joined = JoinedInputsUnder(renderer.transform.root, joinedByRoot);
                if (joined.TryGetValue(Key(guid, local), out string into) || joined.TryGetValue(Key(guid, 0), out into))
                    return Kept(a, "joined", $"Joined into {into}: the Join switched this renderer off. Restore leaves a Join's inputs as they are.");
            }

            // The starting mesh: the prefab's own (RS-11), else the one it shows.
            Mesh prefabMesh = PrefabMeshOf(renderer);
            Mesh start = prefabMesh != null ? prefabMesh : shown;
            if (start == null) return Kept(a, "no mesh", "The renderer has no mesh.");

            OriginalMeshAnswer byMesh = ByMesh(start);
            a.Verdict = byMesh.Verdict;
            a.Original = byMesh.Original;
            a.Badge = byMesh.Badge;
            a.Problem = byMesh.Problem;
            a.Why = byMesh.Why;
            if (a.Original == null) return a;

            // 14. Already its original.
            if (a.Original == shown)
            {
                a.Verdict = OriginalMeshVerdict.AlreadyOriginal;
                a.Why = $"{Name(shown)} is its original mesh.";
                return a;
            }
            a.Verdict = OriginalMeshVerdict.Restore;
            a.IsPrefabMesh = prefabMesh != null && a.Original == prefabMesh;
            a.Why = $"{Name(shown)} → {Describe(a.Original)}";
            a.Masks = MasksOn(shown);
            return a;
        }

        static OriginalMeshAnswer ByMesh(Mesh start)
        {
            int key = start.GetInstanceID();
            if (_byMesh.TryGetValue(key, out OriginalMeshAnswer kept)) return kept;
            return _byMesh[key] = Judge(start);
        }

        /// <summary>Rows 4 to 13 for one starting mesh.</summary>
        static OriginalMeshAnswer Judge(Mesh start)
        {
            var a = new OriginalMeshAnswer();
            // 4. Not saved.
            if (!MeshIdentity.TryGet(start, out _, out _))
                return Kept(a, "not saved", $"{start.name} is not saved in the project: a mesh made in memory has no record of where it came from.");
            string path = AssetDatabase.GetAssetPath(start);
            // 5. A model file's mesh.
            if (!MeshPolygons.IsNativeAssetPath(path)) return Original(a, start);

            MeshLineage lineage = MeshLineage.FindRecordOf(start, out _);
            // 6. No record names it.
            if (lineage == null)
                return GeneratedLayout.IsVersionLike(start, path)
                    ? Kept(a, "no record", $"No Bavi-Geometry record beside {Path.GetFileName(path)} names it: made elsewhere, swapped in by hand, or moved away from its record.")
                    : Original(a, start);   // a mesh asset of the user's own, not made by Bavi-Geometry: it is the original
            if (lineage.IsFromANewerVersion)
                return Kept(a, "newer record", $"The record of {Path.GetFileName(path)} was written by a newer Bavi-Geometry. Update Bavi-Geometry to restore it.");
            // 7. Begun as a new mesh.
            if (lineage.Origin == MeshLineageOrigin.Separated || lineage.Origin == MeshLineageOrigin.Joined)
                return Kept(a, "new mesh", NewMeshWhy);
            // 9. The source was never saved.
            if (string.IsNullOrEmpty(lineage.SourceAssetGuid))
                return Kept(a, "no record", $"{start.name} was made from a mesh that was never saved.");
            // 10. Made by a bake.
            if (lineage.Versions != null)
                foreach (MeshVersionRecord v in lineage.Versions)
                    if (v != null && v.Operation == MeshOperation.Bake)
                        return Kept(a, "baked", $"A bake (experimental) made a version of {lineage.BaseName}. Bone Scale Bake changes the bones too, and Restore puts back only the mesh.");
            // A deleted file keeps its path in the database until a refresh: ask for an existing asset.
            string sourcePath = AssetDatabase.GUIDToAssetPath(lineage.SourceAssetGuid);
            string sourceName = string.IsNullOrEmpty(sourcePath) ? null : Path.GetFileName(sourcePath);
            if (!string.IsNullOrEmpty(sourcePath) && AssetDatabase.LoadMainAssetAtPath(sourcePath) == null) sourcePath = null;
            // 11. An old record of a file with several meshes.
            if (lineage.SourceLocalId == 0 && !string.IsNullOrEmpty(sourcePath) && MeshesIn(sourcePath) > 1)
                return Kept(a, "old record", $"The record of {lineage.BaseName} is from before 2.0.30 and does not say which mesh of {Path.GetFileName(sourcePath)} it came from.");
            Mesh source = string.IsNullOrEmpty(sourcePath) ? null : MeshIdentity.Load(lineage.SourceAssetGuid, lineage.SourceLocalId);
            // 12. The source is gone.
            if (source == null)
                return Problem(a, "original missing", string.IsNullOrEmpty(sourcePath)
                    ? $"{sourceName ?? "The file"}, which {lineage.BaseName} was made from, is gone from the project."
                    : $"{Path.GetFileName(sourcePath)} has no mesh {lineage.BaseName} any more.");
            // 8. The source is itself a version.
            string sourceAssetPath = AssetDatabase.GetAssetPath(source);
            if (MeshPolygons.IsNativeAssetPath(sourceAssetPath))
            {
                MeshLineage sourceLineage = MeshLineage.FindRecordOf(source, out _);
                if (sourceLineage != null)
                    return sourceLineage.Origin == MeshLineageOrigin.Separated || sourceLineage.Origin == MeshLineageOrigin.Joined
                        ? Kept(a, "new mesh", NewMeshWhy)
                        : Kept(a, "no record", $"{start.name} was made from {source.name}, which is itself a version: its record does not reach the model file.");
                if (GeneratedLayout.IsVersionLike(source, sourceAssetPath))
                    return Kept(a, "no record", $"{start.name} was made from {source.name}, whose record is gone.");
            }
            // 13. Its source.
            return Original(a, source);
        }

        const string NewMeshWhy = "Made in the Mesh Editor as a new mesh (Separate, Duplicate, Copy Selection to New Mesh or Join): the model file has no mesh for it.";

        // ── Pieces ──

        static OriginalMeshAnswer Original(OriginalMeshAnswer a, Mesh original)
        {
            a.Verdict = OriginalMeshVerdict.Restore;
            a.Original = original;
            return a;
        }

        static OriginalMeshAnswer Kept(OriginalMeshAnswer a, string badge, string why)
        {
            a.Verdict = OriginalMeshVerdict.NotRestored;
            a.Badge = badge;
            a.Why = why;
            return a;
        }

        static OriginalMeshAnswer Problem(OriginalMeshAnswer a, string problem, string why)
        {
            a.Verdict = OriginalMeshVerdict.NotRestored;
            a.Problem = problem;
            a.Why = why;
            return a;
        }

        /// <summary>
        /// The mesh inputs of every joined mesh under <paramref name="root"/>: their identity → the joined object's name. Every
        /// renderer is asked, on or off (a joined mesh is itself switched off when a later Join took it in). A joined mesh is found by its own lineage (origin Joined), or by its source when a later
        /// save branched it (faces deleted: origin Branched, its source the joined mesh's first version). A parent that is
        /// itself a joined version adds its own inputs (a Join of a Join).
        /// </summary>
        static Dictionary<string, string> JoinedInputsUnder(Transform root, Dictionary<Transform, Dictionary<string, string>> cache)
        {
            if (cache.TryGetValue(root, out Dictionary<string, string> found)) return found;
            var inputs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<MeshLineage>();
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null) continue;
                Mesh m = MeshOf(r);
                MeshLineage lineage = m != null ? MeshLineage.FindRecordOf(m, out _) : null;
                if (lineage == null) continue;
                if (lineage.Origin != MeshLineageOrigin.Joined)
                {
                    // A branch of a joined mesh: its source is the joined lineage's first version.
                    Mesh source = string.IsNullOrEmpty(lineage.SourceAssetGuid) || lineage.SourceLocalId == 0 ? null : MeshIdentity.Load(lineage.SourceAssetGuid, lineage.SourceLocalId);   // never Load(guid, 0): the file's first mesh
                    lineage = source != null && MeshPolygons.IsNativeAssetPath(AssetDatabase.GetAssetPath(source)) ? MeshLineage.FindRecordOf(source, out _) : null;
                    if (lineage == null || lineage.Origin != MeshLineageOrigin.Joined) continue;
                }
                AddJoinedInputs(lineage, r.name, inputs, seen);
            }
            return cache[root] = inputs;
        }

        static void AddJoinedInputs(MeshLineage joined, string into, Dictionary<string, string> inputs, HashSet<MeshLineage> seen)
        {
            if (joined == null || !seen.Add(joined) || joined.Versions == null || joined.Versions.Count == 0) return;
            MeshVersionRecord first = joined.Versions[0];
            if (first?.Parents == null) return;
            foreach (MeshVersionLink link in first.Parents)
            {
                if (link == null || string.IsNullOrEmpty(link.MeshGuid)) continue;
                string key = Key(link.MeshGuid, link.LocalId);
                if (!inputs.ContainsKey(key)) inputs[key] = into;
                // A parent that is itself a joined version: its inputs are this Join's too.
                Mesh parent = link.LocalId == 0 ? null : MeshIdentity.Load(link.MeshGuid, link.LocalId);
                if (parent == null || !MeshPolygons.IsNativeAssetPath(AssetDatabase.GetAssetPath(parent))) continue;
                MeshLineage parentLineage = MeshLineage.FindRecordOf(parent, out _);
                if (parentLineage != null && parentLineage.Origin == MeshLineageOrigin.Joined) AddJoinedInputs(parentLineage, into, inputs, seen);
            }
        }

        static string Key(string guid, long local) => guid + ":" + local.ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>The prefab's own mesh for this renderer (the mesh its prefab asset shows there), or null.</summary>
        static Mesh PrefabMeshOf(Renderer renderer)
        {
            Object holder = HolderOf(renderer);
            if (holder == null || !PrefabUtility.IsPartOfPrefabInstance(holder)) return null;
            Object source = PrefabUtility.GetCorrespondingObjectFromSource(holder);
            return source is SkinnedMeshRenderer s ? s.sharedMesh : source is MeshFilter f ? f.sharedMesh : null;
        }

        static void RevertMeshOverride(Object holder)
        {
            var so = new SerializedObject(holder);
            SerializedProperty mesh = so.FindProperty("m_Mesh");
            if (mesh != null && mesh.prefabOverride) PrefabUtility.RevertPropertyOverride(mesh, InteractionMode.UserAction);
        }

        /// <summary>What holds a renderer's mesh: the SkinnedMeshRenderer, or a MeshRenderer's MeshFilter.</summary>
        internal static Object HolderOf(Renderer renderer) =>
            renderer is SkinnedMeshRenderer ? (Object)renderer : renderer != null ? renderer.GetComponent<MeshFilter>() : null;

        /// <summary>The mesh a renderer shows (a MeshRenderer: its MeshFilter's).</summary>
        public static Mesh MeshOf(Renderer renderer)
        {
            if (renderer is SkinnedMeshRenderer smr) return smr.sharedMesh;
            MeshFilter filter = renderer != null ? renderer.GetComponent<MeshFilter>() : null;
            return filter != null ? filter.sharedMesh : null;
        }

        static string[] MasksOn(Mesh mesh)
        {
            if (mesh == null) return null;
            var names = new List<string>();
            foreach (VertexGroupAsset.SerializedGroup g in VertexGroupAsset.Read(mesh).Groups)
                if (g != null && g.Type == VertexGroupType.Mask && !string.IsNullOrEmpty(g.Name)) names.Add(g.Name);
            return names.Count > 0 ? names.ToArray() : null;
        }

        static int MeshesIn(string path)
        {
            int n = 0;
            foreach (Object o in AssetDatabase.LoadAllAssetsAtPath(path)) if (o is Mesh) n++;
            return n;
        }

        static string Name(Mesh mesh) => mesh != null ? mesh.name : "no mesh";

        static string Describe(Mesh mesh)
        {
            string path = AssetDatabase.GetAssetPath(mesh);
            return string.IsNullOrEmpty(path) ? mesh.name : $"{mesh.name} in {Path.GetFileName(path)}";
        }
    }
}
