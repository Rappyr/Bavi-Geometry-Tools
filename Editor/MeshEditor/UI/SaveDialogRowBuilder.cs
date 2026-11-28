using System.Collections.Generic;
using BaviGeometry.Shapes;

namespace BaviGeometry.MeshEditor.UI
{
    /// <summary>What kind of row this is; drives the tag text, tooltip, and the revert action.</summary>
    public enum SaveRowKind
    {
        Existing,   // in the baseline; modified and/or renamed
        Removed,    // in the baseline, gone from the document
        NewBaked,   // added this session (Tab's new shape, + New Shape…, mirror, merge, mix, duplicate)
        BaseMesh,   // the basis changed (sculpted or rewritten)
    }

    /// <summary>
    /// One row of the save-changes dialog: one shape (by id) or the basis. Ticked = keep,
    /// unticked = revert to the baseline.
    /// </summary>
    public sealed class SaveDialogRow
    {
        public int OwnerId; public SaveRowKind Kind;
        public ShapeId Id;
        /// <summary>Current name, or the name a removed shape had, or "Base Mesh".</summary>
        public string DisplayName;
        /// <summary>The shape's own name, without the mesh's prefix a set's rows carry (2.0.93): a new mesh's row follows the row of this name.</summary>
        public string ShapeName;
        /// <summary>The baseline name when the shape was renamed; null otherwise.</summary>
        public string RenamedFrom;
        /// <summary>True for the cursor target.</summary>
        public bool IsActive;
        /// <summary>True when the shape has an uncommitted sculpt or rewritten frames.</summary>
        public bool HasDirtyContent;
        /// <summary>
        /// True for a shape added this session that is still empty. Its row starts unticked:
        /// saving leaves it out unless the user ticks it.
        /// </summary>
        public bool IsEmptyAddition;
    }

    /// <summary>
    /// Pure grouping logic for the save-changes dialog: one row per changed shape (by id),
    /// plus a "Base Mesh" row first when the basis changed. Reordered changes produce no row;
    /// order is always saved.
    /// </summary>
    public static class SaveDialogRowBuilder
    {
        public const string BaseMeshDisplayName = "Basis";

        public static List<SaveDialogRow> Build(ShapeDocument doc, ShapeSnapshot baseline, List<ShapeChange> changes)
        {
            var rows = new List<SaveDialogRow>();
            if (changes == null || changes.Count == 0) return rows;

            var byId = new Dictionary<ShapeId, SaveDialogRow>();
            SaveDialogRow baseMeshRow = null;

            foreach (ShapeChange c in changes)
            {
                switch (c.Kind)
                {
                    case ShapeChangeKind.Reordered:
                        continue;

                    case ShapeChangeKind.BasisChanged:
                        baseMeshRow ??= new SaveDialogRow
                        {
                            Kind = SaveRowKind.BaseMesh,
                            Id = ShapeId.None,
                            DisplayName = BaseMeshDisplayName,
                            IsActive = doc != null && doc.Cursor.IsBasis,
                            HasDirtyContent = true
                        };
                        continue;

                    case ShapeChangeKind.Removed:
                        if (!byId.ContainsKey(c.Id))
                        {
                            byId[c.Id] = new SaveDialogRow
                            {
                                Kind = SaveRowKind.Removed,
                                Id = c.Id,
                                DisplayName = c.Name
                            };
                        }
                        continue;
                }

                // Added / Modified / Renamed: one row per id, merged.
                if (!byId.TryGetValue(c.Id, out SaveDialogRow row))
                {
                    ShapeChannel channel = doc?.FindById(c.Id);
                    bool inBaseline = baseline != null && baseline.Contains(c.Id);
                    row = new SaveDialogRow
                    {
                        Kind = inBaseline ? SaveRowKind.Existing : SaveRowKind.NewBaked,
                        Id = c.Id,
                        DisplayName = c.Name,
                        IsActive = doc != null && doc.Cursor.IsChannel && doc.Cursor.Id == c.Id,
                        IsEmptyAddition = !inBaseline && channel != null && !channel.Dirty && channel.IsEmpty
                    };
                    byId[c.Id] = row;
                }

                if (c.Kind == ShapeChangeKind.Renamed) row.RenamedFrom = c.PreviousName;
                if (c.Kind == ShapeChangeKind.Modified || c.Kind == ShapeChangeKind.Added) row.HasDirtyContent = true;
            }

            if (baseMeshRow != null) rows.Add(baseMeshRow);

            // Document order for surviving shapes, then removed shapes in baseline order.
            if (doc != null)
            {
                for (int i = 0; i < doc.Channels.Count; i++)
                    if (byId.TryGetValue(doc.Channels[i].Id, out SaveDialogRow row) && row.Kind != SaveRowKind.Removed)
                        rows.Add(row);
            }
            foreach (KeyValuePair<ShapeId, SaveDialogRow> kvp in byId)
                if (kvp.Value.Kind == SaveRowKind.Removed) rows.Add(kvp.Value);

            return rows;
        }

        /// <summary>
        /// True when any row would write something. Rows for a shape added this session and left
        /// empty do not count: pressing Tab and leaving again has nothing to review.
        /// </summary>
        public static bool HasAnythingToSave(List<SaveDialogRow> rows)
        {
            if (rows == null) return false;
            foreach (SaveDialogRow row in rows)
                if (!row.IsEmptyAddition) return true;
            return false;
        }
    }
}
