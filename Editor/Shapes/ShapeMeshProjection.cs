using System;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Shapes
{
    /// <summary>
    /// The only code that writes blendshape frames or basis positions onto a Unity Mesh.
    /// A Mesh is always a projection of the document: the working mesh shown in the Scene
    /// view, or the clean mesh written to disk. Unity's blendshape API is append-only, so
    /// every frame change is a clear-and-rebuild, and keeping that in one place is what lets
    /// the document stay authoritative.
    ///
    /// A frame or a basis whose length is not the mesh's vertex count is an error, never a skip
    /// (Docs/24, the silent drops): until 2.0.30 such a frame was left out and such a basis was
    /// not written, without a word, so a remap mistake would have saved a mesh missing a shape or
    /// keeping its old positions.
    /// </summary>
    public static class ShapeMeshProjection
    {
        /// <summary>
        /// Rebuild the mesh's blendshape stack from the committed frames (drafts with no
        /// committed data are skipped). Working deltas are not included: they are shown
        /// through the edit buffer, not through frames.
        /// </summary>
        public static void SyncFrames(ShapeDocument doc, Mesh mesh, ICollection<ShapeId> skip = null)
        {
            if (doc == null || mesh == null) return;

            mesh.ClearBlendShapes();
            int vertexCount = mesh.vertexCount;
            for (int c = 0; c < doc.Channels.Count; c++)
            {
                ShapeChannel channel = doc.Channels[c];
                if (skip != null && skip.Contains(channel.Id)) continue;
                int frameCount = channel.FrameCount;
                for (int f = 0; f < frameCount; f++)
                {
                    ShapeFrame frame = channel.GetFrame(f);
                    if (frame?.DeltaVertices == null) continue;   // a draft with no committed data
                    RequireLength(frame.DeltaVertices, vertexCount, channel.Name, f, "deltas");
                    RequireLength(frame.DeltaNormals, vertexCount, channel.Name, f, "normal deltas");
                    RequireLength(frame.DeltaTangents, vertexCount, channel.Name, f, "tangent deltas");
                    mesh.AddBlendShapeFrame(channel.Name, frame.Weight,
                        frame.DeltaVertices, frame.DeltaNormals, frame.DeltaTangents);
                }
            }
        }

        /// <summary>Write the committed basis positions and normals onto a mesh (no frames, no working delta).</summary>
        public static void ApplyBasis(ShapeDocument doc, Mesh mesh)
        {
            if (doc == null || mesh == null) return;
            int n = mesh.vertexCount;
            if (doc.Basis.PositionsSplit == null || doc.Basis.PositionsSplit.Length != n)
                throw new InvalidOperationException(
                    $"The basis has {doc.Basis.PositionsSplit?.Length ?? 0} positions; the mesh '{mesh.name}' has {n} vertices. " +
                    "Nothing was written onto it.");
            // An empty normals array is a mesh without normals (BasisLayer): nothing to write.
            bool hasNormals = doc.Basis.NormalsSplit != null && doc.Basis.NormalsSplit.Length > 0;
            if (hasNormals && doc.Basis.NormalsSplit.Length != n)
                throw new InvalidOperationException(
                    $"The basis has {doc.Basis.NormalsSplit.Length} normals; the mesh '{mesh.name}' has {n} vertices. " +
                    "Nothing was written onto it.");
            mesh.SetVertices(doc.Basis.PositionsSplit);
            // The basis normals are the document's own (read from the mesh, edited by no tool):
            // copied back, never recalculated.
            if (hasNormals)
                mesh.normals = doc.Basis.NormalsSplit;
            mesh.RecalculateBounds();
        }

        static void RequireLength(Vector3[] values, int vertexCount, string shape, int frame, string what)
        {
            if (values != null && values.Length != vertexCount)
                throw new InvalidOperationException(
                    $"Frame {frame} of shape '{shape}' has {values.Length} {what}; the mesh has {vertexCount} vertices. " +
                    "The shape was not left out: the whole projection stopped.");
        }

        /// <summary>
        /// Build a clean, persistable mesh: a copy of <paramref name="template"/> (which
        /// supplies triangles, UVs, bone weights, bind poses, and so on) with the committed
        /// basis as its vertex buffer and the committed frames as its blendshapes. No preview
        /// or uncommitted state can leak in, because none of it is read here. Commit what
        /// should be saved before calling this.
        /// </summary>
        /// <param name="skip">Channels to leave out, such as shapes a save would not write.</param>
        public static Mesh BuildPersistMesh(ShapeDocument doc, Mesh template, ICollection<ShapeId> skip = null)
        {
            if (doc == null || template == null) return null;
            Mesh clean = UnityEngine.Object.Instantiate(template);
            clean.name = template.name;
            ApplyBasis(doc, clean);
            SyncFrames(doc, clean, skip);
            clean.RecalculateBounds();
            return clean;
        }
    }
}
