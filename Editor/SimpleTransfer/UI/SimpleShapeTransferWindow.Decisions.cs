using System.Collections.Generic;
using System.Linq;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.SimpleTransfer.UI
{
    /// <summary>
    /// What the user fixed by hand with the viewer's Fix by hand row (the card "Fixed by hand"; "Your decisions" until the
    /// 2.1.0 refresh), in the shared fixed-length list with a ⋮ on each row.
    /// </summary>
    public partial class SimpleShapeTransferWindow
    {
        static readonly GUIContent DecisionsTitle = new GUIContent("Fixed by Hand",
            "What you set with the viewer's Fix by hand: piece pairs, vertex pairs and excluded pieces. They belong to this pair of meshes.");

        readonly FixedList _decisionList = new FixedList("BaviGeometry.SimpleTransfer.DecisionListLimit", 6)
        {
            Searchable = false,
            EmptyText = "Nothing yet: use Fix by hand in the viewer."
        };

        /// <summary>One decision as its row shows it.</summary>
        struct DecisionEntry
        {
            public string Text, Tooltip, RemoveLabel;
            public System.Action Show, Remove;
        }

        readonly List<DecisionEntry> _decisionRows = new List<DecisionEntry>();

        void DrawDecisionsCard()
        {
            if (_builder == null) return;
            bool open = BeginCard(ref _decisionsOpen, DecisionsTitle, null, (ref RowCutter r) =>
            {
                if (!BaviGui.RowMenuButton(r.Right(18f), "Clear All…")) return;
                var m = new GenericMenu();
                if (_decisions.IsEmpty) m.AddDisabledItem(new GUIContent("Clear All…"));
                else m.AddItem(new GUIContent("Clear All…"), false, ClearDecisions);
                m.ShowAsContext();
            });
            if (open)
            {
                CollectDecisionRows();
                _decisionList.Draw(_decisionRows.Count, null, (r, i) => DecisionRow(r, _decisionRows[i]));
            }
            EndCard(open);
        }

        void CollectDecisionRows()
        {
            _decisionRows.Clear();
            foreach (var pair in _decisions.PieceAssignments.OrderBy(p => p.Key).ToList())
            {
                int targetPiece = pair.Key, sourcePiece = pair.Value;
                _decisionRows.Add(new DecisionEntry
                {
                    Text = $"Piece pair: target piece {targetPiece} → source piece {sourcePiece}",
                    Tooltip = _viewer.DescribeTarget(targetPiece),
                    Show = () => _viewer.Focus(targetPiece),
                    RemoveLabel = "Remove", Remove = () => _decisions.RemovePieceAssignment(targetPiece)
                });
            }
            var pairs = _decisions.PointPairs;
            for (int i = 0; i < pairs.Count; i++)
            {
                int index = i;
                var p = pairs[i];
                _decisionRows.Add(new DecisionEntry
                {
                    Text = $"Vertex pair {i + 1}: target vertex {p.TargetVertex:N0} → source vertex {p.SourceVertex:N0}",
                    Tooltip = pairs.Count >= 3
                        ? "Both vertices are marked with this number in the viewer. With three or more pairs, they set the alignment."
                        : $"Both vertices are marked with this number in the viewer. Add {3 - pairs.Count} more to set the alignment.",
                    Show = () => _viewer.FocusPoint(p.TargetVertex, p.SourceVertex),
                    RemoveLabel = "Remove", Remove = () => _decisions.RemovePointPairAt(index)
                });
            }
            foreach (int piece in _decisions.ExcludedPieces.OrderBy(p => p).ToList())
            {
                int excluded = piece;
                int count = _targetMatch != null && piece < _targetMatch.PieceCount ? _targetMatch.PieceVertices[piece].Length : 0;
                _decisionRows.Add(new DecisionEntry
                {
                    Text = $"Excluded: target piece {piece} ({count:N0} vertices)",
                    Tooltip = "These vertices do not move in any copied shape.",
                    Show = () => _viewer.Focus(excluded),
                    RemoveLabel = "Include Again", Remove = () => _decisions.Include(excluded)
                });
            }
        }

        /// <summary>A decision: clicking its text shows it in the viewer; its ⋮ shows it or takes it back.</summary>
        void DecisionRow(Rect r, DecisionEntry entry)
        {
            BaviGui.DrawRowBackground(r, false);
            var row = new RowCutter(new Rect(r.x + 4f, r.y, r.width - 8f, r.height));
            Rect menu = row.Right(18f);
            if (GUI.Button(row.Rest, BaviGui.Tip(row.Rest, new GUIContent(BaviGui.Ellipsize(entry.Text, BaviGui.RowNameStyle, row.Width), entry.Tooltip)),
                    BaviGui.RowNameStyle))
                entry.Show();
            if (BaviGui.RowMenuButton(menu))
            {
                var m = new GenericMenu();
                m.AddItem(new GUIContent("Show in Viewer"), false, () => entry.Show());
                m.AddItem(new GUIContent(entry.RemoveLabel), false, () => { entry.Remove(); Repaint(); });
                m.ShowAsContext();
            }
        }

        void ClearDecisions()
        {
            if (!EditorUtility.DisplayDialog("Clear All Fixes",
                    $"Remove all {_decisions.Count} fixes made by hand? The match goes back to the automatic result.", "Clear", "Cancel"))
                return;
            _decisions.Clear();
            Repaint();
        }

        // ── Viewer callbacks ──

        void OnPieceAssigned(int targetPiece, int sourcePiece)
        {
            _decisions.AssignPiece(targetPiece, sourcePiece);
            _focusText = $"Target piece {targetPiece} now matches inside source piece {sourcePiece}.";
            Repaint();
        }

        void OnPairPicked(int targetVertex, int sourceVertex)
        {
            _decisions.AddPointPair(targetVertex, sourceVertex);
            int count = _decisions.PointPairs.Count;
            _focusText = count >= 3
                ? $"Vertex pair {count} added. The meshes are now placed by your {count} pairs."
                : $"Vertex pair {count} added. With three or more pairs, the meshes are placed by your pairs.";
            Repaint();
        }

        void OnExcludeToggled(int targetPiece)
        {
            if (_decisions.IsExcluded(targetPiece))
            {
                _decisions.Include(targetPiece);
                _focusText = $"Target piece {targetPiece} is matched again.";
            }
            else
            {
                _decisions.Exclude(targetPiece);
                _focusText = $"Target piece {targetPiece} is excluded and will not move.";
            }
            Repaint();
        }
    }
}
