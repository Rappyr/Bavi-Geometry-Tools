using BaviGeometry.Common;
using BaviGeometry.ShapeTransfer;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    public class BlendShapeData
    {
        public string Name;
        public float Weight;
        public Vector3[] DeltaVertices;
        public Vector3[] DeltaNormals;
        public Vector3[] DeltaTangents;
    }
}
