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
    public class TransferResult
    {
        public List<TargetTransferResult> Results = new List<TargetTransferResult>();
        public List<MeshAssetMapping> AssetMappings = new List<MeshAssetMapping>();
        /// <summary>A preview run's shapes per target (<see cref="TransferRequest.PreviewOnly"/>); empty after a real run.</summary>
        public List<TargetPreview> Previews = new List<TargetPreview>();
        public bool Success = true;
        public List<string> Failures = new List<string>();
        public long ElapsedMs;

        /// <summary>Cancel stopped the run before its last target.</summary>
        public bool Cancelled;

        internal void AddFailure(string message)
        {
            Success = false;
            Failures.Add(message);
        }
    }
}
