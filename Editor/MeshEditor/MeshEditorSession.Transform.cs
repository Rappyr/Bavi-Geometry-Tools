using BaviGeometry.MeshEditor.Core;
using BaviGeometry.MeshEditor.TransformTools;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    public partial class MeshEditorSession
    {
        // ── TRANSFORMS BY VALUE (Docs/31) ──
        //
        // | Piece | What |
        // |---|---|
        // | RunTransform | One move, rotate or scale by value on the selection, through the drag path, one undo step (T1) |
        // | NoteTransform | A modal G/R/S or a gizmo drag says what it did, so the Adjust panel can show it (T3) |
        // | LastTransform, RerunLastTransform | Blender's Adjust Last Operation: while the transform's step is the newest action, its values can change; it runs again in place of its own step |

        readonly DragCache _transformCache = new DragCache();
        TransformCommand _lastTransform;
        long _lastTransformSerial = long.MinValue;

        /// <summary>The transform the Adjust panel shows, or null once anything else happened after it.</summary>
        internal TransformCommand LastTransform =>
            _lastTransform != null && _lastTransformSerial == LatestUndoSerial
            && _lastTransformSerial == MeshEditorHistoryCoordinator.LatestSerial ? _lastTransform : null;

        /// <summary>
        /// Move, rotate or scale the selection by <paramref name="command"/>'s value, with its
        /// orientation, pivot and proportional settings (the session's own are left as they were).
        /// One undo step. Returns the status line.
        /// </summary>
        internal string RunTransform(TransformCommand command)
        {
            if (command == null) return null;
            if (Selection == null || !Selection.HasSelection) return $"{command.Title}: nothing is selected";
            if (ToolDragActive) return $"{command.Title} waits: a move, rotate, scale or stroke is running; finish it first";
            if (InOwnerContext) return $"{command.Title} waits: a mesh view is open";

            // The command's settings for the run; the session's come back after it.
            TransformOrientation orientation = Orientation;
            PivotMode pivotMode = Pivot;
            ProportionalEdit p = Proportional;
            bool enabled = p.Enabled, connected = p.ConnectedOnly, soft = p.SoftEnds;
            FalloffType falloff = p.Falloff;
            float radius = p.Radius;
            bool proportionalChanged = enabled != command.Proportional || falloff != command.Falloff
                || radius != command.Radius || connected != command.ConnectedOnly || soft != command.SoftEnds;
            try
            {
                Orientation = command.Orientation;
                Pivot = command.Pivot;
                p.Enabled = command.Proportional;
                p.Falloff = command.Falloff;
                p.Radius = command.Radius;
                p.ConnectedOnly = command.ConnectedOnly;
                p.SoftEnds = command.SoftEnds;
                if (proportionalChanged) p.MarkDirty();

                EnsurePictureCurrent();
                Vector3 pivot = PivotResolver.Resolve(this);
                Quaternion frame = PivotResolver.ResolveHandleRotation(this);
                SlideSetup slide = null;
                if (command.Op == TransformCommand.Operation.Slide)
                {
                    slide = SlideFor(command);
                    if (slide == null) return $"{command.Title}: the selection has nothing to slide along";
                }
                RecordUndo(command.UndoLabel, includeWeights: false);
                _transformCache.BuildForTransform(this);
                switch (command.Op)
                {
                    case TransformCommand.Operation.Slide:
                        _transformCache.PrepareSlide(slide, ProportionalFieldAtPress());
                        var offsets = new Vector3[slide.Count];
                        slide.Offsets(command.Value.x, command.Even, command.Flipped, offsets);
                        DragCache.ApplySlide(this, _transformCache, offsets);
                        break;
                    case TransformCommand.Operation.Move when command.MeshSpace:
                        int meshOwner = command.MeshSpaceOwner >= 0 && command.MeshSpaceOwner < EditSet.Owners.Count ? command.MeshSpaceOwner : 0;
                        DragCache.ApplyEditMove(this, _transformCache, EditSet.Owners[meshOwner].LocalToEdit.MultiplyVector(command.Value));
                        break;
                    case TransformCommand.Operation.Move:
                        DragCache.ApplyMove(this, _transformCache, frame * command.Value);
                        break;
                    case TransformCommand.Operation.Rotate:
                        Vector3 axis = command.RotationAxisWorld(frame).normalized;
                        DragCache.ApplyRotation(this, _transformCache, Quaternion.AngleAxis(command.Value.x, axis), pivot);
                        break;
                    default:
                        DragCache.ApplyScale(this, _transformCache, command.Value, pivot, frame);
                        break;
                }
                EditData.ApplyToMesh(ActiveMesh);
                EditData.MarkBVHDirty();
            }
            finally
            {
                Orientation = orientation;
                Pivot = pivotMode;
                p.Enabled = enabled;
                p.Falloff = falloff;
                p.Radius = radius;
                p.ConnectedOnly = connected;
                p.SoftEnds = soft;
                if (proportionalChanged) p.MarkDirty();
            }
            NoteTransform(command);
            // What is drawn follows in this step (the wire, the dots, the skinned picture), not at a
            // later repaint: a panel edit comes from outside the Scene view's own events, and the
            // gizmo, which reads the edited positions directly, must never stand apart from them.
            EnsurePictureCurrent();
            SceneView.RepaintAll();
            return command.Describe();
        }

        /// <summary>
        /// A transform just made (typed, a modal G/R/S, a gizmo drag; its undo step is the newest)
        /// becomes the one the Adjust panel shows.
        /// </summary>
        internal void NoteTransform(TransformCommand command)
        {
            _lastTransform = command;
            _lastTransformSerial = LatestUndoSerial;
        }

        /// <summary>
        /// The Adjust panel changed a value: the last transform's step is taken back without a redo
        /// and it runs again with the new values, so one step stays (as the select commands' panel).
        /// </summary>
        internal string RerunLastTransform()
        {
            TransformCommand command = LastTransform;
            if (command == null) return null;
            // RunTransform's refusals first: the step is taken back only when the command will run
            // in its place, never left out (a panel edit just after a confirm, before the Scene view
            // has repainted, still saw the transform as running and lost the step).
            if (ToolDragActive) return $"{command.Title} waits: a move, rotate, scale or stroke is running; finish it first";
            if (InOwnerContext) return $"{command.Title} waits: a mesh view is open";
            if (!RevertLatestUndo(_lastTransformSerial)) return null;
            _lastTransform = null;
            return RunTransform(command);
        }

        // ── Keep adjusting with the gizmo (the owner's idea, 2026-10-14; Docs/31) ──
        //
        // With the toggle on, a gizmo drag of the same kind as the transform the Adjust panel shows
        // (a move after a move, with the same orientation, pivot and proportional settings) carries
        // on that transform: its step is taken back, the drag starts from its value, and the end is
        // one step and one panel again. Off (the default), every drag is a step of its own, as in
        // Blender. Kept for the editor (EditorPrefs), like a view option.

        const string GizmoContinuesPref = "BaviGeometry.MeshEditor.GizmoContinuesLastTransform";

        /// <summary>The Adjust panel's "Keep adjusting with the gizmo" toggle.</summary>
        internal static bool GizmoContinuesLastTransform
        {
            get => EditorPrefs.GetBool(GizmoContinuesPref, false);
            set => EditorPrefs.SetBool(GizmoContinuesPref, value);
        }

        /// <summary>
        /// At a gizmo drag's start: the transform it carries on, with its step already taken back,
        /// or null to start a new one. Only with the toggle on, while the panel shows a transform
        /// of <paramref name="op"/> with the orientation and pivot the gizmo uses now (its value is
        /// in that orientation). The proportional settings are the session's as they stand: the
        /// whole transform is carried on with them, so a radius changed between two drags (Ctrl+
        /// Scroll, F, the panel) reshapes the one transform rather than refusing to continue it.
        /// </summary>
        internal TransformCommand TakeTransformToContinue(TransformCommand.Operation op)
        {
            if (!GizmoContinuesLastTransform) return null;
            TransformCommand last = LastTransform;
            if (last == null || last.Op != op) return null;
            if (last.Orientation != Orientation || last.Pivot != Pivot) return null;
            // A move in the mesh's own coordinates (the Position panel's Local) is not in the gizmo's frame.
            if (last.MeshSpace) return null;
            last.AdoptProportionalOf(this);
            if (!RevertLatestUndo(_lastTransformSerial)) return null;
            _lastTransform = null;
            EnsurePictureCurrent();
            return last;
        }

        /// <summary>The drag cache of the last transform by value (tests).</summary>
        internal DragCache TransformCache => _transformCache;
    }
}
