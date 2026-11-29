using System;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEngine;

namespace BaviGeometry.MeshEditor.SculptTools
{
    /// <summary>
    /// THE REACH OF THE WEIGHT BRUSHES (Draw, Smooth, Average, Smooth All, Restore, Restore All;
    /// stage 5, Docs/21-two-spaces.md). The vertices drawn inside the ring, measured in the
    /// picture in world units, as for Erase and Spatial Smooth (<see cref="TickReach"/>). One per
    /// session (MeshEditorSession.WeightBrushReach), released with it.
    ///
    /// WHY ONE PER SESSION. With several meshes, every mesh's brush is run inside that mesh's own
    /// view, and a view has only that mesh's indices: no other mesh, no hit triangle in the
    /// session, no session picture. So the reach is measured once per pointer event, outside every
    /// view, over the whole session, and each mesh's brush reads its share (<see cref="PartsOf"/>).
    /// One mesh is a session of one mesh, so the brush makes the same calls itself.
    ///
    /// ONE TICK (<see cref="Measure"/>), in this order:
    ///
    /// | Step | What | Why |
    /// |---|---|---|
    /// | 1 | The ball of the ring's radius around the point under the cursor, in the press's copy of the picture | The reach is what the ring covers (TickReach.Measure) |
    /// | 2 | Its mirror on each live plane, carried through the SESSION's maps (owner decision D1 = A) | The plane the mirror ring shows, the same for every brush and for proportional editing. A carry never crosses meshes (SymmetryMap) |
    /// | 3 | Side Lock X drops the far side from the direct part and from every carried part, on the session's side labels; the side is the bind point under the cursor, every tick | Erase's rule (EraseBrushTool.ApplyErase). The side is a session question, so it is asked before the cut |
    /// | 4 | Every part is cut per mesh, into that mesh's welded indices, keeping the order (FootprintSlices.Split) | A brush writes each mesh in its own view; Average sums in entry order |
    ///
    /// WHAT IS FIXED AT THE PRESS (<see cref="Begin"/>): the picture, the bind positions, the live
    /// mirror axes and their maps (TickReach), and the brush radius, the falloff, Side Lock X and
    /// its side labels. A weight stroke moves no vertex, so nothing that decides the reach can
    /// change under it except a setting, and a setting changed mid-stroke waits for the next one.
    ///
    /// THE PRESS BRINGS THE SESSION'S MAPS UP TO DATE ITSELF. A weight press raises the drag flag
    /// before the brush runs, and with it up the maps skip their upkeep; with several meshes the
    /// brush's own RecordUndo runs inside a view, where it does not look at the session's maps at
    /// all. So Begin asks for the upkeep directly (MeshEditorSession.EnsureSymmetryMapsForStroke),
    /// before the carry maps are fixed for the stroke.
    ///
    /// NOTHING IS MEASURED INSIDE A MESH VIEW. Begin refuses there (one [Mesh Editor] line) and
    /// Measure throws: a reach measured inside a view would be one mesh's, in one mesh's space,
    /// which is the bind-space ball this replaces. <see cref="PartsOf"/> works anywhere, and gives
    /// nothing when no reach is live, so a brush that finds no reach paints nothing.
    /// </summary>
    internal sealed class WeightBrushReach
    {
        // Part 0 is the direct part; part 1 + axis is the part carried across that axis.
        const int Parts = 4;

        readonly TickReach _reach = new TickReach();

        /// <summary>Average's sums over every mesh for the tick running now (PooledAverages); the dispatcher gathers and clears them.</summary>
        internal readonly PooledAverages Pooled = new PooledAverages();
        Footprint[][] _slices = EmptySlices();   // [part][mesh], reused stroke after stroke
        readonly bool[] _axisLive = new bool[3];
        int _meshes;
        bool _live;
        float _radius;
        FalloffType _falloff;
        bool _sideLock;
        SymmetryMap _sideMap;
        bool _breaksReported;

        /// <summary>How many ticks have been measured, over the session's life. Tests and benchmarks read it by name.</summary>
        internal long MeasureCount { get; private set; }

        /// <summary>True between a <see cref="Begin"/> that started a stroke and its <see cref="End"/>.</summary>
        internal bool IsLive => _live;

        /// <summary>The ring's radius, world metres, fixed at the press.</summary>
        internal float Radius => _radius;

        /// <summary>The falloff, fixed at the press.</summary>
        internal FalloffType Falloff => _falloff;

        /// <summary>How many meshes the live stroke covers: the valid owner ids of <see cref="PartsOf"/>.</summary>
        internal int MeshCount => _live ? _meshes : 0;

        /// <summary>
        /// How many entries this stroke's cuts dropped or unlinked because they broke a rule the
        /// measure keeps (FootprintSlices.Split's count). Always 0 unless something upstream is wrong.
        /// </summary>
        internal int SplitBreaks { get; private set; }

        /// <summary>The press's copy of the picture, or null when no stroke is live.</summary>
        internal PictureSnapshot Snapshot => _live ? _reach.Snapshot : null;

        /// <summary>The last tick's direct part over the whole session (session indices), after Side Lock X. Empty when no stroke is live.</summary>
        internal Footprint Direct => _reach.Direct;

        /// <summary>The last tick's part carried across <paramref name="axis"/> over the whole session, after Side Lock X; null when that axis is not live.</summary>
        internal Footprint Carried(int axis) => _live ? _reach.Carried(axis) : null;

        /// <summary>
        /// The press, outside every mesh view: end any last stroke, bring the session's symmetry
        /// maps up to date, copy the picture and the bind positions (without the copy's raycast:
        /// a weight brush's hit comes from the Scene view's raycast), and fix the radius, the
        /// falloff and Side Lock X for the stroke.
        /// </summary>
        /// <returns>
        /// False, with one [Mesh Editor] line, when the press is inside a mesh view or the picture
        /// does not cover the session: then no reach is live and a brush must paint nothing.
        /// </returns>
        internal bool Begin(MeshEditorSession session)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            // Nothing of a last stroke survives a press, even a refused one: a brush that finds a
            // reach from an earlier stroke would paint where that stroke was.
            End();
            if (session.InOwnerContext)
            {
                Debug.LogWarning("[Mesh Editor] A weight stroke cannot start inside a mesh view: its reach is measured once over every mesh, outside the views. This press paints nothing.");
                return false;
            }

            session.EnsureSymmetryMapsForStroke();
            _reach.Begin(session, raycastTheCopy: false);

            EditableMeshData data = session.EditData;
            string misfit = WhyItDoesNotFit(_reach.Snapshot?.Count ?? 0, data);
            if (misfit != null)
            {
                Debug.LogWarning($"[Mesh Editor] A weight stroke did not start: {misfit}. This press paints nothing.");
                _reach.End();
                return false;
            }

            _meshes = data.OwnerWeldedOffsets.Length - 1;
            EnsureSlices(_meshes);
            SculptBrushSettings brush = session.SculptBrush;
            _radius = brush.Radius;
            _falloff = brush.Falloff;
            _sideLock = session.SideLockX;
            // Read once, after the upkeep above: the labels the whole stroke filters by.
            _sideMap = _sideLock ? session.SymmetryX : null;
            for (int axis = 0; axis < 3; axis++) _axisLive[axis] = _reach.Carried(axis) != null;
            SplitBreaks = 0;
            _breaksReported = false;
            _live = true;
            return true;
        }

        /// <summary>
        /// One tick, outside every mesh view: measure around <paramref name="hit"/> (a hit on the
        /// whole session's surface, its triangle in the session's indices), carry it, drop the far
        /// side under Side Lock X, and cut every part per mesh.
        /// </summary>
        /// <returns>
        /// False when nothing was measured: no stroke is live, or the hit missed. The parts of
        /// the last tick stay as they were, so a held Smooth keeps working where the cursor was.
        /// </returns>
        internal bool Measure(MeshEditorSession session, BVHHit hit)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            if (session.InOwnerContext)
                throw new InvalidOperationException("[Mesh Editor] A weight stroke's reach is measured over every mesh at once, outside the mesh views: inside one, the hit's triangle and the session's vertices are not there.");
            if (!_live || !hit.Valid) return false;

            EditableMeshData data = session.EditData;
            _reach.Measure(session, hit, _radius, _falloff);

            if (_sideLock)
            {
                // Erase's rule: the side of the bind point under the cursor, at the press's bind
                // positions. At x = 0 exactly it is +1, as the old brush's `x >= 0` gave.
                float sign = _reach.BindPointOf(hit, data).x < 0f ? -1f : 1f;
                SculptAxisLock.KeepOnBrushSide(_reach.Direct, sign, 0, data, _sideMap);
                for (int axis = 0; axis < 3; axis++)
                {
                    Footprint carried = _reach.Carried(axis);
                    if (carried != null) SculptAxisLock.KeepOnBrushSide(carried, sign, 0, data, _sideMap);
                }
            }

            int[] owners = data.WeldedOwners, offsets = data.OwnerWeldedOffsets;
            int broken = FootprintSlices.Split(_reach.Direct, owners, offsets, _slices[0]);
            for (int axis = 0; axis < 3; axis++)
            {
                Footprint carried = _reach.Carried(axis);
                if (carried != null) broken += FootprintSlices.Split(carried, owners, offsets, _slices[1 + axis]);
            }
            if (broken > 0)
            {
                SplitBreaks += broken;
                if (!_breaksReported)
                {
                    _breaksReported = true;
                    Debug.LogWarning($"[Mesh Editor] A weight stroke's reach named {broken} vertices outside their own mesh; they were left out. The mirror carry or the mesh tables are wrong; please report this.");
                }
            }
            MeasureCount++;
            return true;
        }

        /// <summary>
        /// One mesh's share of the last tick, in its own welded indices. The default value (every
        /// part null, <see cref="WeightParts.IsEmpty"/>) when no stroke is live. Allocates nothing.
        /// </summary>
        internal WeightParts PartsOf(int ownerId)
        {
            if (!_live) return default;
            if ((uint)ownerId >= (uint)_meshes)
                throw new ArgumentOutOfRangeException(nameof(ownerId), ownerId, $"The stroke covers meshes 0 to {_meshes - 1}.");
            return new WeightParts(
                _slices[0][ownerId],
                _axisLive[0] ? _slices[1][ownerId] : null,
                _axisLive[1] ? _slices[2][ownerId] : null,
                _axisLive[2] ? _slices[3][ownerId] : null);
        }

        /// <summary>The release: the snapshot goes back to the session and every part is cleared. The buffers stay for the next stroke.</summary>
        internal void End()
        {
            _reach.End();
            _live = false;
            for (int p = 0; p < Parts; p++)
            {
                Footprint[] slices = _slices[p];
                for (int m = 0; m < slices.Length; m++) slices[m].Clear();
            }
            for (int axis = 0; axis < 3; axis++) _axisLive[axis] = false;
            _sideMap = null;
            _sideLock = false;
        }

        /// <summary>A cancel or the session's end: the release, and the buffers go too.</summary>
        internal void Drop()
        {
            End();
            _reach.Drop();
            _slices = EmptySlices();
            _meshes = 0;
        }

        /// <summary>
        /// Why a press's picture cannot be measured in for this session, or null when it can:
        /// the picture must have one point per welded vertex, and the session's mesh tables must
        /// cover the same vertices. A picture that does not fit would put the ring around the
        /// wrong points, or read past the copy.
        /// </summary>
        internal static string WhyItDoesNotFit(int pictureCount, EditableMeshData data)
        {
            if (data == null || data.Weld == null) return "the session has no mesh";
            int welded = data.Weld.WeldedCount;
            int[] owners = data.WeldedOwners, offsets = data.OwnerWeldedOffsets;
            if (owners == null || offsets == null || offsets.Length < 2)
                return "the session has no table of which mesh each vertex belongs to";
            if (owners.Length != welded || offsets[offsets.Length - 1] != welded)
                return $"the mesh tables list {offsets[offsets.Length - 1]} vertices and the session has {welded}";
            if (pictureCount != welded)
                return $"the picture has {pictureCount} vertices and the session has {welded}";
            return null;
        }

        /// <summary>At least one slice per mesh in every part. Grows only, at the press; a tick never allocates.</summary>
        void EnsureSlices(int meshes)
        {
            for (int p = 0; p < Parts; p++)
            {
                Footprint[] slices = _slices[p];
                if (slices.Length >= meshes) continue;
                var grown = new Footprint[meshes];
                Array.Copy(slices, grown, slices.Length);
                for (int m = slices.Length; m < meshes; m++) grown[m] = new Footprint();
                _slices[p] = grown;
            }
        }

        static Footprint[][] EmptySlices()
        {
            var slices = new Footprint[Parts][];
            for (int p = 0; p < Parts; p++) slices[p] = Array.Empty<Footprint>();
            return slices;
        }
    }
}
