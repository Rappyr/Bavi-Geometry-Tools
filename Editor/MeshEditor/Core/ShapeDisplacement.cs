using System;
using System.Collections.Generic;
using BaviGeometry.Shapes;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// THE SHAPE DISPLACEMENT HEATMAP'S NUMBERS (Docs/32): how far each welded vertex of the shape
    /// being edited is from where the basis puts it, in metres in the world at the bind pose.
    ///
    /// | Mesh shows | Measured against | So it shows |
    /// |---|---|---|
    /// | A shape | The effective basis (committed plus any unsaved basis sculpt) | The shape's whole delta, committed and unsaved |
    /// | The basis | The committed basis | The basis's unsaved edits |
    ///
    /// EXACTLY ZERO. The edit buffer of a shape is the basis plus the delta, put into the edit space
    /// by the same matrix as the reference here, so a vertex the shape never moved measures exactly
    /// 0 (the basis plus 0 is the basis, bit for bit) and anything else, however small, does not.
    ///
    /// Recomputed only when the edit buffer's version moves (every frame of a drag, so the map
    /// follows it) or the reference changes (another shape, a basis commit); the reference only on
    /// the latter.
    /// </summary>
    internal sealed class ShapeDisplacement
    {
        /// <summary>Below this a displacement counts as a micro displacement: the log scale's floor (0.01 mm).</summary>
        internal const float MicroMetres = 1e-5f;

        float[] _values = Array.Empty<float>();
        Vector3[] _reference = Array.Empty<Vector3>();
        readonly List<(ShapeCursor cursor, int basisVersion, Vector3[] basisWorking, Matrix4x4 localToEdit)> _referenceKey
            = new List<(ShapeCursor, int, Vector3[], Matrix4x4)>();
        int _meshVersion = int.MinValue;
        EditableMeshData _data;

        /// <summary>Per welded vertex, metres in the world. Valid up to <see cref="Count"/>.</summary>
        internal float[] Values => _values;
        internal int Count { get; private set; }
        /// <summary>Moves whenever <see cref="Values"/> changed.</summary>
        internal int Version { get; private set; }
        /// <summary>The largest displacement, metres.</summary>
        internal float Largest { get; private set; }
        /// <summary>How many vertices are displaced at all, and how many of those by less than 0.01 mm.</summary>
        internal int Displaced { get; private set; }
        internal int Micro { get; private set; }

        /// <summary>Bring the numbers up to date with <paramref name="data"/> (the session's aggregate edit data) and its meshes' shapes.</summary>
        internal void Update(EditableMeshData data, IReadOnlyList<MeshEditOwner> owners)
        {
            if (data == null || owners == null) return;
            bool referenceChanged = !ReferenceIsCurrent(data, owners);
            if (referenceChanged) BuildReference(data, owners);
            if (!referenceChanged && data.MeshVersion == _meshVersion && ReferenceEquals(data, _data)) return;
            _data = data;
            _meshVersion = data.MeshVersion;

            int n = data.Weld.WeldedCount;
            if (_values.Length != n) _values = new float[n];
            Count = n;
            Vector3[] positions = data.WeldedPositions;
            Matrix4x4 toWorld = data.LocalToWorld;
            float largest = 0f;
            int displaced = 0, micro = 0;
            for (int w = 0; w < n; w++)
            {
                Vector3 d = positions[w] - _reference[w];
                float value = d.x == 0f && d.y == 0f && d.z == 0f ? 0f : toWorld.MultiplyVector(d).magnitude;
                // A delta too small to survive the world matrix still counts as displaced.
                if (value == 0f && (d.x != 0f || d.y != 0f || d.z != 0f)) value = float.Epsilon;
                _values[w] = value;
                if (value > 0f)
                {
                    displaced++;
                    if (value < MicroMetres) micro++;
                    if (value > largest) largest = value;
                }
            }
            Largest = largest;
            Displaced = displaced;
            Micro = micro;
            Version++;
        }

        bool ReferenceIsCurrent(EditableMeshData data, IReadOnlyList<MeshEditOwner> owners)
        {
            if (!ReferenceEquals(data, _data) || _reference.Length != data.Weld.WeldedCount || _referenceKey.Count != owners.Count) return false;
            for (int o = 0; o < owners.Count; o++)
            {
                ShapeDocument doc = owners[o].Shapes;
                var key = _referenceKey[o];
                if (doc == null || key.cursor != doc.Cursor || key.basisVersion != doc.Basis.Version
                    || !ReferenceEquals(key.basisWorking, doc.Basis.WorkingWeldedDelta) || key.localToEdit != owners[o].LocalToEdit) return false;
            }
            return true;
        }

        void BuildReference(EditableMeshData data, IReadOnlyList<MeshEditOwner> owners)
        {
            int n = data.Weld.WeldedCount;
            if (_reference.Length != n) _reference = new Vector3[n];
            _referenceKey.Clear();
            for (int o = 0; o < owners.Count; o++)
            {
                MeshEditOwner owner = owners[o];
                ShapeDocument doc = owner.Shapes;
                int start = data.OwnerWeldedOffsets != null && o + 1 < data.OwnerWeldedOffsets.Length ? data.OwnerWeldedOffsets[o] : 0;
                int end = data.OwnerWeldedOffsets != null && o + 1 < data.OwnerWeldedOffsets.Length ? data.OwnerWeldedOffsets[o + 1] : n;
                if (doc == null)
                {
                    for (int w = start; w < end; w++) _reference[w] = data.WeldedPositions[w];
                    _referenceKey.Add((default, int.MinValue, null, owner.LocalToEdit));
                    continue;
                }
                // The same reference the cursor's capture subtracts (MeshEditSet.CaptureCursor), put
                // into the edit space the way the cursor's load put the positions there.
                Vector3[] local = doc.Cursor.IsBasis ? doc.BasisWelded : doc.GetEffectiveBasisWelded();
                Matrix4x4 localToEdit = owner.LocalToEdit;
                for (int w = start; w < end && w - start < local.Length; w++) _reference[w] = localToEdit.MultiplyPoint3x4(local[w - start]);
                _referenceKey.Add((doc.Cursor, doc.Basis.Version, doc.Basis.WorkingWeldedDelta, localToEdit));
            }
            _meshVersion = int.MinValue;
        }

        /// <summary>The session's end: the arrays go.</summary>
        internal void Drop()
        {
            _values = Array.Empty<float>();
            _reference = Array.Empty<Vector3>();
            _referenceKey.Clear();
            _data = null;
            _meshVersion = int.MinValue;
            Count = 0;
        }
    }
}
