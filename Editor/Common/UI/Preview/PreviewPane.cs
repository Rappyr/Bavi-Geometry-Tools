using System;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// ONE VIEWER PICTURE (2.0.107, Docs/38): its own preview scene (<see cref="PreviewRenderUtility"/>), never the Scene
    /// view, so nothing on the avatar changes; a camera that turns about a point, moves and zooms the way Simple Shape
    /// Transfer's viewer does (written after it; that viewer keeps its own code, which its pick tools are woven into).
    ///
    /// | Input | Does |
    /// |---|---|
    /// | Right-drag, or left-drag | Turns the view about its point |
    /// | Middle-drag | Moves the view |
    /// | Wheel | Zooms |
    /// | F | Frames everything (<see cref="FrameRequested"/>) |
    ///
    /// The caller draws its meshes through <see cref="Draw"/>'s callback with <see cref="PreviewRenderUtility.DrawMesh(Mesh, Matrix4x4, Material, int)"/>
    /// and disposes the pane with its window.
    /// </summary>
    public sealed class PreviewPane : IDisposable
    {
        public const string Hint = "Right-drag or drag turns, middle-drag moves, the wheel zooms, F focuses on everything.";
        const float FieldOfView = 30f;

        PreviewRenderUtility _view;
        public Vector3 Pivot;
        public float Distance = 1f;
        public float Yaw = 180f, Pitch = 10f;
        /// <summary>The size of what is shown, for the far clip plane.</summary>
        public float SceneSize = 1f;

        /// <summary>Asked for by F; the caller frames what it shows (<see cref="Frame"/>).</summary>
        public event Action FrameRequested;
        /// <summary>The picture changed by input: the window should repaint.</summary>
        public event Action RepaintRequested;

        int _dragButton = -1;

        Quaternion Rotation => Quaternion.Euler(Pitch, Yaw, 0f);

        /// <summary>The picture's width over its height as last drawn, so <see cref="Frame"/> fits the picture's own shape.</summary>
        float _aspect = 1f;

        /// <summary>
        /// Fits <paramref name="bounds"/> in the view, turned as it is: the box's corners fill <paramref name="fill"/> of the
        /// picture's width or height, whichever is reached first (2.1.0, twenty-second round, a critic: a fit to the box's
        /// sphere left a standing avatar at 63 % of the picture's width, in a wide dark margin).
        /// </summary>
        public void Frame(Bounds bounds, float fill = 0.88f)
        {
            float size = Mathf.Max(bounds.size.magnitude, 1e-3f);
            Pivot = bounds.center;
            SceneSize = size;
            float tanV = Mathf.Tan(FieldOfView * 0.5f * Mathf.Deg2Rad) * Mathf.Clamp(fill, 0.1f, 1f);
            float tanH = tanV * Mathf.Max(_aspect, 0.05f);
            Quaternion toView = Quaternion.Inverse(Rotation);
            float distance = 0f;
            for (int k = 0; k < 8; k++)
            {
                var corner = new Vector3((k & 1) == 0 ? -1f : 1f, (k & 2) == 0 ? -1f : 1f, (k & 4) == 0 ? -1f : 1f);
                Vector3 local = toView * Vector3.Scale(corner, bounds.extents);
                // The eye is at -Distance on the view's z: a corner nearer to it (z < 0) needs the eye further back.
                distance = Mathf.Max(distance, Mathf.Abs(local.x) / tanH - local.z, Mathf.Abs(local.y) / tanV - local.z);
            }
            Distance = Mathf.Max(distance, size * 0.6f, 1e-3f);
            RepaintRequested?.Invoke();
        }

        /// <summary>Moves the view to a sphere: <paramref name="centre"/>, <paramref name="radius"/>, so it fills about a quarter of the picture.</summary>
        public void Focus(Vector3 centre, float radius)
        {
            Pivot = centre;
            Distance = Mathf.Max(radius * 4f, SceneSize * 0.08f, 1e-3f);
            RepaintRequested?.Invoke();
        }

        /// <summary>Handles the mouse and F over <paramref name="rect"/>. Call before <see cref="Draw"/> in the same pass.</summary>
        public void HandleInput(Rect rect)
        {
            Event e = Event.current;
            int id = GUIUtility.GetControlID("BaviPreviewPane".GetHashCode(), FocusType.Passive, rect);
            switch (e.GetTypeForControl(id))
            {
                case EventType.MouseDown:
                    if (!rect.Contains(e.mousePosition)) break;
                    GUIUtility.hotControl = id;
                    GUIUtility.keyboardControl = id;
                    _dragButton = e.button;
                    e.Use();
                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl != id) break;
                    if (_dragButton == 2) Move(e.delta, rect.height);
                    else
                    {
                        Yaw += e.delta.x * 0.4f;
                        Pitch = Mathf.Clamp(Pitch + e.delta.y * 0.4f, -89f, 89f);
                    }
                    e.Use();
                    RepaintRequested?.Invoke();
                    break;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl != id) break;
                    GUIUtility.hotControl = 0;
                    _dragButton = -1;
                    e.Use();
                    break;
                case EventType.ScrollWheel:
                    if (!rect.Contains(e.mousePosition)) break;
                    Distance *= Mathf.Pow(1.1f, e.delta.y);
                    e.Use();
                    RepaintRequested?.Invoke();
                    break;
                case EventType.KeyDown:
                    if (e.keyCode == KeyCode.F && (GUIUtility.keyboardControl == id || rect.Contains(e.mousePosition)))
                    {
                        FrameRequested?.Invoke();
                        e.Use();
                    }
                    break;
            }
        }

        void Move(Vector2 delta, float height)
        {
            Vector3 right = Rotation * Vector3.right, up = Rotation * Vector3.up;
            // 2·tan(15°) of the distance spans the picture's height (a 30° field of view).
            float perPixel = 0.536f * Distance / Mathf.Max(height, 1f);
            Pivot += (-right * delta.x + up * delta.y) * perPixel;
        }

        /// <summary>Renders the preview scene into <paramref name="rect"/>: <paramref name="draw"/> adds the meshes.</summary>
        public void Draw(Rect rect, Action<PreviewRenderUtility> draw)
        {
            if (Event.current.type != EventType.Repaint || rect.width < 2f || rect.height < 2f) return;
            if (_view == null)
            {
                _view = new PreviewRenderUtility();
                _view.camera.fieldOfView = FieldOfView;
                _view.camera.clearFlags = CameraClearFlags.SolidColor;
                // The shader lights itself from the eye; Unity's two preview lights would only add to it.
                _view.lights[0].intensity = 0f;
                _view.lights[1].intensity = 0f;
            }
            Camera camera = _view.camera;
            _view.BeginPreview(rect, GUIStyle.none);
            camera.transform.rotation = Rotation;
            camera.transform.position = Pivot + Rotation * new Vector3(0f, 0f, -Distance);
            camera.nearClipPlane = Mathf.Max(Distance * 0.01f, 1e-4f);
            camera.farClipPlane = Distance * 10f + SceneSize * 4f;
            camera.fieldOfView = FieldOfView;
            camera.aspect = _aspect = rect.width / rect.height;
            camera.backgroundColor = PreviewPalette.Background;
            draw(_view);
            _view.Render(false, false);
            Texture texture = _view.EndPreview();
            GUI.DrawTexture(rect, texture, ScaleMode.StretchToFill, false);
        }

        /// <summary>
        /// Where <paramref name="world"/> lands in <paramref name="rect"/> as last drawn (false when behind the eye or not
        /// drawn yet), and how many pixels a metre spans there: markers over the picture.
        /// </summary>
        public bool WorldToGui(Rect rect, Vector3 world, out Vector2 gui, out float pixelsPerMetre)
        {
            gui = default;
            pixelsPerMetre = 0f;
            if (_view == null) return false;
            Camera camera = _view.camera;
            Vector3 viewport = camera.WorldToViewportPoint(world);
            if (viewport.z <= 0f) return false;
            gui = new Vector2(rect.x + viewport.x * rect.width, rect.y + (1f - viewport.y) * rect.height);
            pixelsPerMetre = rect.height / (2f * Mathf.Tan(FieldOfView * 0.5f * Mathf.Deg2Rad) * viewport.z);
            return true;
        }

        /// <summary>The convex hull of points on screen (Andrew's monotone chain), in order round it: a framed area's outline.</summary>
        public static System.Collections.Generic.List<Vector2> Hull(System.Collections.Generic.List<Vector2> points)
        {
            var sorted = new System.Collections.Generic.List<Vector2>(points);
            sorted.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
            if (sorted.Count < 3) return sorted;
            float Cross(Vector2 o, Vector2 a, Vector2 b) => (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x);
            var hull = new System.Collections.Generic.List<Vector2>();
            foreach (Vector2 p in sorted)
            {
                while (hull.Count >= 2 && Cross(hull[hull.Count - 2], hull[hull.Count - 1], p) <= 0f) hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            int lower = hull.Count + 1;
            for (int i = sorted.Count - 2; i >= 0; i--)
            {
                Vector2 p = sorted[i];
                while (hull.Count >= lower && Cross(hull[hull.Count - 2], hull[hull.Count - 1], p) <= 0f) hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            hull.RemoveAt(hull.Count - 1);
            return hull;
        }

        /// <summary>
        /// The camera's world-to-clip matrix as last drawn (false before the first draw): many points projected at once
        /// (2.1.0, Weight Transfer's viewer: the vertex under the mouse, <see cref="NearestToEye"/>).
        /// </summary>
        public bool LastWorldToClip(out Matrix4x4 worldToClip)
        {
            worldToClip = default;
            if (_view == null) return false;
            Camera camera = _view.camera;
            worldToClip = camera.projectionMatrix * camera.worldToCameraMatrix;
            return true;
        }

        /// <summary>
        /// The point of <paramref name="positions"/> nearest the eye that lands within <paramref name="radius"/> pixels of
        /// <paramref name="mouse"/> in <paramref name="rect"/>, nearer than <paramref name="nearerThan"/> (the clip w, which
        /// grows with the distance from the eye), or -1; <paramref name="depth"/> its clip w. The same point as a plain scan
        /// in order (the first of equal depth), found on every core: a plain scan took 12 ms on an outfit of 440,000
        /// vertices, on every move of the mouse (2.1.0, twentieth round).
        /// </summary>
        public static int NearestToEye(Matrix4x4 worldToClip, Rect rect, Vector2 mouse, Vector3[] positions, float radius, float nearerThan, out float depth)
        {
            depth = nearerThan;
            if (positions == null || positions.Length == 0) return -1;
            int n = positions.Length;
            float m00 = worldToClip.m00, m01 = worldToClip.m01, m02 = worldToClip.m02, m03 = worldToClip.m03;
            float m10 = worldToClip.m10, m11 = worldToClip.m11, m12 = worldToClip.m12, m13 = worldToClip.m13;
            float m30 = worldToClip.m30, m31 = worldToClip.m31, m32 = worldToClip.m32, m33 = worldToClip.m33;
            float rx = rect.x, ry = rect.y, rw = rect.width, rh = rect.height, mx = mouse.x, my = mouse.y, r2 = radius * radius;
            int chunks = Mathf.Clamp(n / 8192, 1, Environment.ProcessorCount * 2);
            var bestDepth = new float[chunks];
            var bestIndex = new int[chunks];
            float limit = nearerThan;
            System.Threading.Tasks.Parallel.For(0, chunks, c =>
            {
                int from = (int)((long)n * c / chunks), to = (int)((long)n * (c + 1) / chunks);
                float best = limit;
                int found = -1;
                for (int i = from; i < to; i++)
                {
                    Vector3 p = positions[i];
                    float w = m30 * p.x + m31 * p.y + m32 * p.z + m33;
                    if (w <= 1e-5f || w >= best) continue;
                    float dx = rx + ((m00 * p.x + m01 * p.y + m02 * p.z + m03) / w * 0.5f + 0.5f) * rw - mx;
                    if (dx * dx > r2) continue;
                    float dy = ry + (0.5f - (m10 * p.x + m11 * p.y + m12 * p.z + m13) / w * 0.5f) * rh - my;
                    if (dx * dx + dy * dy > r2) continue;
                    best = w;
                    found = i;
                }
                bestDepth[c] = best;
                bestIndex[c] = found;
            });
            int index = -1;
            for (int c = 0; c < chunks; c++)
                if (bestIndex[c] >= 0 && bestDepth[c] < depth)
                {
                    depth = bestDepth[c];
                    index = bestIndex[c];
                }
            return index;
        }

        public void Dispose()
        {
            _view?.Cleanup();
            _view = null;
        }
    }
}
