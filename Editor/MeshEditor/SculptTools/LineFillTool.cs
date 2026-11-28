using BaviGeometry.Common;
using System.Collections.Generic;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.SculptTools
{
    /// <summary>
    /// Screen-space multi-point curve gradient with per-point radius.
    /// LMB places the first point, Shift+LMB adds more points.
    /// LMB without Shift finalizes. Weight profile along arc-length:
    ///   first segment ramps 0→TW, middle holds TW, last ramps TW→0.
    /// Per-point radius limits how far the gradient extends perpendicular
    /// to the curve. Scroll wheel adjusts radius of nearest/selected handle.
    /// Ctrl = subtractive. Escape clears.
    /// </summary>
    public class LineFillTool
    {
        enum State { Idle, Building, Active }

        const float DefaultRadius = 200f;
        const float MinRadius = 10f;
        const float RadiusScrollStep = 30f;

        State _state;
        List<Vector2> _pts = new List<Vector2>();
        List<float> _radii = new List<float>();   // per-point perpendicular reach (screen px)
        float[] _baseSnapshot;
        Dictionary<VertexGroup, float[]> _mirrorSnapshots;
        bool _ctrlHeld;
        int _activeDragTarget = -1;
        bool _snapshotTaken;
        bool _softTips;               // smooth cosine ramps at endpoints instead of linear
        float _prevTargetWeight = -1; // detect target weight changes for live re-apply
        float _prevStrength = -1f;
        WeightBlendMode _prevBlendMode = WeightBlendMode.Replace;

        // F-key radius adjust state (self-contained, no SculptBrush involvement)
        bool _isAdjustingRadius;
        bool _adjustAll;              // true = Shift+F (all points), false = F (nearest)
        int _adjustTarget;            // index of point being adjusted (when _adjustAll == false)
        Vector2 _adjustCenter;        // mouse position when F was pressed
        float _adjustStartRadius;     // radius of target point (or average) when F was pressed

        public bool SoftTips => _softTips;
        public bool HasActivePoints => _state != State.Idle && _pts.Count > 0;
        public bool IsAdjustingRadius => _isAdjustingRadius;

        public void CancelDrag()
        {
            _state = State.Idle;
            _pts.Clear();
            _radii.Clear();
            _baseSnapshot = null;
            _mirrorSnapshots = null;
            _snapshotTaken = false;
            _activeDragTarget = -1;
            _isAdjustingRadius = false;
            _prevTargetWeight = -1;
            _prevStrength = -1f;
            _prevBlendMode = WeightBlendMode.Replace;
        }

        /// <summary>
        /// Called on MouseLeaveWindow. Cancels transient interactions (drag, radius adjust)
        /// but preserves placed points so the line survives mouse leaving the scene view.
        /// </summary>
        /// <summary>
        /// Called on MouseLeaveWindow. Cancels transient interactions (drag, radius adjust)
        /// but preserves placed points so the line survives mouse leaving the scene view.
        /// If radius was being adjusted, restores the original value.
        /// </summary>
        public void CancelMouseLeave()
        {
            _activeDragTarget = -1;
            if (_isAdjustingRadius)
            {
                // Restore radius to pre-adjust value
                if (_adjustAll)
                {
                    for (int i = 0; i < _radii.Count; i++)
                        _radii[i] = _adjustStartRadius;
                }
                else if (_adjustTarget >= 0 && _adjustTarget < _radii.Count)
                {
                    _radii[_adjustTarget] = _adjustStartRadius;
                }
                _isAdjustingRadius = false;
            }
        }

        public void BeginRadiusAdjust(Vector2 mousePos, bool allPoints)
        {
            if (_radii.Count == 0) return;
            _isAdjustingRadius = true;
            _adjustCenter = mousePos;
            _adjustAll = allPoints;
            if (allPoints)
            {
                float sum = 0f;
                for (int i = 0; i < _radii.Count; i++) sum += _radii[i];
                _adjustStartRadius = sum / _radii.Count;
                _adjustTarget = -1;
            }
            else
            {
                _adjustTarget = GetRadiusScrollTarget(mousePos);
                if (_adjustTarget < 0) _adjustTarget = 0;
                _adjustStartRadius = _radii[_adjustTarget];
            }
        }

        public void EndRadiusAdjust()
        {
            _isAdjustingRadius = false;
        }

        public void CancelRadiusAdjust(MeshEditorSession session)
        {
            if (_adjustAll)
            {
                for (int i = 0; i < _radii.Count; i++)
                    _radii[i] = _adjustStartRadius;
            }
            else if (_adjustTarget >= 0 && _adjustTarget < _radii.Count)
            {
                _radii[_adjustTarget] = _adjustStartRadius;
            }
            _isAdjustingRadius = false;
            if (_snapshotTaken)
            {
                var group = session.VertexGroups?.ActiveGroup;
                if (group != null && !group.IsLocked)
                {
                    ApplyGradient(session, session.EditData, group,
                        SceneView.lastActiveSceneView, _pts, _radii);
                    FinalizeStroke(session, group);
                }
            }
        }

        /// <summary>
        /// Toggle soft/hard tip mode and re-apply gradient if active.
        /// </summary>
        public void ToggleSoftTips(MeshEditorSession session)
        {
            _softTips = !_softTips;
            if (_snapshotTaken)
            {
                var group = session.VertexGroups?.ActiveGroup;
                if (group != null && !group.IsLocked)
                {
                    ApplyGradient(session, session.EditData, group,
                        SceneView.lastActiveSceneView, _pts, _radii);
                    FinalizeStroke(session, group);
                }
            }
        }

        public void OnSceneGUI(MeshEditorSession session, SceneView sceneView, Event evt)
        {
            var group = session.VertexGroups?.ActiveGroup;
            if (group == null || group.IsLocked) return;

            var brush = session.SculptBrush;
            var data = session.EditData;

            if (!session.ShowGroupWeights)
            {
                session.ShowGroupWeights = true;
                session.MarkOverlayDirty();
            }

            if (_pts.Count > 0)
                DrawOverlay(sceneView);

            // ── F-key radius adjust mode ──
            if (_isAdjustingRadius)
            {
                HandleRadiusAdjust(session, data, group, sceneView, evt);
                return;
            }

            if (brush.IsAdjusting)
            {
                float previousTarget = brush.TargetWeight;
                float previousStrength = brush.Strength;
                WeightPaintAdjustUtility.HandleBrushAdjust(sceneView, evt, brush);

                if (_snapshotTaken &&
                    (Mathf.Abs(brush.TargetWeight - previousTarget) > 1e-6f
                    || Mathf.Abs(brush.Strength - previousStrength) > 1e-6f))
                {
                    ApplyGradient(session, data, group, sceneView, _pts, _radii);
                    FinalizeStroke(session, group);
                }
                return;
            }

            // ── Live re-apply when target weight changes via inspector ──
            if (_snapshotTaken)
            {
                float tw = brush.TargetWeight;
                float strength = brush.Strength;
                WeightBlendMode blendMode = brush.PaintBlendMode;
                if ((_prevTargetWeight >= 0f && Mathf.Abs(tw - _prevTargetWeight) > 1e-6f)
                    || (_prevStrength >= 0f && Mathf.Abs(strength - _prevStrength) > 1e-6f)
                    || blendMode != _prevBlendMode)
                {
                    ApplyGradient(session, data, group, sceneView, _pts, _radii);
                    FinalizeStroke(session, group);
                    sceneView.Repaint();
                }
                _prevTargetWeight = tw;
                _prevStrength = strength;
                _prevBlendMode = blendMode;
            }

            // Escape → cancel (also handled in keyboard handler, but guard for edge cases)
            if (evt.type == EventType.KeyDown && evt.keyCode == KeyCode.Escape && _state != State.Idle)
            {
                CancelDrag();
                evt.Use();
                sceneView.Repaint();
                return;
            }

            // Scroll wheel → adjust radius
            if (evt.type == EventType.ScrollWheel && _state != State.Idle && _pts.Count > 0)
            {
                int idx = GetRadiusScrollTarget(evt.mousePosition);
                if (idx >= 0)
                {
                    _radii[idx] = Mathf.Max(MinRadius, _radii[idx] - evt.delta.y * RadiusScrollStep);
                    if (_snapshotTaken)
                    {
                        ApplyGradient(session, data, group, sceneView, _pts, _radii);
                        FinalizeStroke(session, group);
                    }
                    evt.Use();
                    sceneView.Repaint();
                    return;
                }
            }

            switch (_state)
            {
                case State.Idle:
                    if (evt.type == EventType.MouseDown && evt.button == 0 && !evt.alt)
                    {
                        _pts.Clear();
                        _radii.Clear();
                        _pts.Add(evt.mousePosition);
                        _radii.Add(DefaultRadius);
                        _ctrlHeld = evt.control;
                        _snapshotTaken = false;
                        _state = State.Building;
                        evt.Use();
                        sceneView.Repaint();
                    }
                    break;

                case State.Building:
                    HandleBuilding(evt, data, sceneView, session, group);
                    break;

                case State.Active:
                    HandleActive(evt, data, sceneView, session, group);
                    break;
            }
        }

        void HandleRadiusAdjust(MeshEditorSession session, EditableMeshData data,
            VertexGroup group, SceneView sceneView, Event evt)
        {
            if (evt.type == EventType.MouseMove || evt.type == EventType.MouseDrag)
            {
                float delta = (evt.mousePosition.x - _adjustCenter.x) * 0.5f;
                float newRadius = Mathf.Max(MinRadius, _adjustStartRadius + delta);
                if (_adjustAll)
                {
                    for (int i = 0; i < _radii.Count; i++)
                        _radii[i] = newRadius;
                }
                else if (_adjustTarget >= 0 && _adjustTarget < _radii.Count)
                {
                    _radii[_adjustTarget] = newRadius;
                }
                if (_snapshotTaken)
                {
                    ApplyGradient(session, data, group, sceneView, _pts, _radii);
                    FinalizeStroke(session, group);
                }
                evt.Use();
                sceneView.Repaint();
            }
            else if (evt.type == EventType.MouseDown && evt.button == 0)
            {
                EndRadiusAdjust();
                evt.Use();
            }
            // Block all other input while adjusting
            if (evt.type != EventType.Repaint && evt.type != EventType.Layout)
            {
                evt.Use();
            }
        }

        int GetRadiusScrollTarget(Vector2 mouse)
        {
            if (_activeDragTarget >= 0) return _activeDragTarget;
            float bestDist = 60f; // generous pick range for scroll
            int bestIdx = -1;
            for (int i = 0; i < _pts.Count; i++)
            {
                float d = Vector2.Distance(mouse, _pts[i]);
                if (d < bestDist) { bestDist = d; bestIdx = i; }
            }
            return bestIdx;
        }

        void TakeSnapshotIfNeeded(MeshEditorSession session, VertexGroup group)
        {
            if (_snapshotTaken) return;
            session.RecordUndo("Line Fill Weight");
            _baseSnapshot = (float[])group.Weights.Clone();
            _mirrorSnapshots = new Dictionary<VertexGroup, float[]>();
            if (session.VertexGroups != null)
            {
                int counterIdx = session.VertexGroups.FindCounterpartGroup(session.VertexGroups.ActiveIndex);
                if (counterIdx >= 0)
                {
                    var counterpart = session.VertexGroups.Groups[counterIdx];
                    if (!counterpart.IsLocked)
                        _mirrorSnapshots[counterpart] = (float[])counterpart.Weights.Clone();
                }
            }
            if (session.PaintRestoreSnapshots == null && session.VertexGroups != null)
                session.PaintRestoreSnapshots = WeightPaintBlendUtility.CaptureRestoreSnapshots(session);
            _snapshotTaken = true;
        }

        void HandleBuilding(Event evt, EditableMeshData data, SceneView sceneView,
            MeshEditorSession session, VertexGroup group)
        {
            if (evt.type == EventType.MouseDown && evt.button == 0 && !evt.alt)
            {
                if (evt.shift)
                {
                    _pts.Add(evt.mousePosition);
                    _radii.Add(DefaultRadius);
                    if (_pts.Count >= 2)
                    {
                        // Re-capture ctrl from the current event so Ctrl held
                        // during tool-switch (Ctrl+7) doesn't bleed through
                        _ctrlHeld = evt.control;
                        TakeSnapshotIfNeeded(session, group);
                        ApplyGradient(session, data, group, sceneView, _pts, _radii);
                        FinalizeStroke(session, group);
                    }
                    evt.Use();
                    sceneView.Repaint();
                }
                else if (_pts.Count >= 2)
                {
                    _state = State.Active;
                    evt.Use();
                    sceneView.Repaint();
                }
                else
                {
                    // Re-capture ctrl from the current event so Ctrl held
                    // during tool-switch (Ctrl+7) doesn't bleed through
                    _ctrlHeld = evt.control;
                    _pts.Add(evt.mousePosition);
                    _radii.Add(DefaultRadius);
                    TakeSnapshotIfNeeded(session, group);
                    ApplyGradient(session, data, group, sceneView, _pts, _radii);
                    FinalizeStroke(session, group);
                    _state = State.Active;
                    evt.Use();
                    sceneView.Repaint();
                }
            }
        }

        void HandleActive(Event evt, EditableMeshData data, SceneView sceneView,
            MeshEditorSession session, VertexGroup group)
        {
            if (evt.type == EventType.MouseDown && evt.button == 0 && !evt.alt)
            {
                if (evt.shift)
                {
                    _pts.Add(evt.mousePosition);
                    _radii.Add(DefaultRadius);
                    ApplyGradient(session, data, group, sceneView, _pts, _radii);
                    FinalizeStroke(session, group);
                    evt.Use();
                    sceneView.Repaint();
                }
                else
                {
                    const float pickRadius = 20f;
                    float bestDist = float.MaxValue;
                    int bestIdx = -1;
                    for (int i = 0; i < _pts.Count; i++)
                    {
                        float d = Vector2.Distance(evt.mousePosition, _pts[i]);
                        if (d < pickRadius && d < bestDist)
                        {
                            bestDist = d;
                            bestIdx = i;
                        }
                    }

                    if (bestIdx >= 0)
                    {
                        _activeDragTarget = bestIdx;
                        evt.Use();
                    }
                    else
                    {
                        // Click away from handles: finalize and accept the line
                        CancelDrag();
                        evt.Use();
                        sceneView.Repaint();
                    }
                }
            }
            else if (evt.type == EventType.MouseDrag && _activeDragTarget >= 0)
            {
                _pts[_activeDragTarget] = evt.mousePosition;
                ApplyGradient(session, data, group, sceneView, _pts, _radii);
                evt.Use();
                sceneView.Repaint();
            }
            else if (evt.type == EventType.MouseUp && _activeDragTarget >= 0)
            {
                _activeDragTarget = -1;
                FinalizeStroke(session, group);
                evt.Use();
                sceneView.Repaint();
            }
        }

        // ─── Projection helpers ───

        static void ComputeArcLengths(List<Vector2> pts, out float[] cumLen, out float total)
        {
            int n = pts.Count;
            cumLen = new float[n];
            cumLen[0] = 0f;
            for (int i = 1; i < n; i++)
                cumLen[i] = cumLen[i - 1] + Vector2.Distance(pts[i - 1], pts[i]);
            total = cumLen[n - 1];
        }

        /// <summary>
        /// Interpolate radius at a given normalized arc-length t from per-point radii.
        /// </summary>
        static float InterpolateRadius(float arcT, List<float> radii, float[] cumLen, float total)
        {
            if (total < 1e-6f) return radii[0];
            float arc = arcT * total;

            for (int i = 0; i < radii.Count - 1; i++)
            {
                if (arc <= cumLen[i + 1] || i == radii.Count - 2)
                {
                    float segLen = cumLen[i + 1] - cumLen[i];
                    float localT = segLen > 1e-6f ? (arc - cumLen[i]) / segLen : 0f;
                    localT = Mathf.Clamp01(localT);
                    return Mathf.Lerp(radii[i], radii[i + 1], localT);
                }
            }
            return radii[radii.Count - 1];
        }

        /// <summary>
        /// Weight profile along normalized arc-length t ∈ [0,1].
        /// First segment = ramp 0→TW, middle = hold TW, last segment = ramp TW→0.
        /// When softTips is true, uses smooth (cosine) ramps for gentler rolloff.
        /// </summary>
        float EvaluateProfile(float t, float targetWeight,
            int pointCount, float[] cumLen, float total)
        {
            if (total < 1e-6f || t <= 0f || t >= 1f) return 0f;

            float tFadeIn  = cumLen[1] / total;
            float tFadeOut = cumLen[pointCount - 2] / total;

            if (tFadeOut <= tFadeIn)
            {
                float mid = (tFadeOut + tFadeIn) * 0.5f;
                if (mid < 1e-6f || mid > 1f - 1e-6f)
                    return targetWeight * SmoothOrLinear(Mathf.Clamp01(1f - t));
                float raw = t <= mid ? (t / mid) : ((1f - t) / (1f - mid));
                return targetWeight * SmoothOrLinear(raw);
            }

            if (t <= tFadeIn)
            {
                float raw = tFadeIn > 1e-6f ? (t / tFadeIn) : 1f;
                return targetWeight * SmoothOrLinear(raw);
            }
            if (t >= tFadeOut)
            {
                float raw = (1f - tFadeOut) > 1e-6f ? ((1f - t) / (1f - tFadeOut)) : 1f;
                return targetWeight * SmoothOrLinear(raw);
            }
            return targetWeight;
        }

        /// <summary>
        /// When soft tips enabled, apply smoothstep for gentler gradient rolloff.
        /// Otherwise pass through linearly.
        /// </summary>
        float SmoothOrLinear(float x)
        {
            if (!_softTips) return x;
            // Smoothstep: 3x² - 2x³
            x = Mathf.Clamp01(x);
            return x * x * (3f - 2f * x);
        }

        // ─── Closest-point-on-polyline evaluation ───

        /// <summary>
        /// Evaluate gradient weight for a vertex by finding the single closest
        /// point on the entire polyline. This produces a continuous band that
        /// naturally fans on the outside of bends and pinches on the inside,
        /// with smooth gradient falloff at the start/end of the curve.
        /// No per-segment max, no joint circles — one unified evaluation.
        /// </summary>
        float EvaluateVertex(Vector2 screenPos, List<Vector2> pts, List<float> radii,
            float[] cumLen, float total, int pointCount, float targetWeight)
        {
            if (pts.Count < 2) return 0f;

            // Find the closest point on the entire polyline
            float bestDistSq = float.MaxValue;
            float bestArc = 0f;

            for (int i = 0; i < pts.Count - 1; i++)
            {
                Vector2 a = pts[i], b = pts[i + 1];
                Vector2 ab = b - a;
                float segLenSq = ab.sqrMagnitude;

                float t;
                if (segLenSq < 1e-8f)
                    t = 0f;
                else
                    t = Mathf.Clamp01(Vector2.Dot(screenPos - a, ab) / segLenSq);

                Vector2 closest = a + ab * t;
                float distSq = (screenPos - closest).sqrMagnitude;

                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    bestArc = cumLen[i] + t * (cumLen[i + 1] - cumLen[i]);
                }
            }

            float dist = bestDistSq > 0f ? Mathf.Sqrt(bestDistSq) : 0f;
            float arcT = total > 1e-6f ? bestArc / total : 0f;

            // Radius at this arc position
            float r = InterpolateRadius(arcT, radii, cumLen, total);
            if (dist >= r) return 0f;

            // Edge falloff: full weight through 70% of radius, quadratic ease to 0
            float edgeFrac = dist / r;
            float edgeFalloff;
            if (edgeFrac < 0.7f)
                edgeFalloff = 1f;
            else
            {
                float x = (edgeFrac - 0.7f) / 0.3f;
                edgeFalloff = (1f - x) * (1f - x);
            }

            float profileW = EvaluateProfile(arcT, targetWeight, pointCount, cumLen, total);
            return profileW * edgeFalloff;
        }

        void ApplyGradient(MeshEditorSession session, EditableMeshData data,
            VertexGroup group, SceneView sceneView, List<Vector2> pts, List<float> radii)
        {
            ComputeArcLengths(pts, out float[] cumLen, out float total);
            if (total < 1f) return;

            float targetWeight = session.SculptBrush.TargetWeight;
            float opacity = session.SculptBrush.Strength;
            WeightBlendMode blendMode = WeightPaintBlendUtility.ResolveMode(session.SculptBrush, _ctrlHeld);
            int weldedCount = data.Weld.WeldedCount;
            int pointCount = pts.Count;
            var values = new float[weldedCount];
            var included = new bool[weldedCount];

            for (int w = 0; w < weldedCount; w++)
            {
                Vector3 worldPos = GetProjectionWorldPosition(data, w, session.UseDisplayPositions);
                Vector2 screenPos = HandleUtility.WorldToGUIPoint(worldPos);

                float gradW = EvaluateVertex(screenPos, pts, radii, cumLen, total, pointCount, targetWeight);
                if (gradW < 1e-6f) continue;

                included[w] = true;
                values[w] = gradW;
            }

            float[] sourceSigns =
            {
                WeightPaintSymmetryUtility.ResolveDominantSide(values, session.SideLockX ? null : session.SymmetryX),
                WeightPaintSymmetryUtility.ResolveDominantSide(values, session.SymmetryY),
                WeightPaintSymmetryUtility.ResolveDominantSide(values, session.SymmetryZ)
            };

            var specs = WeightPaintSymmetryUtility.BuildSpecs(session, sourceSigns);
            if (specs.Count == 0)
            {
                if (_baseSnapshot != null)
                    System.Array.Copy(_baseSnapshot, group.Weights, _baseSnapshot.Length);

                for (int w = 0; w < weldedCount; w++)
                {
                    if (!included[w]) continue;

                    float baseW = _baseSnapshot != null ? _baseSnapshot[w] : group.Weights[w];
                    group.SetWeight(w, WeightPaintBlendUtility.ComposeBrush(baseW, values[w], opacity, blendMode));
                }
            }
            else
            {
                VertexGroup xMirrorGroup = WeightPaintSymmetryUtility.HasAxis(specs, 0)
                    ? WeightPaintSymmetryUtility.ResolveXAxisMirrorGroup(session, group)
                    : group;
                float[] xMirrorSnapshot = WeightPaintSymmetryUtility.ResolveSnapshot(
                    xMirrorGroup,
                    group,
                    _baseSnapshot,
                    _mirrorSnapshots);

                WeightPaintSymmetryUtility.RestoreSnapshots(group, _baseSnapshot, xMirrorGroup, xMirrorSnapshot);
                // Unpaired points follow their mirror image here as in a stroke, or stay still (Unpaired Points, 2.0.85).
                if (MeshEditorSession.UseSpatialFillFallback)
                {
                    WeightPaintSymmetryUtility.ApplySpatiallyResampledDirectValues(values, included, false,
                        data, group, _baseSnapshot, xMirrorGroup, xMirrorSnapshot, specs, blendMode, opacity);
                }
                else
                {
                    WeightPaintSymmetryUtility.ApplySymmetricDirectValues(values, included, false,
                        group, _baseSnapshot, xMirrorGroup, xMirrorSnapshot, specs, blendMode, opacity);
                }
            }

            session.MarkOverlayDirty();
        }

        static Vector3 GetProjectionWorldPosition(EditableMeshData data, int weldedIndex, bool useDisplay)
        {
            return useDisplay && data.HasDisplayPositions
                ? data.GetDisplayWorldPosition(weldedIndex)
                : data.GetWorldPosition(weldedIndex);
        }

        void FinalizeStroke(MeshEditorSession session, VertexGroup group)
        {
            if (group.Type == VertexGroupType.Bone)
                session.CommitBoneWeightChanges();
            else
                session.VertexGroups.IsDirty = true;
            session.MarkOverlayDirty();
        }

        // ─── Drawing ───

        void DrawOverlay(SceneView sceneView)
        {
            Handles.BeginGUI();

            int count = _pts.Count;
            Color cFalloff = new Color(1f, 0.3f, 0.3f, 0.9f);
            Color cFull    = new Color(0.3f, 1f, 0.3f, 0.9f);

            // Lines
            for (int i = 0; i < count - 1; i++)
            {
                bool fade = (i == 0 || i == count - 2);
                Color lc = (count <= 2 || fade)
                    ? new Color(1f, 0.6f, 0f, 0.7f) : new Color(0f, 1f, 0.5f, 0.7f);
                DrawScreenLine(_pts[i], _pts[i + 1], lc, 2f);
            }

            // Points + radius rings
            for (int i = 0; i < count; i++)
            {
                bool isFalloff = (i == 0 || i == count - 1);
                Color pc = isFalloff ? cFalloff : cFull;

                // Radius ring
                Color ringColor = new Color(pc.r, pc.g, pc.b, 0.25f);
                DrawScreenCircle(_pts[i], _radii[i], ringColor);

                // Dot
                DrawScreenDot(_pts[i], pc, 6f);

                // Compact label: just index number, no "(0)"/"(full)" text
                var style = new GUIStyle(GUI.skin.label)
                {
                    normal = { textColor = pc },
                    fontSize = 10,
                    fontStyle = FontStyle.Bold,
                    alignment = TextAnchor.MiddleCenter
                };
                GUI.Label(new Rect(_pts[i].x - 6, _pts[i].y - 18, 12, 14), (i + 1).ToString(), style);
            }

            // Soft tips indicator
            if (_softTips && count >= 2)
            {
                var tipStyle = new GUIStyle(GUI.skin.label)
                {
                    normal = { textColor = new Color(0.6f, 0.9f, 1f, 0.8f) },
                    fontSize = 10,
                    fontStyle = FontStyle.Bold,
                    alignment = TextAnchor.MiddleLeft
                };
                Vector2 mid = (_pts[0] + _pts[count - 1]) * 0.5f;
                GUI.Label(new Rect(mid.x + 15, mid.y - 7, 80, 14), "Soft Tips", tipStyle);
            }

            Handles.EndGUI();
        }

        static void DrawScreenLine(Vector2 a, Vector2 b, Color color, float thickness)
        {
            Color prev = Handles.color;
            Handles.color = color;
            Handles.DrawLine(new Vector3(a.x, a.y, 0), new Vector3(b.x, b.y, 0), thickness);
            Handles.color = prev;
        }

        static void DrawScreenDot(Vector2 pos, Color color, float radius)
        {
            var prev = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(new Rect(pos.x - radius, pos.y - radius, radius * 2, radius * 2),
                Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0, color, 0, radius);
            GUI.color = prev;
        }

        static void DrawScreenCircle(Vector2 center, float radius, Color color)
        {
            Color prev = Handles.color;
            Handles.color = color;
            const int segs = 48;
            float step = 2f * Mathf.PI / segs;
            Vector3 prevPt = new Vector3(center.x + radius, center.y, 0);
            for (int i = 1; i <= segs; i++)
            {
                float angle = i * step;
                Vector3 pt = new Vector3(center.x + Mathf.Cos(angle) * radius,
                    center.y + Mathf.Sin(angle) * radius, 0);
                Handles.DrawLine(prevPt, pt, 1.5f);
                prevPt = pt;
            }
            Handles.color = prev;
        }
    }
}
