using System.Linq;
using BaviGeometry.MeshEditor.Core;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// Symmetry ▸ Presets (2.0.85): the two symmetry settings set together, each set named for when to
    /// use it. The owner asked for a setup a novice can pick without knowing what each setting does,
    /// and for the most versatile one as the default. A preset is nothing but its two settings: it is
    /// checked in the menu while both match it, and changing either setting afterwards simply leaves
    /// no preset checked.
    ///
    /// | Preset | Centre Line | Unpaired Points | When |
    /// |---|---|---|---|
    /// | Recommended (the defaults) | Soft | Follow Their Mirror Image | Bodies and clothing, meshes that are not quite symmetric |
    /// | Blender-Like | Hard | Stay Still | Exact mirror pairs only, points stop at the centre line, as Blender's mirror with Clipping |
    /// | Detail Near the Centre | Narrow | Follow Their Mirror Image | Shaping close to the centre line: the two sides blend only within 2 cm |
    ///
    /// Picking one prints one Console line saying what it set. There is no separate "Use Recommended
    /// Settings" item: Recommended is the first preset, and its check mark says when it is in force.
    /// </summary>
    internal static class SymmetryPresets
    {
        /// <summary>One preset: its name, a short "when to use it" for the menu, and its two settings.</summary>
        internal sealed class Preset
        {
            internal readonly string Name;
            internal readonly string When;
            internal readonly CentreBlend Blend;
            internal readonly MirrorMatch Match;

            internal Preset(string name, string when, CentreBlend blend, MirrorMatch match)
            {
                Name = name;
                When = when;
                Blend = blend;
                Match = match;
            }

            /// <summary>The menu label: the name, then when to use it in parentheses (GenericMenu items have no tooltips).</summary>
            internal string Label => $"{Name} ({When})";
        }

        /// <summary>The defaults: what a new user gets, and the most versatile for avatar bodies and outfits.</summary>
        internal static readonly Preset Recommended = new Preset("Recommended", "smooth seam, unpaired points follow",
            CentreBlend.Soft, MirrorMatch.Spatial);

        internal static readonly Preset BlenderLike = new Preset("Blender-Like", "exact pairs, points stop at the center line",
            CentreBlend.ClipAtPlane, MirrorMatch.Exact);

        internal static readonly Preset DetailNearCentre = new Preset("Detail Near the Center", "smooth only within 2 cm",
            CentreBlend.NarrowBand, MirrorMatch.Spatial);

        /// <summary>In menu order, Recommended first.</summary>
        internal static readonly Preset[] All = { Recommended, BlenderLike, DetailNearCentre };

        /// <summary>Whether both of <paramref name="preset"/>'s settings are the ones in force.</summary>
        internal static bool InForce(Preset preset)
            => preset != null && MeshEditorSession.CentreBlend == preset.Blend && MeshEditorSession.MirrorMatch == preset.Match;

        /// <summary>The preset whose settings are in force, or null when the two settings match none.</summary>
        internal static Preset Current => All.FirstOrDefault(InForce);

        /// <summary>Set both of <paramref name="preset"/>'s settings and print one Console line. Returns the line.</summary>
        internal static string Apply(Preset preset)
        {
            MeshEditorSession.CentreBlend = preset.Blend;
            MeshEditorSession.MirrorMatch = preset.Match;
            string line = $"[Mesh Editor] Symmetry preset {preset.Name}: {MirrorMatchMenu.Describe(preset.Blend)}. {MirrorMatchMenu.Describe(preset.Match)}.";
            Debug.Log(line);
            return line;
        }
    }
}
