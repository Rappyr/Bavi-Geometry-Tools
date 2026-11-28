using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// ONE OUTPUT OF A SAVE, for <see cref="SafeMeshWriter"/>: the mesh to write and everything the
    /// writer needs to name it, find its lineage and carry its records.
    ///
    /// | Field | What | Who sets it |
    /// |---|---|---|
    /// | <see cref="Mesh"/> | The mesh object to write. The writer writes this object itself: after a successful write it is the asset | Every caller |
    /// | <see cref="From"/> | The mesh it was made from: decides the lineage it joins (rule 8), its parent link, and what a transfer carries | Every caller |
    /// | <see cref="Directory"/> | The folder, "Assets" or under it. Null: the generated layout decides (<see cref="GeneratedLayout"/>, 2.0.92) | The Mesh Editor for a new mesh (its operation's folder); tests |
    /// | <see cref="Root"/> | With no <see cref="Directory"/>: the folder the user chose for new meshes, the layout's root; null: Bavi-Generated beside the model | The project setting, a transfer window's Choose… |
    /// | <see cref="ModelGuid"/> | The model a new lineage belongs to (<see cref="MeshLineage.ModelGuid"/>); the layout sets it | <see cref="GeneratedLayout"/>, the Mesh Editor for a new mesh |
    /// | <see cref="BaseName"/> | The lineage name asked for: <see cref="MeshNaming.LineageBaseName"/> of the mesh being saved | Every caller |
    /// | <see cref="FileTag"/> | Text between the base name and "_vN" in the file name only ("_Shirt"), not part of the lineage | Shape and Weight Transfer, the bakes |
    /// | <see cref="ObjectNamedAfterLineage"/> | Name the mesh object after its lineage ("Body"), not after its file ("Body_Shirt_v3"), as the transfers always did. Unity renames a reimported asset after its file, so no code relies on the name: outputs are told by their label, lineages found by identity | Shape and Weight Transfer, the bakes |
    /// | <see cref="Operation"/> | What made it, for the version record | Every caller |
    /// | <see cref="IsNewMesh"/> | A mesh new to the project (a separated piece, a Join result): its lineage name must be unused, and it is written first | Docs/24 phases 4, 5 |
    /// | <see cref="StartsLineage"/> | An existing mesh whose faces this save changed: a new lineage (origin Branched) under a name unused in <see cref="Directory"/>, linked to <see cref="From"/>, keeping its source (G-5, 2.0.94) | The Mesh Editor |
    /// | <see cref="Groups"/>, <see cref="GroupsSplitToWelded"/> | Custom and mask groups, one weight per welded vertex, with the weld that maps them; null groups: carry <see cref="From"/>'s group file | The Mesh Editor |
    /// | <see cref="Polygons"/>, <see cref="PolygonSource"/> | The polygon record (Docs/25); null: none, or <see cref="From"/>'s with <see cref="CarryRecordsFromFrom"/> | The Mesh Editor |
    /// | <see cref="Weld"/> | The weld record (<see cref="MeshWeld"/>): the welded id of each split vertex; null writes none | The Mesh Editor; carried by transfers |
    /// | <see cref="CarryRecordsFromFrom"/> | Take the polygon and weld records from <see cref="From"/>'s file when the output has its triangles | Transfers and bakes: they keep the triangles |
    /// | <see cref="Labels"/> | Asset labels to add | Transfers (their output label) |
    /// | <see cref="JoinedInputs"/> | A Join's other inputs: the meshes its switched-off inputs show. Recorded as further parents of a new lineage's first version, after <see cref="From"/>'s, and the lineage begins as Joined (2.1.0, Docs/46: Restore names a Join's inputs; a Delete after the Join was recorded as Separated). The same list with the same meaning, more complete: no new lineage number (Docs/48) | The Mesh Editor |
    /// </summary>
    public sealed class MeshWriteRequest
    {
        public Mesh Mesh;
        public Mesh From;
        public string Directory;
        public string Root;
        public string ModelGuid = "";
        public string BaseName;
        public string FileTag = "";
        public bool ObjectNamedAfterLineage;
        public MeshOperation Operation = MeshOperation.Edit;
        public bool IsNewMesh;
        public bool StartsLineage;
        public IReadOnlyList<VertexGroup> Groups;
        public int[] GroupsSplitToWelded;
        public PolygonData Polygons;
        public PolygonSourceInfo PolygonSource;
        public int[] Weld;
        public bool CarryRecordsFromFrom;
        public string[] Labels;
        public IReadOnlyList<Mesh> JoinedInputs;
    }
}
