using BaviGeometry.MeshEditor.Core;

namespace BaviGeometry.MeshEditor
{
    public partial class MeshEditorSession
    {
        // ── THE SHAPE DISPLACEMENT HEATMAP (Docs/32) ──
        //
        // The numbers (Core/ShapeDisplacement.cs) follow the edit buffer and the shapes; the overlay
        // draws them as a tint (Rendering/Overlay), the settings behind the ▾ read them (DisplacementLegend, DisplacementSettingsPopup).

        readonly ShapeDisplacement _displacement = new ShapeDisplacement();

        /// <summary>The heatmap's numbers, brought up to date. Measured on the whole session, so not inside a mesh view.</summary>
        internal ShapeDisplacement Displacement
        {
            get
            {
                if (EditSet?.Data != null && !InOwnerContext) _displacement.Update(EditSet.Data, EditSet.Owners);
                return _displacement;
            }
        }

        /// <summary>What the heatmap measures, for its legend: the shape's name, the basis's unsaved edits, or how many meshes.</summary>
        internal string DisplacementSubject
        {
            get
            {
                if (EditSet == null) return "";
                if (EditSet.Owners.Count > 1)
                {
                    int shapes = 0;
                    foreach (MeshEditOwner owner in EditSet.Owners) if (owner.Shapes != null && owner.Shapes.Cursor.IsChannel) shapes++;
                    return $"{EditSet.Owners.Count} meshes: {shapes} on a shape, {EditSet.Owners.Count - shapes} on the basis";
                }
                return Cursor.IsBasis ? "Basis: its unsaved edits" : $"Shape: {ActiveBlendShapeName}";
            }
        }
    }
}
