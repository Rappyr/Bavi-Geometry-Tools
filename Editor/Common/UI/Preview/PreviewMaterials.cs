using UnityEngine;
using UnityEngine.Rendering;

namespace BaviGeometry.Common
{
    /// <summary>
    /// The materials a viewer draws with, all from one shader (<c>Common/Shaders/BaviPreview.shader</c>, 2.0.107):
    /// vertex colours lit from the viewer's eye, both sides of a face visible.
    ///
    /// | Material | Draws | Why |
    /// |---|---|---|
    /// | <see cref="Solid"/> | Opaque, with depth | The meshes themselves |
    /// | <see cref="SeeThrough"/> | Blended (alpha), no depth write, after the opaque meshes | A body the clothing can be seen through |
    /// | <see cref="Behind"/> | Blended (alpha), depth test Greater, last: only where something else is more than <see cref="BehindPull"/> in front | A clothing area inside the body, or behind the other leg, shows faintly; drawn over everything it read as being in front (a review, 2.0.107) |
    ///
    /// The caller owns what it gets and destroys it (<see cref="Object.DestroyImmediate(Object)"/>) when its viewer goes.
    /// </summary>
    public static class PreviewMaterials
    {
        public const string ShaderName = "Hidden/BaviGeometry/Preview";

        /// <summary>
        /// How far behind what is in front a face must lie for <see cref="Behind"/> to draw it (metres). 2026-11-18, the owner:
        /// with the GPU count, flicker "like z-fighting" as the camera moved: marked faces a fraction of a millimeter under
        /// another surface swapped in and out of view pixel by pixel. Shallower clipping keeps its color where it can be seen.
        /// </summary>
        public const float BehindPull = 0.001f;

        static Material Make(string name)
        {
            Shader shader = Shader.Find(ShaderName);
            return new Material(shader) { name = name, hideFlags = HideFlags.HideAndDontSave };
        }

        public static Material Solid() => Make("Bavi Preview Solid");

        /// <summary>See-through at <paramref name="alpha"/>; drawn after the opaque meshes.</summary>
        public static Material SeeThrough(float alpha)
        {
            Material m = Make("Bavi Preview See-through");
            m.SetColor("_Tint", new Color(1f, 1f, 1f, alpha));
            m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            m.SetFloat("_ZWrite", 0f);
            m.renderQueue = 3000;
            return m;
        }

        /// <summary>
        /// A mesh's edges (a lines submesh) in <paramref name="colour"/>, over the meshes: blended, no depth write, the depth
        /// test passing where the edge is on the surface (2.0.108, the viewer's wireframe).
        /// </summary>
        public static Material Wire(Color colour)
        {
            Material m = Make("Bavi Preview Wire");
            m.SetColor("_Tint", colour);
            m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            m.SetFloat("_ZTest", (float)CompareFunction.LessEqual);
            m.SetFloat("_ZWrite", 0f);
            m.renderQueue = 2900;
            return m;
        }

        /// <summary>Drawn last, faint (<paramref name="alpha"/>), only where something else is in front of it.</summary>
        public static Material Behind(float alpha)
        {
            Material m = Make("Bavi Preview Behind");
            m.SetColor("_Tint", new Color(1f, 1f, 1f, alpha));
            m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            m.SetFloat("_ZTest", (float)CompareFunction.Greater);
            m.SetFloat("_ZWrite", 0f);
            m.SetFloat("_Pull", BehindPull);
            m.renderQueue = 3100;
            return m;
        }
    }
}
