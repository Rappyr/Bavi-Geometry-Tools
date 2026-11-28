using System;
using System.Collections.Generic;

namespace BaviGeometry.Common
{
    /// <summary>
    /// A READ FBX FILE (Docs/25, step L1): its version, its top-level nodes, the scene settings
    /// that decide Unity's import transform, and the mesh models Unity makes meshes from.
    ///
    /// GLOBAL SETTINGS. Read from <c>GlobalSettings/Properties70</c>; a value the file leaves out
    /// takes the FBX default, which is also what Unity uses (a file without them imports as
    /// centimetres, Y up).
    ///
    /// | Property | FBX default | What it means |
    /// |---|---|---|
    /// | <see cref="UnitScaleFactor"/> | 1 | Centimetres per file unit (Blender writes 100, so a file unit is 1 m) |
    /// | <see cref="UpAxis"/>, <see cref="UpAxisSign"/> | 1, +1 | The file's up direction: axis 0, 1 or 2 (X, Y, Z) and its sign |
    /// | <see cref="FrontAxis"/>, <see cref="FrontAxisSign"/> | 2, +1 | The file's front direction |
    /// | <see cref="CoordAxis"/>, <see cref="CoordAxisSign"/> | 0, +1 | The file's right direction |
    ///
    /// They change the vertices only with Unity's Bake Axis Conversion (<see cref="FbxImportTransform"/>).
    ///
    /// MESH MODELS. Unity makes one Mesh per Model that has a mesh geometry, and names it after
    /// the MODEL, not the geometry (measured, report section 1.4). <see cref="MeshModels"/> lists
    /// them in the file's object order; see <see cref="FbxMeshModel"/> for the linking rules.
    /// Built once, when the document is made; the polygons of each geometry are read on first use.
    /// </summary>
    public sealed class FbxDocument
    {
        /// <summary>The file's version: 7100 to 7700 (7.1 to 7.7).</summary>
        public int Version { get; }
        public bool IsBinary { get; }
        public IReadOnlyList<FbxNode> Nodes { get; }

        public double UnitScaleFactor { get; } = 1.0;
        public int UpAxis { get; } = 1;
        public int UpAxisSign { get; } = 1;
        public int FrontAxis { get; } = 2;
        public int FrontAxisSign { get; } = 1;
        public int CoordAxis { get; } = 0;
        public int CoordAxisSign { get; } = 1;

        public IReadOnlyList<FbxMeshModel> MeshModels { get; }

        public FbxDocument(int version, bool isBinary, IReadOnlyList<FbxNode> nodes)
        {
            Version = version;
            IsBinary = isBinary;
            Nodes = nodes ?? throw new ArgumentNullException(nameof(nodes));

            var settings = Node("GlobalSettings")?.Child("Properties70");
            if (settings != null)
            {
                foreach (var p in settings.ChildrenNamed("P"))
                {
                    if (p.Properties.Count < 5 || !(p.Properties[0] is string key)) continue;
                    switch (key)
                    {
                        case "UnitScaleFactor": UnitScaleFactor = p.GetDouble(4); break;
                        case "UpAxis": UpAxis = p.GetInt(4); break;
                        case "UpAxisSign": UpAxisSign = p.GetInt(4); break;
                        case "FrontAxis": FrontAxis = p.GetInt(4); break;
                        case "FrontAxisSign": FrontAxisSign = p.GetInt(4); break;
                        case "CoordAxis": CoordAxis = p.GetInt(4); break;
                        case "CoordAxisSign": CoordAxisSign = p.GetInt(4); break;
                    }
                }
            }
            MeshModels = FindMeshModels();
        }

        /// <summary>The first top-level node with this name, or null.</summary>
        public FbxNode Node(string name)
        {
            for (int i = 0; i < Nodes.Count; i++)
                if (Nodes[i].Name == name) return Nodes[i];
            return null;
        }

        /// <summary>Every mesh model with this name. Several models can share a name; the caller tells them apart (by counts) or refuses.</summary>
        public List<FbxMeshModel> MeshModelsNamed(string name)
        {
            var found = new List<FbxMeshModel>();
            foreach (var m in MeshModels)
                if (m.Name == name) found.Add(m);
            return found;
        }

        /// <summary>
        /// The mesh models a Unity Mesh of this name can come from: those whose name Unity keeps
        /// (<see cref="FbxMeshModel.NameIsExact"/>) and equals it; when there are none, every model
        /// whose name Unity rewrites (bytes that are not UTF-8, control characters; <see cref="FbxMeshModel"/>). The
        /// caller tells candidates apart by counts, or refuses.
        /// </summary>
        public List<FbxMeshModel> MeshModelsForUnityMesh(string unityMeshName)
        {
            var found = new List<FbxMeshModel>();
            foreach (var m in MeshModels)
                if (m.NameIsExact && m.Name == unityMeshName) found.Add(m);
            if (found.Count > 0) return found;
            foreach (var m in MeshModels)
                if (!m.NameIsExact) found.Add(m);
            return found;
        }

        /// <summary>
        /// The object's name from its name property: binary files write <c>Name\x00\x01Class</c>,
        /// ASCII files <c>Class::Name</c>. A name without either form is returned as it is.
        /// </summary>
        public static string ObjectName(string nameProperty, bool isBinary)
        {
            if (nameProperty == null) return "";
            if (isBinary)
            {
                int cut = nameProperty.IndexOf("\0\u0001", StringComparison.Ordinal);
                return cut >= 0 ? nameProperty.Substring(0, cut) : nameProperty;
            }
            int sep = nameProperty.IndexOf("::", StringComparison.Ordinal);
            return sep >= 0 ? nameProperty.Substring(sep + 2) : nameProperty;
        }

        List<FbxMeshModel> FindMeshModels()
        {
            var models = new List<FbxNode>();
            var modelById = new Dictionary<long, FbxNode>();
            var meshGeometryById = new Dictionary<long, FbxNode>();
            var objects = Node("Objects");
            if (objects != null)
            {
                foreach (var o in objects.Children)
                {
                    if (o.Properties.Count < 1 || !IsWholeNumber(o.Properties[0])) continue;
                    long id = o.GetLong(0);
                    if (o.Name == "Model")
                    {
                        if (modelById.ContainsKey(id)) continue;   // a repeated id: the first object keeps it
                        modelById.Add(id, o);
                        models.Add(o);
                    }
                    else if (o.Name == "Geometry" && o.Properties.Count >= 3 && o.Properties[2] as string == "Mesh")
                    {
                        if (!meshGeometryById.ContainsKey(id)) meshGeometryById.Add(id, o);
                    }
                }
            }

            // The first "OO" connection from a mesh geometry to a model is the model's geometry
            // (Unity ignores any later one). "Shape" geometries are not in the table, so they never count.
            var geometryOfModel = new Dictionary<long, long>();
            var connections = Node("Connections");
            if (connections != null)
            {
                foreach (var c in connections.ChildrenNamed("C"))
                {
                    if (c.Properties.Count < 3 || c.Properties[0] as string != "OO") continue;
                    if (!IsWholeNumber(c.Properties[1]) || !IsWholeNumber(c.Properties[2])) continue;
                    long child = c.GetLong(1), parent = c.GetLong(2);
                    if (meshGeometryById.ContainsKey(child) && modelById.ContainsKey(parent) && !geometryOfModel.ContainsKey(parent))
                        geometryOfModel.Add(parent, child);
                }
            }

            var shared = new Dictionary<long, Lazy<FbxPolygonMesh>>();
            var result = new List<FbxMeshModel>();
            foreach (var model in models)
            {
                long modelId = model.GetLong(0);
                if (!geometryOfModel.TryGetValue(modelId, out long geometryId)) continue;
                var geometry = meshGeometryById[geometryId];
                if (!shared.TryGetValue(geometryId, out var mesh))
                {
                    var node = geometry;
                    mesh = new Lazy<FbxPolygonMesh>(() => FbxPolygonMesh.Read(node));
                    shared.Add(geometryId, mesh);
                }
                string modelName = ObjectName(model.Properties.Count > 1 ? model.Properties[1] as string : null, IsBinary);
                string geometryName = ObjectName(geometry.Properties.Count > 1 ? geometry.Properties[1] as string : null, IsBinary);
                result.Add(new FbxMeshModel(modelId, modelName, model, geometryId, geometryName, geometry, mesh));
            }
            return result;
        }

        static bool IsWholeNumber(object v) => v is long || v is int || v is short;
    }
}
