using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEngine;

namespace BaviGeometry.Shapes
{
    /// <summary>
    /// The one source of truth for a mesh's blendshapes while it is being edited: the basis,
    /// an ordered list of channels, and the cursor. Plain C#, never a Unity <see cref="Mesh"/>
    /// (a Mesh cannot change its blendshape stack in place and doubles as the display surface,
    /// which is exactly the combination that used to corrupt data).
    ///
    /// Reading is free for everyone. Writing goes through <see cref="ShapeCommands"/> only; the
    /// mutation primitives here are internal to the assembly for that reason. Everything a Mesh
    /// shows or a file stores is a projection of this object (<see cref="ShapeMeshProjection"/>).
    /// </summary>
    public sealed class ShapeDocument
    {
        public BasisLayer Basis { get; private set; }
        public WeldMap Weld { get; private set; }

        readonly List<ShapeChannel> _channels = new List<ShapeChannel>();
        int _nextId = 1;

        public IReadOnlyList<ShapeChannel> Channels => _channels;

        /// <summary>Which target the Mesh Editor edits right now. Basis until told otherwise.</summary>
        public ShapeCursor Cursor { get; internal set; } = ShapeCursor.Basis;

        /// <summary>Bumped on every add, remove, rename, reorder, or basis replacement.</summary>
        public int StructureVersion { get; private set; }

        public int SplitCount => Basis.SplitCount;
        public int WeldedCount => Weld?.WeldedCount ?? 0;

        ShapeDocument() { }

        // ────────────────────────────────────────────── construction

        /// <summary>
        /// Build a document over a source mesh. Channels are lazy views, so the source mesh
        /// must outlive the document (it is the immutable asset the session was opened on).
        /// </summary>
        public static ShapeDocument FromMesh(Mesh source, WeldMap weld)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (weld == null) throw new ArgumentNullException(nameof(weld));

            var doc = new ShapeDocument
            {
                Weld = weld,
                Basis = new BasisLayer(source.vertices, source.normals)
            };

            for (int i = 0; i < source.blendShapeCount; i++)
                doc.AddChannelInternal(ShapeChannel.FromLazySource(source.GetBlendShapeName(i), source, i), -1);

            return doc;
        }

        /// <summary>
        /// This document after a topology operation (Docs/24, "What is carried", row 1); see
        /// <see cref="ShapeGather.Document"/>. Everything the change log compares is kept as it is:
        /// channel ids, names, order, <see cref="ShapeChannel.FrameVersion"/>, dirty flags, the
        /// basis version, the id counter, the cursor and the structure counter.
        /// </summary>
        internal ShapeDocument Gathered(int[] splitMap, int[] weldedMap, WeldMap weld)
        {
            var doc = new ShapeDocument
            {
                Weld = weld,
                Basis = new BasisLayer(ShapeGather.Values(Basis.PositionsSplit, splitMap),
                    Basis.NormalsSplit.Length == 0 ? Array.Empty<Vector3>() : ShapeGather.Values(Basis.NormalsSplit, splitMap))
                {
                    Version = Basis.Version,
                    WorkingWeldedDelta = ShapeGather.Values(Basis.WorkingWeldedDelta, weldedMap),
                    HasWorkingDelta = Basis.HasWorkingDelta,
                },
                _nextId = _nextId,
                Cursor = Cursor,
                StructureVersion = StructureVersion,
            };
            foreach (ShapeChannel channel in _channels) doc._channels.Add(channel.Gathered(splitMap, weldedMap));
            return doc;
        }

        /// <summary>
        /// Take <paramref name="weld"/>, the same weld as this document's (the same welded id for every
        /// split vertex), as its own, so the session's buffer and its document hold one object, as at
        /// entry. A different weld is a gather mistake and throws.
        /// </summary>
        internal void ShareWeld(WeldMap weld)
        {
            if (weld == null) throw new ArgumentNullException(nameof(weld));
            if (ReferenceEquals(weld, Weld)) return;
            bool same = weld.WeldedCount == Weld.WeldedCount && weld.OriginalToWelded.Length == Weld.OriginalToWelded.Length;
            for (int i = 0; same && i < weld.OriginalToWelded.Length; i++) same = weld.OriginalToWelded[i] == Weld.OriginalToWelded[i];
            if (!same) throw new ArgumentException("The weld to share is not the document's weld.", nameof(weld));
            Weld = weld;
        }

        public static ShapeDocument Empty(Vector3[] basisPositionsSplit, Vector3[] basisNormalsSplit, WeldMap weld)
        {
            if (basisPositionsSplit == null) throw new ArgumentNullException(nameof(basisPositionsSplit));
            if (weld == null) throw new ArgumentNullException(nameof(weld));
            return new ShapeDocument
            {
                Weld = weld,
                Basis = new BasisLayer(basisPositionsSplit, basisNormalsSplit)
            };
        }

        // ────────────────────────────────────────────── lookup

        public ShapeChannel FindById(ShapeId id)
        {
            for (int i = 0; i < _channels.Count; i++)
                if (_channels[i].Id == id) return _channels[i];
            return null;
        }

        public ShapeChannel FindByName(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            for (int i = 0; i < _channels.Count; i++)
                if (string.Equals(_channels[i].Name, name, StringComparison.Ordinal)) return _channels[i];
            return null;
        }

        public int IndexOf(ShapeId id)
        {
            for (int i = 0; i < _channels.Count; i++)
                if (_channels[i].Id == id) return i;
            return -1;
        }

        public int IndexOfName(string name)
        {
            if (string.IsNullOrEmpty(name)) return -1;
            for (int i = 0; i < _channels.Count; i++)
                if (string.Equals(_channels[i].Name, name, StringComparison.Ordinal)) return i;
            return -1;
        }

        public ShapeId IdAt(int index)
            => index >= 0 && index < _channels.Count ? _channels[index].Id : ShapeId.None;

        public bool ContainsName(string name) => IndexOfName(name) >= 0;

        /// <summary>How many shapes a projected mesh will contain: every channel.</summary>
        public int CommittedChannelCount => _channels.Count;

        // ────────────────────────────────────────────── basis queries

        Vector3[] _basisWeldedCache;
        int _basisWeldedCacheVersion = -1;

        /// <summary>Committed basis in welded space (cached per basis version). Do not modify.</summary>
        public Vector3[] BasisWelded
        {
            get
            {
                if (_basisWeldedCache == null || _basisWeldedCacheVersion != Basis.Version)
                {
                    _basisWeldedCache = CollapseSplitToWelded(Basis.PositionsSplit, Weld);
                    _basisWeldedCacheVersion = Basis.Version;
                }
                return _basisWeldedCache;
            }
        }

        /// <summary>
        /// The basis the user sees right now: committed basis plus any uncommitted basis sculpt.
        /// Fresh array. Shapes are displayed and captured relative to this, so a basis sculpt
        /// stays visible while editing a shape.
        /// </summary>
        public Vector3[] GetEffectiveBasisWelded()
        {
            var result = (Vector3[])BasisWelded.Clone();
            Vector3[] working = Basis.WorkingWeldedDelta;
            if (working != null && working.Length == result.Length)
                for (int w = 0; w < result.Length; w++) result[w] += working[w];
            return result;
        }

        /// <summary>Committed basis plus working basis sculpt, in split space. Fresh array.</summary>
        public Vector3[] GetEffectiveBasisSplit()
        {
            var result = (Vector3[])Basis.PositionsSplit.Clone();
            Vector3[] working = Basis.WorkingWeldedDelta;
            if (working != null && Weld != null && working.Length == Weld.WeldedCount)
            {
                for (int w = 0; w < working.Length; w++)
                {
                    int[] copies = Weld.WeldedToOriginal[w];
                    if (copies == null) continue;
                    for (int c = 0; c < copies.Length; c++) result[copies[c]] += working[w];
                }
            }
            return result;
        }

        // ────────────────────────────────────────────── delta queries

        /// <summary>Committed final-frame split delta of the channel at <paramref name="index"/>, or null.</summary>
        public Vector3[] GetCommittedSplitDelta(int index)
        {
            if (index < 0 || index >= _channels.Count) return null;
            Vector3[] dv = _channels[index].FinalFrame?.DeltaVertices;
            return dv != null && dv.Length == SplitCount ? dv : null;
        }

        public Vector3[] GetCommittedSplitDelta(ShapeId id) => GetCommittedSplitDelta(IndexOf(id));

        /// <summary>Committed final-frame delta collapsed to welded space (fresh array; zeros when the channel has no frames).</summary>
        public Vector3[] GetCommittedWeldedDelta(ShapeId id)
        {
            Vector3[] split = GetCommittedSplitDelta(id);
            return split != null ? CollapseSplitToWelded(split, Weld) : new Vector3[WeldedCount];
        }

        /// <summary>
        /// The one precedence rule for "what is this shape's delta right now": the working
        /// delta (expanded to split space) when there is one, otherwise the committed final
        /// frame. Returns null for unknown ids or channels with no data at all.
        /// </summary>
        public Vector3[] GetEffectiveSplitDelta(ShapeId id)
        {
            ShapeChannel channel = FindById(id);
            if (channel == null) return null;

            if (channel.WorkingWeldedDelta != null && Weld != null && channel.WorkingWeldedDelta.Length == Weld.WeldedCount)
                return ExpandWeldedToSplit(channel.WorkingWeldedDelta, Weld, SplitCount);

            return GetCommittedSplitDelta(id);
        }

        /// <summary>Working delta if present, else the committed final frame collapsed to welded space. Fresh array.</summary>
        public Vector3[] GetEffectiveWeldedDelta(ShapeId id)
        {
            ShapeChannel channel = FindById(id);
            if (channel == null) return new Vector3[WeldedCount];
            if (channel.WorkingWeldedDelta != null && channel.WorkingWeldedDelta.Length == WeldedCount)
                return (Vector3[])channel.WorkingWeldedDelta.Clone();
            return GetCommittedWeldedDelta(id);
        }

        /// <summary>Effective (working-first) final frame in split space, with the committed normals/tangents when any.</summary>
        public ShapeFrame GetEffectiveFinalFrame(ShapeId id)
        {
            ShapeChannel channel = FindById(id);
            if (channel == null) return null;
            ShapeFrame committed = channel.FinalFrame;
            Vector3[] dv = GetEffectiveSplitDelta(id) ?? new Vector3[SplitCount];
            return new ShapeFrame(committed?.Weight ?? 100f, dv, committed?.DeltaNormals, committed?.DeltaTangents);
        }

        // ────────────────────────────────────────────── snapshot

        /// <summary>Capture the committed state (basis + channels) as the baseline for change detection and revert.</summary>
        public ShapeSnapshot TakeSnapshot() => ShapeSnapshot.Capture(this);

        // ────────────────────────────────────────────── mutation primitives (ShapeCommands only)

        internal ShapeChannel AddChannelInternal(ShapeChannel channel, int index)
        {
            channel.Id = new ShapeId(_nextId++);
            if (index < 0 || index > _channels.Count) _channels.Add(channel);
            else _channels.Insert(index, channel);
            StructureVersion++;
            return channel;
        }

        /// <summary>Re-add a channel that keeps its old id (revert of a removal).</summary>
        internal void ReinsertInternal(ShapeChannel channel, int index)
        {
            if (channel.Id.Value >= _nextId) _nextId = channel.Id.Value + 1;
            if (index < 0 || index > _channels.Count) _channels.Add(channel);
            else _channels.Insert(index, channel);
            StructureVersion++;
        }

        internal bool RemoveInternal(ShapeId id)
        {
            int i = IndexOf(id);
            if (i < 0) return false;
            _channels.RemoveAt(i);
            StructureVersion++;
            if (Cursor.IsChannel && Cursor.Id == id) Cursor = ShapeCursor.Basis;
            return true;
        }

        internal void MoveInternal(int from, int to)
        {
            if (from == to || from < 0 || from >= _channels.Count || to < 0 || to >= _channels.Count) return;
            ShapeChannel c = _channels[from];
            _channels.RemoveAt(from);
            _channels.Insert(to, c);
            StructureVersion++;
        }

        internal void SetBasisInternal(Vector3[] positionsSplit, Vector3[] normalsSplit)
        {
            Basis.PositionsSplit = positionsSplit;
            Basis.NormalsSplit = normalsSplit ?? Array.Empty<Vector3>();
            Basis.Version++;
            StructureVersion++;
        }

        internal void BumpStructure() => StructureVersion++;

        // ────────────────────────────────────────────── space helpers

        /// <summary>Welded → split: every split copy of a welded vertex gets that vertex's value.</summary>
        public static Vector3[] ExpandWeldedToSplit(Vector3[] welded, WeldMap weld, int splitCount)
        {
            var split = new Vector3[splitCount];
            if (welded == null || weld == null) return split;
            int n = Mathf.Min(welded.Length, weld.WeldedCount);
            for (int w = 0; w < n; w++)
            {
                int[] copies = weld.WeldedToOriginal[w];
                if (copies == null) continue;
                for (int c = 0; c < copies.Length; c++)
                {
                    int s = copies[c];
                    if (s >= 0 && s < splitCount) split[s] = welded[w];
                }
            }
            return split;
        }

        /// <summary>Split → welded: each welded vertex takes the value of its first split copy.</summary>
        public static Vector3[] CollapseSplitToWelded(Vector3[] split, WeldMap weld)
        {
            if (weld == null) return Array.Empty<Vector3>();
            var welded = new Vector3[weld.WeldedCount];
            if (split == null) return welded;
            for (int w = 0; w < weld.WeldedCount; w++)
            {
                int[] copies = weld.WeldedToOriginal[w];
                if (copies != null && copies.Length > 0 && copies[0] < split.Length)
                    welded[w] = split[copies[0]];
            }
            return welded;
        }

        /// <summary>True when two welded arrays are the same within epsilon (null counts as all-zero).</summary>
        public static bool WeldedEquals(Vector3[] a, Vector3[] b, float sqrEpsilon = 1e-10f)
        {
            if (ReferenceEquals(a, b)) return true;
            int n = Math.Max(a?.Length ?? 0, b?.Length ?? 0);
            for (int i = 0; i < n; i++)
            {
                Vector3 va = a != null && i < a.Length ? a[i] : Vector3.zero;
                Vector3 vb = b != null && i < b.Length ? b[i] : Vector3.zero;
                if ((va - vb).sqrMagnitude > sqrEpsilon) return false;
            }
            return true;
        }
    }
}
