using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// THE OBJECTS OF NEW MESHES BEFORE THE EXIT REVIEW (Docs/24, decision D8). Separate and Copy
    /// Selection to New Mesh give each new mesh an object at once, next to the one it came from, so
    /// it is seen, posed and edited like any other mesh of the session. Until the exit review writes
    /// its mesh the object is provisional:
    ///
    /// | Rule | Why |
    /// |---|---|
    /// | Not saved with the scene: <c>HideFlags.DontSaveInEditor</c> on the object and its components | Nothing reaches the scene file before the review; a scene saved during the session holds no trace of it |
    /// | Active only while a session that has its mesh runs | Ctrl+Z across the Separate hides it; Ctrl+Y shows it again |
    /// | Destroyed when the last session that has it is let go: Discard, a family left as it was, the redo side dropped, scripts reloading | A mesh that was never written leaves nothing behind |
    /// | Made permanent by the exit review that writes its mesh: the flags cleared, the scene marked dirty. Under a prefab instance it is then an added object | The review is the only save path |
    /// | No Unity Undo step, as for every repoint at exit | The owner's choice for 2.0.27: Ctrl+Z after leaving never takes half a save back |
    ///
    /// The renderer copies the source renderer's settings one by one (never <c>CopySerialized</c>,
    /// which would also copy a prefab instance's links): bones, root bone, bounds, quality,
    /// shadows, probes, motion vectors, layers and sorting. Its materials are the slots the new
    /// mesh uses, in source order. The object sits next to the source, under the same parent, with
    /// the same local transform, layer and tag.
    /// </summary>
    internal static class ProvisionalObjects
    {
        sealed class Entry
        {
            public int Holds;
            public bool Kept;
        }

        static readonly Dictionary<GameObject, Entry> _objects = new Dictionary<GameObject, Entry>();

        /// <summary>Provisional objects alive now (tests read it: zero after every session).</summary>
        internal static int Count
        {
            get
            {
                int alive = 0;
                foreach (var item in _objects) if (item.Key != null && !item.Value.Kept) alive++;
                return alive;
            }
        }

        /// <summary>True while <paramref name="go"/> is a provisional object the exit review has not made permanent.</summary>
        internal static bool IsProvisional(GameObject go) => go != null && _objects.TryGetValue(go, out Entry e) && !e.Kept;

        /// <summary>
        /// A new object for a new mesh made from <paramref name="source"/>'s mesh, named
        /// <paramref name="name"/>, with <paramref name="materials"/> as its slots. Inactive and unheld:
        /// the owner that takes it holds it, and the session that runs it shows it.
        /// </summary>
        internal static Renderer Create(Renderer source, string name, Material[] materials)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            var go = new GameObject(name) { hideFlags = HideFlags.DontSaveInEditor };
            go.SetActive(false);
            try
            {
                Transform from = source.transform;
                go.transform.SetParent(from.parent, false);
                go.transform.localPosition = from.localPosition;
                go.transform.localRotation = from.localRotation;
                go.transform.localScale = from.localScale;
                go.transform.SetSiblingIndex(from.GetSiblingIndex() + 1);
                go.layer = source.gameObject.layer;
                if (!source.gameObject.CompareTag("Untagged")) go.tag = source.gameObject.tag;

                Renderer renderer;
                if (source is SkinnedMeshRenderer smr)
                {
                    var copy = go.AddComponent<SkinnedMeshRenderer>();
                    copy.bones = smr.bones;
                    copy.rootBone = smr.rootBone;
                    copy.quality = smr.quality;
                    copy.updateWhenOffscreen = smr.updateWhenOffscreen;
                    copy.skinnedMotionVectors = smr.skinnedMotionVectors;
                    copy.localBounds = smr.localBounds;
                    renderer = copy;
                }
                else
                {
                    go.AddComponent<MeshFilter>();
                    renderer = go.AddComponent<MeshRenderer>();
                    if (source is MeshRenderer mr && renderer is MeshRenderer copy)
                    {
                        copy.additionalVertexStreams = null;
                        copy.receiveGI = mr.receiveGI;
                    }
                }
                renderer.enabled = source.enabled;
                renderer.shadowCastingMode = source.shadowCastingMode;
                renderer.receiveShadows = source.receiveShadows;
                renderer.staticShadowCaster = source.staticShadowCaster;
                renderer.lightProbeUsage = source.lightProbeUsage;
                renderer.reflectionProbeUsage = source.reflectionProbeUsage;
                renderer.probeAnchor = source.probeAnchor;
                renderer.lightProbeProxyVolumeOverride = source.lightProbeProxyVolumeOverride;
                renderer.motionVectorGenerationMode = source.motionVectorGenerationMode;
                renderer.allowOcclusionWhenDynamic = source.allowOcclusionWhenDynamic;
                renderer.renderingLayerMask = source.renderingLayerMask;
                renderer.rendererPriority = source.rendererPriority;
                renderer.sortingLayerID = source.sortingLayerID;
                renderer.sortingOrder = source.sortingOrder;
                renderer.sharedMaterials = materials ?? Array.Empty<Material>();
                foreach (Component c in go.GetComponents<Component>()) c.hideFlags = HideFlags.DontSaveInEditor;
                _objects[go] = new Entry();
                return renderer;
            }
            catch
            {
                Object.DestroyImmediate(go);
                throw;
            }
        }

        /// <summary>One more owner has the object's mesh.</summary>
        internal static void Retain(GameObject go)
        {
            if (go != null && _objects.TryGetValue(go, out Entry e)) e.Holds++;
        }

        /// <summary>One owner less. The last one destroys a provisional object; a kept one stays in the scene.</summary>
        internal static void Release(GameObject go)
        {
            if (go == null) { Sweep(); return; }
            if (!_objects.TryGetValue(go, out Entry e)) return;
            if (--e.Holds > 0) return;
            _objects.Remove(go);
            if (!e.Kept) Object.DestroyImmediate(go);
        }

        /// <summary>An object made for an operation that stopped before an owner took it.</summary>
        internal static void DestroyIfUnheld(GameObject go)
        {
            if (go == null || !_objects.TryGetValue(go, out Entry e) || e.Holds > 0) return;
            _objects.Remove(go);
            if (!e.Kept) Object.DestroyImmediate(go);
        }

        /// <summary>Show or hide a provisional object (the session that has its mesh starts or steps aside). A kept object is the scene's: never touched.</summary>
        internal static void Show(GameObject go, bool shown)
        {
            if (!IsProvisional(go)) return;
            if (go.activeSelf != shown) go.SetActive(shown);
        }

        /// <summary>
        /// The exit review wrote the mesh: the object becomes part of the scene. Its flags are cleared,
        /// it is active, and the scene is marked dirty; no Undo step is recorded.
        /// </summary>
        internal static void Keep(GameObject go)
        {
            if (go == null || !_objects.TryGetValue(go, out Entry e) || e.Kept) return;
            e.Kept = true;
            go.hideFlags = HideFlags.None;
            foreach (Component c in go.GetComponents<Component>()) if (c != null) c.hideFlags = HideFlags.None;
            if (!go.activeSelf) go.SetActive(true);
            EditorUtility.SetDirty(go);
            if (go.scene.IsValid()) EditorSceneManager.MarkSceneDirty(go.scene);
        }

        /// <summary>Entries whose object Unity destroyed (a scene closed) are forgotten.</summary>
        static void Sweep()
        {
            var dead = new List<GameObject>();
            foreach (var item in _objects) if (item.Key == null) dead.Add(item.Key);
            foreach (GameObject go in dead) _objects.Remove(go);
        }
    }
}
