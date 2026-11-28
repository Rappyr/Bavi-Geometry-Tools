using System.Globalization;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// The symmetry settings, added the same way to the Sym ▾ dropdown and to the Shift+right-click
    /// Symmetry menu, so the two never disagree (2.0.85: one list for both, the novice's choices first).
    ///
    /// | Submenu | What | Code |
    /// |---|---|---|
    /// | Presets | Both settings below at once, named for when to use them; Recommended is the default | <see cref="SymmetryPresets"/> |
    /// | Centre Line | How Grab, Elastic Grab and proportional editing blend the two sides near the centre line | MeshEditorSession.CentreBlend (2.0.78) |
    /// | Unpaired Points | What a mirrored stroke, and the gradient and line fills, do to a point with no exact partner | MeshEditorSession.MirrorMatch (2.0.73; "Mirror Match" until 2.0.84) |
    /// | Bone Pairs | Which bone a mirrored weight stroke paints: Strict, By Name, Off | BonePairSettings (2.1.0, Docs/49) |
    /// | Pose | Makes the pose itself mirrored, an editing helper with its own Restore Pose | MeshEditorSession.Pose.cs (2.0.84) |
    ///
    /// GenericMenu items have no tooltips, so a label carries its "when to use it" in parentheses.
    /// The mirror reach is fixed (DefaultMirrorReach). The checks and the colour views are in the
    /// Shift+right-click menu's Symmetry ▸ Diagnostics only: they answer questions, they set nothing.
    /// </summary>
    internal static class MirrorMatchMenu
    {
        internal const string SoftLabel = "Soft (default: bodies and clothing; both sides blend across the brush)";
        internal const string NarrowLabel = "Narrow (shaping close to the center line; blends within 2 cm)";
        internal const string HardLabel = "Hard (hard edges; points stop at the center line, like Blender's Clipping)";
        internal const string FollowLabel = "Follow Their Mirror Image (default; meshes that are not quite symmetric)";
        internal const string StillLabel = "Stay Still (exact pairs only, like Blender's mirror)";
        internal const string StrictLabel = "Strict (default; a bone's name and place must both match its partner)";
        internal const string NamesLabel = "By Name (pairs by name even where the bones are not mirrored)";
        internal const string OffLabel = "Off (a mirrored stroke paints the same bone)";

        /// <summary>Add the items under <paramref name="prefix"/> ("" or "Symmetry/").</summary>
        internal static void AddTo(GenericMenu menu, string prefix)
        {
            // Presets first: a novice picks one and is done. Checked while both settings match it.
            foreach (SymmetryPresets.Preset preset in SymmetryPresets.All)
            {
                SymmetryPresets.Preset chosen = preset;
                menu.AddItem(new GUIContent(prefix + "Presets/" + chosen.Label), SymmetryPresets.InForce(chosen),
                    () => SymmetryPresets.Apply(chosen));
            }

            // Centre Line (2.0.78, Core/CentreBlend.cs): Grab, Elastic Grab and proportional editing near the centre line.
            CentreBlend blend = MeshEditorSession.CentreBlend;
            menu.AddItem(new GUIContent(prefix + "Center Line/" + SoftLabel), blend == CentreBlend.Soft,
                () => MeshEditorSession.CentreBlend = CentreBlend.Soft);
            menu.AddItem(new GUIContent(prefix + "Center Line/" + NarrowLabel), blend == CentreBlend.NarrowBand,
                () => MeshEditorSession.CentreBlend = CentreBlend.NarrowBand);
            menu.AddItem(new GUIContent(prefix + "Center Line/" + HardLabel), blend == CentreBlend.ClipAtPlane,
                () => MeshEditorSession.CentreBlend = CentreBlend.ClipAtPlane);

            // Unpaired Points (Mirror Match in code, Core/MirrorMatch.cs). The gradient and line fills follow
            // the same choice since 2.0.85 (MeshEditorSession.UseSpatialFillFallback), so strokes and fills
            // never treat an unpaired point differently.
            MirrorMatch match = MeshEditorSession.MirrorMatch;
            menu.AddItem(new GUIContent(prefix + "Unpaired Points/" + FollowLabel), match == MirrorMatch.Spatial,
                () => MeshEditorSession.MirrorMatch = MirrorMatch.Spatial);
            menu.AddItem(new GUIContent(prefix + "Unpaired Points/" + StillLabel), match == MirrorMatch.Exact,
                () => MeshEditorSession.MirrorMatch = MirrorMatch.Exact);

            // Bone Pairs (2.1.0, Common/Naming/BonePairs.cs): which bone a mirrored weight stroke paints.
            BonePairMode pairs = BonePairSettings.Mode;
            menu.AddItem(new GUIContent(prefix + "Bone Pairs/" + StrictLabel), pairs == BonePairMode.Strict,
                () => UI.BoneSideDetectionGUI.SetPairMode(BonePairMode.Strict));
            menu.AddItem(new GUIContent(prefix + "Bone Pairs/" + NamesLabel), pairs == BonePairMode.Names,
                () => UI.BoneSideDetectionGUI.SetPairMode(BonePairMode.Names));
            menu.AddItem(new GUIContent(prefix + "Bone Pairs/" + OffLabel), pairs == BonePairMode.Off,
                () => UI.BoneSideDetectionGUI.SetPairMode(BonePairMode.Off));

            AddPoseItems(menu, prefix + "Pose/");
        }

        /// <summary>
        /// The pose made mirrored (2.0.84, MeshEditorSession.Pose.cs): an editing helper, put back by Restore
        /// Pose and when edit mode ends. Under <paramref name="path"/> ("Pose/", "Symmetry/Pose/", or "" for the
        /// pill's Pose button). Each item asks for the session when it is chosen.
        /// </summary>
        internal static void AddPoseItems(GenericMenu menu, string path)
        {
            menu.AddItem(new GUIContent(path + "Mirror Left Side to Right"), false,
                () => MeshEditorSession.Instance?.MirrorPose(leftToRight: true));
            menu.AddItem(new GUIContent(path + "Mirror Right Side to Left"), false,
                () => MeshEditorSession.Instance?.MirrorPose(leftToRight: false));
            foreach (int degrees in MeshEditorSession.SpreadAngles)
            {
                int angle = degrees;
                menu.AddItem(new GUIContent(path + "Spread Legs/" + angle + "°"), false,
                    () => MeshEditorSession.Instance?.SpreadLegs(angle));
            }
            menu.AddSeparator(path);
            // The key in force, when one is bound (2.0.90: every command has a key entry).
            var restore = new GUIContent(path + "Restore Pose" + UI.Shortcuts.ShortcutRegistry.Hint("symmetry.restorePose"));
            if (MeshEditorSession.CanRestorePose) menu.AddItem(restore, false, () => MeshEditorSession.Instance?.RestorePose());
            else menu.AddDisabledItem(restore);
        }

        /// <summary>The Centre Line choice in words, for the tooltip and the presets' Console line.</summary>
        internal static string Describe(CentreBlend blend) => blend switch
        {
            CentreBlend.NarrowBand => "Center line Narrow: the two sides blend only within 2 cm of the center line; nothing crosses it",
            CentreBlend.ClipAtPlane => "Center line Hard: points move freely up to the center line and stop there",
            _ => "Center line Soft: the two sides blend across the whole brush near the center line",
        };

        internal static string Centimetres(float metres)
            => (metres * 100f).ToString("0.##", CultureInfo.InvariantCulture) + " cm";

        /// <summary>The Unpaired Points choice in words, for the tooltip and the presets' Console line.</summary>
        internal static string Describe(MirrorMatch match) => match == MirrorMatch.Spatial
            ? "Unpaired points follow their mirror image when the other side is within " + Centimetres(MeshEditorSession.MirrorReach)
              + ", in strokes and in the gradient and line fills"
            : "Unpaired points stay still: only exact mirror pairs mirror, in strokes and in the gradient and line fills";
    }
}
