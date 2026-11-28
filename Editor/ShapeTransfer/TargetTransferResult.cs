using BaviGeometry.Native;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using BaviGeometry.Common;
using Debug = UnityEngine.Debug;

namespace BaviGeometry.ShapeTransfer
{
    public class TargetTransferResult
    {
        public SkinnedMeshRenderer Renderer;
        public Mesh OriginalMesh;
        public Mesh GeneratedMesh;
        public string AssetPath;
        public int ShapesWritten;
    }
}
