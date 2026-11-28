using BaviGeometry.Common;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    public class TransferMaskSpec
    {
        public string MaskName;
        public bool Invert;
        /// <summary>
        /// When true, targets that lack the named mask are skipped entirely.
        /// When false (default), they fall back to unmasked transfer.
        /// </summary>
        public bool SkipTargetsMissingMask;
    }
}
