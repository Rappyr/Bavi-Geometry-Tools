namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// WHICH OPERATION MADE A NEW MESH, AND WHERE ITS FILES GO (2.0.92, Docs/36). Separate, Duplicate and
    /// Join choose one folder per source mesh when they run (<c>Shirt separated 1</c>), and every mesh
    /// they made from that source keeps this same object: the review's Files card, the save and a
    /// retry after a failed save all read the folder from here, so they cannot disagree, and a Join's
    /// renumbering or a re-entry cannot lose it (the owner carries it).
    /// </summary>
    internal sealed class NewMeshOrigin
    {
        /// <summary>The operation's folder: <c>&lt;model folder&gt;/&lt;source&gt; &lt;operation&gt; &lt;n&gt;</c>.</summary>
        public string Folder;

        /// <summary>The model the folder belongs to (<c>MeshLineage.ModelGuid</c> of the lineages written there).</summary>
        public string ModelGuid = "";

        /// <summary>The user was asked about this operation's count (more than 40 new meshes) and said yes.</summary>
        public bool Confirmed;
    }
}
