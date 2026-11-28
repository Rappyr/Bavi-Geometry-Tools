using System;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Shapes
{
    /// <summary>
    /// One shape as the document tracks it: a stable id, the current name, the committed
    /// frames, and the uncommitted working delta the user is sculpting.
    ///
    /// Frames are lazy: a channel built from a mesh holds only (source mesh, index) until
    /// something reads a frame, so an untouched stack of 200 shapes costs nothing beyond
    /// the headers. Only <see cref="ShapeCommands"/> mutates a channel.
    /// </summary>
    public sealed class ShapeChannel
    {
        public ShapeId Id { get; internal set; }
        public string Name { get; internal set; }

        /// <summary>Bumped every time the committed frames are replaced.</summary>
        public int FrameVersion { get; internal set; }

        // ── Uncommitted edit state (welded space) ──

        /// <summary>The user's unsaved sculpt on this shape, as a welded delta against the basis. Null when none.</summary>
        public Vector3[] WorkingWeldedDelta { get; internal set; }

        /// <summary>True when the working delta differs from the committed final frame.</summary>
        public bool Dirty { get; internal set; }

        /// <summary>BasisLayer.Version when the working delta was last captured (skew detection).</summary>
        public int BasisVersionAtCapture { get; internal set; }

        public bool HasWorkingDelta => WorkingWeldedDelta != null;

        // ── Committed frames: materialized list OR lazy view over a source mesh ──
        List<ShapeFrame> _frames;
        Mesh _lazySource;
        int _lazySourceIndex = -1;
        // After a topology operation (Docs/24): which vertex of the source mesh each of this
        // channel's vertices reads, composed over every operation since entry. Null: vertex i
        // reads source vertex i. Arrays are never changed once made, so channels share them.
        int[] _lazyMap;
        // The source's vertex count when this channel was made from it. A frame is read only while
        // the source still has that many: a file changed during the session (a reimport) is never
        // read through a map made for its old vertices, which would give the shape other vertices'
        // deltas without a word (review of 2026-10-10).
        int _lazySourceVertexCount = -1;

        internal ShapeChannel() { }

        internal static ShapeChannel FromMaterialized(string name, List<ShapeFrame> frames)
        {
            return new ShapeChannel { Name = name, _frames = frames ?? new List<ShapeFrame>() };
        }

        internal static ShapeChannel FromLazySource(string name, Mesh source, int sourceShapeIndex)
        {
            return new ShapeChannel
            {
                Name = name, _lazySource = source, _lazySourceIndex = sourceShapeIndex,
                _lazySourceVertexCount = source != null ? source.vertexCount : -1
            };
        }

        /// <summary>The mesh a lazy channel reads its frames from, or null once materialized (tests and the gathers read it).</summary>
        internal Mesh LazySource => _lazySource;

        /// <summary>The source vertex each vertex of a lazy channel reads, or null for vertex i reads vertex i.</summary>
        internal int[] LazyMap => _lazyMap;

        /// <summary>
        /// This channel after a topology operation (Docs/24, "What is carried", row 1): the same id,
        /// name, <see cref="FrameVersion"/>, <see cref="Dirty"/> flag and capture stamp, so the change
        /// log reads exactly as before. A lazy channel stays lazy: its map is composed with
        /// <paramref name="splitMap"/> and nothing is read from the source. Materialized frames and
        /// the working delta are gathered value by value. A null map copies (the identity).
        /// </summary>
        /// <param name="splitMap">For each new split vertex, the vertex it comes from.</param>
        /// <param name="weldedMap">For each new welded vertex, the welded vertex it comes from.</param>
        internal ShapeChannel Gathered(int[] splitMap, int[] weldedMap)
        {
            var copy = new ShapeChannel
            {
                Id = Id,
                Name = Name,
                FrameVersion = FrameVersion,
                Dirty = Dirty,
                BasisVersionAtCapture = BasisVersionAtCapture,
                WorkingWeldedDelta = ShapeGather.Values(WorkingWeldedDelta, weldedMap),
            };
            if (_frames != null)
            {
                copy._frames = new List<ShapeFrame>(_frames.Count);
                foreach (ShapeFrame f in _frames)
                    copy._frames.Add(f == null ? null : new ShapeFrame(f.Weight,
                        ShapeGather.Values(f.DeltaVertices, splitMap),
                        ShapeGather.Values(f.DeltaNormals, splitMap),
                        ShapeGather.Values(f.DeltaTangents, splitMap)));
            }
            else
            {
                copy._lazySource = _lazySource;
                copy._lazySourceIndex = _lazySourceIndex;
                copy._lazySourceVertexCount = _lazySourceVertexCount;
                copy._lazyMap = ShapeGather.Compose(_lazyMap, splitMap);
            }
            return copy;
        }

        public bool IsMaterialized => _frames != null;

        public int FrameCount
        {
            get
            {
                if (_frames != null) return _frames.Count;
                if (_lazySource != null && _lazySourceIndex >= 0 && _lazySourceIndex < _lazySource.blendShapeCount)
                    return _lazySource.GetBlendShapeFrameCount(_lazySourceIndex);
                return 0;
            }
        }

        /// <summary>Read a frame, materializing the whole channel from the lazy source on first access.</summary>
        public ShapeFrame GetFrame(int frameIndex)
        {
            Materialize();
            return frameIndex >= 0 && frameIndex < _frames.Count ? _frames[frameIndex] : null;
        }

        /// <summary>The final (highest-weight) frame, which is the one every tool edits.</summary>
        public ShapeFrame FinalFrame => FrameCount > 0 ? GetFrame(FrameCount - 1) : null;

        /// <summary>All committed frames (materializes).</summary>
        public IReadOnlyList<ShapeFrame> Frames { get { Materialize(); return _frames; } }

        /// <summary>True when every committed frame is all-zero (or there are none).</summary>
        public bool IsEmpty
        {
            get
            {
                int n = FrameCount;
                for (int f = 0; f < n; f++)
                {
                    ShapeFrame frame = GetFrame(f);
                    if (frame != null && !frame.IsEmpty()) return false;
                }
                return true;
            }
        }

        internal void ReplaceFrames(List<ShapeFrame> frames)
        {
            _frames = frames ?? new List<ShapeFrame>();
            _lazySource = null;
            _lazySourceIndex = -1;
            _lazyMap = null;
            FrameVersion++;
        }

        /// <summary>Copy for snapshots: keeps the lazy source when still lazy, deep-copies otherwise.</summary>
        internal ShapeChannel CloneForSnapshot()
        {
            var copy = new ShapeChannel
            {
                Id = Id,
                Name = Name,
                FrameVersion = FrameVersion,
                _lazySource = _lazySource,
                _lazySourceIndex = _lazySourceIndex,
                _lazySourceVertexCount = _lazySourceVertexCount,
                _lazyMap = _lazyMap
            };
            if (_frames != null)
            {
                copy._frames = new List<ShapeFrame>(_frames.Count);
                foreach (ShapeFrame f in _frames) copy._frames.Add(f.DeepCopy());
            }
            return copy;
        }

        internal List<ShapeFrame> CopyFrames()
        {
            Materialize();
            var list = new List<ShapeFrame>(_frames.Count);
            foreach (ShapeFrame f in _frames) list.Add(f.DeepCopy());
            return list;
        }

        void Materialize()
        {
            if (_frames != null) return;

            if (_lazySource == null || _lazySourceIndex < 0 || _lazySourceIndex >= _lazySource.blendShapeCount)
            {
                _frames = new List<ShapeFrame>();
                return;
            }

            int vertexCount = _lazySource.vertexCount;
            // Checked before anything is kept, so the channel stays lazy and every later read refuses too.
            if (_lazySourceVertexCount >= 0 && vertexCount != _lazySourceVertexCount)
                throw new InvalidOperationException(
                    $"The shape '{Name}' reads its frames from '{_lazySource.name}', which had {_lazySourceVertexCount} vertices when " +
                    $"the session opened it and has {vertexCount} now: the file changed during the session. Nothing was read. " +
                    "Leave edit mode without saving this shape, then enter again.");
            _frames = new List<ShapeFrame>();
            int frameCount = _lazySource.GetBlendShapeFrameCount(_lazySourceIndex);
            for (int f = 0; f < frameCount; f++)
            {
                var dv = new Vector3[vertexCount];
                var dn = new Vector3[vertexCount];
                var dt = new Vector3[vertexCount];
                _lazySource.GetBlendShapeFrameVertices(_lazySourceIndex, f, dv, dn, dt);
                float weight = _lazySource.GetBlendShapeFrameWeight(_lazySourceIndex, f);
                // After a topology operation the source keeps its own vertex order; the frame is
                // read whole and gathered through the map (about 0.5 ms a frame at 80k, Docs/24).
                if (_lazyMap != null)
                {
                    dv = ShapeGather.Values(dv, _lazyMap);
                    dn = ShapeGather.Values(dn, _lazyMap);
                    dt = ShapeGather.Values(dt, _lazyMap);
                }
                _frames.Add(new ShapeFrame(weight, dv, dn, dt));
            }

            _lazySource = null;
            _lazySourceIndex = -1;
            _lazyMap = null;
        }
    }
}
