using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// ONE READ OF A SKINNED RENDERER'S BONES AND ITS MESH'S BIND POSES PER DISPLAY PASS (Docs/34,
    /// stage S3; SpeedPaths.CachedRendererArrays).
    ///
    /// <c>smr.bones</c> and <c>mesh.bindposes</c> each hand back a fresh array on every read, and a
    /// display pass read them up to five times per mesh: the mesh's frame
    /// (MeshEditorSession.ComputeMeshToWorldMatrix) read both, the provider's bone hash read the
    /// bones, and its bone matrices read both again (59 KB an event on five 80k meshes). A pass now
    /// reads the bones once and the bind poses into a reused list (<see cref="Mesh.GetBindposes"/>,
    /// no allocation), and the frame, the hash and the matrices share them.
    ///
    /// WHY IT IS THE SAME RESULT. The reads are made at the start of one pass and used inside that
    /// pass only. Nothing in a pass assigns a renderer's bones or a mesh's bind poses (the Mesh
    /// Editor assigns them only in a topology operation, which starts a new set), so every read the
    /// pass used to make returned the same array contents as this one. Nothing is kept from one
    /// pass to the next (the pass ends with <see cref="Release"/>): the bones are read again by the
    /// next pass, so a bone list Unity's undo or a script changes between events is seen as before.
    /// The bone matrices themselves are never cached here; every reader still asks each bone's
    /// transform for its matrix, so a bone moved between events is seen as before too.
    ///
    /// Main thread only, like the passes that fill it. One instance per renderer, reused.
    /// </summary>
    internal sealed class RendererReads
    {
        /// <summary>The renderer's bones, read this pass.</summary>
        internal Transform[] Bones;

        /// <summary>The bind poses of <see cref="BindposesOf"/>, read this pass into a reused list.</summary>
        internal readonly List<Matrix4x4> Bindposes = new List<Matrix4x4>();

        /// <summary>The mesh whose bind poses <see cref="Bindposes"/> holds (null: none read).</summary>
        internal Mesh BindposesOf;

        /// <summary>Read <paramref name="smr"/>'s bones and <paramref name="mesh"/>'s bind poses for this pass.</summary>
        internal void Read(SkinnedMeshRenderer smr, Mesh mesh)
        {
            Bones = smr != null ? smr.bones : null;
            Bindposes.Clear();
            BindposesOf = mesh;
            if (mesh != null) mesh.GetBindposes(Bindposes);
        }

        /// <summary>The bind poses of <paramref name="mesh"/> as a pass reads them: these when they are that mesh's, else null (the caller reads its own).</summary>
        internal List<Matrix4x4> BindposesFor(Mesh mesh) => mesh != null && ReferenceEquals(mesh, BindposesOf) ? Bindposes : null;

        /// <summary>Nothing of the last pass kept: the bones and the mesh let go.</summary>
        internal void Release()
        {
            Bones = null;
            Bindposes.Clear();
            BindposesOf = null;
        }
    }
}
