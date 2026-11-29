using System.Collections.Generic;
using BaviGeometry.MeshEditor.Core;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    public partial class MeshEditorSession
    {
        /// <summary>
        /// The last symmetry check (Docs/34, S4): Symmetry ▸ Check Symmetry's, or the Distance view's
        /// re-measure after an edit. Per session: a new session measures its own meshes.
        /// </summary>
        SymmetryCheck _symmetryCheck;

        internal SymmetryCheck LastSymmetryCheck => _symmetryCheck;

        /// <summary>
        /// Symmetry ▸ Diagnostics ▸ Check Symmetry (2.0.85: one place for every symmetry number). For each
        /// plane in use (X when none is), in this order:
        ///
        /// | Line | What it answers | Until 2.0.84 |
        /// |---|---|---|
        /// | The symmetry measure (<see cref="MeasureSymmetry"/>) | How symmetric each mesh really is, with the best plane's fit | Check Symmetry |
        /// | The pairs (<see cref="DescribeSymmetryPairs"/>) | How many points have an exact mirror partner, how many are on the centre line, how many have none and what Unpaired Points does with them | Rebuild Map |
        /// | The mirror fidelity (<see cref="CheckMirrorFidelity(SymmetryAxis)"/>) | Whether a mirrored edit looks mirrored on this pose and skinning | Check Mirror Fidelity |
        ///
        /// A question, so it always answers, whatever the numbers. It builds a plane's map only for as
        /// long as it measures when that plane is not in use. Costs about a second on a 70k mesh (the S1
        /// harness's timings); a menu item, never per frame.
        ///
        /// IT PAIRS AGAIN FIRST, from the mesh as it is now (<see cref="InvalidateSymmetryMaps"/>, about
        /// 17 ms on the Trousers' X map). The automatic checks keep a map while every pair it records is
        /// still a pair, so a point an edit moved onto its mirror's place stays unpaired until something
        /// rebuilds (SymmetryStalenessTests). Rebuild Map was that something until 2.0.85; with the item
        /// gone, the check that reports the pairs is the one place that makes them current.
        /// </summary>
        public void CheckSymmetry()
        {
            if (EditData == null) return;
            InvalidateSymmetryMaps();
            MeasureSymmetry();
            foreach (int axis in CheckedAxes())
            {
                var a = (SymmetryAxis)axis;
                EnsureSymmetryMap(a);
                string pairs = DescribeSymmetryPairs(axis);
                Debug.Log(pairs);
                if (Log != null && Log.IsWriting) Log.Line(pairs);
                // Prints its own line, a warning when the pose or the skinning is not mirrored, and gives
                // the map back when the plane is not in use.
                CheckMirrorFidelity(a);
            }
        }

        /// <summary>The planes Check Symmetry measures: the ones in use, X when none is.</summary>
        List<int> CheckedAxes()
        {
            var axes = new List<int>(3);
            if (SymmetryXEnabled) axes.Add(0);
            if (SymmetryYEnabled) axes.Add(1);
            if (SymmetryZEnabled) axes.Add(2);
            if (axes.Count == 0) axes.Add(0);
            return axes;
        }

        /// <summary>
        /// The symmetry measure alone: how symmetric each mesh really is about each plane Check Symmetry
        /// looks at, with the best plane's fit, printed to the Console and the run log
        /// (<see cref="SymmetryCheck"/>). Check Symmetry until 2.0.84; the Distance view starts from it.
        /// </summary>
        internal void MeasureSymmetry()
        {
            if (EditData == null) return;
            // The last one measured stays for the Distance view, which draws the first axis in use;
            // so measure in reverse and leave that one last.
            List<int> axes = CheckedAxes();
            for (int i = axes.Count - 1; i >= 0; i--) RunSymmetryCheck(axes[i], fitPlane: true, print: true);
        }

        /// <summary>
        /// What <paramref name="axis"/>'s map pairs, in words, with the map's own numbers below: the line
        /// Rebuild Map printed until 2.0.85, now part of Check Symmetry. The map must exist.
        /// </summary>
        internal string DescribeSymmetryPairs(int axis)
        {
            SymmetryMap map = axis == 0 ? SymmetryX : axis == 1 ? SymmetryY : SymmetryZ;
            char plane = "XYZ"[axis];
            if (map == null || !map.IsBuilt || map.MirrorPairs == null)
                return $"[Mesh Editor] Check Symmetry, plane {plane}: the mirror pairs could not be found (no map).";
            int paired = 0, centre = 0, none = 0;
            int[] pairs = map.MirrorPairs;
            for (int w = 0; w < pairs.Length; w++)
            {
                if (pairs[w] < 0) none++;
                else if (pairs[w] == w) centre++;
                else paired++;
            }
            var c = System.Globalization.CultureInfo.InvariantCulture;
            string N(int n) => n.ToString("N0", c);
            string text = $"[Mesh Editor] Check Symmetry, plane {plane} pairs: {N(paired)} of {N(pairs.Length)} points have an exact mirror partner, "
                        + $"{N(centre)} are on the center line, {N(none)} have none.";
            if (none > 0)
            {
                if (MirrorMatch == MirrorMatch.Spatial)
                {
                    CountUnpairedFollow(axis, out int follow, out int ownFrame);
                    text += $" Unpaired Points ▸ Follow Their Mirror Image: {N(follow)} follow their mirror image; for {N(ownFrame)} of them nothing of their mesh "
                          + $"lies within {MirrorMatchMenu.Centimetres(MirrorReach)} of that image, so it is placed from the point itself (exact at rest).";
                }
                else text += " Unpaired Points ▸ Stay Still: a mirrored edit leaves them where they are.";
            }
            return text + "\n" + (string.IsNullOrEmpty(map.BuildSummary) ? "" : map.BuildSummary);
        }

        /// <summary>
        /// Of <paramref name="axis"/>'s unpaired points, how many follow their mirror image, and how many of those have
        /// no vertex of their mesh within the reach of it and are placed through their own frame (Unpaired Points ▸
        /// Follow; both 0 under Stay Still). Since 2026-11-29 none stays still under Follow. Read by Check Symmetry and
        /// the asymmetry pill.
        /// </summary>
        internal void CountUnpairedFollow(int axis, out int follow, out int ownFrame)
        {
            follow = ownFrame = 0;
            MirrorImages images = MirrorImagesFor(axis);
            if (images == null) return;
            follow = images.Count - images.CentreLinked;
            ownFrame = images.Unlinked;
        }

        /// <summary>
        /// Diagnostics ▸ Show Distance to the Mirror Surface (the Debug View's Distance mode until 2.0.84): the check of <paramref name="axis"/> as the mesh is now.
        /// When an edit has finished since, it measures again, without the plane fit and quietly (the
        /// run log only); during a drag it keeps the one it has, because the positions it would
        /// measure are not finished yet.
        /// </summary>
        internal SymmetryCheck DistanceViewCheck(int axis)
        {
            EditableMeshData data = EditData;
            if (data == null) return null;
            SymmetryCheck check = _symmetryCheck;
            bool same = check != null && check.Axis == axis && ReferenceEquals(check.Data, data);
            if (same && check.IsCurrent(data)) return check;
            if (ToolDragActive) return same ? check : null;
            return RunSymmetryCheck(axis, fitPlane: false, print: false);
        }

        SymmetryCheck RunSymmetryCheck(int axis, bool fitPlane, bool print)
        {
            EditableMeshData data = EditData;
            var names = new List<string>();
            if (EditSet != null)
                foreach (MeshEditOwner owner in EditSet.Owners) names.Add(owner.Renderer != null ? owner.Renderer.name : null);
            else if (ActiveRenderer != null) names.Add(ActiveRenderer.name);

            Matrix4x4 frame = data.LocalToWorld;
            float scale = (frame.MultiplyVector(Vector3.right).magnitude
                         + frame.MultiplyVector(Vector3.up).magnitude
                         + frame.MultiplyVector(Vector3.forward).magnitude) / 3f;
            SymmetryCheck check = SymmetryCheck.Run(data, axis, names, 1000f * (scale > 1e-12f ? scale : 1f), fitPlane);
            _symmetryCheck = check;

            string text = check.Describe();
            if (print) Debug.Log(text);
            if (Log != null && Log.IsWriting)
                Log.Line(print ? text.TrimEnd() : $"[Mesh Editor] Distance view measured again after an edit: plane {"XYZ"[check.Axis]}, {check.Milliseconds:0} ms.");
            return check;
        }
    }
}
