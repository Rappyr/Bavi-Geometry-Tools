using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Rendering
{
    /// <summary>
    /// THE OVERLAY, DRAWN FROM GPU BUFFERS (Docs/23-overlay-and-selection.md): the wireframe
    /// (step M1), the selected edges and faces, and the vertex dots (steps M2 and M3), and the
    /// group weights shaded across the faces (step M6).
    ///
    /// | Buffer | Holds | Uploaded when |
    /// |---|---|---|
    /// | Positions | The picture's welded positions, in its source space (<see cref="Picture.SourceWelded"/>) | <see cref="Picture.Version"/> moves, or the picture's buffer is another array |
    /// | Edges, triangles | <see cref="SurfaceTopology"/>'s edge ends and corners | The topology is another object (once a session) |
    /// | Vertex flags | Selected, clipping, mirror partner | The selection, the mirror planes, the masks or the clipping changed, or <see cref="MarkStateDirty"/> |
    /// | Tint, weights | The proportional tint; the displayed group weight | The proportional field's version; the groups' versions |
    /// | Edge and face selection | Bit words from <see cref="ElementSelection"/> | Its version |
    /// | Mirror debug palette | A colour per vertex | The map or the view's mode |
    ///
    /// A repaint uploads only what moved and loops over no vertex: the GL wireframe it replaced
    /// sent every edge from the CPU on every repaint, and the dots' compute pass read its count
    /// back from the GPU on every repaint. The picture is the only source of positions (Docs/21).
    ///
    /// WHAT HIDES IT (the owner's decision 1; the only rule since 2.0.69). Each Scene view gets a
    /// texture of the session's own depth, drawn from the picture every repaint, and the overlay is
    /// hidden only behind the session's meshes, as picking tests it. In X-ray nothing hides it.
    ///
    /// Owned by the session, created at entry and disposed at its end, so no buffer outlives it.
    /// </summary>
    public sealed class OverlayRenderer : IDisposable
    {
        internal const string ShaderName = "Hidden/MeshEditor/Overlay";
        const int PassLines = 0, PassQuads = 2, PassFaces = 4, PassDots = 6, PassSessionDepth = 8, PassWeightFaces = 9;   // + 1: the "always" variant
        const int PassSurface = 11;   // + 1: the X-ray variant
        const int PassHeat = 13;      // + 1: the "always" variant (Docs/32)

        // The GL wireframe's colours, unchanged (WireframeRenderer).
        static readonly Color WireColor = new Color(0.2f, 0.6f, 1f, 0.15f);
        static readonly Color WireColorXray = new Color(0.2f, 0.6f, 1f, 0.08f);
        // The selection: the dots' orange (VertexGPURenderer's SelectedColor), on edges and faces.
        static readonly Color SelectedEdgeColor = new Color(1f, 0.6f, 0.1f, 0.95f);
        static readonly Color SelectedFaceColor = new Color(1f, 0.6f, 0.1f, 0.22f);
        // The dots' colours, unchanged (VertexGPURenderer).
        static readonly Color SelectedColor = new Color(1f, 0.6f, 0.1f, 1f);
        static readonly Color ActiveColor = new Color(1f, 1f, 1f, 1f);
        static readonly Color ClippingColor = new Color(1f, 0.1f, 0.1f, 1f);
        static readonly Color MirrorColor = new Color(0.4f, 0.75f, 1f, 0.85f);
        static readonly Color UnselectedColor = new Color(0.4f, 0.4f, 0.4f, 0.35f);
        // The mirror debug view's colours (VertexRenderer): 0 on the plane, 1 reached through the
        // mirror (Mirror Links), 2 paired, 4 nothing (3 unused); 5-7 the sides; 8-11 the
        // Distance bands (Core/SymmetryCheck: within, near, beyond, no surface); 12-15 unused.
        static readonly Vector4[] PaletteColors =
        {
            new Color(0f, 1f, 1f, 1f), new Color(0f, 0.8f, 1f, 1f), new Color(0f, 1f, 0f, 1f), new Color(0.5f, 1f, 0.5f, 1f),
            new Color(1f, 0f, 0f, 1f), new Color(0.2f, 0.5f, 1f, 1f), new Color(1f, 0.3f, 0.3f, 1f), new Color(1f, 1f, 1f, 1f),
            new Color(0.2f, 0.9f, 0.3f, 1f), new Color(1f, 0.85f, 0.2f, 1f), new Color(1f, 0.15f, 0.1f, 1f), new Color(0.85f, 0.3f, 1f, 1f),
            new Color(1f, 1f, 1f, 1f), new Color(1f, 1f, 1f, 1f), new Color(1f, 1f, 1f, 1f), new Color(1f, 1f, 1f, 1f),
        };
        const float SmoothDepthBias = 0.001f;   // edges pulled 0.1% of their distance toward the camera (Blender: about 0.125%)
        const float FaceDepthBias = 0.0005f;
        const float DotPixels = 3.4f;           // a round dot of the old 3-pixel square's area
        // The session test (MeshEditorOverlay.shader, HiddenBySession). Edges and dots: picking's
        // tolerance (Core/OcclusionTolerance.cs), plus "reach" pixels of the surface's slope, as far
        // as their fragments lie from where their surface was sampled. Faces lie on their own surface
        // exactly where it was sampled: no reach, only rounding, so nothing behind shows its tint
        // through (the owner, 2026-10-15: at half a metre the heatmap showed more of what lies behind).
        const float SessionDepthAbs = OcclusionTolerance.Absolute;
        const float SessionDepthRel = OcclusionTolerance.Relative;
        const float FaceDepthAbs = 1e-6f, FaceDepthRel = 1e-5f;
        internal const float FaceReach = 0f, LineReach = 0.6f, DotReach = 0.75f;   // smooth lines: each fragment's own distance from its edge

        /// <summary>The 2.0.62 rule (a pixel of slope for everything, 0.05%, faces pulled toward the camera), to compare. Off.</summary>
        internal static bool LegacyDepthTest = false;
        const float WeightFaceShade = 0.45f;    // a face edge-on to the view is drawn at 55% of its colour
        const float WeightFaceXrayShare = 0.4f; // in X-ray the faces stack, so each lets more through
        const float SurfaceShade = 0.55f;       // the hidden-elements surface: a face edge-on is drawn at 45% of its colour
        const float SurfaceXrayAlpha = 0.25f;   // and in X-ray, see-through as Blender's
        static readonly Color SurfaceColor = new Color(0.72f, 0.72f, 0.72f, 1f);

        static readonly int PositionsId = Shader.PropertyToID("_Positions");
        static readonly int EdgesId = Shader.PropertyToID("_Edges");
        static readonly int TrianglesId = Shader.PropertyToID("_Triangles");
        static readonly int VertexFlagsId = Shader.PropertyToID("_VertexFlags");
        static readonly int TintId = Shader.PropertyToID("_Tint");
        static readonly int WeightsId = Shader.PropertyToID("_Weights");
        static readonly int PaletteIndexId = Shader.PropertyToID("_PaletteIndex");
        static readonly int EdgeSelectionId = Shader.PropertyToID("_EdgeSelection");
        static readonly int TriangleSelectionId = Shader.PropertyToID("_TriangleSelection");
        static readonly int EdgeDiagonalId = Shader.PropertyToID("_EdgeDiagonal");
        static readonly int HideDiagonalsId = Shader.PropertyToID("_HideDiagonals");
        static readonly int FacesFromBitsId = Shader.PropertyToID("_FacesFromBits");
        static readonly int HiddenEdgesId = Shader.PropertyToID("_HiddenEdges");
        static readonly int HiddenTrianglesId = Shader.PropertyToID("_HiddenTriangles");
        static readonly int AnyHiddenId = Shader.PropertyToID("_AnyHidden");
        static readonly int SessionDepthId = Shader.PropertyToID("_SessionDepth");
        static readonly int ObjectToWorldId = Shader.PropertyToID("_ObjectToWorld");
        static readonly int ColorId = Shader.PropertyToID("_Color");
        static readonly int ViewportId = Shader.PropertyToID("_Viewport");
        static readonly int CamPosId = Shader.PropertyToID("_CamPos");
        static readonly int CamForwardId = Shader.PropertyToID("_CamForward");
        static readonly int OrthoId = Shader.PropertyToID("_Ortho");
        static readonly int NearWId = Shader.PropertyToID("_NearW");
        static readonly int WidthId = Shader.PropertyToID("_Width");
        static readonly int DepthBiasId = Shader.PropertyToID("_DepthBias");
        static readonly int SessionDepthTestId = Shader.PropertyToID("_SessionDepthTest");
        static readonly int DepthAbsId = Shader.PropertyToID("_DepthAbs");
        static readonly int DepthRelId = Shader.PropertyToID("_DepthRel");
        static readonly int ReachId = Shader.PropertyToID("_Reach");
        static readonly int SlopeByMaxId = Shader.PropertyToID("_SlopeByMax");
        static readonly int EdgeFilterId = Shader.PropertyToID("_EdgeFilter");
        static readonly int ModeId = Shader.PropertyToID("_Mode");
        static readonly int SelectedColorId = Shader.PropertyToID("_SelectedColor");
        static readonly int ActiveColorId = Shader.PropertyToID("_ActiveColor");
        static readonly int ClippingColorId = Shader.PropertyToID("_ClippingColor");
        static readonly int MirrorColorId = Shader.PropertyToID("_MirrorColor");
        static readonly int UnselectedColorId = Shader.PropertyToID("_UnselectedColor");
        static readonly int PaletteColorsId = Shader.PropertyToID("_PaletteColors");
        static readonly int ShowAllId = Shader.PropertyToID("_ShowAll");
        static readonly int ShowWeightsId = Shader.PropertyToID("_ShowWeights");
        static readonly int UsePaletteId = Shader.PropertyToID("_UsePalette");
        static readonly int DotPixelsId = Shader.PropertyToID("_DotPixels");
        static readonly int ActiveVertexId = Shader.PropertyToID("_ActiveVertex");
        static readonly int FaceShadeId = Shader.PropertyToID("_FaceShade");
        static readonly int DisplacementId = Shader.PropertyToID("_Displacement");
        static readonly int HeatTopId = Shader.PropertyToID("_HeatTop");
        static readonly int HeatFloorId = Shader.PropertyToID("_HeatFloor");
        static readonly int HeatLogId = Shader.PropertyToID("_HeatLog");
        static readonly int HeatFirstId = Shader.PropertyToID("_HeatFirst");

        Material _material;
        ComputeBuffer _positions, _edges, _triangles, _vertexFlags, _tint, _weights, _palette, _edgeSelection, _triangleSelection, _edgeDiagonal,
            _hiddenEdges, _hiddenTriangles, _displacement;
        int _displacementVersion = int.MinValue;
        object _displacementFrom;
        SurfaceTopology _topology;
        Vector3[] _uploadedFrom;
        int _uploadedVersion = int.MinValue;
        Matrix4x4 _toWorld = Matrix4x4.identity;

        // CPU copies of the state, with the indices set last time so a rebuild touches only them.
        uint[] _flags = Array.Empty<uint>();
        readonly List<int> _flagged = new List<int>();
        Vector2[] _tintValues = Array.Empty<Vector2>();
        float[] _tintDirect = Array.Empty<float>(), _tintMirror = Array.Empty<float>();
        readonly List<int> _tinted = new List<int>();
        uint[] _paletteValues = Array.Empty<uint>();
        bool _stateDirty = true;
        long _flagsKey = long.MinValue;
        int _tintVersion = int.MinValue;
        int _weightsKey = int.MinValue;
        float[] _weightValues = Array.Empty<float>();
        int _selectionVersion = int.MinValue;
        object _paletteMap;
        int _paletteMode = -1;
        object _paletteLinks;
        int _activeVertex = -1;
        ElementMode _mode;
        bool _usePalette;
        bool _showWeights;
        bool _showAll;
        bool _facesFromBits;
        bool _hideDiagonals;
        bool _anyHidden;
        int _hiddenVersion = int.MinValue;
        SessionFaces _uploadedFaces;

        // The session's depth, one texture per Scene view, drawn on each repaint.
        readonly Dictionary<int, RenderTexture> _sessionDepth = new Dictionary<int, RenderTexture>();
        RenderTexture _frameDepth;
        bool _frameReady;

        /// <summary>The GPU can read structured buffers in a vertex shader (shader model 4.5), which every pass needs.</summary>
        public static bool IsSupported => SystemInfo.supportsComputeShaders && SystemInfo.maxComputeBufferInputsVertex >= 6;

        /// <summary>How many times the positions were uploaded: tests and the run log read it.</summary>
        internal int PositionUploads { get; private set; }
        /// <summary>How many times the edges and triangles were uploaded.</summary>
        internal int EdgeUploads { get; private set; }
        /// <summary>How many times the vertex flags were rebuilt.</summary>
        internal int FlagRebuilds { get; private set; }

        internal ComputeBuffer PositionsBuffer => _positions;
        internal ComputeBuffer EdgesBuffer => _edges;
        internal ComputeBuffer VertexFlagsBuffer => _vertexFlags;
        internal Matrix4x4 PositionsToWorld => _toWorld;

        public bool Initialize()
        {
            if (!IsSupported) return false;
            Shader shader = Shader.Find(ShaderName);
            if (shader == null || !shader.isSupported) return false;
            _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            _material.SetVectorArray(PaletteColorsId, PaletteColors);
            return true;
        }

        /// <summary>
        /// Rebuild what the dots and the selection show on the next frame, whatever the versions
        /// say. The tools that change weights, masks or a mesh's Editable box call it through
        /// MeshEditorSession.MarkOverlayDirty.
        /// </summary>
        public void MarkStateDirty() => _stateDirty = true;

        // ── Sync ──

        /// <summary>
        /// Bring the geometry up to date with the session: the edges and triangles when the
        /// topology is another object, the positions when the picture moved. Call after the
        /// picture's refresh in the same event. False when there is nothing to draw (no topology,
        /// no picture, a mesh view open).
        /// </summary>
        internal bool Sync(MeshEditorSession session)
        {
            if (_material == null || session?.EditSet == null || session.InOwnerContext) return false;
            SurfaceTopology topology = session.EditSet.Topology;
            if (topology == null || topology.EdgeCount == 0) return false;
            Vector3[] source = session.Picture.SourceWelded(out Matrix4x4 toWorld);
            if (source == null || source.Length != topology.WeldedCount) return false;
            Load(topology, source, toWorld, session.Picture.Version);
            return true;
        }

        /// <summary>
        /// What a draw reads: the edges and triangles of <paramref name="topology"/> (uploaded when
        /// it is another object) and <paramref name="positions"/> (uploaded when
        /// <paramref name="version"/> moved or the array is another one). <see cref="Sync"/> passes
        /// the picture; tests pass their own.
        /// </summary>
        internal void Load(SurfaceTopology topology, Vector3[] positions, Matrix4x4 toWorld, int version)
        {
            if (topology == null) throw new ArgumentNullException(nameof(topology));
            if (positions == null || positions.Length != topology.WeldedCount)
                throw new ArgumentException("One position per welded vertex of the topology.", nameof(positions));
            if (!ReferenceEquals(topology, _topology)) UploadTopology(topology);
            if (version != _uploadedVersion || !ReferenceEquals(positions, _uploadedFrom) || _positions == null)
            {
                Ensure(ref _positions, positions.Length, sizeof(float) * 3);
                _positions.SetData(positions, 0, 0, positions.Length);
                _uploadedFrom = positions;
                _uploadedVersion = version;
                PositionUploads++;
            }
            _toWorld = toWorld;
        }

        void UploadTopology(SurfaceTopology topology)
        {
            int edges = topology.EdgeCount, corners = topology.TriangleCount * 3, vertices = topology.WeldedCount;
            Ensure(ref _edges, edges, sizeof(uint) * 2);
            var pairs = new uint[Math.Max(2, edges * 2)];
            topology.CopyEdgePairs(pairs);
            _edges.SetData(pairs, 0, 0, edges * 2);
            Ensure(ref _triangles, corners, sizeof(uint));
            _triangles.SetData(topology.CornerVertex, 0, 0, corners);

            // The state buffers, sized once per topology; their contents follow the session.
            Ensure(ref _vertexFlags, vertices, sizeof(uint));
            Ensure(ref _tint, vertices, sizeof(float) * 2);
            Ensure(ref _weights, vertices, sizeof(float));
            Ensure(ref _palette, vertices, sizeof(uint));
            Ensure(ref _edgeSelection, (edges + 31) / 32, sizeof(uint));
            Ensure(ref _triangleSelection, (topology.TriangleCount + 31) / 32, sizeof(uint));
            Ensure(ref _edgeDiagonal, (edges + 31) / 32, sizeof(uint));
            Ensure(ref _hiddenEdges, (edges + 31) / 32, sizeof(uint));
            Ensure(ref _hiddenTriangles, (topology.TriangleCount + 31) / 32, sizeof(uint));
            _hiddenEdges.SetData(new uint[Math.Max(1, (edges + 31) / 32)]);
            _hiddenTriangles.SetData(new uint[Math.Max(1, (topology.TriangleCount + 31) / 32)]);
            _hiddenVersion = int.MinValue;
            _anyHidden = false;
            UploadDiagonals(topology);
            _flags = new uint[vertices];
            _flagged.Clear();
            _tintValues = new Vector2[vertices];
            _tintDirect = new float[vertices];
            _tintMirror = new float[vertices];
            _tinted.Clear();
            _paletteValues = new uint[vertices];
            _vertexFlags.SetData(_flags);
            _tint.SetData(_tintValues);
            _weights.SetData(new float[vertices]);
            _palette.SetData(_paletteValues);
            _topology = topology;
            _stateDirty = true;
            _flagsKey = long.MinValue;
            _selectionVersion = int.MinValue;
            EdgeUploads++;
        }

        /// <summary>The topology's diagonal flags as bit words (Docs/25): set when the session's faces were built.</summary>
        void UploadDiagonals(SurfaceTopology topology)
        {
            var words = new uint[Math.Max(1, (topology.EdgeCount + 31) / 32)];
            ushort[] flags = topology.EdgeFlags;
            for (int e = 0; e < topology.EdgeCount; e++)
                if ((flags[e] & SurfaceTopology.EdgeDiagonal) != 0) words[e >> 5] |= 1u << (e & 31);
            _edgeDiagonal.SetData(words);
        }

        static void Ensure(ref ComputeBuffer buffer, int count, int stride)
        {
            count = Math.Max(1, count);
            if (buffer != null && buffer.count >= count) return;
            buffer?.Release();
            buffer = new ComputeBuffer(count, stride);
        }

        /// <summary>
        /// Bring the dots' and the selection's state up to date: each input is compared with what
        /// was uploaded, and only what moved is rebuilt and uploaded.
        /// </summary>
        internal void SyncState(MeshEditorSession session)
        {
            if (_topology == null) return;
            int vertices = _topology.WeldedCount;
            VertexSelection selection = session.Elements?.Vertices ?? session.Selection;
            bool rebuildAll = _stateDirty;
            _stateDirty = false;

            // The flags: the selection, the mirror partners (planes, masks), the clipping.
            session.GetToolMaskWeights();   // brings the mask signature up to date
            long key;
            unchecked
            {
                int sym = (session.IsMirrorAxisActive(0) ? 1 : 0) | (session.IsMirrorAxisActive(1) ? 2 : 0) | (session.IsMirrorAxisActive(2) ? 4 : 0);
                key = selection.ChangeCounter;
                key = key * 31 + (sym * 31 + session.ToolMaskSignature);
                key = key * 31 + session.ClippingDetector.Version;
                key = key * 31 + (session.Hidden?.Version ?? 0);
            }
            if (rebuildAll || key != _flagsKey)
            {
                foreach (int w in _flagged) _flags[w] = 0;
                _flagged.Clear();
                foreach (int w in selection.Selected) Flag(w, 1u, vertices);
                if (session.ClippingDetector.HasClipping)
                    foreach (int w in session.ClippingDetector.ClippingVertices) Flag(w, 4u, vertices);
                foreach (int w in session.GetSymmetryMirrorVertices()) Flag(w, 8u, vertices);
                HiddenElements hidden = session.Hidden;
                if (hidden != null && hidden.Any)
                    HiddenElements.ForEachSet(hidden.VertexWords, w => Flag(w, 2u, vertices));
                _vertexFlags.SetData(_flags, 0, 0, vertices);
                _flagsKey = key;
                FlagRebuilds++;
                rebuildAll = true;   // the mirror tint follows the same inputs
            }
            _activeVertex = selection.ActiveVertex;

            // The proportional tint: what a transform pressed now would write.
            int tintVersion = session.Proportional?.Version ?? 0;
            if (rebuildAll || tintVersion != _tintVersion)
            {
                foreach (int w in _tinted)
                {
                    if ((uint)w >= (uint)vertices) continue;
                    _tintDirect[w] = _tintMirror[w] = 0f;
                    _tintValues[w] = Vector2.zero;
                }
                _tinted.Clear();
                ProportionalTint.Fill(session, _tintDirect, _tintMirror, vertices, _tinted);
                foreach (int w in _tinted)
                    if ((uint)w < (uint)vertices) _tintValues[w] = new Vector2(_tintDirect[w], _tintMirror[w]);
                _tint.SetData(_tintValues, 0, 0, vertices);
                _tintVersion = tintVersion;
            }

            // The group weights the paint tools show.
            _showWeights = session.DrawsGroupWeights;
            if (_showWeights)
            {
                // Read only when the groups' versions moved: with several meshes the read
                // assembles a new array. A paint stroke moves them (and marks the state dirty).
                int weightsKey = WeightsKey(session);
                if (rebuildAll || weightsKey != _weightsKey)
                {
                    float[] weights = session.GetDisplayedGroupWeights();
                    if (_weightValues.Length != vertices) _weightValues = new float[vertices];
                    else Array.Clear(_weightValues, 0, vertices);
                    if (weights != null) Array.Copy(weights, _weightValues, Math.Min(weights.Length, vertices));
                    _weights.SetData(_weightValues, 0, 0, vertices);
                    _weightsKey = weightsKey;
                }
            }

            // The hidden edges and triangles (Docs/30), uploaded when they change.
            HiddenElements hiddenNow = session.Hidden;
            _anyHidden = hiddenNow != null && hiddenNow.Any;
            int hiddenVersion = hiddenNow?.Version ?? -1;
            if (_anyHidden && (rebuildAll || hiddenVersion != _hiddenVersion)
                && hiddenNow.EdgeWords.Length <= _hiddenEdges.count && hiddenNow.TriangleWords.Length <= _hiddenTriangles.count)
            {
                _hiddenEdges.SetData(hiddenNow.EdgeWords);
                _hiddenTriangles.SetData(hiddenNow.TriangleWords);
            }
            _hiddenVersion = hiddenVersion;

            // The edge and face selection. While polygons are known the face set is kept in every
            // mode, so faces fill whole polygons (as Blender draws them) and diagonals can be hidden.
            _mode = session.SelectMode;
            ElementSelection elements = session.Elements;
            _facesFromBits = elements != null && elements.FacesKeptInEveryMode;
            _hideDiagonals = _facesFromBits && !OverlaySettings.ShowTriangulation;
            if (elements != null && !ReferenceEquals(elements.Faces, _uploadedFaces))
            {
                UploadDiagonals(_topology);
                _uploadedFaces = elements.Faces;
                rebuildAll = true;
            }
            if (elements != null && (_mode != ElementMode.Vertex || _facesFromBits))
            {
                elements.Sync();
                if (rebuildAll || elements.Version != _selectionVersion)
                {
                    _edgeSelection.SetData(elements.EdgeWords);
                    _triangleSelection.SetData(elements.TriangleWords);
                    _selectionVersion = elements.Version;
                }
            }

            // The mirror debug view's palette.
            _usePalette = false;
            if (session.ShowMirrorDebug)
            {
                SymmetryMap map = session.SymmetryXEnabled ? session.SymmetryX : session.SymmetryYEnabled ? session.SymmetryY
                    : session.SymmetryZEnabled ? session.SymmetryZ : null;
                // Mode 3, Distance (Docs/34, S4): each vertex by how far its mirror image lies from the
                // surface (Core/SymmetryCheck's bands), measured again after a finished edit.
                SymmetryCheck check = map != null && session.MirrorDebugMode == 3 ? session.DistanceViewCheck((int)map.Axis) : null;
                if (check != null && check.Distance.Length == vertices)
                {
                    _usePalette = true;
                    if (rebuildAll || _paletteMode != 3 || !ReferenceEquals(check, _paletteLinks))
                    {
                        for (int w = 0; w < vertices; w++) _paletteValues[w] = 8u + (uint)check.BandOf(w);
                        _palette.SetData(_paletteValues, 0, 0, vertices);
                        _paletteMap = map;
                        _paletteMode = 3;
                        _paletteLinks = check;
                    }
                }
                else if (session.MirrorDebugMode != 3 && map != null && map.MatchQualities != null)
                {
                    _usePalette = true;
                    // Mode 0, Show Unmatched Points: the pairs green, the vertices nothing mirrors to red.
                    // Mode 2, Show What Unpaired Points Follow (Docs/34): an unmatched vertex the mirror
                    // still reaches (its mirror image under Unpaired Points ▸ Follow) takes palette entry 1,
                    // light blue. The links are another object for each Mirror Match. Mode 1, the sides
                    // (palette 5 to 7), went in 2.0.85; a session that still holds it draws as mode 0.
                    object links = session.MirrorDebugMode == 2 ? MirrorLinkSource(session, map) : null;
                    if (rebuildAll || !ReferenceEquals(map, _paletteMap) || session.MirrorDebugMode != _paletteMode
                        || !ReferenceEquals(links, _paletteLinks))
                    {
                        for (int w = 0; w < vertices; w++)
                        {
                            uint q = (uint)(byte)map.GetMatchQuality(w);
                            _paletteValues[w] = q <= 3u ? q : links != null && IsLinked(links, w) ? 1u : 4u;
                        }
                        _palette.SetData(_paletteValues, 0, 0, vertices);
                        _paletteMap = map;
                        _paletteMode = session.MirrorDebugMode;
                        _paletteLinks = links;
                    }
                }
            }
            _showAll = session.ShowAllVertices;
        }

        /// <summary>What reaches the unmatched vertices under the current Mirror Match: the image links, or nothing.</summary>
        internal static object MirrorLinkSource(MeshEditorSession session, SymmetryMap map)
            => MeshEditorSession.MirrorMatch == MirrorMatch.Spatial ? session.MirrorImagesFor((int)map.Axis) : null;

        /// <summary>Whether <paramref name="links"/> (from <see cref="MirrorLinkSource"/>) reaches unmatched vertex <paramref name="w"/>.</summary>
        internal static bool IsLinked(object links, int w)
        {
            return links is MirrorImages images && (uint)w < (uint)images.LinkOf.Length && images.LinkOf[w] >= 0;
        }

        void Flag(int w, uint bit, int vertices)
        {
            if ((uint)w >= (uint)vertices) return;
            if (_flags[w] == 0) _flagged.Add(w);
            _flags[w] |= bit;
        }

        static int WeightsKey(MeshEditorSession session)
        {
            unchecked
            {
                int h = 17;
                foreach (MeshEditOwner owner in session.EditSet.Owners)
                {
                    VertexGroupCollection groups = owner.Groups;
                    h = h * 31 + (groups != null ? groups.WeightsVersion : -1);
                    h = h * 31 + (groups != null ? groups.ActiveIndex : -2);
                    h = h * 31 + (owner.Visible ? 1 : 0);
                }
                VertexGroupCollection active = session.VertexGroups;
                h = h * 31 + (active != null ? active.WeightsVersion * 7 + active.ActiveIndex : -3);
                return h;
            }
        }

        // ── A frame ──

        /// <summary>
        /// Prepare this repaint of <paramref name="sceneView"/>: the geometry, the state and, when
        /// only the edited meshes hide the overlay, this view's session depth. False when nothing
        /// can be drawn; the caller falls back to the old paths.
        /// </summary>
        public bool BeginFrame(MeshEditorSession session, SceneView sceneView)
        {
            _frameReady = false;
            _frameDepth = null;
            if (sceneView == null || sceneView.camera == null || !Sync(session)) return false;
            SyncState(session);
            if (!session.XRayMode)
                _frameDepth = RenderSessionDepth(sceneView.camera, sceneView.GetInstanceID());
            _frameReady = true;
            return true;
        }

        /// <summary>
        /// Draw the session's triangles' depth into <paramref name="key"/>'s texture, then return to
        /// the target that was bound. The texture holds 1 / view depth, 0 where no session triangle is.
        /// </summary>
        internal RenderTexture RenderSessionDepth(Camera camera, int key)
        {
            if (_material == null || _triangles == null || _topology == null) return null;
            int width = Mathf.Max(1, camera.pixelWidth), height = Mathf.Max(1, camera.pixelHeight);
            if (!_sessionDepth.TryGetValue(key, out RenderTexture rt) || rt == null || rt.width != width || rt.height != height)
            {
                if (rt != null) { rt.Release(); UnityEngine.Object.DestroyImmediate(rt); }
                rt = new RenderTexture(width, height, 24, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear)
                {
                    name = "Mesh Editor session depth",
                    hideFlags = HideFlags.HideAndDontSave,
                    filterMode = FilterMode.Point,
                };
                rt.Create();
                _sessionDepth[key] = rt;
            }
            RenderTexture previous = RenderTexture.active;
            try
            {
                Graphics.SetRenderTarget(rt);
                GL.Clear(true, true, Color.clear);
                SetCommon(camera, 0f);
                if (_material.SetPass(PassSessionDepth))
                    Graphics.DrawProceduralNow(MeshTopology.Triangles, _topology.TriangleCount * 3);
            }
            finally
            {
                Graphics.SetRenderTarget(previous);
            }
            return rt;
        }

        void SetCommon(Camera camera, float depthBias)
        {
            _material.SetBuffer(PositionsId, _positions);
            _material.SetBuffer(EdgesId, _edges);
            _material.SetBuffer(TrianglesId, _triangles);
            _material.SetBuffer(VertexFlagsId, _vertexFlags);
            _material.SetBuffer(TintId, _tint);
            _material.SetBuffer(WeightsId, _weights);
            _material.SetBuffer(PaletteIndexId, _palette);
            _material.SetBuffer(EdgeSelectionId, _edgeSelection);
            _material.SetBuffer(TriangleSelectionId, _triangleSelection);
            _material.SetBuffer(EdgeDiagonalId, _edgeDiagonal);
            _material.SetBuffer(HiddenEdgesId, _hiddenEdges);
            _material.SetBuffer(HiddenTrianglesId, _hiddenTriangles);
            _material.SetFloat(AnyHiddenId, _anyHidden ? 1f : 0f);
            _material.SetFloat(HideDiagonalsId, _hideDiagonals ? 1f : 0f);
            _material.SetFloat(FacesFromBitsId, _facesFromBits ? 1f : 0f);
            _material.SetMatrix(ObjectToWorldId, _toWorld);
            float width = Mathf.Max(1, camera.pixelWidth), height = Mathf.Max(1, camera.pixelHeight);
            _material.SetVector(ViewportId, new Vector4(width, height, 2f / width, 2f / height));
            Transform view = camera.transform;
            _material.SetVector(CamPosId, view.position);
            _material.SetVector(CamForwardId, view.forward);
            _material.SetFloat(OrthoId, camera.orthographic ? 1f : 0f);
            _material.SetFloat(NearWId, camera.nearClipPlane);
            _material.SetFloat(DepthBiasId, depthBias);
            _material.SetFloat(ModeId, (float)(int)_mode);
            _material.SetFloat(EdgeFilterId, 0f);
            _material.SetFloat(SessionDepthTestId, 0f);
            _material.SetTexture(SessionDepthId, Texture2D.blackTexture);
        }

        /// <summary>
        /// Set the depth rule for a draw and return the pass to use: "always" for X-ray and for the
        /// session test. <paramref name="reach"/>: how many pixels the draw's fragments lie from where
        /// their own surface is sampled (<see cref="FaceReach"/>, <see cref="LineReach"/>,
        /// <see cref="DotReach"/>). With the session test the pull toward the camera is dropped: it
        /// is for the scene's depth, where the renderer's own surface must not hide the overlay.
        /// </summary>
        int DepthRule(int pass, bool xray, RenderTexture sessionDepth, float reach)
        {
            bool session = !xray && sessionDepth != null;
            _material.SetFloat(SessionDepthTestId, session ? 1f : 0f);
            _material.SetTexture(SessionDepthId, session ? (Texture)sessionDepth : Texture2D.blackTexture);
            bool faces = reach <= 0f;
            _material.SetFloat(SlopeByMaxId, LegacyDepthTest ? 1f : 0f);
            if (LegacyDepthTest)
            {
                _material.SetFloat(DepthAbsId, 0.0001f);
                _material.SetFloat(DepthRelId, 0.0005f);
                _material.SetFloat(ReachId, 1f);
                return xray || session ? pass + 1 : pass;
            }
            _material.SetFloat(DepthAbsId, faces ? FaceDepthAbs : SessionDepthAbs);
            _material.SetFloat(DepthRelId, faces ? FaceDepthRel : SessionDepthRel);
            _material.SetFloat(ReachId, reach);
            if (session) _material.SetFloat(DepthBiasId, 0f);
            return xray || session ? pass + 1 : pass;
        }

        // ── The draws ──

        /// <summary>
        /// While group weights are shown, the faces shaded in the paint ramp, under the wire and
        /// the dots (the owner, 2026-10-09: what other 3D applications show while painting
        /// weights). After <see cref="BeginFrame"/>; <see cref="OverlaySettings.WeightFaceOpacity"/>
        /// sets how solid, 0 turns it off. Group Weights on Dots leaves the faces to the mesh's own material.
        /// </summary>
        public bool DrawWeightFaces(MeshEditorSession session, SceneView sceneView)
        {
            if (!_frameReady || sceneView?.camera == null || !_showWeights || !session.DrawsGroupWeightFaces || session.ShowMirrorDebug) return false;
            float opacity = OverlaySettings.WeightFaceOpacity;
            if (opacity <= 0f) return false;
            return DrawWeightFaces(sceneView.camera, session.XRayMode, opacity, _frameDepth);
        }

        internal bool DrawWeightFaces(Camera camera, bool xray, float opacity, RenderTexture sessionDepth = null)
        {
            if (_material == null || _positions == null || _topology == null) return false;
            SetCommon(camera, FaceDepthBias);
            _material.SetVector(ColorId, new Vector4(1f, 1f, 1f, xray ? opacity * WeightFaceXrayShare : opacity));
            _material.SetFloat(FaceShadeId, WeightFaceShade);
            if (!_material.SetPass(DepthRule(PassWeightFaces, xray, sessionDepth, FaceReach))) return false;
            Graphics.DrawProceduralNow(MeshTopology.Triangles, _topology.TriangleCount * 3);
            return true;
        }

        /// <summary>
        /// While elements are hidden (Docs/30), the edited meshes' visible faces as a plain solid
        /// surface, first, writing depth: their renderers are switched off then, since a renderer
        /// cannot leave faces out. After <see cref="BeginFrame"/>; false when nothing is hidden.
        /// </summary>
        public bool DrawSurface(MeshEditorSession session, SceneView sceneView)
        {
            if (!_frameReady || sceneView?.camera == null || !_anyHidden) return false;
            return DrawSurface(sceneView.camera, session.XRayMode);
        }

        internal bool DrawSurface(Camera camera, bool xray)
        {
            if (_material == null || _positions == null || _topology == null) return false;
            SetCommon(camera, 0f);
            Color c = SurfaceColor;
            _material.SetVector(ColorId, new Vector4(c.r, c.g, c.b, xray ? SurfaceXrayAlpha : 1f));
            _material.SetFloat(FaceShadeId, SurfaceShade);
            if (!_material.SetPass(xray ? PassSurface + 1 : PassSurface)) return false;
            Graphics.DrawProceduralNow(MeshTopology.Triangles, _topology.TriangleCount * 3);
            return true;
        }

        /// <summary>
        /// The shape displacement heatmap (Docs/32): a tint over the faces at
        /// <see cref="OverlaySettings.DisplacementOpacity"/>, black where nothing moved. After
        /// <see cref="BeginFrame"/>; false while it is off, or while group weights are shown (they
        /// take the faces then).
        /// </summary>
        public bool DrawDisplacement(MeshEditorSession session, SceneView sceneView)
        {
            if (!_frameReady || sceneView?.camera == null || !OverlaySettings.ShowDisplacement || _showWeights || session.ShowMirrorDebug) return false;
            ShapeDisplacement field = session.Displacement;
            if (field == null || field.Count != _topology?.WeldedCount) return false;
            return DrawDisplacement(sceneView.camera, session.XRayMode, field, _frameDepth);
        }

        internal bool DrawDisplacement(Camera camera, bool xray, ShapeDisplacement field, RenderTexture sessionDepth = null)
        {
            if (_material == null || _positions == null || _topology == null) return false;
            int vertices = field.Count;
            if (_displacement == null || _displacement.count < vertices || field.Version != _displacementVersion || !ReferenceEquals(field, _displacementFrom))
            {
                Ensure(ref _displacement, Math.Max(vertices, 1), sizeof(float));
                _displacement.SetData(field.Values, 0, 0, vertices);
                _displacementVersion = field.Version;
                _displacementFrom = field;
            }
            SetCommon(camera, FaceDepthBias);
            _material.SetBuffer(DisplacementId, _displacement);
            _material.SetFloat(HeatTopId, DisplacementRamp.Top(field));
            _material.SetFloat(HeatFloorId, ShapeDisplacement.MicroMetres);
            _material.SetFloat(HeatLogId, OverlaySettings.DisplacementLog ? 1f : 0f);
            _material.SetFloat(HeatFirstId, DisplacementRamp.FirstShade);
            float opacity = Mathf.Clamp01(OverlaySettings.DisplacementOpacity);
            _material.SetVector(ColorId, new Vector4(1f, 1f, 1f, xray ? opacity * WeightFaceXrayShare : opacity));
            if (!_material.SetPass(DepthRule(PassHeat, xray, sessionDepth, FaceReach))) return false;
            Graphics.DrawProceduralNow(MeshTopology.Triangles, _topology.TriangleCount * 3);
            return true;
        }

        /// <summary>Draw the wireframe into the current target (the Scene view's handle layer, on Repaint), after <see cref="BeginFrame"/>.</summary>
        public bool DrawWireframe(MeshEditorSession session, SceneView sceneView)
        {
            if (!_frameReady || sceneView?.camera == null) return false;
            return DrawWireframe(sceneView.camera, session.XRayMode, OverlaySettings.SmoothWire,
                OverlaySettings.WireWidth * EditorGUIUtility.pixelsPerPoint, _frameDepth);
        }

        /// <summary>The wireframe for a camera, after <see cref="Sync"/> or <see cref="Load"/>. Tests call it with their own camera and target.</summary>
        internal bool DrawWireframe(Camera camera, bool xray, bool smooth, float widthPixels, RenderTexture sessionDepth = null)
        {
            if (_material == null || _positions == null || _topology == null) return false;
            SetCommon(camera, smooth ? SmoothDepthBias : 0f);
            _material.SetVector(ColorId, WireColour(xray ? WireColorXray : WireColor));
            _material.SetFloat(WidthId, Mathf.Max(0.5f, widthPixels));
            int pass = DepthRule(smooth ? PassQuads : PassLines, xray, sessionDepth, LineReach);
            if (!_material.SetPass(pass)) return false;
            if (smooth) Graphics.DrawProceduralNow(MeshTopology.Triangles, _topology.EdgeCount * 6);
            else Graphics.DrawProceduralNow(MeshTopology.Lines, _topology.EdgeCount * 2);
            return true;
        }

        /// <summary>The selected faces filled and the selected edges highlighted, after <see cref="BeginFrame"/>.</summary>
        public bool DrawSelection(MeshEditorSession session, SceneView sceneView)
        {
            if (!_frameReady || sceneView?.camera == null) return false;
            return DrawSelection(sceneView.camera, session.XRayMode, _frameDepth);
        }

        internal bool DrawSelection(Camera camera, bool xray, RenderTexture sessionDepth = null)
        {
            if (_material == null || _positions == null || _topology == null) return false;
            SetCommon(camera, FaceDepthBias);
            _material.SetVector(ColorId, WireColour(SelectedFaceColor));
            if (_material.SetPass(DepthRule(PassFaces, xray, sessionDepth, FaceReach)))
                Graphics.DrawProceduralNow(MeshTopology.Triangles, _topology.TriangleCount * 3);

            SetCommon(camera, 0f);
            _material.SetVector(ColorId, WireColour(SelectedEdgeColor));
            _material.SetFloat(EdgeFilterId, 1f);
            if (_material.SetPass(DepthRule(PassLines, xray, sessionDepth, LineReach)))
                Graphics.DrawProceduralNow(MeshTopology.Lines, _topology.EdgeCount * 2);
            return true;
        }

        /// <summary>The vertex dots, after <see cref="BeginFrame"/>; false to let the caller draw them the old way.</summary>
        public bool DrawDots(MeshEditorSession session, SceneView sceneView)
        {
            if (!_frameReady || sceneView?.camera == null) return false;
            if (session.ShowMirrorDebug && !_usePalette) return false;   // no map to show: the old view says so its own way
            return DrawDots(sceneView.camera, session.XRayMode, _frameDepth);
        }

        internal bool DrawDots(Camera camera, bool xray, RenderTexture sessionDepth = null)
        {
            if (_material == null || _positions == null || _topology == null) return false;
            SetCommon(camera, 0f);
            _material.SetVector(SelectedColorId, SelectedColor);
            _material.SetVector(ActiveColorId, ActiveColor);
            _material.SetVector(ClippingColorId, ClippingColor);
            _material.SetVector(MirrorColorId, MirrorColor);
            _material.SetVector(UnselectedColorId, UnselectedColor);
            _material.SetFloat(ShowAllId, _showAll ? 1f : 0f);
            _material.SetFloat(ShowWeightsId, _showWeights ? 1f : 0f);
            _material.SetFloat(UsePaletteId, _usePalette ? 1f : 0f);
            _material.SetFloat(DotPixelsId, DotPixels);
            _material.SetFloat(ActiveVertexId, _activeVertex);
            if (!_material.SetPass(DepthRule(PassDots, xray, sessionDepth, DotReach))) return false;
            Graphics.DrawProceduralNow(MeshTopology.Triangles, _topology.WeldedCount * 6);
            return true;
        }

        /// <summary>
        /// A colour as the shader takes it: unconverted, as GL.Color passed it to the GL
        /// wireframe and SetVector to the dots, so the same pixel results in either colour space
        /// (measured in this Linear project: converting to linear first darkened the wire by up to
        /// 33/255; pinned by OverlayWireframeTests.TheWire_IsThePixelsAndColourTheGlWireWas).
        /// </summary>
        internal static Vector4 WireColour(Color c) => c;

        public void Dispose()
        {
            foreach (ComputeBuffer b in new[] { _positions, _edges, _triangles, _vertexFlags, _tint, _weights, _palette, _edgeSelection, _triangleSelection, _edgeDiagonal, _hiddenEdges, _hiddenTriangles, _displacement })
                b?.Release();
            _displacement = null;
            _displacementFrom = null;
            _displacementVersion = int.MinValue;
            _positions = _edges = _triangles = _vertexFlags = _tint = _weights = _palette = _edgeSelection = _triangleSelection = _edgeDiagonal = null;
            _hiddenEdges = _hiddenTriangles = null;
            _uploadedFaces = null;
            foreach (RenderTexture rt in _sessionDepth.Values)
                if (rt != null) { rt.Release(); UnityEngine.Object.DestroyImmediate(rt); }
            _sessionDepth.Clear();
            _frameDepth = null;
            _frameReady = false;
            _topology = null;
            _uploadedFrom = null;
            _paletteMap = null;
            _paletteLinks = null;
            _uploadedVersion = int.MinValue;
            if (_material != null) UnityEngine.Object.DestroyImmediate(_material);
            _material = null;
        }
    }
}
