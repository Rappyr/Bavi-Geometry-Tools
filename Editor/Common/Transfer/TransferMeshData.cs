using BaviGeometry.Common;
using BaviGeometry.ShapeTransfer;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    public class TransferMeshData
    {
        public Vector3[] Vertices;
        public Vector3[] Normals;
        public int[] Triangles;
        public int VertexCount;
        public int TriangleCount;
        public Matrix4x4 LocalToWorld;
        public Matrix4x4 WorldToLocal;
    }
}
