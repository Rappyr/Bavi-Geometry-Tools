using System.Collections.Generic;

namespace BaviGeometry.SimpleTransfer
{
    /// <summary>
    /// What the user decided in the viewer. Piece and vertex numbers belong to one pair of
    /// meshes, so the window clears the decisions when either mesh changes. They are kept only
    /// while the window is open (no presets).
    /// </summary>
    public sealed class MatchDecisions
    {
        readonly Dictionary<int, int> _pieces = new Dictionary<int, int>();
        readonly List<MatchPointPair> _pairs = new List<MatchPointPair>();
        readonly HashSet<int> _excluded = new HashSet<int>();

        /// <summary>Goes up on every change, so a cached match knows it is stale.</summary>
        public int Version { get; private set; }

        /// <summary>Target piece → source piece.</summary>
        public IReadOnlyDictionary<int, int> PieceAssignments => _pieces;
        public IReadOnlyList<MatchPointPair> PointPairs => _pairs;
        public IReadOnlyCollection<int> ExcludedPieces => _excluded;

        public bool IsEmpty => _pieces.Count == 0 && _pairs.Count == 0 && _excluded.Count == 0;
        public int Count => _pieces.Count + _pairs.Count + _excluded.Count;

        /// <summary>Makes every vertex of the target piece match inside the source piece. Replaces an exclusion.</summary>
        public void AssignPiece(int targetPiece, int sourcePiece)
        {
            _excluded.Remove(targetPiece);
            _pieces[targetPiece] = sourcePiece;
            Version++;
        }

        public bool RemovePieceAssignment(int targetPiece)
        {
            if (!_pieces.Remove(targetPiece)) return false;
            Version++;
            return true;
        }

        /// <summary>Adds a pair, replacing an earlier pair on the same target vertex.</summary>
        public void AddPointPair(int targetVertex, int sourceVertex)
        {
            _pairs.RemoveAll(p => p.TargetVertex == targetVertex);
            _pairs.Add(new MatchPointPair(targetVertex, sourceVertex));
            Version++;
        }

        public void RemovePointPairAt(int index)
        {
            if (index < 0 || index >= _pairs.Count) return;
            _pairs.RemoveAt(index);
            Version++;
        }

        /// <summary>Leaves the target piece out. Replaces a piece assignment.</summary>
        public void Exclude(int targetPiece)
        {
            _pieces.Remove(targetPiece);
            if (_excluded.Add(targetPiece)) Version++;
        }

        public bool Include(int targetPiece)
        {
            if (!_excluded.Remove(targetPiece)) return false;
            Version++;
            return true;
        }

        public bool IsExcluded(int targetPiece) => _excluded.Contains(targetPiece);

        public void Clear()
        {
            if (IsEmpty) return;
            _pieces.Clear();
            _pairs.Clear();
            _excluded.Clear();
            Version++;
        }
    }
}
