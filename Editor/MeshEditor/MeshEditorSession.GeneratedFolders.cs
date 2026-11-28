using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// WHERE THE SESSION'S NEW MESHES GO (2.0.92, Docs/36). An operation that makes meshes (Separate,
    /// Duplicate, Join into a new mesh) chooses one folder per source mesh when it runs, beside the
    /// source's own folder: <c>Bavi-Generated/&lt;Model&gt;/Shirt separated 1/</c>. Since 2.0.93 the
    /// operations of one kind on one mesh share that folder until the next save. A number is never
    /// reused: the next save's folder is the next number. Everything else a save writes goes where the
    /// generated layout says (<see cref="GeneratedLayout"/>).
    /// </summary>
    public partial class MeshEditorSession
    {
        /// <summary>Every operation folder this session handed out; never released, so a number is never reused.</summary>
        internal readonly HashSet<string> ClaimedOperationFolders = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The operation folders handed out since the last save (2.0.93): one save's operations of one kind
        /// on one mesh share a folder, so 20 one-piece Separates of the Shirt make one folder, not 20.
        /// Emptied when a save writes; the next save's operations get the next number.
        /// </summary>
        internal readonly HashSet<string> OperationFoldersThisSave = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);

        /// <summary>The current operation's folder per source owner id; cleared when an operation starts.</summary>
        readonly Dictionary<int, NewMeshOrigin> _operationOrigins = new Dictionary<int, NewMeshOrigin>();

        /// <summary>The user said yes to the current operation's count question (more than <see cref="ManyNewMeshes"/>).</summary>
        bool _operationConfirmed;

        /// <summary>The words an operation folder carries after its source's name, in the menus' words.</summary>
        internal static string OperationWord(string label, MeshOperation operation)
        {
            if (operation == MeshOperation.Join) return "joined";
            switch (label)
            {
                case "Separate Selection": return "separated";
                case "Separate by Material": return "separated by material";
                case "Separate by Loose Parts": return "separated by loose parts";
                case DuplicateSelectionLabel: return "duplicated";
                case "Duplicate by Material": return "duplicated by material";
                default: return string.IsNullOrEmpty(label) ? "made" : label.ToLowerInvariant();
            }
        }

        /// <summary>
        /// The folder for what the running operation makes from <paramref name="source"/>, chosen once per
        /// operation and source; every mesh made from that source shares the returned object.
        /// </summary>
        internal NewMeshOrigin OriginForOperation(MeshEditOwner source, string label, MeshOperation operation)
        {
            if (_operationOrigins.TryGetValue(source.Id, out NewMeshOrigin known)) return known;
            UnityEngine.Mesh identity = source.SavedMesh != null ? source.SavedMesh : source.IsNew ? source.NewFrom : source.OriginMesh;
            // A new mesh not saved yet is named by its object, as its lineage will be; its own operation
            // folder is where the new one goes beside.
            bool unsavedPiece = source.WritesNewLineage;
            string sourceName = unsavedPiece ? OwnerName(source) : GeneratedLayout.DisplayName(identity);
            string beside = unsavedPiece ? source.MadeBy?.Folder : null;
            var origin = new NewMeshOrigin
            {
                Folder = GeneratedLayout.OperationFolder(identity, sourceName, beside, OperationWord(label, operation),
                    MeshOutputFolder.ForSaving, ClaimedOperationFolders, out string modelGuid, OperationFoldersThisSave),
                ModelGuid = modelGuid,
                Confirmed = _operationConfirmed
            };
            _operationOrigins[source.Id] = origin;
            return origin;
        }

        /// <summary>
        /// Where an existing mesh whose faces this save changed starts its new lineage (G-5, 2.0.94): this
        /// save's folder for it, by what changed the faces. After a Separate, the pieces' folder, so the rest
        /// sits beside its pieces; after a Join into it, the Join's; else <c>Body deleted 1</c>, then
        /// <c>Body split 1</c>. <paramref name="name"/> is the lineage's name: the mesh's own, without the
        /// <c>&lt;FBX&gt;_</c> prefix older lineages carry.
        /// </summary>
        internal string BranchFolder(MeshEditOwner owner, out string modelGuid, out string name)
        {
            UnityEngine.Mesh identity = owner.SavedMesh != null ? owner.SavedMesh : owner.OriginMesh;
            name = GeneratedLayout.SafeSegment(GeneratedLayout.DisplayName(identity));
            string word = BranchWord(owner.UnsavedOperations);
            return GeneratedLayout.OperationFolder(identity, GeneratedLayout.DisplayName(identity), null, word,
                MeshOutputFolder.ForSaving, ClaimedOperationFolders, out modelGuid, OperationFoldersThisSave);
        }

        /// <summary>The folder word for a mesh's own face changes: Join, then the latest Separate, then Delete, then Split.</summary>
        internal static string BranchWord(IReadOnlyList<TopologyOperationRecord> ops)
        {
            string separate = null;
            bool delete = false, join = false;
            foreach (TopologyOperationRecord op in ops)
            {
                if (op.Operation == MeshOperation.Join) join = true;
                else if (op.Operation == MeshOperation.Separate) separate = OperationWord(op.Label, op.Operation);
                else if (op.Operation == MeshOperation.Delete) delete = true;
            }
            return join ? "joined" : separate ?? (delete ? "deleted" : "split");
        }

        /// <summary>The folder a new mesh's first version goes to: its operation's, or one chosen now for a mesh that has none.</summary>
        internal string NewMeshFolder(MeshEditOwner owner, out string modelGuid)
        {
            if (owner.MadeBy != null && !string.IsNullOrEmpty(owner.MadeBy.Folder))
            {
                modelGuid = owner.MadeBy.ModelGuid ?? "";
                return owner.MadeBy.Folder;
            }
            string name = OwnerName(owner);
            return GeneratedLayout.OperationFolder(owner.NewFrom, name, null, "made", MeshOutputFolder.ForSaving, ClaimedOperationFolders, out modelGuid, OperationFoldersThisSave);
        }

        /// <summary>
        /// "<c>_Hair</c>" for a mesh not saved yet whose starting mesh an earlier mesh of the session also
        /// started from (two renderers showing one mesh): both versions go into the one lineage, and the
        /// file names tell them apart, as the transfers' do. "" otherwise, and once the mesh has a version
        /// of its own. Compared by the starting meshes, not the saved ones: the earlier mesh is saved first,
        /// a moment before this one. Until 2.0.92 each got a folder named with an owner id.
        /// </summary>
        internal string SharedSourceTag(MeshEditOwner owner)
        {
            if (owner == null || owner.IsNew || owner.Renderer == null || owner.SavedMesh != null) return "";
            UnityEngine.Mesh start = owner.OriginMesh;
            if (start == null) return "";
            foreach (MeshEditOwner other in EditSet.Owners)
                if (other != owner && !other.IsNew && other.Id < owner.Id && other.OriginMesh == start)
                    return "_" + MeshNaming.SanitiseFileName(MeshNaming.CanonicalBaseName(owner.Renderer.name));
            return "";
        }
    }
}
