using BaviGeometry.Common;
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BaviGeometry.SimpleTransfer.UI
{
    /// <summary>
    /// The 3D view inside the Simple Shape Transfer window: its own preview scene (no scene
    /// objects), the source on the left and the target on the right with one shared camera turn,
    /// or the target drawn over the aligned source. Colours show how each part matched; hovering a
    /// piece lights up its partner; the tools turn clicks into decisions.
    /// </summary>
    internal sealed class MatchViewer : IDisposable
    {
        const float PanelGap = 2f;
        const float FramingDistance = 2f;

        public ViewerColourMode ColourMode
        {
            get => _mode;
            set { if (_mode != value) { _mode = value; _coloursDirty = true; } }
        }

        public ViewerTool Tool
        {
            get => _tool;
            set { if (_tool != value) { _tool = value; CancelPending(); } }
        }

        /// <summary>Two panes, one over the other, or the UV sheets.</summary>
        public ViewerLayout Layout
        {
            get => _layout;
            set { if (_layout == value) return; _layout = value; CancelPending(); _coloursDirty = true; }
        }

        /// <summary>The UV channel the UV layout draws, as Unity numbers them.</summary>
        public int UvChannel
        {
            get => _uvChannel;
            set { if (_uvChannel == value) return; _uvChannel = value; ReleaseUvMeshes(); }
        }

        /// <summary>Only this material part is drawn solid and can be clicked; -1 draws them all.</summary>
        public int PartFilter
        {
            get => _partFilter;
            set { if (_partFilter == value) return; _partFilter = value; _hoverSource = _hoverTarget = -1; }
        }

        /// <summary>UV channels and material parts of the two meshes, for the UV layout and the filter.</summary>
        public MeshExtras SourceExtras, TargetExtras;

        public int PreviewShape = -1;
        public float PreviewWeight = 100f;

        /// <summary>Target piece, source piece.</summary>
        public Action<int, int> PieceAssigned;
        /// <summary>Target vertex, source vertex.</summary>
        public Action<int, int> PairPicked;
        public Action<int> PieceExcludeToggled;
        /// <summary>Source shape index and weight → per-vertex offsets on the source and on the target.</summary>
        public Func<int, float, (Vector3[] source, Vector3[] target)> ShapeOffsets;
        public Action RepaintRequested;

        public string HoverText { get; private set; } = "";
        /// <summary>The offset the top of the heat ramp stands for in the Blendshape colouring.</summary>
        public float ShapeScale { get; private set; }
        public bool HasData => _source != null && _target != null;
        public int SelectedTargetPiece => _selected;

        /// <summary>
        /// The line under the picture: keys and clicks in a few words (2.1.0: the owner wanted "F frame", not sentences
        /// about how the viewer works).
        /// </summary>
        public string ToolHint
        {
            get
            {
                switch (_tool)
                {
                    case ViewerTool.AssignPiece:
                        return _pendingPiece < 0 ? "Click a target piece" : "Click its source piece · Esc cancel";
                    case ViewerTool.PairPoints:
                        return _pendingVertex < 0 ? "Click a target vertex" : "Click its source vertex · Esc cancel";
                    case ViewerTool.Exclude:
                        return "Click a target piece to exclude or include it";
                    default:
                        return UvMap
                            ? "Drag move · Wheel zoom · F frame"
                            : "Drag turn · Middle-drag move · Wheel zoom · F frame";
                }
            }
        }

        sealed class Pane
        {
            public PreviewRenderUtility View;
            public Vector3 Pivot;
            public float Distance = 1f;
            public Rect Rect;
        }

        enum Side { None, Source, Target }

        ViewerColourMode _mode = ViewerColourMode.HowMatched;
        ViewerTool _tool = ViewerTool.Orbit;
        ViewerLayout _layout = ViewerLayout.SideBySide;
        int _uvChannel;
        int _partFilter = -1;

        bool Overlay => _layout == ViewerLayout.Overlay;
        bool UvMap => _layout == ViewerLayout.UvMap;

        MatchMesh _source, _target;
        string _sourceName, _targetName;
        Quaternion _sourceTurn = Quaternion.identity, _targetTurn = Quaternion.identity;
        Correspondence _map;
        MatchDecisions _decisions;
        int[] _targetPieceUsers;                 // per source piece: how many target pieces chose it
        float[] _sourcePieceRadius, _targetPieceRadius;

        Mesh _sourceMesh, _targetMesh;
        Mesh _sourceUvMesh, _targetUvMesh;
        UvTriangleIndex _sourceUvIndex, _targetUvIndex;
        Bounds _sourceUvBounds, _targetUvBounds;
        int _builtUvChannel = -1;
        Vector2 _lastPickAt = new Vector2(-1000f, -1000f);
        int _pickCycle;
        int _hitsHere;
        BVHTree _sourceBvh, _targetBvh;
        Material _solid, _ghost, _faint;
        readonly Pane _sourcePane = new Pane(), _targetPane = new Pane();
        Color32[] _sourceBase, _targetBase, _sourceShown, _targetShown;
        bool _coloursDirty = true;
        int _shownShape = -1;
        float _shownWeight = -1f;
        bool _shapeApplied;

        float _yaw = 180f, _pitch = 10f;
        int _hoverTarget = -1, _hoverSource = -1, _selected = -1, _pendingPiece = -1, _pendingVertex = -1;
        int _dragButton = -1;
        Vector2 _dragStart;
        bool _dragged;
        Side _dragSide;

        // ── Data ──

        /// <summary>New meshes: rebuilds the display meshes and frames the view.</summary>
        public void SetMeshes(MatchMesh source, string sourceName, Quaternion sourceTurn,
            MatchMesh target, string targetName, Quaternion targetTurn)
        {
            ReleaseMeshes();
            _source = source;
            _target = target;
            _sourceName = sourceName;
            _targetName = targetName;
            _sourceTurn = sourceTurn;
            _targetTurn = targetTurn;
            _map = null;
            _hoverTarget = _hoverSource = _selected = -1;
            CancelPending();
            if (source == null || target == null) return;
            _sourceMesh = BuildDisplayMesh(source, "Simple Transfer Source");
            _targetMesh = BuildDisplayMesh(target, "Simple Transfer Target");
            SetPartsOn(_sourceMesh, source, SourceExtras);
            SetPartsOn(_targetMesh, target, TargetExtras);
            ReleaseUvMeshes();
            _sourceBvh = new BVHTree(source.PositionsSplit, source.Triangles);
            _targetBvh = new BVHTree(target.PositionsSplit, target.Triangles);
            _sourcePieceRadius = PieceRadii(source);
            _targetPieceRadius = PieceRadii(target);
            _sourceBase = new Color32[source.VertexCount];
            _sourceShown = new Color32[source.VertexCount];
            _targetBase = new Color32[target.VertexCount];
            _targetShown = new Color32[target.VertexCount];
            _shownShape = -1;
            _shapeApplied = false;
            _coloursDirty = true;
            Frame();
        }

        /// <summary>The meshes turn to stand upright (a model file is often Z-up).</summary>
        public void SetTurns(Quaternion sourceTurn, Quaternion targetTurn)
        {
            if (sourceTurn == _sourceTurn && targetTurn == _targetTurn) return;
            _sourceTurn = sourceTurn;
            _targetTurn = targetTurn;
            Frame();
        }

        public void SetMatch(Correspondence map, MatchCheck check, MatchDecisions decisions)
        {
            _map = map;
            _decisions = decisions;
            if (map == null || _source == null) { _coloursDirty = true; return; }
            _targetPieceUsers = new int[_source.PieceCount];
            for (int p = 0; p < map.PieceChoice.Length; p++)
                if (map.PieceChoice[p] >= 0 && !decisions.IsExcluded(p)) _targetPieceUsers[map.PieceChoice[p]]++;
            _coloursDirty = true;
            _shownShape = -1;
        }

        /// <summary>Shape offsets depend on the match and the options; call when either changes.</summary>
        public void InvalidateShape() => _shownShape = -1;

        static Mesh BuildDisplayMesh(MatchMesh m, string name)
        {
            var mesh = new Mesh
            {
                name = name, hideFlags = HideFlags.HideAndDontSave,
                indexFormat = UnityEngine.Rendering.IndexFormat.UInt32
            };
            mesh.SetVertices(m.PositionsSplit);
            SetParts(mesh, m, null);
            bool hasNormals = false;
            foreach (var n in m.NormalsSplit) if (n.sqrMagnitude > 0f) { hasNormals = true; break; }
            if (hasNormals) mesh.SetNormals(m.NormalsSplit); else mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>
        /// The same mesh laid out flat on its UVs: one vertex per split vertex (so seams open), the
        /// same triangles and the same colours, and a hair of depth per piece so stacked islands
        /// draw in a settled order instead of fighting each other.
        /// </summary>
        static Mesh BuildUvMesh(MatchMesh m, Vector2[] uvs, string name, out Bounds bounds)
        {
            bounds = new Bounds(Vector3.zero, Vector3.zero);
            if (m == null || uvs == null || uvs.Length != m.VertexCount || m.VertexCount == 0) return null;
            var positions = new Vector3[m.VertexCount];
            var normals = new Vector3[m.VertexCount];
            for (int v = 0; v < positions.Length; v++)
            {
                positions[v] = new Vector3(uvs[v].x, uvs[v].y, -m.PieceOf[v] * 1e-4f);
                normals[v] = Vector3.forward;
            }
            var mesh = new Mesh
            {
                name = name, hideFlags = HideFlags.HideAndDontSave,
                indexFormat = UnityEngine.Rendering.IndexFormat.UInt32
            };
            mesh.SetVertices(positions);
            SetParts(mesh, m, null);
            mesh.SetNormals(normals);
            mesh.RecalculateBounds();
            var box = new Bounds(new Vector3(uvs[0].x, uvs[0].y, 0f), Vector3.zero);
            for (int v = 1; v < uvs.Length; v++) box.Encapsulate(new Vector3(uvs[v].x, uvs[v].y, 0f));
            bounds = box;
            return mesh;
        }

        Vector2[] UvsFor(MatchMesh mesh, MeshExtras extras)
        {
            var channel = extras?.Find(_uvChannel);
            if (channel != null && mesh != null && channel.Uvs.Length == mesh.VertexCount) return channel.Uvs;
            return mesh != null && mesh.HasUvs && _uvChannel == 0 ? mesh.Uvs : null;
        }

        void EnsureUvMeshes()
        {
            if (_builtUvChannel == _uvChannel && (_sourceUvMesh != null || _targetUvMesh != null)) return;
            ReleaseUvMeshes();
            _sourceUvMesh = BuildUvMesh(_source, UvsFor(_source, SourceExtras), "Simple Transfer Source UVs", out _sourceUvBounds);
            _targetUvMesh = BuildUvMesh(_target, UvsFor(_target, TargetExtras), "Simple Transfer Target UVs", out _targetUvBounds);
            // The sheets carry the material parts too, or the filter would have nothing to hide.
            SetPartsOn(_sourceUvMesh, _source, SourceExtras);
            SetPartsOn(_targetUvMesh, _target, TargetExtras);
            var sourceUvs = UvsFor(_source, SourceExtras);
            var targetUvs = UvsFor(_target, TargetExtras);
            _sourceUvIndex = sourceUvs != null ? new UvTriangleIndex(sourceUvs, _source.Triangles) : null;
            _targetUvIndex = targetUvs != null ? new UvTriangleIndex(targetUvs, _target.Triangles) : null;
            _builtUvChannel = _uvChannel;
            _coloursDirty = true;
        }

        void ReleaseUvMeshes()
        {
            if (_sourceUvMesh != null) Object.DestroyImmediate(_sourceUvMesh);
            if (_targetUvMesh != null) Object.DestroyImmediate(_targetUvMesh);
            _sourceUvMesh = _targetUvMesh = null;
            _sourceUvIndex = _targetUvIndex = null;
            _builtUvChannel = -1;
        }

        /// <summary>One submesh per material part, so a part can be drawn faint or left out of a click.</summary>
        static void SetParts(Mesh mesh, MatchMesh m, MeshExtras extras)
        {
            int parts = extras != null ? extras.PartCount : 1;
            bool fits = extras != null && extras.PartFirstTriangle[parts] * 3 == m.Triangles.Length;
            if (parts <= 1 || !fits)
            {
                mesh.subMeshCount = 1;
                mesh.SetTriangles(m.Triangles, 0);
                return;
            }
            mesh.subMeshCount = parts;
            for (int i = 0; i < parts; i++)
            {
                int from = extras.PartFirstTriangle[i] * 3, to = extras.PartFirstTriangle[i + 1] * 3;
                var slice = new int[to - from];
                System.Array.Copy(m.Triangles, from, slice, 0, slice.Length);
                mesh.SetTriangles(slice, i);
            }
        }

        void SetPartsOn(Mesh mesh, MatchMesh m, MeshExtras extras)
        {
            if (mesh == null || m == null) return;
            SetParts(mesh, m, extras);
        }

        static float[] PieceRadii(MatchMesh m)
        {
            var radii = new float[m.PieceCount];
            for (int p = 0; p < radii.Length; p++)
                foreach (int v in m.PieceVertices[p])
                    radii[p] = Mathf.Max(radii[p], (m.PositionsSplit[v] - m.PieceCentres[p]).magnitude);
            return radii;
        }

        void EnsureResources()
        {
            if (_solid == null)
            {
                var shader = Shader.Find(PreviewMaterials.ShaderName);   // in Common since 2.0.107, shared with Advanced Shape Transfer
                _solid = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                _ghost = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                _ghost.SetColor("_Tint", new Color(1f, 1f, 1f, 0.28f));
                _ghost.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
                _ghost.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                _ghost.SetFloat("_ZWrite", 0f);
                _ghost.renderQueue = 3000;
                // Material parts that are filtered out: dimmer and greyer than the overlay ghost,
                // so the one part on show carries the only strong colour.
                _faint = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                _faint.SetColor("_Tint", new Color(0.45f, 0.45f, 0.45f, 0.13f));
                _faint.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
                _faint.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                _faint.SetFloat("_ZWrite", 0f);
                _faint.renderQueue = 3000;
            }
            if (_sourcePane.View == null) _sourcePane.View = NewView();
            if (_targetPane.View == null) _targetPane.View = NewView();
        }

        static PreviewRenderUtility NewView()
        {
            var view = new PreviewRenderUtility();
            view.camera.fieldOfView = 30f;
            view.camera.clearFlags = CameraClearFlags.SolidColor;
            view.lights[0].intensity = 0f;
            view.lights[1].intensity = 0f;
            return view;
        }

        // ── Matrices ──

        Matrix4x4 SourceModel => Matrix4x4.Rotate(_sourceTurn) * Matrix4x4.Translate(-_source.Centre);

        Matrix4x4 TargetModel => Overlay && _map != null
            ? SourceModel * _map.Alignment.ToMatrix()
            : Matrix4x4.Rotate(_targetTurn) * Matrix4x4.Translate(-_target.Centre);

        /// <summary>Where the source is drawn in the layout on show (3D pose, or its UV sheet).</summary>
        Matrix4x4 SourceSpace => UvMap && _sourceUvMesh != null ? Matrix4x4.Translate(-_sourceUvBounds.center) : SourceModel;
        Matrix4x4 TargetSpace => UvMap && _targetUvMesh != null ? Matrix4x4.Translate(-_targetUvBounds.center) : TargetModel;

        /// <summary>A vertex's position in the layout on show.</summary>
        Vector3 Local(bool source, int vertex)
        {
            var mesh = source ? _source : _target;
            if (!UvMap) return mesh.PositionsSplit[vertex];
            var uvs = UvsFor(mesh, source ? SourceExtras : TargetExtras);
            return uvs != null ? new Vector3(uvs[vertex].x, uvs[vertex].y, 0f) : mesh.PositionsSplit[vertex];
        }

        Vector3 LocalPieceCentre(bool source, int piece)
        {
            var mesh = source ? _source : _target;
            if (!UvMap) return mesh.PieceCentres[piece];
            var vertices = mesh.PieceVertices[piece];
            if (vertices.Length == 0) return Vector3.zero;
            Vector3 sum = Vector3.zero;
            foreach (int v in vertices) sum += Local(source, v);
            return sum / vertices.Length;
        }

        float LocalPieceRadius(bool source, int piece)
        {
            var mesh = source ? _source : _target;
            if (!UvMap) return (source ? _sourcePieceRadius : _targetPieceRadius)[piece];
            Vector3 centre = LocalPieceCentre(source, piece);
            float radius = 0f;
            foreach (int v in mesh.PieceVertices[piece]) radius = Mathf.Max(radius, (Local(source, v) - centre).magnitude);
            return radius;
        }

        float LocalSize(bool source)
        {
            if (!UvMap) return (source ? _source : _target).Size;
            var bounds = source ? _sourceUvBounds : _targetUvBounds;
            return Mathf.Max(bounds.size.magnitude, 1e-4f);
        }

        public void Frame()
        {
            if (_source == null || _target == null) return;
            if (UvMap) EnsureUvMeshes();
            _sourcePane.Pivot = Vector3.zero;
            _sourcePane.Distance = LocalSize(true) * FramingDistance;
            _targetPane.Pivot = Vector3.zero;
            _targetPane.Distance = LocalSize(false) * FramingDistance;
            RepaintRequested?.Invoke();
        }

        /// <summary>Moves both views to a target piece and its chosen source piece, and selects it.</summary>
        public void Focus(int targetPiece)
        {
            if (!HasData || targetPiece < 0 || targetPiece >= _target.PieceCount) return;
            _selected = targetPiece;
            if (UvMap) EnsureUvMeshes();
            _targetPane.Pivot = TargetSpace.MultiplyPoint(LocalPieceCentre(false, targetPiece));
            _targetPane.Distance = Mathf.Max(LocalPieceRadius(false, targetPiece) * 4f, LocalSize(false) * 0.12f);
            int choice = _map != null ? _map.PieceChoice[targetPiece] : -1;
            if (choice >= 0)
            {
                _sourcePane.Pivot = SourceSpace.MultiplyPoint(LocalPieceCentre(true, choice));
                _sourcePane.Distance = Mathf.Max(LocalPieceRadius(true, choice) * 4f, LocalSize(true) * 0.12f);
            }
            if (Overlay) _sourcePane.Pivot = _targetPane.Pivot;
            _coloursDirty = true;
            RepaintRequested?.Invoke();
        }

        public void FocusPoint(int targetVertex, int sourceVertex)
        {
            if (!HasData) return;
            if (UvMap) EnsureUvMeshes();
            if (targetVertex >= 0 && targetVertex < _target.VertexCount)
            {
                _targetPane.Pivot = TargetSpace.MultiplyPoint(Local(false, targetVertex));
                _targetPane.Distance = LocalSize(false) * 0.15f;
            }
            if (sourceVertex >= 0 && sourceVertex < _source.VertexCount)
            {
                _sourcePane.Pivot = SourceSpace.MultiplyPoint(Local(true, sourceVertex));
                _sourcePane.Distance = LocalSize(true) * 0.15f;
            }
            RepaintRequested?.Invoke();
        }

        public void CancelPending()
        {
            _pendingPiece = -1;
            _pendingVertex = -1;
            _coloursDirty = true;
        }

        // ── Drawing ──

        public void Draw(Rect rect)
        {
            Event e = Event.current;
            if (e.type == EventType.Repaint) EditorGUI.DrawRect(rect, SimpleTransferStyle.ViewerBackground);
            if (!HasData)
            {
                GUI.Label(rect, "Pick a source and a target to see them here.", CenteredDim);
                return;
            }
            EnsureResources();

            Rect left = rect, right = rect;
            if (!Overlay)
            {
                float half = Mathf.Floor((rect.width - PanelGap) * 0.5f);
                left = new Rect(rect.x, rect.y, half, rect.height);
                right = new Rect(rect.xMax - half, rect.y, half, rect.height);
            }
            _sourcePane.Rect = left;
            _targetPane.Rect = right;

            if (UvMap) EnsureUvMeshes();
            HandleInput(rect);
            if (e.type != EventType.Repaint) return;

            UpdateShape();
            if (_coloursDirty) RefreshColours();

            if (Overlay)
            {
                Render(_sourcePane, left, view =>
                {
                    DrawParts(view, _targetMesh, TargetModel, _solid);
                    DrawParts(view, _sourceMesh, SourceModel, _ghost);
                }, _sourcePane);
                Caption(left, PaneCaption(false));
            }
            else
            {
                Mesh sourceDraw = UvMap ? _sourceUvMesh : _sourceMesh;
                Mesh targetDraw = UvMap ? _targetUvMesh : _targetMesh;
                if (sourceDraw != null) Render(_sourcePane, left, view => DrawParts(view, sourceDraw, SourceSpace, _solid), _sourcePane);
                if (targetDraw != null) Render(_targetPane, right, view => DrawParts(view, targetDraw, TargetSpace, _solid), _targetPane);
                EditorGUI.DrawRect(new Rect(left.xMax, rect.y, right.x - left.xMax, rect.height), BaviGui.FrameBorder);
                if (sourceDraw == null) GUI.Label(left, $"This mesh has no UV{_uvChannel}.", CenteredDim);
                if (targetDraw == null) GUI.Label(right, $"This mesh has no UV{_uvChannel}.", CenteredDim);
                Caption(left, PaneCaption(true));
                Caption(right, PaneCaption(false));
            }
            DrawMarkers();
        }

        /// <summary>
        /// One material part at a time can be studied: the others stay visible but faint, and
        /// clicks go through them.
        /// </summary>
        void DrawParts(PreviewRenderUtility view, Mesh mesh, Matrix4x4 model, Material solid)
        {
            if (mesh == null) return;
            int parts = Mathf.Max(1, mesh.subMeshCount);
            for (int i = 0; i < parts; i++)
                view.DrawMesh(mesh, model, parts == 1 || _partFilter < 0 || _partFilter == i ? solid : _faint, i);
        }

        /// <summary>
        /// What the pane shows ("Source: Trousers"), and while a Fix by hand tool waits for a click there, what to click, so
        /// the next step is written on the picture itself. The UV set and the submesh are in the strip above (2.1.0, the refresh).
        /// </summary>
        string PaneCaption(bool source)
        {
            string name = source ? _sourceName : _targetName;
            string what = Overlay ? $"Target over the source: {name}"
                : UvMap ? (source ? "Source UVs: " : "Target UVs: ") + name
                : (source ? "Source: " : "Target: ") + name;

            string step = null;
            switch (_tool)
            {
                case ViewerTool.AssignPiece:
                    if (_pendingPiece < 0 && !source) step = "click the piece that went wrong";
                    else if (_pendingPiece >= 0 && source) step = "click the piece it came from";
                    break;
                case ViewerTool.PairPoints:
                    if (_pendingVertex < 0 && !source) step = "click a vertex";
                    else if (_pendingVertex >= 0 && source) step = "click the vertex it matches";
                    break;
                case ViewerTool.Exclude:
                    if (!source) step = "click pieces to exclude";
                    break;
            }
            return step == null ? what : what + ", " + step;
        }

        static GUIStyle _centeredDim, _caption;
        static GUIStyle CenteredDim => _centeredDim ??= new GUIStyle(BaviGui.DimLabelStyle) { alignment = TextAnchor.MiddleCenter, wordWrap = true };
        static GUIStyle CaptionLabel => _caption ??= new GUIStyle(EditorStyles.miniLabel)
        {
            normal = { textColor = new Color(0.92f, 0.92f, 0.92f) }, padding = new RectOffset(6, 6, 2, 2), clipping = TextClipping.Clip
        };

        static void Caption(Rect pane, string text)
        {
            string shown = BaviGui.Ellipsize(text, CaptionLabel, pane.width - 20f);
            var size = CaptionLabel.CalcSize(new GUIContent(shown));
            var r = new Rect(pane.x + 4f, pane.y + 4f, Mathf.Min(size.x, pane.width - 8f), size.y);
            GUI.DrawTexture(r, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, new Color(0f, 0f, 0f, 0.45f), 0f, 3f);
            GUI.Label(r, shown, CaptionLabel);
        }

        Quaternion CameraRotation => UvMap ? Quaternion.Euler(0f, 180f, 0f) : Quaternion.Euler(_pitch, _yaw, 0f);

        void SetupCamera(Camera camera, Pane pane, Rect rect)
        {
            camera.transform.rotation = CameraRotation;
            camera.transform.position = pane.Pivot + CameraRotation * new Vector3(0f, 0f, -pane.Distance);
            camera.nearClipPlane = Mathf.Max(pane.Distance * 0.01f, 1e-4f);
            camera.farClipPlane = pane.Distance * 10f + Mathf.Max(_source.Size, _target.Size) * 4f;
            camera.fieldOfView = 30f;
            camera.aspect = rect.height > 0f ? rect.width / rect.height : 1f;
            camera.backgroundColor = SimpleTransferStyle.ViewerBackground;
        }

        void Render(Pane owner, Rect rect, Action<PreviewRenderUtility> draw, Pane view)
        {
            if (rect.width < 2f || rect.height < 2f) return;
            var utility = owner.View;
            utility.BeginPreview(rect, GUIStyle.none);
            SetupCamera(utility.camera, view, rect);
            draw(utility);
            utility.Render(false, false);
            Texture texture = utility.EndPreview();
            GUI.DrawTexture(rect, texture, ScaleMode.StretchToFill, false);
        }

        bool Project(Pane pane, Matrix4x4 model, Vector3 local, out Vector2 gui)
        {
            gui = default;
            var camera = pane.View.camera;
            SetupCamera(camera, Overlay ? _sourcePane : pane, pane.Rect);
            Vector3 vp = camera.WorldToViewportPoint(model.MultiplyPoint(local));
            if (vp.z <= 0f) return false;
            gui = new Vector2(pane.Rect.x + vp.x * pane.Rect.width, pane.Rect.y + (1f - vp.y) * pane.Rect.height);
            return pane.Rect.Contains(gui);
        }

        void DrawMarkers()
        {
            if (_decisions == null) return;
            var pairs = _decisions.PointPairs;
            for (int i = 0; i < pairs.Count; i++)
            {
                string label = (i + 1).ToString();
                if (pairs[i].TargetVertex < _target.VertexCount
                    && Project(_targetPane, TargetSpace, Local(false, pairs[i].TargetVertex), out var t))
                    Marker(t, label, MatchColors.Manual);
                if (!Overlay && pairs[i].SourceVertex < _source.VertexCount
                    && Project(_sourcePane, SourceSpace, Local(true, pairs[i].SourceVertex), out var s))
                    Marker(s, label, MatchColors.Manual);
            }
            if (_pendingVertex >= 0 && Project(_targetPane, TargetSpace, Local(false, _pendingVertex), out var p))
                Marker(p, "?", MatchColors.Pending);
        }

        static GUIStyle _markerStyle;

        static void Marker(Vector2 at, string label, Color colour)
        {
            _markerStyle ??= new GUIStyle(EditorStyles.miniBoldLabel)
            {
                alignment = TextAnchor.MiddleCenter, normal = { textColor = Color.black }, padding = new RectOffset(0, 0, 0, 0)
            };
            var r = new Rect(at.x - 8f, at.y - 8f, 16f, 16f);
            GUI.DrawTexture(new Rect(r.x - 1f, r.y - 1f, r.width + 2f, r.height + 2f), Texture2D.whiteTexture,
                ScaleMode.StretchToFill, true, 0f, Color.black, 0f, 9f);
            GUI.DrawTexture(r, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, colour, 0f, 8f);
            GUI.Label(r, label, _markerStyle);
        }

        // ── Colours ──

        void RefreshColours()
        {
            _coloursDirty = false;
            FillBaseColours();
            Array.Copy(_sourceBase, _sourceShown, _sourceBase.Length);
            Array.Copy(_targetBase, _targetShown, _targetBase.Length);
            ApplyHighlights();
            _sourceMesh.SetColors(_sourceShown);
            _targetMesh.SetColors(_targetShown);
            if (_sourceUvMesh != null) _sourceUvMesh.SetColors(_sourceShown);
            if (_targetUvMesh != null) _targetUvMesh.SetColors(_targetShown);
        }

        void FillBaseColours()
        {
            var map = _map;
            switch (_mode)
            {
                case ViewerColourMode.Pieces:
                    for (int v = 0; v < _source.VertexCount; v++)
                    {
                        int sp = _source.PieceOf[v];
                        _sourceBase[v] = _targetPieceUsers != null && _targetPieceUsers[sp] > 0 ? MatchColors.Piece(sp) : MatchColors.SourceUnused;
                    }
                    for (int t = 0; t < _target.VertexCount; t++)
                    {
                        if (map == null) { _targetBase[t] = MatchColors.Neutral; continue; }
                        if (map.Kind[t] == MatchKind.Excluded) { _targetBase[t] = MatchColors.Excluded; continue; }
                        int choice = map.PieceChoice[_target.PieceOf[t]];
                        _targetBase[t] = map.IsCovered(t) && choice >= 0 ? MatchColors.Piece(choice) : MatchColors.Of(map.Kind[t]);
                    }
                    break;
                case ViewerColourMode.Off:
                    // Plain meshes, so only the shape preview shows.
                    for (int v = 0; v < _source.VertexCount; v++) _sourceBase[v] = MatchColors.Neutral;
                    for (int t = 0; t < _target.VertexCount; t++) _targetBase[t] = MatchColors.Neutral;
                    break;
                default:
                    // Four states on the target (MatchColors); the source plain.
                    for (int v = 0; v < _source.VertexCount; v++) _sourceBase[v] = MatchColors.Neutral;
                    for (int t = 0; t < _target.VertexCount; t++)
                        _targetBase[t] = map == null ? MatchColors.Neutral : MatchColors.Of(map.Kind[t]);
                    break;
            }
        }

        void ApplyHighlights()
        {
            if (_map == null) return;
            void LightTarget(int piece, float amount)
            {
                if (piece < 0) return;
                foreach (int t in _target.PieceVertices[piece]) _targetShown[t] = MatchColors.Brighten(_targetBase[t], amount);
            }
            void LightSource(int piece, float amount)
            {
                if (piece < 0) return;
                foreach (int v in _source.PieceVertices[piece]) _sourceShown[v] = MatchColors.Brighten(_sourceBase[v], amount);
            }
            foreach (int piece in new[] { _selected, _hoverTarget })
            {
                if (piece < 0) continue;
                float amount = piece == _hoverTarget ? 0.5f : 0.35f;
                LightTarget(piece, amount);
                LightSource(_map.PieceChoice[piece], amount);
            }
            if (_hoverSource >= 0)
            {
                LightSource(_hoverSource, 0.5f);
                for (int p = 0; p < _map.PieceChoice.Length; p++)
                    if (_map.PieceChoice[p] == _hoverSource) LightTarget(p, 0.5f);
            }
            if (_pendingPiece >= 0)
                foreach (int t in _target.PieceVertices[_pendingPiece]) _targetShown[t] = MatchColors.Pending;
        }

        /// <summary>
        /// Moves both meshes by the blendshape on show. This does not depend on the debug
        /// colouring: a shape can be previewed in any of them, and only the "Shape movement"
        /// colouring reads the offsets as colours.
        /// </summary>
        void UpdateShape()
        {
            bool want = PreviewShape >= 0 && ShapeOffsets != null && _map != null;
            if (!want)
            {
                if (_shapeApplied)
                {
                    _sourceMesh.SetVertices(_source.PositionsSplit);
                    _targetMesh.SetVertices(_target.PositionsSplit);
                    _sourceMesh.RecalculateBounds();
                    _targetMesh.RecalculateBounds();
                    _shapeApplied = false;
                    _shownShape = -1;
                    _coloursDirty = true;
                }
                return;
            }
            if (_shapeApplied && _shownShape == PreviewShape && Mathf.Approximately(_shownWeight, PreviewWeight)) return;
            var (sourceOffsets, targetOffsets) = ShapeOffsets(PreviewShape, PreviewWeight);
            if (sourceOffsets == null || targetOffsets == null) return;
            float largest = 1e-6f;
            foreach (var d in sourceOffsets) largest = Mathf.Max(largest, d.magnitude);
            foreach (var d in targetOffsets) largest = Mathf.Max(largest, d.magnitude);
            ShapeScale = largest;
            var sourcePositions = new Vector3[_source.VertexCount];
            for (int v = 0; v < sourcePositions.Length; v++) sourcePositions[v] = _source.PositionsSplit[v] + sourceOffsets[v];
            var targetPositions = new Vector3[_target.VertexCount];
            for (int t = 0; t < targetPositions.Length; t++) targetPositions[t] = _target.PositionsSplit[t] + targetOffsets[t];
            _sourceMesh.SetVertices(sourcePositions);
            _targetMesh.SetVertices(targetPositions);
            _sourceMesh.RecalculateBounds();
            _targetMesh.RecalculateBounds();
            _shapeApplied = true;
            _shownShape = PreviewShape;
            _shownWeight = PreviewWeight;
            _coloursDirty = true;
        }

        // ── Input ──

        void HandleInput(Rect all)
        {
            Event e = Event.current;
            int id = GUIUtility.GetControlID("BaviSimpleTransferViewer".GetHashCode(), FocusType.Passive, all);
            Side side = SideAt(e.mousePosition);
            switch (e.GetTypeForControl(id))
            {
                case EventType.MouseDown:
                    if (side == Side.None) break;
                    GUIUtility.hotControl = id;
                    _dragButton = e.button;
                    _dragStart = e.mousePosition;
                    _dragged = false;
                    _dragSide = side;
                    e.Use();
                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl != id) break;
                    if ((e.mousePosition - _dragStart).sqrMagnitude > 9f) _dragged = true;
                    bool freeDrag = _dragButton == 1 || (_dragButton == 0 && (_tool == ViewerTool.Orbit || e.alt));
                    if (freeDrag && !UvMap)
                    {
                        _yaw += e.delta.x * 0.4f;
                        _pitch = Mathf.Clamp(_pitch + e.delta.y * 0.4f, -89f, 89f);
                    }
                    else if (_dragButton == 2 || (freeDrag && UvMap)) Pan(e.delta);
                    e.Use();
                    RepaintRequested?.Invoke();
                    break;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl != id) break;
                    GUIUtility.hotControl = 0;
                    if (!_dragged && _dragButton == 0) Click(e.mousePosition, _dragSide);
                    _dragButton = -1;
                    e.Use();
                    break;
                case EventType.ScrollWheel:
                    if (side == Side.None) break;
                    float factor = Mathf.Pow(1.1f, e.delta.y);
                    _sourcePane.Distance *= factor;
                    _targetPane.Distance *= factor;
                    e.Use();
                    RepaintRequested?.Invoke();
                    break;
                case EventType.MouseMove:
                    UpdateHover(e.mousePosition, side);
                    break;
                case EventType.KeyDown:
                    if (e.keyCode == KeyCode.Escape && (_pendingPiece >= 0 || _pendingVertex >= 0))
                    {
                        CancelPending();
                        e.Use();
                        RepaintRequested?.Invoke();
                    }
                    else if (e.keyCode == KeyCode.F && side != Side.None)
                    {
                        Frame();
                        e.Use();
                    }
                    break;
            }
        }

        Side SideAt(Vector2 position)
        {
            if (Overlay) return _sourcePane.Rect.Contains(position) ? Side.Target : Side.None;
            if (_sourcePane.Rect.Contains(position)) return Side.Source;
            return _targetPane.Rect.Contains(position) ? Side.Target : Side.None;
        }

        void Pan(Vector2 delta)
        {
            Vector3 right = CameraRotation * Vector3.right, up = CameraRotation * Vector3.up;
            foreach (var pane in new[] { _sourcePane, _targetPane })
            {
                float perPixel = 0.536f * pane.Distance / Mathf.Max(pane.Rect.height, 1f);
                pane.Pivot += (-right * delta.x + up * delta.y) * perPixel;
            }
        }

        bool Pick(Vector2 position, Side side, out int piece, out int vertex)
        {
            piece = vertex = -1;
            if (side == Side.None) return false;
            bool isSource = side == Side.Source;
            if (UvMap) return PickUv(position, isSource, out piece, out vertex);
            _hitsHere = 0;
            Pane pane = isSource || Overlay ? _sourcePane : _targetPane;
            Ray local = LocalRay(position, pane, isSource ? SourceModel : TargetModel);
            var hit = (isSource ? _sourceBvh : _targetBvh).Raycast(local);
            if (!hit.Valid) return false;
            var mesh = isSource ? _source : _target;
            var extras = isSource ? SourceExtras : TargetExtras;
            if (_partFilter >= 0 && extras != null && extras.HasParts && extras.PartOfTriangle(hit.TriangleIndex) != _partFilter) return false;
            _hitsHere = 1;
            piece = mesh.TrianglePiece[hit.TriangleIndex];
            vertex = hit.NearestVertexOriginal;
            return true;
        }

        Ray LocalRay(Vector2 position, Pane pane, Matrix4x4 model)
        {
            var camera = pane.View.camera;
            SetupCamera(camera, Overlay ? _sourcePane : pane, pane.Rect);
            var viewport = new Vector3((position.x - pane.Rect.x) / pane.Rect.width, 1f - (position.y - pane.Rect.y) / pane.Rect.height, 0f);
            Ray ray = camera.ViewportPointToRay(viewport);
            Matrix4x4 inverse = model.inverse;
            return new Ray(inverse.MultiplyPoint(ray.origin), inverse.MultiplyVector(ray.direction));
        }

        readonly List<(int triangle, Vector3 weights)> _uvHits = new List<(int triangle, Vector3 weights)>();
        readonly List<int> _uvPieces = new List<int>();

        /// <summary>
        /// A click on a UV sheet. Stacked islands (a mirrored half over its original) all contain
        /// the point, so they are collected and clicking the same spot again steps to the next one.
        /// </summary>
        bool PickUv(Vector2 position, bool isSource, out int piece, out int vertex)
        {
            piece = vertex = -1;
            _hitsHere = 0;
            EnsureUvMeshes();
            var index = isSource ? _sourceUvIndex : _targetUvIndex;
            var mesh = isSource ? _source : _target;
            var extras = isSource ? SourceExtras : TargetExtras;
            var uvs = UvsFor(mesh, extras);
            if (index == null || uvs == null) return false;
            Pane pane = isSource ? _sourcePane : _targetPane;
            Ray local = LocalRay(position, pane, isSource ? SourceSpace : TargetSpace);
            if (Mathf.Abs(local.direction.z) < 1e-9f) return false;
            Vector3 at = local.origin + local.direction * (-local.origin.z / local.direction.z);
            var uv = new Vector2(at.x, at.y);
            index.Query(uv, LocalSize(isSource) * 1e-4f, _uvHits);
            if (_uvHits.Count == 0) return false;

            _uvPieces.Clear();
            foreach (var (triangle, _) in _uvHits)
            {
                if (_partFilter >= 0 && extras != null && extras.HasParts && extras.PartOfTriangle(triangle) != _partFilter) continue;
                int p = mesh.TrianglePiece[triangle];
                if (!_uvPieces.Contains(p)) _uvPieces.Add(p);
            }
            if (_uvPieces.Count == 0) return false;
            _uvPieces.Sort();
            _hitsHere = _uvPieces.Count;
            piece = _uvPieces[((_pickCycle % _uvPieces.Count) + _uvPieces.Count) % _uvPieces.Count];

            float best = float.MaxValue;
            foreach (var (triangle, _) in _uvHits)
            {
                if (mesh.TrianglePiece[triangle] != piece) continue;
                for (int k = 0; k < 3; k++)
                {
                    int v = mesh.Triangles[triangle * 3 + k];
                    float d = (uvs[v] - uv).sqrMagnitude;
                    if (d < best) { best = d; vertex = v; }
                }
            }
            return vertex >= 0;
        }

        void UpdateHover(Vector2 position, Side side)
        {
            int hoverTarget = -1, hoverSource = -1;
            string text = "";
            if (Pick(position, side, out int piece, out _))
            {
                if (side == Side.Target) { hoverTarget = piece; text = DescribeTarget(piece); }
                else { hoverSource = piece; text = DescribeSource(piece); }
                if (_hitsHere > 1) text += $" · 1 of {_hitsHere} here, click again for the next";
            }
            if (hoverTarget == _hoverTarget && hoverSource == _hoverSource && text == HoverText) return;
            _hoverTarget = hoverTarget;
            _hoverSource = hoverSource;
            HoverText = text;
            _coloursDirty = true;
            RepaintRequested?.Invoke();
        }

        void Click(Vector2 position, Side side)
        {
            // Clicking the same spot again steps to the island under the one just picked.
            if ((position - _lastPickAt).sqrMagnitude < 16f) _pickCycle++; else _pickCycle = 0;
            _lastPickAt = position;
            bool hit = Pick(position, side, out int piece, out int vertex);
            switch (_tool)
            {
                case ViewerTool.Orbit:
                    _selected = hit && side == Side.Target && piece != _selected ? piece : -1;
                    if (hit && side == Side.Source) _hoverSource = piece;
                    break;
                case ViewerTool.AssignPiece:
                    if (!hit) break;
                    if (side == Side.Target) _pendingPiece = piece;
                    else if (_pendingPiece >= 0)
                    {
                        PieceAssigned?.Invoke(_pendingPiece, piece);
                        _pendingPiece = -1;
                    }
                    break;
                case ViewerTool.PairPoints:
                    if (!hit) break;
                    if (side == Side.Target) _pendingVertex = vertex;
                    else if (_pendingVertex >= 0)
                    {
                        PairPicked?.Invoke(_pendingVertex, vertex);
                        _pendingVertex = -1;
                    }
                    break;
                case ViewerTool.Exclude:
                    if (hit && side == Side.Target) PieceExcludeToggled?.Invoke(piece);
                    break;
            }
            _coloursDirty = true;
            RepaintRequested?.Invoke();
        }

        public string DescribeTarget(int piece)
        {
            if (!HasData || piece < 0) return "";
            string text = $"Target piece {piece}";
            if (_map == null) return text;
            int choice = _map.PieceChoice[piece];
            if (choice >= 0) text += $" → source piece {choice}";
            // The states this piece holds besides Matched, in a word each.
            var states = new bool[4];
            foreach (int t in _target.PieceVertices[piece]) states[(int)MatchColors.StateOf(_map.Kind[t])] = true;
            for (int s = 1; s < states.Length; s++)
                if (states[s]) text += " · " + MatchColors.Label((MatchColors.State)s).ToLowerInvariant();
            return text;
        }

        public string DescribeSource(int piece)
        {
            if (!HasData || piece < 0) return "";
            int users = _targetPieceUsers != null ? _targetPieceUsers[piece] : 0;
            return $"Source piece {piece}" + (users == 0 ? " · unused" : "");
        }

        // ── Cleanup ──

        void ReleaseMeshes()
        {
            if (_sourceMesh != null) Object.DestroyImmediate(_sourceMesh);
            if (_targetMesh != null) Object.DestroyImmediate(_targetMesh);
            _sourceMesh = _targetMesh = null;
            _sourceBvh = _targetBvh = null;
            ReleaseUvMeshes();
        }

        public void Dispose()
        {
            ReleaseMeshes();
            _sourcePane.View?.Cleanup();
            _targetPane.View?.Cleanup();
            _sourcePane.View = _targetPane.View = null;
            if (_solid != null) Object.DestroyImmediate(_solid);
            if (_ghost != null) Object.DestroyImmediate(_ghost);
            if (_faint != null) Object.DestroyImmediate(_faint);
            _solid = _ghost = _faint = null;
        }
    }
}
