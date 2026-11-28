using System;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// WHERE UNITY PUTS AN FBX CONTROL POINT (Docs/25, step L1): the matrix that takes a control
    /// point (x, y, z) of the file to the position Unity stores in <c>Mesh.vertices</c>. It depends
    /// only on three import settings and the file's GlobalSettings; nothing on the model node
    /// (Lcl transforms, pivots, pre-rotation, geometric transforms, parents) touches the vertices
    /// (measured, report section 2.1).
    ///
    /// <c>vertex = A · point · scale</c>, where
    ///
    /// | Part | Value | Import setting |
    /// |---|---|---|
    /// | scale | <c>UnitScaleFactor / 100</c> × Scale Factor; just Scale Factor when Convert Units is off | <see cref="ModelImporter.useFileScale"/> (Convert Units), <see cref="ModelImporter.globalScale"/> (Scale Factor) |
    /// | A, Bake Axis Conversion off | X negated: (−x, y, z), whatever the file's axes (Unity turns the root Transform instead) | <see cref="ModelImporter.bakeAxisConversion"/> |
    /// | A, Bake Axis Conversion on | the file's axes turned into Unity's (below) | |
    ///
    /// THE BAKED AXIS MATRIX. The file says which of its axes points right (CoordAxis), up
    /// (UpAxis) and to the front (FrontAxis), each with a sign. Unity's right is +X, its up +Y,
    /// and the file's front becomes Unity's −Z. So A sends the file's right axis to +X, its up
    /// axis to +Y and its front axis to −Z:
    ///
    /// | File | A · (x, y, z) |
    /// |---|---|
    /// | Y up, front +Z, right +X (the FBX default) | (x, y, −z) |
    /// | Z up, front −Y, right +X (Blender without axis conversion) | (x, z, y) |
    /// | Y up, front −Z, right −X | (−x, y, z) |
    ///
    /// The rule was derived from these three cases (the research report) and verified by
    /// importing a file for each of the 48 axis systems (<c>FbxImportTransformTests</c>).
    ///
    /// Unity computes in floats and its vertices sit within about 1e-7 (relative) of this
    /// matrix's result, never bit for bit: compare with a tolerance (measured: at most 4.4e-8 of
    /// the mesh's size).
    ///
    /// NOT MODELLED. Mesh Compression moves vertices by up to about 0.15% of the mesh's size, and
    /// Index Format 16 bit splits a large mesh into <c>_MeshPartN</c> meshes (report section 2.4).
    /// Neither is a transform; the caller reads <see cref="ModelImporter.meshCompression"/> and
    /// <see cref="ModelImporter.indexFormat"/> and refuses (or matches by UV) instead.
    /// </summary>
    public static class FbxImportTransform
    {
        /// <summary>The transform for the importer's current settings and the file's GlobalSettings.</summary>
        public static Matrix4x4 For(ModelImporter importer, FbxDocument document)
        {
            if (importer == null) throw new ArgumentNullException(nameof(importer));
            return For(document, importer.useFileScale, importer.globalScale, importer.bakeAxisConversion);
        }

        /// <summary>The transform for these import settings (Convert Units, Scale Factor, Bake Axis Conversion) and the file's GlobalSettings.</summary>
        public static Matrix4x4 For(FbxDocument document, bool useFileScale, float globalScale, bool bakeAxisConversion)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));
            double scale = (useFileScale ? document.UnitScaleFactor / 100.0 : 1.0) * globalScale;
            Matrix4x4 axes = bakeAxisConversion
                ? BakedAxes(document.UpAxis, document.UpAxisSign, document.FrontAxis, document.FrontAxisSign, document.CoordAxis, document.CoordAxisSign)
                : Matrix4x4.Scale(new Vector3(-1f, 1f, 1f));
            return Matrix4x4.Scale(Vector3.one * (float)scale) * axes;
        }

        /// <summary>
        /// The axis part with Bake Axis Conversion on: the file's right (coord) axis to +X, its up
        /// axis to +Y, its front axis to −Z, each with its sign. Throws
        /// <see cref="FbxFormatException"/> when the three are not three different axes with signs ±1.
        /// </summary>
        public static Matrix4x4 BakedAxes(int upAxis, int upSign, int frontAxis, int frontSign, int coordAxis, int coordSign)
        {
            if (!IsAxis(upAxis) || !IsAxis(frontAxis) || !IsAxis(coordAxis) ||
                upAxis == frontAxis || upAxis == coordAxis || frontAxis == coordAxis ||
                !IsSign(upSign) || !IsSign(frontSign) || !IsSign(coordSign))
                throw new FbxFormatException($"The file's axes (up {upAxis} sign {upSign}, front {frontAxis} sign {frontSign}, right {coordAxis} sign {coordSign}) are not three different axes; Bake Axis Conversion cannot be followed.");
            var m = Matrix4x4.zero;
            m[0, coordAxis] = coordSign;
            m[1, upAxis] = upSign;
            m[2, frontAxis] = -frontSign;
            m[3, 3] = 1f;
            return m;
        }

        static bool IsAxis(int a) => a >= 0 && a <= 2;
        static bool IsSign(int s) => s == 1 || s == -1;
    }
}
