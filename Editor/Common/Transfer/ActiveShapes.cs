using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// ACTIVE SHAPES (2.1.0, the owner: "provide a list to set which shapes are 'Active' and by default they are set to 0").
    /// While a transfer measures, every blendshape on the source and on every target is at 0, except the rows of the
    /// Active shapes box. One place turns the rows into what is measured, for Advanced Shape Transfer (its window, its
    /// component, the upload) and Weight Transfer:
    ///
    /// | Mesh | Measured with |
    /// |---|---|
    /// | Source | Its rows, less shrink keys (<see cref="ShrinkShapes"/>); an active source shape is never transferred |
    /// | A target | Its own rows (by renderer), less shrink keys and less the names this transfer writes onto that mesh (never measured against itself) |
    ///
    /// Each name once (the last weight wins), 0 to 100, on the mesh, not 0 (<see cref="BlendShapeActivation.Active"/>).
    /// Docs/43.
    /// </summary>
    public static class ActiveShapes
    {
        /// <summary>
        /// The source's rows that change <paramref name="mesh"/>, shrink keys left out (named in <paramref name="shrink"/>).
        /// Null when none does.
        /// </summary>
        /// <param name="byName">False: Active Shapes ▸ Auto with Shrink keys ▸ Name off, so a shrink key by name the rows hold stays
        /// on (dividers and empty shapes are left out either way).</param>
        public static List<BlendShapeActivation> Source(Mesh mesh, IReadOnlyList<BlendShapeActivation> rows,
            List<string> missing = null, List<string> shrink = null, bool byName = true)
        {
            if (mesh == null || rows == null || rows.Count == 0) return null;
            var kept = new List<BlendShapeActivation>(rows.Count);
            foreach (BlendShapeActivation a in rows)
            {
                if (a == null || string.IsNullOrEmpty(a.Name)) continue;
                if (ShrinkShapes.Ignored(mesh, a.Name, byName, false)) { if (shrink != null && !shrink.Contains(a.Name)) shrink.Add(a.Name); continue; }
                kept.Add(a);
            }
            return BlendShapeActivation.Active(mesh, kept, missing);
        }

        /// <summary>
        /// The rows of <paramref name="renderer"/> that change its mesh, shrink keys and <paramref name="written"/> (the names
        /// this transfer writes onto it; null: none) left out. Null when none does.
        /// </summary>
        public static List<BlendShapeActivation> Target(SkinnedMeshRenderer renderer, IReadOnlyList<TargetShapeActivation> rows,
            ICollection<string> written = null, List<string> dropped = null, bool byName = true)
        {
            Mesh mesh = renderer != null ? renderer.sharedMesh : null;
            if (mesh == null || rows == null || rows.Count == 0) return null;
            List<BlendShapeActivation> own = null;
            foreach (TargetShapeActivation row in rows)
            {
                if (row == null || row.Renderer != renderer || string.IsNullOrEmpty(row.Name)) continue;
                if (ShrinkShapes.Ignored(mesh, row.Name, byName, false) || (written != null && written.Contains(row.Name)))
                {
                    if (dropped != null && !dropped.Contains(row.Name)) dropped.Add(row.Name);
                    continue;
                }
                (own ??= new List<BlendShapeActivation>()).Add(new BlendShapeActivation(row.Name, row.Weight));
            }
            return own == null ? null : BlendShapeActivation.Active(mesh, own);
        }

        // ── 2.1.0, eleventh round: from the scene, and the source's rows on the targets ──

        /// <summary>
        /// The rows a transfer measures with (2.1.0, eleventh round; the owner: Active shapes should "copy the current active
        /// shapes" by default, and a source shape should be "synced automatically" onto the targets whose shape has its name):
        ///
        /// | Mode | Source | Targets |
        /// |---|---|---|
        /// | From the scene (<paramref name="fromScene"/>, the default) | Its shapes above 0 in the scene now (<see cref="SourceFromScene"/>) | Each target's shapes above 0 now (<see cref="TargetsFromScene"/>) |
        /// | The list | <paramref name="listedSource"/> | <paramref name="listedTargets"/> |
        ///
        /// Then, either way, each source row goes onto every target that has a shape of its name, capitals ignored, and no row
        /// of that name (<see cref="WithSourceOnTargets"/>). A ticked shape on in the scene stays on (the owner, 2026-11-21:
        /// ticking Foot_heel turned the heel off in the Viewer); the transfer writes it inverted. Until then a ticked shape was
        /// left out of the scene's, so a shape set to 100 to look at it was transferred as itself.
        ///
        /// <paramref name="shrinkByName"/>, <paramref name="shrinkByShape"/> (Active Shapes ▸ Auto ▸ Shrink keys: Name, Shape,
        /// 2026-11-24, both on by default): in Auto, the shrink keys found each way are left out. Manual's rows are the user's
        /// own (shrink keys by name still left out).
        /// </summary>
        public static void Effective(SkinnedMeshRenderer source, IEnumerable<SkinnedMeshRenderer> targets,
            IReadOnlyList<BlendShapeActivation> listedSource, IReadOnlyList<TargetShapeActivation> listedTargets, bool fromScene,
            out List<BlendShapeActivation> sourceRows, out List<TargetShapeActivation> targetRows, bool shrinkByShape = false,
            bool shrinkByName = true)
        {
            var targetList = new List<SkinnedMeshRenderer>();
            if (targets != null) foreach (SkinnedMeshRenderer t in targets) if (t != null && !targetList.Contains(t)) targetList.Add(t);
            if (fromScene)
            {
                sourceRows = SourceFromScene(source, targetList, shrinkByShape, shrinkByName);
                targetRows = TargetsFromScene(targetList, source, shrinkByShape, shrinkByName);
            }
            else
            {
                sourceRows = new List<BlendShapeActivation>();
                if (listedSource != null) foreach (BlendShapeActivation a in listedSource) if (a != null) sourceRows.Add(new BlendShapeActivation(a.Name, a.Weight));
                targetRows = new List<TargetShapeActivation>();
                if (listedTargets != null) foreach (TargetShapeActivation t in listedTargets) if (t != null) targetRows.Add(new TargetShapeActivation(t.Renderer, t.Name, t.Weight));
            }
            targetRows.AddRange(WithSourceOnTargets(sourceRows, targetList, targetRows, fromScene && shrinkByShape, !fromScene || shrinkByName));
        }

        /// <summary>
        /// The source's shapes set above 0 on its renderer now (or by a Modular Avatar Shape Changer that is on, 2.1.0): less shrink keys, section
        /// markers and part toggles (<see cref="CopyFromScenePopup.IsPartToggle"/>), as Copy From the Scene ticks them.
        /// </summary>
        /// <param name="targets">The meshes the transfer writes: their outfits are worn, the avatar's other outfits are not, for
        /// Modular Avatar's Shape Changers (<see cref="OutfitScope"/>, 2.1.0). Null: every Shape Changer as the scene has it.</param>
        /// <param name="shrinkByShape">Active Shapes ▸ Find shrink keys by shape (2026-11-24): the shrink keys found by what they
        /// do are left out too (<see cref="ShrinkShapes.ByShape"/>).</param>
        public static List<BlendShapeActivation> SourceFromScene(SkinnedMeshRenderer source, IEnumerable<SkinnedMeshRenderer> targets = null,
            bool shrinkByShape = false, bool shrinkByName = true)
        {
            var rows = new List<BlendShapeActivation>();
            Mesh mesh = source != null ? source.sharedMesh : null;
            // 2.1.0: a Modular Avatar Shape Changer's value where one sets the shape (SceneShapes): the Scene shows it on.
            Dictionary<string, float> changed = SceneShapes.ChangedOn(source, targets != null ? OutfitScope.For(source, targets) : null);
            for (int i = 0; mesh != null && i < mesh.blendShapeCount; i++)
            {
                float w = Mathf.Clamp(SceneShapes.Weight(source, i, changed), 0f, 100f);
                if (w <= 0f) continue;
                string name = mesh.GetBlendShapeName(i);
                if (ShrinkShapes.Ignored(mesh, name, shrinkByName, shrinkByShape) || CopyFromScenePopup.IsPartToggle(name)) continue;
                rows.Add(new BlendShapeActivation(name, w));
            }
            return rows;
        }

        /// <summary>
        /// Each target's shapes set above 0 now, less shrink keys, section markers and part toggles. With <paramref name="source"/>,
        /// Shape Changers count with the targets' outfits worn and the others not (<see cref="OutfitScope"/>).
        /// </summary>
        public static List<TargetShapeActivation> TargetsFromScene(IEnumerable<SkinnedMeshRenderer> targets, SkinnedMeshRenderer source = null,
            bool shrinkByShape = false, bool shrinkByName = true)
        {
            var rows = new List<TargetShapeActivation>();
            if (targets == null) return rows;
            var list = new List<SkinnedMeshRenderer>(targets);
            OutfitScope scope = source != null ? OutfitScope.For(source, list) : null;
            foreach (SkinnedMeshRenderer t in list)
            {
                Mesh mesh = t != null ? t.sharedMesh : null;
                Dictionary<string, float> changed = SceneShapes.ChangedOn(t, scope);
                for (int i = 0; mesh != null && i < mesh.blendShapeCount; i++)
                {
                    float w = Mathf.Clamp(SceneShapes.Weight(t, i, changed), 0f, 100f);
                    if (w <= 0f) continue;
                    string name = mesh.GetBlendShapeName(i);
                    if (ShrinkShapes.Ignored(mesh, name, shrinkByName, shrinkByShape) || CopyFromScenePopup.IsPartToggle(name)) continue;
                    rows.Add(new TargetShapeActivation(t, name, w));
                }
            }
            return rows;
        }

        /// <summary>
        /// The source's rows on the targets (2.1.0, eleventh round): each source row above 0, on every target with a shape of
        /// that name (capitals ignored; the target's own spelling) and no row of it in <paramref name="rows"/> (a row at 0
        /// keeps it off there), at the source's weight. Clothing creators name a fit key after the body shape (Modular
        /// Avatar's Blendshape Sync links them by name), so the name is enough. Only the new rows are returned.
        /// </summary>
        public static List<TargetShapeActivation> WithSourceOnTargets(IReadOnlyList<BlendShapeActivation> sourceRows,
            IEnumerable<SkinnedMeshRenderer> targets, IReadOnlyList<TargetShapeActivation> rows, bool shrinkByShape = false, bool shrinkByName = true)
        {
            var added = new List<TargetShapeActivation>();
            if (sourceRows == null || sourceRows.Count == 0 || targets == null) return added;
            foreach (SkinnedMeshRenderer t in targets)
            {
                Mesh mesh = t != null ? t.sharedMesh : null;
                if (mesh == null || mesh.blendShapeCount == 0) continue;
                foreach (BlendShapeActivation s in sourceRows)
                {
                    if (s == null || string.IsNullOrEmpty(s.Name) || s.Weight <= 0f) continue;
                    string own = NameOn(mesh, s.Name);
                    if (own == null || ShrinkShapes.Ignored(mesh, own, shrinkByName, shrinkByShape)) continue;
                    if (HasRow(rows, t, own) || HasRow(added, t, own)) continue;
                    added.Add(new TargetShapeActivation(t, own, s.Weight));
                }
            }
            return added;
        }

        static bool HasRow(IReadOnlyList<TargetShapeActivation> rows, SkinnedMeshRenderer renderer, string name)
        {
            if (rows == null) return false;
            foreach (TargetShapeActivation r in rows)
                if (r != null && r.Renderer == renderer && string.Equals(r.Name, name, System.StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>The mesh's own name for <paramref name="name"/>, capitals ignored (an exact match first), or null.</summary>
        public static string NameOn(Mesh mesh, string name)
        {
            if (mesh == null || string.IsNullOrEmpty(name)) return null;
            if (mesh.GetBlendShapeIndex(name) >= 0) return name;
            for (int i = 0; i < mesh.blendShapeCount; i++)
            {
                string n = mesh.GetBlendShapeName(i);
                if (string.Equals(n, name, System.StringComparison.OrdinalIgnoreCase)) return n;
            }
            return null;
        }

        /// <summary>"Name 100, Name 50", for a log line; "-" when none.</summary>
        public static string Describe(IReadOnlyList<BlendShapeActivation> active)
        {
            if (active == null || active.Count == 0) return "-";
            var parts = new List<string>(active.Count);
            foreach (BlendShapeActivation a in active) parts.Add($"{a.Name} {a.Weight:0.##}");
            return string.Join(", ", parts);
        }
    }
}
