using BaviGeometry.Common;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    public struct LongKeyComparer : IEqualityComparer<long>
    {
        public bool Equals(long a, long b) => a == b;
        public int GetHashCode(long key)
        {
            unchecked
            {
                int lo = (int)key;
                int hi = (int)(key >> 32);
                return lo * 73856093 ^ hi * 19349663;
            }
        }
    }
}
