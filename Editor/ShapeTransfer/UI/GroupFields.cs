using UnityEditor;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// The component inspector's rules for a group's fields, kept apart so the tests can check them.
    ///
    /// | Rule | Why |
    /// |---|---|
    /// | A new group's Normals and Penetration use the shared settings | The fields default to "own" for groups saved before shared settings existed; a group made now should follow the shared settings until told otherwise (2.0.90) |
    /// | The mask is one row of the group: None clears <c>overrideMask</c>, a name sets it and <c>maskName</c> | Until 2.0.90 the inspector also had a "shared" mask that was never saved and that the build never read; Apply All Groups Now now uses each group's own mask, as the build does |
    /// </summary>
    internal static class GroupFields
    {
        /// <summary>The group "+ Group" adds.</summary>
        public static TransferGroup NewGroup(int existingCount) => new TransferGroup
        {
            groupName = $"Group {existingCount + 1}",
            overrideNormals = false,
            overridePenetration = false,
            // 2026-11-21 (the owner): Chosen Meshes and a Name Pattern, empty: the user drops the outfit's meshes in, never
            // every mesh under the avatar by surprise (see ShapeTransferComponent.Reset).
            targetMode = TargetMode.ManualAndRegex,
        };

        /// <summary>The group's mask, or null for none.</summary>
        public static string MaskName(SerializedProperty group)
        {
            if (!group.FindPropertyRelative("overrideMask").boolValue) return null;
            string name = group.FindPropertyRelative("maskName").stringValue;
            return string.IsNullOrEmpty(name) ? null : name;
        }

        /// <summary>Set the group's mask: null or empty for none.</summary>
        public static void SetMask(SerializedProperty group, string name)
        {
            bool on = !string.IsNullOrEmpty(name);
            group.FindPropertyRelative("overrideMask").boolValue = on;
            group.FindPropertyRelative("maskName").stringValue = on ? name : string.Empty;
        }
    }
}
