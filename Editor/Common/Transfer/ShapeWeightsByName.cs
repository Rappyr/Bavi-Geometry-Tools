using System;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// A RENDERER'S SHAPE WEIGHTS FOLLOW THE SHAPE'S NAME WHEN ITS MESH CHANGES (2.1.0, found by the review of which shapes
    /// are on during a transfer). A SkinnedMeshRenderer keeps its Inspector weights by position in the shape list, not by
    /// name. A transfer with Override on rebuilds the mesh without the replaced shapes and adds them at the end, so every
    /// shape after a replaced one moves up a place, and the weights stay where they were:
    ///
    ///     before:  [A 0] [Big 0] [Shrink 100]
    ///     after:   [A 0] [Shrink 0] [Big 100]     (by position: Shrink lost its 100, Big took it)
    ///     now:     [A 0] [Shrink 100] [Big 0]     (by name)
    ///
    /// THE ONE FUNCTION (Docs/46, "Shape sliders"): every place that puts a mesh on a user's renderer and may change its
    /// shapes uses it. A name twice on one mesh: the first is read and the first is set, everywhere.
    ///
    /// | Caller | Uses |
    /// |---|---|
    /// | A transfer's write, revert, Restore to Original, Simple Shape Transfer | <see cref="SetMesh(Renderer, Mesh, IReadOnlyDictionary{string, float})"/> |
    /// | Apply again (the renderer goes back to its start mesh first, which drops a shape only the earlier output had) | <see cref="Read"/> before that, carried to the write |
    /// | The Mesh Editor (its own map: a shape keeps its value through Move and Rename) | <see cref="SetMesh(Renderer, Mesh, Func{int, string, float})"/> |
    /// </summary>
    public static class ShapeWeightsByName
    {
        /// <summary>
        /// Put <paramref name="mesh"/> on <paramref name="renderer"/>, each shape keeping the weight its name had; a name
        /// the earlier mesh did not have starts at 0. Record Undo on the renderer before calling, as for the mesh alone.
        /// </summary>
        public static void SetMesh(Renderer renderer, Mesh mesh) => SetMesh(renderer, mesh, (IReadOnlyDictionary<string, float>)null);

        /// <summary>
        /// Put <paramref name="mesh"/> on <paramref name="renderer"/>. Each shape takes the value <paramref name="carried"/>
        /// has for its name, else the value its name has on the renderer now, else 0. A MeshRenderer: its MeshFilter's mesh
        /// (no sliders). Record Undo on what holds the mesh (the SkinnedMeshRenderer, or the MeshFilter) before calling.
        /// </summary>
        public static void SetMesh(Renderer renderer, Mesh mesh, IReadOnlyDictionary<string, float> carried)
        {
            if (renderer == null) return;
            if (!(renderer is SkinnedMeshRenderer smr))
            {
                MeshFilter filter = renderer.GetComponent<MeshFilter>();
                if (filter != null) filter.sharedMesh = mesh;
                return;
            }
            Dictionary<string, float> now = Read(smr);
            SetMesh(smr, mesh, (i, name) =>
                carried != null && carried.TryGetValue(name, out float c) ? c
                : now != null && now.TryGetValue(name, out float w) ? w : 0f);
        }

        /// <summary>
        /// Put <paramref name="mesh"/> on <paramref name="renderer"/>, each shape <c>i</c> taking
        /// <paramref name="valueOf"/>(i, its name): for a caller with its own map (the Mesh Editor's shape ids). A name twice
        /// on the mesh: the first takes the value, the later ones 0.
        /// </summary>
        public static void SetMesh(Renderer renderer, Mesh mesh, Func<int, string, float> valueOf)
        {
            if (renderer == null) return;
            if (!(renderer is SkinnedMeshRenderer smr))
            {
                MeshFilter filter = renderer.GetComponent<MeshFilter>();
                if (filter != null) filter.sharedMesh = mesh;
                return;
            }
            if (smr.sharedMesh != mesh) smr.sharedMesh = mesh;
            if (mesh == null) return;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < mesh.blendShapeCount; i++)
            {
                string name = mesh.GetBlendShapeName(i);
                float weight = seen.Add(name) && valueOf != null ? valueOf(i, name) : 0f;
                if (smr.GetBlendShapeWeight(i) != weight) smr.SetBlendShapeWeight(i, weight);
            }
        }

        /// <summary>The renderer's slider values by shape name (a name twice: the first); null when it has no mesh.</summary>
        public static Dictionary<string, float> Read(SkinnedMeshRenderer renderer)
        {
            Mesh mesh = renderer != null ? renderer.sharedMesh : null;
            if (mesh == null) return null;
            var weights = new Dictionary<string, float>(StringComparer.Ordinal);
            for (int i = 0; i < mesh.blendShapeCount; i++)
            {
                string name = mesh.GetBlendShapeName(i);
                if (!weights.ContainsKey(name)) weights[name] = renderer.GetBlendShapeWeight(i);   // a name twice: the first
            }
            return weights;
        }
    }
}
