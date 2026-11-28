#if UNITY_EDITOR
using BaviGeometry.Common;
using UnityEditor;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// Apply All Groups Now (after its review) and Revert: the build's transfer, written as versioned meshes in the editor. The record of
    /// what was written is <see cref="ComponentApply"/>'s, kept per component, not the inspector's (2.1.0: an inspector
    /// is rebuilt on every selection change, and Revert All was lost with it).
    /// </summary>
    public partial class ShapeTransferComponentInspector
    {
        /// <summary>
        /// The review first (2.1.0, the owner: a review for Apply, "simple and compact"; <see cref="ComponentApplyPlan"/>): the
        /// meshes under their outfit and how many shapes each gets, in Copy to Component's look. Only its Apply runs the
        /// groups; it is built again when the scene changes. Opened after the inspector's GUI pass.
        /// </summary>
        private void ReviewThenApply(ShapeTransferComponent comp)
        {
            EditorApplication.delayCall += () =>
            {
                if (comp == null) return;
                ChangeReviewWindow.Show(ComponentApplyPlan.For(comp).ToReview(),
                    () => comp != null ? ComponentApplyPlan.For(comp).ToReview() : null,
                    () => ApplyNow(comp));
            };
        }

        private void ApplyNow(ShapeTransferComponent comp)
        {
            if (comp == null) return;
            ComponentApply.Apply(comp);
            _hierarchyVersion++;
            SetOpen("LastApply", true);   // after every apply, as the windows open Last run (2.0.95)
            if (this != null) Repaint();
        }

        private void RevertAll(ShapeTransferComponent comp)
        {
            ComponentApply.Revert(comp);
            _hierarchyVersion++;
        }

        // ── Restore to Original (2.1.0, Docs/46) ──

        const string RestoreTooltip = "Running Apply All Groups Now or uploading the avatar reapplies the groups' shapes.";

        /// <summary>The pop-up for the meshes the groups that are on write (the meshes Apply All Groups Now writes).</summary>
        private void RestoreAllGroups(ShapeTransferComponent comp)
        {
            EditorApplication.delayCall += () =>
            {
                if (comp == null) return;
                RestoreReview.Open(() =>
                    {
                        if (comp == null) return null;
                        var renderers = new System.Collections.Generic.List<UnityEngine.Renderer>();
                        foreach (ComponentApplyPlan.MeshRow m in ComponentApplyPlan.For(comp).Meshes) if (m.Renderer != null) renderers.Add(m.Renderer);
                        return renderers;
                    },
                    () => comp != null && GroupTargets.AvatarRoot(comp) != null ? GroupTargets.AvatarRoot(comp).transform : null,
                    null, RestoreTooltip, _ => AfterRestore(),
                    "No group that is on writes a mesh now. A group's ⋮ ▸ Restore This Group's Meshes… lists its own.");
            };
        }

        /// <summary>The pop-up for the meshes one group writes (its rows, not the excluded ones): the group's ⋮.</summary>
        private void RestoreGroup(ShapeTransferComponent comp, int g)
        {
            // The group itself, not its place: the pop-up is not modal, and a Move or Remove meanwhile would list another
            // group's meshes (a review, 2.1.0). It closes when the group is gone.
            TransferGroup chosen = comp != null && comp.groups != null && g < comp.groups.Length ? comp.groups[g] : null;
            if (chosen == null) return;
            EditorApplication.delayCall += () =>
            {
                if (comp == null) return;
                RestoreReview.Open(() =>
                    {
                        if (comp == null || comp.groups == null || System.Array.IndexOf(comp.groups, chosen) < 0) return null;
                        TransferGroup group = chosen;
                        UnityEngine.GameObject root = GroupTargets.AvatarRoot(comp);
                        var renderers = new System.Collections.Generic.List<UnityEngine.Renderer>();
                        foreach (GroupTargetRow row in GroupTargets.Resolve(root, group.sourceRenderer, group.targetMode == TargetMode.All,
                                     group.targetRegex, group.manualTargets, group.excludedTargets))
                            if (GroupTargets.Writes(row) && row.Renderer != null) renderers.Add(row.Renderer);
                        return renderers;
                    },
                    () => comp != null && GroupTargets.AvatarRoot(comp) != null ? GroupTargets.AvatarRoot(comp).transform : null,
                    null, RestoreTooltip, _ => AfterRestore());
            };
        }

        private void AfterRestore()
        {
            _hierarchyVersion++;
            if (this != null) Repaint();
        }
    }
}
#endif
