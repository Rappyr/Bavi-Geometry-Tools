using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;
using SelectionMode = BaviGeometry.MeshEditor.Core.SelectionMode;

namespace BaviGeometry.MeshEditor
{
    public partial class MeshEditorSession
    {
        // ── The select mode and picking by element (Docs/23, step M3) ──
        //
        // The vertex, edge and face selection lives in Core/ElementSelection.cs, picking in
        // Core/ElementPicking.cs; this is where the session answers their two questions: which
        // elements may be selected (the meshes' Editable boxes and material limits, through
        // CanSelectVertex) and what the camera sees. "Seen" is a raycast of the picture, the rule
        // vertex picking has always used, with the same tolerance (Core/OcclusionTolerance.cs).

        internal const string SelectModePref = "BMeshEditor_SelectMode";

        /// <summary>The edge and face selection over the session's topology; the vertex set stays <see cref="Selection"/>.</summary>
        internal ElementSelection Elements { get; private set; }

        /// <summary>Vertex, edge or face: what a click, a box and a circle select. Remembered per user.</summary>
        public ElementMode SelectMode
        {
            get => Elements?.Mode ?? ElementMode.Vertex;
            set
            {
                if (Elements == null || Elements.Mode == value) return;
                Elements.SetMode(value);
                EditorPrefs.SetInt(SelectModePref, (int)value);
                AfterElementSelectionChanged();
            }
        }

        void CreateElementSelection()
        {
            int stored = EditorPrefs.GetInt(SelectModePref, 0);
            var mode = stored >= 0 && stored <= (int)ElementMode.Face ? (ElementMode)stored : ElementMode.Vertex;
            Elements = new ElementSelection(Selection, EditSet.Topology, EditSet.Data.CanSelectVertex, mode);
            CreateHiddenElements();
        }

        void AfterElementSelectionChanged()
        {
            Proportional?.MarkDirty();
            OnSelectionChanged?.Invoke();
            SceneView.RepaintAll();
        }

        /// <summary>The picture projected once for one click or gesture, with what has been found seen so far.</summary>
        internal sealed class PickGesture
        {
            public ScreenProjection Projection;
            public Vector3[] World;
            public Vector2[] Gui;
            public bool[] Front;
            public readonly Dictionary<int, bool> VertexSeen = new Dictionary<int, bool>();
            public readonly Dictionary<int, bool> TriangleSeen = new Dictionary<int, bool>();
            public readonly Dictionary<int, bool> FaceSeen = new Dictionary<int, bool>();
            public int PictureVersion;
            public bool XRay;
        }

        PickGesture _gesture;

        /// <summary>Make the picture current and project it for <paramref name="camera"/>; a circle gesture keeps it while the picture and the camera stay.</summary>
        internal PickGesture BeginPick(Camera camera, bool keep = false)
        {
            EnsurePictureCurrent();
            var projection = new ScreenProjection(camera, EditorGUIUtility.pixelsPerPoint);
            if (keep && _gesture != null && _gesture.PictureVersion == _picture.Version && _gesture.XRay == XRayMode
                && _gesture.Projection.CameraPosition == projection.CameraPosition && _gesture.Projection.CameraForward == projection.CameraForward)
                return _gesture;
            var gesture = new PickGesture
            {
                Projection = projection,
                World = _picture.DisplayWelded,
                PictureVersion = _picture.Version,
                XRay = XRayMode,
            };
            ElementPicking.ProjectAll(gesture.World, projection, ref gesture.Gui, ref gesture.Front);
            _gesture = gesture;
            return gesture;
        }

        /// <summary>Does the camera see <paramref name="world"/>, a point of the picture? A raycast of the picture; within <see cref="OcclusionTolerance"/> (0.1 mm, or 0.02% of the distance) of the first hit counts as seen.</summary>
        internal bool Seen(Vector3 world, in ScreenProjection projection)
        {
            Ray ray = projection.RayTo(world);
            float distance = Vector3.Dot(world - ray.origin, ray.direction);
            if (distance < 1e-5f) return true;
            BVHHit hit = RaycastPicture(ray);
            if (!hit.Valid) return true;
            Vector3 hitWorld = UseDisplayPositions && EditData.HasDisplayPositions
                ? hit.DisplayWorldPoint
                : EditData.LocalToWorld.MultiplyPoint3x4(hit.ClosestPoint);
            return Vector3.Dot(hitWorld - ray.origin, ray.direction) >= distance - OcclusionTolerance.At(distance);
        }

        Func<Vector3, bool> PointSeen(PickGesture g)
        {
            if (g.XRay) return null;
            var projection = g.Projection;
            return world => Seen(world, projection);
        }

        Func<int, bool> VertexSeen(PickGesture g)
        {
            if (g.XRay) return null;
            return w =>
            {
                if (!g.VertexSeen.TryGetValue(w, out bool seen)) g.VertexSeen[w] = seen = Seen(g.World[w], g.Projection);
                return seen;
            };
        }

        Func<int, bool> TriangleSeen(PickGesture g)
        {
            if (g.XRay) return null;
            return t =>
            {
                if (!g.TriangleSeen.TryGetValue(t, out bool seen))
                    g.TriangleSeen[t] = seen = Seen(ElementPicking.TriangleCentre(Elements.Topology, g.World, t), g.Projection);
                return seen;
            };
        }

        Func<int, Vector3, bool> FaceSeen(PickGesture g)
        {
            if (g.XRay) return null;
            return (f, centre) =>
            {
                if (!g.FaceSeen.TryGetValue(f, out bool seen)) g.FaceSeen[f] = seen = Seen(centre, g.Projection);
                return seen;
            };
        }

        /// <summary>
        /// Face mode's shape test: with polygons known, a polygon whose centre is inside (Blender's
        /// face-centre rule, Docs/25); otherwise a triangle whose centre is.
        /// </summary>
        List<int> FacesInShape(PickGesture g, Rect rect, Vector2 centre, float radius)
        {
            if (Elements.FacesKeptInEveryMode)
                return ElementPicking.FacesInShape(Elements.Faces, Elements.Topology, g.World, g.Gui, g.Front, g.Projection,
                    rect, centre, radius, Elements.CanSelectTriangle, FaceSeen(g));
            return ElementPicking.TrianglesInShape(Elements.Topology, g.World, g.Gui, g.Front, g.Projection,
                rect, centre, radius, Elements.CanSelectTriangle, TriangleSeen(g));
        }

        /// <summary>A click with a selection tool or in empty space: the element of the select mode under <paramref name="gui"/>.</summary>
        internal void SelectElementAt(Vector2 gui, Camera camera, SelectionMode op)
        {
            if (Elements == null || SelectMode == ElementMode.Vertex)
            {
                long serialBefore = Selection.LatestUndoSerial;
                int picked = MeshRaycast.PickVertex(gui, EditData, camera, xRay: XRayMode, useDisplay: UseDisplayPositions);
                if (picked >= 0)
                {
                    if (op == SelectionMode.Replace) Selection.ClearSelection();
                    else Selection.PushUndo();
                    if (op == SelectionMode.Subtract) Selection.Deselect(picked);
                    else Selection.Select(picked);
                }
                else if (op == SelectionMode.Replace) Selection.ClearSelection();
                NoteClick(serialBefore);
                AfterElementSelectionChanged();
                return;
            }

            PickGesture g = BeginPick(camera);
            Selection.PushUndo();
            if (SelectMode == ElementMode.Edge)
            {
                int edge = ElementPicking.NearestEdge(Elements.Topology, g.World, g.Gui, g.Front, gui,
                    ElementPicking.EdgePickPixels, Elements.CanSelectEdge, PointSeen(g));
                if (edge >= 0) Elements.ApplyEdges(new[] { edge }, op);
                else if (op == SelectionMode.Replace) Elements.ApplyEdges(Array.Empty<int>(), op);
            }
            else
            {
                BVHHit hit = RaycastPicture(HandleUtility.GUIPointToWorldRay(gui));
                int triangle = hit.Valid ? hit.TriangleIndex : -1;
                if (triangle >= 0 && Elements.CanSelectTriangle(triangle)) Elements.ApplyTriangles(new[] { triangle }, op);
                else if (op == SelectionMode.Replace) Elements.ApplyTriangles(Array.Empty<int>(), op);
            }
            NoteClick();
            AfterElementSelectionChanged();
        }

        /// <summary>A box drag: the elements of the select mode inside <paramref name="rect"/>.</summary>
        internal void SelectElementsInRect(Rect rect, Camera camera, SelectionMode op)
        {
            if (Elements == null || SelectMode == ElementMode.Vertex)
            {
                Selection.SelectInScreenRect(rect, camera, op, XRayMode, UseDisplayPositions);
                AfterElementSelectionChanged();
                return;
            }
            PickGesture g = BeginPick(camera);
            Selection.PushUndo();
            if (SelectMode == ElementMode.Edge)
                Elements.ApplyEdges(ElementPicking.EdgesInRect(Elements.Topology, g.Gui, g.Front, rect, Elements.CanSelectEdge, VertexSeen(g)), op);
            else
                Elements.ApplyTriangles(FacesInShape(g, rect, default, 0f), op);
            AfterElementSelectionChanged();
        }

        /// <summary>
        /// One stroke event of circle select: the elements of the select mode under the circle.
        /// The caller records the undo step at the press. The projection and what was found seen
        /// are kept for the whole stroke (the camera does not move during it).
        /// </summary>
        internal void SelectElementsInCircle(Vector2 centre, float radius, Camera camera, SelectionMode op)
        {
            if (Elements == null || SelectMode == ElementMode.Vertex)
            {
                Selection.SelectInScreenCircle(centre, radius, camera, op, XRayMode, UseDisplayPositions);
                AfterElementSelectionChanged();
                return;
            }
            PickGesture g = BeginPick(camera, keep: true);
            if (SelectMode == ElementMode.Edge)
                Elements.ApplyEdges(ElementPicking.EdgesInCircle(Elements.Topology, g.World, g.Gui, g.Front, centre, radius,
                    Elements.CanSelectEdge, PointSeen(g)), op == SelectionMode.Subtract ? op : SelectionMode.Add);
            else
                Elements.ApplyTriangles(FacesInShape(g, default, centre, radius), op == SelectionMode.Subtract ? op : SelectionMode.Add);
            AfterElementSelectionChanged();
        }

        /// <summary>Invert in the select mode: faces in face mode, edges in edge mode, vertices otherwise.</summary>
        internal void InvertSelectionInMode()
        {
            if (Elements == null) { Selection.InvertSelection(); AfterElementSelectionChanged(); return; }
            Elements.Invert();
            AfterElementSelectionChanged();
        }
    }
}
