using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// WHICH OUTFITS A TRANSFER WEARS (2.1.0; the owner: with NEO Panda and AgentKrash both on the avatar, a transfer onto
    /// AgentKrash still had NEO Panda's Shape Changer shape on the body; "It's common for a avatar to have multiple outfit
    /// prefabs sitting on a avatar"). The outfits are the mesh picker's headings (<see cref="MeshPickerGroup"/>: a prefab's
    /// outermost root, or a child of the avatar):
    ///
    /// | Outfit | Counts as | So its Shape Changers |
    /// |---|---|---|
    /// | One with a mesh the transfer writes | Worn, whether it is on or off in the scene now | Count as they would with it worn (its own toggles inside it as they are) |
    /// | Any other, except the source's own | Not worn | Do not count |
    /// | None (a Shape Changer on the avatar itself or an object with no mesh under it) | As the scene has it | Count as Modular Avatar's preview shows them |
    /// </summary>
    public sealed class OutfitScope
    {
        readonly HashSet<Transform> _worn = new HashSet<Transform>();
        readonly HashSet<Transform> _notWorn = new HashSet<Transform>();

        /// <summary>A key for caching: the same outfits worn and not worn give the same key.</summary>
        public string Key { get; private set; } = "";

        public IReadOnlyCollection<Transform> Worn => _worn;
        public IReadOnlyCollection<Transform> NotWorn => _notWorn;

        /// <summary>The scope of a transfer from <paramref name="source"/> onto <paramref name="targets"/>; null without a source or an avatar.</summary>
        public static OutfitScope For(SkinnedMeshRenderer source, IEnumerable<SkinnedMeshRenderer> targets)
        {
            if (source == null) return null;
            GameObject avatar = AvatarRoots.Of(source);
            if (avatar == null) return null;
            var targetSet = new HashSet<SkinnedMeshRenderer>();
            if (targets != null) foreach (SkinnedMeshRenderer t in targets) if (t != null) targetSet.Add(t);
            var scope = new OutfitScope();
            foreach (MeshPickerGroup g in MeshPickerGroup.Build(avatar.transform, source))
            {
                if (g.IsAvatar || g.Top == null || g.Top == avatar.transform) continue;
                bool worn = false;
                foreach (MeshPickerGroup.Entry e in g.Meshes) if (e.Renderer != null && targetSet.Contains(e.Renderer)) { worn = true; break; }
                if (worn) scope._worn.Add(g.Top);
                else if (!source.transform.IsChildOf(g.Top)) scope._notWorn.Add(g.Top);
            }
            var key = new StringBuilder();
            foreach (Transform t in scope._worn) key.Append('+').Append(t.GetInstanceID());
            foreach (Transform t in scope._notWorn) key.Append('-').Append(t.GetInstanceID());
            scope.Key = key.ToString();
            return scope;
        }

        /// <summary>
        /// Whether an object counts as on for this transfer: true at or above a worn outfit's root (the outfit is worn), false at
        /// or under an outfit that is not worn, null where the scene decides (inside a worn outfit, or outside every outfit).
        /// </summary>
        public bool? On(GameObject obj)
        {
            if (obj == null) return null;
            Transform o = obj.transform;
            foreach (Transform w in _worn) if (w != null && w.IsChildOf(o)) return true;
            for (Transform t = o; t != null; t = t.parent) if (_notWorn.Contains(t)) return false;
            return null;
        }
    }
}
