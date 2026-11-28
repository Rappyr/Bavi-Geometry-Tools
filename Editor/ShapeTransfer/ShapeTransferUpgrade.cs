using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// BRINGS AN OLDER COMPONENT'S DATA UP TO DATE, once (<see cref="ShapeTransferComponent.dataVersion"/>). Run by the
    /// inspector when it opens (one Undo step) and by every path that builds requests from a component (the upload, Apply).
    ///
    /// | Version | Change | Why |
    /// |---|---|---|
    /// | 1 (2.0.98) | Every group's Recalculate normals uses the shared setting, and the shared setting is Off | The owner: Recalculate normals is experimental and should be Off by default, because of legacy or custom normals. Groups saved before the shared settings existed loaded as overriding it, so editing the shared setting missed them. |
    /// | 2 (2.0.99) | Every group gets the settings it ran with (<see cref="GroupSettings.TakeEffective"/>): the shared value of each block it did not override, and the component's Positions | The owner's yes to settings per group: each group holds its own. Nothing transfers differently. |
    /// | 3 (2.1.0, eleventh round) | A group with rows in its Active shapes lists takes them (Active shapes from the scene Off); a group without keeps the new default, from the scene | The owner: from the scene by default; a group whose lists were set keeps measuring with them |
    /// | 4 (2.1.0, glove-finger build) | A group with a mask has its Invert flipped; the Console names the groups | A mask writes where it is painted since then (the owner: "consistent with wording and functionality"); it kept the painted vertices before. Flipped, a group writes what it wrote at the last upload (a review: the build hook runs with no review) |
    /// | 5 (2.1.0, presets round) | Every group gets Legs spread off, Smooth far from the source starting at 0 and measured to the nearest vertex | The new fields' values that give the result the group gave (nothing transfers differently) |
    /// | 6 (2.1.0, presets round, the owner's word) | Smooth far from the source always measures to the source's surface; the Console names the groups with it on | The owner: the surface distance "proved a very noticeable benefit"; built in, not a switch. Their result changes, and they are named |
    /// | 7 (2.1.0, the owner: "a experimental toggle till we see the results") | Every group gets weight-aware matching's gate Off and Correct penetration's still vertices Off | New switches; Off is the transfer as before |
    /// | 8 (2.1.0, the owner tried version 7's switches) | Both switches removed (not read); the Console names the groups that had one on. The upload's record of Active shapes from the scene starts empty | Neither helped; the record keeps the upload with the shapes the editor showed |
    /// | 9 (2.1.0, Transfer Inverted) | No entry is inverted | New field; each group transfers as it did |
    /// | 11 (2.1.0, 2026-11-24) | Shrink keys ▸ Name on | New switch; on is how every group found them |
    /// | 10 (2.1.0, 2026-11-24) | Find shrink keys by shape Off; a ticked shrink key (by name) is unticked, and the Console names them | A ticked shrink key was refused until now and is transferred from now (the owner: "a valid use case for stockings"); unticked, each group transfers what it did |
    ///
    /// Correct penetration is left as it is (the owner's pick, 2.0.98). A group that had Recalculate normals on transfers
    /// differently afterwards; the Console names it, and its Output ▸ Recalculate normals brings it back.
    ///
    /// THE RULE FOR THE NEXT VERSION (Docs/48): a change to what the component or a group stores raises
    /// <see cref="ShapeTransferComponent.CurrentDataVersion"/>, adds a step here and a row above, and a test that upgrades a
    /// component saved at the version before. <c>StoredFormatsTests</c> fails until the number is raised.
    ///
    /// A COMPONENT SAVED BY A NEWER BAVI-GEOMETRY (<see cref="NewerProblem"/>) is not run: the upload leaves it out and says
    /// so in its end warning, Apply All Groups Now is blocked in its review. Its settings may mean something else there
    /// (version 4 turned a mask's meaning round), and the upload runs with no review.
    /// </summary>
    public static class ShapeTransferUpgrade
    {
        /// <summary>
        /// Why <paramref name="comp"/> must not run in this version, in words for the user, or null when it can: its data
        /// version is above <see cref="ShapeTransferComponent.CurrentDataVersion"/> (Docs/48, rule 5).
        /// </summary>
        public static string NewerProblem(ShapeTransferComponent comp)
        {
            if (comp == null || comp.dataVersion <= ShapeTransferComponent.CurrentDataVersion) return null;
            return $"'{comp.gameObject.name}': this Advanced Shape Transfer component was saved by a newer Bavi-Geometry " +
                   $"(data version {comp.dataVersion}; this version reads up to {ShapeTransferComponent.CurrentDataVersion}). " +
                   "It is not run here: its settings may mean something else there. Update Bavi-Geometry.";
        }

        /// <summary>Upgrade <paramref name="comp"/> if it is older than <see cref="ShapeTransferComponent.CurrentDataVersion"/>. True when it changed.</summary>
        public static bool Apply(ShapeTransferComponent comp, bool recordUndo)
        {
            if (comp == null || comp.dataVersion >= ShapeTransferComponent.CurrentDataVersion) return false;
            if (recordUndo) Undo.RecordObject(comp, "Upgrade Advanced Shape Transfer");
            if (comp.dataVersion < 1) ToVersion1(comp);
            // Version 2 only (a version 2 component's groups hold their own settings: the old shared ones must not come back).
            if (comp.dataVersion < 2 && comp.groups != null)
                foreach (TransferGroup g in comp.groups) GroupSettings.TakeEffective(comp, g);
            if (comp.dataVersion < 3 && comp.groups != null)
                foreach (TransferGroup g in comp.groups)
                    if (g != null && ((g.heldShapes != null && g.heldShapes.Length > 0) || (g.targetActiveShapes != null && g.targetActiveShapes.Length > 0)))
                        g.activeFromScene = false;
            if (comp.dataVersion < 4) ToVersion4(comp);
            if (comp.dataVersion < 5) ToVersion5(comp);
            if (comp.dataVersion < 6) ToVersion6(comp);
            if (comp.dataVersion < 7) ToVersion7(comp);
            if (comp.dataVersion < 8) ToVersion8(comp);
            if (comp.dataVersion < 9) ToVersion9(comp);
            if (comp.dataVersion < 10) ToVersion10(comp);
            if (comp.dataVersion < 11 && comp.groups != null)
                foreach (TransferGroup g in comp.groups) if (g != null) g.shrinkByName = true;   // version 11: as every group found them
            comp.dataVersion = ShapeTransferComponent.CurrentDataVersion;
            if (recordUndo)
            {
                PrefabUtility.RecordPrefabInstancePropertyModifications(comp);
                EditorUtility.SetDirty(comp);
            }
            return true;
        }

        /// <summary>
        /// Version 5 (2.1.0): Legs spread and Smooth far from the source's start and surface distance are new fields. A group saved
        /// before has none, and is given the values that transfer as it did: Legs spread off, the start at 0 (from the surface),
        /// the nearest vertex's distance. Set here, not left to the fields' defaults, so a later change of a default cannot reach
        /// an old group (Docs/48, rule 6).
        /// </summary>
        static void ToVersion5(ShapeTransferComponent comp)
        {
            if (comp.groups == null) return;
            foreach (TransferGroup g in comp.groups)
            {
                if (g == null) continue;
                g.legsSpread = false;
                g.legSpreadDegrees = 10f;
                g.distanceSmoothStart = 0f;
            }
        }

        /// <summary>
        /// Version 6 (2.1.0, the owner: "make the distance to surface setting default built directly in instead of a toggle";
        /// it "proved a very noticeable benefit"): Smooth far from the source measures to the source's surface. The result
        /// cannot stay as it was (rule 6 of Docs/48): every group with Smooth far from the source on transfers a little
        /// differently, and the Console names them.
        /// </summary>
        static void ToVersion6(ShapeTransferComponent comp)
        {
            if (comp.groups == null) return;
            var changed = new List<string>();
            foreach (TransferGroup g in comp.groups)
                if (g != null && g.distanceSmoothEnabled && g.distanceSmoothRadius > 0f)
                    changed.Add(string.IsNullOrEmpty(g.groupName) ? "(unnamed group)" : g.groupName);
            if (changed.Count > 0)
                Debug.Log($"[Shape Transfer] '{comp.gameObject.name}': Smooth far from the source now measures each vertex's distance to the " +
                          $"source's surface, not its nearest vertex (2.1.0), so these groups transfer a little differently (less spiky): " +
                          $"{string.Join(", ", changed)}.", comp);
        }

        /// <summary>
        /// Version 7 (2.1.0): two experimental switches, weight-aware matching's gate and Correct penetration's still vertices. A
        /// group saved before has neither: both Off (the gate's distances at their defaults), so it transfers as it did.
        /// </summary>
        static void ToVersion7(ShapeTransferComponent comp)
        {
            if (comp.groups == null) return;
            foreach (TransferGroup g in comp.groups)
            {
                if (g == null) continue;
                g.weightMatchGate = false;
                g.weightMatchGateStart = 0.005f;
                g.weightMatchGateFull = 0.02f;
                g.correctIdleVertices = false;
            }
        }

        /// <summary>
        /// Version 9 (2.1.0, 2026-11-21): a shape to transfer can be inverted (Transfer Inverted). A group saved before has no
        /// inverted shape: set here, not left to the field's default (Docs/48, rule 6), so every group transfers as it did.
        /// </summary>
        static void ToVersion9(ShapeTransferComponent comp)
        {
            if (comp.groups == null) return;
            foreach (TransferGroup g in comp.groups)
                if (g?.blendShapes != null)
                    foreach (BlendShapeEntry e in g.blendShapes) if (e != null) e.inverted = false;
        }

        /// <summary>
        /// Version 10 (2.1.0, 2026-11-24): two changes, each kept from reaching a group saved before (Docs/48, rule 6).
        /// Find shrink keys by shape is new: Off, so Auto keeps the shapes on it kept. A ticked shrink key is transferred now
        /// (the owner: "a valid use case for stockings"); it was refused before, so the ones a group ticked are unticked and
        /// named in the Console. A group without its source mesh cannot be told: its ticks stay, and it is named too.
        /// </summary>
        static void ToVersion10(ShapeTransferComponent comp)
        {
            if (comp.groups == null) return;
            var unticked = new List<string>();
            var unknown = new List<string>();
            foreach (TransferGroup g in comp.groups)
            {
                if (g == null) continue;
                g.shrinkByShape = false;
                if (g.blendShapes == null || g.blendShapes.Length == 0) continue;
                string groupName = string.IsNullOrEmpty(g.groupName) ? "(unnamed group)" : g.groupName;
                Mesh source = g.sourceRenderer != null ? g.sourceRenderer.sharedMesh : null;
                if (source == null)
                {
                    unknown.Add(groupName);
                    continue;
                }
                var kept = new List<BlendShapeEntry>();
                var dropped = new List<string>();
                foreach (BlendShapeEntry e in g.blendShapes)
                    if (e != null && !string.IsNullOrEmpty(e.name) && BaviGeometry.Common.ShrinkShapes.Ignored(source, e.name)) dropped.Add(e.name);
                    else kept.Add(e);
                if (dropped.Count == 0) continue;
                g.blendShapes = kept.ToArray();
                unticked.Add($"{groupName} ({string.Join(", ", dropped)})");
            }
            if (unticked.Count > 0)
                Debug.Log($"[Shape Transfer] '{comp.gameObject.name}': a ticked shrink key is transferred now (2.1.0; it was skipped before), " +
                          $"so these groups' shrink keys were unticked to keep their result: {string.Join("; ", unticked)}. Tick one again to transfer it.", comp);
            if (unknown.Count > 0)
                Debug.Log($"[Shape Transfer] '{comp.gameObject.name}': a ticked shrink key is transferred now (2.1.0; it was skipped before). " +
                          $"These groups have no source mesh to tell which of their shapes are shrink keys, so their ticks were kept: {string.Join(", ", unknown)}.", comp);
        }

        /// <summary>
        /// Version 8 (2.1.0): the two experimental switches of version 7 are gone (the owner tried them: the gate "all resulted
        /// in worse result effectively disabling weight-aware", Still vertices "didn't help much if at all"). A group that had
        /// one on transfers as with it off; the Console names it. The fields stay, not read, so this step can name them. The
        /// upload's record of Active shapes from the scene is new and starts empty.
        /// </summary>
        static void ToVersion8(ShapeTransferComponent comp)
        {
            if (comp.groups == null) return;
            var had = new List<string>();
            foreach (TransferGroup g in comp.groups)
            {
                if (g == null) continue;
                if (g.weightMatchGate || g.correctIdleVertices)
                    had.Add((string.IsNullOrEmpty(g.groupName) ? "(unnamed group)" : g.groupName) +
                            (g.weightMatchGate && g.correctIdleVertices ? " (both)" : g.weightMatchGate ? " (Gate by distance)" : " (Still vertices)"));
                g.weightMatchGate = false;
                g.correctIdleVertices = false;
                g.sceneRecord = "";
                g.sceneSource = new HeldShape[0];
                g.sceneTargets = new TargetActiveShape[0];
            }
            if (had.Count > 0)
                Debug.Log($"[Shape Transfer] '{comp.gameObject.name}': the experimental Gate by distance and Still vertices are removed (2.1.0), so " +
                          $"these groups transfer as with them off: {string.Join(", ", had)}.", comp);
        }

        /// <summary>Version 4: a group with a mask has its Invert flipped, so it writes what it wrote before the mask's meaning changed.</summary>
        static void ToVersion4(ShapeTransferComponent comp)
        {
            if (comp.groups == null) return;
            var flipped = new List<string>();
            foreach (TransferGroup g in comp.groups)
            {
                if (g == null || !g.overrideMask || string.IsNullOrEmpty(g.maskName)) continue;
                g.maskInvert = !g.maskInvert;
                flipped.Add(string.IsNullOrEmpty(g.groupName) ? "(unnamed group)" : g.groupName);
            }
            if (flipped.Count > 0)
                Debug.Log($"[Shape Transfer] '{comp.gameObject.name}': a mask now writes where it is painted (2.1.0; it kept the painted " +
                          $"vertices before), so these groups' Invert was flipped to keep their result: {string.Join(", ", flipped)}. " +
                          "Flip it back in the group's Targets to write where the mask is painted.", comp);
        }

        /// <summary>Version 1: Recalculate normals to the shared setting, Off, in every group.</summary>
        static void ToVersion1(ShapeTransferComponent comp)
        {
            var turnedOff = new List<string>();
            bool sharedWasOn = comp.recalculateNormals;
            if (comp.groups != null)
                foreach (TransferGroup g in comp.groups)
                {
                    if (g == null) continue;
                    bool wasOn = g.overrideNormals ? g.recalculateNormals : sharedWasOn;
                    if (wasOn) turnedOff.Add(string.IsNullOrEmpty(g.groupName) ? "(unnamed group)" : g.groupName);
                    g.overrideNormals = false;
                    g.recalculateNormals = false;
                }
            comp.recalculateNormals = false;
            if (turnedOff.Count > 0)
                Debug.LogWarning($"[Shape Transfer] '{comp.gameObject.name}': Recalculate normals is now Off in every group (2.0.98: it is " +
                                 "experimental, and legacy or custom normals need it off). These groups had it on and now transfer " +
                                 $"without it: {string.Join(", ", turnedOff)}. To keep it for a group, set its Recalculate normals " +
                                 "to On (Output).", comp);
        }
    }
}
