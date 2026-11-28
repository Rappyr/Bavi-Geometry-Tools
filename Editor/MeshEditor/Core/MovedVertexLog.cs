using System;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// THE WELDED VERTICES MARKED MOVED SINCE THE LAST PAIRING CHECK (Docs/34, stage S3;
    /// <see cref="SpeedPaths.StalenessFromMovedVertices"/>). The session's pairing check after an
    /// edit asks one question of every welded vertex that changed since the last check: does it
    /// still sit where the symmetry map says? The old check found "changed" by comparing every
    /// vertex with a copy, O(N), and then copied all N again. This log lets it walk only the
    /// vertices the tools marked, when the log can prove those are all the vertices that changed.
    ///
    /// WHAT THE LOG PROVES, AND HOW. It holds every welded index passed to
    /// <see cref="EditableMeshData.MarkMeshVertexDirty"/> since <see cref="Start"/>, once each. It
    /// is <see cref="Complete"/> while every change to the welded positions since then is one of
    /// them. Only a few tools mark every vertex they write: the Grab and Elastic Grab stroke, the
    /// Undo Brush, Shape Smooth, and the transforms through DragCache. Many other writers mark
    /// nothing: undo and redo, the shape commands, topology, Bake Mask, the mesh views, and any
    /// test or future code that writes the buffer and calls ApplyToMesh. So the rule is safe by
    /// default: a commit is covered only when marks came with it, and anything else makes the log
    /// incomplete, which sends the check down the old full walk.
    ///
    /// | Event | Effect | Why |
    /// |---|---|---|
    /// | A vertex marked (<see cref="Note"/>) | Logged; counts as a mark since the last commit | The marking tools mark every vertex they write, before they commit it |
    /// | ApplyToMesh (<see cref="CommitOfMarkedWrites"/>) | Incomplete unless something was marked since the last commit, or the caller said it writes nothing new | A writer that marks nothing commits through ApplyToMesh too (Bake Mask, a test's edit) |
    /// | ApplyToMeshPartial (a transform's drag frame) | Nothing | It is not a commit: the frames' marks count for the ApplyToMesh that ends the drag |
    /// | A stroke's release (<see cref="NextCommitAddsNoWrites"/>) | Its commit needs no marks | The release re-applies what the stroke's last marked commit wrote, and writes nothing |
    /// | An action starts (<see cref="ActionStarted"/>: the session's RecordUndo) | The marks since the last commit go back to zero | A command run in the middle of a transform drag (whose frames mark without committing) must not count the drag's marks as its own |
    /// | ApplyToMeshRaw, WritePositionsToMesh, BumpMeshVersion, SetWeldedPosition, ApplyWorldDelta (<see cref="UnmarkedWrite"/>) | Incomplete | Undo, redo, the shape cursor and the mesh views write through these without marks |
    /// | More than a quarter of the mesh logged | Incomplete | Walking that many scattered indices costs what the full walk costs, and the list stays small |
    ///
    /// What it cannot see: a write to the welded buffer that is never committed at all and is
    /// then swept into a marking tool's commit. Such a write would not reach the mesh either (no
    /// apply), so it is a bug of its own; the old full walk would have caught it at the next check.
    ///
    /// The session also checks that the log belongs to the buffer it checked last (the same
    /// EditableMeshData, the same array, the same <see cref="Generation"/>): a topology operation or
    /// a new session replaces them, and the old walk then runs.
    ///
    /// Main thread only, like every caller of MarkMeshVertexDirty. Sized by the buffer: one bit a
    /// welded vertex, and a list that grows to at most a quarter of them. It lives in the buffer it
    /// describes and goes with it at the session's end; no static holds it.
    /// </summary>
    internal sealed class MovedVertexLog
    {
        ulong[] _bits = Array.Empty<ulong>();
        int[] _list = Array.Empty<int>();
        int _size;
        int _count;
        int _limit;
        int _marksSinceCommit;
        bool _nextCommitAddsNoWrites;

        /// <summary>True while every change to the welded positions since <see cref="Start"/> is in the log.</summary>
        internal bool Complete { get; private set; }

        /// <summary>Which <see cref="Start"/> this is. The session keeps the one it started, so a log started by someone else is never trusted.</summary>
        internal int Generation { get; private set; }

        /// <summary>How many distinct vertices are logged.</summary>
        internal int Count => _count;

        /// <summary>The logged vertices, in the order they were first marked; the first <see cref="Count"/> entries.</summary>
        internal int[] Vertices => _list;

        /// <summary>Empty and complete, for a welded array of <paramref name="weldedCount"/> vertices.</summary>
        internal void Start(int weldedCount)
        {
            int words = (Math.Max(0, weldedCount) + 63) >> 6;
            if (_bits.Length != words) _bits = new ulong[words];
            else
            {
                // Clear only the bits set since the last start: O(logged), not O(N).
                for (int i = 0; i < _count; i++)
                {
                    int w = _list[i];
                    _bits[w >> 6] &= ~(1UL << (w & 63));
                }
            }
            _count = 0;
            _size = Math.Max(0, weldedCount);
            _limit = _size / 4;
            _marksSinceCommit = 0;
            _nextCommitAddsNoWrites = false;
            Complete = true;
            Generation++;
        }

        /// <summary>A vertex was marked moved (EditableMeshData.MarkMeshVertexDirty).</summary>
        internal void Note(int weldedIndex)
        {
            if (!Complete) return;
            _marksSinceCommit++;
            if ((uint)weldedIndex >= (uint)_size) { Complete = false; return; }
            ulong bit = 1UL << (weldedIndex & 63);
            int word = weldedIndex >> 6;
            if ((_bits[word] & bit) != 0UL) return;
            if (_count >= _limit) { Complete = false; return; }
            _bits[word] |= bit;
            if (_count == _list.Length) Array.Resize(ref _list, Math.Min(Math.Max(256, _list.Length * 2), Math.Max(256, _limit)));
            _list[_count++] = weldedIndex;
        }

        /// <summary>An action begins (the session's RecordUndo): marks made before it are not its marks.</summary>
        internal void ActionStarted() => _marksSinceCommit = 0;

        /// <summary>
        /// The next commit writes nothing the last marked commit did not: a stroke's release, which
        /// applies the buffer once more after its last marked mouse-move. Said by the stroke itself,
        /// just before that commit (GrabStroke.End, EraseBrushTool.EndStroke,
        /// SpatialSmoothBrushTool.EndStroke).
        /// </summary>
        internal void NextCommitAddsNoWrites() => _nextCommitAddsNoWrites = true;

        /// <summary>
        /// ApplyToMesh: the commit the marking tools make after marking what they wrote. It keeps the log complete only when something was marked since the last
        /// commit, or the caller said it adds no writes; a commit with neither is a writer that
        /// does not mark.
        /// </summary>
        internal void CommitOfMarkedWrites()
        {
            if (_marksSinceCommit == 0 && !_nextCommitAddsNoWrites) Complete = false;
            _marksSinceCommit = 0;
            _nextCommitAddsNoWrites = false;
        }

        /// <summary>A write or commit that marks nothing: the log can no longer say what changed.</summary>
        internal void UnmarkedWrite()
        {
            Complete = false;
            _marksSinceCommit = 0;
            _nextCommitAddsNoWrites = false;
        }
    }
}
