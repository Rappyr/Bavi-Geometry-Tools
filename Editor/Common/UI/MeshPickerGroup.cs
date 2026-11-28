using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// ONE HEADING OF THE MESH PICKER (2.0.112, the owner: the picker "looks at all meshes in the scene, it isn't Avatar
    /// specific and doesn't sort it by prefab"). <see cref="Build"/> sorts an avatar's skinned meshes by where they sit:
    ///
    /// | A mesh that is | Is listed under |
    /// |---|---|
    /// | inside a prefab instance below the avatar (an outfit, an accessory on a bone) | the outermost such prefab's root |
    /// | deeper than a child of the avatar, in no prefab of its own | that child of the avatar |
    /// | a child of the avatar, in no prefab of its own (Body, Hair of the avatar's model) | the avatar itself, first |
    ///
    /// The owner picked this layout (one heading per object, the meshes under it) over a full hierarchy tree. A mesh
    /// deeper than its heading's child keeps the objects between them as its <see cref="Entry.Path"/>.
    /// </summary>
    public sealed class MeshPickerGroup
    {
        /// <summary>One skinned mesh under a heading.</summary>
        public sealed class Entry
        {
            public SkinnedMeshRenderer Renderer;
            public string Name;
            /// <summary>The objects between the heading and the mesh ("Armature/Hips"), or empty.</summary>
            public string Path;
            public int VertexCount;
            /// <summary>Tagged EditorOnly: the build skips it, so it is listed but cannot be picked.</summary>
            public bool EditorOnly;
        }

        /// <summary>The heading's object: a prefab's root, a child of the avatar, or the avatar itself.</summary>
        public Transform Top;
        public string Name;
        /// <summary>The heading's object is the root of a prefab instance.</summary>
        public bool IsPrefab;
        /// <summary>The avatar's own meshes (its direct children in no prefab of their own).</summary>
        public bool IsAvatar;
        public readonly List<Entry> Meshes = new List<Entry>();

        /// <summary>
        /// Every skinned mesh under <paramref name="avatar"/> with vertices, except <paramref name="exclude"/> (the
        /// source), sorted into headings in the Hierarchy's order, the avatar's own first. <paramref name="recordedPrefabRoots"/>:
        /// objects that count as prefab roots although they are none now (the upload's copy of an avatar, whose outfits were
        /// recorded before it was made).
        /// </summary>
        public static List<MeshPickerGroup> Build(Transform avatar, SkinnedMeshRenderer exclude, ICollection<Transform> recordedPrefabRoots = null)
        {
            var groups = new List<MeshPickerGroup>();
            if (avatar == null) return groups;
            var byTop = new Dictionary<Transform, MeshPickerGroup>();
            MeshPickerGroup own = null;
            var chain = new List<Transform>();
            foreach (SkinnedMeshRenderer smr in avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (smr == null || smr == exclude || smr.sharedMesh == null || smr.sharedMesh.vertexCount == 0) continue;
                // The objects from the mesh up to the avatar's child, the mesh first.
                chain.Clear();
                for (Transform t = smr.transform; t != null && t != avatar; t = t.parent) chain.Add(t);   // empty: on the avatar itself

                int topAt = -1;
                for (int i = chain.Count - 1; i >= 0; i--)
                    if (PrefabUtility.IsAnyPrefabInstanceRoot(chain[i].gameObject)
                        || (recordedPrefabRoots != null && recordedPrefabRoots.Contains(chain[i]))) { topAt = i; break; }
                bool prefab = topAt >= 0;
                if (!prefab && chain.Count >= 2) topAt = chain.Count - 1;

                MeshPickerGroup group;
                int pathFrom;   // the chain's index just below the heading
                if (topAt < 0)
                {
                    group = own ??= new MeshPickerGroup { Top = avatar, Name = avatar.name, IsAvatar = true };
                    pathFrom = chain.Count - 1;
                }
                else
                {
                    Transform top = chain[topAt];
                    if (!byTop.TryGetValue(top, out group))
                    {
                        group = new MeshPickerGroup { Top = top, Name = top.name, IsPrefab = prefab };
                        byTop[top] = group;
                        groups.Add(group);
                    }
                    pathFrom = topAt - 1;
                }

                var path = new StringBuilder();
                for (int i = pathFrom; i >= 1; i--)
                {
                    if (path.Length > 0) path.Append('/');
                    path.Append(chain[i].name);
                }
                group.Meshes.Add(new Entry
                {
                    Renderer = smr,
                    Name = smr.gameObject.name,
                    Path = path.ToString(),
                    VertexCount = smr.sharedMesh.vertexCount,
                    EditorOnly = smr.gameObject.CompareTag("EditorOnly"),
                });
            }
            if (own != null) groups.Insert(0, own);
            return groups;
        }
    }
}
