using UnityEditor;
using UnityEngine;

namespace BaviGeometry.SimpleTransfer
{
    /// <summary>
    /// A source or target as the user picked it: a mesh asset, a renderer, a mesh filter or a
    /// scene object. Resolves to the <see cref="Mesh"/> to read and, when there is one, the
    /// renderer that shows it.
    /// </summary>
    public sealed class MeshInput
    {
        public readonly Object Picked;
        public readonly Mesh Mesh;
        public readonly Renderer Renderer;
        /// <summary>Why the pick cannot be used, or null.</summary>
        public readonly string Problem;

        MeshInput(Object picked, Mesh mesh, Renderer renderer, string problem)
        {
            Picked = picked;
            Mesh = mesh;
            Renderer = renderer;
            Problem = problem;
        }

        public bool IsEmpty => Picked == null;
        public bool IsUsable => Mesh != null && Problem == null && CanRead(Mesh);
        /// <summary>The mesh exists but its data cannot be read now (Read/Write off, outside edit mode or not an asset).</summary>
        public bool NeedsReadWrite => Mesh != null && Problem == null && !CanRead(Mesh);
        /// <summary>The unreadable mesh comes from a model file, whose import settings can turn Read/Write on.</summary>
        public bool FromModelFile => Mesh != null && AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(Mesh)) is ModelImporter;

        /// <summary>
        /// In edit mode the editor keeps the data of mesh assets even with Read/Write off; a mesh
        /// made in memory whose data was released, or any unreadable mesh in play mode, cannot be read.
        /// </summary>
        public static bool CanRead(Mesh mesh) =>
            mesh != null && (mesh.isReadable || (!Application.isPlaying && EditorUtility.IsPersistent(mesh)));

        public static MeshInput From(Object picked)
        {
            switch (picked)
            {
                case null:
                    return new MeshInput(null, null, null, null);
                case Mesh mesh:
                    return new MeshInput(picked, mesh, null, null);
                case SkinnedMeshRenderer skinned:
                    return WithMesh(picked, skinned.sharedMesh, skinned);
                case MeshRenderer plain:
                    var filter = plain.GetComponent<MeshFilter>();
                    return WithMesh(picked, filter != null ? filter.sharedMesh : null, plain);
                case MeshFilter meshFilter:
                    return WithMesh(picked, meshFilter.sharedMesh, meshFilter.GetComponent<MeshRenderer>());
                case GameObject go:
                    var skinnedOnObject = go.GetComponent<SkinnedMeshRenderer>();
                    if (skinnedOnObject != null) return WithMesh(picked, skinnedOnObject.sharedMesh, skinnedOnObject);
                    var filterOnObject = go.GetComponent<MeshFilter>();
                    if (filterOnObject != null) return WithMesh(picked, filterOnObject.sharedMesh, go.GetComponent<MeshRenderer>());
                    return new MeshInput(picked, null, null, $"'{go.name}' has no mesh renderer.");
                default:
                    return new MeshInput(picked, null, null, $"A {picked.GetType().Name} is not a mesh or a renderer.");
            }
        }

        static MeshInput WithMesh(Object picked, Mesh mesh, Renderer renderer) =>
            new MeshInput(picked, mesh, renderer, mesh == null ? "The renderer has no mesh." : null);

        /// <summary>A short line such as "Mesh asset · Trousers_v7.mesh" or "Scene renderer · Trousers".</summary>
        public string Describe()
        {
            if (Mesh == null) return Problem ?? "";
            string path = AssetDatabase.GetAssetPath(Mesh);
            string file = string.IsNullOrEmpty(path) ? "not saved as an asset" : System.IO.Path.GetFileName(path);
            return Renderer != null
                ? $"{(Renderer is SkinnedMeshRenderer ? "Skinned renderer" : "Mesh renderer")} '{Renderer.name}' · {file}"
                : $"Mesh asset · {file}";
        }
    }
}
