using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.Shapes;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    public sealed partial class MeshEditSet
    {
        public bool IsAttached { get; private set; }

        /// <summary>
        /// Renderer weight given on exit to shapes created this session and present on the mesh
        /// the renderer ends on. 0 leaves them off. Shapes that existed at entry keep the value
        /// they had then, including after a rename.
        /// </summary>
        public float NewShapeExitWeight = 100f;

        /// <summary>
        /// Publish the gathered set only after every owner passes validation. A failure
        /// restores original assignments and values and releases this set's lock.
        /// </summary>
        public void Attach(bool zeroNativeShapeWeights = true) => Attach(zeroNativeShapeWeights, switching: false);

        /// <summary>
        /// <paramref name="switching"/>: the set takes over renderers another session of the same
        /// chain shows right now (a topology operation, Ctrl+Z or Ctrl+Y across one, Docs/24), so
        /// they are not expected to show the asset.
        /// </summary>
        internal void Attach(bool zeroNativeShapeWeights, bool switching)
        {
            if (IsAttached) return;
            if (_owners.Count == 0) throw new ObjectDisposedException(nameof(MeshEditSet));
            if (EditSessionLock.IsActive) throw new InvalidOperationException("Another mesh editing set is already attached.");
            foreach (var owner in _owners)
            {
                if (owner.Renderer == null || owner.WorkingMesh == null || (!switching && GetMesh(owner.Renderer) != owner.SourceMesh))
                    throw new InvalidOperationException("An editing mesh changed or disappeared before entry. Gather the set again.");
            }
            IsAttached = true;
            try
            {
                foreach (var owner in _owners)
                {
                    if (owner.IsNew) ProvisionalObjects.Show(owner.Renderer.gameObject, true);
                    // Two copies of one surface would fight on screen and in picking (Docs/24, D10):
                    // a Join's inputs are hidden while its result is edited. Not saved with the scene.
                    foreach (Renderer joined in owner.JoinedFrom) if (joined != null) joined.forceRenderingOff = true;
                    EditSessionLock.Include(owner.Renderer, () => owner.WorkingMesh);
                    SetMesh(owner.Renderer, owner.WorkingMesh);
                    if (zeroNativeShapeWeights && owner.Renderer is SkinnedMeshRenderer smr)
                        for (int i = 0; i < owner.WorkingMesh.blendShapeCount; i++) smr.SetBlendShapeWeight(i, 0);
                }
                HookSceneSaveGuard();
            }
            catch
            {
                Detach();
                throw;
            }
        }

        /// <summary>Restore each owner's saved/source mesh and original preview values.</summary>
        public void Detach()
        {
            if (!IsAttached) return;
            // A scene save still under way gives its renderers back first, so the loop below
            // starts from the session's own state.
            RestoreAfterSceneSave(null);
            try
            {
                foreach (var owner in _owners)
                {
                    if (owner.Renderer == null) continue;
                    // Identity, never the topology base: an in-memory mesh must not stay on a
                    // renderer after the session (Docs/24, rule 12).
                    Mesh target = owner.SavedMesh != null ? owner.SavedMesh : owner.OriginMesh;
                    GiveBack(owner, target);
                    if (target != null && target == owner.SavedMesh)
                    {
                        // A new mesh written by the exit review: its object becomes part of the scene.
                        if (owner.IsNew) ProvisionalObjects.Keep(owner.Renderer.gameObject);
                        KeepInTheScene(owner.Renderer);
                        // A Join written: its inputs' renderers are switched off (kept, never deleted or
                        // deactivated, so what hangs under them, such as PhysBones, keeps working).
                        foreach (Renderer joined in owner.JoinedFrom)
                        {
                            if (joined == null) continue;
                            joined.forceRenderingOff = false;
                            joined.enabled = false;
                            if (PrefabUtility.IsPartOfPrefabInstance(joined)) PrefabUtility.RecordPrefabInstancePropertyModifications(joined);
                            EditorUtility.SetDirty(joined);
                            if (joined.gameObject.scene.IsValid()) EditorSceneManager.MarkSceneDirty(joined.gameObject.scene);
                        }
                    }
                    // A new mesh never written (Discard, its family left as it was) shows nothing, and
                    // its provisional object goes with the last session that has it.
                    else if (owner.IsNew) ProvisionalObjects.Show(owner.Renderer.gameObject, false);
                    // A Join not written: its inputs are seen again, untouched.
                    if (target == null || target != owner.SavedMesh)
                        foreach (Renderer joined in owner.JoinedFrom) if (joined != null) joined.forceRenderingOff = false;
                }
            }
            finally
            {
                UnhookSceneSaveGuard();
                IsAttached = false;
                EditSessionLock.Release();
            }
        }

        // A saved mesh is exactly the last saved baseline, so its shape names map to identities.
        static Dictionary<string, ShapeId> SavedShapeIds(MeshEditOwner owner)
        {
            if (owner.Baseline == null) return null;
            var ids = new Dictionary<string, ShapeId>(StringComparer.Ordinal);
            foreach (var entry in owner.Baseline.Entries)
                if (!ids.ContainsKey(entry.Name)) ids.Add(entry.Name, entry.Id);
            return ids;
        }

        /// <summary>
        /// <paramref name="owner"/>'s renderer back on <paramref name="target"/> with the sliders leaving gives: a saved
        /// version's shapes by the session's shape ids (a shape keeps its value through Move and Rename), the rest by name
        /// (<see cref="ExitWeight"/>). The one way out: leaving, a scene save, and a Join's inputs leaving the set (2.1.0,
        /// Docs/46: they kept the zeros the session had set).
        /// </summary>
        internal void GiveBack(MeshEditOwner owner, Mesh target)
        {
            if (owner?.Renderer == null) return;
            var savedIds = target != null && target == owner.SavedMesh ? SavedShapeIds(owner) : null;
            ShapeWeightsByName.SetMesh(owner.Renderer, target, (i, name) => ExitWeight(owner, name, savedIds));
        }

        float ExitWeight(MeshEditOwner owner, string name, Dictionary<string, ShapeId> savedIds)
        {
            if (savedIds != null && savedIds.TryGetValue(name, out ShapeId id))
                return owner.OriginalPreview.TryGetValue(id, out float original) ? original : NewShapeExitWeight;
            if (owner.OriginalShapeWeights.TryGetValue(name, out float byName)) return byName;
            // Only a saved mesh can carry a shape the source did not have.
            return savedIds != null ? NewShapeExitWeight : 0f;
        }

        /// <summary>
        /// The renderer now shows a saved version: make the scene keep it. A script's change to a
        /// prefab instance is kept only when it is recorded as an override; without the record the
        /// instance showed the new mesh until the scene was reloaded, then the old one again. The
        /// record takes the mesh and the exit's shape weights. No Undo step is added: the owner did
        /// not want Ctrl+Z after leaving to put the old mesh back unnoticed (2026-10-09). A
        /// session left without saving restores what the scene already holds, so it records nothing.
        /// </summary>
        static void KeepInTheScene(Renderer renderer)
        {
            UnityEngine.Object holder = renderer is SkinnedMeshRenderer ? (UnityEngine.Object)renderer : renderer.GetComponent<MeshFilter>();
            if (holder == null) return;
            if (PrefabUtility.IsPartOfPrefabInstance(holder)) PrefabUtility.RecordPrefabInstancePropertyModifications(holder);
            EditorUtility.SetDirty(holder);
            if (renderer.gameObject.scene.IsValid()) EditorSceneManager.MarkSceneDirty(renderer.gameObject.scene);
        }

        // ── The scene-save guard (Docs/24, phase 1) ──────────────────────────────────

        /// <summary>One renderer handed its origin mesh for a scene save, and what to give back after.</summary>
        sealed class SceneSaveSwap
        {
            public Renderer Renderer;
            public UnityEngine.SceneManagement.Scene Scene;
            public Mesh Working;
            public float[] Weights;
        }

        readonly List<SceneSaveSwap> _sceneSaveSwaps = new List<SceneSaveSwap>();
        bool _sceneSaveGuardHooked;

        /// <summary>The renderers holding the origin mesh for a scene save right now (tests read it).</summary>
        internal int SceneSaveSwapCount => _sceneSaveSwaps.Count;

        /// <summary>
        /// THE SCENE-SAVE GUARD. A scene saved during a session would keep each renderer's working
        /// mesh: Unity writes a mesh that is not an asset INTO the scene file, so the scene would
        /// hold an unversioned "(Editing)" mesh, with the session's edits and, after a topology
        /// edit, its cut. So for the save each renderer gets the mesh the session would leave it
        /// with (the version saved this session, or the mesh it had at entry) and that mesh's exit
        /// shape weights; right after the save the working mesh and the session's weights come back
        /// and the session goes on unchanged.
        ///
        /// | Moment | What happens |
        /// |---|---|
        /// | <c>EditorSceneManager.sceneSaving</c> | Each renderer of that scene that shows its working mesh gets its origin mesh and exit weights |
        /// | <c>sceneSaved</c> | That scene's renderers get the working mesh and the session's weights back |
        /// | <c>PrefabStage.prefabSaving</c> and <c>prefabSaved</c> | The same for a session in Prefab Mode: Unity saves a prefab stage without <c>sceneSaving</c>, and a mesh that is not an asset is written into the prefab as no mesh at all, so the prefab lost its mesh at every save, auto-save included (measured; review of 2026-10-10) |
        /// | The next editor update | Anything a failed save left swapped comes back (a failed save raises no <c>sceneSaved</c>) |
        /// | <see cref="Detach"/> | Gives back first, then leaves as always |
        ///
        /// Nothing is recorded: no Undo step and no prefab override, as for a working mesh.
        /// </summary>
        void HookSceneSaveGuard()
        {
            if (_sceneSaveGuardHooked) return;
            EditorSceneManager.sceneSaving += OnSceneSaving;
            EditorSceneManager.sceneSaved += OnSceneSaved;
            PrefabStage.prefabSaving += OnPrefabSaving;
            PrefabStage.prefabSaved += OnPrefabSaved;
            _sceneSaveGuardHooked = true;
        }

        void UnhookSceneSaveGuard()
        {
            if (!_sceneSaveGuardHooked) return;
            EditorSceneManager.sceneSaving -= OnSceneSaving;
            EditorSceneManager.sceneSaved -= OnSceneSaved;
            PrefabStage.prefabSaving -= OnPrefabSaving;
            PrefabStage.prefabSaved -= OnPrefabSaved;
            EditorApplication.delayCall -= RestoreAfterFailedSceneSave;
            _sceneSaveGuardHooked = false;
            RestoreAfterSceneSave(null);
        }

        void OnSceneSaving(UnityEngine.SceneManagement.Scene scene, string path)
        {
            if (!IsAttached) return;
            bool swapped = false;
            foreach (var owner in _owners)
            {
                Renderer renderer = owner.Renderer;
                if (renderer == null || renderer.gameObject.scene != scene) continue;
                if (GetMesh(renderer) != owner.WorkingMesh) continue;
                // A provisional object is not written with the scene at all (ProvisionalObjects).
                if (ProvisionalObjects.IsProvisional(renderer.gameObject)) continue;
                var swap = new SceneSaveSwap { Renderer = renderer, Scene = scene, Working = owner.WorkingMesh };
                Mesh origin = owner.SavedMesh != null ? owner.SavedMesh : owner.OriginMesh;
                var smr = renderer as SkinnedMeshRenderer;
                if (smr != null && owner.WorkingMesh != null)
                {
                    swap.Weights = new float[owner.WorkingMesh.blendShapeCount];
                    for (int i = 0; i < swap.Weights.Length; i++) swap.Weights[i] = smr.GetBlendShapeWeight(i);
                }
                GiveBack(owner, origin);
                _sceneSaveSwaps.Add(swap);
                swapped = true;
            }
            if (swapped)
            {
                EditorApplication.delayCall -= RestoreAfterFailedSceneSave;
                EditorApplication.delayCall += RestoreAfterFailedSceneSave;
            }
        }

        void OnSceneSaved(UnityEngine.SceneManagement.Scene scene) => RestoreAfterSceneSave(scene);

        // A prefab stage's contents live in the stage's own scene: the renderers of that scene are the ones saved.
        void OnPrefabSaving(GameObject root)
        {
            if (root != null) OnSceneSaving(root.scene, null);
        }

        void OnPrefabSaved(GameObject root)
        {
            if (root != null) RestoreAfterSceneSave(root.scene);
        }

        /// <summary>
        /// After Unity's Undo or Redo: each renderer of this attached set that no longer shows its
        /// working mesh gets it back, with every shape weight at zero, and its name is returned. Unity's
        /// history can hold a change made to the renderer before the session (a transfer pointing it at
        /// a new mesh, say); undoing it during the session put the old mesh on the renderer while the
        /// session went on editing and drawing its own (the owner's report on 2.0.30: "it managed to
        /// undo to the previous mesh but seemed like it lingered"). A renderer handed its origin for a
        /// scene save is left alone.
        /// </summary>
        internal List<string> KeepWorkingMeshesAfterUnityUndo()
        {
            var names = new List<string>();
            if (!IsAttached) return names;
            foreach (var owner in _owners)
            {
                // S3: Unity's history may have touched what the working mesh holds; the next
                // scatter uploads every mesh rather than trust its record of the last upload.
                owner.ForgetUpload();
                Renderer renderer = owner.Renderer;
                if (renderer == null || owner.WorkingMesh == null || GetMesh(renderer) == owner.WorkingMesh) continue;
                bool swapped = false;
                foreach (SceneSaveSwap swap in _sceneSaveSwaps) if (swap.Renderer == renderer) swapped = true;
                if (swapped) continue;
                SetMesh(renderer, owner.WorkingMesh);
                if (renderer is SkinnedMeshRenderer smr)
                    for (int i = 0; i < owner.WorkingMesh.blendShapeCount; i++) smr.SetBlendShapeWeight(i, 0f);
                names.Add(renderer.name);
            }
            return names;
        }

        void RestoreAfterFailedSceneSave() => RestoreAfterSceneSave(null);

        /// <summary>Give the working mesh and the session's weights back: to the renderers of <paramref name="scene"/>, or to all when null.</summary>
        void RestoreAfterSceneSave(UnityEngine.SceneManagement.Scene? scene)
        {
            for (int k = _sceneSaveSwaps.Count - 1; k >= 0; k--)
            {
                SceneSaveSwap swap = _sceneSaveSwaps[k];
                if (scene.HasValue && swap.Scene != scene.Value) continue;
                _sceneSaveSwaps.RemoveAt(k);
                if (swap.Renderer == null) continue;
                SetMesh(swap.Renderer, swap.Working);
                if (swap.Renderer is SkinnedMeshRenderer smr && swap.Weights != null)
                    for (int i = 0; i < swap.Weights.Length; i++) smr.SetBlendShapeWeight(i, swap.Weights[i]);
            }
        }

        static void SetMesh(Renderer renderer, Mesh mesh)
        {
            if (renderer is SkinnedMeshRenderer smr) smr.sharedMesh = mesh;
            else
            {
                var filter = renderer.GetComponent<MeshFilter>();
                if (filter != null) filter.sharedMesh = mesh;
            }
        }
    }
}
