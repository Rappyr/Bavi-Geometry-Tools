using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.Shapes;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// The blendshape operations of the Mesh Editor (the old "mixer"), as session-bound
    /// wrappers around <see cref="ShapeCommands"/>. Each one resolves names and the mirror
    /// reference, runs the command through the session's funnel, and logs. Nothing here
    /// touches a Unity Mesh.
    /// </summary>
    public static class ShapeEditing
    {
        // ──────────────────────────────────────────────── naming

        /// <summary>Counterpart name by the L/R rules (Smile_L → Smile_R), or name + "_mirrored".</summary>
        public static string FindMirrorName(string name)
        {
            string counterpart = LRDetectionSettings.Default.FindCounterpartName(name);
            return counterpart ?? (name + "_mirrored");
        }

        static string StripLRSuffix(string name) => LRDetectionSettings.Default.StripSideAffix(name);

        /// <summary>The positions the mirror/split commands pair vertices on, per the session's <see cref="MirrorReference"/>.</summary>
        static Vector3[] ReferencePositions(MeshEditorSession session)
        {
            if (session.MirrorReference == MirrorReference.Active && session.EditData != null)
                return session.EditData.EffectivePositions;
            return session.Shapes.Basis.PositionsSplit;
        }

        // ──────────────────────────────────────────────── operations

        /// <summary>
        /// Mirror a shape across X. L→R and R→L auto-detect the source side and differ only in
        /// the output name (counterpart of the source name). Both Sides writes "_symmetric".
        /// Returns the output channel id.
        /// </summary>
        public static ShapeId Mirror(MeshEditorSession session, ShapeId id, ShapeMirrorDirection direction, float tolerance = 0.001f)
        {
            ShapeChannel source = session.Shapes.FindById(id);
            if (source == null) return ShapeId.None;

            string outputName = direction == ShapeMirrorDirection.BothSides
                ? source.Name + "_symmetric"
                : FindMirrorName(source.Name);

            ShapeId result = session.RunShapeCommand(() =>
                ShapeCommands.Mirror(session.Shapes, id, direction, ReferencePositions(session), tolerance, outputName));

            string dirLabel = direction == ShapeMirrorDirection.LeftToRight ? "L→R"
                : direction == ShapeMirrorDirection.RightToLeft ? "R→L" : "Both";
            BaviLog.Detail($"[Mesh Editor] Mirrored '{source.Name}' ({dirLabel}) → '{outputName}'.");
            return result;
        }

        /// <summary>Merge two shapes (L and R) into one symmetric shape. Returns its id.</summary>
        public static ShapeId MergeLR(MeshEditorSession session, ShapeId a, ShapeId b, string outputName = null, float centerFalloff = 0.02f)
        {
            ShapeChannel ca = session.Shapes.FindById(a);
            ShapeChannel cb = session.Shapes.FindById(b);
            if (ca == null || cb == null) return ShapeId.None;
            if (string.IsNullOrEmpty(outputName))
                outputName = StripLRSuffix(ca.Name) + "_symmetric";

            ShapeId result = session.RunShapeCommand(() =>
                ShapeCommands.MergeLR(session.Shapes, a, b, session.Shapes.Basis.PositionsSplit, centerFalloff, outputName));
            BaviLog.Detail($"[Mesh Editor] Merged '{ca.Name}' + '{cb.Name}' → '{outputName}'.");
            return result;
        }

        /// <summary>
        /// Split a shape into "_L" and "_R" halves, "_L" being the avatar's left (AvatarLeftSide:
        /// a humanoid rig's left bones, else −X). Returns their ids.
        /// </summary>
        public static (ShapeId left, ShapeId right) SplitLR(MeshEditorSession session, ShapeId id, float centerFalloff = 0f)
        {
            ShapeChannel source = session.Shapes.FindById(id);
            if (source == null) return (ShapeId.None, ShapeId.None);

            string baseName = StripLRSuffix(source.Name);
            string nameL = baseName + "_L";
            string nameR = baseName + "_R";
            float leftSign = AvatarLeftSide.MeshSign(session.ActiveRenderer, out string how);

            (ShapeId l, ShapeId r) = session.RunShapeCommand(() =>
                ShapeCommands.SplitLR(session.Shapes, id, ReferencePositions(session), centerFalloff, nameL, nameR, leftSign));

            string falloffLabel = centerFalloff > 0f ? $", falloff={centerFalloff}" : "";
            BaviLog.Detail($"[Mesh Editor] Split '{source.Name}' → '{nameL}' ({(leftSign < 0f ? "−X" : "+X")}, the avatar's left: {how}) + '{nameR}'{falloffLabel}.");
            return (l, r);
        }

        /// <summary>Fold a shape into the basis; it is replaced in place by its inverse. Returns the inverse's id.</summary>
        public static ShapeId ApplyToBasis(MeshEditorSession session, ShapeId id)
        {
            ShapeChannel source = session.Shapes.FindById(id);
            if (source == null) return ShapeId.None;
            string sourceName = source.Name;

            string invertedName = null;
            ShapeId result = session.RunShapeCommand(() => ShapeCommands.ApplyToBasis(session.Shapes, id, out invertedName));
            Debug.Log($"[Mesh Editor] Applied '{sourceName}' to basis. Inverted shape '{invertedName}' created for undo.");
            return result;
        }

        public static bool Delete(MeshEditorSession session, ShapeId id)
        {
            ShapeChannel c = session.Shapes.FindById(id);
            if (c == null) return false;
            string name = c.Name;
            bool ok = session.RunShapeCommand(() => ShapeCommands.Delete(session.Shapes, id));
            if (ok) BaviLog.Detail($"[Mesh Editor] Deleted blendshape '{name}'.");
            return ok;
        }

        public static ShapeId Duplicate(MeshEditorSession session, ShapeId id)
        {
            ShapeChannel c = session.Shapes.FindById(id);
            if (c == null) return ShapeId.None;
            string name = c.Name;
            ShapeId copy = session.RunShapeCommand(() => ShapeCommands.Duplicate(session.Shapes, id));
            BaviLog.Detail($"[Mesh Editor] Duplicated blendshape '{name}' → '{session.Shapes.FindById(copy)?.Name}'.");
            return copy;
        }

        /// <summary>Move a shape by one position: -1 up, +1 down.</summary>
        public static bool Move(MeshEditorSession session, ShapeId id, int direction)
        {
            ShapeChannel c = session.Shapes.FindById(id);
            if (c == null) return false;
            bool ok = session.RunShapeCommand(() => ShapeCommands.Move(session.Shapes, id, direction), reloadCursor: false);
            if (ok) BaviLog.Detail($"[Mesh Editor] Moved blendshape '{c.Name}' {(direction < 0 ? "up" : "down")}.");
            return ok;
        }

        public static bool Rename(MeshEditorSession session, ShapeId id, string newName)
        {
            ShapeChannel c = session.Shapes.FindById(id);
            if (c == null) return false;
            string oldName = c.Name;
            bool ok = session.RunShapeCommand(() => ShapeCommands.Rename(session.Shapes, id, newName), reloadCursor: false);
            if (ok) BaviLog.Detail($"[Mesh Editor] Renamed blendshape '{oldName}' → '{newName}'.");
            return ok;
        }

        /// <summary>
        /// Combine shapes at slider weights into one shape, multiplied by the session's mixer
        /// mask when one is selected. Returns None when the result has no displacement.
        /// </summary>
        public static ShapeId Mix(MeshEditorSession session, IReadOnlyList<(ShapeId id, float weight)> contributions, string outputName)
        {
            float[] mask = session.GetMixerMaskSplit(session.MixerMaskInvert);
            ShapeId result = session.RunShapeCommand(() => ShapeCommands.Mix(session.Shapes, contributions, mask, outputName));
            if (!result.IsValid)
                Debug.LogWarning("[Mesh Editor] Mixed result has no vertex displacement.");
            return result;
        }

        /// <summary>
        /// Mix once, then write two complementary shapes: "_SplitA" through the mask and
        /// "_SplitB" through the inverted mask. An empty side is skipped with a warning.
        /// </summary>
        public static (ShapeId a, ShapeId b) MixSplit(MeshEditorSession session, IReadOnlyList<(ShapeId id, float weight)> contributions, string outputName)
        {
            if (!session.HasMixerMask)
            {
                Debug.LogWarning("[Mesh Editor] Split Output requires a mixer mask.");
                return (ShapeId.None, ShapeId.None);
            }

            string nameA = outputName + "_SplitA";
            string nameB = outputName + "_SplitB";
            float[] maskA = session.GetMixerMaskSplit(invert: false);
            float[] maskB = session.GetMixerMaskSplit(invert: true);

            return session.RunShapeCommand(() =>
            {
                DeltaSet a = ShapeCommands.MixToDeltas(session.Shapes, contributions, maskA);
                DeltaSet b = ShapeCommands.MixToDeltas(session.Shapes, contributions, maskB);
                ShapeId idA = ShapeId.None, idB = ShapeId.None;
                if (a.HasDisplacement()) idA = ShapeCommands.SetOrAdd(session.Shapes, nameA, a);
                else Debug.LogWarning($"[Mesh Editor] Split Output: '{nameA}' side is empty; skipped.");
                if (b.HasDisplacement()) idB = ShapeCommands.SetOrAdd(session.Shapes, nameB, b);
                else Debug.LogWarning($"[Mesh Editor] Split Output: '{nameB}' side is empty; skipped.");
                return (idA, idB);
            });
        }
    }
}
