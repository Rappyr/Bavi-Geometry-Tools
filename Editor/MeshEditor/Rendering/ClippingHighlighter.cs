using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.MeshEditor.TransformTools;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using BaviGeometry.MeshEditor;

namespace BaviGeometry.MeshEditor.Rendering
{
    /// <summary>
    /// Highlights clipping triangles with a red semi-transparent overlay.
    /// </summary>
    public static class ClippingHighlighter
    {
        static Material _triMaterial;

        static readonly Color ClipFillColor = new Color(1f, 0.1f, 0.1f, 0.25f);

        static Material GetTriMaterial()
        {
            if (_triMaterial == null)
            {
                Shader shader = Shader.Find("Hidden/Internal-Colored");
                _triMaterial = new Material(shader)
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                _triMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                _triMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                _triMaterial.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
                _triMaterial.SetInt("_ZWrite", 0);
                _triMaterial.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.LessEqual);
            }
            return _triMaterial;
        }

        public static void Draw(MeshEditorSession session)
        {
            var clip = session.ClippingDetector;
            if (!clip.HasClipping) return;

            var data = session.EditData;
            Material mat = GetTriMaterial();
            mat.SetPass(0);

            GL.PushMatrix();
            GL.MultMatrix(data.LocalToWorld);
            GL.Begin(GL.TRIANGLES);
            GL.Color(ClipFillColor);

            foreach (int triIdx in clip.ClippingTriangles)
            {
                int ti = triIdx * 3;
                GL.Vertex(data.Positions[data.Triangles[ti]]);
                GL.Vertex(data.Positions[data.Triangles[ti + 1]]);
                GL.Vertex(data.Positions[data.Triangles[ti + 2]]);
            }

            GL.End();
            GL.PopMatrix();
        }
    }
}
