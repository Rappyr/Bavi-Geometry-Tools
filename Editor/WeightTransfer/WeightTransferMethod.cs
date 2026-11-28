using BaviGeometry.Native;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using BaviGeometry.Common;
using Debug = UnityEngine.Debug;

namespace BaviGeometry.WeightTransfer
{
    public enum WeightTransferMethod
    {
        /// <summary>Merge source+target into one point cloud and diffuse weights via heat equation.</summary>
        HeatDiffusion = 0,
        /// <summary>Project target vertices onto source surface, interpolate weights, then biharmonic inpaint.</summary>
        SurfaceProjection = 1
    }
}
