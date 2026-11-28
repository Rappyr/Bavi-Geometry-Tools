using System;

namespace BaviGeometry.Common
{
    /// <summary>
    /// ONE MODEL OF AN FBX FILE THAT UNITY MAKES A MESH FROM (Docs/25, step L1): the model, and
    /// the geometry that holds its points and polygons.
    ///
    /// | Rule | Why |
    /// |---|---|
    /// | <see cref="Name"/> is the MODEL's name | Unity names the Mesh after the model; the geometry's name is never used (the body FBX: model <c>Milltina_body</c>, geometry <c>Plane.017</c>) |
    /// | Several models can share a name | Unity then makes several meshes with that name; <see cref="ModelId"/> tells them apart |
    /// | The geometry is the FIRST mesh geometry connected to the model (an "OO" connection) | Unity uses the first and ignores the rest |
    /// | One geometry can serve two models | Unity makes one Mesh for both, named after the first of them in OBJECT order, even when the other is connected first (measured); the two entries share one <see cref="PolygonMesh"/> |
    /// | Only geometries of subclass "Mesh" count | "Shape" geometries are blendshape deltas, not meshes |
    ///
    /// NAMES UNITY REWRITES. Names are decoded as UTF-8; bytes that are not UTF-8 become U+FFFD.
    /// Unity decodes them differently, and also rewrites control characters (measured on 40 byte
    /// patterns, review of step L1). For such a model Unity's mesh name is NOT <see cref="Name"/>,
    /// and <see cref="NameIsExact"/> says so:
    ///
    /// | Bytes of the model's name | Unity's mesh name | <see cref="Name"/> |
    /// |---|---|---|
    /// | Valid UTF-8 (CJK, emoji, a space, U+007F, U+0080 to U+009F, U+00A0, U+FDD0, U+10FFFF) | the same | the same |
    /// | A control character U+0001 to U+001F (a tab too) | <c>_</c> | the character |
    /// | A byte that starts nothing, a cut sequence followed by more bytes, an overlong form, a surrogate | one <c>_</c> per byte (<c>E5 B9 'Z'</c> → <c>__Z</c>) | U+FFFD |
    /// | U+FFFD, U+FFFE or U+FFFF written out in UTF-8 | <c>___</c> | U+FFFD, U+FFFE, U+FFFF |
    /// | The name ends inside a character after one or more of its continuation bytes (<c>E5 B9</c>), or holds a code point above U+10FFFF | Unity 2022: empty, the whole name is dropped. Unity 6000.0: a rewritten name (<c>E5 B9</c> → <c>_¹</c>, <c>F4 90 80 80</c> → two lone surrogates; measured 2026-11-19) | U+FFFD |
    ///
    /// No model name in the project's 14 FBX files has such bytes. A caller looks a Unity mesh up
    /// with <see cref="FbxDocument.MeshModelsForUnityMesh"/>, which falls back to these models
    /// and leaves the choice to the counts.
    /// </summary>
    public sealed class FbxMeshModel
    {
        readonly Lazy<FbxPolygonMesh> _mesh;

        /// <summary>
        /// True when Unity names the Mesh exactly <see cref="Name"/>: the name holds no control
        /// character below U+0020 and none of U+FFFD (bytes that are not UTF-8), U+FFFE or U+FFFF,
        /// all of which Unity rewrites (class summary).
        /// </summary>
        public bool NameIsExact { get; }

        static bool UnityKeeps(string name)
        {
            foreach (char c in name)
                if (c < ' ' || c >= '�') return false;
            return true;
        }

        /// <summary>The model's FBX object id. Stable only while the file is not exported again.</summary>
        public long ModelId { get; }
        /// <summary>The model's name: the name Unity gives the Mesh when <see cref="NameIsExact"/>.</summary>
        public string Name { get; }
        public FbxNode ModelNode { get; }

        /// <summary>The geometry's FBX object id.</summary>
        public long GeometryId { get; }
        /// <summary>The geometry's own name; Unity does not use it.</summary>
        public string GeometryName { get; }
        public FbxNode GeometryNode { get; }

        public FbxMeshModel(long modelId, string name, FbxNode modelNode, long geometryId, string geometryName, FbxNode geometryNode, Lazy<FbxPolygonMesh> mesh)
        {
            ModelId = modelId;
            Name = name ?? "";
            NameIsExact = UnityKeeps(Name);
            ModelNode = modelNode;
            GeometryId = geometryId;
            GeometryName = geometryName ?? "";
            GeometryNode = geometryNode;
            _mesh = mesh ?? throw new ArgumentNullException(nameof(mesh));
        }

        /// <summary>
        /// The geometry's points and polygons, read on first use and shared by every model that
        /// uses the geometry. Throws <see cref="FbxFormatException"/> when the geometry's arrays break
        /// the format (each time it is asked).
        /// </summary>
        public FbxPolygonMesh PolygonMesh => _mesh.Value;

        public override string ToString() => $"Model '{Name}' ({ModelId}), geometry '{GeometryName}' ({GeometryId})";
    }
}
