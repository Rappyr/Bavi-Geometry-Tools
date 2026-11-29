using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// Which meshes a scene edit reaches: the per-mesh edit box, the material limit on weight
    /// writes, and the shared weight-brush hit. The tool's family decides only which view opens.
    /// </summary>
    public partial class MeshEditorSession
    {
        // ── Tool family ──

        /// <summary>The family a tool edits, or null for a tool that only selects.</summary>
        public static EditFamily? ToolFamily(EditorTool tool)
        {
            switch (tool)
            {
                case EditorTool.BoxSelect:
                case EditorTool.CircleSelect:
                    return null;
                case EditorTool.WeightPaintDraw:
                case EditorTool.WeightPaintSmooth:
                case EditorTool.WeightPaintAverage:
                case EditorTool.WeightPaintSmoothAll:
                case EditorTool.WeightPaintRestore:
                case EditorTool.WeightGradientFill:
                case EditorTool.WeightLineFill:
                case EditorTool.WeightFloodFill:
                    return EditFamily.Weights;
                default:
                    return EditFamily.Geometry;
            }
        }

        // ── Weight write guard ──
        //
        // The weight brushes and fills do not read the mesh's box or the material limit.
        // Whatever they write on a vertex the mesh does not allow is put back once they ran.
        // Masks take no part here: with one mesh or several, the tool mask limits geometry
        // tools and the operations mask limits bulk weight operations, not brushes.

        /// <summary>True when some vertex of the mesh may not take weight writes.</summary>
        internal static bool WeightWritesRestricted(MeshEditOwner owner) =>
            owner.MaterialScope.Count > 0 || !owner.Editable || !owner.Visible || owner.HasHidden;

        /// <summary>Copy every group's weights into <paramref name="before"/>, reusing its arrays.</summary>
        static Dictionary<VertexGroup, float[]> CaptureWeights(MeshEditOwner owner, Dictionary<VertexGroup, float[]> before)
        {
            before ??= new Dictionary<VertexGroup, float[]>();
            bool sameGroups = before.Count == owner.Groups.Groups.Count;
            if (sameGroups)
                foreach (var group in owner.Groups.Groups)
                    if (!before.ContainsKey(group)) { sameGroups = false; break; }
            if (!sameGroups) before.Clear();
            foreach (var group in owner.Groups.Groups)
            {
                if (!before.TryGetValue(group, out var copy) || copy.Length != group.Weights.Length)
                    before[group] = copy = new float[group.Weights.Length];
                Array.Copy(group.Weights, copy, copy.Length);
            }
            return before;
        }

        /// <summary>Put back every write the mesh does not allow. Returns whether any was put back.</summary>
        bool RestoreDisallowedWeights(MeshEditOwner owner, Dictionary<VertexGroup, float[]> before)
        {
            bool restored = false;
            foreach (var pair in before)
            {
                var weights = pair.Key.Weights;
                var prior = pair.Value;
                if (weights.Length != prior.Length) continue;
                for (int w = 0; w < weights.Length; w++)
                {
                    if (weights[w] == prior[w] || EditSet.WeightWriteAllowed(owner.Id, w)) continue;
                    weights[w] = prior[w];
                    restored = true;
                }
            }
            return restored;
        }

        Dictionary<VertexGroup, float[]> _singleMeshWeightsBefore;
        bool _deferSkinCommit;

        /// <summary>
        /// The single-mesh counterpart of the owner view's guard, for one Scene event of a
        /// weight tool. The skin rebuild a finished stroke asks for waits until the guard has
        /// put disallowed writes back, so the skin never carries them.
        /// </summary>
        internal IDisposable GuardSingleMeshWeights(bool mayChange)
        {
            if (EditSet.Owners.Count != 1 || !mayChange || InOwnerContext) return NoScope;
            var owner = EditSet.Owners[0];
            if (!WeightWritesRestricted(owner)) return NoScope;
            _singleMeshWeightsBefore = CaptureWeights(owner, _singleMeshWeightsBefore);
            _deferSkinCommit = true;
            return new ScopeEnd(() =>
            {
                _deferSkinCommit = false;
                if (RestoreDisallowedWeights(owner, _singleMeshWeightsBefore))
                {
                    InvalidateToolMaskCache();
                    MarkOverlayDirty();
                }
                if (owner.SkinSyncPending) EditData.MarkBVHDirty();
                FlushOwnerSkinSync();
            });
        }

        static readonly IDisposable NoScope = new ScopeEnd(null);

        // ── Shared weight-brush hit ──
        //
        // With several meshes the dispatcher raycasts the combined surface once and every
        // mesh's brush paints around that one point, converted into its own space. The
        // conversion is the edit space the sculpt brushes already work in.

        bool _sharedBrushHitSet;
        BVHHit _sharedBrushHitEdit;

        internal void SetSharedBrushHit(BVHHit hitEdit)
        {
            _sharedBrushHitEdit = hitEdit;
            _sharedBrushHitSet = true;
        }

        internal void ClearSharedBrushHit() => _sharedBrushHitSet = false;

        // ── Shared fill press (2026-11-29) ──
        //
        // Gradient and Line Fill decide which side they paint from where the press lands: the other side takes the
        // mirror. With several meshes each mesh runs the fill in its own view, where the press ray hits only that mesh,
        // so a mesh lying wholly on the other side (the right leg strap, when the left is painted) found no press point
        // of its own, took its own side as the painted one, and wrote the fill as drawn instead of the mirror wherever
        // the drawn fill also covered it (the owner's LawlessLocker leg straps). The dispatcher now raycasts the combined
        // surface at a fill press, and every mesh's fill takes that one point, in its own space.

        bool _fillPressSet;
        BVHHit _fillPressEdit;

        internal void SetFillPress(BVHHit hitEdit)
        {
            _fillPressEdit = hitEdit;
            _fillPressSet = true;
        }

        internal void ClearFillPress() => _fillPressSet = false;

        /// <summary>
        /// Inside a mesh's view during a fill press with several meshes: where the press landed on the combined surface,
        /// in this mesh's own space. False with one mesh, outside a press, or when the press hit no mesh.
        /// </summary>
        internal bool TryFillPressLocal(out Vector3 local)
        {
            local = default;
            if (!_fillPressSet || !InOwnerContext || !_fillPressEdit.Valid) return false;
            local = EditSet.Owners[FocusedOwnerId].EditToLocal.MultiplyPoint3x4(_fillPressEdit.ClosestPoint);
            return true;
        }

        /// <summary>
        /// The weight brush's hit for this event, in the space of the current <see cref="EditData"/>.
        /// Inside a mesh view with a shared hit, that hit converted to the mesh; otherwise a
        /// raycast of the current buffer.
        /// </summary>
        internal BVHHit RaycastWeightBrush(Vector2 guiMousePosition, SceneView sceneView)
            => TrySharedWeightBrushHit(out BVHHit shared)
                ? shared
                : RaycastPicture(guiMousePosition);

        /// <summary>The same, from a world ray: what a click runs after the camera has turned it into one.</summary>
        internal BVHHit RaycastWeightBrush(Ray worldRay)
            => TrySharedWeightBrushHit(out BVHHit shared)
                ? shared
                : RaycastPicture(worldRay);

        bool TrySharedWeightBrushHit(out BVHHit hit)
        {
            hit = default;
            if (!_sharedBrushHitSet || !InOwnerContext) return false;
            if (!_sharedBrushHitEdit.Valid) return true;
            hit = _sharedBrushHitEdit;
            hit.ClosestPoint = EditSet.Owners[FocusedOwnerId].EditToLocal.MultiplyPoint3x4(hit.ClosestPoint);
            // Triangle and vertex indices belong to the combined surface, not to this mesh.
            hit.TriangleIndex = -1;
            hit.NearestVertexOriginal = -1;
            return true;
        }

        public const string PaintUnderCursorOnlyPref = "BMeshEditor_PaintUnderCursorOnly";
        static bool? _paintUnderCursorOnly;

        /// <summary>
        /// Weight brushes and flood fill act only on the mesh under the cursor, instead of every
        /// mesh the brush reaches. Off by default ("Paint across meshes" on). Setting it changes
        /// this editor only: EditorPrefs is shared by every Unity project on the machine, and tests
        /// set it by the dozen, which turned the owner's own switch off (2026-11-23). The window's
        /// switch stores the user's choice through <see cref="ChoosePaintUnderCursorOnly"/>.
        /// </summary>
        public static bool PaintUnderCursorOnly
        {
            get => _paintUnderCursorOnly ??= EditorPrefs.GetBool(PaintUnderCursorOnlyPref, false);
            set => _paintUnderCursorOnly = value;
        }

        /// <summary>The user's choice on the window's switch: used now and remembered.</summary>
        public static void ChoosePaintUnderCursorOnly(bool value)
        {
            _paintUnderCursorOnly = value;
            EditorPrefs.SetBool(PaintUnderCursorOnlyPref, value);
        }
    }
}
