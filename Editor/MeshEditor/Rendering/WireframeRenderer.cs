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
    /// GL-based wireframe overlay for the editable mesh.
    /// </summary>
    public static class WireframeRenderer
    {
        static Material _lineMaterial;
        static Material _lineMaterialXray;

        static readonly Color WireColor = new Color(0.2f, 0.6f, 1f, 0.15f);
        static readonly Color WireColorXray = new Color(0.2f, 0.6f, 1f, 0.08f);

        static Material GetLineMaterial(bool xray)
        {
            ref Material mat = ref (xray ? ref _lineMaterialXray : ref _lineMaterial);
            if (mat == null)
            {
                Shader shader = Shader.Find("Hidden/Internal-Colored");
                mat = new Material(shader)
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                mat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
                mat.SetInt("_ZWrite", 0);
                mat.SetInt("_ZTest", xray
                    ? (int)UnityEngine.Rendering.CompareFunction.Always
                    : (int)UnityEngine.Rendering.CompareFunction.LessEqual);
            }
            return mat;
        }

        public static void Draw(EditableMeshData data, bool xray = false)
        {
            Draw(data, xray, useDisplayPositions: false);
        }

        public static void Draw(EditableMeshData data, bool xray, bool useDisplayPositions)
        {
            if (data == null || data.EdgeIndices == null) return;

            bool useDisplay = useDisplayPositions && data.HasDisplayPositions;

            Material mat = GetLineMaterial(xray);
            mat.SetPass(0);

            GL.PushMatrix();
            GL.MultMatrix(useDisplay ? data.DisplayLocalToWorld : data.LocalToWorld);
            GL.Begin(GL.LINES);
            GL.Color(xray ? WireColorXray : WireColor);

            int[] edges = data.EdgeIndices;
            Vector3[] positions = useDisplay ? data.DisplayPositions : data.Positions;

            // Hidden vertices (Docs/30): their edges are not drawn.
            System.Func<int, bool> hidden = data.VertexHidden;
            int[] toWelded = data.Weld?.OriginalToWelded;
            for (int i = 0; i < edges.Length; i += 2)
            {
                if (hidden != null && toWelded != null && (hidden(toWelded[edges[i]]) || hidden(toWelded[edges[i + 1]]))) continue;
                GL.Vertex(positions[edges[i]]);
                GL.Vertex(positions[edges[i + 1]]);
            }

            GL.End();
            GL.PopMatrix();
        }
    }
}
