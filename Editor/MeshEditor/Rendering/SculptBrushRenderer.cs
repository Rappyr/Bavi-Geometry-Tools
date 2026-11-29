using BaviGeometry.Common;
using BaviGeometry.MeshEditor.SculptTools;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Rendering
{
    /// <summary>
    /// Renders the sculpt brush cursor on the mesh surface: a 3D circle oriented
    /// along the surface normal, plus an inner strength indicator.
    /// </summary>
    public static class SculptBrushRenderer
    {
        static readonly Color BrushOuterColor = new Color(1f, 1f, 1f, 0.85f);
        static readonly Color BrushInnerColor = new Color(1f, 0.7f, 0.2f, 0.5f);
        static readonly Color BrushFillColor = new Color(1f, 1f, 1f, 0.04f);
        static readonly Color AdjustRadiusColor = new Color(0.3f, 0.8f, 1f, 0.9f);
        static readonly Color AdjustStrengthColor = new Color(1f, 0.6f, 0.2f, 0.9f);

        static readonly Color BrushReachColor = new Color(1f, 1f, 1f, 0.35f);

        /// <summary>
        /// Draw the 3D brush cursor on the mesh surface. <paramref name="reachRadius"/> is how far
        /// the active tool's stroke reaches in world units; when it is wider than the brush radius
        /// (Elastic Grab, 2.5 radii) a faint outer ring shows it, so the ring never understates
        /// what a stroke moves (Docs/21-two-spaces.md: the footprint is what the ring shows).
        /// </summary>
        /// <param name="hitWelded">The welded vertex nearest the hit, whose mirror partner the mirror rings sit on; -1 for none.</param>
        public static void Draw(MeshEditorSession session, SceneView sceneView,
            Vector3 hitWorldPos, Vector3 hitNormal, Vector3 hitLocalPos, bool hitValid, float reachRadius = 0f,
            int hitWelded = -1)
        {
            if (!hitValid) return;

            var brush = session.SculptBrush;
            float radius = brush.Radius;
            float strength = brush.Strength;

            Camera cam = Camera.current;
            if (cam == null) return;

            // Outer radius circle (white) — oriented along surface normal
            Handles.color = BrushOuterColor;
            Handles.DrawWireDisc(hitWorldPos, hitNormal, radius);
            // Thicken with slight offset
            Handles.DrawWireDisc(hitWorldPos, hitNormal, radius * 0.998f);

            // Also draw camera-facing circle for clarity at grazing angles
            Vector3 camForward = cam.transform.forward;
            float dotAngle = Mathf.Abs(Vector3.Dot(hitNormal, camForward));
            if (dotAngle < 0.95f) // only when surface is angled relative to camera
            {
                Handles.color = new Color(1f, 1f, 1f, 0.25f);
                Handles.DrawWireDisc(hitWorldPos, camForward, radius);
            }

            // Outer reach ring, when the stroke reaches past the brush radius.
            if (reachRadius > radius * 1.001f)
            {
                Handles.color = BrushReachColor;
                Handles.DrawWireDisc(hitWorldPos, hitNormal, reachRadius);
            }

            // Inner strength circle (orange, proportional to strength)
            if (strength < 0.99f)
            {
                Handles.color = BrushInnerColor;
                float innerRadius = radius * strength;
                Handles.DrawWireDisc(hitWorldPos, hitNormal, innerRadius);
            }

            // Center dot
            float dotSize = HandleUtility.GetHandleSize(hitWorldPos) * 0.02f;
            Handles.color = BrushOuterColor;
            Handles.DrawSolidDisc(hitWorldPos, hitNormal, dotSize);

            // The mirror rings: where the stroke's mirrored part lands. The carry gives the
            // vertex under the cursor's weight to the vertices it drives across each live plane,
            // so a ring sits where the first of them is DRAWN — not at the bind-space mirror of
            // the hit put through a frame, which on a merged mesh can be another mesh's toes.
            // Only for an axis the stroke actually mirrors (Side Lock X turns X off), and none
            // when the hit vertex drives nobody. A posed partner's surface normal is not known
            // here, so the ring faces the camera.
            MirrorRingCentres(session, hitWelded, _ringOn, _ringCentre);
            for (int axis = 0; axis < 3; axis++)
                if (_ringOn[axis]) DrawMirrorRing(_ringCentre[axis], camForward, radius, reachRadius);
        }

        static readonly bool[] _ringOn = new bool[3];
        static readonly Vector3[] _ringCentre = new Vector3[3];

        /// <summary>
        /// Where the mirror rings of a hit at welded vertex <paramref name="hitWelded"/> sit: for each
        /// axis, whether one is drawn (<paramref name="on"/>) and its centre, the drawn position of the
        /// first vertex the hit drives across that plane. Internal for the speed pass's identity test
        /// (Tests/Editor/MeshEditor/SpeedPathIdentityHotPathTests.cs), since Draw needs a Scene view.
        ///
        /// THE PICTURE (SpeedPaths.RingsFrameTheirOwnVertices; Docs/34, S3 fix 7). The old path read
        /// the whole picture before testing an axis, and with one mesh and P off that frames every
        /// vertex on every repaint with a hit, symmetry on or off. The new path asks the picture for
        /// the partner only (Picture.DisplayWeldedAt): the same value the whole array would hold
        /// there. Everything else, the guards and the map reads included, runs in the same order.
        /// </summary>
        internal static void MirrorRingCentres(MeshEditorSession session, int hitWelded, bool[] on, Vector3[] centres)
        {
            for (int axis = 0; axis < 3; axis++) on[axis] = false;
            if (hitWelded < 0) return;
            bool own = Core.SpeedPaths.RingsFrameTheirOwnVertices;
            Core.Picture picture = session.Picture;
            Vector3[] drawn = own ? null : picture.DisplayWelded;
            int drawnCount = own ? picture.DisplayWeldedCount : drawn != null ? drawn.Length : -1;
            if (drawnCount < 0 || hitWelded >= drawnCount) return;
            for (int axis = 0; axis < 3; axis++)
            {
                if (!session.IsMirrorAxisActive(axis)) continue;
                Core.CarryMap carry = session.CarryMapFor(axis);
                if (carry == null || hitWelded + 1 >= carry.Offsets.Length) continue;
                int start = carry.Offsets[hitWelded], end = carry.Offsets[hitWelded + 1];
                int partner = -1;
                bool reflectHit = false;
                if (start < end) partner = carry.Receivers[start];
                else
                {
                    // Mirror Match Spatial (Docs/34): an unpaired hit drives nobody by the pairs, but
                    // the vertices whose mirror images it anchors lie where the mirrored part lands.
                    // With exact twins only (2026-11-29) many hits anchor nobody, or only themselves (a
                    // part with nothing across the plane): then the ring sits at the hit's own mirror
                    // image, placed through its own frame (exact at rest), as the stroke measures it.
                    Core.MirrorImages images = session.MirrorImagesFor(axis);
                    if (images == null) continue;
                    images.ReceiversOf(hitWelded, _anchored);
                    foreach (int r in _anchored) if (r != hitWelded) { partner = r; break; }
                    reflectHit = partner < 0;
                }
                if (reflectHit)
                {
                    if (!OwnMirrorImage(session, hitWelded, axis, own ? picture.DisplayWeldedAt(hitWelded) : drawn[hitWelded], out Vector3 image)) continue;
                    on[axis] = true;
                    centres[axis] = image;
                    continue;
                }
                if (partner == hitWelded || (uint)partner >= (uint)drawnCount) continue;   // on the plane
                on[axis] = true;
                centres[axis] = own ? picture.DisplayWeldedAt(partner) : drawn[partner];
            }
        }

        /// <summary>
        /// Welded vertex <paramref name="w"/>'s mirror image across <paramref name="axis"/>'s plane, drawn through its own
        /// frame from where it is drawn (<paramref name="at"/>): its bind position reflected, offset from it. False on
        /// the plane. For the rings, where a vertex has no twin and anchors nobody.
        /// </summary>
        internal static bool OwnMirrorImage(MeshEditorSession session, int w, int axis, Vector3 at, out Vector3 image)
        {
            image = at;
            Core.EditableMeshData data = session.EditData;
            if (data == null || (uint)w >= (uint)data.WeldedPositions.Length) return false;
            Vector3 bind = data.WeldedPositions[w];
            if (bind[axis] == 0f) return false;
            Vector3 reflected = bind;
            reflected[axis] = -reflected[axis];
            bool reported = false;
            Matrix4x4 frame = session.UsableEditToWorldOfSplit(data.Weld.WeldedToOriginal[w][0], ref reported, "Mirror ring");
            image = at + frame.MultiplyVector(reflected - bind);
            return true;
        }

        static readonly System.Collections.Generic.List<int> _anchored = new System.Collections.Generic.List<int>();
        static readonly Color MirrorRingColor = new Color(0.4f, 0.75f, 1f, 0.6f);
        static readonly Color MirrorReachColor = new Color(0.4f, 0.75f, 1f, 0.3f);

        static void DrawMirrorRing(Vector3 centre, Vector3 normal, float radius, float reachRadius)
        {
            Handles.color = MirrorRingColor;
            Handles.DrawWireDisc(centre, normal, radius);
            Handles.DrawWireDisc(centre, normal, radius * 0.998f);
            if (reachRadius > radius * 1.001f)
            {
                Handles.color = MirrorReachColor;
                Handles.DrawWireDisc(centre, normal, reachRadius);
            }
        }

        /// <summary>
        /// Draw the interactive adjustment overlay when user is pressing F (radius) or Shift+F (strength).
        /// </summary>
        public static void DrawAdjustOverlay(MeshEditorSession session, SceneView sceneView)
        {
            var brush = session.SculptBrush;
            if (!brush.IsAdjusting) return;

            Handles.BeginGUI();

            Vector2 center = brush.AdjustCenter;
            string label;
            Color ringColor;

            if (brush.IsAdjustingRadius)
            {
                // Draw a circle that shows the current radius mapped to screen pixels
                float screenRadius = brush.Radius * 200f; // approximate mapping
                ringColor = AdjustRadiusColor;
                label = $"Radius: {brush.Radius:F3}";

                // Draw circle
                Handles.color = ringColor;
                int segments = 64;
                Vector3 prev = new Vector3(center.x + screenRadius, center.y, 0);
                for (int i = 1; i <= segments; i++)
                {
                    float angle = (float)i / segments * Mathf.PI * 2f;
                    Vector3 next = new Vector3(
                        center.x + Mathf.Cos(angle) * screenRadius,
                        center.y + Mathf.Sin(angle) * screenRadius, 0);
                    Handles.DrawLine(prev, next);
                    prev = next;
                }
            }
            else if (brush.IsAdjustingTargetWeight)
            {
                // Target weight indicator: a horizontal bar (cyan)
                ringColor = new Color(0.2f, 0.8f, 0.9f, 0.9f);
                label = $"Target: {brush.TargetWeight:F2}";

                float barWidth = 200f;
                float barHeight = 8f;
                Rect bgRect = new Rect(center.x - barWidth / 2, center.y + 20, barWidth, barHeight);
                EditorGUI.DrawRect(bgRect, new Color(0, 0, 0, 0.5f));
                Rect fillRect = new Rect(bgRect.x, bgRect.y, barWidth * brush.TargetWeight, barHeight);
                EditorGUI.DrawRect(fillRect, ringColor);
            }
            else
            {
                // Strength indicator: a horizontal bar
                ringColor = AdjustStrengthColor;
                label = $"Strength: {brush.Strength:F2}";

                float barWidth = 200f;
                float barHeight = 8f;
                Rect bgRect = new Rect(center.x - barWidth / 2, center.y + 20, barWidth, barHeight);
                EditorGUI.DrawRect(bgRect, new Color(0, 0, 0, 0.5f));
                Rect fillRect = new Rect(bgRect.x, bgRect.y, barWidth * brush.Strength, barHeight);
                EditorGUI.DrawRect(fillRect, ringColor);
            }

            // Label
            GUIStyle style = new GUIStyle(EditorStyles.boldLabel);
            style.normal.textColor = ringColor;
            style.alignment = TextAnchor.MiddleCenter;
            Rect labelRect = new Rect(center.x - 100, center.y - 30, 200, 20);
            GUI.Label(labelRect, label, style);

            Handles.EndGUI();
        }
    }
}
