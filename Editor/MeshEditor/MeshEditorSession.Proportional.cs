using System;
using BaviGeometry.MeshEditor.Core;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    public partial class MeshEditorSession
    {
        // ── The proportional field (Core/ProportionalField.cs, Docs/21-two-spaces.md stage 4) ──
        //
        // Measured in the picture, so the radius ring shows what moves. The repaint keeps it
        // current while nothing is being dragged; a press reads it as it stands at the press.
        // Never measured during the user's own drag: the drag's cache (DragCache) governs then.
        // Never measured inside a mesh view either: the field is indexed by the whole session's
        // vertices, and a mesh view's are its own (the picture keeps the last one there too).

        int _proportionalAppliedKey;
        bool _proportionalWasOn;

        // ── The falloff and Connected Only: one setting each for proportional editing and the brushes ──
        //
        // Every control sets them here (the toolbar's falloff picker, the Shift+right-click menu, Shift+O,
        // Ctrl+O), so the two copies never disagree. Until 2.0.36 Ctrl+O changed only proportional
        // editing's Connected Only (page 19, finding 3).

        /// <summary>
        /// Set the falloff curve for proportional editing and every brush. No MarkDirty: the field keys
        /// on the falloff and re-weighs the distances it has at the next repaint; a mark would force a
        /// full measure for a change that needs none (page 21's review, findings 13 and 20).
        /// </summary>
        internal void SetFalloff(FalloffType type)
        {
            Proportional.Falloff = type;
            SculptBrush.Falloff = type;
            UnityEditor.SceneView.RepaintAll();
        }

        /// <summary>The next curve in the picker's order (Shift+O).</summary>
        internal void CycleFalloff()
        {
            var values = (FalloffType[])Enum.GetValues(typeof(FalloffType));
            int index = Array.IndexOf(values, Proportional.Falloff);
            SetFalloff(values[(Math.Max(index, 0) + 1) % values.Length]);
        }

        /// <summary>Connected Only, for proportional editing and every brush: reach only what is linked to the selection or the stroke.</summary>
        internal void SetConnectedOnly(bool on)
        {
            Proportional.ConnectedOnly = on;
            SculptBrush.ConnectedOnly = on;
            Proportional.MarkDirty();
            UnityEditor.SceneView.RepaintAll();
        }

        /// <summary>
        /// Soft Ends, for proportional editing and the geometry brushes (2.0.89, Falloff.Soft): every
        /// curve starts flat at the centre and ends flat at the rim. No MarkDirty: like the falloff,
        /// the field re-weighs the distances it has.
        /// </summary>
        /// <summary>
        /// Soft Ends for a new session: on, for the user. The test run turns it off
        /// (Tests/Fixtures/TestRunSetup), so tests that write out an exact curve as their reference
        /// keep it; the falloff tests set it for themselves, and SoftEndsDefaultTests pins this.
        /// </summary>
        internal static bool SoftEndsForNewSessions = true;

        internal void SetSoftEnds(bool on)
        {
            Proportional.SoftEnds = on;
            SculptBrush.SoftEnds = on;
            UnityEditor.SceneView.RepaintAll();
        }

        /// <summary>
        /// The repaint's call, after RefreshPicture: bring the field up to date with the picture
        /// as it stands, unless a drag is running or a mesh view is open. Moves
        /// <see cref="ProportionalEdit.Version"/> when the field moved, when proportional editing
        /// was switched on or off, or when anything else that decides what a drag would apply
        /// did (the mask, Side Lock X, the mirror planes, the mode), so the tint follows.
        /// </summary>
        internal void UpdateProportionalField()
        {
            bool on = Proportional.Enabled;
            if (on != _proportionalWasOn)
            {
                // On or off, the tint follows: the renderers rebuild on a version change, and the
                // field's own keys bring it up to date for whatever changed while it was off.
                _proportionalWasOn = on;
                Proportional.BumpVersion();
            }
            if (ToolDragActive || !on || EditData == null || InOwnerContext) return;
            Vector3[] drawn = _picture.DisplayWelded;
            if (drawn == null || drawn.Length != EditData.Weld.WeldedCount) return;
            bool changed = Proportional.UpdateField(ProportionalInputs(drawn, _picture.Version, _picture.RestVersion));
            int applied = AppliedKey();
            if (applied != _proportionalAppliedKey)
            {
                _proportionalAppliedKey = applied;
                if (!changed) Proportional.BumpVersion();   // the field's own change moved it already
            }
        }

        /// <summary>
        /// The field a transform press reads, or null with proportional editing off. The press
        /// made the picture current (a keyboard G/R/S does at its start); a gizmo press makes it
        /// current here when a rest change is pending or the picture is behind the last committed
        /// edit — usually the field is then a cache hit, the repaint having measured it already.
        /// <paramref name="pressPicture"/> is a modal transform's copy of the picture at its
        /// start, for a rebuild in the middle of it (Ctrl+Scroll), when the live picture shows the
        /// drag; it is keyed by the picture it copied, so that rebuild re-weighs rather than measures.
        /// </summary>
        internal ProportionalField ProportionalFieldAtPress(PictureSnapshot pressPicture = null)
        {
            if (!Proportional.Enabled) return null;
            if (InOwnerContext)
                throw new InvalidOperationException("[Mesh Editor] A transform runs on the whole session, not inside a mesh view: its cache reads the session's frames.");
            if (pressPicture != null && pressPicture.Count == EditData.Weld.WeldedCount)
            {
                Proportional.UpdateField(ProportionalInputs(pressPicture.DisplayWelded, pressPicture.SourceVersion, pressPicture.SourceRestVersion));
                return Proportional.Field;
            }
            if (_picture.RestPending || _picture.DisplayWelded == null || _picture.PublishedCommitted != EditData.CommittedVersion)
                EnsurePictureCurrent();
            Proportional.UpdateField(ProportionalInputs(PictureAtPress(), _picture.Version, _picture.RestVersion));
            return Proportional.Field;
        }

        // The proportional field's mirror images (MirrorMatch.Spatial, Docs/34): placed in the picture
        // the field measures in, again only when the links or the bind positions moved, or when the
        // field itself would measure again for a new picture — its rest settled on another picture
        // (ProportionalField.Ensure's rule). An animated pose therefore places them once it settles,
        // not on every frame, as the field measures.
        readonly ImagePlacement[] _fieldImages = { new ImagePlacement(), new ImagePlacement(), new ImagePlacement() };
        readonly MirrorImages[] _fieldImageLinks = new MirrorImages[3];
        int _fieldImagesPictureVersion = int.MinValue;
        int _fieldImagesRestVersion = int.MinValue;
        int _fieldImagesBindVersion = int.MinValue;
        int _fieldImagesVersion;

        ImagePlacement FieldImages(int axis, Vector3[] picture, int pictureVersion, int restVersion)
        {
            MirrorImages links = IsMirrorAxisActive(axis) ? MirrorImagesFor(axis) : null;
            bool moved = !ReferenceEquals(links, _fieldImageLinks[axis])
                || (restVersion != _fieldImagesRestVersion && pictureVersion != _fieldImagesPictureVersion)
                || EditData.CommittedVersion != _fieldImagesBindVersion;
            if (moved)
            {
                _fieldImageLinks[axis] = links;
                PlaceMirrorImages(links, EditData.WeldedPositions, picture, _fieldImages[axis]);
                _fieldImagesVersion++;
            }
            return links != null ? _fieldImages[axis] : null;
        }

        ProportionalField.Inputs ProportionalInputs(Vector3[] picture, int pictureVersion, int restVersion)
        {
            ImagePlacement imagesX = FieldImages(0, picture, pictureVersion, restVersion);
            ImagePlacement imagesY = FieldImages(1, picture, pictureVersion, restVersion);
            ImagePlacement imagesZ = FieldImages(2, picture, pictureVersion, restVersion);
            if (restVersion != _fieldImagesRestVersion && pictureVersion != _fieldImagesPictureVersion)
            {
                _fieldImagesPictureVersion = pictureVersion;
                _fieldImagesRestVersion = restVersion;
            }
            else if (pictureVersion == _fieldImagesPictureVersion) _fieldImagesRestVersion = restVersion;
            _fieldImagesBindVersion = EditData.CommittedVersion;
            return new ProportionalField.Inputs
            {
                Picture = picture,
                Count = EditData.Weld.WeldedCount,
                PictureVersion = pictureVersion,
                RestVersion = restVersion,
                Piece = Proportional.ConnectedOnly ? EditData.WeldedPiece : null,   // made only when it is needed (2.0.89)
                Selection = Selection.Selected,
                SelectionCounter = Selection.ChangeCounter,
                CarryX = IsMirrorAxisActive(0) ? CarryMapFor(0) : null,
                CarryY = IsMirrorAxisActive(1) ? CarryMapFor(1) : null,
                CarryZ = IsMirrorAxisActive(2) ? CarryMapFor(2) : null,
                // Connected Only: which piece each mirror may move (Core/MirrorPieces.cs, 2026-11-28).
                PiecesX = Proportional.ConnectedOnly && IsMirrorAxisActive(0) ? MirrorPiecesFor(0) : null,
                PiecesY = Proportional.ConnectedOnly && IsMirrorAxisActive(1) ? MirrorPiecesFor(1) : null,
                PiecesZ = Proportional.ConnectedOnly && IsMirrorAxisActive(2) ? MirrorPiecesFor(2) : null,
                Bind = EditData.WeldedPositions,
                BindVersion = EditData.CommittedVersion,
                ImagesX = imagesX,
                ImagesY = imagesY,
                ImagesZ = imagesZ,
                ImagesVersion = _fieldImagesVersion,
            };
        }

        /// <summary>Everything besides the field that decides what a transform would apply now.</summary>
        int AppliedKey()
        {
            GetToolMaskWeights();   // brings the mask signature up to date
            unchecked
            {
                int key = 17;
                key = key * 31 + ToolMaskSignature;
                key = key * 31 + (SideLockX ? 1 : 0);
                key = key * 31 + (IsMirrorAxisActive(0) ? 1 : 0) + (IsMirrorAxisActive(1) ? 2 : 0) + (IsMirrorAxisActive(2) ? 4 : 0);
                key = key * 31 + (int)ProportionalSymmetryMode;
                key = key * 31 + (int)MirrorMatch;
                key = key * 31 + MirrorReach.GetHashCode();
                return key;
            }
        }
    }
}
