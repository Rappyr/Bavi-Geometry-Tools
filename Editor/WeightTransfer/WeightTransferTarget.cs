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
    public class WeightTransferTarget
    {
        public SkinnedMeshRenderer Renderer;
        public string Name;
        public bool IsEnabled = true;
    }
}
