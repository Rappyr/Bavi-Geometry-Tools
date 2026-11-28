using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Shapes
{
    /// <summary>
    /// The committed state of a document at one moment: basis arrays and every channel's
    /// name, position, and frames, keyed by <see cref="ShapeId"/>. Taken when a session
    /// starts and again after each save; it is the baseline that
    /// <see cref="ShapeChangeLog"/> diffs against and that the save dialog reverts to.
    ///
    /// Cheap for untouched shapes: a lazy channel's copy still points at the source mesh.
    /// </summary>
    public sealed class ShapeSnapshot
    {
        public sealed class Entry
        {
            public ShapeId Id;
            public string Name;
            public int Index;
            public int FrameVersion;
            internal ShapeChannel Frames;   // holds the frames (lazy or deep-copied)

            public List<ShapeFrame> CopyFrames() => Frames.CopyFrames();
        }

        public Vector3[] BasisPositionsSplit { get; private set; }
        public Vector3[] BasisNormalsSplit { get; private set; }
        public int BasisVersion { get; private set; }

        readonly List<Entry> _entries = new List<Entry>();
        readonly Dictionary<ShapeId, Entry> _byId = new Dictionary<ShapeId, Entry>();

        public IReadOnlyList<Entry> Entries => _entries;

        public Entry Find(ShapeId id) => _byId.TryGetValue(id, out Entry e) ? e : null;
        public bool Contains(ShapeId id) => _byId.ContainsKey(id);

        /// <summary>
        /// This baseline after a topology operation (Docs/24, "What is carried", row 2); see
        /// <see cref="ShapeGather.Snapshot"/>. Ids, names, indices, frame versions and the basis
        /// version are kept; lazy entries stay lazy through the composed map.
        /// </summary>
        internal ShapeSnapshot Gathered(int[] splitMap)
        {
            var snap = new ShapeSnapshot
            {
                BasisPositionsSplit = ShapeGather.Values(BasisPositionsSplit, splitMap),
                BasisNormalsSplit = BasisNormalsSplit.Length == 0 ? BasisNormalsSplit : ShapeGather.Values(BasisNormalsSplit, splitMap),
                BasisVersion = BasisVersion
            };
            foreach (Entry entry in _entries)
            {
                var copy = new Entry
                {
                    Id = entry.Id,
                    Name = entry.Name,
                    Index = entry.Index,
                    FrameVersion = entry.FrameVersion,
                    Frames = entry.Frames.Gathered(splitMap, null)
                };
                snap._entries.Add(copy);
                snap._byId[copy.Id] = copy;
            }
            return snap;
        }

        internal static ShapeSnapshot Capture(ShapeDocument doc)
        {
            var snap = new ShapeSnapshot
            {
                BasisPositionsSplit = (Vector3[])doc.Basis.PositionsSplit.Clone(),
                BasisNormalsSplit = (Vector3[])doc.Basis.NormalsSplit.Clone(),
                BasisVersion = doc.Basis.Version
            };

            for (int i = 0; i < doc.Channels.Count; i++)
            {
                ShapeChannel c = doc.Channels[i];
                var entry = new Entry
                {
                    Id = c.Id,
                    Name = c.Name,
                    Index = i,
                    FrameVersion = c.FrameVersion,
                    Frames = c.CloneForSnapshot()
                };
                snap._entries.Add(entry);
                snap._byId[c.Id] = entry;
            }
            return snap;
        }
    }
}
