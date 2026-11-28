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
    /// GL-batched vertex dot renderer. Uses GL.QUADS to draw all vertices in a single
    /// draw call with camera-facing billboarded quads, instead of one Handles.DotHandleCap
    /// per vertex (which is extremely slow on high-poly meshes).
    /// </summary>
    public static class VertexRenderer
    {
        static Material _dotMaterial;
        static Material _dotMaterialXray;

        static readonly Color SelectedColor = new Color(1f, 0.6f, 0.1f, 1f);
        static readonly Color ActiveColor = new Color(1f, 1f, 1f, 1f);
        static readonly Color ClippingColor = new Color(1f, 0.1f, 0.1f, 1f);
        static readonly Color SymmetryMirrorColor = new Color(0.4f, 0.75f, 1f, 0.85f);
        static readonly Color UnselectedColor = new Color(0.4f, 0.4f, 0.4f, 0.35f);

        static Material GetDotMaterial(bool xray)
        {
            ref Material mat = ref (xray ? ref _dotMaterialXray : ref _dotMaterial);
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

        public static void Draw(MeshEditorSession session, SceneView sceneView)
        {
            Draw(session, sceneView, useDisplayPositions: false);
        }

        public static void Draw(MeshEditorSession session, SceneView sceneView, bool useDisplayPositions)
        {
            var data = session.EditData;
            var sel = session.Selection;
            var clip = session.ClippingDetector;
            var prop = session.Proportional;
            Camera cam = sceneView.camera;

            // Base pixel radius for dots (in screen pixels)
            float basePx = 3f;

            // Compute symmetry mirror vertices for visual highlighting
            var mirrors = session.GetSymmetryMirrorVertices();

            // The proportional tint (cached — only rebuilt when what a transform would apply changed)
            UpdateTintCache(session, prop);
            var mirrorPropWeights = _cachedMirrorPropWeights;

            Material mat = GetDotMaterial(session.XRayMode);
            mat.SetPass(0);

            // Camera basis vectors for billboarding
            Vector3 camRight = cam.transform.right;
            Vector3 camUp = cam.transform.up;

            GL.PushMatrix();
            GL.LoadProjectionMatrix(cam.projectionMatrix);
            GL.modelview = cam.worldToCameraMatrix;
            GL.Begin(GL.QUADS);

            var emitState = new EmitState { mirrors = mirrors, mirrorPropWeights = mirrorPropWeights, useDisplay = useDisplayPositions && data.HasDisplayPositions };

            if (session.ShowAllVertices)
            {
                for (int w = 0; w < data.Weld.WeldedCount; w++)
                    if (data.VertexHidden == null || !data.VertexHidden(w))   // hidden (Docs/30)
                        EmitVertex(w, data, sel, clip, prop, emitState, cam, camRight, camUp, basePx);
            }
            else
            {
                // Track which vertices we've already emitted to avoid duplicates
                var emitted = new HashSet<int>();

                // Selected vertices
                foreach (int w in sel.Selected)
                {
                    if (emitted.Add(w))
                        EmitVertex(w, data, sel, clip, prop, emitState, cam, camRight, camUp, basePx);
                }

                // Symmetry mirror vertices (light blue highlights)
                foreach (int w in mirrors)
                {
                    if (emitted.Add(w))
                        EmitVertex(w, data, sel, clip, prop, emitState, cam, camRight, camUp, basePx);
                }

                // Proportional-affected vertices (their own weight)
                foreach (var kv in _cachedDirectPropWeights)
                {
                    if (emitted.Add(kv.Key))
                        EmitVertex(kv.Key, data, sel, clip, prop, emitState, cam, camRight, camUp, basePx);
                }

                // Mirror-side proportional gradient vertices
                foreach (var kv in mirrorPropWeights)
                {
                    if (emitted.Add(kv.Key))
                        EmitVertex(kv.Key, data, sel, clip, prop, emitState, cam, camRight, camUp, basePx);
                }

                // Clipping vertices
                if (clip.HasClipping)
                {
                    foreach (int w in clip.ClippingVertices)
                    {
                        if (emitted.Add(w))
                            EmitVertex(w, data, sel, clip, prop, emitState, cam, camRight, camUp, basePx);
                    }
                }
            }

            GL.End();
            GL.PopMatrix();
        }

        // ── The proportional tint, cached (rebuilt only when what a transform would apply changed) ──
        static Dictionary<int, float> _cachedDirectPropWeights = new Dictionary<int, float>();
        static Dictionary<int, float> _cachedMirrorPropWeights = new Dictionary<int, float>();
        static int _tintVersion = -1;
        static uint _tintSelection;
        static bool _tintEnabled;

        /// <summary>
        /// The session's end: the cached tint goes, sized by the last field, and the next session
        /// fills it afresh. Its keys are the session's own counters, so a new session could match
        /// them by chance and show the ended session's tint.
        /// MeshEditorSceneViewHandler.DropToolsAfterSession calls it.
        /// </summary>
        internal static void DropTintCache()
        {
            _cachedDirectPropWeights = new Dictionary<int, float>();
            _cachedMirrorPropWeights = new Dictionary<int, float>();
            _tintVersion = -1;
        }

        static void UpdateTintCache(MeshEditorSession session, ProportionalEdit prop)
        {
            if (prop.Version == _tintVersion && session.Selection.ChangeCounter == _tintSelection && prop.Enabled == _tintEnabled)
                return;
            ProportionalTint.Fill(session, _cachedDirectPropWeights, _cachedMirrorPropWeights);
            _tintVersion = prop.Version;
            _tintSelection = session.Selection.ChangeCounter;
            _tintEnabled = prop.Enabled;
        }

        struct EmitState
        {
            public HashSet<int> mirrors;
            public Dictionary<int, float> mirrorPropWeights;
            public bool useDisplay;
        }

        static void EmitVertex(int w, EditableMeshData data, VertexSelection sel,
            ClippingDetector clip, ProportionalEdit prop, EmitState state,
            Camera cam, Vector3 camRight, Vector3 camUp, float basePx)
        {
            Vector3 worldPos = state.useDisplay
                ? data.GetDisplayWorldPosition(w)
                : data.GetWorldPosition(w);
            Vector3 screenPos = cam.WorldToScreenPoint(worldPos);
            if (screenPos.z <= 0) return;

            // Classify (priority: active > clipping > selected > symmetry mirror > mirror proportional > proportional > unselected)
            Color color;
            float sizeMul;
            if (w == sel.ActiveVertex)
            {
                color = ActiveColor;
                sizeMul = 1.5f;
            }
            else if (clip.ClippingVertices.Contains(w))
            {
                color = ClippingColor;
                sizeMul = 1.3f;
            }
            else if (sel.IsSelected(w))
            {
                color = SelectedColor;
                sizeMul = 1.2f;
            }
            else if (state.mirrors.Contains(w))
            {
                color = SymmetryMirrorColor;
                sizeMul = 1.2f;
            }
            else if (state.mirrorPropWeights.TryGetValue(w, out float mirrorWeight))
            {
                // Mirror-side proportional gradient: gray → light blue
                color = Color.Lerp(UnselectedColor, SymmetryMirrorColor, mirrorWeight);
                sizeMul = 1f + 0.2f * mirrorWeight;
            }
            else if (_cachedDirectPropWeights.TryGetValue(w, out float weight))
            {
                color = Color.Lerp(UnselectedColor, SelectedColor, weight);
                sizeMul = 1f + 0.2f * weight;
            }
            else
            {
                color = UnselectedColor;
                sizeMul = 1f;
            }

            // World-space half-size: convert pixel radius to world units at this depth
            float dist = Vector3.Distance(cam.transform.position, worldPos);
            float worldPxSize = dist * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) * 2f / cam.pixelHeight;
            float halfSize = worldPxSize * basePx * sizeMul;

            Vector3 r = camRight * halfSize;
            Vector3 u = camUp * halfSize;

            GL.Color(color);
            GL.Vertex(worldPos - r - u);
            GL.Vertex(worldPos - r + u);
            GL.Vertex(worldPos + r + u);
            GL.Vertex(worldPos + r - u);
        }

        // ── Mirror Debug Colors ──
        // Mode 0: Match quality
        static readonly Color DebugCenter = new Color(0f, 1f, 1f, 1f);       // Cyan
        static readonly Color DebugImageLinked = new Color(0f, 0.8f, 1f, 1f);  // Light Blue: reached through the mirror (Mirror Links)
        static readonly Color DebugPosition = new Color(0f, 1f, 0f, 1f);     // Green
        static readonly Color DebugUnmatched = new Color(1f, 0f, 0f, 1f);    // Red
        // Mode 3: Distance (Core/SymmetryCheck's bands), as OverlayRenderer's palette 8-11
        static readonly Color[] DebugDistance =
        {
            new Color(0.2f, 0.9f, 0.3f, 1f), new Color(1f, 0.85f, 0.2f, 1f), new Color(1f, 0.15f, 0.1f, 1f), new Color(0.85f, 0.3f, 1f, 1f),
        };
        public static void DrawMirrorDebug(MeshEditorSession session, SceneView sceneView, bool useDisplayPositions)
        {
            var data = session.EditData;
            Camera cam = sceneView.camera;
            float basePx = 3.5f;

            // Collect active symmetry map (prefer X, then Y, then Z)
            SymmetryMap activeMap = null;
            if (session.SymmetryXEnabled) activeMap = session.SymmetryX;
            else if (session.SymmetryYEnabled) activeMap = session.SymmetryY;
            else if (session.SymmetryZEnabled) activeMap = session.SymmetryZ;

            if (activeMap == null || activeMap.MatchQualities == null) return;

            int mode = session.MirrorDebugMode;
            object links = mode == 2 ? OverlayRenderer.MirrorLinkSource(session, activeMap) : null;
            SymmetryCheck check = mode == 3 ? session.DistanceViewCheck((int)activeMap.Axis) : null;
            if (check != null && check.Distance.Length != data.Weld.WeldedCount) check = null;
            if (mode == 3 && check == null) return;
            bool useDisplay = useDisplayPositions && data.HasDisplayPositions;

            Material mat = GetDotMaterial(session.XRayMode);
            mat.SetPass(0);

            Vector3 camRight = cam.transform.right;
            Vector3 camUp = cam.transform.up;

            GL.PushMatrix();
            GL.LoadProjectionMatrix(cam.projectionMatrix);
            GL.modelview = cam.worldToCameraMatrix;
            GL.Begin(GL.QUADS);

            for (int w = 0; w < data.Weld.WeldedCount; w++)
            {
                Vector3 worldPos = useDisplay
                    ? data.GetDisplayWorldPosition(w)
                    : data.GetWorldPosition(w);
                Vector3 screenPos = cam.WorldToScreenPoint(worldPos);
                if (screenPos.z <= 0) continue;

                Color color;
                if (check != null)
                    color = DebugDistance[(int)check.BandOf(w)];
                else
                {
                    // Mode 0: Match quality (default). Mode 2, Mirror Links: an unmatched vertex the
                    // mirror still reaches is light blue (Docs/34). Mode 1, the sides, went in 2.0.85
                    // and draws as mode 0.
                    switch ((byte)activeMap.GetMatchQuality(w))
                    {
                        case (byte)MirrorMatchQuality.Center: color = DebugCenter; break;
                        case (byte)MirrorMatchQuality.Position: color = DebugPosition; break;
                        default: color = links != null && OverlayRenderer.IsLinked(links, w) ? DebugImageLinked : DebugUnmatched; break;
                    }
                }

                float dist = Vector3.Distance(cam.transform.position, worldPos);
                float worldPxSize = dist * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) * 2f / cam.pixelHeight;
                float halfSize = worldPxSize * basePx;

                Vector3 r2 = camRight * halfSize;
                Vector3 u = camUp * halfSize;

                GL.Color(color);
                GL.Vertex(worldPos - r2 - u);
                GL.Vertex(worldPos - r2 + u);
                GL.Vertex(worldPos + r2 + u);
                GL.Vertex(worldPos + r2 - u);
            }

            GL.End();
            GL.PopMatrix();
        }
    }
}
