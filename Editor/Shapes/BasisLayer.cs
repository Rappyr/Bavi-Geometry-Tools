using System;
using UnityEngine;

namespace BaviGeometry.Shapes
{
    /// <summary>
    /// The basis: the rest positions and normals every shape delta is measured against.
    /// There is exactly one, and only <see cref="ShapeCommands"/> may change it.
    ///
    /// <see cref="WorkingWeldedDelta"/> is an uncommitted basis sculpt, kept apart from the
    /// committed positions until <see cref="ShapeCommands.CommitBasisWorking"/> folds it in.
    /// Committing the basis does not rewrite shape deltas: a basis sculpt is a new rest pose
    /// and the shapes ride on top of it.
    /// </summary>
    public sealed class BasisLayer
    {
        public Vector3[] PositionsSplit { get; internal set; }
        public Vector3[] NormalsSplit { get; internal set; }   // may be empty

        /// <summary>Bumped every time the committed positions change.</summary>
        public int Version { get; internal set; }

        /// <summary>Uncommitted basis sculpt in welded space, or null.</summary>
        public Vector3[] WorkingWeldedDelta { get; internal set; }

        /// <summary>True when there is a working delta that actually moves something.</summary>
        public bool HasWorkingDelta { get; internal set; }

        internal BasisLayer(Vector3[] positionsSplit, Vector3[] normalsSplit)
        {
            PositionsSplit = positionsSplit;
            NormalsSplit = normalsSplit ?? Array.Empty<Vector3>();
            Version = 1;
        }

        public int SplitCount => PositionsSplit?.Length ?? 0;
    }
}
