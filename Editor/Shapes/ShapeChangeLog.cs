using System;
using System.Collections.Generic;

namespace BaviGeometry.Shapes
{
    public enum ShapeChangeKind
    {
        /// <summary>The channel did not exist in the snapshot.</summary>
        Added,
        /// <summary>The channel existed in the snapshot and is gone now.</summary>
        Removed,
        /// <summary>Frames were rewritten by a command, or there is an uncommitted sculpt.</summary>
        Modified,
        /// <summary>The name differs from the snapshot.</summary>
        Renamed,
        /// <summary>The basis was rewritten, or there is an uncommitted basis sculpt.</summary>
        BasisChanged,
        /// <summary>Surviving channels are in a different order. Informational; order is always saved.</summary>
        Reordered
    }

    /// <summary>One difference between a document and its snapshot.</summary>
    public readonly struct ShapeChange : IEquatable<ShapeChange>
    {
        public readonly ShapeChangeKind Kind;
        /// <summary>The channel this change is about (None for BasisChanged / Reordered).</summary>
        public readonly ShapeId Id;
        /// <summary>Current name (for Removed: the name it had).</summary>
        public readonly string Name;
        /// <summary>Snapshot name when Kind is Renamed; otherwise null.</summary>
        public readonly string PreviousName;
        /// <summary>Snapshot index when Kind is Removed; otherwise -1.</summary>
        public readonly int SnapshotIndex;

        public ShapeChange(ShapeChangeKind kind, ShapeId id, string name, string previousName = null, int snapshotIndex = -1)
        {
            Kind = kind; Id = id; Name = name; PreviousName = previousName; SnapshotIndex = snapshotIndex;
        }

        public bool Equals(ShapeChange other) => Kind == other.Kind && Id == other.Id && string.Equals(Name, other.Name, StringComparison.Ordinal);
        public override bool Equals(object obj) => obj is ShapeChange c && Equals(c);
        public override int GetHashCode() => ((int)Kind * 397 ^ Id.GetHashCode()) * 31 ^ (Name?.GetHashCode() ?? 0);
        public override string ToString() => Kind == ShapeChangeKind.Renamed ? $"{Kind} {PreviousName} -> {Name}" : $"{Kind} {Name}";
    }

    /// <summary>
    /// Computes what changed between a document and its snapshot, by channel id. This replaces
    /// the old per-operation diff bookkeeping: because ids survive renames and rebuilds, one
    /// comparison at any moment gives the complete, consistent list.
    /// </summary>
    public static class ShapeChangeLog
    {
        public static List<ShapeChange> Diff(ShapeDocument doc, ShapeSnapshot snapshot)
        {
            var changes = new List<ShapeChange>();
            if (doc == null || snapshot == null) return changes;

            if (doc.Basis.Version != snapshot.BasisVersion || doc.Basis.HasWorkingDelta)
                changes.Add(new ShapeChange(ShapeChangeKind.BasisChanged, ShapeId.None, "<basis>"));

            var seen = new HashSet<ShapeId>();
            for (int i = 0; i < doc.Channels.Count; i++)
            {
                ShapeChannel c = doc.Channels[i];
                seen.Add(c.Id);
                ShapeSnapshot.Entry entry = snapshot.Find(c.Id);
                if (entry == null)
                {
                    changes.Add(new ShapeChange(ShapeChangeKind.Added, c.Id, c.Name));
                    continue;
                }

                if (!string.Equals(entry.Name, c.Name, StringComparison.Ordinal))
                    changes.Add(new ShapeChange(ShapeChangeKind.Renamed, c.Id, c.Name, entry.Name));

                if (c.FrameVersion != entry.FrameVersion || c.Dirty)
                    changes.Add(new ShapeChange(ShapeChangeKind.Modified, c.Id, c.Name));
            }

            for (int i = 0; i < snapshot.Entries.Count; i++)
            {
                ShapeSnapshot.Entry entry = snapshot.Entries[i];
                if (!seen.Contains(entry.Id))
                    changes.Add(new ShapeChange(ShapeChangeKind.Removed, entry.Id, entry.Name, null, entry.Index));
            }

            if (OrderOfSurvivorsDiffers(doc, snapshot))
                changes.Add(new ShapeChange(ShapeChangeKind.Reordered, ShapeId.None, "<order>"));

            return changes;
        }

        /// <summary>True when the relative order of channels present in both differs.</summary>
        public static bool OrderOfSurvivorsDiffers(ShapeDocument doc, ShapeSnapshot snapshot)
        {
            var docOrder = new List<ShapeId>();
            for (int i = 0; i < doc.Channels.Count; i++)
                if (snapshot.Contains(doc.Channels[i].Id)) docOrder.Add(doc.Channels[i].Id);

            var snapOrder = new List<ShapeId>();
            for (int i = 0; i < snapshot.Entries.Count; i++)
                if (doc.FindById(snapshot.Entries[i].Id) != null) snapOrder.Add(snapshot.Entries[i].Id);

            if (docOrder.Count != snapOrder.Count) return true;
            for (int i = 0; i < docOrder.Count; i++)
                if (docOrder[i] != snapOrder[i]) return true;
            return false;
        }

        /// <summary>True when there is anything to save or revert (ignores Reordered).</summary>
        public static bool HasChanges(ShapeDocument doc, ShapeSnapshot snapshot)
        {
            foreach (ShapeChange c in Diff(doc, snapshot))
                if (c.Kind != ShapeChangeKind.Reordered) return true;
            return false;
        }

        /// <summary>
        /// True when this change is a shape added this session that is still empty. Such a
        /// shape is not saved unless the exit review keeps it: it is what pressing Tab leaves
        /// behind when nothing was sculpted, so on its own it is nothing to save.
        /// </summary>
        public static bool IsEmptyAddition(ShapeDocument doc, ShapeChange change)
        {
            if (change.Kind != ShapeChangeKind.Added || doc == null) return false;
            ShapeChannel c = doc.FindById(change.Id);
            return c != null && !c.Dirty && c.IsEmpty;
        }

        /// <summary>
        /// True when something would actually be written: like <see cref="HasChanges"/>, but a
        /// shape added this session and still empty does not count.
        /// </summary>
        public static bool HasChangesToSave(ShapeDocument doc, ShapeSnapshot snapshot)
        {
            foreach (ShapeChange c in Diff(doc, snapshot))
            {
                if (c.Kind == ShapeChangeKind.Reordered) continue;
                if (IsEmptyAddition(doc, c)) continue;
                return true;
            }
            return false;
        }
    }
}
