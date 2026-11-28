using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// ONE LIST's rows (Docs/50, the owner 2026-11-26): every mesh's groups of one view (Bones: bone and custom groups;
    /// Masks: masks) in sections, one per armature, one row per bone. No GUI: built from the session's meshes, so it is
    /// tested on its own.
    ///
    /// | Rule | Why |
    /// |---|---|
    /// | A section is the mesh picker's heading (<see cref="MeshPickerGroup"/>): an outfit prefab's root, a child of the avatar, or the avatar's own meshes | The owner: "grouping the lists/meshes into their relevant armature/rig"; the transfer windows' Active Shapes use the same headings |
    /// | A bone group's row is its bone (the Transform), never its name | Measured: within one armature Sio has two different `tail` bones; body and outfit share 29 to 45 names that are all different bones |
    /// | A custom group's or mask's row is its exact name in its section | They have no bone |
    /// | A mesh with two groups for one row (an AAO-merged mesh) is listed in <see cref="Row.Ambiguous"/>: a click paints none of them there | Never guess |
    /// | Rows in first-appearance order: the section's meshes in section order, each in its own order | Rows never move when one is chosen |
    /// </summary>
    internal sealed class OneListModel
    {
        internal sealed class Holder
        {
            public int Owner;
            public VertexGroup Group;
        }

        internal sealed class Row
        {
            public string Name;
            public VertexGroupType Kind;
            /// <summary>The bone of a bone group's row; null for custom groups and masks.</summary>
            public Transform Bone;
            /// <summary>
            /// Every mesh's group for this row. A bone row's list is shared by the rows of that bone in every section (a hat
            /// under its own heading skinned to the avatar's Head): the click, the lock and the menu reach them all.
            /// </summary>
            public List<Holder> Holders = new List<Holder>();
            /// <summary>Meshes that hold more than one group for this row: a click paints nothing there.</summary>
            public List<int> Ambiguous = new List<int>();

            /// <summary>The meshes a click paints: the holders that are not ambiguous.</summary>
            public IEnumerable<Holder> Painted()
            {
                foreach (Holder h in Holders) if (!Ambiguous.Contains(h.Owner)) yield return h;
            }

            public bool Holds(int owner)
            {
                foreach (Holder h in Holders) if (h.Owner == owner) return true;
                return false;
            }
        }

        internal sealed class Section
        {
            public string Key;
            public string Name;
            public Transform Top;
            public bool IsPrefab, IsAvatar;
            public string Badge => IsPrefab ? "prefab" : IsAvatar ? "avatar" : null;
            public readonly List<int> Owners = new List<int>();
            public readonly List<Row> Rows = new List<Row>();
        }

        public readonly List<Section> Sections = new List<Section>();
        public bool Masks;

        /// <summary>The section a mesh is in, or null.</summary>
        public Section SectionOf(int owner)
        {
            foreach (Section s in Sections) if (s.Owners.Contains(owner)) return s;
            return null;
        }

        /// <summary>The row a mesh's group is listed in, or null.</summary>
        public Row RowOf(int owner, VertexGroup group)
        {
            Section s = SectionOf(owner);
            if (s == null || group == null) return null;
            foreach (Row r in s.Rows)
                foreach (Holder h in r.Holders)
                    if (h.Owner == owner && h.Group == group) return r;
            return null;
        }

        /// <summary>
        /// The rows of one view. <paramref name="sectionOf"/> gives each mesh's section (key, name, object, badge); the
        /// meshes come in <paramref name="order"/> (the window's section order).
        /// </summary>
        public static OneListModel Build(IReadOnlyList<MeshEditOwner> owners, IEnumerable<MeshEditOwner> order, bool masks,
            Func<MeshEditOwner, (string Key, string Name, Transform Top, bool IsPrefab, bool IsAvatar)> sectionOf)
        {
            var model = new OneListModel { Masks = masks };
            model.Sections.AddRange(Group(order, sectionOf));
            // One holder list per bone across sections (see Row.Holders).
            var boneHolders = new Dictionary<Transform, (List<Holder>, List<int>)>();
            foreach (Section section in model.Sections)
            {
                var rows = new Dictionary<object, Row>();
                foreach (int ownerId in section.Owners)
                {
                    MeshEditOwner owner = owners[ownerId];
                    foreach (VertexGroup g in owner.Groups.Groups)
                    {
                        if (g == null || masks != (g.Type == VertexGroupType.Mask)) continue;
                        Transform bone = g.Type == VertexGroupType.Bone && (uint)g.BoneIndex < (uint)owner.Bones.Length ? owner.Bones[g.BoneIndex] : null;
                        object key = bone != null ? (object)bone : (g.Type == VertexGroupType.Mask ? "M\u0001" : g.Type == VertexGroupType.Bone ? "B\u0001" : "C\u0001") + g.Name;
                        if (!rows.TryGetValue(key, out Row row))
                        {
                            rows[key] = row = new Row { Name = g.Name, Kind = g.Type, Bone = bone };
                            if (bone != null)
                            {
                                if (!boneHolders.TryGetValue(bone, out var shared)) boneHolders[bone] = shared = (row.Holders, row.Ambiguous);
                                row.Holders = shared.Item1;
                                row.Ambiguous = shared.Item2;
                            }
                            section.Rows.Add(row);
                        }
                        if (row.Holds(ownerId) && !row.Ambiguous.Contains(ownerId)) row.Ambiguous.Add(ownerId);
                        row.Holders.Add(new Holder { Owner = ownerId, Group = g });
                    }
                }
            }
            return model;
        }

        /// <summary>
        /// The meshes in sections only, without rows: in <paramref name="order"/>, a section where its first mesh is. The
        /// per-mesh lists (Blendshapes, and Bones with One list off) are grouped by these too (the owner, 2026-11-26).
        /// </summary>
        public static List<Section> Group(IEnumerable<MeshEditOwner> order,
            Func<MeshEditOwner, (string Key, string Name, Transform Top, bool IsPrefab, bool IsAvatar)> sectionOf)
        {
            var sections = new List<Section>();
            var byKey = new Dictionary<string, Section>(StringComparer.Ordinal);
            foreach (MeshEditOwner owner in order)
            {
                var (key, name, top, isPrefab, isAvatar) = sectionOf(owner);
                if (!byKey.TryGetValue(key, out Section section))
                {
                    byKey[key] = section = new Section { Key = key, Name = name, Top = top, IsPrefab = isPrefab, IsAvatar = isAvatar };
                    sections.Add(section);
                }
                section.Owners.Add(owner.Id);
            }
            return sections;
        }
    }
}
