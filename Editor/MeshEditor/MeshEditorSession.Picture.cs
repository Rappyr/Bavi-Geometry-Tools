using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    public partial class MeshEditorSession
    {
        // ── The picture (Core/Picture.cs, Docs/21-two-spaces.md) ──
        //
        // What the user looks at, kept current by ONE method. The Scene view's repaint used to
        // refresh the display buffers inline and every press read whatever the last repaint had
        // left; between an edit and the next repaint that was a cleared buffer (single mesh), a
        // throttled one (posed meshes) or the wrong one entirely (a P press in multi-mesh,
        // finding 35). RefreshPicture is now the only writer and EnsurePictureCurrent is how a
        // press makes it current before it raycasts.

        readonly Picture _picture = new Picture();
        int _compositeGeneration;
        bool? _pictureSkinnedDisplay;
        bool _pictureInMeshViewReported;
        RendererReads _activeReads;   // one mesh: the pass's bones and bind poses (S3, CachedRendererArrays)

        /// <summary>The picture, as last refreshed. See <see cref="EnsurePictureCurrent"/>.</summary>
        internal Picture Picture => _picture;

        /// <summary>
        /// Refresh what the overlay draws: the edit frame, then the multi-mesh assembly or the
        /// single mesh's skinned display or preview composite, then publish the picture. The Scene
        /// view calls it on every repaint (<paramref name="force"/> false: the providers'
        /// throttles apply during a drag) and <see cref="EnsurePictureCurrent"/> calls it with force.
        /// </summary>
        /// <returns>True when the picture changed (its version moved).</returns>
        /// <param name="view">The Scene view refreshing (its instance id), so two views cannot settle each other's rest; 0 elsewhere.</param>
        internal bool RefreshPicture(bool force, bool dragging, int view = 0)
        {
            if (EditData == null || EditSet == null || ActiveRenderer == null || ActiveMesh == null) return false;
            if (InOwnerContext)
            {
                // The picture is the whole session's. A repaint can arrive while a mesh view is
                // open (a dialog opened from one); it then keeps the last picture rather than
                // refreshing one mesh's buffers as if they were the session's.
                if (!_pictureInMeshViewReported)
                {
                    _pictureInMeshViewReported = true;
                    Debug.Log("[Mesh Editor] The picture was asked for inside a mesh view; it keeps the last one until the view closes.");
                }
                return false;
            }

            bool multi = EditSet.Owners.Count > 1;
            // S3 (CachedRendererArrays): one mesh reads its renderer's bones and bind poses once
            // for the frame below and the provider's hash and matrices (Core/RendererReads.cs).
            RendererReads reads = !multi && SpeedPaths.CachedRendererArrays && ActiveRenderer is SkinnedMeshRenderer
                ? (_activeReads ??= new RendererReads()) : null;
            reads?.Read((SkinnedMeshRenderer)ActiveRenderer, ActiveMesh);
            EditData.UpdateTransform(multi ? ComputeMeshToWorldMatrix() : ComputeMeshToWorldMatrix(ActiveRenderer, ActiveMesh, reads));
            int versionBefore = _picture.Version;

            if (multi)
                EditSet.UpdateDisplay(UseSkinnedDisplay, dragging, scatterFirst: true, force: force);
            else
            {
                // Finding 35's single-mesh half: with a preview live, P decides whether the
                // composite is drawn posed (the provider skins it) or through the frame; nothing
                // else rebuilds it when P is pressed.
                if (_pictureSkinnedDisplay.HasValue && _pictureSkinnedDisplay.Value != UseSkinnedDisplay
                    && (_mixerCompositeShapes.Count > 0 || IsMaskPreviewActive))
                    RebuildDisplayComposite();
                if (UseSkinnedDisplay && SkinnedDisplay != null && ActiveRenderer is SkinnedMeshRenderer smr)
                    SkinnedDisplay.Update(smr, EditData, dragging, force, skinChangedOnly: SpeedPaths.KeepPosedDisplay, reads: reads);
                else if (SkinnedDisplay != null && SkinnedDisplay.HasData)
                    SkinnedDisplay.Clear(EditData);
            }
            reads?.Release();
            _pictureSkinnedDisplay = UseSkinnedDisplay;

            PublishPicture(dragging, force, view);
            bool changed = _picture.Version != versionBefore;
            // A one-shot rest change (P, a pose set once, a commit, a preview) settles only on a
            // later refresh, and nothing else asks for one: ask, so what is keyed on the settled
            // picture (the proportional field and its tint) catches up without the user moving.
            if (!dragging && _picture.RestPending) RequestSettleRepaint();
            // Whatever moved the picture — this refresh, an apply's composite, a preview turned
            // off — the dots follow it.
            if (changed && GPURenderer != null)
                GPURenderer.MarkPositionsDirty();
            return changed;
        }

        /// <summary>
        /// Make the picture current NOW — past the display throttles and the click cooldown — and
        /// return it. A press that reads the picture calls this before it raycasts, and the
        /// keyboard G/R/S does before it resolves its pivot, so a stroke never starts from a
        /// picture an edit or a P press left behind. Cheap when nothing changed: each provider's
        /// own change detection. Inside a mesh view it returns the last picture.
        /// </summary>
        internal Picture EnsurePictureCurrent()
        {
            RefreshPicture(force: true, dragging: false);
            return _picture;
        }

        bool _settleRepaintQueued;

        /// <summary>A repaint has been asked for so a pending rest change can settle (see RefreshPicture).</summary>
        internal bool SettleRepaintQueued => _settleRepaintQueued;

        /// <summary>
        /// One repaint of every Scene view on the next editor tick; requests in one tick merge.
        /// Not "once per pending change": an animated pose keeps the rest pending frame after
        /// frame, and the frame where it stops must still get its settling repaint.
        /// </summary>
        void RequestSettleRepaint()
        {
            if (_settleRepaintQueued) return;
            _settleRepaintQueued = true;
            EditorApplication.delayCall += () => { _settleRepaintQueued = false; SceneView.RepaintAll(); };
        }

        void PublishPicture(bool dragging, bool force, int view)
        {
            bool multi = EditSet.Owners.Count > 1;
            bool fromDisplay = UseDisplayPositions && EditData.HasDisplayPositions && EditData.DisplayWeldedPositions != null;
            var sources = new Picture.Sources
            {
                SkinnedDisplay = UseSkinnedDisplay,
                FromDisplay = fromDisplay,
                Assembly = multi ? EditSet.DisplayGeneration : 0,
                SkinRefresh = !multi && fromDisplay && SkinnedDisplay != null && SkinnedDisplay.HasData ? SkinnedDisplay.RefreshCount : 0,
                Composite = _compositeGeneration,
                MeshVersion = fromDisplay ? 0 : EditData.MeshVersion,
                Frame = EditData.LocalToWorld,
            };
            var rest = new Picture.Rest
            {
                SkinnedDisplay = UseSkinnedDisplay,
                Pose = multi ? EditSet.PoseSignature : (SkinnedDisplay != null ? SkinnedDisplay.LastBoneHash : 0),
                Frames = multi ? EditSet.FrameSignature : EditData.LocalToWorld.GetHashCode(),
                Previews = multi ? EditSet.CompositeGeneration : (_mixerCompositeShapes.Count > 0 || IsMaskPreviewActive ? _compositeGeneration : 0),
                Committed = EditData.CommittedVersion,
            };
            bool deferred = UseSkinnedDisplay && (multi ? EditSet.DisplayDeferred : SkinnedDisplay != null && SkinnedDisplay.RefreshDeferred);
            _picture.Publish(fromDisplay ? EditData.DisplayWeldedPositions : null,
                fromDisplay ? null : EditData.EffectiveWeldedPositions,
                sources, rest, dragging, force, deferred, view);
        }

        /// <summary>
        /// THE raycast: what the cursor is over, in the picture the user sees. One rule for every
        /// press, the hover ring, the pick, the fills and the weight brushes (finding 37 was two
        /// rules: the sculpt brushes asked <see cref="SkinnedDisplayActive"/>, everything else
        /// <see cref="UseDisplayPositions"/>, and in a multi-mesh session with P off they hit
        /// different surfaces once the avatar had moved). Inside a mesh view it is that mesh's
        /// own picture.
        /// </summary>
        internal BVHHit RaycastPicture(Ray worldRay) => MeshRaycast.RaycastWorld(EditData, worldRay, UseDisplayPositions);

        /// <summary>The same, from the mouse.</summary>
        internal BVHHit RaycastPicture(Vector2 guiMousePosition)
            => RaycastPicture(HandleUtility.GUIPointToWorldRay(guiMousePosition));
    }
}
