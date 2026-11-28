using System;
using System.Collections.Generic;

namespace BaviGeometry.Common
{
    /// <summary>
    /// ONE FBX GEOMETRY'S POINTS AND POLYGONS, as the author made them (Docs/25, step L1). Blender
    /// imports exactly this: one vertex per control point, one face per polygon.
    ///
    /// | Array | Size | Holds |
    /// |---|---|---|
    /// | <see cref="Points"/> | 3 × points | The control points, x y z, in the file's own units and axes |
    /// | <see cref="PolygonStart"/> | polygons + 1 | Polygon p's corners are PolygonPoints[PolygonStart[p]] up to PolygonPoints[PolygonStart[p + 1]] |
    /// | <see cref="PolygonPoints"/> | corners | The control point of each corner, in the file's corner order |
    /// | <see cref="CornerUv"/> | 2 × corners, or null | Each corner's UV from the UV layer Unity puts in UV0; NaN where the file gives the corner no UV |
    /// | <see cref="PolygonMaterial"/> | polygons, or null | Each polygon's material index from the material layer Unity uses |
    ///
    /// POLYGONS. <c>PolygonVertexIndex</c> lists the corners of every polygon in turn; the last
    /// corner of each polygon is stored as <c>~index</c> (−index − 1), which closes it. A list
    /// that does not end on a closed polygon, or a corner whose point does not exist, is a
    /// format error. Polygons with fewer than 3 corners (Blender writes loose edges as
    /// two-corner polygons) are kept as they are: Unity drops them, Blender's import removes
    /// them, and the caller decides.
    ///
    /// WHICH LAYER UNITY USES (measured by importing, review of step L1). A geometry lists its
    /// <c>LayerElementUV</c> and <c>LayerElementMaterial</c> nodes, and its <c>Layer</c> nodes say
    /// which of them are in use. Unity takes, for each type, the <c>Layer</c> with the lowest index
    /// that names an element of that type, and in it the last such <c>LayerElement</c>. Its
    /// <c>TypedIndex</c> counts that type's elements IN FILE ORDER; the index property the element
    /// carries is not used. So:
    ///
    /// | File | What Unity uses, and so does this reader |
    /// |---|---|
    /// | Blender's form: elements 0, 1 in order, <c>Layer 0</c> names UV 0, <c>Layer 1</c> names UV 1 | UV0 is element 0 |
    /// | The element with index 1 written first, <c>Layer 0</c> names TypedIndex 0 | UV0 is the element written first (index 1) |
    /// | No <c>Layer</c> node names an element | No UVs at all, and one submesh: <see cref="CornerUv"/> and <see cref="PolygonMaterial"/> are null |
    /// | Only <c>Layer 1</c> names a UV | UV0 is that UV |
    /// | A TypedIndex past the elements | None (null, and a warning) |
    ///
    /// The UVs must be exactly Unity's UV0: the matcher compares a corner's UV with a vertex's UV0
    /// bit for bit (critique F1), and a different layer would send it to its nearest-UV fallback.
    ///
    /// UVS. A layer may map its values in any of these ways; each is resolved to one value per
    /// corner, so the matcher can compare a corner with a Unity vertex's UV0. Unity rounds each
    /// double to the nearest float, as the cast here does (measured: equal bit for bit).
    ///
    /// | MappingInformationType | One value per |
    /// |---|---|
    /// | <c>ByPolygonVertex</c> (Blender) | corner |
    /// | <c>ByVertice</c> (the FBX SDK's spelling) | control point |
    /// | <c>ByPolygon</c> | polygon |
    /// | <c>AllSame</c> | the whole mesh |
    ///
    /// With <c>ReferenceInformationType</c> <c>Direct</c> the values are taken in that order;
    /// with <c>IndexToDirect</c> an index array picks them, and an index of −1 gives the corner no
    /// UV (NaN; Unity imports such a corner as (0, 0), so a matcher must treat NaN as "any UV").
    ///
    /// ONLY WHAT UNITY READS (measured by importing every form). Other spellings are refused, so
    /// the reader never offers UVs Unity does not have:
    ///
    /// | In the file | Unity's UV0 | <see cref="CornerUv"/> |
    /// |---|---|---|
    /// | Mapping <c>ByVertex</c>, <c>ByControlPoint</c>, <c>ByEdge</c> or any other | (0, 0) on every vertex | null, with a warning |
    /// | Reference <c>Index</c> (an old name) or any other | none, and the error "Unsupported wedge reference mode type" | null, with a warning |
    ///
    /// A UV layer that cannot be read (those above, an index out of range, a short array) leaves
    /// <see cref="CornerUv"/> null and says why in <see cref="Warnings"/>: the UVs only sharpen the
    /// match, so they never make the polygons unreadable.
    ///
    /// MATERIALS. <c>AllSame</c> gives every polygon the first value, <c>ByPolygon</c> one value
    /// each. Anything else, or a short array, leaves <see cref="PolygonMaterial"/> null with a
    /// warning.
    ///
    /// Read only: the arrays are not copied (<see cref="Points"/> is the file's own
    /// <c>Vertices</c> array, shared with the node tree and with every model of the geometry).
    /// </summary>
    public sealed class FbxPolygonMesh
    {
        public double[] Points { get; }
        public int[] PolygonStart { get; }
        public int[] PolygonPoints { get; }
        public float[] CornerUv { get; }
        public int[] PolygonMaterial { get; }
        /// <summary>Why a UV or material layer the file has was not used; empty when nothing was set aside.</summary>
        public IReadOnlyList<string> Warnings { get; }

        public int PointCount => Points.Length / 3;
        public int PolygonCount => PolygonStart.Length - 1;
        public int CornerCount => PolygonPoints.Length;
        public int PolygonSize(int polygon) => PolygonStart[polygon + 1] - PolygonStart[polygon];

        public FbxPolygonMesh(double[] points, int[] polygonStart, int[] polygonPoints, float[] cornerUv, int[] polygonMaterial, IReadOnlyList<string> warnings = null)
        {
            Points = points ?? throw new ArgumentNullException(nameof(points));
            PolygonStart = polygonStart ?? throw new ArgumentNullException(nameof(polygonStart));
            PolygonPoints = polygonPoints ?? throw new ArgumentNullException(nameof(polygonPoints));
            if (polygonStart.Length < 1) throw new ArgumentException("PolygonStart needs at least one entry.", nameof(polygonStart));
            CornerUv = cornerUv;
            PolygonMaterial = polygonMaterial;
            Warnings = warnings ?? Array.Empty<string>();
        }

        /// <summary>Reads a <c>Geometry</c> node of subclass "Mesh". Throws <see cref="FbxFormatException"/> when its points or polygons break the format.</summary>
        public static FbxPolygonMesh Read(FbxNode geometry)
        {
            if (geometry == null) throw new ArgumentNullException(nameof(geometry));
            string label = Label(geometry);

            var verticesNode = geometry.Child("Vertices");
            double[] points = verticesNode != null && verticesNode.Properties.Count > 0 ? verticesNode.GetDoubles(0) : new double[0];
            if (points.Length % 3 != 0)
                throw new FbxFormatException($"{label}: 'Vertices' holds {points.Length} numbers, not three per point.");
            int pointCount = points.Length / 3;

            var indexNode = geometry.Child("PolygonVertexIndex");
            int[] corners = indexNode != null && indexNode.Properties.Count > 0 ? indexNode.GetInts(0) : new int[0];
            int polygonCount = 0;
            foreach (int c in corners) if (c < 0) polygonCount++;
            if (corners.Length > 0 && corners[corners.Length - 1] >= 0)
                throw new FbxFormatException($"{label}: the last polygon is not closed (the last entry of 'PolygonVertexIndex' is not negative).");

            var polygonStart = new int[polygonCount + 1];
            var polygonPoints = new int[corners.Length];
            int p = 0;
            for (int i = 0; i < corners.Length; i++)
            {
                int c = corners[i];
                int point = c < 0 ? ~c : c;
                if (point >= pointCount)
                    throw new FbxFormatException($"{label}: corner {i} uses point {point}, but there are only {pointCount} points.");
                polygonPoints[i] = point;
                if (c < 0) polygonStart[++p] = i + 1;
            }

            var warnings = new List<string>();
            float[] cornerUv = ReadCornerUv(geometry, label, polygonStart, polygonPoints, warnings);
            int[] polygonMaterial = ReadPolygonMaterial(geometry, label, polygonCount, warnings);
            return new FbxPolygonMesh(points, polygonStart, polygonPoints, cornerUv, polygonMaterial, warnings);
        }

        static string Label(FbxNode geometry)
        {
            string id = geometry.Properties.Count > 0 ? Convert.ToString(geometry.Properties[0], System.Globalization.CultureInfo.InvariantCulture) : "?";
            string name = geometry.Properties.Count > 1 && geometry.Properties[1] is string s ? FbxDocument.ObjectName(s, s.Contains("\0\u0001")) : "";
            return $"Geometry '{name}' ({id})";
        }

        static bool IsWhole(object v) => v is int || v is long || v is short;

        /// <summary>
        /// The element of <paramref name="type"/> (<c>LayerElementUV</c>, <c>LayerElementMaterial</c>)
        /// that Unity uses: the lowest-index <c>Layer</c> naming one, the last such
        /// <c>LayerElement</c> in it, and its TypedIndex counted over the geometry's elements of
        /// that type in file order (class summary). Null when no <c>Layer</c> names one.
        /// </summary>
        static FbxNode ElementInUse(FbxNode geometry, string type, string label, List<string> warnings)
        {
            long bestLayer = long.MaxValue, typedIndex = -1;
            foreach (var layer in geometry.ChildrenNamed("Layer"))
            {
                if (layer.Properties.Count == 0 || !IsWhole(layer.Properties[0])) continue;
                long index = layer.GetLong(0);
                if (index >= bestLayer) continue;
                long named = -1;
                foreach (var element in layer.ChildrenNamed("LayerElement"))
                {
                    var t = element.Child("TypedIndex");
                    if (Text(element, "Type") == type && t != null && t.Properties.Count > 0 && IsWhole(t.Properties[0]) && t.GetLong(0) >= 0)
                        named = t.GetLong(0);
                }
                if (named < 0) continue;
                bestLayer = index;
                typedIndex = named;
            }
            if (typedIndex < 0) return null;
            long position = 0;
            foreach (var element in geometry.ChildrenNamed(type))
                if (position++ == typedIndex) return element;
            warnings.Add($"{label}: layer {bestLayer} names {type} {typedIndex}, but the geometry has {position}; Unity uses none.");
            return null;
        }

        static string Text(FbxNode layer, string child)
        {
            var n = layer.Child(child);
            return n != null && n.Properties.Count > 0 ? n.Properties[0] as string : null;
        }

        enum Mapping { Corner, Point, Polygon, All, Unknown }

        static Mapping ParseMapping(string text)
        {
            switch (text)
            {
                case "ByPolygonVertex": return Mapping.Corner;
                case "ByVertice": return Mapping.Point;   // not "ByVertex" or "ByControlPoint": Unity reads those as (0, 0)
                case "ByPolygon": return Mapping.Polygon;
                case "AllSame": return Mapping.All;
                default: return Mapping.Unknown;
            }
        }

        static float[] ReadCornerUv(FbxNode geometry, string label, int[] polygonStart, int[] polygonPoints, List<string> warnings)
        {
            var layer = ElementInUse(geometry, "LayerElementUV", label, warnings);
            if (layer == null) return null;
            string mappingText = Text(layer, "MappingInformationType");
            string referenceText = Text(layer, "ReferenceInformationType");
            var mapping = ParseMapping(mappingText);
            if (mapping == Mapping.Unknown) { warnings.Add($"{label}: UV mapping '{mappingText}' is not one Unity reads (it imports UV0 as (0, 0)); no UVs."); return null; }
            bool indexed;
            switch (referenceText)
            {
                case "Direct": indexed = false; break;
                case "IndexToDirect": indexed = true; break;
                default: warnings.Add($"{label}: UV reference '{referenceText}' is not one Unity reads (it imports no UV0); no UVs."); return null;
            }

            double[] values;
            int[] index = null;
            try
            {
                var uvNode = layer.Child("UV");
                if (uvNode == null || uvNode.Properties.Count == 0) { warnings.Add($"{label}: the UV layer has no 'UV' array; no UVs."); return null; }
                values = uvNode.GetDoubles(0);
                if (indexed)
                {
                    var indexNode = layer.Child("UVIndex");
                    if (indexNode == null || indexNode.Properties.Count == 0) { warnings.Add($"{label}: the UV layer has no 'UVIndex' array; no UVs."); return null; }
                    index = indexNode.GetInts(0);
                }
            }
            catch (FbxFormatException e) { warnings.Add($"{label}: the UV layer cannot be read ({e.Message}); no UVs."); return null; }
            if (values.Length % 2 != 0) { warnings.Add($"{label}: the UV array holds {values.Length} numbers, not two per UV; no UVs."); return null; }

            int uvCount = values.Length / 2;
            int cornerCount = polygonPoints.Length;
            var result = new float[2 * cornerCount];
            for (int p = 0; p + 1 < polygonStart.Length; p++)
            {
                for (int c = polygonStart[p]; c < polygonStart[p + 1]; c++)
                {
                    int key = mapping == Mapping.Corner ? c : mapping == Mapping.Point ? polygonPoints[c] : mapping == Mapping.Polygon ? p : 0;
                    int uv;
                    if (indexed)
                    {
                        if (key >= index.Length) { warnings.Add($"{label}: 'UVIndex' has {index.Length} entries, too few for its mapping {mappingText}; no UVs."); return null; }
                        uv = index[key];
                        if (uv == -1) { result[2 * c] = float.NaN; result[2 * c + 1] = float.NaN; continue; }
                    }
                    else uv = key;
                    if ((uint)uv >= (uint)uvCount) { warnings.Add($"{label}: corner {c} names UV {uv}, but there are {uvCount} UVs; no UVs."); return null; }
                    result[2 * c] = (float)values[2 * uv];
                    result[2 * c + 1] = (float)values[2 * uv + 1];
                }
            }
            return result;
        }

        static int[] ReadPolygonMaterial(FbxNode geometry, string label, int polygonCount, List<string> warnings)
        {
            var layer = ElementInUse(geometry, "LayerElementMaterial", label, warnings);
            if (layer == null) return null;
            string mappingText = Text(layer, "MappingInformationType");
            var mapping = ParseMapping(mappingText);
            int[] values;
            try
            {
                var node = layer.Child("Materials");
                if (node == null || node.Properties.Count == 0) { warnings.Add($"{label}: the material layer has no 'Materials' array; no materials."); return null; }
                values = node.GetInts(0);
            }
            catch (FbxFormatException e) { warnings.Add($"{label}: the material layer cannot be read ({e.Message}); no materials."); return null; }

            var result = new int[polygonCount];
            if (mapping == Mapping.All)
            {
                if (values.Length == 0) { warnings.Add($"{label}: the material layer is AllSame but empty; no materials."); return null; }
                for (int p = 0; p < polygonCount; p++) result[p] = values[0];
                return result;
            }
            if (mapping == Mapping.Polygon)
            {
                if (values.Length < polygonCount) { warnings.Add($"{label}: the material layer has {values.Length} entries for {polygonCount} polygons; no materials."); return null; }
                Array.Copy(values, result, polygonCount);
                return result;
            }
            warnings.Add($"{label}: material mapping '{mappingText}' is not read; no materials.");
            return null;
        }
    }
}
