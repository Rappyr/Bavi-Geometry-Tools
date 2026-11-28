using BaviGeometry.Common;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace BaviGeometry.MeshEditor.Rendering
{
    /// <summary>
    /// GPU-accelerated vertex dot renderer. Replaces the GL.QUADS path in VertexRenderer
    /// for meshes where the per-vertex CPU overhead is too high (100K+ verts).
    ///
    /// Pipeline:
    /// 1. Upload vertex positions + flags to GPU (only when dirty)
    /// 2. Compute shader: transform, classify, frustum-cull, emit VertexDot per visible vertex
    /// 3. DrawProceduralIndirect: vertex shader reads VertexDot buffer, emits billboard quads
    ///
    /// Falls back to VertexRenderer (GL.QUADS) if compute shaders are not supported.
    /// </summary>
    public class VertexGPURenderer : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct VertexInput
        {
            public Vector3 localPos;
            public uint flags;
            public float propWeight;
            public float mirrorPropWeight;
            public float groupWeight;
        }

        // GPU buffers
        ComputeBuffer _vertexBuffer;       // VertexInput[]
        ComputeBuffer _dotBuffer;          // AppendStructuredBuffer<VertexDot>
        ComputeBuffer _indirectArgsBuffer; // DrawProceduralIndirect args
        ComputeBuffer _countBuffer;        // CopyCount target

        // Shaders
        ComputeShader _computeShader;
        Material _drawMaterial;
        int _csKernel;

        // Capacity tracking
        int _bufferCapacity;

        // Dirty tracking
        uint _lastSelCounter;
        int _lastActiveTag;
        int _lastPropVersion;
        int _lastMpwSymFlags;
        int _lastMeshVersion;
        bool _flagsDirty = true;
        bool _positionsDirty = true;

        // CPU-side staging array (reused)
        VertexInput[] _staged;

        // Struct sizes (must match compute shader)
        const int VertexInputStride = 28; // float3(12) + uint(4) + float(4) + float(4) + float(4) = 28
        const int VertexDotStride = 32;   // float3(12) + float4(16) + float(4) = 32

        static readonly Color SelectedColor = new Color(1f, 0.6f, 0.1f, 1f);
        static readonly Color ActiveColor = new Color(1f, 1f, 1f, 1f);
        static readonly Color ClippingColor = new Color(1f, 0.1f, 0.1f, 1f);
        static readonly Color SymmetryMirrorColor = new Color(0.4f, 0.75f, 1f, 0.85f);
        static readonly Color UnselectedColor = new Color(0.4f, 0.4f, 0.4f, 0.35f);

        const uint FLAG_SELECTED = 1;
        const uint FLAG_ACTIVE = 2;
        const uint FLAG_CLIPPING = 4;
        const uint FLAG_MIRROR = 8;

        public bool IsSupported => SystemInfo.supportsComputeShaders;

        public bool Initialize()
        {
            if (!IsSupported) return false;

            _computeShader = LoadComputeShader();
            if (_computeShader == null) return false;

            _csKernel = _computeShader.FindKernel("CSMain");

            var shader = Shader.Find("Hidden/MeshEditor/VertexDots");
            if (shader == null) return false;
            _drawMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };

            _indirectArgsBuffer = new ComputeBuffer(4, sizeof(uint), ComputeBufferType.IndirectArguments);
            _countBuffer = new ComputeBuffer(1, sizeof(uint), ComputeBufferType.Raw);

            return true;
        }

        static ComputeShader LoadComputeShader()
        {
            string[] guids = AssetDatabase.FindAssets("VertexDots t:ComputeShader");
            foreach (var guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (path.Contains("MeshEditor"))
                    return AssetDatabase.LoadAssetAtPath<ComputeShader>(path);
            }
            return null;
        }

        public void MarkPositionsDirty() => _positionsDirty = true;
        public void MarkFlagsDirty() => _flagsDirty = true;
        public void MarkAllDirty() { _positionsDirty = true; _flagsDirty = true; }

        public void Draw(MeshEditorSession session, SceneView sceneView)
        {
            Draw(session, sceneView, useDisplayPositions: false);
        }

        public void Draw(MeshEditorSession session, SceneView sceneView, bool useDisplayPositions)
        {
            var data = session.EditData;
            var sel = session.Selection;
            var clip = session.ClippingDetector;
            var prop = session.Proportional;
            Camera cam = sceneView.camera;
            int vertCount = data.Weld.WeldedCount;

            if (vertCount == 0) return;

            EnsureBufferCapacity(vertCount);
            UpdateStagedData(session, data, sel, clip, prop, vertCount, useDisplayPositions);
            UploadAndDispatch(session, data, cam, vertCount, useDisplayPositions, session.ShowAllVertices);
            DrawDots(cam, session.XRayMode);
        }

        void EnsureBufferCapacity(int vertCount)
        {
            if (_bufferCapacity >= vertCount) return;

            int newCap = Mathf.NextPowerOfTwo(vertCount);

            _vertexBuffer?.Release();
            _dotBuffer?.Release();

            _vertexBuffer = new ComputeBuffer(newCap, VertexInputStride);
            _dotBuffer = new ComputeBuffer(newCap * 2, VertexDotStride, ComputeBufferType.Append);

            _staged = new VertexInput[newCap];
            _bufferCapacity = newCap;
            _positionsDirty = true;
            _flagsDirty = true;
        }

        static int ComputeActiveVertexTag(VertexSelection sel)
        {
            // ActiveVertex is not covered by ChangeCounter, so fold it in as
            // a secondary cheap signal (changes only when the active vertex
            // moves without a size change).
            unchecked { return sel.ActiveVertex * 31 + sel.Count; }
        }

        void UpdateStagedData(MeshEditorSession session, EditableMeshData data,
            VertexSelection sel, ClippingDetector clip, ProportionalEdit prop, int vertCount,
            bool useDisplayPositions)
        {
            uint selCounter = sel.ChangeCounter;
            int activeTag = ComputeActiveVertexTag(sel);
            // The mirror highlight follows the planes a drag actually mirrors (Side Lock X turns
            // X off) and the receiver's mask, neither of which moves the proportional version
            // with proportional editing off.
            session.GetToolMaskWeights();   // brings the mask signature up to date
            int symFlags;
            unchecked
            {
                symFlags = (session.IsMirrorAxisActive(0) ? 1 : 0)
                         | (session.IsMirrorAxisActive(1) ? 2 : 0)
                         | (session.IsMirrorAxisActive(2) ? 4 : 0);
                symFlags = symFlags * 31 + session.ToolMaskSignature;
            }

            bool selChanged = selCounter != _lastSelCounter || activeTag != _lastActiveTag;
            bool propChanged = prop.Version != _lastPropVersion;
            bool symChanged = symFlags != _lastMpwSymFlags;

            if (selChanged || symChanged || _flagsDirty)
            {
                RebuildFlags(session, data, sel, clip, prop, vertCount);
                _lastSelCounter = selCounter;
                _lastActiveTag = activeTag;
                _lastPropVersion = prop.Version;
                _lastMpwSymFlags = symFlags;
                _flagsDirty = false;
                _positionsDirty = true; // flags changed means full re-upload
            }
            else if (propChanged)
            {
                // Only the proportional weights moved — a radius drag does this every frame. Touch
                // the vertices tinted before and after, not every vertex; positions are unchanged.
                Retint(session, vertCount);
                _lastPropVersion = prop.Version;
            }

            // Detect position changes via MeshVersion (avoids copying all positions
            // on idle Repaint frames when nothing changed)
            int meshVer = data.MeshVersion;
            if (meshVer != _lastMeshVersion)
            {
                _positionsDirty = true;
                _lastMeshVersion = meshVer;
            }

            if (_positionsDirty)
            {
                bool useDisplay = useDisplayPositions && data.HasDisplayPositions;
                var positions = useDisplay ? data.DisplayWeldedPositions : data.WeldedPositions;
                for (int w = 0; w < vertCount; w++)
                    _staged[w].localPos = positions[w];
                _positionsDirty = false;
            }
        }

        void RebuildFlags(MeshEditorSession session, EditableMeshData data,
            VertexSelection sel, ClippingDetector clip, ProportionalEdit prop, int vertCount)
        {
            var mirrors = session.GetSymmetryMirrorVertices();
            ClearTint();
            ProportionalTint.Fill(session, _tintDirect, _tintMirror, vertCount, _tinted);

            // Clear flags and weights
            for (int w = 0; w < vertCount; w++)
            {
                _staged[w].flags = 0;
                _staged[w].propWeight = 0f;
                _staged[w].mirrorPropWeight = 0f;
                _staged[w].groupWeight = 0f;
            }

            if (sel.ActiveVertex >= 0 && sel.ActiveVertex < vertCount)
                _staged[sel.ActiveVertex].flags |= FLAG_ACTIVE;

            foreach (int w in sel.Selected)
            {
                if ((uint)w < (uint)vertCount)
                    _staged[w].flags |= FLAG_SELECTED;
            }

            if (clip.HasClipping)
            {
                foreach (int w in clip.ClippingVertices)
                {
                    if ((uint)w < (uint)vertCount)
                        _staged[w].flags |= FLAG_CLIPPING;
                }
            }

            foreach (int w in mirrors)
            {
                if ((uint)w < (uint)vertCount)
                    _staged[w].flags |= FLAG_MIRROR;
            }

            // The proportional tint: what a transform pressed now would write (ProportionalTint).
            StageTint();

            // Group weight visualization
            if (session.DrawsGroupWeights)
            {
                var activeGroup = session.GetDisplayedGroupWeights();
                if (activeGroup != null)
                {
                    var weights = activeGroup;
                    int len = Mathf.Min(weights.Length, vertCount);
                    for (int w = 0; w < len; w++)
                        _staged[w].groupWeight = weights[w];
                }
            }
        }

        float[] _tintDirect = System.Array.Empty<float>();
        float[] _tintMirror = System.Array.Empty<float>();
        readonly List<int> _tinted = new List<int>();   // the vertices the tint arrays hold a value for

        /// <summary>Zero the tint arrays where they hold a value (sized to the mesh first).</summary>
        void ClearTint()
        {
            int n = _staged != null ? _staged.Length : 0;
            if (_tintDirect.Length < n)
            {
                _tintDirect = new float[n];
                _tintMirror = new float[n];
                _tinted.Clear();
            }
            for (int i = 0; i < _tinted.Count; i++)
            {
                int w = _tinted[i];
                if ((uint)w >= (uint)_tintDirect.Length) continue;
                _tintDirect[w] = 0f;
                _tintMirror[w] = 0f;
            }
            _tinted.Clear();
        }

        void StageTint()
        {
            for (int i = 0; i < _tinted.Count; i++)
            {
                int w = _tinted[i];
                if ((uint)w >= (uint)_staged.Length) continue;
                _staged[w].propWeight = _tintDirect[w];
                _staged[w].mirrorPropWeight = _tintMirror[w];
            }
        }

        /// <summary>The proportional weights alone: unstage the last tint, fill the new one, stage it.</summary>
        void Retint(MeshEditorSession session, int vertCount)
        {
            for (int i = 0; i < _tinted.Count; i++)
            {
                int w = _tinted[i];
                if ((uint)w >= (uint)vertCount) continue;
                _staged[w].propWeight = 0f;
                _staged[w].mirrorPropWeight = 0f;
            }
            ClearTint();
            ProportionalTint.Fill(session, _tintDirect, _tintMirror, vertCount, _tinted);
            StageTint();
        }

        void UploadAndDispatch(MeshEditorSession session, EditableMeshData data, Camera cam, int vertCount, bool useDisplayPositions, bool showAll)
        {
            // Upload staged data
            _vertexBuffer.SetData(_staged, 0, 0, vertCount);

            // Reset append counter
            _dotBuffer.SetCounterValue(0);

            // When using display positions, they're already in world space — use identity
            bool useDisplay = useDisplayPositions && data.HasDisplayPositions;
            Matrix4x4 l2w = useDisplay ? data.DisplayLocalToWorld : data.LocalToWorld;

            // Set compute uniforms
            _computeShader.SetBuffer(_csKernel, "_Vertices", _vertexBuffer);
            _computeShader.SetBuffer(_csKernel, "_OutputDots", _dotBuffer);
            _computeShader.SetInt("_VertexCount", vertCount);
            _computeShader.SetMatrix("_LocalToWorld", l2w);
            _computeShader.SetVector("_CamPos", cam.transform.position);
            _computeShader.SetInt("_ShowAll", showAll ? 1 : 0);
            _computeShader.SetInt("_ShowGroupWeights", session.DrawsGroupWeights ? 1 : 0);

            float fovFactor = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) * 2f / cam.pixelHeight;
            _computeShader.SetFloat("_CamFOVFactor", fovFactor);
            _computeShader.SetFloat("_BasePx", 3f);
            _computeShader.SetFloat("_CamNear", cam.nearClipPlane);
            _computeShader.SetFloat("_CamFar", cam.farClipPlane);

            // Frustum planes
            Plane[] planes = GeometryUtility.CalculateFrustumPlanes(cam);
            var frustumArray = new Vector4[6];
            for (int i = 0; i < 6; i++)
            {
                Vector3 n = planes[i].normal;
                frustumArray[i] = new Vector4(n.x, n.y, n.z, planes[i].distance);
            }
            _computeShader.SetVectorArray("_FrustumPlanes", frustumArray);

            // Colors
            _computeShader.SetVector("_SelectedColor", (Vector4)SelectedColor);
            _computeShader.SetVector("_ActiveColor", (Vector4)ActiveColor);
            _computeShader.SetVector("_ClippingColor", (Vector4)ClippingColor);
            _computeShader.SetVector("_MirrorColor", (Vector4)SymmetryMirrorColor);
            _computeShader.SetVector("_UnselectedColor", (Vector4)UnselectedColor);

            // Dispatch
            int threadGroups = Mathf.CeilToInt(vertCount / 256f);
            _computeShader.Dispatch(_csKernel, threadGroups, 1, 1);

            // Get visible dot count for indirect drawing.
            // Sync readback is acceptable for editor tooling.
            ComputeBuffer.CopyCount(_dotBuffer, _countBuffer, 0);
            uint[] countData = new uint[1];
            _countBuffer.GetData(countData);
            uint dotCount = countData[0];

            uint[] args = { dotCount * 6, 1, 0, 0 };
            _indirectArgsBuffer.SetData(args);
        }

        void DrawDots(Camera cam, bool xray)
        {
            _drawMaterial.SetBuffer("_DotBuffer", _dotBuffer);
            _drawMaterial.SetVector("_CamRight", cam.transform.right);
            _drawMaterial.SetVector("_CamUp", cam.transform.up);

            int passIndex = xray ? 1 : 0;
            _drawMaterial.SetPass(passIndex);

            Graphics.DrawProceduralIndirectNow(MeshTopology.Triangles, _indirectArgsBuffer);
        }

        public void Dispose()
        {
            _vertexBuffer?.Release();
            _dotBuffer?.Release();
            _indirectArgsBuffer?.Release();
            _countBuffer?.Release();

            if (_drawMaterial != null)
                UnityEngine.Object.DestroyImmediate(_drawMaterial);

            _vertexBuffer = null;
            _dotBuffer = null;
            _indirectArgsBuffer = null;
            _countBuffer = null;
            _drawMaterial = null;
            _bufferCapacity = 0;
        }
    }
}
